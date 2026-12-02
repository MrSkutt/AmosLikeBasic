using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SkiaSharp;

namespace AmosLikeBasic;

// AMOS mode: the screens of an AMOS Professional program, as on the Amiga. Each screen keeps one colour
// index per pixel and a palette, so palette changes, rainbows, colour 0 that is see-through on the
// screens in front, and the bitplane tricks of the blitter (Blitter Clear, Blitter Fill, lines in
// fill mode) all work the way the program expects. At each Wait Vbl the screens are turned into
// colours and written into the layers of AmosGraphics, the back screen in layer 0.
public sealed class AmosScreen
{
    public int Number { get; init; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int Depth { get; private set; }            // bitplanes, 1 - 6
    public bool Hires { get; init; }
    public byte[] Pixels { get; private set; } = [];
    public int[] Palette { get; set; } = new int[256];    // 0xRRGGBB (STOS mode shares one between its screens)

    public int DisplayX = 128, DisplayY = 42, DisplayW, DisplayH;
    public int OffsetX, OffsetY;
    public bool Visible = true;
    // Dual Playfield: the back playfield takes its colours from places 8 - 15 of the front one
    public AmosScreen? PaletteFrom;
    public int[]? FadeTarget;           // 0xRRGGBB, or -1 to leave a colour as it is
    public int FadeSpeed = 1, FadeCount, FadeStep = 17;   // a step of 17 is one of AMOS's 16

    public int Ink = 2, Paper = 0, Outline = 2;       // graphics colours
    public int Pen = 2, TextPaper = 0;                // text colours
    public int CursorX, CursorY;                      // text cursor, in characters
    public int GrX, GrY;                              // graphics cursor, for Draw To
    public bool Inverse;                              // STOS's inverse on: pen and paper swapped

    // A text window (STOS's Windopen), in characters; 0 wide is the whole screen
    public int WinX, WinY, WinW, WinH;

    public int Colours => 1 << Depth;
    public int TextCols => WinW > 0 ? WinW : Width / 8;
    public int TextRows => WinH > 0 ? WinH : Height / 8;

    // The palette a new screen gets in AMOS
    private static readonly int[] DefaultPalette =
    [
        0x000, 0xA40, 0xFFF, 0x000, 0xF00, 0x0F0, 0x00F, 0x666,
        0x555, 0x333, 0x733, 0x373, 0x773, 0x337, 0x737, 0x377,
        0x000, 0xEC0, 0xE00, 0x0E0, 0x00E, 0xDD0, 0x0DD, 0xD0D,
        0x0B0, 0x0A0, 0x090, 0x080, 0x070, 0x060, 0x050, 0x040,
    ];

    public AmosScreen(int number, int width, int height, int colours, bool hires)
    {
        Number = number;
        Hires = hires;
        Depth = Math.Clamp((int)Math.Ceiling(Math.Log2(Math.Max(2, colours))), 1, 8);
        Resize(width, height);
        for (int i = 0; i < Palette.Length; i++) Palette[i] = Rgb12(DefaultPalette[i % DefaultPalette.Length]);
        DisplayW = Math.Min(width, hires ? 640 : 320);
        DisplayH = Math.Min(height, 256);
    }

    public void Resize(int width, int height)
    {
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        Pixels = new byte[Width * Height];
    }

    public static int Rgb12(int v) =>
        ((v >> 8) & 15) * 17 << 16 | ((v >> 4) & 15) * 17 << 8 | (v & 15) * 17;

    public int Mask => (1 << Depth) - 1;

    // ── Drawing ──────────────────────────────────────────────────────────
    public void Cls(int c) => Array.Fill(Pixels, (byte)(c & Mask));

    public void ClsArea(int c, int x1, int y1, int x2, int y2)
    {
        for (int y = Math.Max(0, y1); y < Math.Min(Height, y2); y++)
            for (int x = Math.Max(0, x1); x < Math.Min(Width, x2); x++)
                Pixels[y * Width + x] = (byte)(c & Mask);
    }

    public void Plot(int x, int y, int c)
    {
        if ((uint)x < (uint)Width && (uint)y < (uint)Height) Pixels[y * Width + x] = (byte)(c & Mask);
    }

    public int Point(int x, int y) =>
        (uint)x < (uint)Width && (uint)y < (uint)Height ? Pixels[y * Width + x] : -1;

    public void Line(int x1, int y1, int x2, int y2, int c)
    {
        int dx = Math.Abs(x2 - x1), sx = x1 < x2 ? 1 : -1;
        int dy = -Math.Abs(y2 - y1), sy = y1 < y2 ? 1 : -1;
        int err = dx + dy;
        while (true)
        {
            Plot(x1, y1, c);
            if (x1 == x2 && y1 == y2) break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x1 += sx; }
            if (e2 <= dx) { err += dx; y1 += sy; }
        }
        GrX = x2; GrY = y2;
    }

