using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace AmosLikeBasic;

// ZX Spectrum BASIC programs as the Spectrum keeps them. Every keyword is one byte from 165 (RND) to
// 255 (COPY), as the Spectrum's keyboard enters them; a number in a line is its digits followed by
// byte 14 and the number in five bytes; a line is its number (high byte first), its length and the
// line, ended by 13. A listing in a text file follows zmakebas's way: keywords as words ("GO TO" or
// "GOTO"), the user-defined graphics as \a – \u, the block graphics as \ followed by two of ' ' (none),
// ' (top), . (bottom) and : (both), and any other character as \{code}. Programs come on tapes
// (.tap and the standard blocks of .tzx files): a header block that names the program, and its data.
public static class ZxBasic
{
    // The tokens 165 – 255, in the Spectrum's order
    public static readonly string[] Keywords =
    [
        "RND", "INKEY$", "PI", "FN", "POINT", "SCREEN$", "ATTR", "AT", "TAB", "VAL$", "CODE", "VAL", "LEN", "SIN",
        "COS", "TAN", "ASN", "ACS", "ATN", "LN", "EXP", "INT", "SQR", "SGN", "ABS", "PEEK", "IN", "USR", "STR$",
        "CHR$", "NOT", "BIN", "OR", "AND", "<=", ">=", "<>", "LINE", "THEN", "TO", "STEP", "DEF FN", "CAT",
        "FORMAT", "MOVE", "ERASE", "OPEN #", "CLOSE #", "MERGE", "VERIFY", "BEEP", "CIRCLE", "INK", "PAPER",
        "FLASH", "BRIGHT", "INVERSE", "OVER", "OUT", "LPRINT", "LLIST", "STOP", "READ", "DATA", "RESTORE", "NEW",
        "BORDER", "CONTINUE", "DIM", "REM", "FOR", "GO TO", "GO SUB", "INPUT", "LOAD", "LIST", "LET", "PAUSE",
        "NEXT", "POKE", "PRINT", "PLOT", "RUN", "SAVE", "RANDOMIZE", "IF", "CLS", "DRAW", "CLEAR", "RETURN", "COPY",
    ];

    public const byte FirstToken = 165, TokenRem = 234, TokenData = 228, NumberMark = 14;

    public static string? TokenName(byte b) => b >= FirstToken ? Keywords[b - FirstToken] : null;

    public static byte Token(string keyword) => (byte)(FirstToken + Array.IndexOf(Keywords, keyword));

    // Keywords as a listing may write them, longest first so that GOSUB is not GO and SUB
    private static readonly (string Text, byte Token)[] Words = BuildWords();

    private static (string, byte)[] BuildWords()
    {
        var w = new List<(string, byte)>();
        for (int i = 0; i < Keywords.Length; i++)
        {
            var k = Keywords[i];
            if (k is "<=" or ">=" or "<>") continue;
            w.Add((k, (byte)(FirstToken + i)));
            if (k.Contains(' ')) w.Add((k.Replace(" ", ""), (byte)(FirstToken + i)));
        }
        w.Add(("RANDOMISE", Token("RANDOMIZE")));
        w.Add(("GOTO", Token("GO TO")));
        w.Add(("GOSUB", Token("GO SUB")));
        w.Add(("CONT", Token("CONTINUE")));
        return w.OrderByDescending(x => x.Item1.Length).ToArray();
    }

