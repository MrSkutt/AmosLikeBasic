using System;
using System.Collections.Generic;
using System.Linq;

namespace AmosLikeBasic;

// AMOS mode, part 3: AMAL channels, the mouse, and the Amiga's copper and display, for programs
// that write their own copper list (Loke $DFF080 ... Copper Off) or build one with Cop Move.
public sealed partial class AmosMachine : IAmalTarget
{
    // ── AMAL ──────────────────────────────────────────────────────────────
    public readonly SortedDictionary<int, AmalChannel> Channels = new();
    public readonly int[] Amreg = new int[26];
    public bool AmalFrozen;

    public AmalChannel Channel(int n)
    {
        if (!Channels.TryGetValue(n, out var c)) Channels[n] = c = new AmalChannel(n) { Target = n };
        return c;
    }

    public void TickAmal()
    {
        if (AmalFrozen) return;
        foreach (var c in Channels.Values) c.Tick(this);
    }

    private AmosObject Bob(int n)
    {
        if (!Bobs.TryGetValue(n, out var b)) Bobs[n] = b = (Current?.Number ?? 0, new AmosObject());
        return b.Bob;
    }

    private AmosObject SpriteObj(int n)
    {
        if (!Sprites.TryGetValue(n, out var s)) Sprites[n] = s = new AmosObject();
        return s;
    }

    private AmosScreen? ScreenOf(AmalChannel c) => Screens.TryGetValue(c.Target, out var s) ? s : null;

    public int GetX(AmalChannel c) => c.Kind switch
    {
        "Bob" => Bob(c.Target).X, "Sprite" => SpriteObj(c.Target).X,
        "Screen Display" => ScreenOf(c)?.DisplayX ?? 0, "Screen Offset" => ScreenOf(c)?.OffsetX ?? 0,
        "Rainbow" => Rainbows[c.Target & 3].Base, _ => 0,
    };

    public int GetY(AmalChannel c) => c.Kind switch
    {
        "Bob" => Bob(c.Target).Y, "Sprite" => SpriteObj(c.Target).Y,
        "Screen Display" => ScreenOf(c)?.DisplayY ?? 0, "Screen Offset" => ScreenOf(c)?.OffsetY ?? 0,
        "Rainbow" => Rainbows[c.Target & 3].Y, _ => 0,
    };

    public int GetImage(AmalChannel c) => c.Kind switch
    {
        "Bob" => Bob(c.Target).Image, "Sprite" => SpriteObj(c.Target).Image,
        "Rainbow" => Rainbows[c.Target & 3].H, _ => 0,
    };

    public void SetX(AmalChannel c, int v)
    {
        switch (c.Kind)
        {
            case "Bob": Bob(c.Target).X = v; break;
            case "Sprite": SpriteObj(c.Target).X = v; break;
            case "Screen Display": if (ScreenOf(c) is { } d) d.DisplayX = v; break;
            case "Screen Offset": if (ScreenOf(c) is { } o) o.OffsetX = v; break;
            case "Rainbow": Rainbows[c.Target & 3].Base = v; break;
        }
    }

    public void SetY(AmalChannel c, int v)
    {
        switch (c.Kind)
        {
            case "Bob": Bob(c.Target).Y = v; break;
            case "Sprite": SpriteObj(c.Target).Y = v; break;
            case "Screen Display": if (ScreenOf(c) is { } d) d.DisplayY = v; break;
            case "Screen Offset": if (ScreenOf(c) is { } o) o.OffsetY = v; break;
            case "Rainbow": Rainbows[c.Target & 3].Y = v; break;
        }
    }

    public void SetImage(AmalChannel c, int v)
    {
        switch (c.Kind)
        {
            case "Bob": Bob(c.Target).Image = v; break;
            case "Sprite": SpriteObj(c.Target).Image = v; break;
            case "Rainbow": Rainbows[c.Target & 3].H = v; break;
        }
    }

