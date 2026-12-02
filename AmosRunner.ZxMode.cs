using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AmosLikeBasic;

// Spectrum mode: the commands and functions ZxDialect makes ("ZX Print", "ZX Plot", ZX_PEEK ...),
// carried out on ZxMachine. See ZxDialect.cs and ZxMachine.cs.
public static partial class AmosRunner
{
    // The Spectrum's BASIC is slow: a statement takes about four thousandths of a second (FOR K=1 TO
    // 1000: NEXT K takes four and a half seconds), and a character printed a little more
    internal static int ZxStatesPerStatement = 15000;
    private const int ZxStatesPerChar = 2500;

    private static bool _zxBuiltinsAdded;

    private static ZxMachine Zx => Amos?.Zx ?? throw new Exception("Spectrum commands only work in Spectrum mode");

    private static void EnsureZxBuiltins()
    {
        if (_zxBuiltinsAdded) return;
        _zxBuiltinsAdded = true;
        static double N(object o) => Num(o);
        static string S(object o) => ValueToString(o);
        static double Check(double v) => double.IsNaN(v) || double.IsInfinity(v) || Math.Abs(v) > 1.7e38 ? throw new ZxError('6') : v;
        static int Int(object o, int min, int max)
        {
            double v = Math.Round(N(o));
            return v < min || v > max ? throw new ZxError('B') : (int)v;
        }
        var fns = new Dictionary<string, NativeBuiltin>
        {
            ["ZX_CHR$"] = new(1, 1, (a, _) => ((char)Int(a[0], 0, 255)).ToString()),
            ["ZX_CODE"] = new(1, 1, (a, _) => { var s = S(a[0]); return s.Length == 0 ? 0.0 : s[0] & 0xFF; }),
            ["ZX_LEN"] = new(1, 1, (a, _) => (double)S(a[0]).Length),
            ["ZX_STR$"] = new(1, 1, (a, _) => ZxMachine.Format(N(a[0]))),
            ["ZX_VAL"] = new(1, 1, (a, _) => ZxVal(S(a[0]))),
            ["ZX_VAL$"] = new(1, 1, (a, _) =>
            {
                var s = S(a[0]).Trim();
                if (s.Length >= 2 && s[0] == '"' && s[^1] == '"') return s[1..^1].Replace("\"\"", "\"");
                throw new ZxError('C');
            }),
            ["ZX_SIN"] = new(1, 1, (a, _) => Math.Sin(N(a[0]))),
            ["ZX_COS"] = new(1, 1, (a, _) => Math.Cos(N(a[0]))),
            ["ZX_TAN"] = new(1, 1, (a, _) => Check(Math.Tan(N(a[0])))),
            ["ZX_ASN"] = new(1, 1, (a, _) => Math.Abs(N(a[0])) > 1 ? throw new ZxError('A') : Math.Asin(N(a[0]))),
            ["ZX_ACS"] = new(1, 1, (a, _) => Math.Abs(N(a[0])) > 1 ? throw new ZxError('A') : Math.Acos(N(a[0]))),
            ["ZX_ATN"] = new(1, 1, (a, _) => Math.Atan(N(a[0]))),
            ["ZX_LN"] = new(1, 1, (a, _) => N(a[0]) <= 0 ? throw new ZxError('A') : Math.Log(N(a[0]))),
            ["ZX_EXP"] = new(1, 1, (a, _) => Check(Math.Exp(N(a[0])))),
            ["ZX_SQR"] = new(1, 1, (a, _) => N(a[0]) < 0 ? throw new ZxError('A') : Math.Sqrt(N(a[0]))),
            ["ZX_INT"] = new(1, 1, (a, _) => Math.Floor(N(a[0]))),
            ["ZX_SGN"] = new(1, 1, (a, _) => (double)Math.Sign(N(a[0]))),
            ["ZX_ABS"] = new(1, 1, (a, _) => Math.Abs(N(a[0]))),
            ["ZX_PEEK"] = new(1, 1, (a, _) => (double)Zx.Peek(Int(a[0], 0, 65535))),
            ["ZX_IN"] = new(1, 1, (a, _) => (double)Zx.In(Int(a[0], 0, 65535))),
            // USR n's value: the machine code ran just before the statement ("ZX Usr")
            ["ZX_USRV"] = new(1, 1, (a, _) => (double)Zx.UsrResults[Int(a[0], 0, 7)]),
            // USR "a": where the user-defined graphic a is
            ["ZX_USRS"] = new(1, 1, (a, _) =>
            {
                var s = S(a[0]);
                if (s.Length != 1) throw new ZxError('A');
                char c = char.ToLowerInvariant(s[0]);
                if (s[0] is >= (char)144 and <= (char)164) c = (char)('a' + s[0] - 144);
                if (c < 'a' || c > 'u') throw new ZxError('A');
                return (double)(Zx.Peek16(ZxMachine.Udg) + (c - 'a') * 8);
            }),
            ["ZX_RND"] = new(1, 1, (_, _) => Zx.Rnd()),
            ["ZX_INKEY$"] = new(1, 1, (_, _) => Zx.Inkey()),
            ["ZX_ATTR"] = new(2, 2, (a, _) => (double)Zx.Attr(Int(a[0], 0, 255), Int(a[1], 0, 255))),
            ["ZX_POINT"] = new(2, 2, (a, _) => (double)Zx.Point(Int(a[0], 0, 255), Int(a[1], 0, 255))),
            ["ZX_SCREEN$"] = new(2, 2, (a, _) => Zx.ScreenChar(Int(a[0], 0, 255), Int(a[1], 0, 255))),
            // AND, OR and NOT as the Spectrum has them: true is 1
            ["ZX_AND"] = new(2, 2, (a, _) => N(a[1]) != 0 ? N(a[0]) : 0.0),
            ["ZX_ANDS$"] = new(2, 2, (a, _) => N(a[1]) != 0 ? S(a[0]) : ""),
            ["ZX_OR"] = new(2, 2, (a, _) => N(a[1]) != 0 ? 1.0 : N(a[0])),
            ["ZX_ORS$"] = new(2, 2, (_, _) => throw new ZxError('C')),
            ["ZX_NOT"] = new(1, 1, (a, _) => N(a[0]) == 0 ? 1.0 : 0.0),
            ["ZX_DIV"] = new(2, 2, (a, _) => N(a[1]) == 0 ? throw new ZxError('6') : Check(N(a[0]) / N(a[1]))),
            ["ZX_POW"] = new(2, 2, (a, _) =>
            {
                double x = N(a[0]), y = N(a[1]);
                if (x < 0) throw new ZxError('A');
                if (x == 0 && y < 0) throw new ZxError('6');
                return x == 0 ? (y == 0 ? 1.0 : 0.0) : Check(Math.Exp(y * Math.Log(x)));
            }),
            // GO TO a line worked out as the program runs: that line, or the next one there is
            ["ZX_LINE"] = new(1, 1, (a, _) =>
            {
                double n = Math.Round(N(a[0]));
                if (n < 0 || n > 65535) throw new ZxError('B');
                foreach (var l in Zx.LineNumbers) if (l >= n) return (double)l;
                return (double)ZxDialect.EndLine;
            }),
            // Strings: a part of one (a TO b), a part put in (filled with spaces or cut to fit), and
            // a string array's strings as long as the array has them
            ["ZX_SLICE$"] = new(3, 3, (a, _) =>
            {
                var s = S(a[0]);
                int from = (int)Math.Round(N(a[1])), to = (int)Math.Round(N(a[2]));
                if (to == -1) to = s.Length;
                if (from > to) return "";
                if (from < 1 || to > s.Length) throw new ZxError('3');
                return s.Substring(from - 1, to - from + 1);
            }),
            ["ZX_PUT$"] = new(4, 4, (a, _) =>
            {
                var s = S(a[0]);
                int from = (int)Math.Round(N(a[1])), to = (int)Math.Round(N(a[2]));
                if (to == -1) to = s.Length;
                if (from > to) return s;
                if (from < 1 || to > s.Length) throw new ZxError('3');
                var v = S(a[3]);
                int n = to - from + 1;
                v = v.Length >= n ? v[..n] : v.PadRight(n);
                return s[..(from - 1)] + v + s[to..];
            }),
            ["ZX_FIX$"] = new(2, 2, (a, _) =>
            {
                var s = S(a[0]);
                int n = (int)N(a[1]);
                return s.Length >= n ? s[..n] : s.PadRight(n);
            }),
            // PRINT's control codes: AT, TAB and the colours, as the characters that ask for them
            ["ZX_AT$"] = new(2, 2, (a, _) => "\u0016" + (char)Int(a[0], 0, 255) + (char)Int(a[1], 0, 255)),
            ["ZX_TAB$"] = new(1, 1, (a, _) => { int n = Int(a[0], 0, 65535); return "\u0017" + (char)(n & 255) + (char)(n >> 8); }),
            // #n in a PRINT: a mark that the rest goes to stream n (0 and 1 the lower screen, 2 the upper)
            ["ZX_STREAM$"] = new(1, 1, (a, _) => ((char)(0xF000 + Int(a[0], 0, 15))).ToString()),
            ["ZX_CTL$"] = new(2, 2, (a, _) => ((char)Int(a[0], 16, 21)).ToString() + (char)Int(a[1], 0, 255)),
            // What INPUT read
            ["ZX_INV"] = new(1, 1, (_, _) => Zx.InputItems.ElementAtOrDefault(0) ?? 0.0),
            ["ZX_INV$"] = new(1, 1, (_, _) => Zx.InputItems.ElementAtOrDefault(0) ?? ""),
            ["ZX_UNDEF"] = new(1, 1, (_, _) => throw new ZxError('P')),
            ["ZX_UNDEF$"] = new(1, 1, (_, _) => throw new ZxError('P')),
        };
        foreach (var (name, fn) in fns)
        {
            NativeBuiltins[name] = fn;
            BuiltinFunctions.Add(name);
        }
    }