    // ── A listing in tokens ───────────────────────────────────────────────
    // A line's text (without its number) as the Spectrum keeps it, but with numbers as their digits
    // only (Encode adds their five bytes). A keyword is a word of its own: it is not found inside a
    // name, as the Spectrum's keyboard never typed one there. A variable the Spectrum's keyboard
    // typed letter by letter may still look like one (LET ink=2): the word after LET, FOR, NEXT, DIM
    // and READ is a name, and in a listing that writes its keywords in capitals (capitals: true, as
    // a tape's program is listed) a word in small letters is one too.
    public static byte[] Tokenize(string text, bool capitals = false)
    {
        var o = new List<byte>();
        int i = 0;
        bool quote = false, rem = false, name = false;
        byte command = 0;   // the statement's keyword, while its arguments are read
        while (i < text.Length)
        {
            char c = text[i];
            if (rem) { i = ReadChar(text, i, o); continue; }
            if (quote)
            {
                if (c == '"') { quote = false; o.Add(34); i++; continue; }
                i = ReadChar(text, i, o);
                continue;
            }
            if (c == '"') { quote = true; o.Add(34); i++; continue; }
            if (c == '<' && i + 1 < text.Length && text[i + 1] is '=' or '>') { o.Add(Token(text[i + 1] == '=' ? "<=" : "<>")); i += 2; continue; }
            if (c == '>' && i + 1 < text.Length && text[i + 1] == '=') { o.Add(Token(">=")); i += 2; continue; }
            if (char.IsLetter(c) && (i == 0 || !IsNameChar(text[i - 1])))
            {
                var kw = name ? null : MatchWord(text, i, capitals);
                name = false;
                // A command where its command's value goes (BORDER border) is a variable; only PRINT,
                // PLOT, DRAW, CIRCLE and INPUT take the colours after them
                if (kw is { } k && k.Token >= Token("DEF FN") && command >= Token("DEF FN")
                    && !(IsColour(k.Token) && command is var cm && (cm == Token("PRINT") || cm == Token("LPRINT") || cm == Token("PLOT")
                         || cm == Token("DRAW") || cm == Token("CIRCLE") || cm == Token("INPUT"))))
                    kw = null;
                if (kw != null)
                {
                    name = kw.Value.Token == Token("LET") || kw.Value.Token == Token("FOR") || kw.Value.Token == Token("NEXT")
                           || kw.Value.Token == Token("DIM") || kw.Value.Token == Token("READ");
                    o.Add(kw.Value.Token);
                    if (kw.Value.Token >= Token("DEF FN") && !IsColour(kw.Value.Token) || command == 0) command = kw.Value.Token;
                    if (kw.Value.Token == Token("THEN")) command = 0;
                    i += kw.Value.Length;
                    // The Spectrum shows a space after a keyword; a listing's own space is that one
                    if (i < text.Length && text[i] == ' ' && kw.Value.Token != TokenRem) i++;
                    if (kw.Value.Token == TokenRem) rem = true;
                    continue;
                }
            }
            if (c == '\\' || c > 126 || c < 32) { i = ReadChar(text, i, o); continue; }
            if (c == ':') command = 0;
            o.Add((byte)c);
            i++;
        }
        return o.ToArray();
    }

    private static bool IsColour(byte t) => t >= Token("INK") && t <= Token("OVER");

    private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c == '$';

