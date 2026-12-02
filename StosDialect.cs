using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AmosLikeBasic;

// STOS mode: a STOS BASIC program (Atari ST) runs on the machinery of AMOS mode. STOS is AMOS's
// older brother, by the same author, so most of it is AMOS already; this turns the rest into AMOS
// words, line by line (so that every line stays where it was), and AmosDialect does the rest:
//
//   - line numbers become labels ("100 print" → "100: print"), so Goto 100 and Gosub 100 work;
//   - the screens physic, logic and back, screen banks and the ST's colours ($777) become commands
//     that AmosRunner.StosMode.cs carries out ("Stos Screen Copy", "Stos Palette", ...);
//   - functions written without brackets in STOS (jleft, fire, x mouse) get them.
public static class StosDialect
{
    // The first line of a program that runs in STOS mode
    public const string Marker = "' STOS mode";

    public static bool IsStos(string program)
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

    // STOS commands that are AMOS mode's own STOS commands (AmosRunner.StosMode.cs)
    private static readonly string[] StosCommands =
    [
        "screen copy", "screen swap", "get palette", "palette", "colour", "put sprite", "set zone", "reset zone",
        "bell", "shoot", "boom", "noise", "play", "envel", "volume", "windopen", "window", "windel", "clw",
        "title", "border", "inverse", "cup", "cdown", "cleft", "cright", "paint", "polymark", "def scroll",
        "scroll", "zoom", "reduce", "appear", "default", "mode", "load", "home", "shift", "psg",
        "music off", "music freeze", "music on", "music", "tempo", "transpose", "bload", "unpack",
        "move x", "move y", "move on", "move off", "move freeze", "anim on", "anim off", "anim freeze", "anim",
        "limit sprite", "limit mouse", "square", "call",
    ];

    // STOS commands with no meaning here: the ST's desktop, keyboard, mouse pointer and editor
    private static readonly string[] StosIgnored =
    [
        "key off", "key on", "click off", "click on", "click", "curs off", "curs on", "curs", "flash off",
        "flash", "auto back", "key speed", "change mouse", "break off", "break on", "put key",
        "clear key", "fkey", "key", "menu", "follow", "language", "set mark", "clip", "priority", "under", "shade", "writing", "set curs", "hardcopy", "windmove", "windcopy", "redraw",
        "charcopy", "previous", "mnbar", "mnselect", "on menu", "off", "freeze", "unfreeze", "clear",
    ];

    // STOS commands AMOS mode does not do yet, and what they are for
    private static readonly (string Name, string What)[] StosLater =
    [
        ("get sprite", "grabbing sprites"), ("voice", "voice on and off"),
        ("bsave", "binary files"),
        ("save", "saving"), ("earc", "arcs"), ("arc", "arcs"), ("epie", "arcs"), ("pie", "arcs"), 
        ("trap", "machine code"), ("bgrab", "memory copies"),
        ("open", "files"), ("field", "files"),
        ("kill", "files"), ("rename", "files"), ("dir", "files"), ("ldir", "files"), ("mk dir", "files"),
        ("rm dir", "files"), ("run", "running other programs"), ("pack", "packing pictures"),
        ("lprint", "the printer"),
    ];

    private static readonly Regex Words = new(@"[A-Za-z_][\w]*\$?", RegexOptions.Compiled);

