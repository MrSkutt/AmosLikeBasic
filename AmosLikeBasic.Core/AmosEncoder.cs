using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace AmosLikeBasic;

// An AMOS program written back as AMOS Professional saves it (.AMOS), so that AMOS on an Amiga, or
// an emulator, can load it: the reverse of AmosTokenised. The file is marked as not tested
// ("AMOS Basic v134", with a small v), so AMOS works out the jumps of If, For, Procedure and the like
// before it runs it; the variables are numbered and the procedures measured as AMOS does.
public static class AmosEncoder
{
    private sealed record Keyword(string Name, int Key, char Type, int Params);

    private static List<Keyword>? _keywords;

    // The names, longest first; a name can have several tokens, for different numbers of parameters
    private static List<Keyword> Keywords()
    {
        if (_keywords != null) return _keywords;
        var list = new List<Keyword>();
        foreach (var (key, type, name, prms) in AmosTokenised.AllTokens())
        {
            var n = name.Trim();
            if (n.Length == 0) continue;
            int count = prms.Length == 0 ? -1 : prms.Count(c => c is '0' or '1' or '2' or '3');
            list.Add(new Keyword(n, key, type, count));
        }
        // Longest first; among the same name AMOS's own (slot 0) before the extensions'
        return _keywords = list.OrderByDescending(k => k.Name.Length).ThenBy(k => k.Key >> 16).ThenBy(k => k.Key & 0xFFFF).ToList();
    }

    private static bool IsIdent(char c) => char.IsLetterOrDigit(c) || c == '_';

    // Tokens whose words after them AMOS fills in when it tests the program
    private static readonly Dictionary<int, int> Extra = new()
    {
        [0x023C] = 2, [0x0250] = 2, [0x0268] = 2, [0x027E] = 2, [0x02BE] = 2, [0x02D0] = 2, [0x0404] = 2,
        [0x25A4] = 2, [0x0290] = 4, [0x029E] = 4, [0x0316] = 4, [0x2A40] = 6, [0x2A4A] = 6, [0x2A54] = 6, [0x2A64] = 6,
    };

    private const int ProcedureToken = 0x0376, EndProcToken = 0x0390, RemToken = 0x064A, QuoteRemToken = 0x0652;
    private static readonly int[] JumpTokens = [0x02A8, 0x02B2, 0x0418];   // Goto, Gosub, Restore: a label follows

    // The whole file: the program, then the banks from the .abs file it was imported with (or none)
    public static byte[] Encode(string text, byte[]? banks = null)
    {
        var src = EncodeSource(text);
        var file = new List<byte>(Encoding.ASCII.GetBytes("AMOS Basic v134 "));
        file.Add((byte)(src.Length >> 24)); file.Add((byte)(src.Length >> 16)); file.Add((byte)(src.Length >> 8)); file.Add((byte)src.Length);
        file.AddRange(src);
        if (banks != null && banks.Length >= 6 && banks[0] == 'A' && banks[1] == 'm' && banks[2] == 'B' && banks[3] == 's') file.AddRange(banks);
        else file.AddRange("AmBs\0\0"u8.ToArray());
        return file.ToArray();
    }

    private sealed class Scope
    {
        public readonly Dictionary<string, int> Vars = new(StringComparer.OrdinalIgnoreCase);
        public int Index(string name)
        {
            if (!Vars.TryGetValue(name, out var i)) Vars[name] = i = Vars.Count * 6;
            return i;
        }
    }