    // The keyword written at i, as a whole word, and how many characters it takes
    private static (byte Token, int Length)? MatchWord(string text, int i, bool capitals)
    {
        foreach (var (w, tok) in Words)
        {
            int len = Matches(text, i, w);
            if (len < 0) continue;
            int end = i + len;
            // A whole word: what follows is no letter or digit (a $ is part of CHR$, not of CHR); FN
            // is followed by its function's letter, often with no space (FNa)
            bool endsWithSign = w.EndsWith('$') || w.EndsWith('#');
            if (!endsWithSign && w != "FN" && end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '$')) continue;
            if (w == "FN" && end + 1 < text.Length && char.IsLetter(text[end]) && char.IsLetterOrDigit(text[end + 1])) continue;
            if (capitals && text.AsSpan(i, len).ContainsAny("abcdefghijklmnopqrstuvwxyz")) continue;
            return (tok, len);
        }
        return null;
    }

    // Whether a listing writes its keywords in capitals (and so its names in small letters are names
    // even when they look like keywords): most of its keyword words are in capitals
    public static bool KeywordsInCapitals(string program)
    {
        int upper = 0, lower = 0;
        var code = System.Text.RegularExpressions.Regex.Replace(program, "\"[^\"\n]*\"?|\bREM\b.*$", " ",
            System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(code,
                     @"\b(PRINT|GO ?TO|GO ?SUB|LET|IF|THEN|FOR|NEXT|RETURN|INPUT|POKE|DATA|READ|CLS|BORDER|PAPER|INK|PLOT|DRAW|BEEP|PAUSE|DIM)\b",
                     System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            if (m.Value == m.Value.ToUpperInvariant()) upper++;
            else if (m.Value == m.Value.ToLowerInvariant()) lower++;
        }
        return upper > 0 && upper >= 4 * lower;
    }

    // How many characters the keyword w takes at i (its spaces may be one or more, or none), or -1
    private static int Matches(string text, int i, string w)
    {
        int j = i;
        foreach (var ch in w)
        {
            if (ch == ' ')
            {
                while (j < text.Length && text[j] == ' ') j++;
                continue;
            }
            if (j >= text.Length || char.ToUpperInvariant(text[j]) != ch) return -1;
            j++;
        }
        return j - i;
    }

    // One character of a listing: \ escapes for the graphics and codes, £ and ©, or itself
    private static int ReadChar(string text, int i, List<byte> o)
    {
        char c = text[i];
        if (c == '£') { o.Add(96); return i + 1; }
        if (c == '©') { o.Add(127); return i + 1; }
        if (c == '↑') { o.Add(94); return i + 1; }
        // Ⓐ – Ⓤ: the user-defined graphics, as some listings write them
        if (c is >= '\u24B6' and <= '\u24CA') { o.Add((byte)(144 + c - '\u24B6')); return i + 1; }
        if (c is >= '▀' and <= '▟' && BlockOf(c) is { } blk) { o.Add(blk); return i + 1; }
        if (c != '\\' || i + 1 >= text.Length) { o.Add(c < 256 ? (byte)c : (byte)'?'); return i + 1; }
        char n = text[i + 1];
        if (n is >= 'a' and <= 'u' or >= 'A' and <= 'U') { o.Add((byte)(144 + char.ToLowerInvariant(n) - 'a')); return i + 2; }
        if (n == '{')
        {
            int end = text.IndexOf('}', i + 2);
            if (end > 0 && int.TryParse(text.AsSpan(i + 2, end - i - 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int code) && code is >= 0 and < 256)
            {
                o.Add((byte)code);
                return end + 1;
            }
        }
        if (n == '\\') { o.Add(92); return i + 2; }
        if (n == '@') { o.Add(64); return i + 2; }
        if (n == '*') { o.Add(127); return i + 2; }
        if (i + 2 < text.Length && Quarter(n) >= 0 && Quarter(text[i + 2]) >= 0)
        {
            int l = Quarter(n), r = Quarter(text[i + 2]);
            o.Add((byte)(128 + ((r & 1) != 0 ? 1 : 0) + ((l & 1) != 0 ? 2 : 0) + ((r & 2) != 0 ? 4 : 0) + ((l & 2) != 0 ? 8 : 0)));
            return i + 3;
        }
        o.Add(92);
        return i + 1;
    }

    // A block graphic's half: 1 the top quarter, 2 the bottom one
    private static int Quarter(char c) => c switch { ' ' => 0, '\'' => 1, '.' => 2, ':' => 3, _ => -1 };

    // The Unicode block characters for the Spectrum's block graphics 128 – 143
    private static readonly string Blocks = " ▝▘▀▗▐▚▜▖▞▌▛▄▟▙█";

    private static byte? BlockOf(char c)
    {
        int k = Blocks.IndexOf(c);
        return k > 0 ? (byte)(128 + k) : null;
    }

    // A line in tokens as a listing writes it
    public static string List(byte[] line)
    {
        var sb = new StringBuilder();
        bool quote = false, rem = false;
        for (int i = 0; i < line.Length; i++)
        {
            byte b = line[i];
            if (b == NumberMark && !quote && !rem && i + 5 < line.Length) { i += 5; continue; }
            if (!quote && !rem && b >= FirstToken)
            {
                var k = Keywords[b - FirstToken];
                bool word = char.IsLetter(k[0]);
                if (word && sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
                sb.Append(k);
                if (word) sb.Append(' ');
                if (b == TokenRem) rem = true;
                continue;
            }
            if (b == 34 && !rem) quote = !quote;
            sb.Append(CharText(b));
        }
        return sb.ToString().TrimEnd();
    }

    // A character as a listing writes it
    public static string CharText(byte b) => b switch
    {
        96 => "£",
        127 => "©",
        92 => "\\\\",
        >= 128 and <= 143 => "\\" + Half(b, 2, 8) + Half(b, 1, 4),
        >= 144 and <= 164 => "\\" + (char)('a' + b - 144),
        < 32 or > 127 => "\\{" + b + "}",
        _ => ((char)b).ToString(),
    };

    private static char Half(byte b, int top, int bottom) =>
        ((b & top) != 0, (b & bottom) != 0) switch { (false, false) => ' ', (true, false) => '\'', (false, true) => '.', _ => ':' };

    // ── Programs in the Spectrum's memory ─────────────────────────────────
    // A whole listing in the Spectrum's form: each line with its number and length, its numbers with
    // their five bytes
    public static byte[] Encode(string program)
    {
        bool capitals = KeywordsInCapitals(program);
        var o = new List<byte>();
        foreach (var raw in program.Replace("\r\n", "\n").Split('\n'))
        {
            var m = System.Text.RegularExpressions.Regex.Match(raw, @"^\s*(\d+)\s?(.*)$");
            if (!m.Success) continue;
            int number = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (number > 9999) continue;
            var body = WithNumbers(Tokenize(m.Groups[2].Value, capitals));
            o.Add((byte)(number >> 8));
            o.Add((byte)number);
            int len = body.Length + 1;
            o.Add((byte)len);
            o.Add((byte)(len >> 8));
            o.AddRange(body);
            o.Add(13);
        }
        return o.ToArray();
    }

    // The tokens with each number's five bytes after its digits (not in strings, REM or after BIN's
    // digits as a name would have them)
    private static byte[] WithNumbers(byte[] t)
    {
        var o = new List<byte>();
        bool quote = false, rem = false;
        for (int i = 0; i < t.Length;)
        {
            byte b = t[i];
            if (rem || quote) { if (b == 34 && !rem) quote = false; o.Add(b); i++; continue; }
            if (b == 34) { quote = true; o.Add(b); i++; continue; }
            if (b == TokenRem) { rem = true; o.Add(b); i++; continue; }
            bool afterName = o.Count > 0 && (char.IsLetterOrDigit((char)o[^1]) && o[^1] < 128);
            if ((b is >= (byte)'0' and <= (byte)'9' || b == '.') && !afterName)
            {
                int start = i;
                while (i < t.Length && (t[i] is >= (byte)'0' and <= (byte)'9' || t[i] == '.')) i++;
                if (i < t.Length && t[i] is (byte)'e' or (byte)'E')
                {
                    int j = i + 1;
                    if (j < t.Length && t[j] is (byte)'+' or (byte)'-') j++;
                    if (j < t.Length && t[j] is >= (byte)'0' and <= (byte)'9')
                    {
                        while (j < t.Length && t[j] is >= (byte)'0' and <= (byte)'9') j++;
                        i = j;
                    }
                }
                var digits = Encoding.ASCII.GetString(t, start, i - start);
                o.AddRange(t[start..i]);
                // BIN's digits stand for the number they make in binary
                bool bin = start > 0 && t[start - 1] == Token("BIN");
                double v = bin ? Convert.ToInt64(digits.Length == 0 ? "0" : digits, 2)
                    : double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
                o.Add(NumberMark);
                o.AddRange(Float(v));
                continue;
            }
            o.Add(b);
            i++;
        }
        return o.ToArray();
    }

    // A number in the Spectrum's five bytes: a whole number from -65535 to 65535 as 0, its sign
    // and two bytes; any other as an exponent and four bytes of mantissa, its top bit the sign
    public static byte[] Float(double v)
    {
        if (v == Math.Floor(v) && Math.Abs(v) <= 65535)
        {
            int n = (int)v;
            return n >= 0 ? [0, 0, (byte)n, (byte)(n >> 8), 0] : [0, 0xFF, (byte)(n + 65536), (byte)((n + 65536) >> 8), 0];
        }
        if (v == 0) return [0, 0, 0, 0, 0];
        int e = (int)Math.Floor(Math.Log2(Math.Abs(v))) + 1;
        double m = Math.Abs(v) / Math.Pow(2, e);          // 0.5 – 1
        if (m >= 1) { m /= 2; e++; }
        if (m < 0.5) { m *= 2; e--; }
        ulong mant = (ulong)Math.Round(m * 4294967296.0);
        if (mant >= 4294967296UL) { mant >>= 1; e++; }
        if (e + 128 is < 1 or > 255) return [0, 0, 0, 0, 0];
        var b = new byte[5];
        b[0] = (byte)(e + 128);
        b[1] = (byte)((mant >> 24) & 0x7F | (v < 0 ? 0x80u : 0));
        b[2] = (byte)(mant >> 16);
        b[3] = (byte)(mant >> 8);
        b[4] = (byte)mant;
        return b;
    }

    public static double FromFloat(byte[] b, int o)
    {
        if (b[o] == 0)
        {
            int n = b[o + 2] | b[o + 3] << 8;
            return b[o + 1] == 0xFF ? n - 65536 : n;
        }
        ulong mant = (ulong)(b[o + 1] | 0x80) << 24 | (ulong)b[o + 2] << 16 | (ulong)b[o + 3] << 8 | b[o + 4];
        double v = mant / 4294967296.0 * Math.Pow(2, b[o] - 128);
        return (b[o + 1] & 0x80) != 0 ? -v : v;
    }

    // A program in the Spectrum's form as a listing
    public static string Decode(byte[] prog)
    {
        var sb = new StringBuilder();
        int p = 0;
        while (p + 4 <= prog.Length)
        {
            int number = prog[p] << 8 | prog[p + 1];
            if (number > 16383) break;   // the variables follow the program
            int len = prog[p + 2] | prog[p + 3] << 8;
            if (p + 4 + len > prog.Length) len = prog.Length - p - 4;
            var line = prog[(p + 4)..(p + 4 + len)];
            if (line.Length > 0 && line[^1] == 13) line = line[..^1];
            sb.Append(number.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(List(line)).Append('\n');
            p += 4 + len;
        }
        return sb.ToString();
    }

    // ── Tapes ─────────────────────────────────────────────────────────────
    // A block of a tape: the flag (0 a header, 255 data) and the bytes between the flag and the checksum
    public sealed record Block(byte Flag, byte[] Data)
    {
        public bool IsHeader => Flag == 0 && Data.Length == 17;
        public int Type => Data[0];                                     // 0 program, 1 – 2 arrays, 3 bytes
        public string Name => Encoding.Latin1.GetString(Data, 1, 10).TrimEnd();
        public int Length => Data[11] | Data[12] << 8;
        public int Param1 => Data[13] | Data[14] << 8;                 // the line to start, or the address
        public int Param2 => Data[15] | Data[16] << 8;                 // the program's length without its variables
    }

    // The blocks of a .tap file (each its length, flag, bytes and checksum) or the standard-speed
    // blocks of a .tzx file (others are told of in skipped)
    public static List<Block> ReadTape(byte[] file, List<string>? skipped = null)
    {
        var blocks = new List<Block>();
        if (file.Length >= 10 && Encoding.ASCII.GetString(file, 0, 7) == "ZXTape!")
        {
            int p = 10;
            while (p < file.Length)
            {
                int id = file[p++];
                int len;
                switch (id)
                {
                    case 0x10: len = file[p + 2] | file[p + 3] << 8; Add(file.AsSpan(p + 4, Math.Min(len, file.Length - p - 4)).ToArray()); p += 4 + len; continue;
                    case 0x11: len = file[p + 15] | file[p + 16] << 8 | file[p + 17] << 16; Add(file.AsSpan(p + 18, Math.Min(len, file.Length - p - 18)).ToArray()); p += 18 + len; continue;
                    case 0x12: p += 4; continue;
                    case 0x13: p += 1 + file[p] * 2; continue;
                    case 0x14: len = file[p + 7] | file[p + 8] << 8 | file[p + 9] << 16; skipped?.Add("a pure data block"); p += 10 + len; continue;
                    case 0x15: len = file[p + 5] | file[p + 6] << 8 | file[p + 7] << 16; skipped?.Add("a direct recording"); p += 8 + len; continue;
                    case 0x20: case 0x23: case 0x24: p += 2; continue;
                    case 0x21: case 0x30: p += 1 + file[p]; continue;
                    case 0x22: case 0x25: case 0x27: continue;
                    case 0x26: p += 2 + (file[p] | file[p + 1] << 8) * 2; continue;
                    case 0x28: case 0x32: p += 2 + (file[p] | file[p + 1] << 8); continue;
                    case 0x2A: p += 4; continue;
                    case 0x2B: p += 5; continue;
                    case 0x31: p += 2 + file[p + 1]; continue;
                    case 0x33: p += 1 + file[p] * 3; continue;
                    case 0x35: p += 20 + (file[p + 16] | file[p + 17] << 8 | file[p + 18] << 16 | file[p + 19] << 24); continue;
                    case 0x5A: p += 9; continue;
                    default:
                        // A block it cannot step over: the rest of the tape is not read
                        skipped?.Add($"a block of type {id:X2} and what came after it");
                        return blocks;
                }
            }
            return blocks;
        }
        int q = 0;
        while (q + 2 <= file.Length)
        {
            int len = file[q] | file[q + 1] << 8;
            if (len < 2 || q + 2 + len > file.Length) break;
            Add(file.AsSpan(q + 2, len).ToArray());
            q += 2 + len;
        }
        return blocks;

        void Add(byte[] raw)
        {
            if (raw.Length >= 2) blocks.Add(new Block(raw[0], raw[1..^1]));
        }
    }

    // The programs on a tape: each header of a program and the data block after it, which has the
    // program's variables after the program, as SAVE saved them
    public static List<(string Name, byte[] Program, int Start, byte[] Variables)> Programs(List<Block> blocks)
    {
        var list = new List<(string, byte[], int, byte[])>();
        for (int i = 0; i + 1 < blocks.Count; i++)
            if (blocks[i].IsHeader && blocks[i].Type == 0 && !blocks[i + 1].IsHeader)
            {
                var data = blocks[i + 1].Data;
                int length = Math.Min(blocks[i].Param2, data.Length);
                list.Add((blocks[i].Name, data[..length], blocks[i].Param1, data[length..]));
            }
        return list;
    }

    // A variable as the Spectrum keeps it: a number (with a long name), a string, a FOR's variable
    // (its value), or an array of numbers or of characters with its sizes
    public sealed record Variable(string Name, bool IsString, double Number, string Text, int[]? Sizes, double[]? Numbers);

    // The variables area: each variable's kind in the top three bits of its first byte, its letter in
    // the rest; 128 ends it
    public static List<Variable> Variables(byte[] v)
    {
        var list = new List<Variable>();
        int p = 0;
        try
        {
            while (p < v.Length && v[p] != 0x80)
            {
                int kind = v[p] >> 5;
                string letter = ((char)('a' + (v[p] & 0x1F) - 1)).ToString();
                switch (kind)
                {
                    case 3:   // a number, one letter
                        list.Add(new Variable(letter, false, FromFloat(v, p + 1), "", null, null));
                        p += 6;
                        break;
                    case 5:   // a number with a longer name: the last letter has its top bit set
                    {
                        var name = new StringBuilder(letter);
                        int q = p + 1;
                        while (q < v.Length) { name.Append((char)char.ToLowerInvariant((char)(v[q] & 0x7F))); if ((v[q++] & 0x80) != 0) break; }
                        list.Add(new Variable(name.ToString(), false, FromFloat(v, q), "", null, null));
                        p = q + 5;
                        break;
                    }
                    case 7:   // a FOR's variable: its value, limit, step and where its loop is
                        list.Add(new Variable(letter, false, FromFloat(v, p + 1), "", null, null));
                        p += 19;
                        break;
                    case 2:   // a string
                    {
                        int len = v[p + 1] | v[p + 2] << 8;
                        list.Add(new Variable(letter + "$", true, 0, Encoding.Latin1.GetString(v, p + 3, len), null, null));
                        p += 3 + len;
                        break;
                    }
                    case 4: case 6:   // an array of numbers, or of characters
                    {
                        int len = v[p + 1] | v[p + 2] << 8;
                        int dims = v[p + 3];
                        var sizes = new int[dims];
                        for (int d = 0; d < dims; d++) sizes[d] = v[p + 4 + d * 2] | v[p + 5 + d * 2] << 8;
                        int at = p + 4 + dims * 2;
                        int count = sizes.Aggregate(1, (a, b) => a * b);
                        if (kind == 4)
                        {
                            var nums = new double[count];
                            for (int k = 0; k < count; k++) nums[k] = FromFloat(v, at + k * 5);
                            list.Add(new Variable(letter, false, 0, "", sizes, nums));
                        }
                        else list.Add(new Variable(letter + "$", true, 0, Encoding.Latin1.GetString(v, at, count), sizes, null));
                        p += 3 + len;
                        break;
                    }
                    default:
                        return list;
                }
            }
        }
        catch (ArgumentException) { }
        catch (IndexOutOfRangeException) { }
        return list;
    }

    // A tape with one program on it, as SAVE "name" LINE start writes it
    public static byte[] WriteTape(string name, string program, int start = 32768)
    {
        var prog = Encode(program);
        var header = new byte[17];
        header[0] = 0;
        var n = Encoding.Latin1.GetBytes(name.Length > 10 ? name[..10] : name.PadRight(10));
        n.CopyTo(header, 1);
        header[11] = (byte)prog.Length; header[12] = (byte)(prog.Length >> 8);
        header[13] = (byte)start; header[14] = (byte)(start >> 8);
        header[15] = (byte)prog.Length; header[16] = (byte)(prog.Length >> 8);
        var o = new MemoryStream();
        void Block(byte flag, byte[] data)
        {
            int len = data.Length + 2;
            o.WriteByte((byte)len); o.WriteByte((byte)(len >> 8));
            o.WriteByte(flag);
            o.Write(data);
            byte sum = flag;
            foreach (var b in data) sum ^= b;
            o.WriteByte(sum);
        }
        Block(0, header);
        Block(255, prog);
        return o.ToArray();
    }
}
