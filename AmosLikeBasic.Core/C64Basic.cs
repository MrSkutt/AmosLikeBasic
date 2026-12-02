using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace AmosLikeBasic;

// Commodore 64 BASIC V2 programs as the C64 keeps them: a line is "crunched" into tokens as it is
// typed (every keyword found anywhere outside strings, REM and DATA becomes one byte from 128, so
// "SCORE" holds the keyword OR), and a .PRG file is the lines one after the other from $0801. Text
// is PETSCII. A listing in a text file follows petcat's way (VICE's lister): keywords in small
// letters, unshifted letters small, shifted letters capitals, and control codes as {clr} or {red}.
public static class C64Basic
{
    // The tokens 128 – 203, in the C64's own order: crunching tries them in this order
    public static readonly string[] Keywords =
    [
        "END", "FOR", "NEXT", "DATA", "INPUT#", "INPUT", "DIM", "READ", "LET", "GOTO", "RUN", "IF", "RESTORE",
        "GOSUB", "RETURN", "REM", "STOP", "ON", "WAIT", "LOAD", "SAVE", "VERIFY", "DEF", "POKE", "PRINT#",
        "PRINT", "CONT", "LIST", "CLR", "CMD", "SYS", "OPEN", "CLOSE", "GET", "NEW", "TAB(", "TO", "FN", "SPC(",
        "THEN", "NOT", "STEP", "+", "-", "*", "/", "^", "AND", "OR", ">", "=", "<", "SGN", "INT", "ABS", "USR",
        "FRE", "POS", "SQR", "RND", "LOG", "EXP", "COS", "SIN", "TAN", "ATN", "PEEK", "LEN", "STR$", "VAL",
        "ASC", "CHR$", "LEFT$", "RIGHT$", "MID$", "GO",
    ];

    public const byte TokenRem = 143, TokenData = 131, TokenPrint = 153, Pi = 255;

    public static string? TokenName(byte b) =>
        b == Pi ? "{pi}" : b >= 128 && b - 128 < Keywords.Length ? Keywords[b - 128] : null;

    // ── Crunching ─────────────────────────────────────────────────────────
    // A line's text (without its number) in tokens and PETSCII, as the C64 crunches it. petcat: the
    // program is written petcat's way, so that capitals in strings are shifted letters; otherwise all
    // letters in strings are the C64's unshifted ones (capitals on its screen)
    public static byte[] Crunch(string text, bool petcat)
    {
        var o = new List<byte>();
        int i = 0;
        bool quote = false, data = false;
        while (i < text.Length)
        {
            char c = text[i];
            if (quote)
            {
                if (c == '"') { quote = false; o.Add(34); i++; continue; }
                i = Petscii.Read(text, i, petcat, o);
                continue;
            }
            if (c == '"') { quote = true; o.Add(34); i++; continue; }
            if (data)
            {
                if (c == ':') data = false;
                i = Petscii.Read(text, i, petcat, o);
                continue;
            }
            if (c == '?') { o.Add(TokenPrint); i++; continue; }
            if (c == 'π' || c == 'π') { o.Add(Pi); i++; continue; }
            if (text.AsSpan(i).StartsWith("{pi}", StringComparison.OrdinalIgnoreCase)) { o.Add(Pi); i += 4; continue; }
            int k = MatchKeyword(text, i);
            if (k >= 0)
            {
                byte tok = (byte)(128 + k);
                o.Add(tok);
                i += Keywords[k].Length;
                if (tok == TokenRem)
                {
                    // The rest of the line is the remark, as typed
                    while (i < text.Length) i = Petscii.Read(text, i, petcat, o);
                    break;
                }
                if (tok == TokenData) data = true;
                continue;
            }
            if (c is >= 'a' and <= 'z') { o.Add((byte)(c - 32)); i++; continue; }
            if (c is >= 'A' and <= 'Z') { o.Add((byte)c); i++; continue; }
            i = Petscii.Read(text, i, petcat, o);
        }
        return o.ToArray();
    }

