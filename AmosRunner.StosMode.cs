using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AmosLikeBasic;

// STOS mode: the commands StosDialect makes ("Stos Screen Copy", "Stos Palette", ...), carried out on
// the screens of AmosMachine as the Atari ST has them. See StosDialect.cs and AmosMachine.Stos.cs.
public static partial class AmosRunner
{
    internal static StosSound? StosSounds;
    // The registers call starts machine code with (dreg 0 – 7, areg 0 – 6), and gets back from it
    internal static readonly long[] StosDregs = new long[8], StosAregs = new long[7];
    private static List<string>? _stosDir;
    private static int _stosDirAt;

    // STOS moved its sprites in the frame's interrupt, so a program could wait for them in a loop
    // without wait vbl. STOS mode lets a frame go by after as many STOS lines as an ST ran in one,
    // which also keeps games without wait vbl at the speed they had. 25 is an estimate: STOS on an
    // 8 MHz ST ran a game loop of some 17 lines about one and a half times a frame.
    internal static int StosLinesSinceFrame;
    internal static int StosLinesPerFrame = 25;

    private static bool _stosBuiltinsAdded;

    private static void EnsureStosBuiltins()
    {
        if (_stosBuiltinsAdded) return;
        _stosBuiltinsAdded = true;
        var fns = new Dictionary<string, NativeBuiltin>
        {
            ["STOS_PHYSIC"] = new(1, 1, (_, _) => (double)AmosMachine.StosAddress(Amos!.PhysicNo)),
            ["STOS_LOGIC"] = new(1, 1, (_, _) => (double)AmosMachine.StosAddress(Amos!.LogicNo)),
            ["STOS_BACK"] = new(1, 1, (_, _) => (double)AmosMachine.StosAddress(Amos!.BackNo)),
            ["STOS_MODE"] = new(1, 1, (_, _) => (double)Amos!.StosResolution),
            ["STOS_XMOUSE"] = new(1, 1, (_, _) => (double)StosMouse(Amos!).X),
            ["STOS_YMOUSE"] = new(1, 1, (_, _) => (double)StosMouse(Amos!).Y),
            ["STOS_XCURS"] = new(1, 1, (_, _) => (double)(Amos!.Current?.CursorX ?? 0)),
            ["STOS_YCURS"] = new(1, 1, (_, _) => (double)(Amos!.Current?.CursorY ?? 0)),
            ["STOS_START"] = new(1, 1, (a, _) =>
            {
                int n = Round(a[0]);
                return Amos!.Screens.ContainsKey(AmosMachine.ScreenBankBase + n)
                    ? AmosMachine.StosAddress(AmosMachine.ScreenBankBase + n)
                    : (double)Amos.BankStart(n);
            }),
            ["STOS_LENGTH"] = new(1, 1, (a, _) =>
            {
                int n = Round(a[0]);
                return Amos!.Screens.ContainsKey(AmosMachine.ScreenBankBase + n) ? 32768.0 : Amos.BankLength(n);
            }),
            // zone(n): the zone sprite n is in (0: the mouse); 0 when it is in none
            ["STOS_ZONE"] = new(1, 1, (a, _) =>
            {
                var amos = Amos!;
                int n = Round(a[0]);
                int x, y;
                if (n == 0) (x, y) = StosMouse(amos);
                else if (amos.Sprites.TryGetValue(n, out var s)) { x = s.X; y = s.Y; }
                else return 0.0;
                foreach (var (z, r) in amos.Zones.OrderBy(k => k.Key))
                    if (x >= r.X1 && x <= r.X2 && y >= r.Y1 && y <= r.Y2) return (double)z;
                return 0.0;
            }),
            // collide(n, w, h): the sprites whose hot spots are within w and h of sprite n's, as bits
            ["STOS_COLLIDE"] = new(1, 3, (a, _) =>
            {
                var amos = Amos!;
                int n = Round(a[0]);
                int w = a.Length > 1 ? Round(a[1]) : 16, h = a.Length > 2 ? Round(a[2]) : 16;
                if (!amos.Sprites.TryGetValue(n, out var me) || !me.On) return 0.0;
                long bits = 0;
                foreach (var (k, s) in amos.Sprites)
                    if (k != n && s.On && k < 31 && Math.Abs(s.X - me.X) < w && Math.Abs(s.Y - me.Y) < h)
                        bits |= 1L << k;
                return (double)bits;
            }),
            // detect(n): the colour of the screen under sprite n's hot spot
            ["STOS_DETECT"] = new(1, 1, (a, _) =>
                Amos!.Sprites.TryGetValue(Round(a[0]), out var s) && StosPhysic(Amos) is { } ph ? Math.Max(0, ph.Point(s.X, s.Y)) : 0.0),
            // hunt(from to end, a$): where the text is in memory, or 0
            ["STOS_HUNT"] = new(3, 3, (a, _) =>
            {
                var amos = Amos!;
                long from = (long)Num(a[0]), to = (long)Num(a[1]);
                var text = ValueToString(a[2]);
                if (text.Length == 0) return 0.0;
                for (long p = from; p + text.Length <= to && p - from < 4 << 20; p++)
                {
                    int i = 0;
                    while (i < text.Length && amos.ReadByte(p + i) == (byte)text[i]) i++;
                    if (i == text.Length) return (double)p;
                }
                return 0.0;
            }),
            // movon(n): 1 while sprite n moves (programs test it with = 0 and with > 0)
            // dir first$("*.zol", attr): the first file that matches, or ""; dir next$ the next
            ["STOS_DIRFIRST$"] = new(1, 2, (a, _) =>
            {
                var pattern = ValueToString(a[0]).Replace('\\', '/');
                if (pattern.Contains(':')) pattern = pattern[(pattern.IndexOf(':') + 1)..];
                pattern = pattern.TrimStart('/');
                string folder = ResourceLoader.ProjectFolder ?? ".";
                int slash = pattern.LastIndexOf('/');
                if (slash >= 0)
                {
                    try { folder = Path.GetDirectoryName(AmosPath(pattern[..slash] + "/x")) ?? folder; } catch (Exception) { }
                    var dir = Path.Combine(folder, pattern[..slash]);
                    if (Directory.Exists(dir)) folder = dir;
                    pattern = pattern[(slash + 1)..];
                }
                var rx = new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                _stosDir = Directory.Exists(folder)
                    ? Directory.EnumerateFiles(folder).Select(Path.GetFileName).Where(n => n != null && rx.IsMatch(n!) && !n!.StartsWith('.')).Select(n => n!.ToUpperInvariant()).OrderBy(n => n).ToList()
                    : new List<string>();
                _stosDirAt = 0;
                return _stosDir.Count > 0 ? _stosDir[_stosDirAt++] : "";
            }),
            ["STOS_DIRNEXT$"] = new(0, 1, (_, _) => _stosDir != null && _stosDirAt < _stosDir.Count ? _stosDir[_stosDirAt++] : ""),
            ["STOS_MOVON"] = new(1, 1, (a, _) => Amos!.Moving(Round(a[0])) ? 1.0 : 0.0),
            // A file for open in / open out: found as AMOS mode finds files, or a new one in the program's folder
            ["STOS_PATH$"] = new(1, 1, (a, _) =>
            {
                var name = ValueToString(a[0]);
                try { return AmosPath(name); }
                catch (Exception)
                {
                    var f = name.Replace('\\', '/');
                    if (f.Contains(':')) f = f[(f.IndexOf(':') + 1)..];
                    return Path.Combine(ResourceLoader.ProjectFolder ?? ".", f.TrimStart('/'));
                }
            }),
            // lof(#1): how long the file open on a channel is
            ["STOS_LOF"] = new(1, 1, (a, _) =>
                _openFiles.TryGetValue(Round(a[0]), out var ch) && ch.Reader != null ? (double)ch.Reader.BaseStream.Length
                : _openFiles.TryGetValue(Round(a[0]), out var cw) && File.Exists(cw.FilePath) ? new FileInfo(cw.FilePath).Length : 0.0),
            ["STOS_BIT"] = new(1, 1, (a, _) => (double)(1L << (Round(a[0]) & 31))),
            // A 32-bit long turned left by n bits (right when n is negative)
            ["STOS_ROL"] = new(2, 2, (a, _) =>
            {
                uint v = (uint)(long)Num(a[0]);
                int n = Round(a[1]) & 31;
                return (double)(int)(v << n | v >> (32 - n) % 32);
            }),
            // Text columns and rows in dots and back, in the current window
            ["STOS_XGRAPHIC"] = new(1, 1, (a, _) => (double)((Round(a[0]) + (Amos?.Current?.WinX ?? 0)) * 8)),
            ["STOS_YGRAPHIC"] = new(1, 1, (a, _) => (double)((Round(a[0]) + (Amos?.Current?.WinY ?? 0)) * 8)),
            ["STOS_XTEXT"] = new(1, 1, (a, _) => (double)(Round(a[0]) / 8 - (Amos?.Current?.WinX ?? 0))),
            ["STOS_YTEXT"] = new(1, 1, (a, _) => (double)(Round(a[0]) / 8 - (Amos?.Current?.WinY ?? 0))),
            ["STOS_DREG"] = new(1, 1, (a, _) => (double)(int)StosDregs[Math.Clamp(Round(a[0]), 0, 7)]),
            ["STOS_AREG"] = new(1, 1, (a, _) => (double)(int)StosAregs[Math.Clamp(Round(a[0]), 0, 6)]),
            ["STOS_PSG"] = new(1, 1, (a, _) => (double)(StosSounds?.ReadRegister(Round(a[0])) ?? 0)),
            ["STOS_FLIP$"] = new(1, 1, (a, _) => new string(ValueToString(a[0]).Reverse().ToArray())),
            ["STOS_COLOUR"] = new(1, 1, (a, _) => (double)StPicture.ToSt(Amos!.StosPalette[Round(a[0]) & 15])),
            ["STOS_DEG"] = new(1, 1, (a, _) => (float)(Num(a[0]) * 180 / Math.PI)),
            ["STOS_RAD"] = new(1, 1, (a, _) => (float)(Num(a[0]) * Math.PI / 180)),
            ["STOS_TAB"] = new(1, 1, (a, _) => new string(' ', Math.Max(0, Round(a[0]) - (Amos?.Current?.CursorX ?? 0)))),
            // screen$(s, x1, y1, x2, y2): a block of a screen, as a string the program can keep and put back
            ["STOS_SCREENGET"] = new(5, 5, (a, _) =>
            {
                var amos = Amos!;
                var img = amos.StosScreen((long)Num(a[0])).Grab(Round(a[1]), Round(a[2]), Round(a[3]), Round(a[4]));
                amos.Blocks.Add(img);
                return "\u0001SCREEN$" + (amos.Blocks.Count - 1);
            }),
        };
        foreach (var (name, fn) in fns)
        {
            NativeBuiltins[name] = fn;
            BuiltinFunctions.Add(name);
        }
    }

