using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace AmosLikeBasic;

// The ZX Spectrum 48K that Spectrum mode's programs run on: its memory, with the screen at 16384
// (the pixels in the Spectrum's own order of rows) and the colours at 22528, one byte for each square
// of 8 x 8 (ink, paper, BRIGHT and FLASH: two colours a square, so colours clash as they did); the
// system variables programs PEEK and POKE (CHARS, UDG, COORDS, SCR CT, FRAMES ...); PRINT as the
// Spectrum's ROM prints, a stream of characters and control codes; PLOT, DRAW and CIRCLE; the
// keyboard as its eight half rows; and the border. The ROM is a stand-in: the character set at 15616
// is drawn for AMOS Like Basic in the Spectrum's style (the Spectrum's own is Amstrad's), and there is
// no code in it.
public sealed partial class ZxMachine : IZ80Bus
{
    public const int FrameStates = 69888, LineStates = 224, Lines = 312;
    public const double Clock = 3_500_000;
    public const int Width = 320, Height = 240, Left = 32, Top = 24;   // the picture, with its border
    private const int FirstLine = 64 - Top;                             // the frame's line at the top of the picture

    public readonly byte[] Ram = new byte[65536];

    // The time: frames gone by and the T-state within this one
    public long Frames;
    public int Cycle;
    public long Time => Frames * FrameStates + Cycle;

    // The system variables that are kept in memory
    public const int LastK = 23560, Chars = 23606, BordCr = 23624, DfSz = 23659, Flags = 23611, Flags2 = 23658,
        Seed = 23670, FramesVar = 23672, Udg = 23675, Coords = 23677, ScrCt = 23692, AttrP = 23693, MaskP = 23694,
        AttrT = 23695, MaskT = 23696, PFlag = 23697, RamTop = 23730, UdgStart = 65368, Font = 15616;

    public static readonly int[] Palette =
    [
        0x000000, 0x0000D7, 0xD70000, 0xD700D7, 0x00D700, 0x00D7D7, 0xD7D700, 0xD7D7D7,
        0x000000, 0x0000FF, 0xFF0000, 0xFF00FF, 0x00FF00, 0x00FFFF, 0xFFFF00, 0xFFFFFF,
    ];

    // The program as it was typed, for SAVE; its lines, for GO TO a line that is not there
    public string ProgramText = "";
    public int[] LineNumbers = Array.Empty<int>();
    // The tape that LOAD "" reads from: its blocks, and the next one
    public List<ZxBasic.Block> Tape = new();
    public int TapePosition;
    // The variables of the program LOAD "" brought, for it to get back as it starts
    public byte[] LoadedVariables = Array.Empty<byte>();
    public ZxSound? Sound;
    // LPRINT's lines go to Printer, a line at a time
    public Action<string>? Printer;
    public readonly StringBuilder PrinterLine = new();
    public List<object?> InputItems = new();
    public int Border = 7;
    public bool CursorShown;

    public ZxMachine()
    {
        Font8.CopyTo(Ram, Font);
        Reset();
    }

    // As the Spectrum is after it starts
    public void Reset()
    {
        Array.Clear(Ram, 16384, 65536 - 16384);
        Poke16(Chars, Font - 256);
        Poke16(Udg, UdgStart);
        Poke16(RamTop, UdgStart - 1);
        // The user-defined graphics start as the letters A – U
        for (int i = 0; i < 21; i++)
            for (int r = 0; r < 8; r++) Ram[UdgStart + i * 8 + r] = Ram[Font + ('A' - 32 + i) * 8 + r];
        Ram[AttrP] = 0x38;            // black ink on white paper
        Ram[MaskP] = 0;
        Ram[BordCr] = 0x38;
        Ram[DfSz] = 2;
        Ram[ScrCt] = 1;
        Ram[23561] = 35; Ram[23562] = 5;   // REPDEL, REPPER
        Poke16(23635, 23755);               // PROG
        Border = 7;
        ClearAll();
    }

    public ZxSound SoundChip()
    {
        if (Sound == null)
        {
            Sound = new ZxSound(ChiptuneSynth.SampleRate);
            ChiptuneSynth.PlayChipMusic(Sound);
        }
        return Sound;
    }

    // The Spectrum's line number of a line of the editor (the one it is in, for a line without one)
    public int BasicLine(int editorLine)
    {
        var lines = ProgramText.Split('\n');
        for (int i = Math.Min(editorLine, lines.Length) - 1; i >= 0; i--)
        {
            var m = System.Text.RegularExpressions.Regex.Match(lines[i], @"^\s*(\d+)");
            if (m.Success && i > 0) return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        }
        return 0;
    }

    public int Peek16(int a) => Ram[a & 0xFFFF] | Ram[(a + 1) & 0xFFFF] << 8;
    public void Poke16(int a, int v) { Ram[a & 0xFFFF] = (byte)v; Ram[(a + 1) & 0xFFFF] = (byte)(v >> 8); }

    public byte Peek(int address) => Ram[address & 0xFFFF];

    public void Poke(int address, int value)
    {
        if (address < 0 || address > 65535 || value < -255 || value > 255) throw new ZxError('B');
        // The ROM cannot be written
        if (address < 16384) return;
        Ram[address] = (byte)value;
    }

    // ── The screen ───────────────────────────────────────────────────────
    // The address of the pixels of row y (0 – 191, from the top) and column x (0 – 31)
    public static int PixelAddress(int y, int x) => 16384 + ((y & 0xC0) << 5) + ((y & 7) << 8) + ((y & 0x38) << 2) + x;
    public static int AttrAddress(int row, int col) => 22528 + row * 32 + col;

    // The upper screen's cursor (rows 0 – 21), and the lower screen's (rows 0 – 1 of its own)
    public int Row, Column, LowerRow, LowerColumn;
    // Where PRINT goes: the upper screen (stream 2) or the lower one (streams 0 and 1)
    public bool Lower;

    private int Lines_ => 24 - Math.Max(Ram[DfSz], (byte)2);