    private static int MatchKeyword(string text, int i)
    {
        for (int k = 0; k < Keywords.Length; k++)
        {
            var kw = Keywords[k];
            if (i + kw.Length > text.Length) continue;
            bool ok = true;
            for (int j = 0; j < kw.Length && ok; j++)
                ok = char.ToUpperInvariant(text[i + j]) == kw[j];
            if (ok) return k;
        }
        return -1;
    }

    // ── .PRG files ────────────────────────────────────────────────────────
    public const int BasicStart = 0x0801;

    // A BASIC program saved from the C64: loaded at $0801 (or $0401 of the VIC-20 and PET), each
    // line linked to the next with line numbers going up
    public static bool IsProgram(byte[] prg)
    {
        if (prg.Length < 7) return false;
        int load = prg[0] | prg[1] << 8;
        if (load is not (0x0801 or 0x0401 or 0x1001 or 0x1201)) return false;
        int p = 2, last = -1, lines = 0;
        while (p + 4 <= prg.Length)
        {
            int link = prg[p] | prg[p + 1] << 8;
            if (link == 0) return lines > 0;
            int number = prg[p + 2] | prg[p + 3] << 8;
            if (number <= last || link <= load + p - 2) return false;
            last = number;
            int next = link - load + 2;
            if (next <= p + 4 || next > prg.Length) return false;
            if (prg[next - 1] != 0) return false;
            p = next;
            lines++;
        }
        return lines > 0;
    }

    // Where a .PRG's BASIC program ends: what comes after it (machine code a SYS starts, often) is
    // not part of the listing
    public static int ProgramEnd(byte[] prg)
    {
        int load = prg[0] | prg[1] << 8;
        int p = 2;
        while (p + 4 <= prg.Length)
        {
            int link = prg[p] | prg[p + 1] << 8;
            if (link == 0) return Math.Min(prg.Length, p + 2);
            int next = link - load + 2;
            if (next <= p || next > prg.Length) return prg.Length;
            p = next;
        }
        return prg.Length;
    }

    public sealed record Line(int Number, byte[] Tokens);

    public static List<Line> Lines(byte[] prg)
    {
        var lines = new List<Line>();
        int load = prg[0] | prg[1] << 8;
        int p = 2;
        while (p + 4 <= prg.Length)
        {
            int link = prg[p] | prg[p + 1] << 8;
            if (link == 0) break;
            int number = prg[p + 2] | prg[p + 3] << 8;
            int end = p + 4;
            while (end < prg.Length && prg[end] != 0) end++;
            lines.Add(new Line(number, prg[(p + 4)..end]));
            int next = link - load + 2;
            p = next > p ? next : end + 1;
        }
        return lines;
    }

