using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace AmosLikeBasic;

// A STOS BASIC program as STOS saves it (.BAS): its lines turned back into text, and the memory
// banks saved after them. The format was read from the files themselves and from the keyword table
// in STOS's interpreter (Tools/make_stos_tokens.py):
//
//   "Lionpoulos", a long with the length of the rest, a long with the length of the lines, and 15
//   longs for banks 1 – 15 (a flag byte and a 24-bit length); then the lines, then the banks.
//   A line is a word with its length, a word with its number, the tokens and a 0. Numbers, strings,
//   variables and the targets of jumps keep their 4-byte values on even addresses, after a pad byte.
public static class StosTokenised
{
    public const string ProgramMagic = "Lionpoulos", BankMagic = "Lionpoubnk";

    public static bool IsProgram(byte[] d) => Starts(d, ProgramMagic);
    public static bool IsBankFile(byte[] d) => Starts(d, BankMagic);

    private static bool Starts(byte[] d, string magic)
    {
        if (d.Length < magic.Length) return false;
        for (int i = 0; i < magic.Length; i++) if (d[i] != magic[i]) return false;
        return true;
    }

    private static Dictionary<int, string>? _names;

    // The names of the tokens: one byte (0x80 – 0xF9), 0xA0 / 0xB8 and a byte, or 0xA8 (an extension's
    // instruction) with the extension's slot and its token
    private static Dictionary<int, string> Names()
    {
        if (_names != null) return _names;
        var names = new Dictionary<int, string>();
        using var s = typeof(StosTokenised).Assembly.GetManifestResourceStream("StosTokens.txt")
                      ?? throw new InvalidOperationException("StosTokens.txt is missing");
        using var r = new StreamReader(s);
        while (r.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            int sp = line.IndexOf(' ');
            names[int.Parse(line[..sp], NumberStyles.HexNumber)] = line[(sp + 1)..];
        }
        return _names = names;
    }

    private static int Word(byte[] d, int p) => d[p] << 8 | d[p + 1];
    private static uint Long(byte[] d, int p) => (uint)(d[p] << 24 | d[p + 1] << 16 | d[p + 2] << 8 | d[p + 3]);

    // The program as text, one STOS line per line, with its line numbers
    public static string Decode(byte[] d, List<string>? notes = null)
    {
        if (!IsProgram(d)) throw new InvalidDataException("not a STOS program (it does not start with Lionpoulos)");
        var names = Names();
        var sb = new StringBuilder();
        int end = (int)Math.Min(d.Length, 0x4E + Long(d, 14));
        int p = 0x4E;
        var unknownExtensions = new SortedSet<string>();
        while (p + 4 <= end)
        {
            int len = Word(d, p);
            if (len < 4) break;
            int number = Word(d, p + 2);
            sb.Append(number.ToString(CultureInfo.InvariantCulture)).Append(' ')
              .Append(DecodeLine(d, p + 4, Math.Min(end, p + len), names, unknownExtensions)).Append('\n');
            p += len;
        }
        if (notes != null && unknownExtensions.Count > 0)
            notes.Add("Uses STOS extensions that AMOS Like Basic does not know: " + string.Join(", ", unknownExtensions));
        return sb.ToString();
    }

