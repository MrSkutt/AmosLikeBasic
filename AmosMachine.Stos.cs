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
    public bool StosReady;
    public int StosResolution;              // 0 low (320 x 200, 16 colours), 1 medium (640 x 200, 4), 2 high (640 x 400, 2)
    public int PhysicNo, LogicNo, BackNo = 1;
    public int[] StosPalette = new int[256];
    public int ShiftSpeed, ShiftCount;      // shift: colours 1 – 15 go round, one step every ShiftSpeed frames

    public void TickShift()
    {
        if (!Stos || ShiftSpeed <= 0 || ++ShiftCount < ShiftSpeed) return;
        ShiftCount = 0;
        int last = StosPalette[15];
        Array.Copy(StosPalette, 1, StosPalette, 2, 14);
        StosPalette[1] = last;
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

    // The palette STOS starts with in low resolution (from the STOS compiler's runtime)
    public static readonly int[] StosDefaultPalette =
    [
        0x000, 0x777, 0x070, 0x000, 0x770, 0x420, 0x430, 0x450,
        0x555, 0x333, 0x733, 0x373, 0x773, 0x337, 0x737, 0x337,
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