    public void ClearAll()
    {
        // CLS: the pixels gone, the upper screen in the permanent colours, the lower in the border's
        Array.Clear(Ram, 16384, 6144);
        byte p = (byte)(Ram[AttrP] & ~Ram[MaskP] | 0x38 & Ram[MaskP]);
        for (int i = 0; i < 22 * 32; i++) Ram[22528 + i] = p;
        ClearLower();
        Row = Column = 0;
        Poke16(Coords, 0);
        Ram[ScrCt] = 1;
    }

    public void ClearLower()
    {
        for (int row = 22; row < 24; row++)
        {
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 32; x++) Ram[PixelAddress(row * 8 + y, x)] = 0;
            for (int x = 0; x < 32; x++) Ram[AttrAddress(row, x)] = Ram[BordCr];
        }
        LowerRow = LowerColumn = 0;
    }

    // Every pixel row of the screen up one character row: the upper screen's rows (0 – 21)
    private void ScrollUp()
    {
        int rows = Lines_;
        for (int r = 0; r < rows - 1; r++)
        {
            for (int y = 0; y < 8; y++)
                Array.Copy(Ram, PixelAddress((r + 1) * 8 + y, 0), Ram, PixelAddress(r * 8 + y, 0), 32);
            Array.Copy(Ram, AttrAddress(r + 1, 0), Ram, AttrAddress(r, 0), 32);
        }
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 32; x++) Ram[PixelAddress((rows - 1) * 8 + y, x)] = 0;
        byte p = (byte)(Ram[AttrP] & ~Ram[MaskP] | 0x38 & Ram[MaskP]);
        for (int x = 0; x < 32; x++) Ram[AttrAddress(rows - 1, x)] = p;
    }

    // ── PRINT: the characters and the control codes, as the ROM takes them ──
    // At the start of a statement the temporary colours are the permanent ones
    public void StartStatement()
    {
        Ram[AttrT] = Ram[AttrP];
        Ram[MaskT] = Ram[MaskP];
        int f = Ram[PFlag];
        // the temporary bits (0, 2, 4, 6) become the permanent ones (1, 3, 5, 7)
        Ram[PFlag] = (byte)(f & 0xAA | (f & 0xAA) >> 1);
        _pending = 0;
    }

    // A control code waiting for its operands: the code and the first operand
    private int _pending, _pendingFirst = -1;

    // Some characters to the screen. The index where it stopped to ask "scroll?" (the caller asks,
    // waits for a key and goes on from there), or -1 when it is done
    public int Print(string s, int from = 0)
    {
        for (int i = from; i < s.Length; i++)
        {
            if (s[i] >= '\uF000')
            {
                int stream = s[i] - 0xF000;
                if (stream > 2) throw new ZxError('O');
                Lower = stream < 2;
                continue;
            }
            if (!Lower && NeedsScroll(s[i]))
            {
                if (Ram[ScrCt] <= 1)
                {
                    // "scroll?" after a screen full; the next time a screen full later
                    Ram[ScrCt] = (byte)(Lines_ + 1);
                    return i;
                }
                Ram[ScrCt]--;
            }
            Out(s[i] & 0xFF);
        }
        return -1;
    }

    // Whether the character makes the upper screen scroll: the Spectrum scrolls when something is
    // printed below its last line (a newline there only takes the cursor below it)
    private bool NeedsScroll(char c)
    {
        if (_pending != 0) return false;
        int code = c & 0xFF;
        if (Row >= Lines_) return code is 6 or 13 or >= 32;
        return Row == Lines_ - 1 && code >= 32 && Column >= 32;
    }

    // One character or code to the screen
    public void Out(int c)
    {
        if (_pending != 0)
        {
            int code = _pending;
            if (code == 22 || code == 23)
            {
                if (_pendingFirst < 0) { _pendingFirst = c; return; }
                int first = _pendingFirst;
                _pending = 0; _pendingFirst = -1;
                if (code == 22) At(first, c);
                else Tab(first | c << 8);
                return;
            }
            _pending = 0;
            Colour(code, c, temporary: true);
            return;
        }
        switch (c)
        {
            case 6:
            {
                // The comma: on to column 16, or to the next line, with spaces
                int col = CurColumn;
                int to = col < 16 ? 16 : 32;
                for (int k = col; k < to; k++) Char(32);
                return;
            }
            case 8: if (CurColumn > 0) SetColumn(CurColumn - 1); return;
            case 13: NewLine(); return;
            case >= 16 and <= 23: _pending = c; _pendingFirst = -1; return;
        }
        if (c < 32) { Char('?'); return; }
        if (c >= 165)
        {
            // A keyword is printed as its word, with a space after it (and before it when the
            // character before is not a space)
            var k = ZxBasic.Keywords[c - 165];
            if (char.IsLetter(k[0]) && CurColumn > 0 && LastWasNotSpace) Char(32);
            foreach (var ch in k) Char(ch);
            if (char.IsLetter(k[0])) Char(32);
            return;
        }
        Char(c);
    }

    private bool _lastSpace = true;
    private bool LastWasNotSpace => !_lastSpace;

    private int CurColumn => Lower ? LowerColumn : Column;

    private void SetColumn(int c)
    {
        if (Lower) LowerColumn = c; else Column = c;
    }

    private void NewLine()
    {
        _lastSpace = true;
        if (Lower)
        {
            LowerColumn = 0;
            if (LowerRow < 1) LowerRow++;
            else ScrollLower();
            return;
        }
        Column = 0;
        if (Row < Lines_) Row++;
        else ScrollUp();
    }

    private void ScrollLower()
    {
        for (int y = 0; y < 8; y++)
        {
            Array.Copy(Ram, PixelAddress(23 * 8 + y, 0), Ram, PixelAddress(22 * 8 + y, 0), 32);
            for (int x = 0; x < 32; x++) Ram[PixelAddress(23 * 8 + y, x)] = 0;
        }
        Array.Copy(Ram, AttrAddress(23, 0), Ram, AttrAddress(22, 0), 32);
        for (int x = 0; x < 32; x++) Ram[AttrAddress(23, x)] = Ram[BordCr];
    }

    // AT line, column: in the upper screen 0 – 21, in the lower 0 – 1
    private void At(int line, int col)
    {
        if (col > 31) throw new ZxError('B');
        if (Lower)
        {
            // The Spectrum's lower screen grows for a line below its two; here it has the two, and
            // such a line is the last of them
            if (line > 21) throw new ZxError('5');
            LowerRow = Math.Min(line, 1); LowerColumn = col;
        }
        else
        {
            if (line >= Lines_) throw new ZxError('5');
            Row = line; Column = col;
        }
        _lastSpace = true;
    }

    // TAB n: spaces to column n (of 32), on the next line if it is behind
    private void Tab(int n)
    {
        n %= 32;
        int col = CurColumn;
        if (n < col) { for (int k = col; k < 32; k++) Char(32); col = 0; }
        for (int k = col; k < n; k++) Char(32);
    }

    // INK, PAPER, FLASH, BRIGHT, INVERSE, OVER (codes 16 – 21) to v: for this statement only
    // (temporary) or from now on as well
    public void Colour(int code, int v, bool temporary)
    {
        void Set(int attr, int mask, int bits, int value, bool transparent)
        {
            Ram[attr] = (byte)(Ram[attr] & ~bits | value & bits);
            Ram[mask] = (byte)(transparent ? Ram[mask] | bits : Ram[mask] & ~bits);
        }
        void Flag(int bit, bool on)
        {
            Ram[PFlag] = (byte)(on ? Ram[PFlag] | 1 << bit : Ram[PFlag] & ~(1 << bit));
            if (!temporary) Ram[PFlag] = (byte)(on ? Ram[PFlag] | 1 << (bit + 1) : Ram[PFlag] & ~(1 << (bit + 1)));
        }
        switch (code)
        {
            case 16:   // INK
                if (v > 9) throw new ZxError('K');
                Set(AttrT, MaskT, 0x07, v, v == 8);
                if (!temporary) Set(AttrP, MaskP, 0x07, v, v == 8);
                Flag(4, v == 9);
                break;
            case 17:   // PAPER
                if (v > 9) throw new ZxError('K');
                Set(AttrT, MaskT, 0x38, v << 3, v == 8);
                if (!temporary) Set(AttrP, MaskP, 0x38, v << 3, v == 8);
                Flag(6, v == 9);
                break;
            case 18:   // FLASH
            case 19:   // BRIGHT
            {
                if (v > 1 && v != 8) throw new ZxError('K');
                int bit = code == 18 ? 0x80 : 0x40;
                Set(AttrT, MaskT, bit, v == 1 ? bit : 0, v == 8);
                if (!temporary) Set(AttrP, MaskP, bit, v == 1 ? bit : 0, v == 8);
                break;
            }
            case 20:   // INVERSE
                if (v > 1) throw new ZxError('K');
                Flag(2, v == 1);
                break;
            case 21:   // OVER
                if (v > 1) throw new ZxError('K');
                Flag(0, v == 1);
                break;
        }
    }

    // The colours of a square after something is printed or plotted there in the temporary colours
    private byte NewAttr(byte old)
    {
        int a = Ram[AttrT] & ~Ram[MaskT] | old & Ram[MaskT];
        int f = Ram[PFlag];
        int paper = a >> 3 & 7, ink = a & 7;
        if ((f & 0x10) != 0) a = a & ~7 | (paper >= 4 ? 0 : 7);           // INK 9: a contrast to the paper
        if ((f & 0x40) != 0) a = a & ~0x38 | (ink >= 4 ? 0 : 7) << 3;     // PAPER 9
        return (byte)a;
    }

    private bool Over => (Ram[PFlag] & 1) != 0;
    private bool Inverse => (Ram[PFlag] & 4) != 0;

    // A printable character at the cursor, then the cursor on
    private void Char(int c)
    {
        int col = CurColumn;
        if (col >= 32) { NewLine(); col = 0; }
        if (!Lower && Row >= Lines_)
        {
            ScrollUp();
            Row = Lines_ - 1;
        }
        int row = Lower ? 22 + LowerRow : Row;
        Span<byte> glyph = stackalloc byte[8];
        Glyph(c, glyph);
        for (int y = 0; y < 8; y++)
        {
            int a = PixelAddress(row * 8 + y, col);
            byte bits = glyph[y];
            if (Inverse) bits = (byte)~bits;
            Ram[a] = Over ? (byte)(Ram[a] ^ bits) : bits;
        }
        int at = AttrAddress(row, col);
        Ram[at] = Lower ? Ram[BordCr] : NewAttr(Ram[at]);
        SetColumn(col + 1);
        _lastSpace = c == 32;
    }

    // The 8 x 8 picture of a character: from CHARS (32 – 127), the block graphics (128 – 143) or the
    // user-defined graphics (144 – 164)
    public void Glyph(int c, Span<byte> into)
    {
        if (c is >= 32 and <= 127)
        {
            int at = Peek16(Chars) + c * 8;
            for (int y = 0; y < 8; y++) into[y] = Ram[(at + y) & 0xFFFF];
        }
        else if (c is >= 128 and <= 143)
        {
            int q = c - 128;
            byte top = (byte)(((q & 2) != 0 ? 0xF0 : 0) | ((q & 1) != 0 ? 0x0F : 0));
            byte bottom = (byte)(((q & 8) != 0 ? 0xF0 : 0) | ((q & 4) != 0 ? 0x0F : 0));
            for (int y = 0; y < 8; y++) into[y] = y < 4 ? top : bottom;
        }
        else if (c is >= 144 and <= 164)
        {
            int at = Peek16(Udg) + (c - 144) * 8;
            for (int y = 0; y < 8; y++) into[y] = Ram[(at + y) & 0xFFFF];
        }
        else into.Clear();
    }

    // ── PLOT, DRAW and CIRCLE: x 0 – 255 from the left, y 0 – 175 from the bottom ──
    public int PlotX => Ram[Coords];
    public int PlotY => Ram[Coords + 1];

    public void Plot(int x, int y)
    {
        if (x < 0 || x > 255 || y < 0 || y > 175) throw new ZxError('B');
        Pixel(x, y);
        Ram[Coords] = (byte)x;
        Ram[Coords + 1] = (byte)y;
    }

    private void Pixel(int x, int y)
    {
        int row = 175 - y;
        int a = PixelAddress(row, x >> 3);
        byte bit = (byte)(0x80 >> (x & 7));
        if (Over) Ram[a] ^= bit;
        else if (Inverse) Ram[a] &= (byte)~bit;
        else Ram[a] |= bit;
        int at = AttrAddress(row >> 3, x >> 3);
        Ram[at] = NewAttr(Ram[at]);
    }

    // DRAW x,y: a line from the last point by x across and y up, as the ROM steps it
    public void Draw(int dx, int dy)
    {
        int x0 = PlotX, y0 = PlotY;
        if (x0 + dx is < 0 or > 255 || y0 + dy is < 0 or > 175) throw new ZxError('B');
        int ax = Math.Abs(dx), ay = Math.Abs(dy), sx = Math.Sign(dx), sy = Math.Sign(dy);
        int n = Math.Max(ax, ay);
        int x = x0, y = y0;
        int err = n / 2;
        for (int i = 0; i < n; i++)
        {
            if (ax >= ay)
            {
                x += sx;
                err += ay;
                if (err >= ax) { err -= ax; y += sy; }
            }
            else
            {
                y += sy;
                err += ax;
                if (err >= ay) { err -= ay; x += sx; }
            }
            Pixel(x, y);
        }
        Ram[Coords] = (byte)(x0 + dx);
        Ram[Coords + 1] = (byte)(y0 + dy);
    }

    // DRAW x,y,a: an arc to the same point, turning through a radians (anticlockwise when a > 0)
    public void DrawArc(double dx, double dy, double a)
    {
        if (Math.Abs(a) < 0.0001 || dx == 0 && dy == 0) { Draw((int)Math.Round(dx), (int)Math.Round(dy)); return; }
        double x0 = PlotX, y0 = PlotY;
        double chord = Math.Sqrt(dx * dx + dy * dy);
        double radius = chord / 2 / Math.Sin(Math.Abs(a) / 2);
        int n = (int)Math.Clamp(Math.Ceiling(Math.Abs(a) * radius / 4), 4, 252);
        // The chord turned through a/2 and shortened: each step of the arc is one turn of a/n
        double step = a / n;
        double len = chord / n * Math.Sin(Math.Abs(a) / 2) / (Math.Abs(a) / 2) * (Math.Abs(step) / 2) / Math.Sin(Math.Abs(step) / 2);
        double dir = Math.Atan2(dy, dx) - a / 2 + step / 2;
        double x = x0, y = y0;
        for (int i = 0; i < n; i++)
        {
            double nx = i == n - 1 ? x0 + dx : x + len * Math.Cos(dir);
            double ny = i == n - 1 ? y0 + dy : y + len * Math.Sin(dir);
            Draw((int)Math.Round(nx) - PlotX, (int)Math.Round(ny) - PlotY);
            x = nx; y = ny;
            dir += step;
        }
    }

    // CIRCLE x,y,r: drawn as a ring of short lines, from its right-hand point anticlockwise
    public void Circle(double cx, double cy, double r)
    {
        r = Math.Abs(r);
        if (cx - r < -0.5 || cx + r > 255.5 || cy - r < -0.5 || cy + r > 175.5) throw new ZxError('B');
        if (r < 1) { Plot((int)Math.Round(cx), (int)Math.Round(cy)); return; }
        int n = Math.Max(8, (int)Math.Ceiling(2 * Math.PI * r / 4 / 4) * 4);
        int sx = (int)Math.Round(cx + r), sy = (int)Math.Round(cy);
        Pixel(sx, sy);
        Ram[Coords] = (byte)sx; Ram[Coords + 1] = (byte)sy;
        for (int i = 1; i <= n; i++)
        {
            double t = 2 * Math.PI * i / n;
            int x = (int)Math.Round(cx + r * Math.Cos(t)), y = (int)Math.Round(cy + r * Math.Sin(t));
            if (i == n) { x = sx; y = sy; }
            if (x == PlotX && y == PlotY) continue;
            Draw(x - PlotX, y - PlotY);
        }
    }

    public int Point(int x, int y)
    {
        if (x < 0 || x > 255 || y < 0 || y > 175) throw new ZxError('B');
        return Ram[PixelAddress(175 - y, x >> 3)] >> (7 - (x & 7)) & 1;
    }

    public int Attr(int row, int col)
    {
        if (row < 0 || row > 23 || col < 0 || col > 31) throw new ZxError('B');
        return Ram[AttrAddress(row, col)];
    }

    // SCREEN$: the character (32 – 127) at a square, as it is or in inverse, or ""
    public string ScreenChar(int row, int col)
    {
        if (row < 0 || row > 23 || col < 0 || col > 31) throw new ZxError('B');
        Span<byte> cell = stackalloc byte[8];
        for (int y = 0; y < 8; y++) cell[y] = Ram[PixelAddress(row * 8 + y, col)];
        int chars = Peek16(Chars);
        for (int c = 32; c <= 127; c++)
        {
            bool same = true, inverse = true;
            for (int y = 0; y < 8 && (same || inverse); y++)
            {
                byte g = Ram[(chars + c * 8 + y) & 0xFFFF];
                same &= g == cell[y];
                inverse &= (byte)~g == cell[y];
            }
            if (same || inverse) return ((char)c).ToString();
        }
        return "";
    }

    // ── The border: its colour as it was at each line of the last frame ──
    private readonly List<(int Line, int Colour)> _borderNow = new(), _borderDone = new();
    private int _borderAtStart = 7, _borderDoneStart = 7;

    public void SetBorder(int colour)
    {
        if (colour < 0 || colour > 7) throw new ZxError('K');
        Border = colour;
        _borderNow.Add((Cycle / LineStates, colour));
        Ram[BordCr] = (byte)(Ram[BordCr] & 0xC0 | colour << 3 | (colour >= 4 ? 0 : 7));
    }

    // ── A frame: the keyboard, FRAMES and FLASH ──────────────────────────
    public void Frame(Func<string, bool>? keyDown)
    {
        Frames++;
        Cycle = Math.Max(0, Cycle - FrameStates);
        _borderDone.Clear();
        _borderDone.AddRange(_borderNow);
        _borderDoneStart = _borderAtStart;
        _borderNow.Clear();
        _borderAtStart = Border;
        int f = Ram[FramesVar] | Ram[FramesVar + 1] << 8 | Ram[FramesVar + 2] << 16;
        f = (f + 1) & 0xFFFFFF;
        Ram[FramesVar] = (byte)f; Ram[FramesVar + 1] = (byte)(f >> 8); Ram[FramesVar + 2] = (byte)(f >> 16);
        ScanKeys(keyDown);
        Background();
    }

    // The picture: the border, and the screen from its memory (FLASH swaps ink and paper every 16 frames)
    public void Render(byte[] pixels)
    {
        bool flash = (Frames / 16 & 1) != 0;
        int border = _borderDoneStart, next = 0;
        for (int py = 0; py < Height; py++)
        {
            int line = FirstLine + py;
            while (next < _borderDone.Count && _borderDone[next].Line <= line) border = _borderDone[next++].Colour;
            int o = py * Width;
            int sy = py - Top;
            if (sy < 0 || sy >= 192)
            {
                pixels.AsSpan(o, Width).Fill((byte)border);
                continue;
            }
            pixels.AsSpan(o, Left).Fill((byte)border);
            pixels.AsSpan(o + Left + 256, Width - Left - 256).Fill((byte)border);
            for (int cx = 0; cx < 32; cx++)
            {
                byte bits = Ram[PixelAddress(sy, cx)];
                byte a = Ram[AttrAddress(sy >> 3, cx)];
                int bright = (a & 0x40) != 0 ? 8 : 0;
                int ink = (a & 7) | bright, paper = (a >> 3 & 7) | bright;
                if (flash && (a & 0x80) != 0) (ink, paper) = (paper, ink);
                int p = o + Left + cx * 8;
                for (int b = 0; b < 8; b++) pixels[p + b] = (byte)((bits & 0x80 >> b) != 0 ? ink : paper);
            }
        }
        if (CursorShown && (Frames / 16 & 1) == 0)
        {
            // INPUT's cursor: a flashing L in the lower screen
            int row = 22 + LowerRow, col = Math.Min(LowerColumn, 31);
            for (int y = 0; y < 8; y++)
            {
                byte g = Ram[Font + ('L' - 32) * 8 + y];
                int p = (Top + row * 8 + y) * Width + Left + col * 8;
                for (int b = 0; b < 8; b++) pixels[p + b] = (byte)((g & 0x80 >> b) != 0 ? 7 : 0);
            }
        }
    }

    // ── The keyboard: eight half rows of five keys ───────────────────────
    // Each half row as IN reads it (the address's high byte picks the rows: a 0 bit reads that row)
    private readonly byte[] _rows = Enumerable.Repeat((byte)0x1F, 8).ToArray();
    private static readonly string[][] Matrix =
    [
        ["CAPS", "Z", "X", "C", "V"], ["A", "S", "D", "F", "G"], ["Q", "W", "E", "R", "T"], ["1", "2", "3", "4", "5"],
        ["0", "9", "8", "7", "6"], ["P", "O", "I", "U", "Y"], ["ENTER", "L", "K", "J", "H"], ["SPACE", "SYM", "M", "N", "B"],
    ];

    // The Spectrum's keys that a key of this computer presses
    private static IEnumerable<string> SpectrumKeys(string name)
    {
        switch (name)
        {
            case "LeftShift": case "RightShift": yield return "CAPS"; break;
            case "LeftCtrl": case "RightCtrl": case "LeftAlt": case "RightAlt": yield return "SYM"; break;
            case "Return": case "Enter": yield return "ENTER"; break;
            case "Space": yield return "SPACE"; break;
            case "Back": case "Delete": yield return "CAPS"; yield return "0"; break;
            case "Left": yield return "CAPS"; yield return "5"; break;
            case "Down": yield return "CAPS"; yield return "6"; break;
            case "Up": yield return "CAPS"; yield return "7"; break;
            case "Right": yield return "CAPS"; yield return "8"; break;
            case "Escape": yield return "CAPS"; yield return "SPACE"; break;
            case "OemComma": yield return "SYM"; yield return "N"; break;
            case "OemPeriod": case "Decimal": yield return "SYM"; yield return "M"; break;
            case "OemMinus": case "Subtract": yield return "SYM"; yield return "J"; break;
            case "OemPlus": case "Add": yield return "SYM"; yield return "K"; break;
            case "Multiply": yield return "SYM"; yield return "B"; break;
            case "Divide": yield return "SYM"; yield return "V"; break;
            default:
                if (name.Length == 1 && char.IsAsciiLetterUpper(name[0])) yield return name;
                else if (name.Length == 2 && name[0] == 'D' && char.IsAsciiDigit(name[1])) yield return name[1..];
                else if (name.StartsWith("NumPad", StringComparison.Ordinal) && name.Length == 7) yield return name[6..];
                break;
        }
    }

    private static readonly string[] PcKeys = BuildPcKeys();

    private static string[] BuildPcKeys()
    {
        var k = new List<string> { "LeftShift", "RightShift", "LeftCtrl", "RightCtrl", "LeftAlt", "RightAlt", "Return", "Enter", "Space",
            "Back", "Delete", "Left", "Down", "Up", "Right", "Escape", "OemComma", "OemPeriod", "Decimal", "OemMinus", "Subtract",
            "OemPlus", "Add", "Multiply", "Divide" };
        for (char c = 'A'; c <= 'Z'; c++) k.Add(c.ToString());
        for (int d = 0; d <= 9; d++) { k.Add("D" + d); k.Add("NumPad" + d); }
        return k.ToArray();
    }

    private readonly HashSet<string> _down = new(), _wasDown = new();
    private readonly Queue<int> _typed = new();
    private int _repeatKey = -1, _repeatFrames;
    public bool Break;   // CAPS SHIFT and SPACE (Escape) held

    private void ScanKeys(Func<string, bool>? keyDown)
    {
        _down.Clear();
        if (keyDown != null)
            foreach (var pc in PcKeys)
                if (keyDown(pc)) foreach (var z in SpectrumKeys(pc)) _down.Add(z);
        for (int r = 0; r < 8; r++)
        {
            int bits = 0x1F;
            for (int b = 0; b < 5; b++) if (_down.Contains(Matrix[r][b])) bits &= ~(1 << b);
            _rows[r] = (byte)bits;
        }
        Break = _down.Contains("CAPS") && _down.Contains("SPACE");
        // A key that goes down is typed (LAST K, and the queue INPUT reads); held, it repeats
        int key = KeyCode();
        if (key >= 0)
        {
            bool fresh = key != _repeatKey;
            if (fresh) _repeatFrames = 0; else _repeatFrames++;
            if (fresh || _repeatFrames >= Ram[23561] && (_repeatFrames - Ram[23561]) % Math.Max(1, (int)Ram[23562]) == 0)
            {
                Ram[LastK] = (byte)key;
                Ram[Flags] |= 0x20;
                if (_typed.Count < 16) _typed.Enqueue(key);
            }
        }
        _repeatKey = key;
    }

    // IN port: the keyboard's half rows (port 254) and the Kempston joystick (port 31)
    public int In(int port)
    {
        if ((port & 0xFF) == 0x1F)
        {
            // Kempston: right, left, down, up, fire, as the cursor keys and Space... read through the
            // Spectrum's keys they press
            int j = 0;
            if (_down.Contains("8")) j |= 1;
            if (_down.Contains("5")) j |= 2;
            if (_down.Contains("6")) j |= 4;
            if (_down.Contains("7")) j |= 8;
            if (_down.Contains("SPACE") || _down.Contains("SYM") && !_down.Contains("CAPS")) j |= 16;
            return j;
        }
        if ((port & 1) != 0) return 255;
        int high = port >> 8 & 0xFF, v = 0x1F;
        for (int r = 0; r < 8; r++) if ((high & 1 << r) == 0) v &= _rows[r];
        return v | 0xA0;
    }

    // The code of the key held now, as INKEY$ gives it: a small letter, a capital with CAPS SHIFT,
    // the sign on the key with SYMBOL SHIFT; -1 for none
    private int KeyCode()
    {
        bool caps = _down.Contains("CAPS"), sym = _down.Contains("SYM");
        foreach (var row in Matrix)
            foreach (var k in row)
            {
                if (k is "CAPS" or "SYM" || !_down.Contains(k)) continue;
                if (k == "ENTER") return 13;
                if (k == "SPACE") return caps ? -1 : 32;
                if (sym && Symbols.TryGetValue(k, out var s)) return s;
                if (k.Length == 1 && char.IsAsciiDigit(k[0]))
                {
                    if (caps) return k[0] switch { '0' => 12, '5' => 8, '6' => 10, '7' => 11, '8' => 9, _ => -1 };
                    return k[0];
                }
                if (k.Length == 1) return caps || (Ram[Flags2] & 8) != 0 ? k[0] : char.ToLowerInvariant(k[0]);
            }
        return -1;
    }

    private static readonly Dictionary<string, int> Symbols = new()
    {
        ["1"] = '!', ["2"] = '@', ["3"] = '#', ["4"] = '$', ["5"] = '%', ["6"] = '&', ["7"] = '\'', ["8"] = '(', ["9"] = ')', ["0"] = '_',
        ["Q"] = 199, ["W"] = 201, ["E"] = 200, ["R"] = '<', ["T"] = '>', ["Y"] = 198, ["U"] = 197, ["I"] = 172,
        ["O"] = ';', ["P"] = '"', ["A"] = 226, ["S"] = 195, ["D"] = 205, ["F"] = 204, ["G"] = 203, ["H"] = '^',
        ["J"] = '-', ["K"] = '+', ["L"] = '=', ["Z"] = ':', ["X"] = 96, ["C"] = '?', ["V"] = '/', ["B"] = '*',
        ["N"] = ',', ["M"] = '.',
    };

    public string Inkey() => KeyCode() is >= 0 and var k ? ((char)k).ToString() : "";

    public bool AnyKey => KeyCode() >= 0;

    // The next key typed, or -1
    public int NextKey() => _typed.Count > 0 ? _typed.Dequeue() : -1;

    public void ForgetKeys() => _typed.Clear();

    // ── Numbers and RND as the Spectrum has them ─────────────────────────
    // PRINT's numbers: eight digits, no space around them, E from 1E+8 up (as 1.2345679E+8) and below 1E-5
    public static string Format(double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) throw new ZxError('6');
        if (v == 0) return "0";
        var sign = v < 0 ? "-" : "";
        double a = Math.Abs(v);
        var e8 = a.ToString("E7", CultureInfo.InvariantCulture);        // d.dddddddE+xxx
        var digits = (e8[0] + e8[2..9]).TrimEnd('0');
        int exp = int.Parse(e8[10..], CultureInfo.InvariantCulture);    // a = d.ddd × 10^exp
        if (digits.Length == 0) return "0";
        if (exp >= 8 || exp < -5)
            return sign + digits[..1] + (digits.Length > 1 ? "." + digits[1..] : "") + "E" + (exp < 0 ? "-" : "+") + Math.Abs(exp).ToString(CultureInfo.InvariantCulture);
        int point = exp + 1;   // digits before the point
        string s;
        if (point <= 0) s = "." + new string('0', -point) + digits;
        else if (digits.Length <= point) s = digits + new string('0', point - digits.Length);
        else s = digits[..point] + "." + digits[point..];
        return sign + s;
    }

    // RND: the Spectrum's own sequence from SEED: (SEED + 1) × 75 mod 65537 – 1, over 65536
    public double Rnd()
    {
        int s = Peek16(Seed);
        s = (int)((long)(s + 1) * 75 % 65537) - 1;
        if (s < 0) s += 65536;
        Poke16(Seed, s);
        return s / 65536.0;
    }

    // RANDOMIZE n: SEED = n, or the frames counted since the Spectrum started when n is 0
    public void Randomize(double n)
    {
        int v = (int)Math.Round(n);
        if (v < 0 || v > 65535) throw new ZxError('B');
        Poke16(Seed, v == 0 ? Peek16(FramesVar) : v);
    }

    // ── The font: the characters 32 – 127, drawn for AMOS Like Basic in the Spectrum's style ──
    public static readonly byte[] Font8 =
    [
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x10, 0x10, 0x10, 0x10, 0x00, 0x10, 0x00,
        0x00, 0x28, 0x28, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x24, 0x7E, 0x24, 0x24, 0x7E, 0x24, 0x00,
        0x00, 0x10, 0x3C, 0x50, 0x38, 0x14, 0x78, 0x10, 0x00, 0x62, 0x64, 0x08, 0x10, 0x26, 0x46, 0x00,
        0x00, 0x30, 0x48, 0x30, 0x4A, 0x44, 0x3A, 0x00, 0x00, 0x08, 0x10, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x08, 0x10, 0x10, 0x10, 0x10, 0x08, 0x00, 0x00, 0x20, 0x10, 0x10, 0x10, 0x10, 0x20, 0x00,
        0x00, 0x00, 0x28, 0x10, 0x7C, 0x10, 0x28, 0x00, 0x00, 0x00, 0x10, 0x10, 0x7C, 0x10, 0x10, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x10, 0x10, 0x20, 0x00, 0x00, 0x00, 0x00, 0x7C, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x18, 0x18, 0x00, 0x00, 0x00, 0x02, 0x04, 0x08, 0x10, 0x20, 0x00,
        0x00, 0x3C, 0x46, 0x4A, 0x52, 0x62, 0x3C, 0x00, 0x00, 0x18, 0x28, 0x08, 0x08, 0x08, 0x3E, 0x00,
        0x00, 0x3C, 0x42, 0x02, 0x3C, 0x40, 0x7E, 0x00, 0x00, 0x3C, 0x42, 0x0C, 0x02, 0x42, 0x3C, 0x00,
        0x00, 0x08, 0x18, 0x28, 0x48, 0x7E, 0x08, 0x00, 0x00, 0x7E, 0x40, 0x7C, 0x02, 0x42, 0x3C, 0x00,
        0x00, 0x3C, 0x40, 0x7C, 0x42, 0x42, 0x3C, 0x00, 0x00, 0x7E, 0x02, 0x04, 0x08, 0x10, 0x10, 0x00,
        0x00, 0x3C, 0x42, 0x3C, 0x42, 0x42, 0x3C, 0x00, 0x00, 0x3C, 0x42, 0x42, 0x3E, 0x02, 0x3C, 0x00,
        0x00, 0x00, 0x00, 0x10, 0x00, 0x00, 0x10, 0x00, 0x00, 0x00, 0x10, 0x00, 0x00, 0x10, 0x10, 0x20,
        0x00, 0x00, 0x08, 0x10, 0x20, 0x10, 0x08, 0x00, 0x00, 0x00, 0x00, 0x7C, 0x00, 0x7C, 0x00, 0x00,
        0x00, 0x00, 0x20, 0x10, 0x08, 0x10, 0x20, 0x00, 0x00, 0x3C, 0x42, 0x04, 0x08, 0x00, 0x08, 0x00,
        0x00, 0x3C, 0x4A, 0x56, 0x5E, 0x40, 0x3C, 0x00, 0x00, 0x3C, 0x42, 0x42, 0x7E, 0x42, 0x42, 0x00,
        0x00, 0x7C, 0x42, 0x7C, 0x42, 0x42, 0x7C, 0x00, 0x00, 0x3C, 0x42, 0x40, 0x40, 0x42, 0x3C, 0x00,
        0x00, 0x78, 0x44, 0x42, 0x42, 0x44, 0x78, 0x00, 0x00, 0x7E, 0x40, 0x7C, 0x40, 0x40, 0x7E, 0x00,
        0x00, 0x7E, 0x40, 0x7C, 0x40, 0x40, 0x40, 0x00, 0x00, 0x3C, 0x42, 0x40, 0x4E, 0x42, 0x3C, 0x00,
        0x00, 0x42, 0x42, 0x7E, 0x42, 0x42, 0x42, 0x00, 0x00, 0x3E, 0x08, 0x08, 0x08, 0x08, 0x3E, 0x00,
        0x00, 0x02, 0x02, 0x02, 0x42, 0x42, 0x3C, 0x00, 0x00, 0x44, 0x48, 0x70, 0x48, 0x44, 0x42, 0x00,
        0x00, 0x40, 0x40, 0x40, 0x40, 0x40, 0x7E, 0x00, 0x00, 0x42, 0x66, 0x5A, 0x42, 0x42, 0x42, 0x00,
        0x00, 0x42, 0x62, 0x52, 0x4A, 0x46, 0x42, 0x00, 0x00, 0x3C, 0x42, 0x42, 0x42, 0x42, 0x3C, 0x00,
        0x00, 0x7C, 0x42, 0x42, 0x7C, 0x40, 0x40, 0x00, 0x00, 0x3C, 0x42, 0x42, 0x52, 0x4A, 0x3C, 0x00,
        0x00, 0x7C, 0x42, 0x42, 0x7C, 0x44, 0x42, 0x00, 0x00, 0x3C, 0x40, 0x3C, 0x02, 0x42, 0x3C, 0x00,
        0x00, 0x7C, 0x10, 0x10, 0x10, 0x10, 0x10, 0x00, 0x00, 0x42, 0x42, 0x42, 0x42, 0x42, 0x3C, 0x00,
        0x00, 0x42, 0x42, 0x42, 0x42, 0x24, 0x18, 0x00, 0x00, 0x42, 0x42, 0x42, 0x42, 0x5A, 0x24, 0x00,
        0x00, 0x42, 0x24, 0x18, 0x18, 0x24, 0x42, 0x00, 0x00, 0x44, 0x28, 0x10, 0x10, 0x10, 0x10, 0x00,
        0x00, 0x7E, 0x04, 0x08, 0x10, 0x20, 0x7E, 0x00, 0x00, 0x1C, 0x10, 0x10, 0x10, 0x10, 0x1C, 0x00,
        0x00, 0x00, 0x40, 0x20, 0x10, 0x08, 0x04, 0x00, 0x00, 0x38, 0x08, 0x08, 0x08, 0x08, 0x38, 0x00,
        0x00, 0x10, 0x38, 0x54, 0x10, 0x10, 0x10, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0xFF,
        0x00, 0x1C, 0x22, 0x78, 0x20, 0x20, 0x7E, 0x00, 0x00, 0x00, 0x38, 0x04, 0x3C, 0x44, 0x3C, 0x00,
        0x00, 0x40, 0x40, 0x78, 0x44, 0x44, 0x78, 0x00, 0x00, 0x00, 0x38, 0x40, 0x40, 0x40, 0x38, 0x00,
        0x00, 0x04, 0x04, 0x3C, 0x44, 0x44, 0x3C, 0x00, 0x00, 0x00, 0x38, 0x44, 0x78, 0x40, 0x3C, 0x00,
        0x00, 0x18, 0x20, 0x30, 0x20, 0x20, 0x20, 0x00, 0x00, 0x00, 0x3C, 0x44, 0x44, 0x3C, 0x04, 0x38,
        0x00, 0x40, 0x40, 0x78, 0x44, 0x44, 0x44, 0x00, 0x00, 0x10, 0x00, 0x30, 0x10, 0x10, 0x38, 0x00,
        0x00, 0x04, 0x00, 0x04, 0x04, 0x04, 0x44, 0x38, 0x00, 0x20, 0x28, 0x30, 0x30, 0x28, 0x24, 0x00,
        0x00, 0x20, 0x20, 0x20, 0x20, 0x20, 0x18, 0x00, 0x00, 0x00, 0x68, 0x54, 0x54, 0x54, 0x54, 0x00,
        0x00, 0x00, 0x78, 0x44, 0x44, 0x44, 0x44, 0x00, 0x00, 0x00, 0x38, 0x44, 0x44, 0x44, 0x38, 0x00,
        0x00, 0x00, 0x78, 0x44, 0x44, 0x78, 0x40, 0x40, 0x00, 0x00, 0x3C, 0x44, 0x44, 0x3C, 0x04, 0x06,
        0x00, 0x00, 0x38, 0x20, 0x20, 0x20, 0x20, 0x00, 0x00, 0x00, 0x38, 0x40, 0x38, 0x04, 0x78, 0x00,
        0x00, 0x20, 0x70, 0x20, 0x20, 0x20, 0x18, 0x00, 0x00, 0x00, 0x44, 0x44, 0x44, 0x44, 0x38, 0x00,
        0x00, 0x00, 0x44, 0x44, 0x28, 0x28, 0x10, 0x00, 0x00, 0x00, 0x44, 0x54, 0x54, 0x54, 0x28, 0x00,
        0x00, 0x00, 0x44, 0x28, 0x10, 0x28, 0x44, 0x00, 0x00, 0x00, 0x44, 0x44, 0x44, 0x3C, 0x04, 0x38,
        0x00, 0x00, 0x7C, 0x08, 0x10, 0x20, 0x7C, 0x00, 0x00, 0x0C, 0x10, 0x60, 0x10, 0x10, 0x0C, 0x00,
        0x00, 0x10, 0x10, 0x10, 0x10, 0x10, 0x10, 0x00, 0x00, 0x60, 0x10, 0x0C, 0x10, 0x10, 0x60, 0x00,
        0x00, 0x00, 0x28, 0x50, 0x00, 0x00, 0x00, 0x00, 0x00, 0x3C, 0x42, 0x5A, 0x52, 0x5A, 0x42, 0x3C,
    ];
}

