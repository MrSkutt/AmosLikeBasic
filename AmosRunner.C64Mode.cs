using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AmosLikeBasic;

// C64 mode: the commands and functions C64Dialect makes ("C64 Print", "C64 Poke", C64_PEEK ...),
// carried out on C64Machine. See C64Dialect.cs and C64Machine.cs.
public static partial class AmosRunner
{
    // The C64's BASIC is slow: a statement takes about a thousandth of a second, and a frame goes by
    // after the statements of a fiftieth, so that delay loops and games without waits keep their speed
    // (FOR T=1 TO 1000:NEXT takes about a second, as on the C64)
    internal static int C64CyclesPerStatement = 1000;

    private static bool _c64BuiltinsAdded;

    private static C64Machine C64 => Amos?.C64 ?? throw new Exception("C64 commands only work in C64 mode");

    private static void EnsureC64Builtins()
    {
        if (_c64BuiltinsAdded) return;
        _c64BuiltinsAdded = true;
        static double N(object o) => Num(o);
        static double Fq(double v) => v < -32768 || v > 65535 ? throw new Exception("?ILLEGAL QUANTITY  ERROR") : v;
        var fns = new Dictionary<string, NativeBuiltin>
        {
            ["C64_PEEK"] = new(1, 1, (a, _) => (double)C64.Peek((int)Fq(N(a[0])) & 0xFFFF)),
            ["C64_CHR$"] = new(1, 1, (a, _) =>
            {
                int c = (int)Math.Floor(N(a[0]));
                if (c < 0 || c > 255) throw new Exception("?ILLEGAL QUANTITY  ERROR");
                return ((char)c).ToString();
            }),
            ["C64_ASC"] = new(1, 1, (a, _) =>
            {
                var s = ValueToString(a[0]);
                if (s.Length == 0) throw new Exception("?ILLEGAL QUANTITY  ERROR");
                return (double)C64Machine.ToPetscii(s[0]);
            }),
            ["C64_STR$"] = new(1, 1, (a, _) => C64Machine.Format(N(a[0]))),
            ["C64_VAL"] = new(1, 1, (a, _) => C64Machine.Val(ValueToString(a[0]))),
            ["C64_LEN"] = new(1, 1, (a, _) => (double)ValueToString(a[0]).Length),
            ["C64_LEFT$"] = new(2, 2, (a, _) =>
            {
                var s = ValueToString(a[0]);
                int n = Count255(a[1]);
                return n >= s.Length ? s : s[..n];
            }),
            ["C64_RIGHT$"] = new(2, 2, (a, _) =>
            {
                var s = ValueToString(a[0]);
                int n = Count255(a[1]);
                return n >= s.Length ? s : s[^n..];
            }),
            ["C64_MID$"] = new(2, 3, (a, _) =>
            {
                var s = ValueToString(a[0]);
                int start = Count255(a[1]);
                if (start < 1) throw new Exception("?ILLEGAL QUANTITY  ERROR");
                int n = a.Length > 2 ? Count255(a[2]) : 255;
                if (start > s.Length) return "";
                return s.Substring(start - 1, Math.Min(n, s.Length - start + 1));
            }),
            ["C64_SGN"] = new(1, 1, (a, _) => (double)Math.Sign(N(a[0]))),
            ["C64_INT"] = new(1, 1, (a, _) => Math.Floor(N(a[0]))),
            ["C64_ABS"] = new(1, 1, (a, _) => Math.Abs(N(a[0]))),
            ["C64_SQR"] = new(1, 1, (a, _) => N(a[0]) < 0 ? throw new Exception("?ILLEGAL QUANTITY  ERROR") : Math.Sqrt(N(a[0]))),
            ["C64_LOG"] = new(1, 1, (a, _) => N(a[0]) <= 0 ? throw new Exception("?ILLEGAL QUANTITY  ERROR") : Math.Log(N(a[0]))),
            ["C64_EXP"] = new(1, 1, (a, _) => N(a[0]) > 88.0296919 ? throw new Exception("?OVERFLOW  ERROR") : Math.Exp(N(a[0]))),
            ["C64_SIN"] = new(1, 1, (a, _) => Math.Sin(N(a[0]))),
            ["C64_COS"] = new(1, 1, (a, _) => Math.Cos(N(a[0]))),
            ["C64_TAN"] = new(1, 1, (a, _) => Math.Tan(N(a[0]))),
            ["C64_ATN"] = new(1, 1, (a, _) => Math.Atan(N(a[0]))),
            ["C64_RND"] = new(1, 1, (a, _) => C64.Rnd(N(a[0]))),
            // FRE: the bytes free, as a signed 16-bit number as the C64 gives it
            ["C64_FRE"] = new(1, 1, (_, _) => 38909.0 - 65536),
            ["C64_POS"] = new(1, 1, (_, _) => (double)C64.Column),
            ["C64_USR"] = new(1, 1, (a, _) => N(a[0])),
            ["C64_TI"] = new(1, 1, (_, _) => (double)C64.Jiffies),
            ["C64_TI$"] = new(1, 1, (_, _) => C64.TimeText),
            ["C64_ST"] = new(1, 1, (_, _) => 0.0),
            ["C64_ON"] = new(1, 1, (a, _) =>
            {
                double v = Math.Floor(N(a[0]));
                if (v < 0 || v > 255) throw new Exception("?ILLEGAL QUANTITY  ERROR");
                return v;
            }),
            ["C64_UNDEF"] = new(1, 1, (_, _) => throw new Exception("?UNDEF'D FUNCTION  ERROR")),
            // TAB( and SPC( in PRINT: marks that Print turns into moves of the cursor
            ["C64_TAB"] = new(1, 1, (a, _) => ((char)(0xF100 + Count255(a[0]))).ToString()),
            ["C64_SPC"] = new(1, 1, (a, _) => ((char)(0xF200 + Count255(a[0]))).ToString()),
            // What INPUT read: the i-th thing typed, or the variable's own value when nothing was
            ["C64_IN"] = new(2, 2, (a, _) => C64.InputItems.ElementAtOrDefault((int)N(a[0])) is { } v ? v : a[1]),
            ["C64_IN$"] = new(2, 2, (a, _) => C64.InputItems.ElementAtOrDefault((int)N(a[0])) is { } v ? v : a[1]),
            // GET: the next key typed, or "" (GET A: its digit, or 0)
            ["C64_GET$"] = new(1, 1, (_, _) => { int k = C64.NextKey(); return k == 0 ? "" : ((char)k).ToString(); }),
            ["C64_GETN"] = new(1, 1, (_, _) => { int k = C64.NextKey(); return k is >= '0' and <= '9' ? (double)(k - '0') : 0.0; }),
        };
        foreach (var (name, fn) in fns)
        {
            NativeBuiltins[name] = fn;
            BuiltinFunctions.Add(name);
        }
    }