    // The program as text, petcat's way
    public static string Decode(byte[] prg)
    {
        var sb = new StringBuilder();
        foreach (var l in Lines(prg))
            sb.Append(l.Number.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(List(l.Tokens)).Append('\n');
        return sb.ToString();
    }

    // A crunched line as text
    public static string List(byte[] t)
    {
        var sb = new StringBuilder();
        bool quote = false, rem = false;
        foreach (var b in t)
        {
            if (b == 34) { quote = !quote; sb.Append('"'); continue; }
            if (quote || rem) { sb.Append(Petscii.Write(b)); continue; }
            if (b >= 128 && TokenName(b) is { } name)
            {
                sb.Append(name == "{pi}" ? name : name.ToLowerInvariant());
                if (b == TokenRem) rem = true;
                continue;
            }
            sb.Append(Petscii.Write(b));
        }
        return sb.ToString();
    }

    // Text with a number on every line as a .PRG file loaded at $0801; lines without one are left out
    public static byte[] Encode(string text)
    {
        var src = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        bool petcat = IsPetcatCase(src);
        var o = new List<byte> { 0x01, 0x08 };
        int address = BasicStart;
        foreach (var raw in src)
        {
            var m = System.Text.RegularExpressions.Regex.Match(raw, @"^\s*(\d+)\s?(.*)$");
            if (!m.Success) continue;
            int number = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (number > 63999) continue;
            var tokens = Crunch(m.Groups[2].Value, petcat);
            int next = address + 4 + tokens.Length + 1;
            o.Add((byte)next); o.Add((byte)(next >> 8));
            o.Add((byte)number); o.Add((byte)(number >> 8));
            o.AddRange(tokens);
            o.Add(0);
            address = next;
        }
        o.Add(0); o.Add(0);
        return o.ToArray();
    }

    // Whether a listing is written petcat's way, in small letters (then capitals in its strings are
    // shifted letters), or in capitals as magazines printed them (then every letter is unshifted)
    public static bool IsPetcatCase(IEnumerable<string> lines)
    {
        int lower = 0, upper = 0;
        foreach (var line in lines)
        {
            if (line.TrimStart().StartsWith('\'')) continue;
            bool q = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"') { q = !q; continue; }
                if (q) continue;
                if (c == '{') { int e = line.IndexOf('}', i); if (e > i) { i = e; continue; } }
                if (c is >= 'a' and <= 'z') lower++;
                else if (c is >= 'A' and <= 'Z') upper++;
                // A remark is as it was typed
                if (i + 3 <= line.Length && string.Compare(line, i, "rem", 0, 3, StringComparison.OrdinalIgnoreCase) == 0) break;
            }
        }
        return lower > upper;
    }
}

// PETSCII, the C64's characters, and their names in a listing
public static class Petscii
{
    // Control codes and colours by their names in braces, as listings write them
    private static readonly (string Name, byte Code)[] Names =
    [
        ("clr", 147), ("home", 19), ("wht", 5), ("red", 28), ("grn", 30), ("blu", 31), ("blk", 144), ("pur", 156),
        ("yel", 158), ("cyn", 159), ("orng", 129), ("brn", 149), ("lred", 150), ("gry1", 151), ("gry2", 152),
        ("lgrn", 153), ("lblu", 154), ("gry3", 155), ("rvon", 18), ("rvof", 146), ("down", 17), ("up", 145),
        ("rght", 29), ("left", 157), ("inst", 148), ("del", 20), ("f1", 133), ("f3", 134), ("f5", 135),
        ("f7", 136), ("f2", 137), ("f4", 138), ("f6", 139), ("f8", 140), ("stop", 3), ("return", 13),
        ("swlc", 14), ("swuc", 142), ("dish", 8), ("ensh", 9), ("sret", 141), ("pi", 255),
        // Other names listings use
        ("clear", 147), ("cls", 147), ("white", 5), ("green", 30), ("blue", 31), ("black", 144), ("purple", 156),
        ("yellow", 158), ("cyan", 159), ("orange", 129), ("brown", 149), ("light red", 150), ("pink", 150),
        ("dark gray", 151), ("dark grey", 151), ("grey 1", 151), ("gray 1", 151), ("gray", 152), ("grey", 152),
        ("grey 2", 152), ("gray 2", 152), ("med gray", 152), ("light green", 153), ("light blue", 154),
        ("light gray", 155), ("light grey", 155), ("grey 3", 155), ("gray 3", 155), ("rvs on", 18), ("rvson", 18),
        ("reverse on", 18), ("rvs off", 146), ("rvsoff", 146), ("reverse off", 146), ("crsr down", 17),
        ("cursor down", 17), ("crsr up", 145), ("cursor up", 145), ("crsr right", 29), ("cursor right", 29),
        ("right", 29), ("crsr left", 157), ("cursor left", 157), ("insert", 148), ("delete", 20),
        ("lower case", 14), ("upper case", 142), ("space", 32), ("shift-space", 160), ("cbm-space", 160),
        ("shift space", 160), ("sspc", 160), ("lt. red", 150), ("dkgry", 151), ("ltgry", 155), ("ltgrn", 153), ("ltblu", 154),
    ];

