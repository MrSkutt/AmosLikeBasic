using System;
using System.IO;
using System.Text;

namespace AmosLikeBasic;

// An Amiga IFF ILBM picture (the .iff files of Deluxe Paint and AMOS): the size, one colour index per
// pixel and the palette as 0xRRGGBB. Bitplanes are read as they are stored, with ByteRun1 packing or
// without, and an optional mask plane is skipped. HAM pictures keep their raw indexes.
public sealed class IffImage
{
    public int Width { get; private init; }
    public int Height { get; private init; }
    public int Planes { get; private init; }
    public byte[] Pixels { get; private init; } = [];
    public int[] Palette { get; private init; } = [];
    public bool Ham { get; private init; }
    public bool ExtraHalfBrite { get; private init; }

    public static IffImage Load(string path) => Read(File.ReadAllBytes(path));

    public static IffImage Read(byte[] d)
    {
        if (d.Length < 12 || Tag(d, 0) != "FORM" || Tag(d, 8) != "ILBM")
            throw new InvalidDataException("not an IFF ILBM picture");
        int w = 0, h = 0, planes = 0, masking = 0, compression = 0;
        int[] palette = [];
        bool ham = false, ehb = false;
        byte[]? body = null;
        int end = Math.Min(d.Length, 8 + BE32(d, 4));
        for (int p = 12; p + 8 <= end;)
        {
            string id = Tag(d, p);
            int len = BE32(d, p + 4);
            int at = p + 8;
            if (at + len > d.Length) len = d.Length - at;
            switch (id)
            {
                case "BMHD":
                    w = BE16(d, at); h = BE16(d, at + 2);
                    planes = d[at + 8]; masking = d[at + 9]; compression = d[at + 10];
                    break;
                case "CMAP":
                    palette = new int[len / 3];
                    for (int i = 0; i < palette.Length; i++)
                        palette[i] = d[at + i * 3] << 16 | d[at + i * 3 + 1] << 8 | d[at + i * 3 + 2];
                    break;
                case "CAMG":
                    int mode = BE32(d, at);
                    ham = (mode & 0x800) != 0;
                    ehb = (mode & 0x80) != 0;
                    break;
                case "BODY":
                    body = new byte[len];
                    Array.Copy(d, at, body, 0, len);
                    break;
            }
            p = at + len + (len & 1);
        }
        if (w <= 0 || h <= 0 || planes <= 0 || body == null) throw new InvalidDataException("the IFF picture has no BMHD or BODY");

        int rowBytes = (w + 15) / 16 * 2;
        int planesStored = planes + (masking == 1 ? 1 : 0);
        var raw = new byte[rowBytes * planesStored * h];
        if (compression == 1) UnpackByteRun1(body, raw);
        else Array.Copy(body, raw, Math.Min(body.Length, raw.Length));

        var pixels = new byte[w * h];
        for (int y = 0; y < h; y++)
            for (int pl = 0; pl < planes; pl++)
            {
                int row = (y * planesStored + pl) * rowBytes;
                for (int x = 0; x < w; x++)
                    if ((raw[row + (x >> 3)] & (0x80 >> (x & 7))) != 0)
                        pixels[y * w + x] |= (byte)(1 << pl);
            }

        // A palette with fewer colours than the planes allow is padded with black; extra half-brite
        // adds the 32 half-bright colours
        int colours = 1 << Math.Min(planes, 8);
        if (palette.Length < colours) Array.Resize(ref palette, colours);
        if (ehb && planes == 6)
            for (int i = 0; i < 32; i++)
                palette[32 + i] = (palette[i] >> 1) & 0x7F7F7F;
        return new IffImage { Width = w, Height = h, Planes = planes, Pixels = pixels, Palette = palette, Ham = ham, ExtraHalfBrite = ehb };
    }

    private static void UnpackByteRun1(byte[] src, byte[] dst)
    {
        int s = 0, o = 0;
        while (s < src.Length && o < dst.Length)
        {
            sbyte n = (sbyte)src[s++];
            if (n >= 0)
            {
                for (int i = 0; i <= n && s < src.Length && o < dst.Length; i++) dst[o++] = src[s++];
            }
            else if (n != -128)
            {
                if (s >= src.Length) break;
                byte b = src[s++];
                for (int i = 0; i < 1 - n && o < dst.Length; i++) dst[o++] = b;
            }
        }
    }

    private static string Tag(byte[] d, int p) => Encoding.ASCII.GetString(d, p, 4);
    private static int BE32(byte[] d, int p) => d[p] << 24 | d[p + 1] << 16 | d[p + 2] << 8 | d[p + 3];
    private static int BE16(byte[] d, int p) => d[p] << 8 | d[p + 1];
}