    public int Global(int i) => Amreg[i];
    public void SetGlobal(int i, int v) => Amreg[i] = v;

    // ── The mouse, in the hardware coordinates AMOS uses ──────────────────
    public int MouseX => GameMouse.X + OriginX;
    public int MouseY => GameMouse.Y + OriginY;
    public int MouseKeys => GameMouse.Buttons;
    public int Joystick { get; set; }

    // ── Screen memory: Logbase gives an address for each bitplane of a screen ─
    private const long ScreenMemory = 0x00800000, ScreenStep = 0x00080000, PlaneStep = 0x00010000;

    public long Logbase(int plane) => Current == null ? 0 : ScreenMemory + Current.Number * ScreenStep + plane * PlaneStep;

    // A byte of a screen's bitplane, worked out from its colour indexes
    private bool ScreenByte(long address, out int value)
    {
        value = 0;
        long rel = address - ScreenMemory;
        if (rel < 0 || rel >= 8 * ScreenStep) return false;
        int screen = (int)(rel / ScreenStep);
        int plane = (int)(rel % ScreenStep / PlaneStep);
        int offset = (int)(rel % PlaneStep);
        if (!Screens.TryGetValue(screen, out var s)) return true;
        int rowBytes = (s.Width + 7) / 8;
        int y = offset / rowBytes, x = offset % rowBytes * 8;
        if (y >= s.Height) return true;
        int bit = 1 << plane, row = y * s.Width;
        for (int k = 0; k < 8; k++)
            if (x + k < s.Width && (s.Pixels[row + x + k] & bit) != 0) value |= 0x80 >> k;
        return true;
    }

    public int ReadByte(long address)
    {
        if (StosCpu is { } st) return st.Peek8((uint)address);
        if (ScreenByte(address, out int v)) return v;
        return (int)Peek(address, 1);
    }

    // ── The copper ────────────────────────────────────────────────────────
    public bool AmosCopper = true;       // false after Copper Off: the program's own copper list shows
    public long Cop1Lc;                  // where that list is, written to $DFF080
    public List<int>? UserCopper;        // or a list made with Cop Move and Cop Wait (pairs of words)
    private List<int> _copperBuild = new();

    public bool CustomCopper => !AmosCopper && (UserCopper != null || Cop1Lc != 0);

    // A write to the Amiga's chips ($DFFxxx): the copper's address and the colour registers
    public bool HardwareWrite(long address, long value, int size)
    {
        if (Stos || address < 0xDFF000 || address > 0xDFF1FF) return false;
        int reg = (int)(address - 0xDFF000);
        if (size == 4)
        {
            HardwareWrite(address, value >> 16 & 0xFFFF, 2);
            HardwareWrite(address + 2, value & 0xFFFF, 2);
            return true;
        }
        switch (reg)
        {
            case 0x080: Cop1Lc = (Cop1Lc & 0xFFFF) | (value & 0xFFFF) << 16; break;
            case 0x082: Cop1Lc = (Cop1Lc & ~0xFFFFL) | (value & 0xFFFE); break;
            case >= 0x180 and < 0x1C0 when Current != null:
                Current.Palette[(reg - 0x180) / 2] = AmosScreen.Rgb12((int)value);
                break;
        }
        return true;
    }

    public void CopReset() => _copperBuild = new List<int>();
    public void CopMove(int reg, int value) { _copperBuild.Add(reg & 0x1FE); _copperBuild.Add(value & 0xFFFF); }
    public void CopWait(int x, int y)
    {
        // Lines from 256 on need a wait for the end of line 255 first, as on the Amiga
        if (y > 255 && !_copperBuild.Contains(0xFFDF)) { _copperBuild.Add(0xFFDF); _copperBuild.Add(0xFFFE); }
        _copperBuild.Add((y & 0xFF) << 8 | (x / 2 & 0x7F) << 1 | 1);
        _copperBuild.Add(0xFFFE);
    }
    public void CopSwap() { UserCopper = new List<int>(_copperBuild) { 0xFFFF, 0xFFFE }; }