    // A line that only changes some bitplanes: pixel = (pixel & ~planes) | (colour & planes)
    public void PlaneLine(int x1, int y1, int x2, int y2, int c, int planes)
    {
        int dx = Math.Abs(x2 - x1), sx = x1 < x2 ? 1 : -1;
        int dy = -Math.Abs(y2 - y1), sy = y1 < y2 ? 1 : -1;
        int err = dx + dy;
        while (true)
        {
            if ((uint)x1 < (uint)Width && (uint)y1 < (uint)Height)
            {
                ref byte p = ref Pixels[y1 * Width + x1];
                p = (byte)((p & ~planes) | (c & planes));
            }
            if (x1 == x2 && y1 == y2) break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x1 += sx; }
            if (e2 <= dx) { err += dx; y1 += sy; }
        }
    }

    // The blitter's line for filling: one dot on each row, XORed into the planes, and the last
    // row left out so that two edges that meet in a corner do not cancel each other
    public void FillLine(int x1, int y1, int x2, int y2, int planes)
    {
        if (y1 == y2) return;
        if (y1 > y2) { (x1, x2) = (x2, x1); (y1, y2) = (y2, y1); }
        double step = (double)(x2 - x1) / (y2 - y1);
        for (int y = y1; y < y2; y++)
        {
            if ((uint)y >= (uint)Height) continue;
            int x = (int)Math.Round(x1 + (y - y1) * step);
            if ((uint)x < (uint)Width) Pixels[y * Width + x] ^= (byte)planes;
        }
    }

    // Blitter Fill: each row of one plane is filled from the right, turning on and off at every dot
    public void BlitterFill(int plane, int x1, int y1, int x2, int y2)
    {
        byte bit = (byte)(1 << plane);
        x1 = Math.Max(0, x1); y1 = Math.Max(0, y1);
        x2 = Math.Min(Width, x2); y2 = Math.Min(Height, y2);
        for (int y = y1; y < y2; y++)
        {
            bool on = false;
            int row = y * Width;
            for (int x = x2 - 1; x >= x1; x--)
            {
                ref byte p = ref Pixels[row + x];
                if ((p & bit) != 0) on = !on;
                p = on ? (byte)(p | bit) : (byte)(p & ~bit);
            }
        }
    }

    public void BlitterClear(int plane, int x1, int y1, int x2, int y2)
    {
        byte keep = (byte)~(1 << plane);
        for (int y = Math.Max(0, y1); y < Math.Min(Height, y2); y++)
            for (int x = Math.Max(0, x1); x < Math.Min(Width, x2); x++)
                Pixels[y * Width + x] &= keep;
    }

    public void Box(int x1, int y1, int x2, int y2, int c)
    {
        Line(x1, y1, x2, y1, c); Line(x2, y1, x2, y2, c);
        Line(x2, y2, x1, y2, c); Line(x1, y2, x1, y1, c);
    }

    public void Bar(int x1, int y1, int x2, int y2, int c)
    {
        if (x1 > x2) (x1, x2) = (x2, x1);
        if (y1 > y2) (y1, y2) = (y2, y1);
        for (int y = Math.Max(0, y1); y <= Math.Min(Height - 1, y2); y++)
            for (int x = Math.Max(0, x1); x <= Math.Min(Width - 1, x2); x++)
                Pixels[y * Width + x] = (byte)(c & Mask);
    }

    public void Ellipse(int cx, int cy, int rx, int ry, int c, bool fill)
    {
        if (rx < 0 || ry < 0) return;
        if (fill)
        {
            for (int y = -ry; y <= ry; y++)
            {
                double f = ry == 0 ? 1 : Math.Sqrt(Math.Max(0, 1 - (double)y * y / ((double)ry * ry)));
                int w = (int)Math.Round(rx * f);
                for (int x = -w; x <= w; x++) Plot(cx + x, cy + y, c);
            }
            return;
        }
        int steps = Math.Max(16, (rx + ry) * 4);
        int px = cx + rx, py = cy;
        for (int i = 1; i <= steps; i++)
        {
            double a = i * 2 * Math.PI / steps;
            int nx = cx + (int)Math.Round(Math.Cos(a) * rx), ny = cy + (int)Math.Round(Math.Sin(a) * ry);
            Line(px, py, nx, ny, c);
            px = nx; py = ny;
        }
    }

    // A filled polygon, by scanlines through the middle of each row
    public void Polygon(IReadOnlyList<(int X, int Y)> pts, int c)
    {
        if (pts.Count < 3) { if (pts.Count == 2) Line(pts[0].X, pts[0].Y, pts[1].X, pts[1].Y, c); return; }
        int minY = Math.Max(0, pts.Min(p => p.Y)), maxY = Math.Min(Height - 1, pts.Max(p => p.Y));
        var xs = new List<double>();
        for (int y = minY; y <= maxY; y++)
        {
            xs.Clear();
            double sy = y + 0.5;
            for (int i = 0; i < pts.Count; i++)
            {
                var a = pts[i]; var b = pts[(i + 1) % pts.Count];
                if ((a.Y <= sy && b.Y > sy) || (b.Y <= sy && a.Y > sy))
                    xs.Add(a.X + (sy - a.Y) * (b.X - a.X) / (b.Y - a.Y));
            }
            xs.Sort();
            for (int i = 0; i + 1 < xs.Count; i += 2)
                for (int x = (int)Math.Ceiling(xs[i] - 0.5); x <= (int)Math.Floor(xs[i + 1] - 0.5); x++)
                    Plot(x, y, c);
        }
    }

    // ── Text, in the Topaz font of the Amiga, 8 x 8 ──────────────────────
    public void DrawChar(int x, int y, char ch, int fg, int bg)
    {
        var g = TopazFont.Glyph(ch);
        for (int r = 0; r < 8; r++)
            for (int k = 0; k < 8; k++)
            {
                bool on = (g[r] & (0x80 >> k)) != 0;
                if (on) Plot(x + k, y + r, fg);
                else if (bg >= 0) Plot(x + k, y + r, bg);
            }
    }

    // Print: at the text cursor in Pen and Paper, scrolling up at the bottom
    public void Print(string s, bool newLine)
    {
        foreach (var ch in s)
        {
            if (ch == '\n') { NewLine(); continue; }
            if (CursorX >= TextCols) NewLine();
            DrawChar((WinX + CursorX) * 8, (WinY + CursorY) * 8, ch, Pen, TextPaper);
            CursorX++;
        }
        if (newLine) NewLine();
    }

    private void NewLine()
    {
        CursorX = 0;
        CursorY++;
        if (CursorY >= TextRows)
        {
            CursorY = TextRows - 1;
            if (WinW > 0)
            {
                // Only the window scrolls
                int x0 = WinX * 8, x1 = Math.Min(Width, (WinX + WinW) * 8), y0 = WinY * 8, y1 = Math.Min(Height, (WinY + WinH) * 8);
                for (int y = y0; y < y1 - 8; y++) Array.Copy(Pixels, (y + 8) * Width + x0, Pixels, y * Width + x0, x1 - x0);
                ClsArea(TextPaper, x0, Math.Max(y0, y1 - 8), x1, y1);
                return;
            }
            Array.Copy(Pixels, Width * 8, Pixels, 0, Width * (Height - 8));
            Array.Fill(Pixels, (byte)TextPaper, Width * (TextRows - 1) * 8, Width * (Height - (TextRows - 1) * 8));
        }
    }

    // Text x, y: graphics text with its base line at y
    public void Text(int x, int y, string s)
    {
        foreach (var ch in s) { DrawChar(x, y - 6, ch, Pen, -1); x += 8; }
    }

    // ── Images (bobs) ─────────────────────────────────────────────────────
    public AmosImage Grab(int x1, int y1, int x2, int y2)
    {
        if (x2 < x1) (x1, x2) = (x2, x1);
        if (y2 < y1) (y1, y2) = (y2, y1);
        int w = Math.Max(1, x2 - x1), h = Math.Max(1, y2 - y1);
        var img = new AmosImage(w, h);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                img.Pixels[y * w + x] = (byte)Math.Max(0, Point(x1 + x, y1 + y));
        return img;
    }

    public void Paste(AmosImage img, int x, int y, bool transparent0, byte[]? into = null)
    {
        var dst = into ?? Pixels;
        x -= img.HotX; y -= img.HotY;
        for (int r = 0; r < img.Height; r++)
        {
            int dy = y + r;
            if ((uint)dy >= (uint)Height) continue;
            for (int k = 0; k < img.Width; k++)
            {
                int dx = x + k;
                if ((uint)dx >= (uint)Width) continue;
                byte v = img.Pixels[r * img.Width + k];
                if (v == 0 && transparent0) continue;
                dst[dy * Width + dx] = v;
            }
        }
    }

    public void CopyFrom(AmosScreen src, int x1, int y1, int x2, int y2, int dx, int dy)
    {
        int w = x2 - x1, h = y2 - y1;
        if (w <= 0 || h <= 0) return;
        var tmp = src.Grab(x1, y1, x2, y2);
        Paste(tmp, dx, dy, transparent0: false);
    }

    // The picture at the top left of the screen, cut where the screen ends, and its palette
    public void LoadIff(IffImage iff)
    {
        Depth = Math.Clamp(Math.Max(Depth, iff.Planes), 1, 8);
        for (int y = 0; y < Math.Min(Height, iff.Height); y++)
            for (int x = 0; x < Math.Min(Width, iff.Width); x++)
                Pixels[y * Width + x] = iff.Pixels[y * iff.Width + x];
        for (int i = 0; i < iff.Palette.Length && i < Palette.Length; i++)
            Palette[i] = iff.Palette[i] & 0xF0F0F0 | (iff.Palette[i] >> 4) & 0x0F0F0F;
    }
}