// An error as the Spectrum reports it: its code and its words
public sealed class ZxError(char code, string? text = null) : Exception(Report(code, text))
{
    public char Code { get; } = code;

    public static string Report(char code, string? text = null) => code + " " + (text ?? code switch
    {
        '0' => "OK",
        '1' => "NEXT without FOR",
        '2' => "Variable not found",
        '3' => "Subscript wrong",
        '4' => "Out of memory",
        '5' => "Out of screen",
        '6' => "Number too big",
        '7' => "RETURN without GO SUB",
        '8' => "End of file",
        '9' => "STOP statement",
        'A' => "Invalid argument",
        'B' => "Integer out of range",
        'C' => "Nonsense in BASIC",
        'D' => "BREAK - CONT repeats",
        'E' => "Out of DATA",
        'F' => "Invalid file name",
        'G' => "No room for line",
        'H' => "STOP in INPUT",
        'I' => "FOR without NEXT",
        'J' => "Invalid I/O device",
        'K' => "Invalid colour",
        'L' => "BREAK into program",
        'M' => "RAMTOP no good",
        'N' => "Statement lost",
        'O' => "Invalid stream",
        'P' => "FN without DEF",
        'Q' => "Parameter error",
        'R' => "Tape loading error",
        _ => "Error",
    });
}
