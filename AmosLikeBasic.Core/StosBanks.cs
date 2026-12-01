using System;
using System.Collections.Generic;

namespace AmosLikeBasic;

// The contents of STOS banks: sprites, pictures packed by the Compact extension, and music. The
// formats were read from banks of real programs, from the descriptions of the sprite bank in the
// ST picture format lists, and from what STOS's own unpacker and music player do with the bytes.
public static class StosBanks
{
    private static int Word(byte[] d, int p) => d[p] << 8 | d[p + 1];
    private static int Long(byte[] d, int p) => d[p] << 24 | d[p + 1] << 16 | d[p + 2] << 8 | d[p + 3];

    // Mask: 1 where the sprite covers what is behind it (colour 0 too), 0 where it is see-through
    public sealed record Sprite(int Width, int Height, int HotX, int HotY, byte[] Pixels, byte[] Mask);

    // A sprite bank ($19861987): for each resolution a long pointing (from itself) to its list, and
    // the number of sprites in each. A list has 8 bytes a sprite (where its data is, from the list's
    // start; its width in words of 16 dots; its height; its hot spot), then "PALT" and 16 colours,
    // then the sprites: a one-plane mask (a bit set where the sprite is see-through), then the
    // bitplanes, word by word as on the screen.
    public static (List<Sprite> Sprites, int[] Palette) ReadSprites(byte[] d, int resolution)
    {
        var list = new List<Sprite>();
        var palette = new int[16];
        if (d.Length < 22 || (uint)Long(d, 0) != StosBank.SpriteMagic) return (list, palette);
        resolution = Math.Clamp(resolution, 0, 2);
        int planes = resolution switch { 1 => 2, 2 => 1, _ => 4 };
        int block = 4 + resolution * 4 + Long(d, 4 + resolution * 4);
        int count = Word(d, 16 + resolution * 2);
        if (block < 0 || block + count * 8 + 36 > d.Length) return (list, palette);
        int pal = block + count * 8;
        if (d[pal] == 'P' && d[pal + 1] == 'A' && d[pal + 2] == 'L' && d[pal + 3] == 'T')
            palette = StPicture.Palette(d, pal + 4);
        for (int i = 0; i < count; i++)
        {
            int e = block + i * 8;
            int at = block + Long(d, e), words = d[e + 4], h = d[e + 5];
            int w = words * 16;
            var pix = new byte[w * h];
            var mask = new byte[w * h];
            int image = at + words * 2 * h;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int m = at + (y * words + (x >> 4)) * 2;
                    if (m + 1 < d.Length && (Word(d, m) >> (15 - (x & 15)) & 1) == 0) mask[y * w + x] = 1;
                    int g = image + (y * words + (x >> 4)) * planes * 2;
                    int bit = 15 - (x & 15), c = 0;
                    for (int p = 0; p < planes; p++)
                        if (g + p * 2 + 1 < d.Length && (Word(d, g + p * 2) >> bit & 1) != 0) c |= 1 << p;
                    pix[y * w + x] = (byte)c;
                }
            list.Add(new Sprite(w, h, d[e + 6], d[e + 7], pix, mask));
        }
        return (list, palette);
    }

    // ── Pictures packed by the Compact extension ($06071963) ──────────────
    // The header: the resolution, where the picture goes (in groups of 16 dots and in lines), its
    // width in groups, how many blocks of lines it has and how high they are, what unpack does with
    // the palette, and where the two bit streams start. The palette follows at 38, the bytes at 70.
    // Every byte of the screen comes from the bytes in turn: a bit in the first stream says whether
    // the next byte is new or the last one again, and a bit in the second whether the next byte of
    // the first stream is new. The bytes go down a block's lines, then on to the next byte across.
    public sealed record Packed(int Resolution, int X, int Y, int Flags, int[] Palette);

    public static Packed? UnpackInto(byte[] d, byte[] screen)
    {
        if (d.Length < 70 || (uint)Long(d, 0) != StosBank.PackedMagic) return null;
        int res = Math.Clamp(Word(d, 4), 0, 2);
        var (lineBytes, groupBytes, planes, height) = res switch
        {
            1 => (160, 4, 2, 200),
            2 => (80, 2, 1, 400),
            _ => (160, 8, 4, 200),
        };
        int dx = Word(d, 6), dy = Word(d, 8), width = Word(d, 10), blocks = Word(d, 12), blockHeight = Word(d, 16);
        int flags = Word(d, 18);
        if (dx * groupBytes + width * groupBytes > lineBytes || dy + blocks * blockHeight > height) return null;
        int pic = 70, rle = Long(d, 20), points = Long(d, 24);
        int bit = 7, pbit = 7;
        try
        {
            int rleByte = d[rle++];
            int picByte = d[pic++];
            if ((d[points] >> pbit & 1) != 0) rleByte = d[rle++];
            pbit--;
            int planeStart = dy * lineBytes + dx * groupBytes;
            for (int plane = 0; plane < planes; plane++, planeStart += 2)
            {
                int blockStart = planeStart;
                for (int b = 0; b < blocks; b++, blockStart += blockHeight * lineBytes)
                {
                    int group = blockStart;
                    for (int x = 0; x < width; x++, group += groupBytes)
                        for (int half = 0; half < 2; half++)
                        {
                            int at = group + half;
                            for (int line = 0; line < blockHeight; line++, at += lineBytes)
                            {
                                if ((rleByte >> bit & 1) != 0) picByte = d[pic++];
                                if (at < screen.Length) screen[at] = (byte)picByte;
                                if (--bit < 0)
                                {
                                    bit = 7;
                                    if ((d[points] >> pbit & 1) != 0) rleByte = d[rle++];
                                    if (--pbit < 0) { pbit = 7; points++; }
                                }
                            }
                        }
                }
            }
        }
        catch (IndexOutOfRangeException) { /* a short bank: keep what was unpacked */ }
        return new Packed(res, dx, dy, flags, StPicture.Palette(d, 38));
    }

    // ── Music ($13490157) ─────────────────────────────────────────────────
    // A music bank: the magic, then where each tune starts (from the bank's start), ended by 0
    public static int TuneStart(byte[] bank, int number)
    {
        if (bank.Length < 8 || (uint)Long(bank, 0) != StosBank.MusicMagic || number < 1) return -1;
        int p = 4 + (number - 1) * 4;
        if (p + 4 > bank.Length) return -1;
        int at = Long(bank, p);
        return at > 0 && at + 12 <= bank.Length && (uint)Long(bank, at) == StosMusic.TuneMagic ? at : -1;
    }
}