public sealed class AmosImage(int width, int height)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Pixels { get; } = new byte[width * height];
    public int HotX, HotY;
    public byte[]? Mask;    // STOS's sprites: 1 where the image covers what is behind it, colour 0 too
}

public sealed class AmosRainbow
{
    public int Colour;
    public int[] Table = new int[1];       // 0xRRGGBB per line
    public int Base, Y, H;
    public bool On;
}

public sealed class AmosObject   // a bob or a hardware sprite
{
    public int X, Y, Image;
    public bool On = true;
}

// Everything AMOS mode keeps for a run
public sealed partial class AmosMachine
{
    public readonly SortedDictionary<int, AmosScreen> Screens = new();
    public readonly List<int> Order = new();              // back to front
    public AmosScreen? Current;
    public readonly Dictionary<int, AmosImage> Images = new();
    public readonly SortedDictionary<int, (int Screen, AmosObject Bob)> Bobs = new();
    public readonly SortedDictionary<int, AmosObject> Sprites = new();
    public readonly AmosRainbow[] Rainbows = Enumerable.Range(0, 4).Select(_ => new AmosRainbow()).ToArray();
    public bool Degrees;
    public long Frames, TimerBase;     // Timer counts the frames, as the Amiga's VBL did
    public bool ResolutionSet;
    public int OriginX = 128, OriginY = 42;       // the hardware place of the game's top left corner

