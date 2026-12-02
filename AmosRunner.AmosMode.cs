using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AmosLikeBasic;

// AMOS mode, part 2: the commands and functions that AmosDialect turns AMOS statements into,
// carried out on the screens of AmosMachine. See AmosDialect.cs and AmosMachine.cs.
public static partial class AmosRunner
{
    // A Data value that is not a plain number or string (Data X+1, A$): AMOS works it out when it is read
    private sealed record AmosDataExpression(string Text);

    // The AMOS screens of the program that runs now, or null when it is not an AMOS program
    internal static AmosMachine? Amos;
    internal static Func<string, bool>? AmosKeys;     // the keys, for AMAL's joystick

    // In AMOS whole numbers stay whole: 7 / 2 is 3, and a variable without # keeps no decimals.
    // AMOS has two kinds of number, and so has AMOS mode: whole numbers are doubles with no
    // decimals, decimal numbers (A#, 2.5, Sin) are floats, single precision as in AMOS. An
    // operation with a float in it gives a float; one with only whole numbers a whole number.
    internal static bool AmosIntegers => Amos != null;
    // C64 mode has AMOS mode's truth (-1) and bits, but its numbers all have decimals: 7 / 2 is 3.5
    internal static bool AmosWholeDivision => Amos is { C64: null, Zx: null };

    internal static object AmosStore(string name, object value)
    {
        if (Amos == null || value is string || name.EndsWith('$')) return value;
        // Spectrum mode: every variable holds any number
        if (Amos.Zx != null) return value is float fz ? (double)fz : value;
        // C64 mode: A% holds whole numbers (as INT gives them), every other variable any number
        if (Amos.C64 != null)
        {
            if (!name.Contains("__I")) return value is float f0 ? (double)f0 : value;
            double d0 = Math.Floor(Num(value));
            if (d0 < -32768 || d0 > 32767) throw new Exception("?ILLEGAL QUANTITY  ERROR");
            return d0;
        }
        if (name.Contains("__F")) return value is float ? value : (float)Num(value);
        return value is double d ? Math.Truncate(d) : value is float f ? Math.Truncate((double)f) : value;
    }

    private static object KeepKind(object like, double v) => like is float ? (float)v : v;

    private static bool IsWhole(double d) => d == Math.Floor(d);

    private static double AmosAngleIn(object o) => Amos?.Degrees == true ? Num(o) * Math.PI / 180 : Num(o);
    private static double AmosAngleOut(double r) => Amos?.Degrees == true ? r * 180 / Math.PI : r;
    private static double AmosTrue(bool b) => b ? -1 : 0;

    private static bool _amosBuiltinsAdded;