    private static string DecodeLine(byte[] d, int start, int end, Dictionary<int, string> names, SortedSet<string> unknownExtensions)
    {
        var parts = new List<string>();
        int i = start;
        void Align() { if (((i - start) & 1) != 0) i++; }
        while (i < end)
        {
            int t = d[i++];
            if (t == 0) break;
            if (t < 0x80) { parts.Add(((char)t).ToString()); continue; }
            switch (t)
            {
                case 0xFE:   // a whole number
                    Align(); parts.Add(((int)Long(d, i)).ToString(CultureInfo.InvariantCulture)); i += 4; continue;
                case 0xFD:   // a hex number
                    Align(); parts.Add("$" + Long(d, i).ToString("X", CultureInfo.InvariantCulture)); i += 4; continue;
                case 0xFB:   // a binary number
                    Align(); parts.Add("%" + Convert.ToString(Long(d, i), 2)); i += 4; continue;
                case 0xFF:   // a decimal number: a double, or a single in Motorola's fast format ended by $12345678
                {
                    Align();
                    double v;
                    if (Long(d, i + 4) == 0x12345678)
                    {
                        uint m = Long(d, i) >> 8; int e = d[i + 3];
                        v = m / 16777216.0 * Math.Pow(2, (e & 0x7F) - 64) * ((e & 0x80) != 0 ? -1 : 1);
                        v = Math.Round(v, 6);
                    }
                    else v = BitConverter.Int64BitsToDouble((long)((ulong)Long(d, i) << 32 | Long(d, i + 4)));
                    i += 8;
                    var s = v.ToString("0.0#########", CultureInfo.InvariantCulture);
                    parts.Add(s);
                    continue;
                }
                case 0xFC:   // a string
                {
                    Align();
                    int len = Word(d, i + 2);
                    i += 4;
                    parts.Add("\"" + Encoding.Latin1.GetString(d, i, Math.Min(len, end - i)) + "\"");
                    i += len;
                    continue;
                }
                case 0xFA:   // a variable: its length and kind (0x80 text, 0x40 decimal, 0x20 array), 3 bytes, its name
                {
                    Align();
                    int len = d[i] & 0x1F;
                    i += 4;
                    parts.Add(" " + Encoding.Latin1.GetString(d, i, Math.Min(len, end - i)).ToLowerInvariant() + " ");
                    i += len;
                    continue;
                }
                case 0x8A:   // rem and ', to the end of the line
                {
                    int z = Array.IndexOf(d, (byte)0, i, end - i);
                    var text = Encoding.Latin1.GetString(d, i, (z < 0 ? end : z) - i);
                    bool first = parts.Count == 0 || string.Concat(parts).Trim().Length == 0;
                    return (first ? "" : Tidy(string.Concat(parts)) + " : ") + "rem" + text;
                }
                case 0xA0:
                case 0xB8:
                {
                    int code = t << 8 | d[i++];
                    parts.Add(" " + (names.TryGetValue(code, out var n) ? n : $"token_{code:X4}") + " ");
                    continue;
                }
                case 0xA8:   // an extension's instruction, and below its function
                case 0xC0:
                {
                    int slot = d[i], tok = d[i + 1];
                    i += 2;
                    if (t == 0xA8 && names.TryGetValue(0xA80000 | slot << 8 | tok, out var en)) { parts.Add(" " + en + " "); continue; }
                    var name = $"Extension_{(char)('A' + slot)}_{tok:X2}";
                    unknownExtensions.Add(((char)('A' + slot)).ToString());
                    parts.Add(" " + name + " ");
                    continue;
                }
            }
            parts.Add(" " + (names.TryGetValue(t, out var name1) ? name1 : $"token_{t:X2}") + " ");
            // Jumps and loops keep where they go after them
            if (t is 0x98 or 0x99 or 0x9A or 0x9B or 0x9C or 0x9D or 0x9E or 0x9F) { Align(); i += 4; }
        }
        return Tidy(string.Concat(parts));
    }

    // Spaces as STOS lists a line: one between words, none before , ; ) or after (
    private static string Tidy(string s)
    {
        var sb = new StringBuilder();
        bool q = false;
        foreach (char c in s)
        {
            if (c == '"') q = !q;
            if (!q && c == ' ')
            {
                if (sb.Length == 0 || sb[^1] is ' ' or '(') continue;
            }
            else if (!q && c is ',' or ';' or ')' && sb.Length > 0 && sb[^1] == ' ') sb.Length--;
            sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    // ── Banks ─────────────────────────────────────────────────────────────
    // The banks saved after a program's lines, by number
    public static List<StosBank> ProgramBanks(byte[] d)
    {
        var banks = new List<StosBank>();
        if (!IsProgram(d) || d.Length < 0x4E) return banks;
        long p = 0x4E + Long(d, 14);
        for (int n = 1; n <= 15; n++)
        {
            uint e = Long(d, 14 + n * 4);
            int len = (int)(e & 0xFFFFFF), flags = (int)(e >> 24);
            if (len == 0) continue;
            if (p + len > d.Length) break;
            banks.Add(new StosBank(n, flags, d[(int)p..(int)(p + len)]));
            p += len;
        }
        return banks;
    }

    // A bank saved on its own (.MBK): "Lionpoubnk", its number, its flags and length, its data
    public static StosBank? BankFile(byte[] d)
    {
        if (!IsBankFile(d) || d.Length < 18) return null;
        int number = (int)Long(d, 10);
        uint e = Long(d, 14);
        int len = (int)Math.Min(e & 0xFFFFFF, d.Length - 18);
        return new StosBank(number, (int)(e >> 24), d[18..(18 + len)]);
    }
}

// A STOS memory bank: a screen (32000 bytes of picture and its palette), sprites, a packed picture,
// music, or memory a program keeps its own data in
public sealed record StosBank(int Number, int Flags, byte[] Data)
{
    public const uint SpriteMagic = 0x19861987, PackedMagic = 0x06071963, MusicMagic = 0x13490157;

    public string Kind
    {
        get
        {
            uint magic = Data.Length >= 4 ? (uint)(Data[0] << 24 | Data[1] << 16 | Data[2] << 8 | Data[3]) : 0;
            if (magic == SpriteMagic) return "Sprites";
            if (magic == PackedMagic) return "Packed picture";
            if (magic == MusicMagic) return "Music";
            if ((Flags & 0x7F) == 2 && Data.Length >= 32032) return "Screen";
            return "Data";
        }
    }
}

// Pictures of the Atari ST: screen memory, where every 16 dots are a word for each bitplane, one
// after the other, and the files of Degas (.PI1 – .PI3, packed .PC1 – .PC3) and Neochrome (.NEO)
public static class StPicture
{
    public sealed record Picture(int Width, int Height, int Planes, byte[] Pixels, int[] Palette);

    public static (int W, int H, int Planes) Size(int resolution) => resolution switch
    {
        1 => (640, 200, 2),
        2 => (640, 400, 1),
        _ => (320, 200, 4),
    };

    // ST colour $RGB, three bits each, as 0xRRGGBB
    public static int Rgb(int st) =>
        Level(st >> 8) << 16 | Level(st >> 4) << 8 | Level(st);

    private static int Level(int v) => (v & 7) * 255 / 7;

    // 0xRRGGBB as an ST colour
    public static int ToSt(int rgb) =>
        ((rgb >> 16 & 255) * 7 + 127) / 255 << 8 | ((rgb >> 8 & 255) * 7 + 127) / 255 << 4 | ((rgb & 255) * 7 + 127) / 255;

    public static byte[] Pixels(byte[] screen, int offset, int resolution)
    {
        var (w, h, planes) = Size(resolution);
        var pix = new byte[w * h];
        int lineBytes = w / 8 * planes;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int group = offset + y * lineBytes + (x >> 4) * planes * 2;
                int bit = 15 - (x & 15);
                int c = 0;
                for (int pl = 0; pl < planes; pl++)
                {
                    int at = group + pl * 2;
                    if (at + 1 >= screen.Length) continue;
                    if (((screen[at] << 8 | screen[at + 1]) >> bit & 1) != 0) c |= 1 << pl;
                }
                pix[y * w + x] = (byte)c;
            }
        return pix;
    }

    // Indexed dots back into screen memory, so that a packed picture can go over part of a screen
    public static byte[] ToScreen(byte[] pixels, int resolution)
    {
        var (w, h, planes) = Size(resolution);
        var screen = new byte[32000];
        int lineBytes = w / 8 * planes;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int c = pixels.Length > y * w + x ? pixels[y * w + x] : 0;
                if (c == 0) continue;
                int group = y * lineBytes + (x >> 4) * planes * 2, bit = 15 - (x & 15);
                for (int pl = 0; pl < planes; pl++)
                    if ((c >> pl & 1) != 0)
                    {
                        int at = group + pl * 2 + (bit >= 8 ? 0 : 1);
                        screen[at] |= (byte)(1 << (bit & 7));
                    }
            }
        return screen;
    }