    // The mouse on the screen, kept inside the area of limit mouse
    private static (int X, int Y) StosMouse(AmosMachine amos)
    {
        int x = amos.MouseX - (StosPhysic(amos)?.DisplayX ?? 128), y = amos.MouseY - (StosPhysic(amos)?.DisplayY ?? 42);
        if (amos.MouseLimit is { } m) { x = Math.Clamp(x, m.X1, m.X2); y = Math.Clamp(y, m.Y1, m.Y2); }
        return (x, y);
    }

    private static AmosScreen? StosPhysic(AmosMachine amos) => amos.Screens.TryGetValue(amos.PhysicNo, out var s) ? s : null;

    // mode 0, 1 or 2: the physical and back screens in that resolution, cleared, with STOS's colours
    private static void StosSetMode(AmosMachine amos, int resolution, AmosGraphics graphics)
    {
        resolution = Math.Clamp(resolution, 0, 2);
        amos.StosResolution = resolution;
        var (w, h, planes) = StPicture.Size(resolution);
        var palette = amos.StosPalette;
        Array.Clear(palette);
        for (int i = 0; i < 16; i++) palette[i] = StPicture.Rgb(AmosMachine.StosDefaultPalette[i]);
        if (resolution == 1) { palette[2] = StPicture.Rgb(0x070); palette[3] = StPicture.Rgb(0x700); }
        if (resolution == 2) { palette[0] = StPicture.Rgb(0x777); palette[1] = 0; }
        foreach (var n in new[] { 0, 1 })
        {
            var s = amos.Open(n, w, h, 1 << planes, resolution > 0);
            s.Palette = palette;
            s.DisplayW = w; s.DisplayH = h;
            s.Pen = resolution == 2 ? 1 : 1; s.Ink = (1 << planes) - 1; s.Paper = 0; s.TextPaper = 0;
        }
        amos.PhysicNo = 0; amos.LogicNo = 0; amos.BackNo = 1;
        amos.Windows.Clear();
        amos.CurrentWindow = 0;
        amos.StosShowPhysic();
        amos.StosReady = true;
        amos.ResolutionSet = false;
        SetResolution(amos, amos.Screens[0], graphics);
        amos.GameWidth = w; amos.GameHeight = h;
        graphics.Screen(w, h);
    }