    // VAL: a number, or a sum worked out (VAL "2*3+1"); the Spectrum's words are not read here
    internal static double ZxVal(string text)
    {
        var s = text.Replace(" ", "");
        int i = 0;
        double Sum()
        {
            double v = Product();
            while (i < s.Length && s[i] is '+' or '-') { char op = s[i++]; double r = Product(); v = op == '+' ? v + r : v - r; }
            return v;
        }
        double Product()
        {
            double v = Unary();
            while (i < s.Length && s[i] is '*' or '/')
            {
                char op = s[i++];
                double r = Unary();
                if (op == '/' && r == 0) throw new ZxError('6');
                v = op == '*' ? v * r : v / r;
            }
            return v;
        }
        double Unary()
        {
            if (i < s.Length && s[i] == '-') { i++; return -Unary(); }
            if (i < s.Length && s[i] == '+') { i++; return Unary(); }
            double v = Atom();
            while (i < s.Length && s[i] == '^') { i++; v = Math.Pow(v, Atom()); }
            return v;
        }
        double Atom()
        {
            if (i < s.Length && s[i] == '(')
            {
                i++;
                double v = Sum();
                if (i >= s.Length || s[i] != ')') throw new ZxError('C');
                i++;
                return v;
            }
            if (s.AsSpan(i).StartsWith("PI", StringComparison.OrdinalIgnoreCase)) { i += 2; return Math.PI; }
            int start = i;
            while (i < s.Length && (char.IsAsciiDigit(s[i]) || s[i] == '.')) i++;
            if (i < s.Length && s[i] is 'e' or 'E')
            {
                int j = i + 1;
                if (j < s.Length && s[j] is '+' or '-') j++;
                if (j < s.Length && char.IsAsciiDigit(s[j])) { while (j < s.Length && char.IsAsciiDigit(s[j])) j++; i = j; }
            }
            if (i == start || !double.TryParse(s.AsSpan(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                throw new ZxError('C');
            return d;
        }
        if (s.Length == 0) throw new ZxError('C');
        double result = Sum();
        if (i < s.Length) throw new ZxError('C');
        return result;
    }

    // The Spectrum's screen, as the program starts: AMOS screen 0, as big as its picture with the border
    private static void ZxStart(AmosMachine amos, AmosGraphics graphics, string program, int[] lines)
    {
        var zx = amos.Zx!;
        zx.ProgramText = program;
        zx.LineNumbers = lines;
        var s = amos.Open(0, ZxMachine.Width, ZxMachine.Height, 16, false);
        for (int i = 0; i < 16; i++) s.Palette[i] = ZxMachine.Palette[i];
        s.DisplayW = ZxMachine.Width; s.DisplayH = ZxMachine.Height;
        amos.ResolutionSet = false;
        SetResolution(amos, s, graphics);
        amos.GameWidth = ZxMachine.Width; amos.GameHeight = ZxMachine.Height;
        graphics.Screen(ZxMachine.Width, ZxMachine.Height);
        zx.Render(s.Pixels);
    }

    // At every frame: the keyboard, FRAMES, and the picture drawn from the Spectrum's memory
    private static void ZxPresent(AmosMachine amos, ZxMachine zx)
    {
        zx.Frame(AmosKeys);
        if (amos.Screens.TryGetValue(0, out var s)) zx.Render(s.Pixels);
    }

    // A report in the lower screen, as the Spectrum gives it when a program stops: "0 OK, 30:1"
    internal static void ZxReport(ZxMachine zx, string report, int line)
    {
        zx.Lower = true;
        zx.ClearLower();
        zx.StartStatement();
        zx.Print(report + ", " + line.ToString(CultureInfo.InvariantCulture) + ":1");
        zx.Lower = false;
    }

    // An error of the interpreter as the Spectrum's report
    internal static string ZxReportOf(Exception ex)
    {
        if (ex is ZxError) return ex.Message;
        var m = ex.Message;
        if (m.Contains("DATA", StringComparison.OrdinalIgnoreCase)) return ZxError.Report('E');
        if (m.Contains("RETURN", StringComparison.OrdinalIgnoreCase)) return ZxError.Report('7');
        if (m.Contains("NEXT", StringComparison.OrdinalIgnoreCase)) return ZxError.Report('1');
        if (m.Contains("array", StringComparison.OrdinalIgnoreCase) || m.Contains("index", StringComparison.OrdinalIgnoreCase)) return ZxError.Report('3');
        if (m.Contains("Label", StringComparison.Ordinal)) return ZxError.Report('N');
        if (m.Contains("zero", StringComparison.OrdinalIgnoreCase)) return ZxError.Report('6');
        return "C " + m;
    }

    private static async Task RunZxCommandAsync(ZxMachine zx, string key, List<string> parts, Func<int, object?> val,
        AmosGraphics graphics, Action onGraphicsChanged, CancellationToken token, Dictionary<string, object> vars)
    {
        int I(int i) => val(i) is { } v ? (int)Math.Round(Num(v)) : 0;
        double D(int i) => val(i) is { } v ? Num(v) : 0;
        string S(int i) => val(i) is { } v ? ValueToString(v) : "";

        async Task Time(long states)
        {
            zx.Cycle += (int)Math.Min(states, int.MaxValue / 2);
            while (zx.Cycle >= ZxMachine.FrameStates)
            {
                await AmosFrameAsync(graphics, onGraphicsChanged, token);
                if (zx.Break) throw new ZxError('L');
            }
        }

        // Things to print: numbers as the Spectrum prints them, strings as their characters and codes
        string Stream(int from)
        {
            var sb = new StringBuilder();
            for (int i = from; i < parts.Count; i++)
            {
                var v = val(i);
                if (v is string s) sb.Append(s);
                else if (v != null) sb.Append(ZxMachine.Format(Num(v)));
            }
            return sb.ToString();
        }

        // Printed, with "scroll?" when the upper screen is full: a key goes on, N, SPACE or BREAK stops
        async Task Print(string text)
        {
            int at = zx.Print(text);
            while (at >= 0)
            {
                bool lower = zx.Lower;
                zx.Lower = true;
                zx.ClearLower();
                zx.Print("scroll?");
                zx.Lower = lower;
                zx.ForgetKeys();
                int k;
                while ((k = zx.NextKey()) < 0)
                {
                    zx.Cycle = ZxMachine.FrameStates;
                    await AmosFrameAsync(graphics, onGraphicsChanged, token);
                }
                zx.ClearLower();
                if (k is 'n' or 'N' or ' ' || zx.Break) throw new ZxError('D');
                at = zx.Print(text, at);
            }
            await Time((long)text.Length * ZxStatesPerChar);
        }

        switch (key)
        {
            case "ZXPRINT":
            {
                int stream = I(0);
                var text = Stream(1);
                zx.StartStatement();
                if (stream == 3)
                {
                    ZxPrinter(zx, text);
                    break;
                }
                if (stream is < 0 or > 3) throw new ZxError('O');
                bool lower = zx.Lower;
                zx.Lower = stream < 2;
                try { await Print(text); }
                finally { zx.Lower = lower; }
                break;
            }
            case "ZXINPUTSTART":
                zx.StartStatement();
                zx.ClearLower();
                zx.Lower = true;
                break;
            case "ZXINPUTSHOW":
                zx.Lower = true;
                zx.Print(Stream(0));
                break;
            case "ZXINPUT":
                await ZxInputAsync(zx, S(0), graphics, onGraphicsChanged, token);
                break;
            case "ZXINPUTEND":
                zx.ClearLower();
                zx.Lower = false;
                break;
            case "ZXCLS":
                zx.ClearAll();
                break;
            case "ZXCOLOUR":
                zx.Colour(I(0), I(1), temporary: false);
                break;
            case "ZXBORDER":
                zx.SetBorder(I(0));
                break;
            case "ZXPLOT":
                zx.StartStatement();
                zx.Print(S(0));
                zx.Plot(I(1), I(2));
                break;
            case "ZXDRAW":
                zx.StartStatement();
                zx.Print(S(0));
                if (parts.Count > 3) zx.DrawArc(D(1), D(2), D(3));
                else zx.Draw(I(1), I(2));
                await Time(Math.Max(Math.Abs(I(1)), Math.Abs(I(2))) * 200L);
                break;
            case "ZXCIRCLE":
                zx.StartStatement();
                zx.Print(S(0));
                zx.Circle(D(1), D(2), D(3));
                await Time((long)(D(3) * 1200));
                break;
            case "ZXBEEP":
            {
                double d = D(0), p = D(1);
                if (d < 0 || d > 10 || p < -60 || p > 69) throw new ZxError('B');
                if (d == 0) break;
                long states = (long)(d * ZxMachine.Clock);
                double hz = 440 * Math.Pow(2, (p - 9) / 12);
                zx.SoundChip().Tone(zx.Time, states, hz);
                await Time(states);
                break;
            }
            case "ZXPAUSE":
            {
                // PAUSE n: n frames, or until a key is pressed (PAUSE 0: only that)
                int n = I(0);
                if (n < 0 || n > 65535) throw new ZxError('B');
                zx.Ram[ZxMachine.Flags] &= unchecked((byte)~0x20);
                for (int f = 0; n == 0 || f < n; f++)
                {
                    zx.Cycle = ZxMachine.FrameStates;
                    await AmosFrameAsync(graphics, onGraphicsChanged, token);
                    if (zx.Break) throw new ZxError('L');
                    if ((zx.Ram[ZxMachine.Flags] & 0x20) != 0) break;
                }
                break;
            }
            case "ZXPOKE":
                zx.Poke(I(0), I(1));
                break;
            case "ZXOUT":
            {
                int port = I(0), v = I(1);
                if (port < 0 || port > 65535 || v < 0 || v > 255) throw new ZxError('B');
                if ((port & 1) == 0)
                {
                    zx.SetBorder(v & 7);
                    zx.SoundChip().Level(zx.Time, v & 0x10);
                }
                break;
            }
            case "ZXRANDOMIZE":
                zx.Randomize(D(0));
                break;
            case "ZXSTOP":
                ZxReport(zx, ZxError.Report('9'), I(0));
                break;
            case "ZXEND":
            {
                int last = zx.LineNumbers.Length > 0 ? zx.LineNumbers[^1] : 0;
                ZxReport(zx, ZxError.Report('0'), last);
                break;
            }
            case "ZXSYNTAX":
                throw new ZxError('C');
            case "ZXCLEAR":
            {
                // CLEAR n: RAMTOP, under which the stack (and USR's code) goes
                int n = I(0);
                if (n >= 0)
                {
                    if (n < 23821 || n > 65535) throw new ZxError('M');
                    zx.Poke16(ZxMachine.RamTop, n);
                }
                break;
            }
            case "ZXUSR":
            {
                // USR n: the machine code runs, a frame at a time, until it returns to BASIC
                int k = I(0), address = I(1);
                zx.UsrStart(address);
                try
                {
                    while (!zx.UsrFrame()) await AmosFrameAsync(graphics, onGraphicsChanged, token);
                }
                catch (Exception) { zx.UsrStop(); throw; }
                zx.UsrResults[k] = zx.UsrValue;
                break;
            }
            case "ZXSAVE":
            {
                var name = S(0);
                if (name.Length == 0 || name.Length > 10) throw new ZxError('F');
                var folder = ResourceLoader.ProjectFolder ?? throw new ZxError('F', "Invalid file name (save the project first)");
                var safe = new string(name.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim();
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(folder, safe + ".tap"), ZxBasic.WriteTape(name, zx.ProgramText));
                break;
            }
            case "ZXVARS":
            {
                // The variables a program was saved with: from its tape, or from the program LOAD "" brought
                var name = S(0);
                byte[] bytes;
                if (name == "@") bytes = zx.LoadedVariables;
                else
                {
                    string path;
                    try { path = AmosPath(name); }
                    catch (Exception) { throw new ZxError('R', $"Tape loading error ({name} not found)"); }
                    var progs = ZxBasic.Programs(ZxBasic.ReadTape(System.IO.File.ReadAllBytes(path)));
                    bytes = progs.Count > 0 ? progs[0].Variables : Array.Empty<byte>();
                }
                ZxSetVariables(vars, ZxBasic.Variables(bytes));
                break;
            }
            case "ZXTAPE":
            {
                var name = S(0);
                string path;
                try { path = AmosPath(name); }
                catch (Exception) { throw new ZxError('R', $"Tape loading error ({name} not found)"); }
                zx.Tape = ZxBasic.ReadTape(System.IO.File.ReadAllBytes(path));
                zx.TapePosition = 0;
                break;
            }
            case "ZXLOAD":
            {
                // LOAD "name" SCREEN$ / CODE: the next block of bytes on the tape with that name
                var name = S(0);
                int kind = I(1), address = I(2);
                var tape = zx.Tape;
                if (kind == 0)
                {
                    // A program: it takes the place of this one, on the same Spectrum, and runs from its
                    // LINE if it was saved with one. The tape is searched from where it is, then from its start
                    for (int pass = 0; pass < 2; pass++)
                        for (int i = pass == 0 ? zx.TapePosition : 0; i + 1 < tape.Count; i++)
                        {
                            var h = tape[i];
                            if (!h.IsHeader || h.Type != 0 || tape[i + 1].IsHeader) continue;
                            if (name.Length > 0 && !h.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                            var prog = tape[i + 1].Data[..Math.Min(h.Param2, tape[i + 1].Data.Length)];
                            zx.TapePosition = i + 2;
                            var data = tape[i + 1].Data;
                            zx.LoadedVariables = data[Math.Min(h.Param2, data.Length)..];
                            var saved = ZxBasic.Variables(zx.LoadedVariables);
                            var head = "";
                            var arrays = saved.Where(v => v.Sizes != null).Select(v => $"{v.Name}({v.Sizes!.Length})").ToList();
                            if (arrays.Count > 0) head += $"' Spectrum arrays: {string.Join(", ", arrays)}\n";
                            if (saved.Count > 0) head += "' Spectrum variables: @\n";
                            var text = ZxDialect.Marker + "\n" + head + (h.Param1 < 10000 ? $"' Spectrum start: {h.Param1}\n" : "") + ZxBasic.Decode(prog);
                            await Time((long)prog.Length * 1500);
                            throw new C64ChainException(text, null) { Zx = zx };
                        }
                    throw new ZxError('R');
                }
                for (int i = zx.TapePosition; i + 1 < tape.Count; i++)
                {
                    var h = tape[i];
                    if (!h.IsHeader || h.Type != 3 || tape[i + 1].IsHeader) continue;
                    if (name.Length > 0 && !h.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                    var data = tape[i + 1].Data;
                    int at = kind == 1 ? 16384 : address >= 0 ? address : h.Param1;
                    int length = Math.Min(data.Length, h.Length);
                    for (int k = 0; k < length && at + k < 65536; k++) if (at + k >= 16384) zx.Ram[at + k] = data[k];
                    zx.TapePosition = i + 2;
                    await Time((long)length * 1500);
                    return;
                }
                throw new ZxError('R');
            }
            default:
                throw new Exception($"Spectrum mode does not know {key}");
        }
    }

    // The Spectrum's variables as Spectrum mode names them: a as Z_A, a$ as Z_A$, the array a() as
    // ZA_A, a string array's strings as ZA_A$ with their length in ZL_A (see ZxDialect)
    private static void ZxSetVariables(Dictionary<string, object> vars, List<ZxBasic.Variable> list)
    {
        foreach (var v in list)
        {
            var letter = v.Name.TrimEnd('$').ToUpperInvariant();
            if (v.Sizes == null)
            {
                if (v.IsString) vars["Z_" + letter + "$"] = v.Text;
                else vars["Z_" + letter] = v.Number;
                continue;
            }
            // Every place of the array, the last index the fastest
            int[] Index(int k, int[] sizes)
            {
                var idx = new int[sizes.Length];
                for (int d = sizes.Length - 1; d >= 0; d--) { idx[d] = k % sizes[d] + 1; k /= sizes[d]; }
                return idx;
            }
            if (!v.IsString)
            {
                var a = new AmosNumericArray(v.Sizes.Select(s => s + 1).ToArray());
                for (int k = 0; k < v.Numbers!.Length; k++) a.Set(v.Numbers[k], Index(k, v.Sizes));
                vars[AmosDialect.ArrayName("ZA_" + letter)] = a;
                continue;
            }
            int len = v.Sizes[^1];
            vars["ZL_" + letter] = (double)len;
            if (v.Sizes.Length == 1) { vars["ZA_" + letter + "$"] = v.Text; continue; }
            var outer = v.Sizes[..^1];
            var sa = new AmosStringArray(outer.Select(s => s + 1).ToArray());
            int count = outer.Aggregate(1, (x, y) => x * y);
            for (int k = 0; k < count; k++) sa.Set(v.Text.Substring(k * len, len), Index(k, outer));
            vars[AmosDialect.ArrayName("ZA_" + letter + "$")] = sa;
        }
    }

    // LPRINT: lines for the printer, written in the output window
    private static void ZxPrinter(ZxMachine zx, string text)
    {
        foreach (var ch in text)
        {
            int c = ch & 0xFF;
            if (c == 13) { zx.Printer?.Invoke(zx.PrinterLine.ToString()); zx.PrinterLine.Clear(); }
            else if (c == 6) zx.PrinterLine.Append(' ', 16 - zx.PrinterLine.Length % 16);
            else if (c is >= 32 and < 128) zx.PrinterLine.Append(c == 96 ? '£' : c == 127 ? '©' : (char)c);
            else if (c >= 165) zx.PrinterLine.Append(ZxBasic.Keywords[c - 165]).Append(' ');
        }
    }

    // INPUT: a line typed in the lower screen, with the cursor flashing; a string in quotes, a number
    // worked out (a number that is no number asks again)
    private static async Task ZxInputAsync(ZxMachine zx, string kind, AmosGraphics graphics, Action onGraphicsChanged, CancellationToken token)
    {
        zx.Lower = true;
        int startRow = zx.LowerRow, startCol = zx.LowerColumn;
        bool quotes = kind == "S";
        while (true)
        {
            zx.LowerRow = startRow; zx.LowerColumn = startCol;
            if (quotes) zx.Out('"');
            var sb = new StringBuilder();
            zx.ForgetKeys();
            zx.CursorShown = true;
            try
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    int k = zx.NextKey();
                    if (k < 0)
                    {
                        zx.Cycle = ZxMachine.FrameStates;
                        await AmosFrameAsync(graphics, onGraphicsChanged, token);
                        if (zx.Break) throw new ZxError('H');
                        continue;
                    }
                    if (k == 13) break;
                    if (k == 12)
                    {
                        // DELETE
                        if (sb.Length == 0) continue;
                        sb.Length--;
                        zx.LowerColumn = Math.Max(0, zx.LowerColumn - 1);
                        zx.Out(' ');
                        zx.LowerColumn = Math.Max(0, zx.LowerColumn - 1);
                        continue;
                    }
                    if (k is >= 32 and < 128 && sb.Length < 60)
                    {
                        sb.Append((char)k);
                        zx.Out(k);
                    }
                }
            }
            finally { zx.CursorShown = false; }
            if (quotes) zx.Out('"');
            if (kind != "N")
            {
                zx.InputItems = new List<object?> { sb.ToString() };
                return;
            }
            try
            {
                zx.InputItems = new List<object?> { ZxVal(sb.ToString()) };
                return;
            }
            catch (ZxError)
            {
                // Not a number: the line is wiped and typed again
                zx.LowerRow = startRow; zx.LowerColumn = startCol;
                for (int i = 0; i < sb.Length + 1; i++) zx.Out(' ');
            }
        }
    }
}