    // The size the shown screens need, from OriginX/Y; with exact the origin is worked out again
    public (int W, int H) Layout(bool exact)
    {
        var shown = Order.Select(n => Screens[n]).Where(s => s.Visible).ToList();
        if (shown.Count == 0) return (GameWidth, GameHeight);
        if (exact)
        {
            OriginX = shown.Min(s => s.DisplayX);
            OriginY = shown.Min(s => s.DisplayY);
        }
        bool hires = Screens[Order[0]].Hires;
        int w = shown.Max(s => (hires && !s.Hires ? 2 : 1) * (s.DisplayX - OriginX) + s.DisplayW);
        int h = shown.Max(s => s.DisplayY - OriginY + s.DisplayH);
        w = Math.Clamp(w, 16, 1280); h = Math.Clamp(h, 8, 1024);
        return exact ? (w, h) : (Math.Max(w, GameWidth), Math.Max(h, GameHeight));
    }

    // Memory for Reserve, Start, Poke and Peek: each bank at an address of its own
    // (concurrent: in STOS mode machine code reads the banks from the audio thread too)
    public readonly System.Collections.Concurrent.ConcurrentDictionary<int, byte[]> Memory = new();
    private long MemoryBase => Stos ? StosMachine.BankBase : 0x01000000;
    private long MemoryStep => Stos ? StosMachine.BankStep : 0x00100000;
    public void Reserve(int bank, int length) => Memory[bank] = new byte[Math.Clamp(length, 0, Stos ? (int)StosMachine.BankStep : 1 << 20)];