    private static AmosScreen StosLogic(AmosMachine amos, AmosGraphics graphics)
    {
        if (!amos.StosReady) StosSetMode(amos, 0, graphics);
        return amos.Screens.TryGetValue(amos.LogicNo, out var s) ? s : amos.Screens[0];
    }

    private static StosSound Sound()
    {
        if (StosSounds == null)
        {
            StosSounds = new StosSound(ChiptuneSynth.SampleRate);
            ChiptuneSynth.PlayChipMusic(StosSounds);
        }
        return StosSounds;
    }

    // A screen bank: a hidden screen with its own colours
    private static AmosScreen StosBankScreen(AmosMachine amos, int bank)
    {
        var (w, h, planes) = StPicture.Size(amos.StosResolution);
        int n = AmosMachine.ScreenBankBase + bank;
        if (amos.Screens.TryGetValue(n, out var s)) return s;
        var current = amos.Current;
        s = amos.Open(n, w, h, 1 << planes, amos.StosResolution > 0);
        Array.Copy(amos.StosPalette, s.Palette, 16);
        s.Visible = false;
        amos.Current = current;
        return s;
    }

    private static void StosAddBank(AmosMachine amos, StosBank bank, int? number = null)
    {
        int n = number ?? bank.Number;
        switch (bank.Kind)
        {
            case "Screen":
            {
                var pic = StPicture.FromScreenBank(bank.Data, amos.StosResolution);
                var s = StosBankScreen(amos, n);
                Array.Copy(pic.Pixels, s.Pixels, Math.Min(s.Pixels.Length, pic.Pixels.Length));
                Array.Copy(pic.Palette, s.Palette, 16);
                break;
            }
            case "Sprites":
            {
                // The images of the sprites in the screen's resolution, numbered from 1
                var (sprites, palette) = StosBanks.ReadSprites(bank.Data, amos.StosResolution);
                for (int i = 0; i < sprites.Count; i++)
                {
                    var sp = sprites[i];
                    var img = new AmosImage(sp.Width, sp.Height) { HotX = sp.HotX, HotY = sp.HotY, Mask = sp.Mask };
                    Array.Copy(sp.Pixels, img.Pixels, sp.Pixels.Length);
                    amos.Images[i + 1] = img;
                }
                Array.Copy(palette, amos.SpritePalette, 16);
                amos.Banks[n] = new AmosBank { Number = n, Type = bank.Kind, Data = bank.Data };
                break;
            }
            default:
                // Packed pictures and music are kept for unpack and music
                amos.Banks[n] = new AmosBank { Number = n, Type = bank.Kind, Data = bank.Data };
                break;
        }
        // Every bank but a screen is in memory too, for start, peek and hunt
        if (bank.Kind != "Screen") amos.Memory[n] = (byte[])bank.Data.Clone();
    }

    // A picture into a screen; on the physical screen its colours are shown at once
    private static void StosLoadPicture(AmosMachine amos, StPicture.Picture pic, AmosScreen s)
    {
        for (int y = 0; y < Math.Min(s.Height, pic.Height); y++)
            Array.Copy(pic.Pixels, y * pic.Width, s.Pixels, y * s.Width, Math.Min(s.Width, pic.Width));
        Array.Copy(pic.Palette, s.Palette, 16);
    }