    public static byte[] EncodeSource(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);   // the end of the last line
        // The names of the procedures, so that a call is known from a variable
        var procs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in lines)
        {
            var m = System.Text.RegularExpressions.Regex.Match(l.Trim(), @"^procedure\s+([A-Za-z_]\w*)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success) procs.Add(m.Groups[1].Value);
        }
        var globals = new Scope();
        Scope scope = globals;
        var src = new List<byte>();
        var procStarts = new Stack<(int At, Scope Scope)>();
        for (int n = 0; n < lines.Count; n++)
        {
            var raw = lines[n];
            if (n == 0 && (raw.TrimStart().StartsWith("' AMOS mode", StringComparison.OrdinalIgnoreCase))) continue;
            if (raw.TrimStart().StartsWith("' AMOS banks:", StringComparison.OrdinalIgnoreCase)) continue;
            int indent = raw.Length - raw.TrimStart(' ').Length;
            // The end of the line stays as it is: a comment keeps its spaces
            var body = raw.TrimStart(' ');
            int start = src.Count;
            if (body.Trim().Length == 0)
            {
                // An empty line keeps its indent (none at all is 0)
                src.AddRange(new byte[] { 2, (byte)(raw.Length == 0 ? 0 : Math.Min(255, indent + 1)), 0, 0 });
                continue;
            }
            bool isProc = body.StartsWith("procedure", StringComparison.OrdinalIgnoreCase) && (body.Length == 9 || !IsIdent(body[9]));
            if (isProc) scope = new Scope();
            var tokens = EncodeLine(body, scope, procs, n + 1, out bool endProc);
            int len = 2 + tokens.Count + 2;
            if ((len & 1) != 0) { tokens.Add(0); len++; }
            if (len / 2 > 255) throw new InvalidDataException($"Line {n + 1} is too long for AMOS");
            src.Add((byte)(len / 2)); src.Add((byte)Math.Min(255, indent + 1));
            src.AddRange(tokens);
            src.Add(0); src.Add(0);
            if (isProc) procStarts.Push((start, scope));
            if (endProc)
            {
                if (procStarts.Count > 0)
                {
                    // The Procedure line keeps how far it is to End Proc, and the size of its variables
                    var (at, ps) = procStarts.Pop();
                    int size = start - at - 8;
                    src[at + 4] = (byte)(size >> 24); src[at + 5] = (byte)(size >> 16); src[at + 6] = (byte)(size >> 8); src[at + 7] = (byte)size;
                    int vars = ps.Vars.Count * 6;
                    src[at + 8] = (byte)(vars >> 8); src[at + 9] = (byte)vars;
                }
                scope = globals;
            }
        }
        return src.ToArray();
    }

    private static List<byte> EncodeLine(string s, Scope scope, HashSet<string> procs, int lineNo, out bool endProc)
    {
        endProc = false;
        var o = new List<byte>();
        void Word(int v) { o.Add((byte)(v >> 8)); o.Add((byte)v); }
        void Long(long v) { o.Add((byte)(v >> 24)); o.Add((byte)(v >> 16)); o.Add((byte)(v >> 8)); o.Add((byte)v); }
        void Name(int token, int flags, int index, string name)
        {
            var b = Encoding.Latin1.GetBytes(name.ToLowerInvariant());
            int nlen = b.Length + (b.Length & 1);
            Word(token); Word(index); o.Add((byte)nlen); o.Add((byte)flags);
            o.AddRange(b);
            if ((b.Length & 1) != 0) o.Add(0);
        }
        bool statementStart = true, afterJump = false;
        int i = 0;

        // A label at the start of the line: "Name:" or a line number
        var lm = System.Text.RegularExpressions.Regex.Match(s, @"^([A-Za-z_]\w*):(?!=)|^(\d+)\b");
        if (lm.Success && !(lm.Groups[1].Success && Keywords().Any(k => k.Name.Equals(lm.Groups[1].Value, StringComparison.OrdinalIgnoreCase))))
        {
            Name(0x000C, 0, 0, lm.Groups[1].Success ? lm.Groups[1].Value : lm.Groups[2].Value);
            i = lm.Length;
        }

        while (i < s.Length)
        {
            char c = s[i];
            if (c == ' ' || c == '\t') { i++; continue; }
            if (c == '"')
            {
                int j = s.IndexOf('"', i + 1);
                if (j < 0) j = s.Length;
                var str = Encoding.Latin1.GetBytes(s[(i + 1)..j]);
                Word(0x0026); Word(str.Length); o.AddRange(str);
                if ((str.Length & 1) != 0) o.Add(0);
                i = Math.Min(s.Length, j + 1);
                statementStart = false; afterJump = false;
                continue;
            }
            if (c == '$' && i + 1 < s.Length && Uri.IsHexDigit(s[i + 1]))
            {
                int j = i + 1;
                while (j < s.Length && Uri.IsHexDigit(s[j])) j++;
                Word(0x0036); Long(long.Parse(s[(i + 1)..j], NumberStyles.HexNumber));
                i = j; statementStart = false; continue;
            }
            if (c == '%' && i + 1 < s.Length && s[i + 1] is '0' or '1')
            {
                int j = i + 1;
                while (j < s.Length && s[j] is '0' or '1') j++;
                Word(0x001E); Long(Convert.ToInt64(s[(i + 1)..j], 2));
                i = j; statementStart = false; continue;
            }
            if (char.IsDigit(c) || c == '.' && i + 1 < s.Length && char.IsDigit(s[i + 1]))
            {
                int j = i;
                while (j < s.Length && (char.IsDigit(s[j]) || s[j] == '.')) j++;
                if (j + 1 < s.Length && s[j] is 'e' or 'E' && (char.IsDigit(s[j + 1]) || s[j + 1] is '-' or '+'))
                {
                    j += 2;
                    while (j < s.Length && char.IsDigit(s[j])) j++;
                }
                var num = s[i..j];
                bool isFloat = num.Contains('.') || num.Contains('e') || num.Contains('E');
                if (afterJump && !isFloat) Name(0x0018, 0, 0, num);   // Goto 100: a line's label
                else if (isFloat) { Word(0x0046); Long(AmosFloat(double.Parse(num, CultureInfo.InvariantCulture))); }
                else { Word(0x003E); Long(long.Parse(num, CultureInfo.InvariantCulture)); }
                i = j; statementStart = false; continue;
            }
            // An extension's command that is not known: written back as it came
            var ext = System.Text.RegularExpressions.Regex.Match(s[i..], @"^Extension_(\d+)_([0-9A-F]{4})\b");
            if (ext.Success)
            {
                Word(0x004E); o.Add(byte.Parse(ext.Groups[1].Value, CultureInfo.InvariantCulture)); o.Add(0);
                Word(int.Parse(ext.Groups[2].Value, NumberStyles.HexNumber));
                i += ext.Length; statementStart = false; continue;
            }
            // A keyword or an operator: the longest name that fits, then the token for this many parameters
            Keyword? best = null;
            int bestLen = 0;
            foreach (var k in Keywords())
            {
                if (k.Name.Length < bestLen) break;
                if (i + k.Name.Length > s.Length || string.Compare(s, i, k.Name, 0, k.Name.Length, StringComparison.OrdinalIgnoreCase) != 0) continue;
                if (IsIdent(k.Name[^1]) && i + k.Name.Length < s.Length && (IsIdent(s[i + k.Name.Length]) || s[i + k.Name.Length] is '$' or '#')) continue;
                if (IsIdent(k.Name[0]) && i > 0 && IsIdent(s[i - 1])) continue;
                bestLen = k.Name.Length;
                break;
            }
            if (bestLen > 0)
            {
                var name = s.Substring(i, bestLen);
                var candidates = Keywords().Where(k => k.Name.Length == bestLen && k.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
                best = Choose(candidates, s, i + bestLen, statementStart);
                int key = best.Key;
                if (key >> 16 == 0) Word(key & 0xFFFF);
                else
                {
                    // An extension's token keeps how many parameters it was given
                    Word(0x004E); o.Add((byte)(key >> 16));
                    o.Add((byte)CountParams(s, i + bestLen, best.Type == 'I'));
                    Word(key & 0xFFFF);
                }
                i += bestLen;
                if (key == RemToken || key == QuoteRemToken)
                {
                    var rest = Encoding.Latin1.GetBytes(s[i..]);
                    o.Add(0); o.Add((byte)Math.Min(255, rest.Length));
                    o.AddRange(rest.Take(255));
                    if ((Math.Min(255, rest.Length) & 1) != 0) o.Add(0);
                    return o;
                }
                if (key == ProcedureToken) { Long(0); Word(0); Word(0); }
                else if (Extra.TryGetValue(key, out var extra)) for (int e = 0; e < extra; e++) o.Add(0);
                if (key == EndProcToken) endProc = true;
                afterJump = JumpTokens.Contains(key) || afterJump && key == 0x005C;   // On X Goto a,b,c
                // A new statement after :, Then and Else
                statementStart = key == 0x0054 || best.Name is "Then" or "Else";
                continue;
            }
            if (char.IsLetter(c) || c == '_')
            {
                int j = i;
                while (j < s.Length && IsIdent(s[j])) j++;
                if (j < s.Length && s[j] is '$' or '#') j++;
                var name = s[i..j];
                int k = j;
                while (k < s.Length && s[k] == ' ') k++;
                bool paren = k < s.Length && s[k] == '(';
                var bare = name.TrimEnd('$', '#');
                if (afterJump) Name(0x0018, 0, 0, bare);
                else if (statementStart && procs.Contains(bare) || o.Count >= 2 && (o[^2] << 8 | o[^1]) == 0x0386)
                    Name(0x0006, 0, 0, bare);   // a procedure's call, as AMOS's editor writes it before the program is tested
                else
                {
                    bool procName = o.Count >= 10 && (o[^10] << 8 | o[^9]) == ProcedureToken;
                    int flags = procName ? 0x80 : (name.EndsWith('#') ? 1 : name.EndsWith('$') ? 2 : 0) | (paren ? 0x40 : 0);
                    Name(0x0006, flags, procName ? 0 : scope.Index(name + (paren ? "()" : "")), bare);
                }
                i = j; statementStart = false;
                continue;
            }
            // Characters without a token of their own are left out (AMOS has none)
            throw new InvalidDataException($"Line {lineNo}: AMOS has no token for '{c}'");
        }
        return o;
    }

    // Instruction or function, and the token for as many parameters as are given
    private static Keyword Choose(List<Keyword> candidates, string s, int after, bool statementStart)
    {
        if (candidates.Count == 1) return candidates[0];
        // Add v,n is one token and Add v,n,a To b another; the table has no parameters for them
        if (candidates[0].Name.Equals("Add", StringComparison.OrdinalIgnoreCase))
            return candidates.First(k => (k.Key & 0xFFFF) == (CountParams(s, after, true) > 2 ? 0x0462 : 0x0458));
        var wanted = statementStart ? candidates.Where(k => k.Type == 'I').ToList() : candidates.Where(k => k.Type != 'I').ToList();
        if (wanted.Count == 0) wanted = candidates;
        if (wanted.Count == 1) return wanted[0];
        int count = CountParams(s, after, statementStart);
        return wanted.FirstOrDefault(k => k.Params == count) ?? wanted[0];
    }

    // How many parameters follow: up to the end of the statement for an instruction, inside the
    // brackets for a function; commas and To part them
    private static int CountParams(string s, int at, bool instruction)
    {
        int i = at;
        while (i < s.Length && s[i] == ' ') i++;
        int end;
        if (!instruction)
        {
            if (i >= s.Length || s[i] != '(') return 0;
            i++;
        }
        int depth = 0, count = 0;
        bool any = false, q = false;
        for (end = i; end < s.Length; end++)
        {
            char c = s[end];
            if (c == '"') { q = !q; any = true; continue; }
            if (q) continue;
            if (c is '(' or '[') depth++;
            else if (c is ')' or ']')
            {
                if (depth == 0 && !instruction) break;
                depth--;
            }
            else if (depth == 0 && c == ':' && instruction) break;
            else if (depth == 0 && c == ',') { count++; continue; }
            else if (depth == 0 && (end == 0 || !IsIdent(s[end - 1])) && end + 2 <= s.Length &&
                     string.Compare(s, end, "to", 0, 2, StringComparison.OrdinalIgnoreCase) == 0 &&
                     (end + 2 == s.Length || !IsIdent(s[end + 2])))
            { count++; end++; continue; }
            else if (depth == 0 && instruction && (end == 0 || !IsIdent(s[end - 1])) &&
                     (Starts(s, end, "then") || Starts(s, end, "else"))) break;
            if (c != ' ') any = true;
        }
        return any || count > 0 ? count + 1 : 0;
    }

    private static bool Starts(string s, int at, string word) =>
        at + word.Length <= s.Length && string.Compare(s, at, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0 &&
        (at + word.Length == s.Length || !IsIdent(s[at + word.Length]));

    // AMOS's floats: 24 bits of mantissa, then a 7-bit exponent (value = mantissa * 2^(exponent - 88))
    private static long AmosFloat(double v)
    {
        v = Math.Abs(v);
        if (v == 0) return 0;
        int e = (int)Math.Floor(Math.Log2(v)) + 65;   // mantissa between 2^23 and 2^24
        long m = (long)Math.Round(v / Math.Pow(2, e - 88));
        if (m >= 1 << 24) { m >>= 1; e++; }
        return m << 8 | (uint)(e & 0x7F);
    }
}