    private static void EnsureAmosBuiltins()
    {
        if (_amosBuiltinsAdded) return;
        _amosBuiltinsAdded = true;
        var fns = new Dictionary<string, NativeBuiltin>
        {
            ["AMOS_WRAP"] = new(3, 3, (a, _) =>
            {
                double v = Num(a[0]), lo = Num(a[1]), hi = Num(a[2]);
                return v > hi ? lo : v < lo ? hi : v;
            }),
            ["AMOS_RND"] = new(1, 1, (a, _) => Math.Floor(_rng.NextDouble() * (Math.Max(0, Num(a[0])) + 1))),
            ["AMOS_QSIN"] = new(2, 2, (a, _) => Math.Truncate(Num(a[1]) * Math.Sin(Num(a[0]) * Math.PI / 512))),
            ["AMOS_QCOS"] = new(2, 2, (a, _) => Math.Truncate(Num(a[1]) * Math.Cos(Num(a[0]) * Math.PI / 512))),
            ["AMOS_FLT"] = new(1, 1, (a, _) => Amos?.C64 != null || Amos?.Zx != null ? Num(a[0]) : (object)(float)Num(a[0])),
            ["AMOS_SIN"] = new(1, 1, (a, _) => (float)Math.Sin(AmosAngleIn(a[0]))),
            ["AMOS_COS"] = new(1, 1, (a, _) => (float)Math.Cos(AmosAngleIn(a[0]))),
            ["AMOS_TAN"] = new(1, 1, (a, _) => (float)Math.Tan(AmosAngleIn(a[0]))),
            ["AMOS_ATAN"] = new(1, 1, (a, _) => (float)AmosAngleOut(Math.Atan(Num(a[0])))),
            ["AMOS_ASIN"] = new(1, 1, (a, _) => (float)AmosAngleOut(Math.Asin(Num(a[0])))),
            ["AMOS_ACOS"] = new(1, 1, (a, _) => (float)AmosAngleOut(Math.Acos(Num(a[0])))),
            ["AMOS_SQR"] = new(1, 1, (a, _) => (float)Math.Sqrt(Num(a[0]))),
            ["AMOS_EXP"] = new(1, 1, (a, _) => (float)Math.Exp(Num(a[0]))),
            ["AMOS_LN"] = new(1, 1, (a, _) => (float)Math.Log(Num(a[0]))),
            ["AMOS_LOG"] = new(1, 1, (a, _) => (float)Math.Log10(Num(a[0]))),
            ["AMOS_ABS"] = new(1, 1, (a, _) => KeepKind(a[0], Math.Abs(Num(a[0])))),
            ["AMOS_MAX"] = new(2, 2, (a, _) => KeepKind(a[0] is float ? a[0] : a[1], Math.Max(Num(a[0]), Num(a[1])))),
            ["AMOS_MIN"] = new(2, 2, (a, _) => KeepKind(a[0] is float ? a[0] : a[1], Math.Min(Num(a[0]), Num(a[1])))),
            ["AMOS_STR$"] = new(1, 1, (a, _) => AmosNumber(a[0])),
            ["AMOS_HEX$"] = new(1, 2, (a, _) => "$" + ((long)Num(a[0])).ToString(a.Length > 1 ? "X" + Round(a[1]) : "X")),
            ["AMOS_BIN$"] = new(1, 2, (a, _) => "%" + Convert.ToString((long)Num(a[0]), 2).PadLeft(a.Length > 1 ? Round(a[1]) : 0, '0')),
            ["AMOS_FIX"] = new(1, 1, (a, _) => 0.0),
            ["AMOS_POINT"] = new(2, 2, (a, _) => (double)(Amos?.Current?.Point(Round(a[0]), Round(a[1])) ?? -1)),
            ["AMOS_JOY"] = new(1, 1, (a, c) =>
                (double)((c.IsKeyDown("Up") ? 1 : 0) | (c.IsKeyDown("Down") ? 2 : 0) | (c.IsKeyDown("Left") ? 4 : 0) |
                         (c.IsKeyDown("Right") ? 8 : 0) | (c.IsKeyDown("Space") ? 16 : 0))),
            ["AMOS_JLEFT"] = new(1, 1, (a, c) => AmosTrue(c.IsKeyDown("Left"))),
            ["AMOS_JRIGHT"] = new(1, 1, (a, c) => AmosTrue(c.IsKeyDown("Right"))),
            ["AMOS_JUP"] = new(1, 1, (a, c) => AmosTrue(c.IsKeyDown("Up"))),
            ["AMOS_JDOWN"] = new(1, 1, (a, c) => AmosTrue(c.IsKeyDown("Down"))),
            ["AMOS_FIRE"] = new(1, 1, (a, c) => AmosTrue(c.IsKeyDown("Space"))),
            ["AMOS_KEYSTATE"] = new(1, 1, (a, c) => AmosTrue(AmigaKey(Round(a[0])) is { } k && c.IsKeyDown(k))),
            ["AMOS_MOUSEKEY"] = new(1, 1, (_, _) => (double)GameMouse.Buttons),
            ["AMOS_XMOUSE"] = new(1, 1, (_, _) => (double)(Amos?.MouseX ?? 0)),
            ["AMOS_YMOUSE"] = new(1, 1, (_, _) => (double)(Amos?.MouseY ?? 0)),
            ["AMOS_SCANCODE"] = new(1, 1, (_, _) => 0.0),
            ["AMOS_TIMER"] = new(1, 1, (_, _) => (double)((Amos?.Frames ?? 0) - (Amos?.TimerBase ?? 0))),
            ["AMOS_UNSUP"] = new(0, 8, (_, _) => 0.0),
            ["AMOS_RAIN"] = new(2, 2, (a, _) =>
            {
                var rb = Amos!.Rainbows[Math.Clamp(Round(a[0]), 0, 3)];
                int i = Round(a[1]);
                return (double)((uint)i < (uint)rb.Table.Length ? ToRgb12(rb.Table[i]) : 0);
            }),
            // Btst(7, $BFE001): the CIA's port, where 0 in bit 7 is the joystick's fire button and in
            // bit 6 the left mouse button
            ["AMOS_BTST"] = new(2, 2, (a, c) =>
            {
                long v = (long)Num(a[1]);
                if (v == 0xBFE001) v = 0xFF & ~(c.IsKeyDown("Space") ? 0x80 : 0) & ~((GameMouse.Buttons & 1) != 0 ? 0x40 : 0);
                return AmosTrue(((v >> Round(a[0])) & 1) != 0);
            }),
            ["AMOS_PEEK"] = new(1, 1, (a, _) => (double)Amos!.ReadByte((long)Num(a[0]))),
            ["AMOS_DEEK"] = new(1, 1, (a, _) => { long p = (long)Num(a[0]); return (double)(Amos!.ReadByte(p) << 8 | Amos.ReadByte(p + 1)); }),
            ["AMOS_LEEK"] = new(1, 1, (a, _) =>
            {
                long p = (long)Num(a[0]);
                return (double)(int)((uint)Amos!.ReadByte(p) << 24 | (uint)Amos.ReadByte(p + 1) << 16 | (uint)Amos.ReadByte(p + 2) << 8 | (uint)Amos.ReadByte(p + 3));
            }),
            ["AMOS_LOGBASE"] = new(1, 1, (a, _) => (double)Amos!.Logbase(Round(a[0]))),
            ["AMOS_AMREG"] = new(1, 2, (a, _) => a.Length == 2
                ? (double)Amos!.Channel(Round(a[0])).R[Math.Clamp(Round(a[1]), 0, 9)]
                : Amos!.Amreg[Math.Clamp(Round(a[0]), 0, 25)]),
            ["AMOS_CHANAN"] = new(1, 1, (a, _) => AmosTrue(Amos!.Channels.TryGetValue(Round(a[0]), out var ch) && ch.On)),
            ["AMOS_MOUSECLICK"] = new(1, 1, (_, _) => (double)GameMouse.TakeClicks()),
            ["AMOS_START"] = new(1, 1, (a, _) => (double)Amos!.BankStart(Round(a[0]))),
            ["AMOS_LENGTH"] = new(1, 1, (a, _) => (double)Amos!.BankLength(Round(a[0]))),
            ["AMOS_XHARD"] = new(1, 2, (a, _) => (double)((a.Length == 2 ? Amos!.Screen(Round(a[0])) : Amos!.Current)?.DisplayX ?? 128) + Round(a[^1])),
            ["AMOS_YHARD"] = new(1, 2, (a, _) => (double)((a.Length == 2 ? Amos!.Screen(Round(a[0])) : Amos!.Current)?.DisplayY ?? 42) + Round(a[^1])),
            ["AMOS_XSCREEN"] = new(1, 2, (a, _) => (double)Round(a[^1]) - ((a.Length == 2 ? Amos!.Screen(Round(a[0])) : Amos!.Current)?.DisplayX ?? 128)),
            ["AMOS_YSCREEN"] = new(1, 2, (a, _) => (double)Round(a[^1]) - ((a.Length == 2 ? Amos!.Screen(Round(a[0])) : Amos!.Current)?.DisplayY ?? 42)),
            ["AMOS_XBOB"] = new(1, 1, (a, _) => Amos!.Bobs.TryGetValue(Round(a[0]), out var b) ? b.Bob.X : 0.0),
            ["AMOS_YBOB"] = new(1, 1, (a, _) => Amos!.Bobs.TryGetValue(Round(a[0]), out var b) ? b.Bob.Y : 0.0),
            ["AMOS_XSPRITE"] = new(1, 1, (a, _) => Amos!.Sprites.TryGetValue(Round(a[0]), out var s) ? s.X : 0.0),
            ["AMOS_YSPRITE"] = new(1, 1, (a, _) => Amos!.Sprites.TryGetValue(Round(a[0]), out var s) ? s.Y : 0.0),
            ["AMOS_SCREENW"] = new(1, 1, (_, _) => (double)(Amos?.Current?.Width ?? 320)),
            ["AMOS_SCREENH"] = new(1, 1, (_, _) => (double)(Amos?.Current?.Height ?? 256)),
            ["AMOS_AT"] = new(2, 2, (a, _) => $"\u001B{Round(a[0])},{Round(a[1])};"),
        };
        foreach (var (name, fn) in fns)
        {
            NativeBuiltins[name] = fn;
            BuiltinFunctions.Add(name);
        }
    }