    private static int StColour(object? v) => StPicture.Rgb((int)Num(v ?? 0.0));

    private static void StosDrawWindow(AmosScreen s, StosWindow w)
    {
        int px = w.X * 8, py = w.Y * 8, pw = w.W * 8, ph = w.H * 8;
        if (w.Border)
        {
            s.ClsArea(w.Paper, px - 8, py - 8, px + pw + 8, py + ph + 8);
            s.Box(px - 5, py - 5, px + pw + 4, py + ph + 4, w.Pen);
            s.Box(px - 3, py - 3, px + pw + 2, py + ph + 2, w.Pen);
            if (w.Title.Length > 0)
            {
                int tx = px + Math.Max(0, (pw - w.Title.Length * 8) / 2);
                for (int i = 0; i < w.Title.Length && tx + i * 8 < px + pw; i++)
                    s.DrawChar(tx + i * 8, py - 8, w.Title[i], w.Pen, w.Paper);
            }
        }
        s.ClsArea(w.Paper, px, py, px + pw, py + ph);
    }

    private static void StosUseWindow(AmosMachine amos, AmosScreen s, int n)
    {
        // The cursor of the window that was current is kept with it
        if (amos.Windows.TryGetValue(amos.CurrentWindow, out var old))
        {
            old.CursorX = s.CursorX; old.CursorY = s.CursorY; old.Pen = s.Pen; old.Paper = s.TextPaper;
        }
        amos.CurrentWindow = n;
        if (n != 0 && amos.Windows.TryGetValue(n, out var w))
        {
            s.WinX = w.X; s.WinY = w.Y; s.WinW = w.W; s.WinH = w.H;
            s.CursorX = w.CursorX; s.CursorY = w.CursorY; s.Pen = w.Pen; s.TextPaper = w.Paper; s.Paper = w.Paper;
        }
        else
        {
            s.WinX = s.WinY = s.WinW = s.WinH = 0;
            if (amos.Windows.TryGetValue(0, out var w0)) { s.CursorX = w0.CursorX; s.CursorY = w0.CursorY; }
        }
    }