    // The commodore key with a letter, and the shift and commodore keys with signs
    private const string CbmLetters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private static readonly byte[] CbmCodes =
        [176, 191, 188, 172, 177, 187, 165, 180, 162, 181, 161, 182, 167, 170, 185, 175, 171, 178, 174, 163, 184, 190, 179, 189, 183, 173];
    private static readonly (string Key, byte Shift, byte Cbm)[] Signs =
        [("*", 192, 223), ("+", 219, 166), ("-", 221, 220), ("@", 186, 164), ("£", 169, 168), ("pound", 169, 168), ("^", 222, 222), ("↑", 222, 222)];

    private static readonly Dictionary<string, byte> ByName = BuildNames();
    private static readonly string?[] NameOf = BuildNameOf();

    private static Dictionary<string, byte> BuildNames()
    {
        var d = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        foreach (var (n, c) in Names) d.TryAdd(n, c);
        for (int i = 0; i < 26; i++)
        {
            d[$"shift-{CbmLetters[i]}"] = (byte)(193 + i);
            d[$"cbm-{CbmLetters[i]}"] = CbmCodes[i];
            d[$"c={CbmLetters[i]}"] = CbmCodes[i];
            d[$"c-{CbmLetters[i]}"] = CbmCodes[i];
        }
        foreach (var (k, s, c) in Signs)
        {
            d.TryAdd($"shift-{k}", s);
            d.TryAdd($"cbm-{k}", c);
        }
        return d;
    }

    private static string?[] BuildNameOf()
    {
        var a = new string?[256];
        foreach (var (n, c) in Names) a[c] ??= n;
        a[32] = null;
        for (int i = 0; i < 26; i++) a[CbmCodes[i]] ??= "cbm-" + (char)('a' + i);
        foreach (var (k, s, c) in Signs)
        {
            if (k is "pound" or "↑") continue;
            a[s] ??= "shift-" + k;
            a[c] ??= "cbm-" + k;
        }
        a[160] = "sspc";
        return a;
    }

    // One character (or a {name}) of a string at i into PETSCII; returns where the next one starts
    public static int Read(string text, int i, bool petcat, List<byte> o)
    {
        char c = text[i];
        if (c == '{')
        {
            int e = text.IndexOf('}', i + 1);
            if (e > i && TryName(text[(i + 1)..e], o)) return e + 1;
        }
        if (c >= '' && c <= '') { o.Add((byte)(c - 0xE000)); return i + 1; }
        if (c >= '' && c <= '') { o.Add((byte)(c - 0xE100)); return i + 1; }
        if (c is >= 'a' and <= 'z') { o.Add((byte)(c - 32)); return i + 1; }
        if (c is >= 'A' and <= 'Z') { o.Add((byte)(petcat ? c + 128 : c)); return i + 1; }
        o.Add(c switch
        {
            '£' => 92, '↑' => 94, '←' => 95, '_' => 164, 'π' or 'π' => 255, '`' => 39, '~' => 126,
            '\\' => 92, '|' => 125, '\t' => 32,
            _ => c < 128 ? (byte)c : (byte)'?',
        });
        return i + 1;
    }