    // STOS mode: the ST's memory as its machine code sees it, which peek and poke see too
    public StosMachine? StosCpu;
    public long BankStart(int bank) => Memory.ContainsKey(bank) ? MemoryBase + bank * MemoryStep : 0;
    public int BankLength(int bank) => Memory.TryGetValue(bank, out var m) ? m.Length : 0;

    private byte[]? At(long address, out int offset)
    {
        offset = 0;
        long rel = address - MemoryBase;
        if (rel < 0) return null;
        int bank = (int)(rel / MemoryStep);
        offset = (int)(rel % MemoryStep);
        return Memory.TryGetValue(bank, out var m) ? m : null;
    }

    public long Peek(long address, int size)
    {
        if (StosCpu is { } st)
        {
            long r = 0;
            for (int i = 0; i < size; i++) r = r << 8 | st.Peek8((uint)(address + i));
            return r;
        }
        var m = At(address, out int o);
        if (m == null) return 0;
        long v = 0;
        for (int i = 0; i < size; i++) v = v << 8 | (o + i < m.Length ? m[o + i] : 0);
        return v;
    }

    public void Poke(long address, long value, int size)
    {
        if (StosCpu is { } st)
        {
            for (int i = size - 1; i >= 0; i--, value >>= 8) st.Poke8((uint)(address + i), (byte)value);
            return;
        }
        var m = At(address, out int o);
        if (m == null) return;
        for (int i = size - 1; i >= 0; i--, value >>= 8)
            if (o + i < m.Length) m[o + i] = (byte)value;
    }
    public readonly Dictionary<int, string> Music = new();    // Track Load / Load "x.mod": bank -> file
    public readonly Dictionary<int, AmosImage> Icons = new();
    public readonly Dictionary<int, AmosBank> Banks = new();
    public int[] SpritePalette = new int[32], IconPalette = new int[32];

    // Fade: every few frames each colour moves one step towards where it is going
    public void TickFades()
    {
        foreach (var s in Screens.Values)
        {
            if (s.FadeTarget == null) continue;
            if (++s.FadeCount < s.FadeSpeed) continue;
            s.FadeCount = 0;
            bool done = true;
            for (int i = 0; i < s.FadeTarget.Length && i < 256; i++)
            {
                int t = s.FadeTarget[i];
                if (t < 0) continue;
                int c = s.Palette[i], n = 0;
                for (int sh = 16; sh >= 0; sh -= 8)
                {
                    int a = (c >> sh) & 0xFF, b = (t >> sh) & 0xFF;
                    a = a < b ? Math.Min(b, a + s.FadeStep) : Math.Max(b, a - s.FadeStep);
                    if (a != b) done = false;
                    n |= a << sh;
                }
                s.Palette[i] = n;
            }
            if (done) s.FadeTarget = null;
        }
    }
    public int GameWidth = 320, GameHeight = 256;