    private static async Task RunStosCommandAsync(AmosMachine amos, string key, string rest, List<string> parts,
        Func<int, object?> val, Func<string, object> eval, AmosGraphics graphics, Action onGraphicsChanged,
        AudioEngine? audioEngine, CancellationToken token)
    {
        int? N(int i) => val(i) is { } v ? (int)Math.Truncate(Num(v)) : null;
        int I(int i, int def = 0) => N(i) ?? def;
        long L(int i) => val(i) is { } v ? (long)Num(v) : 0;
        string S(int i) => val(i) is { } v ? ValueToString(v) : "";
        int count = parts.Count;
        var logic = StosLogic(amos, graphics);

        switch (key)
        {
            case "STOSMODE":
                StosSetMode(amos, I(0), graphics);
                break;
            case "STOSDEFAULT":
                StosSetMode(amos, amos.StosResolution, graphics);
                break;
            case "STOSCLS":
            {
                if (count == 0)
                {
                    if (amos.CurrentWindow != 0 && amos.Windows.TryGetValue(amos.CurrentWindow, out var w))
                        logic.ClsArea(logic.TextPaper, w.X * 8, w.Y * 8, (w.X + w.W) * 8, (w.Y + w.H) * 8);
                    else logic.Cls(logic.Paper);
                    logic.CursorX = logic.CursorY = 0;
                    break;
                }
                var s = amos.StosScreen(L(0));
                int c = N(1) ?? 0;
                if (count >= 6) s.ClsArea(c, I(2), I(3), I(4), I(5));
                else s.Cls(c);
                break;
            }
            case "STOSSCREENCOPY":
            {
                var a = amos.StosScreen(L(0));
                if (count == 2) amos.StosScreen(L(1)).CopyFrom(a, 0, 0, a.Width, a.Height, 0, 0);
                else amos.StosScreen(L(5)).CopyFrom(a, I(1), I(2), I(3), I(4), I(6), I(7));
                break;
            }
            case "STOSSCREENSWAP":
                (amos.PhysicNo, amos.LogicNo) = (amos.LogicNo, amos.PhysicNo);
                amos.StosShowPhysic();
                break;
            case "STOSSETLOGIC":
                amos.LogicNo = amos.StosScreen(L(0)).Number;
                amos.StosShowPhysic();
                break;
            case "STOSSETPHYSIC":
                amos.PhysicNo = amos.StosScreen(L(0)).Number;
                amos.StosShowPhysic();
                break;
            case "STOSSETBACK":
                amos.BackNo = amos.StosScreen(L(0)).Number;
                break;
            case "STOSRESERVESCREEN":
                StosBankScreen(amos, I(0)).Cls(0);
                break;
            case "STOSSCREENPUT":
            {
                // screen$(s, x, y) = a$ puts back a block that screen$ gave
                var block = S(3);
                if (block.StartsWith("\u0001SCREEN$") && int.TryParse(block[8..], out var bi) && bi < amos.Blocks.Count)
                    amos.StosScreen(L(0)).Paste(amos.Blocks[bi], I(1), I(2), transparent0: false);
                break;
            }
            case "STOSBANKS":
            {
                var d = File.ReadAllBytes(AmosPath(S(0)));
                foreach (var b in StosTokenised.ProgramBanks(d)) StosAddBank(amos, b);
                break;
            }
            case "STOSLOAD":
            {
                string file = S(0);
                string ext = Path.GetExtension(file).ToLowerInvariant();
                var path = AmosPath(file);
                if (ext is ".pi1" or ".pi2" or ".pi3" or ".pc1" or ".pc2" or ".pc3" or ".neo")
                {
                    var pic = StPicture.Load(path);
                    // load "pic.neo", back / , 5 (a screen bank) / nothing: the physical screen
                    AmosScreen s = count < 2 ? StosPhysic(amos)! : L(1) is >= 1 and <= 15 ? StosBankScreen(amos, I(1)) : amos.StosScreen(L(1));
                    StosLoadPicture(amos, pic, s);
                    if (s.Palette == amos.StosPalette) Array.Copy(pic.Palette, amos.StosPalette, 16);
                    break;
                }
                var data = File.ReadAllBytes(path);
                if (StosTokenised.BankFile(data) is { } bank) { StosAddBank(amos, bank, N(1)); break; }
                if (ext == ".mod" || ext == ".xm") { amos.Music[N(1) ?? 3] = file; break; }
                // Anything else goes into a bank of data as it is
                amos.Memory[N(1) ?? 10] = data;
                break;
            }
            case "STOSBLOAD":
            {
                // bload "file", bank or address: the file as it is, for unpack or peek
                var data = File.ReadAllBytes(AmosPath(S(0)));
                long to = L(1);
                amos.Loaded[to] = data;
                if (to is >= 1 and <= 15 && !amos.Screens.ContainsKey(AmosMachine.ScreenBankBase + (int)to)) amos.Memory[(int)to] = data;
                // An address in memory or a bank (not a screen: unpack takes it from Loaded)
                else if (to > 15 && (to < AmosMachine.StosScreenAddress || to >= StosMachine.BankBase)) amos.StosCpu?.Load((uint)to, data);
                break;
            }
            case "STOSUNPACK":
            {
                // unpack bank or address [, screen [, x, y]]: a picture packed by the Compact extension
                long from = L(0);
                byte[]? packed = amos.Loaded.TryGetValue(from, out var raw) ? raw
                    : from is >= 1 and <= 15 && amos.Banks.TryGetValue((int)from, out var pb) ? pb.Data
                    : from is >= 1 and <= 15 && amos.Memory.TryGetValue((int)from, out var mb) ? mb : null;
                if (packed == null) throw new Exception($"There is no packed picture at {from}");
                var dest = count >= 2 ? (L(1) is >= 1 and <= 15 ? StosBankScreen(amos, I(1)) : amos.StosScreen(L(1))) : StosPhysic(amos)!;
                // A picture of another resolution on the screens that show changes the resolution
                int packedRes = packed.Length > 6 ? Math.Clamp(packed[4] << 8 | packed[5], 0, 2) : amos.StosResolution;
                if (packedRes != amos.StosResolution && dest.Number is 0 or 1)
                {
                    int destNo = dest.Number;
                    var keep = (int[])amos.StosPalette.Clone();
                    StosSetMode(amos, packedRes, graphics);
                    Array.Copy(keep, amos.StosPalette, 16);
                    dest = amos.Screens[destNo];
                }
                var planar = StPicture.ToScreen(dest.Pixels, amos.StosResolution);
                var p = StosBanks.UnpackInto(packed, planar) ?? throw new Exception($"{from} is not a picture packed by the Compact extension");
                var pix = StPicture.Pixels(planar, 0, p.Resolution);
                Array.Copy(pix, dest.Pixels, Math.Min(pix.Length, dest.Pixels.Length));
                if (dest.Palette != amos.StosPalette) Array.Copy(p.Palette, dest.Palette, 16);
                // Bit 1 of the picture's flags: its colours are shown at once
                if ((p.Flags & 2) != 0) Array.Copy(p.Palette, amos.StosPalette, 16);
                break;
            }
            case "STOSMUSIC":
            {
                // music n: tune n of the music bank (bank 3)
                var bank = amos.Banks.TryGetValue(3, out var mb3) && mb3.Type == "Music" ? mb3
                    : amos.Banks.Values.FirstOrDefault(b => b.Type == "Music");
                if (bank == null) throw new Exception("There is no music bank (bank 3)");
                int start = StosBanks.TuneStart(bank.Data, I(0, 1));
                if (start < 0) throw new Exception($"The music bank has no tune {I(0, 1)}");
                Sound().PlayMusic(new StosMusic(bank.Data, start));
                break;
            }
            case "STOSMUSICOFF": StosSounds?.PlayMusic(null); break;
            case "STOSMUSICFREEZE": StosSounds?.FreezeMusic(true); break;
            case "STOSMUSICON": StosSounds?.FreezeMusic(false); break;
            case "STOSTEMPO": StosSounds?.MusicTempo(I(0)); break;
            case "STOSTRANSPOSE": StosSounds?.MusicTranspose(I(0)); break;
            // ── Sprites that move and animate by themselves (AmosMachine.TickStosSprites) ──
            case "STOSMOVEX":
                amos.MoveX[I(0)] = StosMove.Parse(S(1));
                break;
            case "STOSMOVEY":
                amos.MoveY[I(0)] = StosMove.Parse(S(1));
                break;
            case "STOSANIM":
                amos.Anims[I(0)] = StosAnim.Parse(S(1));
                break;
            case "STOSMOVEON":
            case "STOSMOVEOFF":
            case "STOSANIMON":
            case "STOSANIMOFF":
            {
                bool anim = key.StartsWith("STOSANIM"), on = key.EndsWith("ON");
                var which = count > 0 ? new List<int> { I(0) }
                    : (anim ? amos.Anims.Keys : amos.MoveX.Keys.Concat(amos.MoveY.Keys)).Distinct().ToList();
                if (anim) amos.AnimsFrozen = false; else amos.MovesFrozen = false;
                foreach (var n in which)
                {
                    if (!amos.Sprites.TryGetValue(n, out var sp)) amos.Sprites[n] = sp = new AmosObject { On = false };
                    if (anim)
                    {
                        if (!amos.Anims.TryGetValue(n, out var an)) continue;
                        if (!on) an.Active = false;
                        else if (an.Pending || !an.Active && !an.Finished) { int img = sp.Image; an.Begin(ref img); sp.Image = img; }
                    }
                    else
                        foreach (var (moves, isX) in new[] { (amos.MoveX, true), (amos.MoveY, false) })
                        {
                            if (!moves.TryGetValue(n, out var mv)) continue;
                            if (!on) { mv.Active = false; continue; }
                            if (!mv.Pending && (mv.Active || mv.Finished)) continue;
                            int pos = isX ? sp.X : sp.Y;
                            mv.Begin(ref pos);
                            if (isX) sp.X = pos; else sp.Y = pos;
                        }
                }
                break;
            }
            case "STOSMOVEFREEZE": amos.MovesFrozen = true; break;
            case "STOSANIMFREEZE": amos.AnimsFrozen = true; break;
            case "STOSLIMITMOUSE":
                amos.MouseLimit = count >= 4 ? (Math.Min(I(0), I(2)), Math.Min(I(1), I(3)), Math.Max(I(0), I(2)), Math.Max(I(1), I(3))) : null;
                break;
            case "STOSLIMITSPRITE":
                amos.SpriteLimit = count >= 4 ? (I(0), I(1), I(2), I(3)) : null;
                break;
            case "STOSGETPALETTE":
            {
                var s = amos.StosScreen(L(0));
                Array.Copy(s.Palette, amos.StosPalette, 16);
                amos.Screens[0].FadeTarget = null;
                break;
            }
            case "STOSPALETTE":
                amos.Screens[0].FadeTarget = null;   // new colours end a fade
                for (int i = 0; i < count && i < 16; i++)
                    if (val(i) is { } v) amos.StosPalette[i] = StColour(v);
                break;
            case "STOSCOLOUR":
                amos.Screens[0].FadeTarget = null;
                amos.StosPalette[I(0) & 15] = StColour(val(1));
                break;
            case "STOSFADE":
            {
                var s = amos.Screens[0];   // its palette is the shared one
                s.FadeSpeed = Math.Max(1, I(0, 1));
                s.FadeStep = 37;           // the ST has 8 steps of each colour
                s.FadeCount = 0;
                var target = new int[32];
                if (count <= 1) Array.Fill(target, 0, 0, 16);
                else
                {
                    Array.Fill(target, -1);
                    for (int i = 1; i < count && i <= 16; i++) if (val(i) is { } v) target[i - 1] = StColour(v);
                }
                for (int i = 16; i < 32; i++) target[i] = -1;
                s.FadeTarget = target;
                break;
            }
            case "STOSFADETO":
            {
                var s = amos.Screens[0];
                s.FadeSpeed = Math.Max(1, I(0, 1));
                s.FadeStep = 37;
                s.FadeCount = 0;
                var from = amos.StosScreen(L(1)).Palette;
                var target = Enumerable.Repeat(-1, 32).ToArray();
                Array.Copy(from, target, 16);
                s.FadeTarget = target;
                break;
            }
            case "STOSSPRITE":
            {
                int n = I(0);
                if (!amos.Sprites.TryGetValue(n, out var sp)) amos.Sprites[n] = sp = new AmosObject();
                sp.X = N(1) ?? sp.X; sp.Y = N(2) ?? sp.Y; sp.Image = N(3) ?? sp.Image; sp.On = true;
                break;
            }
            case "STOSPUTSPRITE":
            {
                // The sprite is drawn into the screens behind it, where it stays
                if (amos.Sprites.TryGetValue(I(0), out var sp) && amos.Images.TryGetValue(sp.Image, out var img))
                {
                    if (StosPhysic(amos) is { } ph) amos.PasteStosSprite(ph, img, sp.X, sp.Y, ph.Pixels);
                    if (amos.Screens.TryGetValue(amos.BackNo, out var back)) amos.PasteStosSprite(back, img, sp.X, sp.Y, back.Pixels);
                }
                break;
            }
            case "STOSSETZONE":
                amos.Zones[I(0)] = (Math.Min(I(1), I(3)), Math.Min(I(2), I(4)), Math.Max(I(1), I(3)), Math.Max(I(2), I(4)));
                break;
            case "STOSRESETZONE":
                if (count == 0) amos.Zones.Clear(); else amos.Zones.Remove(I(0));
                break;

            // ── Sound ──
            case "STOSBELL": Sound().Bell(); break;
            case "STOSPSG": Sound().Register(I(0), I(1)); break;
            case "STOSDREG": StosDregs[Math.Clamp(I(0), 0, 7)] = L(1); break;
            case "STOSAREG": StosAregs[Math.Clamp(I(0), 0, 6)] = L(1); break;
            case "STOSCALL":
            {
                // call bank or address: the routine at the start of a bank, or at an address
                long at = L(0);
                if (at is >= 1 and <= 15)
                    at = amos.BankStart((int)at) is var b && b != 0 ? b : throw new Exception($"Bank {at} is not reserved");
                amos.StosCpu!.Call((uint)at, StosDregs, StosAregs, Sound());
                break;
            }
            case "STOSCOPY":
            {
                // copy start,end to destination: the bytes from start up to end, as memmove does
                long from = L(0), end = L(1), to = L(2);
                int n = (int)Math.Clamp(end - from, 0, 1 << 22);
                var st = amos.StosCpu!;
                var buf = new byte[n];
                for (int i = 0; i < n; i++) buf[i] = st.Peek8((uint)(from + i));
                st.Load((uint)to, buf);
                break;
            }
            case "STOSFILL":
            {
                // fill start to end,pattern: the long pattern over and over
                long from = L(0), end = L(1);
                uint pattern = (uint)L(2);
                var st = amos.StosCpu!;
                for (long a = from; a < end; a++) st.Poke8((uint)a, (byte)(pattern >> (int)(24 - (a - from) % 4 * 8)));
                break;
            }
            case "STOSSHOOT": Sound().Shoot(); break;
            case "STOSBOOM": Sound().Boom(); break;
            case "STOSVOLUME":
                if (count >= 2) Sound().Volume(I(0), I(1)); else Sound().Volume(0, I(0));
                break;
            case "STOSENVEL": Sound().Envel(I(0), I(1)); break;
            case "STOSNOISE":
                if (count >= 2) Sound().Noise(I(0), I(1)); else Sound().Noise(1, I(0));
                break;
            case "STOSPLAY":
            {
                // play voice, note, delay / play note, delay: the note sounds for delay fiftieths of a second
                int voice = count >= 3 ? I(0) : 1, note = count >= 3 ? I(1) : I(0), delay = count >= 3 ? I(2) : count >= 2 ? I(1) : 0;
                Sound().Note(voice, note);
                int frames = (int)Math.Round(delay * 60 / 50.0);
                for (int f = 0; f < frames; f++) await AmosFrameAsync(graphics, onGraphicsChanged, token);
                if (delay > 0) Sound().Note(voice, 0);
                break;
            }

            // ── Text and windows ──
            case "STOSHOME":
                logic.CursorX = 0; logic.CursorY = 0;
                break;
            case "STOSINVERSE":
                if (I(0) != 0 != logic.Inverse) { (logic.Pen, logic.TextPaper) = (logic.TextPaper, logic.Pen); logic.Inverse = I(0) != 0; }
                break;
            case "STOSCUP": logic.CursorY = Math.Max(0, logic.CursorY - 1); break;
            case "STOSCDOWN": logic.CursorY = Math.Min(logic.TextRows - 1, logic.CursorY + 1); break;
            case "STOSCLEFT": logic.CursorX = Math.Max(0, logic.CursorX - 1); break;
            case "STOSCRIGHT": logic.CursorX = Math.Min(logic.TextCols - 1, logic.CursorX + 1); break;
            case "STOSWINDOPEN":
            {
                // windopen n, x, y, w, h [, border [, set]]: with a border the text goes inside it
                int n = I(0);
                bool border = (N(5) ?? 0) > 0;
                var w = new StosWindow
                {
                    X = I(1) + (border ? 1 : 0), Y = I(2) + (border ? 1 : 0),
                    W = Math.Max(1, I(3) - (border ? 2 : 0)), H = Math.Max(1, I(4) - (border ? 2 : 0)),
                    Border = border, Pen = logic.Pen, Paper = logic.TextPaper,
                };
                if (!amos.Windows.ContainsKey(0)) amos.Windows[0] = new StosWindow { W = logic.Width / 8, H = logic.Height / 8 };
                amos.Windows[n] = w;
                StosDrawWindow(logic, w);
                StosUseWindow(amos, logic, n);
                logic.CursorX = logic.CursorY = 0;
                break;
            }
            case "STOSWINDOW":
                StosUseWindow(amos, logic, I(0));
                break;
            case "STOSWINDEL":
                amos.Windows.Remove(I(0));
                if (amos.CurrentWindow == I(0)) { amos.CurrentWindow = -1; StosUseWindow(amos, logic, 0); }
                break;
            case "STOSCLW":
                if (amos.CurrentWindow != 0 && amos.Windows.TryGetValue(amos.CurrentWindow, out var cw))
                    logic.ClsArea(logic.TextPaper, cw.X * 8, cw.Y * 8, (cw.X + cw.W) * 8, (cw.Y + cw.H) * 8);
                else logic.Cls(logic.TextPaper);
                logic.CursorX = logic.CursorY = 0;
                break;
            case "STOSTITLE":
                if (amos.Windows.TryGetValue(amos.CurrentWindow, out var tw) && tw.Border)
                {
                    tw.Title = S(0);
                    int px = tw.X * 8, pw = tw.W * 8;
                    int tx = px + Math.Max(0, (pw - tw.Title.Length * 8) / 2);
                    for (int i = 0; i < tw.Title.Length && tx + i * 8 < px + pw; i++)
                        logic.DrawChar(tx + i * 8, tw.Y * 8 - 8, tw.Title[i], logic.Pen, logic.TextPaper);
                }
                break;
            case "STOSBORDER":
                break;
            case "STOSSQUARE":
            {
                // square w, h, border: a frame of w by h characters at the cursor, which goes inside it
                int cx = logic.WinX + logic.CursorX, cy = logic.WinY + logic.CursorY, w = Math.Max(2, I(0)), h = Math.Max(2, I(1));
                logic.Box(cx * 8 + 3, cy * 8 + 3, (cx + w) * 8 - 4, (cy + h) * 8 - 4, logic.Pen);
                if (I(2) > 1) logic.Box(cx * 8 + 1, cy * 8 + 1, (cx + w) * 8 - 2, (cy + h) * 8 - 2, logic.Pen);
                logic.CursorX = Math.Min(logic.TextCols - 1, logic.CursorX + 1);
                logic.CursorY = Math.Min(logic.TextRows - 1, logic.CursorY + 1);
                break;
            }
            case "STOSSHIFT":
                amos.ShiftSpeed = Math.Max(0, I(0));
                amos.ShiftFirst = N(1) ?? 1;
                amos.ShiftCount = 0;
                break;

            // ── Drawing ──
            case "STOSPAINT":
                StosFill(logic, I(0), I(1), logic.Ink);
                break;
            case "STOSPOLYMARK":
                for (int i = 0; i + 1 < count; i += 2) logic.Plot(I(i), I(i + 1), logic.Ink);
                break;
            case "STOSDEFSCROLL":
                amos.ScrollAreas[I(0)] = (I(1), I(2), I(3), I(4), I(5), I(6));
                break;
            case "STOSSCROLL":
            {
                if (!amos.ScrollAreas.TryGetValue(I(0), out var a)) break;
                var img = logic.Grab(a.X1, a.Y1, a.X2, a.Y2);
                // What moves out of the area is gone; what it leaves behind keeps the old picture
                var old = logic.Grab(a.X1, a.Y1, a.X2, a.Y2);
                for (int y = 0; y < img.Height; y++)
                    for (int x = 0; x < img.Width; x++)
                    {
                        int sx = x - a.Dx, sy = y - a.Dy;
                        if ((uint)sx < (uint)img.Width && (uint)sy < (uint)img.Height)
                            logic.Plot(a.X1 + x, a.Y1 + y, old.Pixels[sy * img.Width + sx]);
                    }
                break;
            }
            case "STOSZOOM":
            {
                // zoom s1, x1, y1, x2, y2 to s2, x3, y3, x4, y4
                // zoom s1, x1, y1, x2, y2 to x3, y3, x4, y4 stays on the same screen
                var from = amos.StosScreen(L(0));
                if (count < 10) StosScale(from, I(1), I(2), I(3), I(4), from, I(5), I(6), I(7), I(8));
                else StosScale(from, I(1), I(2), I(3), I(4), amos.StosScreen(L(5)), I(6), I(7), I(8), I(9));
                break;
            }
            case "STOSREDUCE":
            {
                // reduce s1 to s2, x1, y1, x2, y2: the whole screen made smaller
                var from = amos.StosScreen(L(0));
                var to = amos.StosScreen(L(1));
                StosScale(from, 0, 0, from.Width, from.Height, to, I(2), I(3), I(4), I(5));
                break;
            }
            case "STOSAPPEAR":
            {
                // appear s, effect: the picture comes onto the physical screen, a band at a time
                var from = amos.StosScreen(L(0));
                var phys = StosPhysic(amos)!;
                const int bands = 8;
                for (int b = 0; b < bands; b++)
                {
                    for (int y = b; y < phys.Height; y += bands)
                        if (y < from.Height) Array.Copy(from.Pixels, y * from.Width, phys.Pixels, y * phys.Width, Math.Min(from.Width, phys.Width));
                    await AmosFrameAsync(graphics, onGraphicsChanged, token);
                }
                break;
            }
            default:
                throw new Exception($"STOS mode does not know {key[4..]} yet");
        }
    }

