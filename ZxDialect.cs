using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AmosLikeBasic;

// Spectrum mode: a ZX Spectrum BASIC program runs on the machinery of AMOS mode, as C64 mode's do.
// Every line is tokenized as the Spectrum keeps it (ZxBasic.Tokenize) and read as the Spectrum reads
// it: a numeric variable's name may be long and have spaces in it, a string or an array is one letter,
// arrays count from 1, a string array's last size is the length of its strings, strings are cut with
// (a TO b), true is 1, functions take what follows them (SIN x*2 is (SIN x)*2), and GO TO a line that
// is not there goes to the next one. What comes out is AMOS text, line for line, that AmosDialect does
// the rest of; the Spectrum's own things become "ZX <Command>" and ZX_ functions, carried out by
// AmosRunner.ZxMode.cs on ZxMachine.
public static class ZxDialect
{
    // The first line of a program that runs in Spectrum mode
    public const string Marker = "' Spectrum mode";

    // The line after the last, where a GO TO past the end goes
    public const int EndLine = 65536;

    public static bool IsZx(string program)
    {
        foreach (var raw in program.Split('\n'))
        {
            var l = raw.Trim();
            if (l.Length == 0) continue;
            return l.StartsWith(Marker, StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    public sealed record Result(string Program, List<string> Warnings, int[] Lines);

    public static Result ToAmos(string program)
    {
        var src = program.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var tr = new Translator();
        bool capitals = ZxBasic.KeywordsInCapitals(program);
        var lines = new (int Number, List<Tok>? Toks, string Text)[src.Length];
        for (int i = 0; i < src.Length; i++)
        {
            var m = Regex.Match(src[i], @"^\s*(\d+)\s?(.*)$");
            if (m.Success && !(i == 0 && src[i].TrimStart().StartsWith('\'')))
                lines[i] = (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), Lexer.Read(ZxBasic.Tokenize(m.Groups[2].Value, capitals)), "");
            else lines[i] = (-1, null, src[i]);
        }
        tr.Numbers = lines.Where(l => l.Toks != null).Select(l => l.Number).Distinct().OrderBy(n => n).ToArray();
        foreach (var l in lines) if (l.Toks != null) tr.PreScan(l.Toks);
        foreach (var l in src)
        {
            var ma = Regex.Match(l.Trim(), @"^'\s*Spectrum arrays:\s*(.+?)\s*$", RegexOptions.IgnoreCase);
            if (!ma.Success) continue;
            foreach (Match a in Regex.Matches(ma.Groups[1].Value, @"([A-Za-z]\$)\((\d+)\)"))
                tr.StringArray(a.Groups[1].Value.ToUpperInvariant(), int.Parse(a.Groups[2].Value, CultureInfo.InvariantCulture));
        }

        var outLines = new List<string>();
        bool markerDone = false;
        for (int i = 0; i < src.Length; i++)
        {
            var (number, toks, text) = lines[i];
            if (!markerDone && src[i].Trim().Length > 0)
            {
                markerDone = true;
                if (src[i].Trim().StartsWith(Marker, StringComparison.OrdinalIgnoreCase)) { outLines.Add(AmosDialect.Marker); continue; }
            }
            if (toks == null)
            {
                var t = text.Trim();
                // A tape the program loads from (LOAD "" CODE, SCREEN$ ...), as an imported .tap had it
                var mm = Regex.Match(t, @"^'\s*Spectrum tape:\s*(.+?)\s*$", RegexOptions.IgnoreCase);
                if (mm.Success) { outLines.Add($"ZX Tape \"{mm.Groups[1].Value}\""); continue; }
                // The variables a program was saved with, and its string arrays among them
                var mv = Regex.Match(t, @"^'\s*Spectrum variables:\s*(.+?)\s*$", RegexOptions.IgnoreCase);
                if (mv.Success) { outLines.Add($"ZX Vars \"{mv.Groups[1].Value}\""); continue; }
                var ma = Regex.Match(t, @"^'\s*Spectrum arrays:\s*(.+?)\s*$", RegexOptions.IgnoreCase);
                if (ma.Success)
                {
                    // Made here so that they are arrays; the variables fill them in
                    var dims = new List<string>();
                    foreach (Match a in Regex.Matches(ma.Groups[1].Value, @"([A-Za-z]\$?)\((\d+)\)"))
                    {
                        var name = a.Groups[1].Value.ToUpperInvariant();
                        int k = int.Parse(a.Groups[2].Value, CultureInfo.InvariantCulture) - (name.EndsWith('$') ? 1 : 0);
                        if (k > 0) dims.Add("ZA_" + name + "(" + string.Join(",", Enumerable.Repeat("1", k)) + ")");
                    }
                    outLines.Add(dims.Count > 0 ? "Dim " + string.Join(", ", dims) : t);
                    continue;
                }
                // The line a tape's program starts at when it is loaded (its LINE)
                var ms = Regex.Match(t, @"^'\s*Spectrum start:\s*(\d+)\s*$", RegexOptions.IgnoreCase);
                if (ms.Success) { outLines.Add("Goto " + tr.LineAt(ms.Groups[1].Value)); continue; }
                outLines.Add(t.Length == 0 ? "" : t.StartsWith('\'') ? t : "' " + t);
                continue;
            }
            tr.Line = number;
            var body = tr.Translate(toks);
            outLines.Add(number.ToString(CultureInfo.InvariantCulture) + (body.Length == 0 ? ":" : ": " + body));
        }
        // A program that runs off its end is done: 0 OK
        outLines.Add(EndLine.ToString(CultureInfo.InvariantCulture) + ": ZX End");

        var warnings = new List<string>();
        foreach (var (what, at) in tr.Notes.OrderBy(k => k.Value[0]))
            warnings.Add($"{Describe(at)}: {what} is not in Spectrum mode yet, and is left out");
        return new Result(string.Join("\n", outLines), warnings, tr.Numbers);
    }

    private static string Describe(List<int> lines)
    {
        var d = lines.Distinct().ToList();
        return (d.Count == 1 ? "Line " : "Lines ") + string.Join(", ", d.Take(4)) + (d.Count > 4 ? " ..." : "");
    }

    // ── Tokens ────────────────────────────────────────────────────────────
    internal enum K { Kw, Num, Str, Name, Punct, Rem, End }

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
                // Colour codes in the line itself (a listing in colour): the Spectrum steps over them
                if (b is >= 16 and <= 21) { i += 2; continue; }
                if (b is 22 or 23) { i += 3; continue; }
                if (b < 32) { i++; continue; }
                if (b == 34)
                {
                    // A string; "" in it is one "
                    var s = new List<byte>();
                    int j = i + 1;
                    while (j < t.Length)
                    {
                        if (t[j] == 34)
                        {
                            if (j + 1 < t.Length && t[j + 1] == 34) { s.Add(34); j += 2; continue; }
                            break;
                        }
                        s.Add(t[j++]);
                    }
                    o.Add(new Tok(K.Str, "", s.ToArray()));
                    i = j + 1;
                    continue;
                }
                if (b == ZxBasic.TokenRem) { o.Add(new Tok(K.Rem, "", t[(i + 1)..])); break; }
                if (b == ZxBasic.NumberMark) { i += 6; continue; }
                if (b >= ZxBasic.FirstToken)
                {
                    var name = ZxBasic.Keywords[b - ZxBasic.FirstToken];
                    i++;
                    if (name == "BIN")
                    {
                        // BIN 1010: the digits after it are binary
                        while (i < t.Length && t[i] == ' ') i++;
                        long v = 0;
                        while (i < t.Length && t[i] is (byte)'0' or (byte)'1') v = v * 2 + (t[i++] - '0');
                        while (i < t.Length && t[i] is >= (byte)'0' and <= (byte)'9') i++;
                        o.Add(new Tok(K.Num, v.ToString(CultureInfo.InvariantCulture)));
                        continue;
                    }
                    o.Add(new Tok(K.Kw, name));
                    continue;
                }
                if (b is >= (byte)'0' and <= (byte)'9' || b == '.')
                {
                    var sb = new StringBuilder();
                    bool dot = false, exp = false;
                    while (i < t.Length)
                    {
                        byte c = t[i];
                        if (c is >= (byte)'0' and <= (byte)'9') { sb.Append((char)c); i++; continue; }
                        if (c == '.' && !dot && !exp) { dot = true; sb.Append('.'); i++; continue; }
                        if (c is (byte)'e' or (byte)'E' && !exp)
                        {
                            int j = i + 1;
                            var es = new StringBuilder("E");
                            if (j < t.Length && t[j] is (byte)'+' or (byte)'-') es.Append((char)t[j++]);
                            if (j < t.Length && t[j] is >= (byte)'0' and <= (byte)'9')
                            {
                                sb.Append(es);
                                exp = true;
                                i = j;
                                continue;
                            }
                        }
                        if (c == ' ') { int j = i; while (j < t.Length && t[j] == ' ') j++; if (j < t.Length && t[j] is >= (byte)'0' and <= (byte)'9') { i = j; continue; } }
                        break;
                    }
                    var s = sb.ToString();
                    if (s == ".") s = "0";
                    o.Add(new Tok(K.Num, s));
                    continue;
                }
                if (char.IsAsciiLetter((char)b))
                {
                    // A name: letters and digits, spaces in it do not count; a $ makes it a string's
                    var sb = new StringBuilder();
                    while (i < t.Length)
                    {
                        byte c = t[i];
                        if (char.IsAsciiLetterOrDigit((char)c)) { sb.Append(char.ToUpperInvariant((char)c)); i++; continue; }
                        if (c == ' ')
                        {
                            int j = i;
                            while (j < t.Length && t[j] == ' ') j++;
                            if (j < t.Length && char.IsAsciiLetterOrDigit((char)t[j])) { i = j; continue; }
                        }
                        break;
                    }
                    if (i < t.Length && t[i] == '$') { sb.Append('$'); i++; }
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
        public int[] Numbers = Array.Empty<int>();
        public readonly Dictionary<string, List<int>> Notes = new();
        private readonly Dictionary<string, (List<string> Params, List<Tok> Body)> _fns = new();
        // String arrays and their number of sizes (the last is the strings' length)
        private readonly Dictionary<string, int> _strArrays = new();
        private List<Tok> _t = new();
        private int _p;
        private List<string> _usr = new();   // the USR calls of the statement being read

        private void Note(string what)
        {
            if (!Notes.TryGetValue(what, out var l)) Notes[what] = l = new List<int>();
            l.Add(Line);
        }

        public void StringArray(string name, int dims) => _strArrays.TryAdd(name, dims);

        public void PreScan(List<Tok> toks)
        {
            for (int i = 0; i < toks.Count; i++)
            {
                if (toks[i] is { Kind: K.Kw, Text: "DEF FN" } && i + 1 < toks.Count && toks[i + 1].Kind == K.Name)
                {
                    // DEF FN a(x,y)=body
                    int j = i + 2;
                    var ps = new List<string>();
                    if (j < toks.Count && toks[j].Text == "(")
                    {
                        j++;
                        while (j < toks.Count && toks[j].Text != ")" && toks[j].Kind != K.End)
                        {
                            if (toks[j].Kind == K.Name) ps.Add(toks[j].Text);
                            j++;
                        }
                        j++;
                    }
                    if (j < toks.Count && toks[j].Text == "=") j++;
                    var body = new List<Tok>();
                    while (j < toks.Count && toks[j].Kind != K.End && toks[j].Text != ":") body.Add(toks[j++]);
                    body.Add(new Tok(K.End, ""));
                    _fns[toks[i + 1].Text] = (ps, body);
                }
                if (toks[i] is { Kind: K.Kw, Text: "DIM" } && i + 2 < toks.Count && toks[i + 1].Kind == K.Name && toks[i + 1].Text.EndsWith('$') && toks[i + 2].Text == "(")
                {
                    int depth = 0, commas = 1;
                    for (int k = i + 2; k < toks.Count && toks[k].Kind != K.End; k++)
                    {
                        if (toks[k].Text == "(") depth++;
                        else if (toks[k].Text == ")" && --depth == 0) break;
                        else if (toks[k].Text == "," && depth == 1) commas++;
                    }
                    _strArrays[toks[i + 1].Text] = commas;
                }
            }
        }

        // ── Statements ───────────────────────────────────────────────────
        private Tok Peek => _t[_p];
        private Tok Next() => _t[_p++];
        private bool At(string text) => Peek.Kind is K.Kw or K.Punct && Peek.Text == text;
        private bool AtEnd => Peek.Kind == K.End || Peek.Kind == K.Punct && Peek.Text == ":";

        private bool Accept(string text)
        {
            if (!At(text)) return false;
            _p++;
            return true;
        }

        private void Expect(string text)
        {
            if (!Accept(text)) throw new ZxSyntax();
        }

        public string Translate(List<Tok> toks)
        {
            _t = toks;
            _p = 0;
            return Statements();
        }

        private string Statements()
        {
            var o = new List<string>();
            while (Peek.Kind != K.End)
            {
                if (Accept(":")) continue;
                int start = _p;
                string s;
                var outer = _usr;
                _usr = new List<string>();
                try { s = Statement(); }
                catch (ZxSyntax) { s = "ZX Syntax"; while (Peek.Kind != K.End) _p++; }
                if (_usr.Count > 0)
                    s = string.Join(" : ", _usr.Select((u, k) => $"ZX Usr {k},{u}")) + (s.Length > 0 ? " : " + s : "");
                _usr = outer;
                if (s.Length > 0) o.Add(s);
                if (s.StartsWith("If ", StringComparison.Ordinal) || s.Contains(" : If ", StringComparison.Ordinal)) break;
                if (!AtEnd)
                {
                    o.Add("ZX Syntax");
                    while (!AtEnd) _p++;
                }
                if (_p == start) _p++;
            }
            return string.Join(" : ", o);
        }

        private static readonly Dictionary<string, int> ColourCodes = new()
        {
            ["INK"] = 16, ["PAPER"] = 17, ["FLASH"] = 18, ["BRIGHT"] = 19, ["INVERSE"] = 20, ["OVER"] = 21,
        };

        private static readonly HashSet<string> Later = new()
        {
            "CAT", "FORMAT", "MOVE", "ERASE", "OPEN #", "CLOSE #", "MERGE", "VERIFY", "LIST", "LLIST", "CONTINUE",
        };

        private string Statement()
        {
            var t = Peek;
            if (t.Kind == K.Rem) { _p++; return "' " + ZxBasic.List(t.Bytes!); }
            if (t.Kind == K.Name) return Assign();
            if (t.Kind != K.Kw) throw new ZxSyntax();
            _p++;
            if (ColourCodes.TryGetValue(t.Text, out int code)) return $"ZX Colour {code},{Num()}";
            switch (t.Text)
            {
                case "LET": return Assign();
                case "PRINT": return "ZX Print " + PrintItems(2);
                case "LPRINT": return "ZX Print " + PrintItems(3);
                case "INPUT": return Input();
                case "IF":
                {
                    var cond = Num();
                    Expect("THEN");
                    var then = Peek.Kind == K.Num ? "Goto " + LineAt(Next().Text) : Statements();
                    if (then.Trim().Length == 0 || then.StartsWith("'", StringComparison.Ordinal)) then = "ZX__ = 0";
                    while (Peek.Kind != K.End) _p++;
                    return $"If {cond}<>0 Then {then}";
                }
                case "FOR":
                {
                    var v = Var(NameOf(Next()));
                    Expect("=");
                    var from = Num();
                    Expect("TO");
                    var to = Num();
                    var step = Accept("STEP") ? " Step " + Num() : "";
                    return $"For {v}={from} To {to}{step}";
                }
                case "NEXT": return "Next " + Var(NameOf(Next()));
                case "GO TO": return "Goto " + Jump();
                case "GO SUB": return "Gosub " + Jump();
                case "RETURN": return "Return";
                case "RUN":
                    return AtEnd ? (Numbers.Length > 0 ? "Goto " + Numbers[0] : "End") : "Goto " + Jump();
                case "RESTORE":
                    return AtEnd ? "Restore" : "Restore " + Jump();
                case "STOP": return $"ZX Stop {Line} : End";
                case "NEW": return "ZX End : End";
                case "DIM": return Dim();
                case "READ":
                {
                    var o = new List<string>();
                    do o.Add(Read()); while (Accept(","));
                    return string.Join(" : ", o);
                }
                case "DATA":
                {
                    var items = new List<string>();
                    do items.Add(Constant()); while (Accept(","));
                    return "Data " + string.Join(",", items);
                }
                case "DEF FN": while (!AtEnd) _p++; return "";
                case "CLS": return "ZX Cls";
                case "BORDER": return "ZX Border " + Num();
                case "BEEP": { var d = Num(); Expect(","); return $"ZX Beep {d},{Num()}"; }
                case "PAUSE": return "ZX Pause " + Num();
                case "POKE": { var a = Num(); Expect(","); return $"ZX Poke {a},{Num()}"; }
                case "OUT": { var a = Num(); Expect(","); return $"ZX Out {a},{Num()}"; }
                case "RANDOMIZE": return "ZX Randomize " + (AtEnd ? "0" : Num());
                case "CLEAR": return "ZX Clear " + (AtEnd ? "-1" : Num());
                case "COPY": return "";
                case "PLOT": { var c = Colours(); var x = Num(); Expect(","); return $"ZX Plot {c},{x},{Num()}"; }
                case "DRAW":
                {
                    var c = Colours();
                    var x = Num(); Expect(",");
                    var y = Num();
                    return Accept(",") ? $"ZX Draw {c},{x},{y},{Num()}" : $"ZX Draw {c},{x},{y}";
                }
                case "CIRCLE":
                {
                    var c = Colours();
                    var x = Num(); Expect(",");
                    var y = Num(); Expect(",");
                    return $"ZX Circle {c},{x},{y},{Num()}";
                }
                case "SAVE":
                {
                    var name = StrExpr();
                    if (Accept("LINE")) Num();
                    else if (Accept("CODE") || Accept("SCREEN$") || Accept("DATA")) { Note("SAVE of CODE, SCREEN$ or DATA"); while (!AtEnd) _p++; return ""; }
                    return $"ZX Save {name}";
                }
                case "LOAD":
                {
                    var name = StrExpr();
                    if (Accept("SCREEN$")) return $"ZX Load {name},1,16384";
                    if (Accept("CODE"))
                    {
                        var addr = AtEnd ? "-1" : Num();
                        if (Accept(",")) Num();
                        return $"ZX Load {name},2,{addr}";
                    }
                    if (Accept("DATA")) { Note("LOAD ... DATA"); while (!AtEnd) _p++; return ""; }
                    return $"ZX Load {name},0,0";
                }
                default:
                    if (Later.Contains(t.Text)) { Note(t.Text); while (!AtEnd) _p++; return ""; }
                    throw new ZxSyntax();
            }
        }

        // The colours a PLOT, DRAW or CIRCLE starts with (PLOT INK 2;x,y), as control codes
        private string Colours()
        {
            var parts = new List<string>();
            while (Peek.Kind == K.Kw && ColourCodes.TryGetValue(Peek.Text, out int code))
            {
                _p++;
                parts.Add($"ZX_CTL$({code},{Num()})");
                if (!Accept(";")) Expect(",");
            }
            return parts.Count == 0 ? "\"\"" : string.Join("+", parts);
        }

        // GO TO, GO SUB, RUN and RESTORE: a line there, or the next one after; one worked out as the
        // program runs is found then
        private string Jump()
        {
            if (Peek.Kind == K.Num && (_t[_p + 1].Kind == K.End || _t[_p + 1].Text == ":")) return LineAt(Next().Text);
            return "ZX_LINE(" + Num() + ")";
        }

        public string LineAt(string number)
        {
            int n = (int)Math.Floor(double.Parse(number, CultureInfo.InvariantCulture));
            foreach (var l in Numbers) if (l >= n) return l.ToString(CultureInfo.InvariantCulture);
            return EndLine.ToString(CultureInfo.InvariantCulture);
        }

        private static string NameOf(Tok t) => t.Kind == K.Name ? t.Text : throw new ZxSyntax();

        // ── PRINT and INPUT ───────────────────────────────────────────────
        // PRINT's things, as AMOS arguments: the stream, then each thing (a number, or a string of
        // characters and control codes); a newline at the end unless it ends with ; , or '
        private string PrintItems(int stream)
        {
            var parts = new List<string>();
            if (Accept("#"))
            {
                stream = -1;
                parts.Add(Num());
                if (!Accept(";")) Accept(",");
            }
            bool newline = true;
            while (!AtEnd)
            {
                newline = false;
                if (Accept(";")) continue;
                if (Accept(",")) { parts.Add("ZX_CHR$(6)"); continue; }
                if (Accept("'")) { parts.Add("ZX_CHR$(13)"); continue; }
                // #0 in the middle of a PRINT: on in the lower screen
                if (Accept("#")) { parts.Add($"ZX_STREAM$({Num()})"); continue; }
                parts.Add(PrintItem() ?? throw new ZxSyntax());
                newline = true;
            }
            if (newline) parts.Add("ZX_CHR$(13)");
            return (stream >= 0 ? stream.ToString(CultureInfo.InvariantCulture) : parts[0])
                   + (parts.Count > (stream >= 0 ? 0 : 1) ? "," : "")
                   + string.Join(",", parts.Skip(stream >= 0 ? 0 : 1));
        }

        // One thing of PRINT or INPUT that is not a separator: AT, TAB, a colour, or an expression
        private string? PrintItem()
        {
            if (Accept("AT")) { var y = Num(); Expect(","); return $"ZX_AT$({y},{Num()})"; }
            if (Accept("TAB")) return $"ZX_TAB$({Num()})";
            if (Peek.Kind == K.Kw && ColourCodes.TryGetValue(Peek.Text, out int code)) { _p++; return $"ZX_CTL$({code},{Num()})"; }
            return Expr().Text;
        }

        // INPUT: what it shows (as PRINT) and what it reads, one at a time, in the lower screen
        private string Input()
        {
            var o = new List<string> { "ZX Inputstart" };
            while (!AtEnd)
            {
                if (Accept(";")) continue;
                if (Accept(",")) { o.Add("ZX Inputshow ZX_CHR$(6)"); continue; }
                if (Accept("'")) { o.Add("ZX Inputshow ZX_CHR$(13)"); continue; }
                if (Accept("#")) { Num(); continue; }
                bool line = Accept("LINE");
                if (Peek.Kind == K.Name)
                {
                    var target = Target();
                    bool text = target.Name.EndsWith('$');
                    if (line && !text) throw new ZxSyntax();
                    o.Add($"ZX Input \"{(line ? "L" : text ? "S" : "N")}\"");
                    o.Add(Store(target, text ? "ZX_INV$(0)" : "ZX_INV(0)"));
                    continue;
                }
                if (At("(")) { o.Add("ZX Inputshow " + Expr().Text); continue; }
                var item = PrintItem() ?? throw new ZxSyntax();
                o.Add("ZX Inputshow " + item);
            }
            o.Add("ZX Inputend");
            return string.Join(" : ", o);
        }

        // ── Variables ────────────────────────────────────────────────────
        // A place a value is put: a variable, an array's element, or part of a string
        private sealed record Place(string Name, List<string> Index, string? From, string? To, bool Slice);

        private Place Target()
        {
            var name = NameOf(Next());
            var index = new List<string>();
            string? from = null, to = null;
            bool slice = false;
            if (At("("))
            {
                _p++;
                // Indexes, the last of which may be a part of a string (a TO b)
                while (true)
                {
                    if (name.EndsWith('$') && (At("TO") || PeekSlice()))
                    {
                        (from, to) = Range();
                        slice = true;
                        Expect(")");
                        break;
                    }
                    index.Add(Num());
                    if (Accept(")")) break;
                    Expect(",");
                }
            }
            return new Place(name, index, from, to, slice);
        }

        // Whether the parenthesis at the cursor holds a part of a string ((TO 5), (2 TO 5)) rather than an index
        private bool SliceAfterParen()
        {
            int save = _p;
            _p++;
            try { return At("TO") || PeekSlice(); }
            finally { _p = save; }
        }

        // Whether the expression at the cursor is followed by TO (a part of a string)
        private bool PeekSlice()
        {
            int save = _p;
            try { Expr(); return At("TO"); }
            catch (ZxSyntax) { return false; }
            finally { _p = save; }
        }

        // (a TO b), (TO b), (a TO), the parentheses already read
        private (string From, string To) Range()
        {
            string from = At("TO") ? "1" : Num();
            if (!Accept("TO")) return (from, from);
            string to = At(")") ? "-1" : Num();
            return (from, to);
        }

        private string Assign()
        {
            var target = Target();
            Expect("=");
            var e = Expr();
            if (target.Name.EndsWith('$') != e.IsString) throw new ZxSyntax();
            return Store(target, e.Text);
        }

        private string Read()
        {
            var target = Target();
            return Store(target, target.Name.EndsWith('$') ? "ZX_READ$(0)" : "ZX_READ(0)", read: true);
        }

        // The statement that puts value into a place
        private string Store(Place p, string value, bool read = false)
        {
            if (read)
            {
                // READ: the next DATA item into a variable first, then where it goes
                var tmp = p.Name.EndsWith('$') ? "ZX_R$" : "ZX_R";
                return $"Read {tmp} : " + Store(p, tmp);
            }
            if (!p.Name.EndsWith('$'))
            {
                if (p.Index.Count == 0) return $"{Var(p.Name)}={value}";
                return $"{ArrayVar(p.Name)}({string.Join(",", p.Index)})={value}";
            }
            if (_strArrays.TryGetValue(p.Name, out int dims) && !(dims > 1 && p.Index.Count == 0))
            {
                // A string array: its strings are as long as its last size, filled out with spaces
                var len = LenVar(p.Name);
                int elementIndexes = dims - 1;
                var element = Element(p.Name, p.Index.Take(elementIndexes).ToList());
                if (p.Index.Count > elementIndexes)
                {
                    var ch = p.Index[elementIndexes];
                    return $"{element}=ZX_PUT$(ZX_FIX$({element},{len}),{ch},{ch},{value})";
                }
                if (p.Slice) return $"{element}=ZX_PUT$(ZX_FIX$({element},{len}),{p.From},{p.To},{value})";
                return $"{element}=ZX_FIX$({value},{len})";
            }
            var v = Var(p.Name);
            if (p.Slice) return $"{v}=ZX_PUT$({v},{p.From},{p.To},{value})";
            if (p.Index.Count == 1) return $"{v}=ZX_PUT$({v},{p.Index[0]},{p.Index[0]},{value})";
            return $"{v}={value}";
        }

        private static string Element(string name, List<string> index) =>
            index.Count == 0 ? ArrayVar(name) : ArrayVar(name) + "(" + string.Join(",", index) + ")";

        private string Dim()
        {
            var name = NameOf(Next());
            Expect("(");
            var sizes = new List<string> { Num() };
            while (Accept(",")) sizes.Add(Num());
            Expect(")");
            if (!name.EndsWith('$')) return $"Dim {ArrayVar(name)}({string.Join(",", sizes)})";
            // A string array: its last size is the strings' length
            _strArrays[name] = sizes.Count;
            var len = LenVar(name);
            var o = $"{len}={sizes[^1]}";
            if (sizes.Count == 1) return o + $" : {ArrayVar(name)}=\"\"";
            return o + $" : Dim {ArrayVar(name)}({string.Join(",", sizes.Take(sizes.Count - 1))})";
        }

        // DATA: a number or a string as the program has it
        private string Constant()
        {
            if (Peek.Kind == K.Str && (_t[_p + 1].Kind == K.End || _t[_p + 1].Text is ":" or ",")) return ZxDialect.Str(Next().Bytes!);
            // A sum in DATA (DATA 128+64+1) is worked out now; one with variables in it is not yet
            var e = Expr();
            if (e.IsString) { Note("expressions in DATA"); return "\"\""; }
            try
            {
                double d = AmosRunner.ZxVal(e.Text);
                return d == Math.Floor(d) && Math.Abs(d) < 1e15 ? ((long)d).ToString(CultureInfo.InvariantCulture) : Plain(d);
            }
            catch (ZxError)
            {
                Note("variables in DATA");
                return "0";
            }
        }

        // ── Expressions, by the Spectrum's order: OR, AND, NOT, comparisons, + -, * /, unary -, ^, functions ──
        private sealed record E(string Text, bool IsString);

        private string Num()
        {
            var e = Expr();
            if (e.IsString) throw new ZxSyntax();
            return e.Text;
        }

        private string StrExpr()
        {
            var e = Expr();
            if (!e.IsString) throw new ZxSyntax();
            return e.Text;
        }

        private E Expr() => Or();

        private E Or()
        {
            var l = And();
            while (Accept("OR"))
            {
                var r = And();
                if (r.IsString) throw new ZxSyntax();
                l = new E($"ZX_OR{(l.IsString ? "S$" : "")}({l.Text},{r.Text})", l.IsString);
            }
            return l;
        }

        private E And()
        {
            var l = NotE();
            while (Accept("AND"))
            {
                var r = NotE();
                if (r.IsString) throw new ZxSyntax();
                l = new E($"ZX_AND{(l.IsString ? "S$" : "")}({l.Text},{r.Text})", l.IsString);
            }
            return l;
        }

        private E NotE()
        {
            if (!Accept("NOT")) return Compare();
            var e = NotE();
            if (e.IsString) throw new ZxSyntax();
            return new E($"ZX_NOT({e.Text})", false);
        }

        private E Compare()
        {
            var l = Sum();
            while (true)
            {
                string? op = At("=") ? "=" : At("<") ? "<" : At(">") ? ">" : At("<=") ? "<=" : At(">=") ? ">=" : At("<>") ? "<>" : null;
                if (op == null) return l;
                _p++;
                var r = Sum();
                if (r.IsString != l.IsString) throw new ZxSyntax();
                l = new E($"(-({l.Text}{op}{r.Text}))", false);
            }
        }

        private E Sum()
        {
            var l = Product();
            while (true)
            {
                if (Accept("+"))
                {
                    var r = Product();
                    if (r.IsString != l.IsString) throw new ZxSyntax();
                    l = new E($"({l.Text}+{r.Text})", l.IsString);
                }
                else if (Accept("-"))
                {
                    var r = Product();
                    if (l.IsString || r.IsString) throw new ZxSyntax();
                    l = new E($"({l.Text}-{r.Text})", false);
                }
                else return l;
            }
        }

        private E Product()
        {
            var l = Unary();
            while (true)
            {
                string? op = Accept("*") ? "*" : Accept("/") ? "/" : null;
                if (op == null) return l;
                var r = Unary();
                if (l.IsString || r.IsString) throw new ZxSyntax();
                l = new E(op == "/" ? $"ZX_DIV({l.Text},{r.Text})" : $"({l.Text}*{r.Text})", false);
            }
        }

        private E Unary()
        {
            if (Accept("-"))
            {
                var e = Unary();
                if (e.IsString) throw new ZxSyntax();
                return new E($"(-{e.Text})", false);
            }
            if (Accept("+")) return Unary();
            return Power();
        }

        private E Power()
        {
            var l = Operand();
            while (Accept("^"))
            {
                var r = Accept("-") ? new E($"(-{Operand().Text})", false) : Operand();
                if (l.IsString || r.IsString) throw new ZxSyntax();
                l = new E($"ZX_POW({l.Text},{r.Text})", false);
            }
            return l;
        }

        private static readonly Dictionary<string, (string Fn, bool TakesString, bool GivesString)> Functions = new()
        {
            ["SIN"] = ("ZX_SIN", false, false), ["COS"] = ("ZX_COS", false, false), ["TAN"] = ("ZX_TAN", false, false),
            ["ASN"] = ("ZX_ASN", false, false), ["ACS"] = ("ZX_ACS", false, false), ["ATN"] = ("ZX_ATN", false, false),
            ["LN"] = ("ZX_LN", false, false), ["EXP"] = ("ZX_EXP", false, false), ["INT"] = ("ZX_INT", false, false),
            ["SQR"] = ("ZX_SQR", false, false), ["SGN"] = ("ZX_SGN", false, false), ["ABS"] = ("ZX_ABS", false, false),
            ["PEEK"] = ("ZX_PEEK", false, false), ["IN"] = ("ZX_IN", false, false), ["STR$"] = ("ZX_STR$", false, true),
            ["CHR$"] = ("ZX_CHR$", false, true), ["CODE"] = ("ZX_CODE", true, false), ["LEN"] = ("ZX_LEN", true, false),
            ["VAL"] = ("ZX_VAL", true, false), ["VAL$"] = ("ZX_VAL$", true, true),
        };

        // What a function takes: the next operand only (SIN x*2 is (SIN x)*2), a minus allowed in front
        private E Operand()
        {
            if (Accept("-"))
            {
                var e = Operand();
                if (e.IsString) throw new ZxSyntax();
                return new E($"(-{e.Text})", false);
            }
            if (Accept("+")) return Operand();
            return Slices(Atom());
        }

        private E Atom()
        {
            var t = Next();
            switch (t.Kind)
            {
                case K.Num: return new E(Number(t.Text), false);
                case K.Str: return new E(ZxDialect.Str(t.Bytes!), true);
                case K.Name: { _p--; return Variable(); }
                case K.Punct when t.Text == "(":
                {
                    var e = Expr();
                    Expect(")");
                    return new E("(" + e.Text + ")", e.IsString);
                }
                case K.Kw:
                    switch (t.Text)
                    {
                        case "PI": return new E("3.14159265358979", false);
                        case "RND": return new E("ZX_RND(0)", false);
                        case "INKEY$": return new E("ZX_INKEY$(0)", true);
                        case "FN": return Fn();
                        case "ATTR": case "POINT": case "SCREEN$":
                        {
                            Expect("(");
                            var a = Num(); Expect(",");
                            var b = Num(); Expect(")");
                            return t.Text switch
                            {
                                "ATTR" => new E($"ZX_ATTR({a},{b})", false),
                                "POINT" => new E($"ZX_POINT({a},{b})", false),
                                _ => new E($"ZX_SCREEN$({a},{b})", true),
                            };
                        }
                        case "USR":
                        {
                            var e = Operand();
                            if (e.IsString) return new E($"ZX_USRS({e.Text})", false);
                            // Machine code runs before the statement, a frame at a time ("ZX Usr"), and
                            // the statement gets its value
                            int k = _usr.Count;
                            _usr.Add(e.Text);
                            return new E($"ZX_USRV({k})", false);
                        }
                    }
                    if (Functions.TryGetValue(t.Text, out var f))
                    {
                        var e = Operand();
                        if (e.IsString != f.TakesString) throw new ZxSyntax();
                        return new E($"{f.Fn}({e.Text})", f.GivesString);
                    }
                    break;
            }
            throw new ZxSyntax();
        }

        // A string's parts: s(a TO b), s(n), one after another
        private E Slices(E e)
        {
            while (e.IsString && At("("))
            {
                _p++;
                var (from, to) = Range();
                Expect(")");
                e = new E($"ZX_SLICE$({e.Text},{from},{to})", true);
            }
            return e;
        }

        private E Variable()
        {
            var name = NameOf(Next());
            bool text = name.EndsWith('$');
            if (!text)
            {
                if (!At("(")) return new E(Var(name), false);
                _p++;
                var idx = new List<string> { Num() };
                while (Accept(",")) idx.Add(Num());
                Expect(")");
                return new E($"{ArrayVar(name)}({string.Join(",", idx)})", false);
            }
            // a$ without an index where the array a$ needs one is the string a$ (a program may have
            // both, one at a time, as the Spectrum lets it)
            if (_strArrays.TryGetValue(name, out int dims) && (dims == 1 || At("(") && !(dims > 1 && SliceAfterParen())))
            {
                int elementIndexes = dims - 1;
                var index = new List<string>();
                string? from = null, to = null;
                bool slice = false;
                if (elementIndexes > 0 || At("("))
                {
                    if (At("("))
                    {
                        _p++;
                        while (true)
                        {
                            if (index.Count >= elementIndexes && (At("TO") || PeekSlice())) { (from, to) = Range(); slice = true; Expect(")"); break; }
                            index.Add(Num());
                            if (Accept(")")) break;
                            Expect(",");
                        }
                    }
                }
                if (index.Count < elementIndexes) throw new ZxSyntax();
                var element = $"ZX_FIX$({Element(name, index.Take(elementIndexes).ToList())},{LenVar(name)})";
                if (index.Count > elementIndexes) { var ch = index[elementIndexes]; return Slices(new E($"ZX_SLICE$({element},{ch},{ch})", true)); }
                if (slice) return Slices(new E($"ZX_SLICE$({element},{from},{to})", true));
                return Slices(new E(element, true));
            }
            return Slices(new E(Var(name), true));
        }

        // FN a(x,y): the DEF FN's body, with the arguments in the places of its parameters
        private readonly HashSet<string> _inFn = new();

        private E Fn()
        {
            var name = NameOf(Next());
            var args = new List<E>();
            Expect("(");
            if (!At(")"))
            {
                args.Add(Expr());
                while (Accept(",")) args.Add(Expr());
            }
            Expect(")");
            if (!_fns.TryGetValue(name, out var def) || !_inFn.Add(name))
                return new E(name.EndsWith('$') ? "ZX_UNDEF$(0)" : "ZX_UNDEF(0)", name.EndsWith('$'));
            var saveT = _t; var saveP = _p;
            _t = def.Body.Select(tok => tok.Kind == K.Name && def.Params.IndexOf(tok.Text) is >= 0 and var k ? new Tok(K.Name, "\u0001" + k + (tok.Text.EndsWith('$') ? "$" : "")) : tok).ToList();
            _p = 0;
            E body;
            try { body = Expr(); }
            finally { _t = saveT; _p = saveP; _inFn.Remove(name); }
            var text = body.Text;
            for (int k = 0; k < def.Params.Count; k++)
            {
                var arg = k < args.Count ? "(" + args[k].Text + ")" : "0";
                text = text.Replace(Var("\u0001" + k + (def.Params[k].EndsWith('$') ? "$" : "")), arg);
            }
            return new E("(" + text + ")", body.IsString);
        }

        // ── Names, numbers and strings ───────────────────────────────────
        private static string Var(string name)
        {
            if (name.StartsWith('\u0001')) return "ZX_P" + name[1..].TrimEnd('$') + "__" + (name.EndsWith('$') ? "$" : "");
            return "Z_" + name;
        }

        private static string ArrayVar(string name) => "ZA_" + name;
        private static string LenVar(string name) => "ZL_" + name.TrimEnd('$');

        private static string Number(string text)
        {
            var v = double.Parse(text, CultureInfo.InvariantCulture);
            if (v == Math.Floor(v) && Math.Abs(v) < 1e15) return ((long)v).ToString(CultureInfo.InvariantCulture);
            return Plain(v);
        }
    }

    // A number written out without a power of ten, which AMOS text does not have
    internal static string Plain(double v) => C64Dialect.Plain(v);

    // A string of the Spectrum's characters as an AMOS string: the plain ones in quotes, the others
    // as ZX_CHR$
    internal static string Str(byte[] bytes)
    {
        if (bytes.Length == 0) return "\"\"";
        var parts = new List<string>();
        var sb = new StringBuilder();
        foreach (var b in bytes)
        {
            if (b is >= 32 and <= 126 && b != 34 && b != 92 && b != 96) { sb.Append((char)b); continue; }
            if (sb.Length > 0) { parts.Add("\"" + sb + "\""); sb.Clear(); }
            parts.Add($"ZX_CHR$({b})");
        }
        if (sb.Length > 0) parts.Add("\"" + sb + "\"");
        return parts.Count == 1 ? parts[0] : "(" + string.Join("+", parts) + ")";
    }

    private sealed class ZxSyntax : Exception;
}