    // A file name from an AMOS program. Amiga names can start with a disk or device ("df0:gfx/pic.iff",
    // "MyDisk:music/song.mod"), and the Amiga does not care about capitals; the name is looked for in
    // the program's folder and from the root of the disk it came from (see AdfDisk.Extract)
    internal static string AmosPath(string file)
    {
        // An ST path ("\\screens\\title.neo", "A:\\x.pi1") starts at the top of the disk
        var f = file.Replace('\\', '/').Trim();
        if (file.TrimStart().StartsWith('\\')) f = f.TrimStart('/');
        int colon = f.IndexOf(':');
        bool device = colon > 1 || (colon == 1 && !OperatingSystem.IsWindows());
        if (device) f = f[(colon + 1)..].TrimStart('/');
        var folder = ResourceLoader.ProjectFolder;
        var root = folder == null ? null : DiskRoot(folder);
        if (device && root != null && FindIgnoringCase(root, f) is { } onDisk) return onDisk;
        if (folder != null && FindIgnoringCase(folder, f) is { } here) return here;
        if (root != null && FindIgnoringCase(root, f) is { } fromRoot) return fromRoot;
        return ResourceLoader.GetPath(f);
    }

    private static string? DiskRoot(string folder)
    {
        for (var d = new DirectoryInfo(folder); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, AdfDisk.DiskMarker))) return d.FullName;
        return null;
    }

    private static string? FindIgnoringCase(string dir, string relative)
    {
        var exact = Path.Combine(dir, relative.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(exact)) return exact;
        string current = dir;
        var parts = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] == "..") { current = Path.GetDirectoryName(current) ?? current; continue; }
            bool last = i == parts.Length - 1;
            var match = (last ? Directory.EnumerateFiles(current) : Directory.EnumerateDirectories(current))
                .FirstOrDefault(p => string.Equals(Path.GetFileName(p), parts[i], StringComparison.OrdinalIgnoreCase));
            if (match == null) return null;
            current = match;
        }
        return File.Exists(current) ? current : null;
    }

    private static int ToRgb12(int rgb) => ((rgb >> 20) & 15) << 8 | ((rgb >> 12) & 15) << 4 | ((rgb >> 4) & 15);

    // Numbers as AMOS prints them: a space in front of positive ones, where the minus would be
    private static string AmosNumber(object v) =>
        v is string s ? s : (Num(v) >= 0 ? " " : "") + ValueToString(v);

    private static string? AmigaKey(int code) => code switch
    {
        0x4C => "Up", 0x4D => "Down", 0x4F => "Left", 0x4E => "Right", 0x40 => "Space",
        0x44 => "Return", 0x45 => "Escape", 0x41 => "Back", 0x42 => "Tab",
        >= 0x50 and <= 0x59 => "F" + (code - 0x4F),
        >= 0x01 and <= 0x0A => ((code % 10)).ToString(CultureInfo.InvariantCulture),
        0x10 => "Q", 0x11 => "W", 0x12 => "E", 0x13 => "R", 0x14 => "T", 0x15 => "Y", 0x16 => "U", 0x17 => "I",
        0x18 => "O", 0x19 => "P", 0x20 => "A", 0x21 => "S", 0x22 => "D", 0x23 => "F", 0x24 => "G", 0x25 => "H",
        0x26 => "J", 0x27 => "K", 0x28 => "L", 0x31 => "Z", 0x32 => "X", 0x33 => "C", 0x34 => "V", 0x35 => "B",
        0x36 => "N", 0x37 => "M",
        _ => null,
    };

    // ── The screens into the layers, at each Wait Vbl ────────────────────
    internal static void AmosPresent(AmosGraphics graphics)
    {
        var amos = Amos;
        if (amos == null) return;
        amos.Frames++;
        amos.TickFades();
        amos.TickShift();
        amos.Joystick = AmosKeys == null ? 0 :
            (AmosKeys("Up") ? 1 : 0) | (AmosKeys("Down") ? 2 : 0) | (AmosKeys("Left") ? 4 : 0) |
            (AmosKeys("Right") ? 8 : 0) | (AmosKeys("Space") ? 16 : 0);
        amos.TickAmal();
        amos.TickStosSprites();
        StosLinesSinceFrame = 0;
        if (amos.C64 != null) C64Present(amos, amos.C64);
        if (amos.Zx != null) ZxPresent(amos, amos.Zx);
        if (amos.Order.Count == 0) return;
        // The game is as big as the screens shown: exactly so at the first frame, and it only grows after
        var (lw, lh) = amos.Layout(exact: amos.Frames <= 1);
        if (lw != amos.GameWidth || lh != amos.GameHeight)
        {
            amos.GameWidth = lw; amos.GameHeight = lh;
            graphics.Screen(lw, lh);
        }
        int layers;
        lock (graphics.LockObject) layers = graphics.ActiveFrame.Count;
        amos.Render(layers, graphics.AmosWriteLayer);
    }

    private static async Task AmosFrameAsync(AmosGraphics graphics, Action onGraphicsChanged, CancellationToken token)
    {
        AmosPresent(graphics);
        graphics.EndFrame();
        graphics.PresentFrame();
        onGraphicsChanged();
        await DisplayClock.WaitFrameAsync(token);
        graphics.BeginFrame();
    }

    // ── AMOS <COMMAND> arguments ──────────────────────────────────────────
    private static async Task RunAmosCommandAsync(string text, int ln, Dictionary<string, object> vars,
        Func<string> getInkey, Func<string, bool> isKeyDown, AmosGraphics graphics, Action onGraphicsChanged,
        AudioEngine? audioEngine, CancellationToken token)
    {
        var amos = Amos ?? throw new Exception("AMOS commands only work in AMOS mode");
        text = text.Trim();
        int sp = text.IndexOf(' ');
        string key = (sp < 0 ? text : text[..sp]).ToUpperInvariant();
        string rest = sp < 0 ? "" : text[(sp + 1)..].Trim();

        var parts = rest.Length == 0 ? new List<string>() : AmosDialect.SplitTopLevel(rest, ',');
        object? Val(int i) => i < parts.Count && parts[i].Trim().Length > 0
            ? EvalValue(parts[i].Trim(), vars, ln, getInkey, isKeyDown, graphics) : null;
        int? N(int i) => Val(i) is { } v ? (int)Math.Truncate(Num(v)) : null;
        int I(int i, int def = 0) => N(i) ?? def;
        string S(int i) => Val(i) is { } v ? ValueToString(v) : "";
        int Count = parts.Count;

        AmosScreen Cur()
        {
            // In STOS mode programs draw on the logical screen
            if (amos.Stos) return StosLogic(amos, graphics);
            if (amos.Current != null) return amos.Current;
            // A program that draws before Screen Open gets the default screen, as in AMOS
            var s = amos.Open(0, 320, 200, 16, false);
            SetResolution(amos, s, graphics);
            return s;
        }

        if (key.StartsWith("C64", StringComparison.Ordinal) && amos.C64 != null)
        {
            await RunC64CommandAsync(amos.C64, key, parts, Val, graphics, onGraphicsChanged, token);
            return;
        }
        if (key.StartsWith("ZX", StringComparison.Ordinal) && amos.Zx != null)
        {
            await RunZxCommandAsync(amos.Zx, key, parts, Val, graphics, onGraphicsChanged, token, vars);
            return;
        }
        if (key.StartsWith("STOS", StringComparison.Ordinal))
        {
            await RunStosCommandAsync(amos, key, rest, parts, Val, e => EvalValue(e, vars, ln, getInkey, isKeyDown, graphics),
                graphics, onGraphicsChanged, audioEngine, token);
            return;
        }

        switch (key)
        {
            case "SCREENOPEN":
            {
                int n = I(0), w = I(1, 320), h = I(2, 200), colours = I(3, 16), mode = I(4);
                var s = amos.Open(n, w, h, colours, (mode & 0x8000) != 0);
                SetResolution(amos, s, graphics);
                break;
            }
            case "SCREENCLOSE": amos.Close(I(0, amos.Current?.Number ?? 0)); break;
            case "SCREEN": amos.Current = amos.Screen(I(0)); break;
            case "SCREENDISPLAY":
            {
                var s = amos.Screen(I(0));
                s.DisplayX = N(1) ?? s.DisplayX; s.DisplayY = N(2) ?? s.DisplayY;
                s.DisplayW = N(3) ?? s.DisplayW; s.DisplayH = N(4) ?? s.DisplayH;
                break;
            }
            case "SCREENOFFSET":
            {
                var s = amos.Screen(I(0));
                s.OffsetX = N(1) ?? s.OffsetX; s.OffsetY = N(2) ?? s.OffsetY;
                break;
            }
            case "SCREENHIDE": (Count > 0 ? amos.Screen(I(0)) : Cur()).Visible = false; break;
            case "SCREENSHOW": (Count > 0 ? amos.Screen(I(0)) : Cur()).Visible = true; break;
            case "SCREENCOPY":
            {
                if (Count == 2) { var a = amos.Screen(I(0)); amos.Screen(I(1)).CopyFrom(a, 0, 0, a.Width, a.Height, 0, 0); }
                else
                {
                    var a = amos.Screen(I(0));
                    amos.Screen(I(5)).CopyFrom(a, I(1), I(2), I(3), I(4), I(6), I(7));
                }
                break;
            }
            case "LOADIFF":
            {
                // Load Iff "file", n opens screen n in the size of the picture; without a number the
                // picture goes into the current screen, which keeps its size
                var iff = IffImage.Load(AmosPath(S(0)));
                AmosScreen s;
                if (N(1) is { } n || amos.Current == null)
                {
                    int sn = N(1) ?? 0;
                    s = amos.Open(sn, iff.Width, iff.Height, 1 << iff.Planes, iff.Width >= 640);
                    SetResolution(amos, s, graphics);
                }
                else s = amos.Current;
                s.LoadIff(iff);
                break;
            }
            case "GETBOB":
            case "GETIMAGE":
            {
                int o = Count >= 6 ? 1 : 0;
                var s = o == 1 ? amos.Screen(I(0)) : Cur();
                amos.Images[I(o)] = s.Grab(I(o + 1), I(o + 2), I(o + 3), I(o + 4));
                Array.Copy(s.Palette, amos.SpritePalette, 32);
                break;
            }
            case "PASTEBOB":
            case "PASTEIMAGE":
                if (amos.Images.TryGetValue(I(2), out var pimg)) Cur().Paste(pimg, I(0), I(1), transparent0: true);
                break;
            case "BOB":
            {
                int n = I(0);
                if (!amos.Bobs.TryGetValue(n, out var b)) b = (Cur().Number, new AmosObject());
                b.Bob.X = N(1) ?? b.Bob.X; b.Bob.Y = N(2) ?? b.Bob.Y; b.Bob.Image = N(3) ?? b.Bob.Image;
                b.Bob.On = true;
                amos.Bobs[n] = (Cur().Number, b.Bob);
                break;
            }
            case "BOBOFF":
                if (Count == 0) amos.Bobs.Clear(); else amos.Bobs.Remove(I(0));
                break;
            case "HOTSPOT":
            {
                if (!amos.Images.TryGetValue(I(0), out var img)) break;
                if (Count >= 3) { img.HotX = I(1); img.HotY = I(2); }
                else { int p = I(1); img.HotX = (p >> 4) * img.Width / 2; img.HotY = (p & 15) * img.Height / 2; }
                break;
            }
            case "SPRITE":
            {
                int n = I(0);
                if (!amos.Sprites.TryGetValue(n, out var s)) amos.Sprites[n] = s = new AmosObject();
                s.X = N(1) ?? s.X; s.Y = N(2) ?? s.Y; s.Image = N(3) ?? s.Image; s.On = true;
                break;
            }
            case "SPRITEOFF":
                if (Count == 0) amos.Sprites.Clear(); else amos.Sprites.Remove(I(0));
                break;
            case "SETRAINBOW":
            {
                var rb = amos.Rainbows[Math.Clamp(I(0), 0, 3)];
                rb.Colour = I(1);
                int len = Math.Max(1, I(2, 1));
                var r = RainbowChannel(S(3), len); var g = RainbowChannel(S(4), len); var b = RainbowChannel(S(5), len);
                rb.Table = new int[len];
                for (int i = 0; i < len; i++) rb.Table[i] = AmosScreen.Rgb12(r[i] << 8 | g[i] << 4 | b[i]);
                break;
            }
            case "RAINBOW":
            {
                var rb = amos.Rainbows[Math.Clamp(I(0), 0, 3)];
                rb.Base = I(1); rb.Y = I(2); rb.H = I(3); rb.On = rb.H > 0;
                break;
            }
            case "RAINBOWDEL":
                if (Count == 0) foreach (var rb in amos.Rainbows) rb.On = false;
                else amos.Rainbows[Math.Clamp(I(0), 0, 3)].On = false;
                break;
            case "RAIN":
            {
                var rb = amos.Rainbows[Math.Clamp(I(0), 0, 3)];
                int i = I(1);
                if ((uint)i < (uint)rb.Table.Length) rb.Table[i] = AmosScreen.Rgb12(I(2));
                break;
            }
            case "BLITTERCLEAR":
            {
                var s = amos.Screen(I(0));
                if (Count >= 6) s.BlitterClear(I(1), I(2), I(3), I(4), I(5));
                else s.BlitterClear(I(1), 0, 0, s.Width, s.Height);
                break;
            }
            case "BLITTERFILL":
            {
                var s = amos.Screen(I(0));
                if (Count >= 6) s.BlitterFill(I(1), I(2), I(3), I(4), I(5));
                else s.BlitterFill(I(1), 0, 0, s.Width, s.Height);
                break;
            }
            case "TURBODRAW":
            {
                var s = Cur();
                int c = N(4) ?? s.Ink;
                if (N(5) is { } planes)
                {
                    if (planes < 0) s.FillLine(I(0), I(1), I(2), I(3), c & -planes);
                    else s.PlaneLine(I(0), I(1), I(2), I(3), c, planes);
                }
                else s.Line(I(0), I(1), I(2), I(3), c);
                break;
            }
            case "TURBOPLOT": { var s = Cur(); s.Plot(I(0), I(1), N(2) ?? s.Ink); break; }
            case "DRAW": { var s = Cur(); s.Line(I(0), I(1), I(2), I(3), s.Ink); break; }
            case "DRAWTO": { var s = Cur(); s.Line(s.GrX, s.GrY, I(0), I(1), s.Ink); break; }
            case "BOX": { var s = Cur(); s.Box(I(0), I(1), I(2), I(3), s.Ink); break; }
            case "BAR": { var s = Cur(); s.Bar(I(0), I(1), I(2), I(3), s.Ink); break; }
            case "CIRCLE": { var s = Cur(); s.Ellipse(I(0), I(1), I(2), I(2), s.Ink, false); break; }
            case "ELLIPSE": { var s = Cur(); s.Ellipse(I(0), I(1), I(2), I(3), s.Ink, false); break; }
            case "POLYGON":
            case "POLYLINE":
            {
                var s = Cur();
                var pts = new List<(int, int)>();
                for (int i = 0; i + 1 < Count; i += 2) pts.Add((I(i), I(i + 1)));
                if (key == "POLYGON") s.Polygon(pts, s.Ink);
                else for (int i = 0; i + 1 < pts.Count; i++) s.Line(pts[i].Item1, pts[i].Item2, pts[i + 1].Item1, pts[i + 1].Item2, s.Ink);
                break;
            }
            case "PLOT":
            {
                var s = Cur();
                if (N(2) is { } c) s.Ink = c;
                int x = N(0) ?? s.GrX, y = N(1) ?? s.GrY;
                s.Plot(x, y, s.Ink);
                s.GrX = x; s.GrY = y;
                break;
            }
            case "TEXT": Cur().Text(I(0), I(1), S(2)); break;
            case "LOCATE":
            {
                var s = Cur();
                s.CursorX = Math.Clamp(N(0) ?? s.CursorX, 0, s.TextCols - 1);
                s.CursorY = Math.Clamp(N(1) ?? s.CursorY, 0, s.TextRows - 1);
                break;
            }
            case "HOME": Cur().CursorX = 0; Cur().CursorY = 0; break;
            case "CLINE":
            {
                var s = Cur();
                s.ClsArea(s.TextPaper, 0, s.CursorY * 8, s.Width, s.CursorY * 8 + 8);
                break;
            }
            case "CENTRE":
            {
                var s = Cur();
                var t = ValueToString(EvalValue(rest, vars, ln, getInkey, isKeyDown, graphics));
                s.CursorX = Math.Max(0, (s.TextCols - t.Length) / 2);
                s.Print(t, newLine: false);
                break;
            }
            case "PRINT":
            {
                var s = Cur();
                var sb = new StringBuilder();
                char last = '\0';
                foreach (var (expr, sep) in SplitPrintItems(rest))
                {
                    if (expr.Length > 0) sb.Append(AmosNumber(EvalValue(expr, vars, ln, getInkey, isKeyDown, graphics)));
                    if (sep == ',') sb.Append(' ', 10 - (s.CursorX + sb.Length) % 10);
                    last = sep;
                }
                // At(x, y) inside the text moves the cursor
                var str = sb.ToString();
                int pos = 0;
                foreach (Match m in Regex.Matches(str, "\u001B(-?\\d+),(-?\\d+);"))
                {
                    s.Print(str[pos..m.Index], newLine: false);
                    s.CursorX = Math.Clamp(int.Parse(m.Groups[1].Value), 0, s.TextCols - 1);
                    s.CursorY = Math.Clamp(int.Parse(m.Groups[2].Value), 0, s.TextRows - 1);
                    pos = m.Index + m.Length;
                }
                s.Print(str[pos..], newLine: last is not (';' or ','));
                break;
            }
            case "CLS":
            {
                var s = Cur();
                int c = N(0) ?? s.Paper;
                if (Count >= 5) s.ClsArea(c, I(1), I(2), I(3), I(4));
                else { s.Cls(c); s.CursorX = 0; s.CursorY = 0; }
                break;
            }
            case "PEN": Cur().Pen = I(0); break;
            case "PAPER": { var s = Cur(); s.Paper = I(0); s.TextPaper = I(0); break; }
            case "INK":
            {
                var s = Cur();
                s.Ink = N(0) ?? s.Ink; s.Paper = N(1) ?? s.Paper; s.Outline = N(2) ?? s.Outline;
                break;
            }
            case "COLOUR": Cur().Palette[I(0) & 255] = AmosScreen.Rgb12(I(1)); break;
            case "PALETTE":
            {
                var s = Cur();
                for (int i = 0; i < Count && i < 256; i++)
                    if (N(i) is { } v) s.Palette[i] = AmosScreen.Rgb12(v);
                break;
            }
            case "DEFAULTPALETTE": break;
            case "DEGREE": amos.Degrees = true; break;
            case "RADIAN": amos.Degrees = false; break;
            case "RANDOMIZE": break;
            case "TIMER": amos.TimerBase = amos.Frames - I(0); break;
            case "DUALPLAYFIELD":
            {
                var front = amos.Screen(I(0)); var back = amos.Screen(I(1));
                back.PaletteFrom = front;
                amos.Order.Remove(back.Number);
                amos.Order.Insert(Math.Max(0, amos.Order.IndexOf(front.Number)), back.Number);
                break;
            }
            case "FPASTEBOB":
                if (amos.Images.TryGetValue(I(2), out var fimg)) Cur().Paste(fimg, I(0), I(1), transparent0: true);
                break;
            case "WAIT":
            {
                // Wait n waits n fiftieths of a second
                int frames = Math.Max(1, (int)Math.Round(I(0) * 60 / 50.0));
                for (int f = 0; f < frames; f++) await AmosFrameAsync(graphics, onGraphicsChanged, token);
                break;
            }
            case "WAITKEY":
                getInkey();
                while (getInkey().Length == 0) await AmosFrameAsync(graphics, onGraphicsChanged, token);
                break;
            case "TRACKLOAD":
                amos.Music[I(1)] = S(0);
                break;
            case "TRACKPLAY":
            case "PTPLAY":
            case "MUSIC":
            {
                int bank = N(0) ?? amos.Music.Keys.Concat(amos.Banks.Where(b => b.Value.Type == "Tracker").Select(b => b.Key)).DefaultIfEmpty(0).First();
                if (amos.Music.TryGetValue(bank, out var file)) PlayMusic(AmosPath(file), audioEngine);
                else if (amos.Banks.TryGetValue(bank, out var tb) && tb.Type == "Tracker")
                {
                    // A module kept in a bank is played from a file of its own
                    var tmp = Path.Combine(Path.GetTempPath(), $"amos-bank-{bank}-{tb.Data.Length}.mod");
                    if (!File.Exists(tmp)) File.WriteAllBytes(tmp, tb.Data);
                    PlayMusic(tmp, audioEngine);
                }
                break;
            }
            case "TRACKSTOP":
            case "PTSTOP":
            case "MUSICSTOP":
                StopMusic(audioEngine);
                break;
            case "LOAD":
            {
                string file = S(0);
                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (ext is ".mod" or ".xm" or ".med") { amos.Music[N(1) ?? 3] = file; break; }
                var banks = AmosBanks.Read(File.ReadAllBytes(AmosPath(file)));
                foreach (var b in banks) AmosAddBank(amos, b, banks.Count == 1 ? N(1) : null);
                break;
            }
            case "GETSPRITEPALETTE":
            case "GETICONPALETTE":
            {
                var s = Cur();
                var pal = key == "GETSPRITEPALETTE" ? amos.SpritePalette : amos.IconPalette;
                int mask = N(0) ?? -1;
                for (int i = 0; i < 32; i++) if ((mask & (1 << i)) != 0) s.Palette[i] = pal[i];
                break;
            }
            case "GETICON":
            {
                int o = Count >= 6 ? 1 : 0;
                var s = o == 1 ? amos.Screen(I(0)) : Cur();
                amos.Icons[I(o)] = s.Grab(I(o + 1), I(o + 2), I(o + 3), I(o + 4));
                Array.Copy(s.Palette, amos.IconPalette, 32);
                break;
            }
            case "PASTEICON":
            case "FPASTEICON":
                if (amos.Icons.TryGetValue(I(2), out var icon)) Cur().Paste(icon, I(0), I(1), transparent0: false);
                break;
            case "UNPACK":
            {
                // Unpack bank To screen: a picture packed with Pack goes into a new screen
                if (!amos.Banks.TryGetValue(I(0), out var bank) || AmosBanks.UnpackPicture(bank.Data) is not { } pic)
                    throw new Exception($"Bank {I(0)} is not a packed picture");
                var s = amos.Open(N(1) ?? 0, pic.Width, pic.Height, 1 << pic.Planes, pic.Width >= 640);
                SetResolution(amos, s, graphics);
                Array.Copy(pic.Pixels, s.Pixels, Math.Min(s.Pixels.Length, pic.Pixels.Length));
                if (pic.Palette != null) Array.Copy(pic.Palette, s.Palette, 32);
                break;
            }
            case "FADE":
            {
                var s = Cur();
                s.FadeSpeed = Math.Max(1, I(0, 1));
                s.FadeCount = 0;
                var target = new int[Math.Max(32, Count - 1)];
                if (Count <= 1) Array.Fill(target, 0);
                else
                {
                    Array.Fill(target, -1);
                    for (int i = 1; i < Count; i++) if (N(i) is { } v) target[i - 1] = AmosScreen.Rgb12(v);
                }
                s.FadeTarget = target;
                break;
            }
            case "FADETO":
            {
                var s = Cur();
                s.FadeSpeed = Math.Max(1, I(0, 1));
                s.FadeCount = 0;
                // Fade n To -1 fades to the sprite palette, To -2 to the icon palette, To s to screen s's
                int to = I(1);
                var from = to == -1 ? amos.SpritePalette : to == -2 ? amos.IconPalette : amos.Screen(to).Palette;
                s.FadeTarget = (int[])from.Clone();
                break;
            }
            case "SORT":
            {
                var name = rest.Split('(')[0].Trim();
                if (!vars.TryGetValue(name, out var arr) || arr is not IAmosArray a)
                    throw new Exception($"Sort needs an array, not {rest}");
                var values = Enumerable.Range(0, a.Length).Select(i => a.Get(i)).ToList();
                values.Sort((x, y) => x is string || y is string
                    ? string.CompareOrdinal(ValueToString(x), ValueToString(y))
                    : Num(x).CompareTo(Num(y)));
                for (int i = 0; i < values.Count; i++) a.Set(values[i], i);
                break;
            }
            case "RESERVEASWORK":
            case "RESERVEASCHIPWORK":
            case "RESERVEASDATA":
            case "RESERVEASCHIPDATA":
                amos.Reserve(I(0), I(1));
                break;
            case "ERASE": amos.Memory.TryRemove(I(0), out _); break;
            case "POKE":
            case "DOKE":
            case "LOKE":
            {
                long address = (long)Num(Val(0)!), value = (long)Num(Val(1)!);
                int size = key == "POKE" ? 1 : key == "DOKE" ? 2 : 4;
                if (!amos.HardwareWrite(address, value, size)) amos.Poke(address, value, size);
                break;
            }
            case "COPPEROFF": amos.AmosCopper = false; break;
            case "COPPERON": amos.AmosCopper = true; amos.Cop1Lc = 0; amos.UserCopper = null; break;
            case "COPRESET": amos.CopReset(); break;
            case "COPMOVE": amos.CopMove(I(0), I(1)); break;
            case "COPMOVEL":
            {
                long v = (long)Num(Val(1)!);
                amos.CopMove(I(0), (int)(v >> 16)); amos.CopMove(I(0) + 2, (int)(v & 0xFFFF));
                break;
            }
            case "COPWAIT": amos.CopWait(I(0), I(1)); break;
            case "COPSWAP": amos.CopSwap(); break;
            case "CHANNEL":
            {
                // Channel n To Bob m / Sprite m / Screen Display s / Screen Offset s / Rainbow r
                var ch = amos.Channel(I(0));
                var what = Count > 1 ? parts[1].Trim() : "";
                var m = Regex.Match(what, @"^(Bob|Sprite|Screen\s+Display|Screen\s+Offset|Rainbow|Screen\s+Size)\s*(.*)$", RegexOptions.IgnoreCase);
                if (!m.Success) throw new Exception($"Channel {I(0)} To {what}: AMOS mode can move bobs, sprites, screens and rainbows");
                ch.Kind = Regex.Replace(m.Groups[1].Value, @"\s+", " ");
                ch.Kind = char.ToUpperInvariant(ch.Kind[0]) + ch.Kind[1..].ToLowerInvariant().Replace(" d", " D").Replace(" o", " O").Replace(" s", " S");
                ch.Target = m.Groups[2].Value.Trim().Length > 0 ? (int)Num(EvalValue(m.Groups[2].Value, vars, ln, getInkey, isKeyDown, graphics)) : I(0);
                break;
            }
            case "AMAL":
            {
                var ch = amos.Channel(I(0));
                ch.SetProgram(S(1));
                break;
            }
            case "AMALON":
                if (Count == 0) foreach (var c in amos.Channels.Values) c.On = true;
                else amos.Channel(I(0)).On = true;
                amos.AmalFrozen = false;
                break;
            case "AMALOFF":
                if (Count == 0) foreach (var c in amos.Channels.Values) c.On = false;
                else amos.Channel(I(0)).On = false;
                break;
            case "AMALFREEZE": amos.AmalFrozen = true; break;
            case "AMREG":
                if (Count >= 3) amos.Channel(I(0)).R[Math.Clamp(I(1), 0, 9)] = I(2);
                else amos.Amreg[Math.Clamp(I(0), 0, 25)] = I(1);
                break;
            case "PTVOLUME":
            case "TRACKLOOPON":
            case "TRACKLOOPOFF":
                break;
            default:
                throw new Exception($"AMOS mode does not know {key} yet");
        }
    }

    // A bank from a file: sprites become the images of Bob and Sprite, icons those of Paste Icon
    private static void AmosAddBank(AmosMachine amos, AmosBank b, int? number)
    {
        int n = number ?? b.Number;
        amos.Banks[n] = b;
        if (b.Type is "Sprites" or "Icons")
        {
            var images = b.Type == "Sprites" ? amos.Images : amos.Icons;
            for (int i = 0; i < b.Images.Count; i++)
            {
                var src = b.Images[i];
                var img = new AmosImage(src.Width, src.Height) { HotX = src.HotX, HotY = src.HotY };
                Array.Copy(src.Pixels, img.Pixels, src.Pixels.Length);
                images[i + 1] = img;
            }
            Array.Copy(b.Palette, b.Type == "Sprites" ? amos.SpritePalette : amos.IconPalette, 32);
        }
    }

    private static void SetResolution(AmosMachine amos, AmosScreen s, AmosGraphics graphics)
    {
        if (amos.ResolutionSet) return;
        amos.ResolutionSet = true;
        amos.GameWidth = s.DisplayW;
        amos.GameHeight = s.DisplayH;
        graphics.Screen(s.DisplayW, s.DisplayH);
    }

    // A Set Rainbow channel: "(lines, step, count)(...)" – every 'lines' lines the value goes up by
    // 'step', 'count' times, and so on with the next group; an empty string leaves it at 0
    private static int[] RainbowChannel(string spec, int len)
    {
        var v = new int[len];
        int pos = 0, value = 0;
        foreach (Match m in Regex.Matches(spec, @"\(\s*(-?\d+)\s*,\s*(-?\d+)\s*,\s*(\d+)\s*\)"))
        {
            int lines = Math.Max(1, int.Parse(m.Groups[1].Value)), step = int.Parse(m.Groups[2].Value), count = int.Parse(m.Groups[3].Value);
            for (int c = 0; c < count && pos < len; c++)
            {
                for (int l = 0; l < lines && pos < len; l++) v[pos++] = value & 15;
                value += step;
            }
        }
        return v;
    }
}