    // {clr}, {red}, {5 down}, {down*5}, {down 5}, {shift-a}, {cbm-+}, {$a0}, {160}
    private static bool TryName(string inner, List<byte> o)
    {
        var s = inner.Trim();
        if (s.Length == 0) return false;
        int count = 1;
        var m = System.Text.RegularExpressions.Regex.Match(s, @"^(\d+)\s*(\D.*)$");
        if (m.Success) { count = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture); s = m.Groups[2].Value.Trim(); }
        else
        {
            m = System.Text.RegularExpressions.Regex.Match(s, @"^(.*?\D)\s*[*\s]\s*(\d+)$");
            if (m.Success && !s.StartsWith('$')) { count = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture); s = m.Groups[1].Value.Trim(); }
        }
        byte code;
        if (s.StartsWith('$') && int.TryParse(s[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex) && hex < 256) code = (byte)hex;
        else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^\d+$") && int.Parse(s, CultureInfo.InvariantCulture) < 256) code = (byte)int.Parse(s, CultureInfo.InvariantCulture);
        else if (!ByName.TryGetValue(s, out code) && !ByName.TryGetValue(s.Replace(" ", ""), out code)) return false;
        if (count < 1 || count > 255) return false;
        for (int k = 0; k < count; k++) o.Add(code);
        return true;
    }

    // A PETSCII byte as listing text, petcat's way
    public static string Write(byte b)
    {
        if (b is >= 65 and <= 90) return ((char)(b + 32)).ToString();          // unshifted: small
        if (b is >= 193 and <= 218) return ((char)(b - 128)).ToString();       // shifted: capitals
        if (b is >= 97 and <= 122) return ((char)(b - 32)).ToString();
        if (b == 92) return "£";
        if (b == 94) return "↑";
        if (b == 95) return "←";
        if (b == 255) return "{pi}";
        if (b is >= 32 and < 127 && b != 34) return ((char)b).ToString();
        return NameOf[b] is { } n ? "{" + n + "}" : "{$" + b.ToString("x2", CultureInfo.InvariantCulture) + "}";
    }

    // The screen code a PETSCII character is drawn with (128 – 159 and 0 – 31 are controls)
    public static int ScreenCode(int p) => p switch
    {
        < 32 => -1,
        < 64 => p,
        < 96 => p - 64,
        < 128 => p - 32,
        < 160 => -1,
        < 192 => p - 64,
        < 255 => p - 128,
        _ => 94,
    };

    // A PETSCII text as plain text: unshifted letters as capitals (for file names and the log)
    public static string ToAscii(IEnumerable<byte> bytes)
    {
        var sb = new StringBuilder();
        foreach (var b in bytes)
            sb.Append(b switch
            {
                >= 193 and <= 218 => (char)(b - 128),
                >= 97 and <= 122 => (char)(b - 32),
                >= 32 and < 127 => (char)b,
                _ => '_',
            });
        return sb.ToString();
    }
}

// A C64 floppy disk image (.D64): 35 or 40 tracks of 256-byte sectors, the directory on track 18
public static class D64Disk
{
    // RecordLength: a REL file's, the bytes of each of its records
    public sealed record Entry(string Name, string Type, byte[] Data, int RecordLength = 0);

    // The record lengths of the REL files a folder holds ("NAME=64" lines), as Extract writes them
    public const string RecordsFile = ".c64rel";

    public const int Tracks = 35, Blocks = 683, ImageSize = 174848;

    private static readonly int[] SectorsPerTrack = BuildTracks();

    public static int Sectors(int track) => track is >= 1 and <= 40 ? SectorsPerTrack[track] : 0;

    private static int[] BuildTracks()
    {
        var a = new int[41];
        for (int t = 1; t <= 40; t++) a[t] = t <= 17 ? 21 : t <= 24 ? 19 : t <= 30 ? 18 : 17;
        return a;
    }

    public static int Offset(int track, int sector)
    {
        if (track < 1 || track > 40 || sector < 0 || sector >= SectorsPerTrack[track]) return -1;
        int o = 0;
        for (int t = 1; t < track; t++) o += SectorsPerTrack[t];
        return (o + sector) * 256;
    }

    public static bool IsDisk(byte[] d) => d.Length is 174848 or 175531 or 196608 or 197376;

    public static string DiskName(byte[] d)
    {
        int bam = Offset(18, 0);
        return bam < 0 || bam + 0xA2 > d.Length ? "" : Petscii.ToAscii(d.Skip(bam + 0x90).Take(16).TakeWhile(b => b != 0xA0)).Trim();
    }

