using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace AmosLikeBasic;

// AMOS's own program files (.amos): the program stored as tokens, followed by its memory banks.
// A port of AMOS_print_source and AMOS_decrypt_procedure from amostools by Stuart Caie
// (https://github.com/kyz/amostools, MIT licence); the token names are in AmosTokens.txt.
public static class AmosTokenised
{
    public sealed record Program(string Text, byte[]? Banks, List<string> Unknown);

    public static bool IsTokenised(byte[] d) =>
        d.Length >= 20 && d[0] == 'A' && d[1] == 'M' && d[2] == 'O' && d[3] == 'S' && (d[4] == ' ' || d[4] == 'P');

    private static Dictionary<int, (char Type, string Name)>? _tokens;
    private static readonly Dictionary<int, string> _params = new();

    // Every token: its key (slot << 16 | offset), type, name and parameter list ("0,0t0,0")
    internal static IEnumerable<(int Key, char Type, string Name, string Params)> AllTokens()
    {
        foreach (var (key, (type, name)) in Tokens())
            yield return (key, type, name, _params.TryGetValue(key, out var p) ? p : "");
    }

    private static Dictionary<int, (char Type, string Name)> Tokens()
    {
        if (_tokens != null) return _tokens;
        var t = new Dictionary<int, (char, string)>();
        using var s = typeof(AmosTokenised).Assembly.GetManifestResourceStream("AmosTokens.txt")
                      ?? throw new InvalidOperationException("AmosTokens.txt is missing");
        using var r = new StreamReader(s, Encoding.UTF8);
        while (r.ReadLine() is { } line)
        {
            if (line.StartsWith('#') || line.Length == 0) continue;
            var f = line.Split('\t');
            int key = int.Parse(f[0], CultureInfo.InvariantCulture) << 16 | int.Parse(f[1], NumberStyles.HexNumber);
            t[key] = (f[2].Length > 0 ? f[2][0] : 'I', f[3]);
            _params[key] = f.Length > 4 ? f[4] : "";
        }
        foreach (var (key, type, name) in Extra) t.TryAdd(key, (type, name));
        return _tokens = t;
    }

    // Tokens of extensions that amostools does not have, learnt from programs saved both as
    // .amos and as text: AMOSPro_TURBO_Plus in slot 8 and a fast icon command in slot 12
    private static readonly (int Key, char Type, string Name)[] Extra =
    [
        (8 << 16 | 0x1030, 'I', "Turbo Draw"), (8 << 16 | 0x1042, 'I', "Blitter Fill"),
        (8 << 16 | 0x1066, 'I', "Blitter Fill"), (8 << 16 | 0x108E, 'I', "Pt Play"),
        (8 << 16 | 0x10A8, 'I', "Pt Stop"), (8 << 16 | 0x10C6, 'I', "Pt Volume"),
        (8 << 16 | 0x10E6, 'O', "Pt Vu"), (8 << 16 | 0x1106, 'O', "Qsin"), (8 << 16 | 0x1114, 'O', "Qcos"),
        (8 << 16 | 0x121C, 'I', "Blitter Clear"), (8 << 16 | 0x1234, 'I', "Blitter Clear"),
        (8 << 16 | 0x1258, 'I', "Blitter Wait"), (8 << 16 | 0x12A4, 'I', "Blitter Copy Limit"),
        (8 << 16 | 0x12B2, 'I', "Blitter Copy"), (12 << 16 | 0x05AE, 'I', "F Paste Icon"),
    ];

    private static int Deek(byte[] b, int p) => b[p] << 8 | b[p + 1];
    private static uint Leek(byte[] b, int p) => (uint)(b[p] << 24 | b[p + 1] << 16 | b[p + 2] << 8 | b[p + 3]);

    public static Program Read(byte[] file)
    {
        if (!IsTokenised(file)) throw new InvalidDataException("not an AMOS program");
        int srcLen = (int)Leek(file, 16);
        int start = 20;
        if (start + srcLen > file.Length) srcLen = file.Length - start;
        var src = new byte[srcLen];
        Array.Copy(file, start, src, 0, srcLen);
        byte[]? banks = null;
        if (start + srcLen + 6 <= file.Length)
        {
            banks = new byte[file.Length - start - srcLen];
            Array.Copy(file, start + srcLen, banks, 0, banks.Length);
        }
        var unknown = new List<string>();
        return new Program(Print(src, unknown), banks, unknown);
    }