    public AmosScreen Open(int n, int w, int h, int colours, bool hires)
    {
        var s = new AmosScreen(n, w, h, colours, hires);
        Screens[n] = s;
        Order.Remove(n);
        Order.Add(n);
        Current = s;
        return s;
    }

    public void Close(int n)
    {
        Screens.Remove(n);
        Order.Remove(n);
        foreach (var k in Bobs.Where(b => b.Value.Screen == n).Select(b => b.Key).ToList()) Bobs.Remove(k);
        Current = Order.Count > 0 ? Screens[Order[^1]] : null;
    }

    public AmosScreen Screen(int n) =>
        Screens.TryGetValue(n, out var s) ? s : throw new Exception($"Screen {n} is not open (use Screen Open)");

    // The screens turned into colours, back to front; colour 0 is see-through except on the back screen
    public void Render(int layerCount, Action<int, uint[], int, int> writeLayer)
    {
        int w = GameWidth, h = GameHeight;
        if (CustomCopper)
        {
            // The program's own copper list makes the whole picture
            var pic = new uint[w * h];
            RenderCopper(pic, w, h);
            writeLayer(0, pic, w, h);
            for (int li = 1; li < Math.Max(layerCount, Order.Count); li++) writeLayer(li, new uint[w * h], w, h);
            return;
        }
        var baseScreen = Order.Count > 0 ? Screens[Order[0]] : null;
        // The back screen, whose colour 0 is not see-through: the first one that shows
        var firstShown = Order.Select(n => Screens[n]).FirstOrDefault(s => s.Visible);
        for (int li = 0; li < Order.Count; li++)
        {
            var s = Screens[Order[li]];
            var buf = new uint[w * h];
            if (s.Visible) RenderScreen(s, s == firstShown, buf, w, h, baseScreen!);
            writeLayer(li, buf, w, h);
        }
        // Layers left over from screens that were closed
        for (int li = Order.Count; li < layerCount; li++) writeLayer(li, new uint[w * h], w, h);
    }

    // A hardware sprite shows in colours 16 - 31, as on the Amiga
    private static void PasteSprite(AmosScreen s, AmosImage img, int x, int y, byte[] pix)
    {
        x -= img.HotX; y -= img.HotY;
        for (int r = 0; r < img.Height; r++)
        {
            int dy = y + r;
            if ((uint)dy >= (uint)s.Height) continue;
            for (int k = 0; k < img.Width; k++)
            {
                int dx = x + k;
                byte v = img.Pixels[r * img.Width + k];
                if (v == 0 || (uint)dx >= (uint)s.Width) continue;
                pix[dy * s.Width + dx] = (byte)(16 + (v & 15));
            }
        }
    }