    public static List<Entry> ReadFiles(byte[] d)
    {
        if (!IsDisk(d)) throw new InvalidDataException("not a C64 disk image (.D64)");
        var files = new List<Entry>();
        var seen = new HashSet<int>();
        int t = 18, s = 1;
        while (t != 0)
        {
            int o = Offset(t, s);
            if (o < 0 || o + 256 > d.Length || !seen.Add(o)) break;
            for (int e = 0; e < 8; e++)
            {
                int p = o + e * 32;
                int type = d[p + 2];
                if ((type & 7) == 0 || (type & 0x80) == 0) continue;
                var name = Petscii.ToAscii(d.Skip(p + 5).Take(16).TakeWhile(b => b != 0xA0)).Trim();
                var kind = (type & 7) switch { 1 => "SEQ", 2 => "PRG", 3 => "USR", 4 => "REL", _ => "DEL" };
                files.Add(new Entry(name, kind, ReadChain(d, d[p + 3], d[p + 4]), kind == "REL" ? d[p + 0x17] : 0));
            }
            t = d[o]; s = d[o + 1];
        }
        return files;
    }

    private static byte[] ReadChain(byte[] d, int t, int s)
    {
        var bytes = new List<byte>();
        var seen = new HashSet<int>();
        while (t != 0)
        {
            int o = Offset(t, s);
            if (o < 0 || o + 256 > d.Length || !seen.Add(o)) break;
            int nt = d[o], ns = d[o + 1];
            if (nt == 0) { bytes.AddRange(d.AsSpan(o + 2, Math.Max(0, Math.Min(254, ns - 1))).ToArray()); break; }
            bytes.AddRange(d.AsSpan(o + 2, 254).ToArray());
            t = nt; s = ns;
        }
        return bytes.ToArray();
    }