    private List<int> CopperWords()
    {
        if (UserCopper != null) return UserCopper;
        var words = new List<int>();
        for (long a = Cop1Lc; words.Count < 8000; a += 4)
        {
            int w1 = (int)Peek(a, 2), w2 = (int)Peek(a + 2, 2);
            words.Add(w1); words.Add(w2);
            if (w1 == 0xFFFF && w2 == 0xFFFE) break;
        }
        return words;
    }

    // The picture the copper list makes: its colour changes line by line and the bitplanes it
    // points at, with the display window and modulos it sets
    public void RenderCopper(uint[] buf, int w, int h)
    {
        var cop = CopperWords();
        var color = new int[32];
        int bplcon0 = 0x1200, mod1 = 0, mod2 = 0, diwStrt = 0x2C81, diwStop = 0x2CC1, ddfStrt = 0x38, ddfStop = 0xD0;
        var bplpt = new long[6];
        int ip = 0, lineBase = 0;

        for (int v = 0; v < 312; v++)
        {
            // Carry out the list up to a wait for a later line. The copper only sees the low 8 bits
            // of the line, so after the wait for line 255 ($FFDF) the waits are for lines from 256
            while (ip + 1 < cop.Count)
            {
                int w1 = cop[ip], w2 = cop[ip + 1];
                if (w1 == 0xFFFF && w2 == 0xFFFE) { ip = cop.Count; break; }
                if ((w1 & 1) != 0)
                {
                    if ((w2 & 1) == 0)
                    {
                        int target = w1 == 0xFFDF ? 255 : lineBase + (w1 >> 8 & 0xFF);
                        if (target > v) break;
                        if (w1 == 0xFFDF) lineBase = 256;
                    }
                    ip += 2;
                    continue;
                }
                ip += 2;
                int reg = w1 & 0x1FE;
                switch (reg)
                {
                    case 0x100: bplcon0 = w2; break;
                    case 0x108: mod1 = (short)w2; break;
                    case 0x10A: mod2 = (short)w2; break;
                    case 0x08E: diwStrt = w2; break;
                    case 0x090: diwStop = w2; break;
                    case 0x092: ddfStrt = w2; break;
                    case 0x094: ddfStop = w2; break;
                    case >= 0x0E0 and < 0x0F8:
                    {
                        int p = (reg - 0xE0) / 4;
                        bplpt[p] = (reg & 2) == 0 ? (bplpt[p] & 0xFFFF) | (long)w2 << 16 : (bplpt[p] & ~0xFFFFL) | (w2 & 0xFFFE);
                        break;
                    }
                    case >= 0x180 and < 0x1C0: color[(reg - 0x180) / 2] = AmosScreen.Rgb12(w2); break;
                }
            }

            int vStart = diwStrt >> 8, vStop = (diwStop >> 8) | ((diwStop & 0x8000) == 0 ? 0x100 : 0);
            int row = v - vStart;
            if (row < 0 || row >= h) continue;
            int planes = bplcon0 >> 12 & 7;
            bool inWindow = v < vStop && planes > 0;
            int words = (ddfStop - ddfStrt) / 8 + 1;
            int bytes = words * 2;
            for (int x = 0; x < w; x++)
            {
                int c = 0;
                if (inWindow && x < bytes * 8)
                    for (int p = 0; p < planes; p++)
                        if ((ReadByte(bplpt[p] + (x >> 3)) & (0x80 >> (x & 7))) != 0) c |= 1 << p;
                buf[row * w + x] = 0xFF000000u | (uint)color[c & 31];
            }
            if (inWindow)
                for (int p = 0; p < planes; p++) bplpt[p] += bytes + ((p & 1) == 0 ? mod1 : mod2);
        }
    }
}
