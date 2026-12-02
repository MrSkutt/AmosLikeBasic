using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AmosLikeBasic;

// AMOS mode, part 1: an AMOS Professional program is turned into the statements the interpreter
// runs, just before it runs. What the user sees and saves stays AMOS. Most AMOS commands become
// "AMOS <COMMAND> arguments", which AmosRunner.AmosMode.cs carries out on the AMOS screens of
// AmosMachine; the language itself (loops, IF, procedures) becomes ours. Every line made is mapped
// back to the AMOS line it came from, for error messages and the debugger.
public static class AmosDialect
{
    // The first line of a program that runs in AMOS mode
    public const string Marker = "' AMOS mode";

    public static bool IsAmos(string program)
    {
        foreach (var raw in program.Split('\n'))
        {
            var l = raw.Trim();
            if (l.Length == 0) continue;
            return l.StartsWith(Marker, StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    public sealed record Result(string[] Lines, int[] Origin, List<string> Warnings);

    // Commands that do something on the Amiga's hardware or editor that has no meaning here
    private static readonly string[] Ignored =
    [
        "set buffer", "hide on", "hide", "show on", "show", "flash off", "flash", "curs off", "curs on",
        "close editor", "close workbench", "double buffer", "autoback", "screen swap", "bob update off",
        "bob update on", "bob update", "bob clear", "bob draw", "limit bob", "blitter wait", "update off",
        "update on", "update every", "update", "sprite update off", "sprite update on", "sprite update",
        "auto view on", "auto view off", "view", "set bob", "gr writing", "writing", "amos to front",
        "amos to back", "amos lock", "amos unlock", "break off", "break on", "multi wait", "led on",
        "led off", "synchro off", "synchro on", "synchro", "set sprite buffer", "set double precision",
        "screen to front", "screen to back", "blitter copy limit", "mouse limit", "change mouse",
        "freeze", "unfreeze", "close", "set font", "set paint", "set pattern", "set line", "set tempras",
    ];

    // Commands that change the Amiga's hardware directly, which AMOS mode cannot do (yet)
    private static readonly string[] Unsupported =
    [
        "execall", "bload", "bsave", "shift up", "shift down", "shift off", "blitter copy",
        "screen clone", "make mask", "spack", "pack", "sam play", "sam raw", "sam loop on", "sam loop off",
        "sam bank", "boom", "shoot", "bell", "play", "voice", "led", "say", "noise",
        "set rainbow off", "ham", "zoom", "appear", "get palette", "save", "dual priority",
    ];

    // AMOS commands carried out by AmosRunner.AmosMode.cs; " To " in their arguments becomes ","
    private static readonly string[] Commands =
    [
        "screen open", "screen close", "screen display", "screen offset", "screen copy", "screen hide",
        "screen show", "load iff", "get bob", "paste bob", "bob off", "bob", "hot spot", "sprite off",
        "sprite", "set rainbow", "rainbow del", "rainbow", "blitter clear", "blitter fill", "turbo draw",
        "turbo plot", "track load", "track play", "track stop", "track loop on", "track loop off",
        "pt play", "pt stop", "pt volume", "music stop", "music", "draw to", "draw", "box", "bar",
        "circle", "ellipse", "polygon", "polyline", "plot", "text", "centre", "locate", "home",
        "cls", "pen", "paper", "ink", "colour", "palette", "screen", "wait key", "wait", "randomize",
        "degree", "radian", "print", "get image", "paste image", "default palette", "cline", "dual playfield",
        "f paste bob", "f paste icon", "paste icon", "get icon palette", "get sprite palette", "get icon",
        "load", "unpack", "fade", "sort", "reserve as chip work", "reserve as work", "reserve as chip data",
        "reserve as data", "erase", "poke", "doke", "loke", "amal on", "amal off", "amal freeze", "amal",
        "channel", "copper off", "copper on", "cop movel", "cop move", "cop wait", "cop swap", "cop reset",
        // STOS mode's own (StosDialect, AmosRunner.StosMode.cs)
        "stos mode", "stos default", "stos cls", "stos screen copy", "stos screen swap", "stos set logic",
        "stos set physic", "stos set back", "stos reserve screen", "stos screen put", "stos banks", "stos load",
        "stos get palette", "stos palette", "stos colour", "stos fade to", "stos fade", "stos sprite",
        "stos put sprite", "stos set zone", "stos reset zone", "stos bell", "stos shoot", "stos boom",
        "stos volume", "stos envel", "stos noise", "stos play", "stos home", "stos inverse", "stos cup",
        "stos cdown", "stos cleft", "stos cright", "stos windopen", "stos window", "stos windel", "stos clw",
        "stos title", "stos border", "stos paint", "stos polymark", "stos def scroll", "stos scroll",
        "stos zoom", "stos reduce", "stos appear", "stos shift", "stos psg", "stos music off", "stos music freeze",
        "stos music on", "stos music", "stos tempo", "stos transpose", "stos bload", "stos unpack",
        "stos move x", "stos move y", "stos move on", "stos move off", "stos move freeze", "stos anim on",
        "stos anim off", "stos anim freeze", "stos anim", "stos limit sprite", "stos limit mouse", "stos square",
        "stos dreg", "stos areg", "stos call", "stos copy", "stos fill",
        // C64 mode's own (C64Dialect, AmosRunner.C64Mode.cs)
        "c64 print", "c64 input", "c64 poke", "c64 sys", "c64 wait", "c64 time", "c64 end", "c64 stop", "c64 syntax", "c64 memory",
        "c64 printf", "c64 inputf", "c64 open", "c64 close", "c64 cmd", "c64 load", "c64 save", "c64 verify",
        // Spectrum mode's own (ZxDialect, AmosRunner.ZxMode.cs)
        "zx print", "zx inputstart", "zx inputshow", "zx inputend", "zx input", "zx cls", "zx colour", "zx border",
        "zx plot", "zx draw", "zx circle", "zx beep", "zx pause", "zx poke", "zx out", "zx randomize", "zx stop",
        "zx end", "zx syntax", "zx clear", "zx save", "zx tape", "zx load", "zx vars", "zx usr",
    ];

    private static readonly (string Phrase, int Kind)[] AllKeywords =
        Commands.Select(k => (k, 0)).Concat(Ignored.Select(k => (k, 1))).Concat(Unsupported.Select(k => (k, 2)))
            .OrderByDescending(k => k.Item1.Length).ToArray();

    private static readonly Regex HexOrBin = new(@"(?<![\w$#%])\$([0-9A-Fa-f]+)|(?<![\w$#%)])%([01]+)\b", RegexOptions.Compiled);

    public static Result Translate(string program)
    {
        var src = program.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var lines = new List<string>();
        var origin = new List<int>();
        var warnings = new List<string>();

        var arrays = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var procs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var globals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        PreScan(src, arrays, procs, globals);

        _unsupportedUsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var loops = new Stack<string>();
        var procLocals = new Dictionary<int, List<string>>();
        FindProcLocals(src, arrays, procs, globals, procLocals);

        for (int i = 0; i < src.Length; i++)
        {
            int lineNo = i + 1;
            var stmts = SplitStatements(src[i]);
            void Emit(string s) { lines.Add(s); origin.Add(lineNo); }
            if (stmts.Count == 0) { Emit(""); continue; }

            for (int k = 0; k < stmts.Count; k++)
            {
                var st = stmts[k].Trim();
                if (st.Length == 0) continue;

                // "If c : a : b : End If" on one line is an IF with the statements after THEN
                if (StartsWord(st, "if") && IndexOfWord(st, "then") < 0)
                {
                    int endIf = -1;
                    for (int j = k + 1; j < stmts.Count; j++)
                        if (Regex.IsMatch(stmts[j].Trim(), @"^end\s*if$", RegexOptions.IgnoreCase)) { endIf = j; break; }
                    if (endIf > 0)
                    {
                        var body = stmts.Skip(k + 1).Take(endIf - k - 1)
                            .Select(s => TranslateStatement(s.Trim(), lineNo, arrays, procs, loops, warnings))
                            .Where(s => s.Length > 0);
                        Emit("IF " + Expr(st[2..].Trim(), arrays) + " THEN " + string.Join(" : ", body));
                        k = endIf;
                        continue;
                    }
                }

                // "If c Then a : b" – everything after Then on the line belongs to the IF
                if (StartsWord(st, "if") && IndexOfWord(st, "then") >= 0 && k + 1 < stmts.Count)
                {
                    st = string.Join(" : ", stmts.Skip(k).Select(x => x.Trim()));
                    k = stmts.Count;
                }

                foreach (var outLine in TranslateStatement(st, lineNo, arrays, procs, loops, warnings).Split('\n'))
                    Emit(outLine);

                // The variables a procedure makes are its own, as in AMOS
                if (StartsWord(st, "procedure") && procLocals.TryGetValue(i, out var locals) && locals.Count > 0)
                    Emit("LOCAL " + string.Join(", ", locals));
            }
        }
        foreach (var f in _unsupportedUsed)
            warnings.Add($"{Capitalise(f.ToLowerInvariant())}() reads the Amiga's memory, which AMOS mode does not have: it gives 0");
        _unsupportedUsed = null;
        return new Result(lines.ToArray(), origin.ToArray(), warnings);
    }

    // ── Before translating: arrays, procedures and global variables ──────
    private static void PreScan(string[] src, HashSet<string> arrays, HashSet<string> procs, HashSet<string> globals)
    {
        foreach (var line in src)
            foreach (var raw in SplitStatements(line))
            {
                var st = raw.Trim();
                if (StartsWord(st, "dim"))
                    foreach (Match m in Regex.Matches(st[3..], @"([A-Za-z_][\w]*[$#]?)\s*\("))
                        arrays.Add(m.Groups[1].Value);
                else if (StartsWord(st, "procedure"))
                {
                    var m = Regex.Match(st, @"^procedure\s+([A-Za-z_][\w]*)", RegexOptions.IgnoreCase);
                    if (m.Success) procs.Add(m.Groups[1].Value);
                }
                else if (StartsWord(st, "global"))
                    foreach (var name in st[6..].Split(','))
                        globals.Add(Regex.Replace(name.Trim(), @"\(\s*\)$", ""));
            }
    }

    // In AMOS the variables of a procedure are its own unless they are Global or Shared
    private static void FindProcLocals(string[] src, HashSet<string> arrays, HashSet<string> procs,
        HashSet<string> globals, Dictionary<int, List<string>> result)
    {
        for (int i = 0; i < src.Length; i++)
        {
            var first = SplitStatements(src[i]).FirstOrDefault()?.Trim() ?? "";
            if (!StartsWord(first, "procedure")) continue;
            var pm = Regex.Match(first, @"\[(.*)\]");
            var parms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (pm.Success) foreach (var p in pm.Groups[1].Value.Split(',')) parms.Add(p.Trim());
            var shared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var assigned = new List<string>();
            for (int j = i + 1; j < src.Length; j++)
            {
                var stmts = SplitStatements(src[j]);
                if (stmts.Any(s => Regex.IsMatch(s.Trim(), @"^end\s*proc", RegexOptions.IgnoreCase))) break;
                foreach (var raw in stmts)
                {
                    var st = raw.Trim();
                    if (StartsWord(st, "shared"))
                    {
                        foreach (var n in st[6..].Split(',')) shared.Add(Regex.Replace(n.Trim(), @"\(\s*\)$", ""));
                        continue;
                    }
                    string? name = null;
                    var am = Regex.Match(st, @"^([A-Za-z_][\w]*[$#]?)\s*=");
                    if (am.Success) name = am.Groups[1].Value;
                    var fm = Regex.Match(st, @"^(?:for|add|inc|dec|input|line input)\s+([A-Za-z_][\w]*[$#]?)\b", RegexOptions.IgnoreCase);
                    if (fm.Success) name = fm.Groups[1].Value;
                    if (name != null && !IsKeywordStart(name) && !arrays.Contains(name) && !assigned.Contains(name, StringComparer.OrdinalIgnoreCase))
                        assigned.Add(name);
                    var rm = Regex.Match(st, @"^read\s+(.*)$", RegexOptions.IgnoreCase);
                    if (rm.Success)
                        foreach (var n in rm.Groups[1].Value.Split(','))
                        {
                            var v = n.Trim();
                            if (Regex.IsMatch(v, @"^[A-Za-z_][\w]*[$#]?$") && !assigned.Contains(v, StringComparer.OrdinalIgnoreCase)) assigned.Add(v);
                        }
                }
            }
            result[i] = assigned
                .Where(n => !parms.Contains(n) && !shared.Contains(n) && !globals.Contains(n))
                .Select(n => VarName(n)).ToList();
        }
    }

    private static bool IsKeywordStart(string name) =>
        name.Equals("timer", StringComparison.OrdinalIgnoreCase) || name.Equals("rain", StringComparison.OrdinalIgnoreCase);

    // ── One statement ─────────────────────────────────────────────────────
    private static string TranslateStatement(string st, int lineNo, HashSet<string> arrays, HashSet<string> procs,
        Stack<string> loops, List<string> warnings)
    {
        if (st.Length == 0) return "";
        // The banks a .amos file had with it, saved next to it when it was imported
        {
            var bm = Regex.Match(st, @"^'\s*AMOS banks:\s*(.+?)\s*$", RegexOptions.IgnoreCase);
            if (bm.Success) return $"AMOS LOAD \"{bm.Groups[1].Value}\"";
        }
        if (st.StartsWith('\'') || StartsWord(st, "rem")) return "";
        // Commands of extensions this program uses that are not known
        if (Regex.IsMatch(st, @"^Extension_\d+_[0-9A-F]{4}\b"))
        {
            warnings.Add($"Line {lineNo}: {st.Split(' ')[0]} is an extension command that AMOS mode does not know, and is left out");
            return "";
        }
        string lower = st.ToLowerInvariant();

        // Labels
        if (Regex.IsMatch(st, @"^[A-Za-z_][\w]*:$") || Regex.IsMatch(st, @"^\d+$")) return st.TrimEnd(':') + ":";

        // IF ... THEN ... [ELSE ...] on one line
        if (StartsWord(st, "if"))
        {
            int th = IndexOfWord(st, "then");
            if (th < 0) return "IF " + Expr(st[2..].Trim(), arrays) + " THEN";
            var cond = st[2..th].Trim();
            var rest = st[(th + 4)..].Trim();
            int el = MatchingElse(rest);
            string thenPart = el >= 0 ? rest[..el] : rest, elsePart = el >= 0 ? rest[(el + 4)..] : "";
            // An If inside the Then or the Else: a block, so that its own Then and Else stay its own
            if (SplitStatements(thenPart).Concat(SplitStatements(elsePart)).Any(x => StartsWord(x.Trim(), "if")))
            {
                IEnumerable<string> Body(string p)
                {
                    p = p.Trim().TrimEnd(':').Trim();
                    if (Regex.IsMatch(p, @"^\d+$")) { yield return "GOTO " + p; yield break; }
                    var parts = SplitStatements(p);
                    for (int k = 0; k < parts.Count; k++)
                    {
                        var s = parts[k].Trim();
                        var t = StartsWord(s, "if")
                            ? TranslateStatement(string.Join(" : ", parts.Skip(k).Select(x => x.Trim())), lineNo, arrays, procs, loops, warnings)
                            : TranslateStatement(s, lineNo, arrays, procs, loops, warnings);
                        foreach (var l in t.Split('\n')) if (l.Length > 0) yield return l;
                        if (StartsWord(s, "if")) yield break;
                    }
                }
                var block = new List<string> { "IF " + Expr(cond, arrays) + " THEN" };
                block.AddRange(Body(thenPart));
                if (el >= 0) { block.Add("ELSE"); block.AddRange(Body(elsePart)); }
                block.Add("END IF");
                return string.Join("\n", block);
            }
            string Part(string p)
            {
                p = p.Trim();
                // "Then 100" jumps to a line or label
                if (Regex.IsMatch(p, @"^\d+$")) return "GOTO " + p;
                return string.Join(" : ", SplitStatements(p).Select(s => TranslateStatement(s.Trim(), lineNo, arrays, procs, loops, warnings).Replace("\n", " : ")).Where(s => s.Length > 0));
            }
            var line = "IF " + Expr(cond, arrays) + " THEN " + Part(thenPart);
            if (el >= 0) line += " ELSE " + Part(elsePart);
            return line;
        }
        if (Regex.IsMatch(lower, @"^else\s+if\b")) return "ELSE IF " + Expr(Regex.Replace(st, @"^else\s+if", "", RegexOptions.IgnoreCase).Trim(), arrays) + " THEN";
        if (lower == "else") return "ELSE";
        // "Else VX=0": the statements after Else are on lines of their own
        if (StartsWord(st, "else"))
            return "ELSE\n" + string.Join("\n", SplitStatements(st[4..]).Select(x => TranslateStatement(x.Trim(), lineNo, arrays, procs, loops, warnings)));
        if (Regex.IsMatch(lower, @"^end\s*if$")) return "END IF";

        // Loops
        if (StartsWord(st, "for")) { loops.Push("FOR"); return "FOR " + Expr(st[3..].Trim(), arrays); }
        if (StartsWord(st, "next")) { if (loops.Count > 0 && loops.Peek() == "FOR") loops.Pop(); return ("NEXT " + VarName(st[4..].Trim())).TrimEnd(); }
        if (StartsWord(st, "repeat")) { loops.Push("REPEAT"); return "REPEAT"; }
        if (StartsWord(st, "until")) { if (loops.Count > 0 && loops.Peek() == "REPEAT") loops.Pop(); return "UNTIL " + Expr(st[5..].Trim(), arrays); }
        if (StartsWord(st, "while")) { loops.Push("WHILE"); return "WHILE " + Expr(st[5..].Trim(), arrays); }
        if (StartsWord(st, "wend")) { if (loops.Count > 0 && loops.Peek() == "WHILE") loops.Pop(); return "WEND"; }
        if (lower == "do") { loops.Push("DO"); return "DO"; }
        if (lower == "loop") { if (loops.Count > 0 && loops.Peek() == "DO") loops.Pop(); return "LOOP"; }
        if (StartsWord(st, "exit"))
        {
            var kind = loops.Count > 0 ? loops.Peek() : "DO";
            var m = Regex.Match(st, @"^exit\s+if\s+(.*?)(?:,\s*\d+)?$", RegexOptions.IgnoreCase);
            if (m.Success) return "IF " + Expr(m.Groups[1].Value, arrays) + " THEN EXIT " + kind;
            return "EXIT " + kind;
        }

        // Procedures
        if (StartsWord(st, "procedure"))
        {
            var m = Regex.Match(st, @"^procedure\s+([A-Za-z_]\w*)\s*(?:\[(.*)\])?", RegexOptions.IgnoreCase);
            var parms = m.Groups[2].Success ? string.Join(", ", m.Groups[2].Value.Split(',').Select(p => VarName(p.Trim()))) : "";
            return $"PROC {m.Groups[1].Value}({parms})";
        }
        if (Regex.IsMatch(lower, @"^end\s*proc"))
        {
            var m = Regex.Match(st, @"\[(.*)\]");
            return m.Success ? $"PARAM__ = {Expr(m.Groups[1].Value, arrays)}\nEND PROC" : "END PROC";
        }
        if (StartsWord(st, "global") || StartsWord(st, "shared")) return "";
        if (StartsWord(st, "proc"))
            return ProcCall(st[4..].Trim(), arrays);
        {
            var pm = Regex.Match(st, @"^([A-Za-z_]\w*)\s*(\[.*\])?$");
            if (pm.Success && procs.Contains(pm.Groups[1].Value)) return ProcCall(st, arrays);
        }

        // Simple statements that are the same in both
        if (lower is "end" or "stop" or "return" or "pop" or "resume" or "edit" or "direct") return lower == "edit" || lower == "direct" ? "END" : lower.ToUpperInvariant();
        if (StartsWord(st, "goto")) return "GOTO " + st[4..].Trim();
        if (StartsWord(st, "gosub")) return "GOSUB " + st[5..].Trim();
        if (Regex.IsMatch(lower, @"^on\s")) return Expr(st, arrays).Replace(" Goto ", " GOTO ").Replace(" Gosub ", " GOSUB ");
        if (StartsWord(st, "dim")) return "DIM " + Expr(st[3..].Trim(), arrays);
        if (StartsWord(st, "data")) return "DATA " + Expr(st[4..].Trim(), arrays);
        if (StartsWord(st, "read")) return "READ " + Expr(st[4..].Trim(), arrays);
        if (StartsWord(st, "restore")) return ("RESTORE " + st[7..].Trim()).TrimEnd();
        // Load "song.mod", 3 puts a module in a bank for Pt Play / Track Play
        {
            var lm = Regex.Match(st, @"^load\s+(""[^""]*\.(?:mod|xm|med)"")\s*(?:,\s*(.*))?$", RegexOptions.IgnoreCase);
            if (lm.Success) return $"AMOS TRACKLOAD {lm.Groups[1].Value}, {(lm.Groups[2].Success ? Expr(lm.Groups[2].Value, arrays) : "3")}";
            var fm = Regex.Match(st, @"^fade\s+(.+?)\s+to\s+(.+)$", RegexOptions.IgnoreCase);
            if (fm.Success) return $"AMOS FADETO {Expr(fm.Groups[1].Value, arrays)}, {Expr(fm.Groups[2].Value, arrays)}";
        }
        if (StartsWord(st, "input")) return "INPUT " + Expr(st[5..].Trim(), arrays);
        // Files: Print #1, Close 1 (Close alone closes the editor's things and is left out)
        if (Regex.IsMatch(lower, @"^print\s*#")) return "PRINT " + Expr(st[5..].Trim(), arrays);
        if (Regex.IsMatch(lower, @"^close\s+\S") && !Regex.IsMatch(lower, @"^close\s+(editor|workbench)")) return "CLOSE " + Expr(st[5..].Trim(), arrays);

        // Add v, n [, low To high]  /  Inc v  /  Dec v
        if (StartsWord(st, "add"))
        {
            var args = SplitTopLevel(st[3..].Trim(), ',');
            var v = Expr(args[0].Trim(), arrays);
            var n = Expr(args.Count > 1 ? args[1].Trim() : "1", arrays);
            if (args.Count >= 3)
            {
                var range = ReplaceTo(args[2], ",");
                var lh = SplitTopLevel(range, ',');
                if (lh.Count == 2)
                    return $"{v} = AMOS_WRAP({v} + ({n}), {Expr(lh[0].Trim(), arrays)}, {Expr(lh[1].Trim(), arrays)})";
            }
            return $"{v} = {v} + ({n})";
        }
        if (StartsWord(st, "inc")) { var v = Expr(st[3..].Trim(), arrays); return $"{v} = {v} + 1"; }
        if (StartsWord(st, "dec")) { var v = Expr(st[3..].Trim(), arrays); return $"{v} = {v} - 1"; }
        if (StartsWord(st, "swap"))
        {
            var ab = SplitTopLevel(st[4..].Trim(), ',');
            if (ab.Count == 2)
            {
                var a = Expr(ab[0].Trim(), arrays); var b = Expr(ab[1].Trim(), arrays);
                return $"SWAP__ = {a}\n{a} = {b}\n{b} = SWAP__";
            }
        }

        // Rain(n, line) = colour,  Timer = n
        {
            var am = Regex.Match(st, @"^amreg\s*\((.*)\)\s*=\s*(.*)$", RegexOptions.IgnoreCase);
            if (am.Success) return $"AMOS AMREG {Expr(am.Groups[1].Value, arrays)}, {Expr(am.Groups[2].Value, arrays)}";
        }
        {
            var rm = Regex.Match(st, @"^rain\s*\((.*)\)\s*=\s*(.*)$", RegexOptions.IgnoreCase);
            if (rm.Success) return $"AMOS RAIN {Expr(rm.Groups[1].Value, arrays)}, {Expr(rm.Groups[2].Value, arrays)}";
            var tm = Regex.Match(st, @"^timer\s*=\s*(.*)$", RegexOptions.IgnoreCase);
            if (tm.Success) return "AMOS TIMER " + Expr(tm.Groups[1].Value, arrays);
        }

        // An assignment
        if (Regex.IsMatch(st, @"^[A-Za-z_][\w]*[$#]?\s*(\(.*\))?\s*=") && !IsIgnoredOrCommand(st))
        {
            int eq = IndexOfTopLevel(st, '=');
            return Expr(st[..eq].Trim(), arrays) + " = " + Expr(st[(eq + 1)..].Trim(), arrays);
        }

        if (Regex.IsMatch(lower, @"^wait\s+vbl$")) return "WAIT VBL";

        // AMOS commands, commands that do nothing here, and those that cannot be done. The longest
        // name is tried first, so that "Load Iff" is not taken for "Load"
        foreach (var (kw, kind) in AllKeywords)
        {
            if (!StartsPhrase(lower, kw)) continue;
            if (kind == 1) return "";
            if (kind == 2)
            {
                warnings.Add($"Line {lineNo}: {Capitalise(kw)} is not supported in AMOS mode and is left out");
                return "";
            }
            var rest = st[kw.Length..].Trim();
            string key = kw.Replace(" ", "").ToUpperInvariant();

            if (key == "PRINT" || key == "CENTRE") return $"AMOS {key} {Expr(rest, arrays)}".TrimEnd();
            return $"AMOS {key} {Expr(ReplaceTo(rest, ","), arrays)}".TrimEnd();
        }

        // Anything else is given to the interpreter as it is
        return Expr(st, arrays);
    }

    private static string ProcCall(string call, HashSet<string> arrays)
    {
        var m = Regex.Match(call, @"^([A-Za-z_]\w*)\s*(?:\[(.*)\])?$");
        if (!m.Success) return call;
        return m.Groups[2].Success ? $"{m.Groups[1].Value} {Expr(m.Groups[2].Value, arrays)}" : m.Groups[1].Value;
    }

    private static bool IsIgnoredOrCommand(string st)
    {
        var lower = st.ToLowerInvariant();
        return Commands.Any(k => StartsPhrase(lower, k) && !Regex.IsMatch(lower[k.Length..], @"^\s*[\(=]"))
               || Ignored.Any(k => StartsPhrase(lower, k));
    }

    // ── Expressions ───────────────────────────────────────────────────────
    private static readonly (string From, string To)[] FunctionNames =
    [
        ("rnd", "AMOS_RND"), ("qsin", "AMOS_QSIN"), ("qcos", "AMOS_QCOS"), ("sin", "AMOS_SIN"),
        ("cos", "AMOS_COS"), ("tan", "AMOS_TAN"), ("atan", "AMOS_ATAN"), ("acos", "AMOS_ACOS"),
        ("asin", "AMOS_ASIN"), ("str$", "AMOS_STR$"), ("point", "AMOS_POINT"), ("joy", "AMOS_JOY"),
        ("jleft", "AMOS_JLEFT"), ("jright", "AMOS_JRIGHT"), ("jup", "AMOS_JUP"), ("jdown", "AMOS_JDOWN"),
        ("fire", "AMOS_FIRE"), ("rain", "AMOS_RAIN"), ("btst", "AMOS_BTST"), ("int", "INT"),
        ("peek", "AMOS_PEEK"), ("deek", "AMOS_DEEK"), ("leek", "AMOS_LEEK"), ("start", "AMOS_START"),
        ("length", "AMOS_LENGTH"), ("amreg", "AMOS_AMREG"), ("logbase", "AMOS_LOGBASE"),
        ("physic", "AMOS_LOGBASE"), ("chanan", "AMOS_CHANAN"),
        ("x hard", "AMOS_XHARD"), ("y hard", "AMOS_YHARD"), ("x screen", "AMOS_XSCREEN"),
        ("y screen", "AMOS_YSCREEN"), ("key state", "AMOS_KEYSTATE"), ("x bob", "AMOS_XBOB"),
        ("y bob", "AMOS_YBOB"), ("x sprite", "AMOS_XSPRITE"), ("y sprite", "AMOS_YSPRITE"),
        ("screen width", "AMOS_SCREENW"), ("screen height", "AMOS_SCREENH"), ("fix", "AMOS_FIX"),
        ("hex$", "AMOS_HEX$"), ("bin$", "AMOS_BIN$"), ("at", "AMOS_AT"), ("sqr", "AMOS_SQR"),
        ("exp", "AMOS_EXP"), ("ln", "AMOS_LN"), ("log", "AMOS_LOG"), ("abs", "AMOS_ABS"), ("max", "AMOS_MAX"),
        ("min", "AMOS_MIN"),
    ];

    private static readonly (string From, string To)[] WordValues =
    [
        ("mouse key", "AMOS_MOUSEKEY(0)"), ("mouse click", "AMOS_MOUSECLICK(0)"), ("timer", "AMOS_TIMER(0)"),
        ("x mouse", "AMOS_XMOUSE(0)"), ("y mouse", "AMOS_YMOUSE(0)"), ("true", "-1"), ("false", "0"),
        ("lowres", "0"), ("hires", "32768"), ("laced", "4"), ("param#", "PARAM__"), ("param$", "PARAM__"),
        ("param", "PARAM__"), ("inkey$", "INKEY$"), ("screen width", "AMOS_SCREENW(0)"),
        ("screen height", "AMOS_SCREENH(0)"), ("pi#", "AMOS_FLT(3.14159265358979)"), ("scancode", "AMOS_SCANCODE(0)"),
    ];

    // An AMOS expression in our words: hex and binary numbers, float variables (A#), arrays that
    // have the name of a variable too (A and A()), and the functions that work differently
    public static string Expr(string text, HashSet<string> arrays)
    {
        var sb = new StringBuilder();
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '"')
            {
                // AMOS's and STOS's strings have no escapes: a backslash ("\\gfx\\title.neo") stays one
                int j = text.IndexOf('"', i + 1);
                if (j < 0) j = text.Length - 1;
                sb.Append(text.AsSpan(i, j - i + 1).ToString().Replace("\\", "\\\\"));
                i = j + 1;
                continue;
            }
            if (c == '$' && i + 1 < text.Length && Uri.IsHexDigit(text[i + 1]) && (i == 0 || !IsIdent(text[i - 1])))
            {
                int j = i + 1;
                while (j < text.Length && Uri.IsHexDigit(text[j])) j++;
                sb.Append(long.Parse(text[(i + 1)..j], NumberStyles.HexNumber).ToString(CultureInfo.InvariantCulture));
                i = j;
                continue;
            }
            if (c == '%' && i + 1 < text.Length && (text[i + 1] is '0' or '1') && (i == 0 || !IsIdent(text[i - 1]) && text[i - 1] != ')'))
            {
                int j = i + 1;
                while (j < text.Length && text[j] is '0' or '1') j++;
                if (j >= text.Length || !IsIdent(text[j]))
                {
                    sb.Append(Convert.ToInt64(text[(i + 1)..j], 2).ToString(CultureInfo.InvariantCulture));
                    i = j;
                    continue;
                }
            }
            // A decimal number (2.5, .5, 1e3) is a float, as in AMOS
            if ((char.IsDigit(c) || c == '.' && i + 1 < text.Length && char.IsDigit(text[i + 1])) && (i == 0 || !IsIdent(text[i - 1])))
            {
                int j = i;
                while (j < text.Length && (char.IsDigit(text[j]) || text[j] == '.')) j++;
                if (j + 1 < text.Length && text[j] is 'e' or 'E' && (char.IsDigit(text[j + 1]) || text[j + 1] is '-' or '+'))
                {
                    j += 2;
                    while (j < text.Length && char.IsDigit(text[j])) j++;
                }
                var num = text[i..j];
                sb.Append(num.Contains('.') || num.Contains('e') || num.Contains('E') ? $"AMOS_FLT({num})" : num);
                i = j;
                continue;
            }
            if (char.IsLetter(c) || c == '_')
            {
                // Two-word names first (X Hard, Mouse Key), then one word
                string rest = text[i..];
                bool done = false;
                foreach (var (from, to) in FunctionNames)
                    if (MatchesWord(rest, from) && Regex.IsMatch(rest[from.Length..], @"^\s*\("))
                    {
                        sb.Append(to);
                        i += from.Length;
                        while (i < text.Length && text[i] == ' ') i++;
                        done = true;
                        break;
                    }
                if (done) continue;
                foreach (var (from, to) in WordValues)
                    if (MatchesWord(rest, from))
                    {
                        sb.Append(to);
                        i += from.Length;
                        done = true;
                        break;
                    }
                if (done) continue;

                int k = i;
                while (k < text.Length && IsIdent(text[k])) k++;
                if (k < text.Length && text[k] is '$' or '#') k++;
                var name = text[i..k];
                int after = k;
                while (after < text.Length && text[after] == ' ') after++;
                bool call = after < text.Length && text[after] == '(';
                if (IsWordOperator(name)) sb.Append(' ').Append(name.ToUpperInvariant()).Append(' ');
                else if (call && arrays.Contains(name)) sb.Append(ArrayName(name));
                else if (call && UnsupportedFunctions.Contains(name.ToLowerInvariant()))
                {
                    _unsupportedUsed?.Add(name);
                    sb.Append("AMOS_UNSUP");
                }
                else sb.Append(VarName(name));
                i = k;
                continue;
            }
            sb.Append(c);
            i++;
        }
        return CollapseSpaces(sb.ToString()).Trim();
    }

    // Runs of spaces become one, outside strings: a string keeps its spaces
    private static string CollapseSpaces(string s)
    {
        var o = new StringBuilder(s.Length);
        bool q = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '"') q = !q;
            if (!q && char.IsWhiteSpace(c))
            {
                if (o.Length > 0 && o[^1] == ' ') continue;
                o.Append(' ');
                continue;
            }
            o.Append(c);
        }
        return o.ToString();
    }

    // The Else of the If a one-line If's rest belongs to: an If in between takes the next Else
    public static int MatchingElse(string rest)
    {
        bool q = false;
        int depth = 0;
        for (int i = 0; i + 2 <= rest.Length; i++)
        {
            if (rest[i] == '"') q = !q;
            if (q || i > 0 && IsIdentChar(rest[i - 1])) continue;
            var tail = rest.AsSpan(i);
            if (tail.Length >= 2 && tail[..2].Equals("if", StringComparison.OrdinalIgnoreCase) && (tail.Length == 2 || !IsIdentChar(tail[2]))) depth++;
            else if (tail.Length >= 4 && tail[..4].Equals("else", StringComparison.OrdinalIgnoreCase) && (tail.Length == 4 || !IsIdentChar(tail[4])))
            {
                if (depth == 0) return i;
                depth--;
            }
        }
        return -1;
    }

    private static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '$' || c == '#';

    private static bool IsWordOperator(string w) =>
        w.ToUpperInvariant() is "AND" or "OR" or "NOT" or "XOR" or "MOD" or "TO" or "STEP" or "GOTO" or "GOSUB" or "THEN" or "ELSE";

    // A# becomes A__F, so that the interpreter can tell it is a decimal number
    public static string VarName(string n) => n.EndsWith('#') ? n[..^1] + "__F" : n;

    // An array gets a name of its own, since AMOS lets A and A() live side by side: A() is A__A,
    // A$() is A__A$ and A#() A__F__A
    public static string ArrayName(string n) => n.EndsWith('$') ? n[..^1] + "__A$" : VarName(n) + "__A";

    // Functions that read the Amiga's memory or hardware: they give 0
    private static readonly HashSet<string> UnsupportedFunctions =
        ["varptr", "chip free",
         "fast free", "copper", "screen base", "hunt", "execall", "doscall", "gfxcall", "intcall", "areg", "dreg"];

    [ThreadStatic] private static HashSet<string>? _unsupportedUsed;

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

    private static bool StartsPhrase(string lower, string phrase) => MatchesWord(lower, phrase);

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

    private static int IndexOfTopLevel(string s, char ch)
    {
        bool q = false; int depth = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '"') q = !q;
            if (q) continue;
            if (s[i] is '(' or '[') depth++;
            else if (s[i] is ')' or ']') depth--;
            else if (s[i] == ch && depth == 0) return i;
        }
        return -1;
    }

    // " To " outside strings and brackets becomes a comma
    private static string ReplaceTo(string s, string with)
    {
        var sb = new StringBuilder();
        bool q = false; int depth = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '"') q = !q;
            if (!q)
            {
                if (s[i] == '(') depth++;
                else if (s[i] == ')') depth--;
                else if (depth == 0 && (i == 0 || !IsIdent(s[i - 1])) && MatchesWord(s[i..], "to"))
                {
                    // "Draw To x,y" has nothing before it: then the comma is left out
                    if (sb.ToString().Trim().Length > 0) sb.Append(with);
                    i += 1;
                    continue;
                }
            }
            sb.Append(s[i]);
        }
        return sb.ToString();
    }

    public static List<string> SplitTopLevel(string s, char sep)
    {
        var parts = new List<string>();
        bool q = false; int depth = 0, start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '"') q = !q;
            if (q) continue;
            if (s[i] is '(' or '[') depth++;
            else if (s[i] is ')' or ']') depth--;
            else if (s[i] == sep && depth == 0) { parts.Add(s[start..i]); start = i + 1; }
        }
        parts.Add(s[start..]);
        return parts;
    }

    // The statements of a line, split at ':' outside strings; a comment ends the line
    public static List<string> SplitStatements(string line)
    {
        var result = new List<string>();
        bool q = false; int start = 0;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') q = !q;
            if (q) continue;
            if (line[i] == ':')
            {
                // A label "Name:" at the start of a line stays whole
                if (result.Count == 0 && Regex.IsMatch(line[..i].Trim(), @"^[A-Za-z_]\w*$") && line[(i + 1)..].Trim().Length == 0)
                {
                    result.Add(line[..(i + 1)]);
                    return result;
                }
                result.Add(line[start..i]);
                start = i + 1;
            }
            else if (line[i] == '\'' && line[start..i].Trim().Length == 0)
            {
                result.Add(line[i..]);
                return result.Where(s => s.Trim().Length > 0).ToList();
            }
        }
        result.Add(line[start..]);
        return result.Where(s => s.Trim().Length > 0).ToList();
    }

    private static string Capitalise(string kw) =>
        string.Join(' ', kw.Split(' ').Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
}
