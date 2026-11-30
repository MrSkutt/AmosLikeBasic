using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AmosLikeBasic;

// AMOS memory banks: .abk files, and the banks saved after a program in a .amos file (AmBs).
// The formats are those described at exotica.org.uk and read by dumpamos in amostools by
// Stuart Caie (https://github.com/kyz/amostools, MIT licence): sprites (AmSp, bank 1), icons
// (AmIc, bank 2), and AmBk banks such as Pac.Pic. pictures, Tracker modules and Samples.
public sealed class AmosBank
{
    public int Number { get; init; }
    public string Type { get; init; } = "";          // "Sprites", "Icons", "Pac.Pic.", "Tracker", "Samples", ...
    public List<AmosBankImage> Images { get; } = new();
    public int[] Palette { get; init; } = new int[32];   // 0xRRGGBB
    public byte[] Data { get; init; } = [];          // the contents of an AmBk bank, after its header
}

// One sprite or icon: a colour index per pixel and its hot spot
public sealed record AmosBankImage(int Width, int Height, int Depth, int HotX, int HotY, byte[] Pixels);

public static class AmosBanks
{
    private const uint AmBs = 0x416D4273, AmBk = 0x416D426B, AmSp = 0x416D5370, AmIc = 0x416D4963;

    private static int Deek(byte[] b, int p) => b[p] << 8 | b[p + 1];
    private static uint Leek(byte[] b, int p) => (uint)(b[p] << 24 | b[p + 1] << 16 | b[p + 2] << 8 | b[p + 3]);

    // All the banks in a file: one bank, or an AmBs list of banks
    public static List<AmosBank> Read(byte[] d)
    {
        var banks = new List<AmosBank>();
        if (d.Length < 6) return banks;
        if (Leek(d, 0) == AmBs)
        {
            int count = Deek(d, 4), pos = 6;
            while (count-- > 0 && pos < d.Length)
            {
                int len = Length(d, pos);
                if (len <= 0) break;
                if (ReadOne(d, pos, len) is { } b) banks.Add(b);
                pos += len;
            }
        }
        else if (ReadOne(d, 0, Length(d, 0)) is { } b) banks.Add(b);
        return banks;
    }

    private static int Length(byte[] d, int at)
    {
        int left = d.Length - at;
        if (left < 6) return 0;
        uint id = Leek(d, at);
        if (id == AmSp || id == AmIc)
        {
            int n = Deek(d, at + 4), pos = 6;
            while (n-- > 0)
            {
                if (pos + 10 > left) return 0;
                int w = Deek(d, at + pos) * 2, h = Deek(d, at + pos + 2), dep = Deek(d, at + pos + 4);
                pos += 10 + w * h * dep;
            }
            pos += 64;
            return pos > left ? 0 : pos;
        }
        if (id == AmBk && left >= 20)
        {
            int len = (int)((Leek(d, at + 8) & 0x0FFFFFFF) + 20 - 8);
            return len > left ? 0 : len;
        }
        return 0;
    }