    private static string Print(byte[] src, List<string> unknown)
    {
        var table = Tokens();
        var o = new StringBuilder();
        int len = src.Length, linelen = 0, compiled = 0;
        for (int inpos = 0; inpos < len;)
        {
            if (compiled != 0)
            {
                o.Append("   ' COMPILED PROCEDURE -- cannot be read\n");
                inpos += compiled + 8 - linelen;
                if (inpos > len) break;
                compiled = 0;
            }
            int line = inpos;
            linelen = src[line] * 2;
            inpos += linelen;
            if (linelen == 0) break;
            if (inpos > len) linelen = len - (inpos - linelen);

            for (int i = src[line + 1]; i > 1; i--) o.Append(' ');
            bool addSpace = false, startOfLine = true, labelAtEol = false;
            int end = line + linelen;
            int p = line + 2;
            while (p + 1 < end)
            {
                int token = Deek(src, p);
                if (token == 0) break;
                p += 2;
                labelAtEol = false;
                if (token <= 0x0018)
                {
                    // A variable, label or procedure name
                    if (addSpace) o.Append(' ');
                    int nlen = src[p + 2];
                    for (int i = 0; i < nlen && p + 4 + i < len; i++)
                    {
                        byte c = src[p + 4 + i];
                        if (c == 0) break;
                        o.Append(char.ToUpperInvariant((char)c));
                    }
                    if (token == 0x000C)
                    {
                        if (!(src[p + 4] >= '0' && src[p + 4] <= '9')) o.Append(':');
                        addSpace = true;
                        labelAtEol = true;
                    }
                    else
                    {
                        if ((src[p + 3] & 1) != 0) o.Append('#');
                        else if ((src[p + 3] & 2) != 0) o.Append('$');
                        addSpace = false;
                    }
                    p += ((nlen & 1) != 0 ? 5 : 4) + nlen;
                }
                else if (token < 0x004E || token == 0x2B6A)
                {
                    // A number or a string
                    if (addSpace) { o.Append(' '); addSpace = false; }
                    switch (token)
                    {
                        case 0x001E: o.Append('%').Append(Convert.ToString(Leek(src, p), 2)); p += 4; break;
                        case 0x0026: p += Str(src, p, '"', o); break;
                        case 0x002E: p += Str(src, p, '\'', o); break;
                        case 0x0036: o.Append('$').Append(Leek(src, p).ToString("X")); p += 4; break;
                        case 0x003E: o.Append(((int)Leek(src, p)).ToString(CultureInfo.InvariantCulture)); p += 4; break;
                        case 0x0046: o.Append(Float(Leek(src, p))); p += 4; break;
                        case 0x2B6A: o.Append(Double(Leek(src, p), Leek(src, p + 4))); p += 8; break;
                        default: o.Append($"Illegal_Constant_{token:X4}"); break;
                    }
                }
                else
                {
                    int key;
                    if (token == 0x004E) { key = src[p] << 16 | Deek(src, p + 2); p += 4; }
                    else key = token;
                    if (table.TryGetValue(key, out var tok))
                    {
                        bool isParen = token == 0x0074;
                        bool isFunc = tok.Type is 'O' or '0' or '1' or '2' or 'V';
                        if (!isFunc && !startOfLine) addSpace = true;
                        if (!isParen && addSpace && !tok.Name.StartsWith(' ')) o.Append(' ');
                        o.Append(tok.Name);
                        addSpace = tok.Type == 'I';
                    }
                    else
                    {
                        string name = $"Extension_{key >> 16}_{key & 0xFFFF:X4}";
                        if (!unknown.Contains(name)) unknown.Add(name);
                        o.Append(' ').Append(name);
                        addSpace = true;
                    }
                    switch (token)
                    {
                        case 0x064A: case 0x0652:   // Rem and '
                        {
                            int n = src[p + 1];
                            for (int i = 0; i < n && p + 2 + i < len && src[p + 2 + i] != 0; i++) o.Append((char)src[p + 2 + i]);
                            p += 2 + n + (n & 1);
                            break;
                        }
                        case 0x023C: case 0x0250: case 0x0268: case 0x027E: case 0x02BE: case 0x02D0:
                        case 0x0404: case 0x25A4:
                            p += 2; break;
                        case 0x0290: case 0x029E: case 0x0316:
                            p += 4; break;
                        case 0x0376:   // Procedure: maybe encrypted, maybe compiled
                            if ((src[p + 6] & 0x20) != 0) Decrypt(src, p - 4);
                            if ((src[p + 6] & 0x10) != 0) compiled = (int)Leek(src, p);
                            p += 8;
                            break;
                        case 0x2A40: case 0x2A4A: case 0x2A54: case 0x2A64:
                            p += 6; break;
                    }
                }
                startOfLine = false;
            }
            if (addSpace && !labelAtEol) o.Append(' ');
            o.Append('\n');
        }
        return o.ToString();
    }

    private static int Str(byte[] s, int p, char quote, StringBuilder o)
    {
        int n = Deek(s, p);
        o.Append(quote);
        for (int i = 0; i < n && p + 2 + i < s.Length; i++) o.Append((char)s[p + 2 + i]);
        o.Append(quote);
        return n + 2 + (n & 1);
    }

    // AMOS's own floats: 24 bits of mantissa, then a 7-bit exponent
    private static string Float(uint v)
    {
        int e = (int)(v & 0x7F);
        float f = e != 0 ? (float)((v >> 8) * Math.Pow(2, e - 88)) : 0;
        var s = f.ToString("G6", CultureInfo.InvariantCulture);
        return s.Contains('.') || s.Contains('E') ? s : s + ".0";
    }

    private static string Double(uint vh, uint vl)
    {
        int e = (int)((vh >> 20) & 0x7FF);
        double dl = e != 0 ? vl * Math.Pow(2, e - 1075) : 0;
        double dh = e != 0 ? ((vh & 0xFFFFF) | 0x100000) * Math.Pow(2, e - 1043) : 0;
        var s = (dl + dh).ToString("G15", CultureInfo.InvariantCulture);
        return s.Contains('.') ? s : s + ".0";
    }

    private static void Decrypt(byte[] src, int at)
    {
        int len = src.Length - at;
        if (len < 12 || (src[at + 10] & 0x10) != 0) return;
        uint size = Leek(src, at + 4);
        if (len < size + 8 + 6) return;
        int line = at + src[at] * 2, next = line;
        int endline = at + (int)size + 8 + 6;
        uint key = (size << 8) | src[at + 11], key2 = 1, key3 = (uint)Deek(src, at + 8);
        while (line < endline)
        {
            line = next;
            if (src[line] == 0) return;
            next = line + src[line] * 2;
            for (line += 4; line < next;)
            {
                src[line++] ^= (byte)((key >> 8) & 0xFF);
                src[line++] ^= (byte)(key & 0xFF);
                key = (key & 0xFFFF0000) | ((key + key2) & 0xFFFF);
                key2 = (key2 + key3) & 0xFFFF;
                key = (key >> 1) | (key << 31);
            }
        }
        src[at + 10] ^= 0x20;
    }
}
