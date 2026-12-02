using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AmosLikeBasic;

// C64 mode: a Commodore 64 BASIC V2 program runs on the machinery of AMOS mode. Every line is
// crunched as the C64 crunches it (C64Basic.Crunch: keywords are found anywhere outside strings, so
// "SCORE" holds OR), and the tokens are read as the C64 reads them: spaces do not count, a variable
// is known by its first two letters, an array that was never given a Dim has room for 11, and DEF FN
// is put in where FN is used. What comes out is AMOS text, line for line, that AmosDialect does the
// rest of; the C64's own things (its screen, PRINT and INPUT, POKE and PEEK, the SID) become
// "C64 <Command>" and C64_ functions, carried out by AmosRunner.C64Mode.cs on C64Machine.
public static class C64Dialect
{
    // The first line of a program that runs in C64 mode
    public const string Marker = "' C64 mode";

    public static bool IsC64(string program)
    {
        foreach (var raw in program.Split('\n'))
        {
            var l = raw.Trim();
            if (l.Length == 0) continue;
            return l.StartsWith(Marker, StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    public sealed record Result(string Program, List<string> Warnings);

    // What C64 mode does not do yet, by keyword
    private static readonly Dictionary<string, string> Later = new();

    public static Result ToAmos(string program)
    {
        var src = program.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        bool petcat = C64Basic.IsPetcatCase(src.Skip(1));
        var tr = new Translator();

        // DEF FN first, so that FN can be used above its DEF; and the arrays with a Dim
        var lines = new (int Number, byte[]? Tokens, string Text)[src.Length];
        for (int i = 0; i < src.Length; i++)
        {
            var m = Regex.Match(src[i], @"^\s*(\d+)\s?(.*)$");
            if (m.Success && !(i == 0 && src[i].TrimStart().StartsWith('\'')))
            {
                var num = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                lines[i] = (num, C64Basic.Crunch(m.Groups[2].Value, petcat), "");
            }
            else lines[i] = (-1, null, src[i]);
        }
        foreach (var l in lines) if (l.Tokens != null) tr.PreScan(Lexer.Read(l.Tokens));
        tr.FirstLine = lines.FirstOrDefault(l => l.Tokens != null).Number;

        var outLines = new List<string>();
        bool markerDone = false, firstDone = false;
        for (int i = 0; i < src.Length; i++)
        {
            var (number, tokens, text) = lines[i];
            if (!markerDone && src[i].Trim().Length > 0)
            {
                markerDone = true;
                if (src[i].Trim().StartsWith(Marker, StringComparison.OrdinalIgnoreCase)) { outLines.Add(AmosDialect.Marker); continue; }
            }
            if (tokens == null)
            {
                var t = text.Trim();
                // A file put in the C64's memory as the program starts (the machine code of a .PRG)
                var mm = Regex.Match(t, @"^'\s*C64 memory:\s*(.+?)\s*$", RegexOptions.IgnoreCase);
                if (mm.Success) { outLines.Add($"C64 Memory \"{mm.Groups[1].Value}\""); continue; }
                outLines.Add(t.Length == 0 ? "" : t.StartsWith('\'') ? t : "' " + t);
                continue;
            }
            tr.Line = number;
            var body = tr.Line_(Lexer.Read(tokens));
            var head = "";
            if (!firstDone)
            {
                firstDone = true;
                // The arrays used without a Dim get one before the program starts, as the C64 gives
                // them 11 places (0 – 10) for each index the first time they are used
                var auto = tr.AutoDims();
                if (auto.Length > 0) head = "Dim " + auto + " : ";
            }
            outLines.Add(head + number.ToString(CultureInfo.InvariantCulture) + (body.Length == 0 ? ":" : ": " + body));
        }
        // A program that runs off its end is done, and the C64 says READY.
        outLines.Add("C64 End");

        var warnings = new List<string>();
        foreach (var (what, at) in tr.Notes.OrderBy(k => k.Value[0]))
            warnings.Add($"{Describe(at)}: {what} is not in C64 mode yet, and is left out");
        return new Result(string.Join("\n", outLines), warnings);
    }

    private static string Describe(List<int> lines)
    {
        var d = lines.Distinct().ToList();
        return (d.Count == 1 ? "Line " : "Lines ") + string.Join(", ", d.Take(4)) + (d.Count > 4 ? " ..." : "");
    }

    // ── Tokens ────────────────────────────────────────────────────────────
    internal enum K { Kw, Num, Str, Name, Op, Punct, Rem, Data, End }

    internal sealed record Tok(K Kind, string Text, byte[]? Bytes = null);

    internal static class Lexer
    {
        public static List<Tok> Read(byte[] t)
        {
            var o = new List<Tok>();
            int i = 0;
            while (i < t.Length)
            {
                byte b = t[i];
                if (b == ' ') { i++; continue; }
                if (b == 34)
                {
                    int j = i + 1;
                    while (j < t.Length && t[j] != 34) j++;
                    o.Add(new Tok(K.Str, "", t[(i + 1)..j]));
                    i = j + 1;
                    continue;
                }
                if (b == C64Basic.Pi) { o.Add(new Tok(K.Num, "3.14159265")); i++; continue; }
                if (b == C64Basic.TokenRem) { o.Add(new Tok(K.Rem, "", t[(i + 1)..])); break; }
                if (b == C64Basic.TokenData)
                {
                    int j = i + 1;
                    bool q = false;
                    while (j < t.Length && (q || t[j] != ':')) { if (t[j] == 34) q = !q; j++; }
                    o.Add(new Tok(K.Data, "", t[(i + 1)..j]));
                    i = j;
                    continue;
                }
                if (b >= 128 && C64Basic.TokenName(b) is { } name)
                {
                    o.Add(new Tok(name.Length == 1 ? K.Op : K.Kw, name));
                    i++;
                    continue;
                }
                if (b is >= (byte)'0' and <= (byte)'9' || b == '.')
                {
                    // A number, as the C64 reads it: spaces in it do not count, and E gives a power of ten
                    var sb = new StringBuilder();
                    bool dot = false, exp = false;
                    while (i < t.Length)
                    {
                        byte c = t[i];
                        if (c == ' ') { i++; continue; }
                        if (c is >= (byte)'0' and <= (byte)'9') { sb.Append((char)c); i++; continue; }
                        if (c == '.' && !dot && !exp) { dot = true; sb.Append('.'); i++; continue; }
                        if (c == 'E' && !exp)
                        {
                            int j = i + 1;
                            while (j < t.Length && t[j] == ' ') j++;
                            if (j < t.Length && (t[j] == 170 || t[j] == 171 || t[j] == '+' || t[j] == '-')) { sb.Append('E').Append(t[j] is 171 or (byte)'-' ? '-' : '+'); j++; }
                            else sb.Append('E');
                            exp = true;
                            i = j;
                            continue;
                        }
                        break;
                    }
                    var s = sb.ToString();
                    if (s.EndsWith('E') || s.EndsWith("E+") || s.EndsWith("E-")) s = s.TrimEnd('+', '-').TrimEnd('E');
                    if (s == ".") s = "0";
                    o.Add(new Tok(K.Num, s));
                    continue;
                }
                if (b is >= (byte)'A' and <= (byte)'Z')
                {
                    // A name: letters and digits (spaces in it do not count), then $ or %
                    var sb = new StringBuilder();
                    while (i < t.Length)
                    {
                        byte c = t[i];
                        if (c is >= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9') { sb.Append((char)c); i++; continue; }
                        if (c == ' ')
                        {
                            int j = i;
                            while (j < t.Length && t[j] == ' ') j++;
                            if (j < t.Length && t[j] is >= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9') { i = j; continue; }
                        }
                        break;
                    }
                    if (i < t.Length && t[i] is (byte)'$' or (byte)'%') sb.Append((char)t[i++]);
                    o.Add(new Tok(K.Name, sb.ToString()));
                    continue;
                }
                o.Add(new Tok(K.Punct, ((char)b).ToString()));
                i++;
            }
            o.Add(new Tok(K.End, ""));
            return o;
        }
    }

    // ── Translating ───────────────────────────────────────────────────────
    private sealed class Translator
    {
        public int Line;
        public int FirstLine = -1;
        public readonly Dictionary<string, List<int>> Notes = new();
        private readonly Dictionary<string, (string Param, List<Tok> Body)> _fns = new();
        private readonly Dictionary<string, int> _dimmed = new();    // array → number of indexes, from Dim
        private readonly Dictionary<string, int> _used = new();      // arrays used without a Dim
        private List<Tok> _t = new();
        private int _p;

        private void Note(string what)
        {
            if (!Notes.TryGetValue(what, out var l)) Notes[what] = l = new List<int>();
            l.Add(Line);
        }

        public void PreScan(List<Tok> toks)
        {
            for (int i = 0; i < toks.Count; i++)
            {
                if (toks[i] is { Kind: K.Kw, Text: "DEF" } && i + 2 < toks.Count && toks[i + 1] is { Kind: K.Kw, Text: "FN" } && toks[i + 2].Kind == K.Name)
                {
                    // DEF FN A(X) = body
                    int j = i + 3;
                    string param = "";
                    if (j < toks.Count && toks[j].Text == "(")
                    {
                        if (j + 1 < toks.Count && toks[j + 1].Kind == K.Name) param = Short(toks[j + 1].Text);
                        while (j < toks.Count && toks[j].Text != ")") j++;
                        j++;
                    }
                    if (j < toks.Count && toks[j].Text == "=") j++;
                    var body = new List<Tok>();
                    while (j < toks.Count && toks[j].Kind != K.End && toks[j].Text != ":") body.Add(toks[j++]);
                    body.Add(new Tok(K.End, ""));
                    _fns[Short(toks[i + 2].Text)] = (param, body);
                }
                // An array used anywhere: one that never gets a Dim gets one at the start
                if (toks[i].Kind == K.Name && i + 1 < toks.Count && toks[i + 1].Text == "(" && !(i > 0 && toks[i - 1] is { Kind: K.Kw, Text: "FN" }))
                {
                    int depth = 0, commas = 1;
                    for (int k = i + 1; k < toks.Count && toks[k].Kind != K.End; k++)
                    {
                        if (toks[k].Text == "(") depth++;
                        else if (toks[k].Text == ")" && --depth == 0) break;
                        else if (toks[k].Text == "," && depth == 1) commas++;
                    }
                    UseArray(Short(toks[i].Text), commas);
                }
                if (toks[i] is { Kind: K.Kw, Text: "DIM" })
                    for (int j = i + 1; j + 1 < toks.Count && toks[j].Text != ":" && toks[j].Kind != K.End; j++)
                        if (toks[j].Kind == K.Name && toks[j + 1].Text == "(")
                        {
                            int depth = 0, commas = 1;
                            for (int k = j + 1; k < toks.Count && toks[k].Kind != K.End; k++)
                            {
                                if (toks[k].Text == "(") depth++;
                                else if (toks[k].Text == ")" && --depth == 0) break;
                                else if (toks[k].Text == "," && depth == 1) commas++;
                            }
                            _dimmed[Short(toks[j].Text)] = commas;
                        }
            }
        }

        public string AutoDims() =>
            string.Join(", ", _used.Where(u => !_dimmed.ContainsKey(u.Key)).Select(u => ArrayVar(u.Key) + "(" + string.Join(",", Enumerable.Repeat("10", u.Value)) + ")"));

        // ── Statements ───────────────────────────────────────────────────
        private Tok Peek => _t[_p];
        private Tok Next() => _t[_p++];
        private bool At(string text) => Peek.Kind != K.Str && Peek.Kind != K.End && Peek.Text == text;
        private bool AtEnd => Peek.Kind == K.End || Peek.Kind == K.Punct && Peek.Text == ":";

        private bool Accept(string text)
        {
            if (!At(text)) return false;
            _p++;
            return true;
        }

        public string Line_(List<Tok> toks)
        {
            _t = toks;
            _p = 0;
            return Statements();
        }

        // The statements to the end of the line
        private string Statements()
        {
            var o = new List<string>();
            while (Peek.Kind != K.End)
            {
                if (Accept(":")) continue;
                int start = _p;
                string s;
                try { s = Statement(); }
                catch (C64SyntaxException) { s = "C64 Syntax"; }
                if (s.Length > 0) o.Add(s);
                // An IF took the rest of the line
                if (s.StartsWith("If ", StringComparison.Ordinal)) break;
                if (!AtEnd)
                {
                    o.Add("C64 Syntax");
                    while (!AtEnd) _p++;
                }
                if (_p == start) _p++;
            }
            return string.Join(" : ", o);
        }

        private string Statement()
        {
            var t = Peek;
            if (t.Kind == K.Rem) { _p++; return "' " + C64Basic.List(t.Bytes!); }
            if (t.Kind == K.Data) { _p++; return Data(t.Bytes!); }
            if (t.Kind == K.Name) return Assign();
            if (t.Kind != K.Kw) throw new C64SyntaxException();
            _p++;
            switch (t.Text)
            {
                case "LET": return Assign();
                case "PRINT": return Print();
                case "INPUT": return Input();
                case "GET":
                    if (Accept("#"))
                    {
                        var lf = Expr();
                        Expect(",");
                        return Get(lf);
                    }
                    return Get(null);
                case "PRINT#":
                {
                    var lf = Expr();
                    return "C64 Printf " + lf + "," + PrintItems(Accept(",") || AtEnd);
                }
                case "INPUT#":
                {
                    var lf = Expr();
                    Expect(",");
                    return FileInput(lf);
                }
                case "OPEN":
                {
                    var a = Args3Plus(4);
                    return $"C64 Open {a[0]},{a.ElementAtOrDefault(1) ?? "1"},{a.ElementAtOrDefault(2) ?? "-1"},{a.ElementAtOrDefault(3) ?? "\"\""}";
                }
                case "CLOSE": return "C64 Close " + Expr();
                case "CMD":
                {
                    var lf = Expr();
                    var o = "C64 Cmd " + lf;
                    if (Accept(",")) o += " : C64 Printf " + lf + "," + PrintItems(true);
                    return o;
                }
                case "LOAD":
                {
                    var a = AtEnd ? new List<string>() : Args3Plus(3);
                    var load = $"C64 Load {a.ElementAtOrDefault(0) ?? "\"\""},{a.ElementAtOrDefault(1) ?? "1"},{a.ElementAtOrDefault(2) ?? "0"}";
                    // A LOAD in a program starts it again from its first line, with its variables
                    return load + " : " + (FirstLine >= 0 ? "Goto " + FirstLine : "End");
                }
                case "SAVE": case "VERIFY":
                {
                    var a = AtEnd ? new List<string>() : Args3Plus(3);
                    return $"C64 {(t.Text == "SAVE" ? "Save" : "Verify")} {a.ElementAtOrDefault(0) ?? "\"\""},{a.ElementAtOrDefault(1) ?? "1"},{a.ElementAtOrDefault(2) ?? "0"}";
                }
                case "IF": return If();
                case "FOR":
                {
                    var v = SimpleVar();
                    Expect("=");
                    var from = Expr();
                    Expect("TO");
                    var to = Expr();
                    var step = Accept("STEP") ? " Step " + Expr() : "";
                    return $"For {v}={from} To {to}{step}";
                }
                case "NEXT":
                {
                    if (AtEnd) return "Next";
                    var vs = new List<string> { "Next " + SimpleVar() };
                    while (Accept(",")) vs.Add("Next " + SimpleVar());
                    return string.Join(" : ", vs);
                }
                case "GOTO": return "Goto " + LineNumber();
                case "GO": Expect("TO"); return "Goto " + LineNumber();
                case "GOSUB": return "Gosub " + LineNumber();
                case "RETURN": return "Return";
                case "ON":
                {
                    var e = Expr();
                    string how = Accept("GOTO") ? "Goto" : Accept("GOSUB") ? "Gosub" : Accept("GO") && Accept("TO") ? "Goto" : throw new C64SyntaxException();
                    var targets = new List<string> { LineNumber() };
                    while (Accept(",")) targets.Add(LineNumber());
                    return $"On C64_ON({e}) {how} {string.Join(",", targets)}";
                }
                case "DIM":
                {
                    var parts = new List<string>();
                    do
                    {
                        var n = Next();
                        if (n.Kind != K.Name) throw new C64SyntaxException();
                        // DIM A: a variable without an index only makes it, which needs nothing here
                        if (!Accept("(")) continue;
                        var idx = Args();
                        parts.Add(ArrayVar(Short(n.Text)) + "(" + string.Join(",", idx) + ")");
                    } while (Accept(","));
                    return parts.Count == 0 ? "" : "Dim " + string.Join(", ", parts);
                }
                case "READ":
                {
                    var vs = new List<string> { Target() };
                    while (Accept(",")) vs.Add(Target());
                    return "Read " + string.Join(", ", vs);
                }
                case "RESTORE": return "Restore";
                case "DEF": Skip(); return "";
                case "END": return "C64 End : End";
                case "STOP": return $"C64 Stop {Line} : End";
                case "POKE": { var a = Expr(); Expect(","); return $"C64 Poke {a},{Expr()}"; }
                case "SYS": return "C64 Sys " + Expr();
                case "WAIT":
                {
                    var a = Expr(); Expect(",");
                    var m = Expr();
                    var x = Accept(",") ? Expr() : "0";
                    return $"C64 Wait {a},{m},{x}";
                }
                case "CLR": return "";
                case "RUN":
                    if (Peek.Kind == K.Num) return "Goto " + LineNumber();
                    // RUN starts again from the first line
                    return FirstLine >= 0 ? "Goto " + FirstLine : "End";
                case "NEW": return "C64 End : End";
                case "LIST": case "CONT": Skip(); return "";
                default:
                    if (Later.TryGetValue(t.Text, out var what)) { Note(what); Skip(); return ""; }
                    throw new C64SyntaxException();
            }
        }

        private void Skip()
        {
            bool q = false;
            while (Peek.Kind != K.End && (q || !At(":"))) _p++;
        }

        private void Expect(string text)
        {
            if (!Accept(text)) throw new C64SyntaxException();
        }

        private string LineNumber()
        {
            if (Peek.Kind == K.Num) return ((int)double.Parse(Next().Text, CultureInfo.InvariantCulture)).ToString(CultureInfo.InvariantCulture);
            // GOTO with no number goes to line 0, as on the C64
            return "0";
        }

        private string Assign()
        {
            var n = Peek;
            if (n.Kind != K.Name) throw new C64SyntaxException();
            // TI$ = "HHMMSS" sets the clock
            if (Short(n.Text) == "TI$" && _t[_p + 1].Text == "=") { _p += 2; return "C64 Time " + Expr(); }
            var target = Target();
            Expect("=");
            return target + "=" + Expr();
        }

        // A variable or an array's place, for = and READ
        private string Target()
        {
            var n = Next();
            if (n.Kind != K.Name) throw new C64SyntaxException();
            var name = Short(n.Text);
            if (Accept("("))
            {
                var idx = Args();
                UseArray(name, idx.Count);
                return ArrayVar(name) + "(" + string.Join(",", idx) + ")";
            }
            return Var(name);
        }

        private string SimpleVar()
        {
            var n = Next();
            if (n.Kind != K.Name) throw new C64SyntaxException();
            return Var(Short(n.Text));
        }

        // PRINT a;b,c: each thing printed, then what follows it (0: nothing, 1: a comma, 2: a new line)
        private string Print()
        {
            if (Accept("#"))
            {
                var lf = Expr();
                return "C64 Printf " + lf + "," + PrintItems(Accept(",") || AtEnd);
            }
            return "C64 Print " + PrintItems(true);
        }

        private string PrintItems(bool any)
        {
            if (!any) throw new C64SyntaxException();
            var items = new List<string>();
            int last = 2;
            while (!AtEnd)
            {
                if (Accept(";")) { if (items.Count > 0) items[^1] = items[^1][..items[^1].LastIndexOf(',')] + ",0"; else items.Add("\"\",0"); last = 0; continue; }
                if (Accept(",")) { if (items.Count > 0 && items[^1].EndsWith(",0", StringComparison.Ordinal)) items[^1] = items[^1][..^2] + ",1"; else items.Add("\"\",1"); last = 1; continue; }
                string item;
                if (Accept("TAB(")) { item = "C64_TAB(" + Expr() + ")"; Expect(")"); }
                else if (Accept("SPC(")) { item = "C64_SPC(" + Expr() + ")"; Expect(")"); }
                else item = Expr();
                items.Add(item + ",0");
                last = 2;
            }
            if (last == 2)
            {
                if (items.Count == 0) items.Add("\"\",2");
                else items[^1] = items[^1][..^2] + ",2";
            }
            return string.Join(",", items);
        }

        // OPEN 1,8,2,"NAME,S,R": up to n expressions, split at commas
        private List<string> Args3Plus(int n)
        {
            var a = new List<string> { Expr() };
            while (a.Count < n && Accept(",")) a.Add(Expr());
            return a;
        }

        // INPUT#1,a,b$: the things of a line of the file, without a prompt
        private string FileInput(string lf)
        {
            var targets = new List<string> { Target() };
            while (Accept(",")) targets.Add(Target());
            var kinds = string.Concat(targets.Select(t => t.EndsWith('$') || t.Contains("$(") ? "S" : "N"));
            var o = new List<string> { $"C64 Inputf {lf},\"{kinds}\"" };
            for (int i = 0; i < targets.Count; i++)
                o.Add(kinds[i] == 'S' ? $"{targets[i]}=C64_IN$({i},{targets[i]})" : $"{targets[i]}=C64_IN({i},{targets[i]})");
            return string.Join(" : ", o);
        }

        // INPUT "prompt";a,b$: the line is read once, then each variable takes its part (or keeps its
        // value when nothing was typed)
        private string Input()
        {
            if (Accept("#"))
            {
                var lf = Expr();
                Expect(",");
                return FileInput(lf);
            }
            string prompt = "\"\"";
            if (Peek.Kind == K.Str)
            {
                prompt = Str(Next().Bytes!);
                Expect(";");
            }
            var targets = new List<string> { Target() };
            while (Accept(",")) targets.Add(Target());
            var kinds = string.Concat(targets.Select(t => t.EndsWith('$') || t.Contains("$(") ? "S" : "N"));
            var o = new List<string> { $"C64 Input {prompt},\"{kinds}\"" };
            for (int i = 0; i < targets.Count; i++)
                o.Add(kinds[i] == 'S' ? $"{targets[i]}=C64_IN$({i},{targets[i]})" : $"{targets[i]}=C64_IN({i},{targets[i]})");
            return string.Join(" : ", o);
        }

        // GET A$ from the keyboard, GET#1,A$ from a file
        private string Get(string? lf)
        {
            var o = new List<string>();
            do
            {
                var t = Target();
                bool text = t.EndsWith('$') || t.Contains("$(");
                o.Add(lf == null
                    ? (text ? $"{t}=C64_GET$(0)" : $"{t}=C64_GETN(0)")
                    : (text ? $"{t}=C64_GETF$({lf})" : $"{t}=C64_GETFN({lf})"));
            } while (Accept(","));
            return string.Join(" : ", o);
        }

        private string If()
        {
            var cond = Expr();
            string then;
            if (Accept("GOTO")) then = "Goto " + LineNumber();
            else
            {
                Expect("THEN");
                if (Peek.Kind == K.Num) then = "Goto " + LineNumber();
                else then = Statements();
            }
            // A Then whose commands were all left out still needs something to do
            if (then.Trim().Length == 0 || then.StartsWith("'", StringComparison.Ordinal)) then = "C64__ = 0";
            // Everything after Then belongs to the IF: the rest of the line was read
            while (Peek.Kind != K.End) _p++;
            return $"If {cond} Then {then}";
        }

        private string Data(byte[] bytes)
        {
            var items = new List<string>();
            var cur = new List<byte>();
            bool q = false, quoted = false;
            void Flush()
            {
                if (quoted) items.Add(Str(cur.ToArray()));
                else
                {
                    var text = Encoding.Latin1.GetString(cur.ToArray());
                    var lead = text.TrimStart(' ');
                    var plain = lead.Replace(" ", "");
                    if (Regex.IsMatch(plain, @"^[+-]?(\d+\.?\d*|\.\d+)(E[+-]?\d+)?$"))
                        items.Add(Plain(double.Parse(plain, CultureInfo.InvariantCulture)));
                    else items.Add(Str(cur.SkipWhile(b => b == ' ').ToArray()));
                }
                cur.Clear();
                quoted = false;
            }
            foreach (var b in bytes)
            {
                if (b == 34) { q = !q; quoted = true; continue; }
                if (b == ',' && !q) { Flush(); continue; }
                if (q || !quoted) cur.Add(b);
            }
            Flush();
            return "Data " + string.Join(",", items);
        }

        // ── Expressions, by the C64's order: ^, unary -, * /, + -, comparisons, NOT, AND, OR ──
        private List<string> Args()
        {
            var a = new List<string> { Expr() };
            while (Accept(",")) a.Add(Expr());
            Expect(")");
            return a;
        }

        public string Expr() => Or();

        private string Or()
        {
            var l = And();
            while (Accept("OR")) l = $"({l} Or {And()})";
            return l;
        }

        private string And()
        {
            var l = Not();
            while (Accept("AND")) l = $"({l} And {Not()})";
            return l;
        }

        private string Not() => Accept("NOT") ? $"(Not {Not()})" : Compare();

        private string Compare()
        {
            var l = Sum();
            while (true)
            {
                string? op = null;
                if (At("<") || At(">") || At("="))
                {
                    var a = Next().Text;
                    if ((At("<") || At(">") || At("=")) && Peek.Text != a)
                    {
                        var b = Next().Text;
                        op = (a + b) switch { "<>" or "><" => "<>", "<=" or "=<" => "<=", ">=" or "=>" => ">=", _ => throw new C64SyntaxException() };
                    }
                    else op = a;
                }
                if (op == null) return l;
                l = $"({l}{op}{Sum()})";
            }
        }

        private string Sum()
        {
            var l = Product();
            while (true)
            {
                if (Accept("+")) l = $"({l}+{Product()})";
                else if (Accept("-")) l = $"({l}-{Product()})";
                else return l;
            }
        }

        private string Product()
        {
            var l = Unary();
            while (true)
            {
                if (Accept("*")) l = $"({l}*{Unary()})";
                else if (Accept("/")) l = $"({l}/{Unary()})";
                else return l;
            }
        }

        private string Unary()
        {
            if (Accept("-")) return $"(-{Unary()})";
            if (Accept("+")) return Unary();
            if (At("NOT")) return Not();
            return Power();
        }

        private string Power()
        {
            var l = Atom();
            while (Accept("^"))
            {
                // 2^-1: the power may have a sign of its own
                var r = Accept("-") ? $"(-{Atom()})" : Accept("+") ? Atom() : Atom();
                l = $"({l}^{r})";
            }
            return l;
        }

        private static readonly Dictionary<string, string> Functions = new()
        {
            ["SGN"] = "C64_SGN", ["INT"] = "C64_INT", ["ABS"] = "C64_ABS", ["FRE"] = "C64_FRE", ["POS"] = "C64_POS",
            ["SQR"] = "C64_SQR", ["RND"] = "C64_RND", ["LOG"] = "C64_LOG", ["EXP"] = "C64_EXP", ["COS"] = "C64_COS",
            ["SIN"] = "C64_SIN", ["TAN"] = "C64_TAN", ["ATN"] = "C64_ATN", ["PEEK"] = "C64_PEEK", ["LEN"] = "C64_LEN",
            ["STR$"] = "C64_STR$", ["VAL"] = "C64_VAL", ["ASC"] = "C64_ASC", ["CHR$"] = "C64_CHR$", ["LEFT$"] = "C64_LEFT$",
            ["RIGHT$"] = "C64_RIGHT$", ["MID$"] = "C64_MID$", ["USR"] = "C64_USR",
        };

        private string Atom()
        {
            var t = Next();
            switch (t.Kind)
            {
                case K.Num: return Number(t.Text);
                case K.Str: return Str(t.Bytes!);
                case K.Name:
                {
                    var name = Short(t.Text);
                    if (Accept("("))
                    {
                        var idx = Args();
                        UseArray(name, idx.Count);
                        return ArrayVar(name) + "(" + string.Join(",", idx) + ")";
                    }
                    return name switch
                    {
                        "TI" => "C64_TI(0)",
                        "TI$" => "C64_TI$(0)",
                        "ST" => "C64_ST(0)",
                        _ => Var(name),
                    };
                }
                case K.Punct when t.Text == "(":
                {
                    var e = Expr();
                    Expect(")");
                    return "(" + e + ")";
                }
                case K.Kw when t.Text == "FN":
                {
                    var n = Next();
                    if (n.Kind != K.Name) throw new C64SyntaxException();
                    Expect("(");
                    var arg = Expr();
                    Expect(")");
                    return Fn(Short(n.Text), arg);
                }
                case K.Kw when Functions.TryGetValue(t.Text, out var fn):
                {
                    Expect("(");
                    var args = Args();
                    return fn + "(" + string.Join(",", args) + ")";
                }
                case K.Kw when t.Text is "TAB(" or "SPC(":
                {
                    // Only PRINT has them; anywhere else they are a syntax error on the C64
                    throw new C64SyntaxException();
                }
            }
            throw new C64SyntaxException();
        }

        // FN A(x): the DEF FN's body, with x in the place of its variable
        private readonly HashSet<string> _inFn = new();

        private string Fn(string name, string arg)
        {
            if (!_fns.TryGetValue(name, out var def) || !_inFn.Add(name)) return "C64_UNDEF(0)";
            var saveT = _t; var saveP = _p;
            _t = def.Body.Select(tok => tok.Kind == K.Name && Short(tok.Text) == def.Param ? new Tok(K.Name, "\u0001") : tok).ToList();
            _p = 0;
            string body;
            try
            {
                body = Expr();
            }
            finally
            {
                _t = saveT; _p = saveP;
                _inFn.Remove(name);
            }
            return "(" + body.Replace(Var("\u0001"), "(" + arg + ")") + ")";
        }

        private void UseArray(string name, int dims)
        {
            if (!_used.ContainsKey(name)) _used[name] = dims;
        }

        // ── Names, numbers and strings ───────────────────────────────────
        // A variable is known by its first two letters and its sign: SCORE and SC are one
        public static string Short(string name)
        {
            char sign = name.EndsWith('$') || name.EndsWith('%') ? name[^1] : '\0';
            var core = sign != '\0' ? name[..^1] : name;
            if (core.Length > 2) core = core[..2];
            return sign != '\0' ? core + sign : core;
        }

        // Names that are words of AMOS mode or of the interpreter get a _
        private static readonly HashSet<string> Taken = new(StringComparer.OrdinalIgnoreCase)
        {
            "AT", "LN", "DO", "IF", "ON", "OR", "TO", "FN", "GO", "PI", "AS", "IS", "IN", "BY", "OF", "UP", "EQ",
            "NE", "LT", "GT", "LE", "GE",
        };

        private static string Var(string name)
        {
            if (name == "\u0001") return "C64_P__";
            if (name.EndsWith('%')) return name[..^1] + "__I";
            if (name.EndsWith('$')) return Taken.Contains(name[..^1]) ? name[..^1] + "_$" : name;
            return Taken.Contains(name) ? name + "_" : name;
        }

        private static string ArrayVar(string name) =>
            name.EndsWith('%') ? name[..^1] + "__I" : name.EndsWith('$') ? (Taken.Contains(name[..^1]) ? name[..^1] + "_$" : name) : Taken.Contains(name) ? name + "_" : name;

        private static string Number(string text)
        {
            var v = double.Parse(text, CultureInfo.InvariantCulture);
            if (v == Math.Floor(v) && Math.Abs(v) < 1e15) return ((long)v).ToString(CultureInfo.InvariantCulture);
            return Plain(v);
        }
    }

    // A number written out without a power of ten (1E20, 1E-8), which AMOS text does not have
    internal static string Plain(double v)
    {
        if (v == Math.Floor(v) && Math.Abs(v) < 1e300) return v.ToString("F0", CultureInfo.InvariantCulture);
        var s = v.ToString("0.#############################################", CultureInfo.InvariantCulture);
        return s.Contains('.') ? s : s + ".0";
    }

    // A PETSCII string as an AMOS string: the plain characters in quotes, the others as C64_CHR$
    internal static string Str(byte[] bytes)
    {
        if (bytes.Length == 0) return "\"\"";
        var parts = new List<string>();
        var sb = new StringBuilder();
        foreach (var b in bytes)
        {
            if (b is >= 32 and <= 126 && b != 34 && b != 92) { sb.Append((char)b); continue; }
            if (sb.Length > 0) { parts.Add("\"" + sb + "\""); sb.Clear(); }
            parts.Add($"C64_CHR$({b})");
        }
        if (sb.Length > 0) parts.Add("\"" + sb + "\"");
        return parts.Count == 1 ? parts[0] : "(" + string.Join("+", parts) + ")";
    }

    private sealed class C64SyntaxException : Exception;
}