    private static AmosBank? ReadOne(byte[] d, int at, int len)
    {
        if (len <= 0) return null;
        uint id = Leek(d, at);
        if (id == AmSp || id == AmIc)
        {
            var pal = new int[32];
            int palAt = at + len - 64;
            for (int i = 0; i < 32; i++) pal[i] = Rgb12(Deek(d, palAt + i * 2));
            var bank = new AmosBank { Number = id == AmSp ? 1 : 2, Type = id == AmSp ? "Sprites" : "Icons", Palette = pal };
            int n = Deek(d, at + 4), p = at + 6;
            for (int i = 0; i < n; i++)
            {
                int wBytes = Deek(d, p) * 2, h = Deek(d, p + 2), dep = Deek(d, p + 4);
                int hx = Deek(d, p + 6), hy = Deek(d, p + 8);
                int w = wBytes * 8;
                var pix = new byte[w * h];
                // The planes one after the other: all lines of plane 0, then plane 1, ...
                for (int pl = 0; pl < dep; pl++)
                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++)
                            if ((d[p + 10 + pl * wBytes * h + y * wBytes + (x >> 3)] & (0x80 >> (x & 7))) != 0)
                                pix[y * w + x] |= (byte)(1 << pl);
                bank.Images.Add(new AmosBankImage(w, h, dep, (short)hx, (short)hy, pix));
                p += 10 + wBytes * h * dep;
            }
            return bank;
        }
        if (id == AmBk)
        {
            var type = Encoding.ASCII.GetString(d, at + 12, 8).TrimEnd(' ', '\0');
            var data = new byte[len - 20];
            Array.Copy(d, at + 20, data, 0, data.Length);
            return new AmosBank { Number = Deek(d, at + 4), Type = type, Data = data };
        }
        return null;
    }

    public static int Rgb12(int v) => ((v >> 8) & 15) * 17 << 16 | ((v >> 4) & 15) * 17 << 8 | (v & 15) * 17;

    // A Pac.Pic. bank (Pack ... To bank): the picture as colour indexes, with its palette if the
    // bank has a screen header. Port of decode_pacpic in dumpamos.
    public static (int Width, int Height, int Planes, byte[] Pixels, int[]? Palette)? UnpackPicture(byte[] bankData)
    {
        // The bank's data starts after the 20-byte bank header; the picture code counts from there
        var src = new byte[bankData.Length + 20];
        Array.Copy(bankData, 0, src, 20, bankData.Length);
        int len = src.Length;
        if (len < 24) return null;
        uint magic = Leek(src, 20);
        int s;
        int[]? palette = null;
        if (len > 134 && magic is 0x12031990 or 0x00031990 or 0x12030090)
        {
            palette = new int[32];
            for (int i = 0; i < 32; i++) palette[i] = Rgb12(Deek(src, 20 + 26 + i * 2));
            s = 110;
        }
        else if (len > 44 && magic is 0x06071963 or 0x06070063) s = 20;
        else return null;

        int width = Deek(src, s + 8), lumps = Deek(src, s + 10), lumpHeight = Deek(src, s + 12), planes = Deek(src, s + 14);
        int rleOffset = (int)Leek(src, s + 16), pointsOffset = (int)Leek(src, s + 20);
        if (rleOffset > len - s || pointsOffset > len - s) return null;
        int lineBytes = width * planes, height = lumps * lumpHeight;
        var planar = new byte[lineBytes * height];

        int rbit = 7, rrbit = 6;
        int pic = s + 24, rle = s + rleOffset, points = s + pointsOffset;
        byte picByte = src[pic++], rleByte = src[rle++];
        if ((src[points] & 0x80) != 0) rleByte = src[rle++];
        int plane = 0;
        try
        {
            for (int i = 0; i < planes; i++)
            {
                int lumpStart = plane;
                for (int j = 0; j < lumps; j++)
                {
                    int lumpOffset = lumpStart;
                    for (int k = 0; k < width; k++)
                    {
                        int dp = lumpOffset;
                        for (int l = 0; l < lumpHeight; l++)
                        {
                            if ((rleByte & (1 << rbit--)) != 0) picByte = src[pic++];
                            planar[dp] = picByte;
                            dp += lineBytes;
                            if (rbit < 0)
                            {
                                rbit = 7;
                                if ((src[points] & (1 << rrbit--)) != 0) rleByte = src[rle++];
                                if (rrbit < 0) { rrbit = 7; points++; }
                            }
                        }
                        lumpOffset++;
                    }
                    lumpStart += lineBytes * lumpHeight;
                }
                plane += width;
            }
        }
        catch (IndexOutOfRangeException) { /* a short bank: keep what was unpacked */ }

        int w = width * 8;
        var pixels = new byte[w * height];
        for (int y = 0; y < height; y++)
            for (int pl = 0; pl < planes; pl++)
                for (int x = 0; x < w; x++)
                    if ((planar[y * lineBytes + pl * width + (x >> 3)] & (0x80 >> (x & 7))) != 0)
                        pixels[y * w + x] |= (byte)(1 << pl);
        return (w, height, planes, pixels, palette);
    }
}