    public static int[] Palette(byte[] d, int offset)
    {
        var pal = new int[16];
        for (int i = 0; i < 16 && offset + i * 2 + 1 < d.Length; i++)
            pal[i] = Rgb(d[offset + i * 2] << 8 | d[offset + i * 2 + 1]);
        return pal;
    }

    // A screen bank of STOS: the picture and, after it, its 16 colours
    public static Picture FromScreenBank(byte[] bank, int resolution)
    {
        var (w, h, planes) = Size(resolution);
        return new Picture(w, h, planes, Pixels(bank, 0, resolution), Palette(bank, 32000));
    }

    public static Picture Load(string path)
    {
        var d = File.ReadAllBytes(path);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".neo")
        {
            int res = d[3] & 3;
            var (w, h, planes) = Size(res);
            return new Picture(w, h, planes, Pixels(d, 128, res), Palette(d, 4));
        }
        if (d.Length < 34) throw new InvalidDataException($"{Path.GetFileName(path)} is too short for a picture");
        int resolution = d[1] & 3;
        bool packed = (d[0] & 0x80) != 0;
        var data = packed ? UnpackDegas(d, 34, resolution) : d[34..];
        var size = Size(resolution);
        return new Picture(size.W, size.H, size.Planes, Pixels(data, 0, resolution), Palette(d, 2));
    }

    // Degas' packed pictures: every line is packed plane by plane, with the bytes counted as in PackBits
    private static byte[] UnpackDegas(byte[] d, int p, int resolution)
    {
        var (w, h, planes) = Size(resolution);
        int planeBytes = w / 8;
        var screen = new byte[32000];
        var line = new byte[planeBytes * planes];
        for (int y = 0; y < h; y++)
        {
            int n = 0;
            while (n < line.Length && p < d.Length)
            {
                int c = (sbyte)d[p++];
                if (c >= 0)
                    for (int k = 0; k <= c && n < line.Length && p < d.Length; k++) line[n++] = d[p++];
                else if (c != -128 && p < d.Length)
                {
                    byte b = d[p++];
                    for (int k = 0; k < 1 - c && n < line.Length; k++) line[n++] = b;
                }
            }
            // The line is plane after plane; the screen has the planes word by word
            for (int pl = 0; pl < planes; pl++)
                for (int x = 0; x < planeBytes; x += 2)
                {
                    int at = y * planeBytes * planes + x * planes + pl * 2;
                    screen[at] = line[pl * planeBytes + x];
                    screen[at + 1] = line[pl * planeBytes + x + 1];
                }
        }
        return screen;
    }
}