    private static int Count255(object o)
    {
        double v = Math.Floor(Num(o));
        if (v < 0 || v > 255) throw new Exception("?ILLEGAL QUANTITY  ERROR");
        return (int)v;
    }

    // The C64's screen, as the program starts: AMOS screen 0, as big as the C64's picture with its border
    private static void C64Start(AmosMachine amos, AmosGraphics graphics, string program)
    {
        // The program in memory from $0801 as the C64 keeps it, for programs that read themselves
        try { amos.C64!.Load(C64Basic.Encode(program), basic: true); }
        catch (Exception) { /* a program too big for memory still runs */ }
        var s = amos.Open(0, C64Machine.Width, C64Machine.Height, 16, false);
        for (int i = 0; i < 16; i++) s.Palette[i] = C64Machine.Palette[i];
        s.DisplayW = C64Machine.Width; s.DisplayH = C64Machine.Height;
        amos.ResolutionSet = false;
        SetResolution(amos, s, graphics);
        amos.GameWidth = C64Machine.Width; amos.GameHeight = C64Machine.Height;
        graphics.Screen(C64Machine.Width, C64Machine.Height);
        amos.C64!.Render(s.Pixels);
    }

    // At every frame: the keyboard and the clock, and the picture drawn from the C64's memory
    private static void C64Present(AmosMachine amos, C64Machine c64)
    {
        c64.Frame(AmosKeys, amos.Joystick);
        if (amos.Screens.TryGetValue(0, out var s)) c64.Render(s.Pixels);
    }

