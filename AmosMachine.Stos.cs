using System;
using System.Collections.Generic;

namespace AmosLikeBasic;

// STOS mode on the AMOS machine. The ST shows one screen, the physical one (physic); programs draw
// on the logical one (logic, the same as physic unless a program double buffers), and the back screen
// (back) is what is behind the sprites. They are AMOS screens 0 and 1; screen banks (reserve as
// screen n) are hidden screens 100 + n. The ST has one palette, so the screens share theirs.
public sealed partial class AmosMachine
{
    public bool Stos;
    // C64 mode: the C64 the program runs on (C64Machine), or null
    public C64Machine? C64;
    // Spectrum mode: the Spectrum the program runs on (ZxMachine), or null
    public ZxMachine? Zx;
    public bool StosReady;
    public int StosResolution;              // 0 low (320 x 200, 16 colours), 1 medium (640 x 200, 4), 2 high (640 x 400, 2)
    public int PhysicNo, LogicNo, BackNo = 1;
    public int[] StosPalette = new int[256];
    // shift speed, first: the colours from first (1 when it is not given) to 15 go round, one step
    // every speed frames; the colours below first stay as they are
    public int ShiftSpeed, ShiftCount, ShiftFirst = 1;

    public void TickShift()
    {
        if (!Stos || ShiftSpeed <= 0 || ++ShiftCount < ShiftSpeed) return;
        ShiftCount = 0;
        int first = Math.Clamp(ShiftFirst, 0, 15);
        if (first >= 15) return;
        int last = StosPalette[15];
        Array.Copy(StosPalette, first, StosPalette, first + 1, 15 - first);
        StosPalette[first] = last;
    }

    // Zones (set zone), scroll areas (def scroll) and text windows (windopen), by number
    public readonly Dictionary<int, (int X1, int Y1, int X2, int Y2)> Zones = new();
    public readonly Dictionary<int, (int X1, int Y1, int X2, int Y2, int Dx, int Dy)> ScrollAreas = new();
    public readonly Dictionary<int, StosWindow> Windows = new();
    public int CurrentWindow;

    // Files read with bload, by the address or bank they went to (unpack reads packed pictures from there)
    public readonly Dictionary<long, byte[]> Loaded = new();

    // Blocks grabbed with screen$, kept by a number that the string handed to the program carries
    public readonly List<AmosImage> Blocks = new();

    public const int ScreenBankBase = 100;
    public const long StosScreenAddress = 0x100000, StosScreenStep = 0x10000;

    // The palette STOS starts with in low resolution (from the STOS compiler's runtime, checked in
    // Hatari with STOS 5.5)
    public static readonly int[] StosDefaultPalette =
    [
        0x000, 0x777, 0x070, 0x000, 0x770, 0x420, 0x430, 0x450,
        0x555, 0x333, 0x733, 0x373, 0x773, 0x337, 0x737, 0x377,
    ];

    // A screen given as STOS gives it: an address (physic, logic, back, start of a screen bank) or a bank number
    public AmosScreen StosScreen(long value)
    {
        int n;
        if (value >= StosScreenAddress) n = (int)((value - StosScreenAddress) / StosScreenStep);
        else if (value is >= 1 and <= 15) n = ScreenBankBase + (int)value;
        else throw new Exception($"{value} is not a screen: use physic, logic, back or a screen bank");
        return Screens.TryGetValue(n, out var s) ? s : throw new Exception($"Bank {value} is not a screen (use reserve as screen)");
    }

    public static long StosAddress(int screenNumber) => StosScreenAddress + screenNumber * StosScreenStep;

    // Only the physical screen shows
    public void StosShowPhysic()
    {
        foreach (var s in Screens.Values) s.Visible = s.Number == PhysicNo;
        Current = Screens.TryGetValue(LogicNo, out var l) ? l : Current;
    }
}

public sealed class StosWindow
{
    public int X, Y, W, H;            // the text inside, in characters
    public int CursorX, CursorY;
    public int Pen = 1, Paper;
    public bool Border;
    public string Title = "";
}

// move x / move y: "start (speed, step, count)(...) L" or "... E end". Every speed frames the
// coordinate goes on by step, count times (0: for ever, or until it reaches end); then the next
// group. L starts again from the beginning (and from start, if the string has one).
public sealed class StosMove
{
    public readonly List<(int Speed, int Step, int Count)> Groups = new();
    public int? Start, End;
    public bool Loop;
    // Pending: a new string not started yet; Finished: it came to its end by itself (move on leaves
    // it so, while one stopped by move off starts again)
    public bool Active, Pending, Finished;
    private int _group, _done, _wait;
    private bool _again;            // L: back to the start at the next step