    // A file name the computer can keep: what a file system does not allow becomes _
    public static string FileName(Entry e)
    {
        var n = new string(e.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is '*' or '?' or ':' or '/' or '\\' ? '_' : c).ToArray()).Trim();
        if (n.Length == 0) n = "_";
        return n + "." + e.Type.ToLowerInvariant();
    }

    // The files of a disk into a folder, with the disk's name in it (see AdfDisk.DiskMarker)
    public static string Extract(string imagePath, string folder)
    {
        var d = File.ReadAllBytes(imagePath);
        Directory.CreateDirectory(folder);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in ReadFiles(d))
        {
            var name = FileName(f);
            for (int k = 2; !used.Add(name); k++) name = Path.GetFileNameWithoutExtension(FileName(f)) + "_" + k + Path.GetExtension(name);
            File.WriteAllBytes(Path.Combine(folder, name), f.Data);
        }
        File.WriteAllText(Path.Combine(folder, AdfDisk.DiskMarker), DiskName(d));
        var rel = ReadFiles(d).Where(f => f.Type == "REL" && f.RecordLength > 0)
            .Select(f => Path.GetFileNameWithoutExtension(FileName(f)) + "=" + f.RecordLength).ToList();
        if (rel.Count > 0) File.WriteAllLines(Path.Combine(folder, RecordsFile), rel);
        return folder;
    }

    // A disk image of files, as a 1541 would write them: the directory on track 18, the files from
    // track 17 outwards with every tenth sector, as the drive does. The blocks in `reserved` (track
    // and sector as Offset gives them, / 256) are left for what is put there afterwards, and are used
    // in the BAM
    public static byte[] Build(string diskName, IReadOnlyList<Entry> files, ISet<int> reserved)
    {
        var d = new byte[ImageSize];
        var used = new bool[Blocks];
        foreach (var r in reserved) if (r >= 0 && r < Blocks) used[r] = true;
        int B(int t, int s) => Offset(t, s) / 256;
        used[B(18, 0)] = true;

        var order = Enumerable.Range(1, 17).Reverse().Concat(Enumerable.Range(19, 17)).ToArray();
        int ti = 0, sector = 0;
        (int T, int S)? Next()
        {
            for (; ti < order.Length; ti++, sector = 0)
            {
                int t = order[ti], n = SectorsPerTrack[t];
                int start = sector == 0 ? 0 : (sector + 10) % n;
                for (int k = 0; k < n; k++)
                {
                    int s = (start + k) % n;
                    if (used[B(t, s)]) continue;
                    used[B(t, s)] = true;
                    sector = s;
                    return (t, s);
                }
            }
            return null;
        }

        var entries = new List<(Entry E, int T, int S, int Blocks)>();
        foreach (var f in files)
        {
            int count = Math.Max(1, (f.Data.Length + 253) / 254);
            var blocks = new List<(int T, int S)>();
            for (int i = 0; i < count; i++)
            {
                var b = Next();
                if (b == null) break;
                blocks.Add(b.Value);
            }
            if (blocks.Count < count) break;   // the disk is full
            for (int i = 0; i < count; i++)
            {
                int o = Offset(blocks[i].T, blocks[i].S);
                int from = i * 254, len = Math.Min(254, f.Data.Length - from);
                if (i + 1 < count) { d[o] = (byte)blocks[i + 1].T; d[o + 1] = (byte)blocks[i + 1].S; }
                else { d[o] = 0; d[o + 1] = (byte)(Math.Max(0, len) + 1); }
                if (len > 0) f.Data.AsSpan(from, len).CopyTo(d.AsSpan(o + 2));
            }
            entries.Add((f, blocks[0].T, blocks[0].S, count));
        }

        // The directory: eight files to a sector, on 18/1, 18/4, 18/7 ...
        int dirSectors = Math.Clamp((entries.Count + 7) / 8, 1, 18);
        int[] dir = [1, 4, 7, 10, 13, 16, 2, 5, 8, 11, 14, 17, 3, 6, 9, 12, 15, 18];
        for (int i = 0; i < dirSectors; i++)
        {
            int o = Offset(18, dir[i]);
            used[B(18, dir[i])] = true;
            if (i + 1 < dirSectors) { d[o] = 18; d[o + 1] = (byte)dir[i + 1]; } else { d[o] = 0; d[o + 1] = 0xFF; }
            for (int e = 0; e < 8 && i * 8 + e < entries.Count; e++)
            {
                var (f, t, s, n) = entries[i * 8 + e];
                int p = o + e * 32;
                d[p + 2] = (byte)(0x80 | f.Type switch { "SEQ" => 1, "USR" => 3, "REL" => 4, "DEL" => 0, _ => 2 });
                d[p + 3] = (byte)t; d[p + 4] = (byte)s;
                Name(d, p + 5, f.Name);
                if (f.Type == "REL") d[p + 0x17] = (byte)f.RecordLength;
                d[p + 0x1E] = (byte)n; d[p + 0x1F] = (byte)(n >> 8);
            }
        }

        // The BAM: the free blocks of each track, the disk's name and its ID
        int bam = Offset(18, 0);
        d[bam] = 18; d[bam + 1] = 1; d[bam + 2] = 0x41;
        for (int t = 1; t <= Tracks; t++)
        {
            int p = bam + 4 * t, free = 0;
            for (int s = 0; s < SectorsPerTrack[t]; s++)
                if (!used[B(t, s)]) { free++; d[p + 1 + s / 8] |= (byte)(1 << (s % 8)); }
            d[p] = (byte)free;
        }
        Name(d, bam + 0x90, diskName);
        d[bam + 0xA0] = d[bam + 0xA1] = 0xA0;
        d[bam + 0xA2] = (byte)'2'; d[bam + 0xA3] = (byte)'A'; d[bam + 0xA4] = 0xA0;
        d[bam + 0xA5] = (byte)'2'; d[bam + 0xA6] = (byte)'A';
        for (int i = 0xA7; i <= 0xAA; i++) d[bam + i] = 0xA0;
        return d;
    }

    // A name of up to 16 letters in PETSCII, filled out with shifted spaces
    private static void Name(byte[] d, int at, string name)
    {
        for (int i = 0; i < 16; i++)
            d[at + i] = i < name.Length ? (byte)(name[i] is >= 'a' and <= 'z' ? name[i] - 32 : name[i] & 0xFF) : (byte)0xA0;
    }
}