    private static async Task RunC64CommandAsync(C64Machine c64, string key, List<string> parts, Func<int, object?> val,
        AmosGraphics graphics, Action onGraphicsChanged, CancellationToken token)
    {
        int I(int i) => val(i) is { } v ? (int)Math.Floor(Num(v)) : 0;
        string S(int i) => val(i) is { } v ? ValueToString(v) : "";

        async Task Time(int cycles)
        {
            c64.Cycle += cycles;
            if (c64.Cycle >= C64Machine.FrameCycles) await AmosFrameAsync(graphics, onGraphicsChanged, token);
        }

        switch (key)
        {
            case "C64PRINT":
            {
                int chars = 0;
                for (int i = 0; i + 1 < parts.Count; i += 2)
                {
                    var v = val(i);
                    int sep = I(i + 1);
                    if (v is string s)
                    {
                        foreach (var ch in s)
                        {
                            if (ch >= '' && ch < '') { for (int k = ch - 0xF100 - c64.Column; k > 0; k--) c64.Out(29); continue; }
                            if (ch >= '' && ch < '') { for (int k = ch - 0xF200; k > 0; k--) c64.Out(29); continue; }
                            c64.Out(C64Machine.ToPetscii(ch));
                        }
                        chars += s.Length;
                    }
                    else if (v != null)
                    {
                        var t = C64Machine.Format(Num(v)) + " ";
                        c64.Print(t);
                        chars += t.Length;
                    }
                    if (sep == 1) for (int k = 10 - c64.Column % 10; k > 0; k--) c64.Out(29);
                    else if (sep == 2) c64.Out(13);
                }
                await Time(chars * 60);
                break;
            }
            case "C64INPUT":
                await C64InputAsync(c64, S(0), S(1), graphics, onGraphicsChanged, token);
                break;
            case "C64POKE":
                c64.Poke(I(0), I(1));
                break;
            case "C64SYS":
            {
                int address = I(0);
                if (address < 0 || address > 65535) throw new Exception("?ILLEGAL QUANTITY  ERROR");
                c64.SysStart(address);
                try
                {
                    while (!c64.SysFrame()) await AmosFrameAsync(graphics, onGraphicsChanged, token);
                }
                catch (Exception)
                {
                    c64.SysStop();
                    throw;
                }
                break;
            }
            case "C64WAIT":
            {
                // WAIT a,m,x: until a bit of m is set in PEEK(a) XOR x (the raster moves on meanwhile)
                int a = I(0), m = I(1), x = I(2);
                while (((c64.Peek(a) ^ x) & m) == 0)
                {
                    token.ThrowIfCancellationRequested();
                    await Time(C64Machine.CyclesPerLine * 4);
                }
                break;
            }
            case "C64TIME":
                c64.SetTime(S(0));
                break;
            case "C64END":
                c64.Out(13); c64.Print("READY."); c64.Out(13);
                c64.CursorShown = true;
                break;
            case "C64STOP":
                c64.Out(13); c64.Print("BREAK IN " + I(0)); c64.Out(13); c64.Print("READY."); c64.Out(13);
                c64.CursorShown = true;
                break;
            case "C64MEMORY":
            {
                // A .PRG file put in memory at its own address, as LOAD "FILE",8,1 does
                var name = S(0);
                string path;
                try { path = AmosPath(name); }
                catch (Exception) { throw new Exception($"?FILE NOT FOUND  ERROR ({name})"); }
                var bytes = System.IO.File.ReadAllBytes(path);
                if (bytes.Length > 2) c64.Load(bytes);
                break;
            }
            case "C64SYNTAX":
                throw new Exception("?SYNTAX  ERROR");
            default:
                throw new Exception($"C64 mode does not know {key}");
        }
    }

    // INPUT: the prompt and "? ", then a line typed on the C64's screen; numbers that are not numbers
    // ask again ("?REDO FROM START"), too few things ask for more ("?? "), too many are left ("?EXTRA IGNORED")
    private static async Task C64InputAsync(C64Machine c64, string prompt, string kinds, AmosGraphics graphics,
        Action onGraphicsChanged, CancellationToken token)
    {
        while (true)
        {
            c64.Print(prompt);
            var items = new List<object?>();
            bool first = true, redo = false;
            while (items.Count < kinds.Length)
            {
                c64.Print(first ? "? " : "?? ");
                var line = await C64ReadLineAsync(c64, graphics, onGraphicsChanged, token);
                if (first && line.Length == 0)
                {
                    // Only RETURN: the variables keep what they had
                    c64.InputItems = new List<object?>();
                    return;
                }
                first = false;
                var fields = C64InputFields(line);
                int used = 0;
                foreach (var f in fields)
                {
                    if (items.Count >= kinds.Length) break;
                    used++;
                    if (kinds[items.Count] == 'S') items.Add(f);
                    else if (C64Machine.InputNumber(f) is { } n) items.Add(n);
                    else { redo = true; break; }
                }
                if (redo) break;
                if (used < fields.Count) { c64.Print("?EXTRA IGNORED"); c64.Out(13); }
            }
            if (!redo)
            {
                c64.InputItems = items;
                return;
            }
            c64.Print("?REDO FROM START");
            c64.Out(13);
        }
    }

    // The things typed, split at commas (not those in quotes); spaces in front do not count
    private static List<string> C64InputFields(string line)
    {
        var fields = new List<string>();
        var sb = new StringBuilder();
        bool q = false, quoted = false;
        foreach (var ch in line)
        {
            if (ch == '"') { q = !q; quoted = true; continue; }
            if (ch == ',' && !q) { fields.Add(quoted ? sb.ToString() : sb.ToString().TrimStart(' ')); sb.Clear(); quoted = false; continue; }
            sb.Append(ch);
        }
        fields.Add(quoted ? sb.ToString() : sb.ToString().TrimStart(' '));
        return fields;
    }

    // A line typed with the cursor blinking, until RETURN
    private static async Task<string> C64ReadLineAsync(C64Machine c64, AmosGraphics graphics, Action onGraphicsChanged, CancellationToken token)
    {
        var sb = new StringBuilder();
        c64.CursorShown = true;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int k = c64.NextKey();
                if (k == 0)
                {
                    c64.Cycle = C64Machine.FrameCycles;
                    await AmosFrameAsync(graphics, onGraphicsChanged, token);
                    continue;
                }
                if (k is 13 or 141) { c64.Out(13); return sb.ToString(); }
                if (k == 20) { if (sb.Length > 0) { sb.Length--; c64.Out(20); } continue; }
                if (k is >= 32 and < 128 or >= 160 and <= 255)
                {
                    if (sb.Length >= 80) continue;
                    sb.Append((char)k);
                    c64.Out(k);
                }
            }
        }
        finally { c64.CursorShown = false; }
    }
}