    public static StosMove Parse(string s)
    {
        var m = new StosMove();
        var t = s.Replace(" ", "");
        var start = System.Text.RegularExpressions.Regex.Match(t, @"^(-?\d+)");
        if (start.Success) m.Start = int.Parse(start.Value, System.Globalization.CultureInfo.InvariantCulture);
        foreach (System.Text.RegularExpressions.Match g in System.Text.RegularExpressions.Regex.Matches(t, @"\((-?\d+),(-?\d+),(-?\d+)\)"))
            m.Groups.Add((Math.Max(1, int.Parse(g.Groups[1].Value)), int.Parse(g.Groups[2].Value), Math.Max(0, int.Parse(g.Groups[3].Value))));
        var tail = System.Text.RegularExpressions.Regex.Match(t, @"\)([LlEe])(-?\d*)$");
        if (tail.Success)
        {
            if (tail.Groups[1].Value is "L" or "l") m.Loop = true;
            else if (tail.Groups[2].Value.Length > 0) m.End = int.Parse(tail.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        }
        m.Pending = true;
        return m;
    }

    public void Begin(ref int pos)
    {
        Pending = false;
        Finished = false;
        _group = 0; _done = 0;
        Active = Groups.Count > 0;
        if (Start is { } st) pos = st;
        if (Active) _wait = Groups[0].Speed;
    }

    // One frame; the coordinate it moves
    public void Tick(ref int pos)
    {
        if (!Active || --_wait > 0) return;
        if (_again)
        {
            _again = false;
            Begin(ref pos);
            return;
        }
        var (speed, step, count) = Groups[_group];
        _wait = speed;
        int before = pos;
        pos += step;
        if (End is { } end && (pos == end || step > 0 && before < end && pos > end || step < 0 && before > end && pos < end))
        {
            pos = end;
            Active = false;
            Finished = true;
            return;
        }
        if (count == 0 || ++_done < count) return;
        _done = 0;
        if (++_group < Groups.Count) { _wait = Groups[_group].Speed; return; }
        if (Loop) { _again = true; _wait = 1; }
        else if (End == null) { Active = false; Finished = true; }
        else _group = Groups.Count - 1;   // the last group goes on until it reaches the end
    }
}

// anim: "(image, frames)(...) L": each image for so many frames, then the next; L starts again
public sealed class StosAnim
{
    public readonly List<(int Image, int Frames)> Steps = new();
    public bool Loop, Active, Pending, Finished;
    private int _step, _wait;

    public static StosAnim Parse(string s)
    {
        var a = new StosAnim();
        var t = s.Replace(" ", "");
        foreach (System.Text.RegularExpressions.Match g in System.Text.RegularExpressions.Regex.Matches(t, @"\((-?\d+),(-?\d+)\)"))
            a.Steps.Add((int.Parse(g.Groups[1].Value), Math.Max(1, int.Parse(g.Groups[2].Value))));
        a.Loop = t.EndsWith('L') || t.EndsWith('l');
        a.Pending = true;
        return a;
    }

    public void Begin(ref int image)
    {
        Pending = false;
        Finished = false;
        _step = 0;
        Active = Steps.Count > 0;
        if (Active) { image = Steps[0].Image; _wait = Steps[0].Frames; }
    }

    public void Tick(ref int image)
    {
        if (!Active || --_wait > 0) return;
        if (++_step >= Steps.Count)
        {
            if (!Loop) { Active = false; Finished = true; return; }
            _step = 0;
        }
        image = Steps[_step].Image;
        _wait = Steps[_step].Frames;
    }
}

public sealed partial class AmosMachine
{
    public readonly Dictionary<int, StosMove> MoveX = new(), MoveY = new();
    public readonly Dictionary<int, StosAnim> Anims = new();
    public bool MovesFrozen, AnimsFrozen;
    public (int X1, int Y1, int X2, int Y2)? SpriteLimit, MouseLimit;

    // Each frame, as STOS's interrupt did: the sprites move and animate by themselves
    public void TickStosSprites()
    {
        if (!Stos) return;
        foreach (var (n, s) in Sprites)
        {
            int x = s.X, y = s.Y, img = s.Image;
            if (!MovesFrozen)
            {
                if (MoveX.TryGetValue(n, out var mx)) mx.Tick(ref x);
                if (MoveY.TryGetValue(n, out var my)) my.Tick(ref y);
            }
            if (!AnimsFrozen && Anims.TryGetValue(n, out var an)) an.Tick(ref img);
            s.X = x; s.Y = y; s.Image = img;
        }
    }

    public bool Moving(int n) =>
        MoveX.TryGetValue(n, out var mx) && mx.Active || MoveY.TryGetValue(n, out var my) && my.Active;

    // A sprite over the physical screen, cut to the area of limit sprite
    public void PasteStosSprite(AmosScreen s, AmosImage img, int x, int y, byte[] pix)
    {
        x -= img.HotX; y -= img.HotY;
        var (lx1, ly1, lx2, ly2) = SpriteLimit ?? (0, 0, s.Width, s.Height);
        for (int r = 0; r < img.Height; r++)
        {
            int dy = y + r;
            if (dy < Math.Max(0, ly1) || dy >= Math.Min(s.Height, ly2)) continue;
            for (int k = 0; k < img.Width; k++)
            {
                int dx = x + k;
                int at = r * img.Width + k;
                byte v = img.Pixels[at];
                bool covers = img.Mask != null ? img.Mask[at] != 0 : v != 0;
                if (!covers || dx < Math.Max(0, lx1) || dx >= Math.Min(s.Width, lx2)) continue;
                pix[dy * s.Width + dx] = v;
            }
        }
    }
}