    private void RenderScreen(AmosScreen s, bool back, uint[] buf, int w, int h, AmosScreen baseScreen)
    {
        // The bobs of this screen are pasted over a copy of it, so they leave no trace behind
        byte[] pix = s.Pixels;
        bool hasBobs = Bobs.Values.Any(b => b.Screen == s.Number && b.Bob.On);
        // AMOS's hardware sprites show over the front screen; STOS's sprites over the physical one
        bool front = Stos ? s.Number == PhysicNo : Order.Count > 0 && Order[^1] == s.Number;
        if (hasBobs || (front && Sprites.Count > 0))
        {
            pix = (byte[])s.Pixels.Clone();
            foreach (var (_, (scr, bob)) in Bobs)
                if (scr == s.Number && bob.On && Images.TryGetValue(bob.Image, out var img))
                    s.Paste(img, bob.X, bob.Y, transparent0: true, into: pix);
            if (front && Stos)
                foreach (var (_, spr) in Sprites)
                {
                    if (spr.On && Images.TryGetValue(spr.Image, out var img))
                        PasteStosSprite(s, img, spr.X, spr.Y, pix);
                }
            else if (front)
                foreach (var (_, spr) in Sprites)
                    if (spr.On && Images.TryGetValue(spr.Image, out var img))
                        PasteSprite(s, img, spr.X - 128 + s.OffsetX, spr.Y - s.DisplayY + s.OffsetY, pix);
        }

        int ox = s.DisplayX - OriginX, oy = s.DisplayY - OriginY;
        if (baseScreen.Hires && !s.Hires) ox *= 2;
        var pal = new int[256];
        for (int y = 0; y < s.DisplayH; y++)
        {
            int dy = y + oy;
            if ((uint)dy >= (uint)h) continue;
            int sy = y + s.OffsetY;
            if ((uint)sy >= (uint)s.Height) continue;
            if (s.PaletteFrom is { } pf)
            {
                pal[0] = pf.Palette[0];
                for (int c = 1; c < 248; c++) pal[c] = pf.Palette[c + 8];
            }
            else Array.Copy(s.Palette, pal, 256);
            int hw = s.DisplayY + y;   // the hardware line, for the rainbows
            foreach (var rb in Rainbows)
                if (rb.On && hw >= rb.Y && hw < rb.Y + rb.H && rb.Table.Length > 0)
                    pal[rb.Colour & 255] = rb.Table[((rb.Base + hw - rb.Y) % rb.Table.Length + rb.Table.Length) % rb.Table.Length];
            int row = sy * s.Width;
            for (int x = 0; x < s.DisplayW; x++)
            {
                int dx = x + ox;
                if ((uint)dx >= (uint)w) continue;
                int sx = x + s.OffsetX;
                if ((uint)sx >= (uint)s.Width) continue;
                int c = pix[row + sx];
                if (c == 0 && !back) continue;
                buf[dy * w + dx] = 0xFF000000u | (uint)pal[c];
            }
        }
    }
}

// The Amiga's Topaz font, 8 x 8, read from the Topaz TrueType font in fonts/
public static class TopazFont
{
    private static byte[][]? _glyphs;

    public static byte[] Glyph(char c)
    {
        _glyphs ??= Build();
        return c < _glyphs.Length ? _glyphs[c] : _glyphs['?'];
    }

    private static byte[][] Build()
    {
        var glyphs = new byte[256][];
        for (int i = 0; i < 256; i++) glyphs[i] = new byte[8];
        try
        {
            // The TrueType Topaz is 8 dots wide at size 16 and its rows are doubled; drawn big (each dot
            // 10 x 20) and read at the middle of every dot, it gives the Amiga's 8 x 8 font exactly
            using var tf = SKTypeface.FromFile(ResourceLoader.GetPath("fonts/Topaz_a500_v1.0.ttf"));
            using var font = new SKFont(tf, 160) { Edging = SKFontEdging.Alias, Hinting = SKFontHinting.None };
            font.GetFontMetrics(out var m);
            using var bmp = new SKBitmap(80, 160, SKColorType.Gray8, SKAlphaType.Opaque);
            using var canvas = new SKCanvas(bmp);
            using var paint = new SKPaint { Color = SKColors.White, IsAntialias = false };
            float baseline = -m.Ascent;
            for (int ch = 32; ch < 256; ch++)
            {
                canvas.Clear(SKColors.Black);
                canvas.DrawText(((char)ch).ToString(), 0, baseline, font, paint);
                for (int r = 0; r < 8; r++)
                {
                    byte bits = 0;
                    for (int k = 0; k < 8; k++)
                        if (bmp.GetPixel(k * 10 + 5, r * 20 + 10).Red > 127) bits |= (byte)(0x80 >> k);
                    glyphs[ch][r] = bits;
                }
            }
        }
        catch (Exception)
        {
            // Without the font file the text is drawn as boxes, which still shows where it goes
            for (int ch = 33; ch < 256; ch++) glyphs[ch] = [0, 0x7C, 0x44, 0x44, 0x44, 0x7C, 0, 0];
        }
        return glyphs;
    }
}

