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
// LOAD of a BASIC program in a program: the runner starts it in place of the one running, on the
// same C64 and with the variables (or on the same Spectrum, Zx, without them)
public sealed class C64ChainException(string program, C64Machine? machine) : Exception("LOAD")
{
    public string Program { get; } = program;
    public C64Machine? Machine { get; } = machine;
    public ZxMachine? Zx { get; init; }
    public Dictionary<string, object>? Variables { get; set; }
}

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
                return C64Machine.FromPetscii(c).ToString();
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
            ["C64_USR"] = new(1, 1, (a, _) => C64.Usr(N(a[0]))),
            ["C64_TI"] = new(1, 1, (_, _) => (double)C64.Jiffies),
            ["C64_TI$"] = new(1, 1, (_, _) => C64.TimeText),
            ["C64_ST"] = new(1, 1, (_, _) => (double)C64.Files.Status),
            // GET#: the next byte of a file ("" for a 0 byte and at its end, as on the C64)
            ["C64_GETF$"] = new(1, 1, (a, _) => { int b = C64.Files.Read((int)N(a[0])); return b <= 0 ? "" : C64Machine.FromPetscii(b).ToString(); }),
            ["C64_GETFN"] = new(1, 1, (a, _) =>
            {
                int b = C64.Files.Read((int)N(a[0]));
                return b is >= '0' and <= '9' ? (double)(b - '0') : b is <= 0 or 13 or 32 or ',' or ':' ? 0.0 : throw new Exception("?SYNTAX  ERROR");
            }),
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
            ["C64_GET$"] = new(1, 1, (_, _) => { int k = C64.NextKey(); return k == 0 ? "" : C64Machine.FromPetscii(k).ToString(); }),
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
        amos.C64!.ProgramText = program;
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
                // After CMD n, PRINT writes to file n
                int chars = c64.Files.Cmd >= 0
                    ? C64PrintToFile(c64, c64.Files.Cmd, parts, val, 0)
                    : C64PrintItems(c64, parts, val, 0, c64.Out, () => c64.Column);
                await Time(chars * 60);
                break;
            }
            case "C64PRINTF":
            {
                int lf = I(0);
                if (c64.Files.Cmd == lf) c64.Files.Cmd = -1;   // PRINT# n ends CMD n
                C64PrintToFile(c64, lf, parts, val, 1);
                break;
            }
            case "C64INPUTF":
            {
                // INPUT#: the things of a line of the file; a number that is not one is an error
                var kinds = S(1);
                var fields = c64.Files.ReadFields(I(0), kinds.Length);
                var items = new List<object?>();
                for (int i = 0; i < Math.Min(fields.Count, kinds.Length); i++)
                {
                    if (kinds[i] == 'S') items.Add(fields[i]);
                    else items.Add(C64Machine.InputNumber(fields[i]) is { } n ? n : throw new Exception("?FILE DATA  ERROR"));
                }
                c64.InputItems = items;
                await Time(200 * (fields.Sum(f => f.Length) + 1));
                break;
            }
            case "C64OPEN":
                c64.Files.Open(I(0), I(1), Math.Max(0, I(2)), S(3));
                break;
            case "C64CLOSE":
                c64.Files.Close(I(0));
                break;
            case "C64CMD":
                if (!c64.Files.IsOpen(I(0))) throw new Exception("?FILE NOT OPEN  ERROR");
                c64.Files.Cmd = I(0);
                break;
            case "C64LOAD":
            {
                // LOAD in a program: a BASIC program takes the place of this one and runs, with the
                // variables kept; anything else goes into memory, and the program starts again
                var name = S(0);
                int device = I(1), sa = I(2);
                var bytes = c64.Files.Load(name, device) ?? throw new Exception("?FILE NOT FOUND  ERROR");
                if (bytes.Length < 2) throw new Exception("?LOAD  ERROR");
                int address = bytes[0] | bytes[1] << 8;
                if (C64Basic.IsProgram(bytes) && (sa == 0 || address == 0x0801))
                    throw new C64ChainException(C64Dialect.Marker + "\n" + C64Basic.Decode(bytes), c64);
                if (sa == 0) { bytes[0] = 0x01; bytes[1] = 0x08; }
                c64.Load(bytes);
                break;
            }
            case "C64SAVE":
                c64.Files.Save(S(0), I(1), C64Basic.Encode(c64.ProgramText));
                break;
            case "C64VERIFY":
            {
                var bytes = c64.Files.Load(S(0), I(1)) ?? throw new Exception("?FILE NOT FOUND  ERROR");
                var mine = C64Basic.Encode(c64.ProgramText);
                if (!bytes.AsSpan(2).SequenceEqual(mine.AsSpan(2))) throw new Exception("?VERIFY  ERROR");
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
                c64.Files.CloseAll();
                c64.Out(13); c64.Print("READY."); c64.Out(13);
                c64.CursorShown = true;
                break;
            case "C64STOP":
                c64.Files.CloseAll();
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

    // PRINT's things (from parts[first]), each followed by what comes after it (0: nothing, 1: a comma,
    // 2: a new line), written with put. The characters written.
    private static int C64PrintItems(C64Machine c64, List<string> parts, Func<int, object?> val, int first,
        Action<int> put, Func<int> column)
    {
        int chars = 0;
        for (int i = first; i + 1 < parts.Count; i += 2)
        {
            var v = val(i);
            int sep = val(i + 1) is { } sv ? (int)Num(sv) : 0;
            if (v is string s)
            {
                foreach (var ch in s)
                {
                    if (ch >= '\uF100' && ch < '\uF200') { for (int k = ch - 0xF100 - column(); k > 0; k--) put(29); continue; }
                    if (ch >= '\uF200' && ch < '\uF300') { for (int k = ch - 0xF200; k > 0; k--) put(29); continue; }
                    put(C64Machine.ToPetscii(ch));
                }
                chars += s.Length;
            }
            else if (v != null)
            {
                var t = C64Machine.Format(Num(v)) + " ";
                foreach (var ch in t) put(ch);
                chars += t.Length;
            }
            if (sep == 1) for (int k = 10 - column() % 10; k > 0; k--) put(29);
            else if (sep == 2) put(13);
        }
        return chars;
    }

    // PRINT# (and PRINT after CMD): the same into a file, where the cursor's moves are spaces
    private static int C64PrintToFile(C64Machine c64, int lf, List<string> parts, Func<int, object?> val, int first)
    {
        var bytes = new List<byte>();
        int col = c64.Files.Column(lf);
        int chars = C64PrintItems(c64, parts, val, first, b =>
        {
            if (b == 29) b = 32;
            bytes.Add((byte)b);
            col = b == 13 ? 0 : col + 1;
        }, () => col);
        c64.Files.Write(lf, bytes);
        return chars;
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
                    sb.Append(C64Machine.FromPetscii(k));
                    c64.Out(k);
                }
            }
        }
        finally { c64.CursorShown = false; }
    }
}