    public static Result ToAmos(string program)
    {
        var src = program.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var outLines = new string[src.Length];
        var later = new Dictionary<string, List<int>>();
        var extensions = new SortedDictionary<string, List<int>>();
        bool markerDone = false;
        // def fn name(a, b) = body: put in where fn name(x, y) is used
        _fns = new Dictionary<string, (string[] Params, string Body)>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in src)
            foreach (Match dm in Regex.Matches(l, @"\bdef\s+fn\s+([A-Za-z_]\w*[$#]?)\s*(?:\(([^)]*)\))?\s*=\s*([^:]*)", RegexOptions.IgnoreCase))
                _fns[dm.Groups[1].Value] = (dm.Groups[2].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), dm.Groups[3].Value.Trim());
        for (int i = 0; i < src.Length; i++)
        {
            var line = src[i];
            if (!markerDone && line.Trim().Length > 0)
            {
                markerDone = true;
                if (line.Trim().StartsWith(Marker, StringComparison.OrdinalIgnoreCase))
                {
                    outLines[i] = AmosDialect.Marker;
                    continue;
                }
            }
            var ctx = new Context(i + 1, later, extensions);
            var m = Regex.Match(line, @"^\s*(\d+)\s?(.*)$");
            if (m.Success)
            {
                var body = ConvertBody(m.Groups[2].Value, ctx);
                outLines[i] = body.Trim().Length == 0 ? m.Groups[1].Value + ":" : m.Groups[1].Value + ": " + body;
            }
            else outLines[i] = ConvertBody(line, ctx);
        }

        var warnings = new List<string>();
        foreach (var (what, lines) in later.OrderBy(k => k.Value[0]))
            warnings.Add($"{Describe(lines)}: {what} is not in STOS mode yet, and is left out");
        foreach (var (ext, lines) in extensions)
            warnings.Add($"{Describe(lines)}: STOS extension {ext} is not known, and its commands are left out");
        return new Result(string.Join("\n", outLines), warnings);
    }

    private static string Describe(List<int> lines)
    {
        var shown = string.Join(", ", lines.Distinct().Take(4));
        return (lines.Distinct().Count() == 1 ? "Line " : "Lines ") + shown + (lines.Distinct().Count() > 4 ? " ..." : "");
    }

    private sealed record Context(int Line, Dictionary<string, List<int>> Later, SortedDictionary<string, List<int>> Extensions)
    {
        public void Note(string what)
        {
            if (!Later.TryGetValue(what, out var l)) Later[what] = l = new List<int>();
            l.Add(Line);
        }

        public void Extension(string ext)
        {
            if (!Extensions.TryGetValue(ext, out var l)) Extensions[ext] = l = new List<int>();
            l.Add(Line);
        }
    }

    // The statements of a line, with an If taking the rest of the line
    private static string ConvertBody(string body, Context ctx)
    {
        var stmts = AmosDialect.SplitStatements(body);
        var result = new List<string>();
        for (int k = 0; k < stmts.Count; k++)
        {
            var st = stmts[k].Trim();
            if (st.Length == 0) continue;
            // The banks of a .BAS file, which the import keeps in the file it came from
            var bm = Regex.Match(st, @"^'\s*STOS banks:\s*(.+?)\s*$", RegexOptions.IgnoreCase);
            if (bm.Success) { result.Add($"Stos Banks \"{bm.Groups[1].Value}\""); continue; }
            if (st.StartsWith('\'') || StartsWord(st, "rem")) { result.Add("Rem" + (st.StartsWith('\'') ? st[1..] : st[3..])); break; }
            if (StartsWord(st, "if"))
            {
                var rest = string.Join(" : ", stmts.Skip(k).Select(s => s.Trim()));
                result.Add(ConvertIf(rest, ctx));
                break;
            }
            var c = ConvertStatement(st, ctx);
            if (c.Length > 0) result.Add(c);
        }
        return string.Join(" : ", result);
    }

    private static string ConvertIf(string st, Context ctx)
    {
        int th = IndexOfWord(st, "then");
        if (th < 0)
        {
            // "If c Goto 100" and "If c Else ..." are not STOS; the rest of the line is the IF's
            return "If " + Expression(st[2..].Trim(), ctx);
        }
        var cond = Expression(st[2..th].Trim(), ctx);
        var rest = st[(th + 4)..].Trim();
        int el = AmosDialect.MatchingElse(rest);
        string thenPart = el >= 0 ? rest[..el] : rest, elsePart = el >= 0 ? rest[(el + 4)..] : "";
        string Part(string p)
        {
            p = p.Trim().TrimEnd(':').Trim();
            if (Regex.IsMatch(p, @"^\d+$")) return "Goto " + p;
            return ConvertBody(p, ctx);
        }
        // A Then or Else whose commands were all left out still needs something to do
        string NotEmpty(string s) =>
            s.Trim().Length == 0 || s.TrimStart().StartsWith("Rem", StringComparison.Ordinal) ? "STOS__ = 0" : s;
        var line = "If " + cond + " Then " + NotEmpty(Part(thenPart));
        if (el >= 0) line += " Else " + NotEmpty(Part(elsePart));
        return line;
    }

    private static string ConvertStatement(string st, Context ctx)
    {
        string lower = st.ToLowerInvariant();

        var ext = Regex.Match(st, @"^Extension_([A-Z])_[0-9A-F]{2}\b");
        if (ext.Success) { ctx.Extension(ext.Groups[1].Value); return ""; }

        if (StartsWord(st, "let")) return ConvertStatement(st[3..].Trim(), ctx);
        // def fn is put in where fn is used; x mouse = n moves the mouse, which is the computer's own
        if (Regex.IsMatch(st, @"^def\s+fn\b", RegexOptions.IgnoreCase)) return "";
        if (Regex.IsMatch(st, @"^[xy]\s+mouse\s*=", RegexOptions.IgnoreCase)) return "";
        // Files: open in #1,"f" / input #1,a,b / line input #1,a$ / print #1,x / close #1
        var op = Regex.Match(st, @"^open\s+(in|out)\s*#?\s*(.+?)\s*,\s*(.+)$", RegexOptions.IgnoreCase);
        if (op.Success)
            return $"Open {Cap(op.Groups[1].Value)} {Expression(op.Groups[2].Value, ctx)}, STOS_PATH$({Expression(op.Groups[3].Value, ctx)})";
        var ip = Regex.Match(st, @"^(?:line\s+)?input\s*#\s*([^,]+),(.+)$", RegexOptions.IgnoreCase);
        if (ip.Success)
        {
            var ch = Expression(ip.Groups[1].Value, ctx);
            return string.Join(" : ", AmosDialect.SplitTopLevel(ip.Groups[2].Value, ',').Select(v => $"Input #{ch}, {Expression(v.Trim(), ctx)}"));
        }
        var pp = Regex.Match(st, @"^print\s*#\s*([^,;]+)[,;](.*)$", RegexOptions.IgnoreCase);
        if (pp.Success) return $"Print #{Expression(pp.Groups[1].Value, ctx)}, {Expression(pp.Groups[2].Value, ctx)}";
        var cl = Regex.Match(st, @"^close\s*#?\s*(.*)$", RegexOptions.IgnoreCase);
        if (cl.Success) return cl.Groups[1].Value.Trim().Length == 0 ? "Close__All" : "Close " + Expression(cl.Groups[1].Value, ctx);
        var qw = Regex.Match(st, @"^qwindow\s+(.+)$", RegexOptions.IgnoreCase);
        if (qw.Success) return "Stos Window " + Expression(qw.Groups[1].Value, ctx);
        if (Regex.IsMatch(lower, @"^scroll\s+(on|off)$")) return "";
        // Machine code: dreg(n)=x and areg(n)=x set the registers call starts with
        var rg = Regex.Match(st, @"^(dreg|areg)\s*\((.+?)\)\s*=\s*(.+)$", RegexOptions.IgnoreCase);
        if (rg.Success)
            return $"Stos {Cap(rg.Groups[1].Value)} {Expression(rg.Groups[2].Value, ctx)},{Expression(rg.Groups[3].Value, ctx)}";
        // copy start,end to destination; fill start to end,pattern
        var cp = Regex.Match(st, @"^copy\s+(.+?)\s+to\s+(.+)$", RegexOptions.IgnoreCase);
        if (cp.Success) return $"Stos Copy {Expression(cp.Groups[1].Value, ctx)},{Expression(cp.Groups[2].Value, ctx)}";
        var fl = Regex.Match(st, @"^fill\s+(.+?)\s+to\s+(.+)$", RegexOptions.IgnoreCase);
        if (fl.Success) return $"Stos Fill {Expression(fl.Groups[1].Value, ctx)},{Expression(fl.Groups[2].Value, ctx)}";
        if (Regex.IsMatch(lower, @"^shift\s+off$")) return "Stos Shift 0";
        // bset, bclr and bchg change a bit of a variable; rol and ror turn it round
        var bm = Regex.Match(st, @"^(bset|bclr|bchg|rol|ror)(?:\.[bwl])?\s+(.+?)\s*,\s*([A-Za-z_]\w*(?:\s*\(.*\))?)$", RegexOptions.IgnoreCase);
        if (bm.Success)
        {
            var n = Expression(bm.Groups[2].Value, ctx);
            var v = Expression(bm.Groups[3].Value, ctx);
            return bm.Groups[1].Value.ToLowerInvariant() switch
            {
                "bset" => $"{v} = {v} Or STOS_BIT({n})",
                "bclr" => $"{v} = {v} And Not STOS_BIT({n})",
                "bchg" => $"{v} = {v} Xor STOS_BIT({n})",
                "rol" => $"{v} = STOS_ROL({v},{n})",
                _ => $"{v} = STOS_ROL({v},-({n}))",
            };
        }
        var inv = Regex.Match(lower, @"^inverse\s+(on|off)$");
        if (inv.Success) return "Stos Inverse " + (inv.Groups[1].Value == "on" ? "1" : "0");

        // The screens: logic=back, physic=logic, back=physic
        var sm = Regex.Match(st, @"^(logic|physic|back)\s*=\s*(.+)$", RegexOptions.IgnoreCase);
        if (sm.Success) return $"Stos Set {Cap(sm.Groups[1].Value)} {Expression(sm.Groups[2].Value, ctx)}";

        // screen$(s, x, y) = a$ puts a block grabbed with screen$ back on a screen
        var sp = Regex.Match(st, @"^screen\$\s*\((.*)\)\s*=\s*(.+)$", RegexOptions.IgnoreCase);
        if (sp.Success) return $"Stos Screen Put {Expression(sp.Groups[1].Value, ctx)},{Expression(sp.Groups[2].Value, ctx)}";

        // reserve as screen n / as datascreen n; reserve as work / as data stay AMOS's
        var rs = Regex.Match(st, @"^reserve\s+as\s+(?:data)?screen\s+(.+)$", RegexOptions.IgnoreCase);
        if (rs.Success) return "Stos Reserve Screen " + Expression(rs.Groups[1].Value, ctx);
        var rw = Regex.Match(st, @"^reserve\s+as\s+(work|data)\s+(.+)$", RegexOptions.IgnoreCase);
        if (rw.Success) return $"Reserve As {Cap(rw.Groups[1].Value)} {Expression(rw.Groups[2].Value, ctx)}";

        // fade n to s fades to the colours of a screen
        var ft = Regex.Match(st, @"^fade\s+(.+?)\s+to\s+(.+)$", RegexOptions.IgnoreCase);
        if (ft.Success) return $"Stos Fade To {Expression(ft.Groups[1].Value, ctx)},{Expression(ft.Groups[2].Value, ctx)}";
        if (StartsWord(st, "fade")) return "Stos Fade " + Expression(st[4..].Trim(), ctx);

        // print using "###";a prints a (the format is left out)
        var pu = Regex.Match(st, @"^print\s+using\s+(""[^""]*""|[A-Za-z_]\w*\$)\s*;\s*(.*)$", RegexOptions.IgnoreCase);
        if (pu.Success) return "Print " + Expression(pu.Groups[2].Value, ctx);

        // cls physic / cls back,colour,x1,y1 to x2,y2
        if (StartsWord(st, "cls"))
            return st.Trim().Length == 3 ? "Stos Cls" : "Stos Cls " + Expression(st[3..].Trim(), ctx);
        if (Regex.IsMatch(lower, @"^rbox\b")) return "Box " + Expression(st[4..].Trim(), ctx);
        if (Regex.IsMatch(lower, @"^rbar\b")) return "Bar " + Expression(st[4..].Trim(), ctx);

        foreach (var w in StosIgnored)
            if (StartsPhrase(lower, w)) return "";
        foreach (var (name, what) in StosLater)
            if (StartsPhrase(lower, name)) { ctx.Note(what); return ""; }
        foreach (var c in StosCommands.OrderByDescending(c => c.Length))
            if (StartsPhrase(lower, c) && !Regex.IsMatch(lower[c.Length..], @"^\s*="))
            {
                var args = st[c.Length..].Trim();
                return ("Stos " + Cap(c) + " " + Expression(args, ctx)).TrimEnd();
            }
        if (StartsWord(st, "sprite") && !Regex.IsMatch(lower, @"^sprite\s+off\b"))
            return "Stos Sprite " + Expression(st[6..].Trim(), ctx);

        // An assignment, or an AMOS command: the expressions are made AMOS's
        return Expression(st, ctx);
    }

    // ── Expressions: the words that differ ────────────────────────────────
    private static readonly (string From, string To)[] Values =
    [
        ("default physic", "1048576"), ("default logic", "1048576"), ("default back", "1114112"),
        ("x mouse", "STOS_XMOUSE(0)"), ("y mouse", "STOS_YMOUSE(0)"), ("physic", "STOS_PHYSIC(0)"),
        ("logic", "STOS_LOGIC(0)"), ("back", "STOS_BACK(0)"), ("xcurs", "STOS_XCURS(0)"),
        ("ycurs", "STOS_YCURS(0)"), ("free", "100000"), ("pi", "3.14159265358979"), ("mode", "STOS_MODE(0)"),
        ("dir next$", "STOS_DIRNEXT$(0)"), ("errn", "0"), ("errl", "0"), ("drive", "0"), ("language", "0"), ("accnb", "0"),
    ];

    [ThreadStatic] private static Dictionary<string, (string[] Params, string Body)>? _fns;

    private static readonly string[] NoBrackets = ["jleft", "jright", "jup", "jdown", "fire", "joy"];

    private static readonly (string From, string To)[] Functions =
    [
        ("zone", "STOS_ZONE"), ("collide", "STOS_COLLIDE"), ("screen$", "STOS_SCREENGET"), ("movon", "STOS_MOVON"),
        ("start", "STOS_START"), ("length", "STOS_LENGTH"), ("flip$", "STOS_FLIP$"), ("colour", "STOS_COLOUR"),
        ("deg", "STOS_DEG"), ("rad", "STOS_RAD"), ("tab", "STOS_TAB"), ("hunt", "STOS_HUNT"), ("varptr", "0*"),
        ("dir first$", "STOS_DIRFIRST$"), ("dir next$", "STOS_DIRNEXT$"), ("detect", "STOS_DETECT"), ("dreg", "STOS_DREG"), ("areg", "STOS_AREG"), ("psg", "STOS_PSG"), ("xgraphic", "STOS_XGRAPHIC"),
        ("ygraphic", "STOS_YGRAPHIC"), ("lof", "STOS_LOF"), ("xtext", "STOS_XTEXT"), ("ytext", "STOS_YTEXT"),
    ];

    private static string Expression(string text, Context ctx)
    {
        var sb = new StringBuilder();
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '"')
            {
                int j = text.IndexOf('"', i + 1);
                if (j < 0) j = text.Length - 1;
                sb.Append(text, i, j - i + 1);
                i = j + 1;
                continue;
            }
            if ((char.IsLetter(c) || c == '_') && (i == 0 || !IsIdent(text[i - 1])))
            {
                string rest = text[i..];
                var ext = Regex.Match(rest, @"^Extension_([A-Z])_[0-9A-F]{2}\b");
                if (ext.Success)
                {
                    ctx.Extension(ext.Groups[1].Value);
                    sb.Append(Regex.IsMatch(rest[ext.Length..], @"^\s*\(") ? "0*" : "0");
                    i += ext.Length;
                    continue;
                }
                bool done = false;
                var fnm = Regex.Match(rest, @"^fn\s+([A-Za-z_]\w*[$#]?)\s*", RegexOptions.IgnoreCase);
                if (fnm.Success && _fns != null && _fns.TryGetValue(fnm.Groups[1].Value, out var def))
                {
                    int j = i + fnm.Length;
                    var args = new List<string>();
                    if (j < text.Length && text[j] == '(')
                    {
                        int close = Close(text, j);
                        args = AmosDialect.SplitTopLevel(text[(j + 1)..close], ',');
                        j = close + 1;
                    }
                    var body = def.Body;
                    for (int k = 0; k < def.Params.Length; k++)
                        body = Regex.Replace(body, @"(?<![\w$#])" + Regex.Escape(def.Params[k]) + @"(?![\w$#])", "\u0001" + k + "\u0002", RegexOptions.IgnoreCase);
                    for (int k = 0; k < def.Params.Length; k++)
                        body = body.Replace("\u0001" + k + "\u0002", "(" + (k < args.Count ? args[k].Trim() : "0") + ")");
                    sb.Append('(').Append(Expression(body, ctx)).Append(')');
                    i = j;
                    continue;
                }
                foreach (var (from, to) in Values)
                    if (MatchesWord(rest, from) && !Regex.IsMatch(rest[from.Length..], @"^\s*\("))
                    {
                        sb.Append(to); i += from.Length; done = true; break;
                    }
                if (done) continue;
                foreach (var w in NoBrackets)
                    if (MatchesWord(rest, w) && !Regex.IsMatch(rest[w.Length..], @"^\s*\("))
                    {
                        sb.Append(w).Append("(1)"); i += w.Length; done = true; break;
                    }
                if (done) continue;
                foreach (var (from, to) in Functions)
                    if (MatchesWord(rest, from) && Regex.IsMatch(rest[from.Length..], @"^\s*\("))
                    {
                        // screen$(s, x1, y1 To x2, y2): the To becomes a comma
                        int open = text.IndexOf('(', i + from.Length);
                        int close = Close(text, open);
                        var inner = text[(open + 1)..close];
                        inner = Regex.Replace(inner, @"\bto\b", ",", RegexOptions.IgnoreCase);
                        if (to == "STOS_LOF") inner = inner.Replace("#", "");
                        sb.Append(to).Append('(').Append(Expression(inner, ctx)).Append(')');
                        i = close + 1;
                        done = true;
                        break;
                    }
                if (done) continue;
                var m = Words.Match(text, i);
                sb.Append(m.Value);
                i += m.Length;
                continue;
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    private static int Close(string s, int open)
    {
        int depth = 0;
        bool q = false;
        for (int i = open; i < s.Length; i++)
        {
            if (s[i] == '"') q = !q;
            if (q) continue;
            if (s[i] == '(') depth++;
            else if (s[i] == ')' && --depth == 0) return i;
        }
        return s.Length - 1;
    }

    // ── Text helpers ──────────────────────────────────────────────────────
    private static bool IsIdent(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static bool MatchesWord(string text, string word)
    {
        if (text.Length < word.Length || !text.StartsWith(word, StringComparison.OrdinalIgnoreCase)) return false;
        if (text.Length == word.Length) return true;
        char next = text[word.Length];
        if (word.EndsWith('$') || word.EndsWith('#')) return !IsIdent(next);
        return !IsIdent(next) && next != '$' && next != '#';
    }

    private static bool StartsWord(string st, string word) => MatchesWord(st, word);

    private static bool StartsPhrase(string lower, string phrase)
    {
        if (!MatchesWord(lower, phrase)) return false;
        // "key" alone, but not "key$" or a variable called keys
        return true;
    }

    private static int IndexOfWord(string s, string word)
    {
        bool q = false;
        for (int i = 0; i + word.Length <= s.Length; i++)
        {
            if (s[i] == '"') q = !q;
            if (q) continue;
            if ((i == 0 || !IsIdent(s[i - 1])) && MatchesWord(s[i..], word)) return i;
        }
        return -1;
    }

    private static string Cap(string s) =>
        string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant()));
}