    // The screen's dots from (x1, y1) – (x2, y2) stretched over (x3, y3) – (x4, y4) of another
    private static void StosScale(AmosScreen from, int x1, int y1, int x2, int y2, AmosScreen to, int x3, int y3, int x4, int y4)
    {
        int sw = Math.Max(1, x2 - x1), sh = Math.Max(1, y2 - y1), dw = Math.Max(1, x4 - x3), dh = Math.Max(1, y4 - y3);
        var src = from.Grab(x1, y1, x2, y2);
        for (int y = 0; y < dh; y++)
            for (int x = 0; x < dw; x++)
                to.Plot(x3 + x, y3 + y, src.Pixels[Math.Min(sh - 1, y * sh / dh) * src.Width + Math.Min(sw - 1, x * sw / dw)]);
    }

    // paint x, y: fills the area of one colour around the dot
    private static void StosFill(AmosScreen s, int x, int y, int c)
    {
        int old = s.Point(x, y);
        if (old < 0 || old == (c & s.Mask)) return;
        var stack = new Stack<(int, int)>();
        stack.Push((x, y));
        while (stack.Count > 0)
        {
            var (px, py) = stack.Pop();
            if (s.Point(px, py) != old) continue;
            int l = px, r = px;
            while (s.Point(l - 1, py) == old) l--;
            while (s.Point(r + 1, py) == old) r++;
            for (int i = l; i <= r; i++)
            {
                s.Plot(i, py, c);
                if (s.Point(i, py - 1) == old) stack.Push((i, py - 1));
                if (s.Point(i, py + 1) == old) stack.Push((i, py + 1));
            }
        }
    }
}
