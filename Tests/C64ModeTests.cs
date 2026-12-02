using System.IO;
using System.Linq;
using System.Text;
using Avalonia.Headless.XUnit;
using Xunit;

namespace AmosLikeBasic.Tests;

// C64 mode: Commodore 64 BASIC V2 programs run on the machinery of AMOS mode (C64Dialect, C64Basic,
// C64Machine, AmosRunner.C64Mode.cs)
public class C64ModeTests
{
    private static (RunResult Result, Dictionary<string, object> Vars) C64(string program, double seconds = 3)
    {
        DebugVariables? debug = null;
        var r = BasicRunner.Run(C64Dialect.Marker + "\n" + program, seconds, onStep: (_, d) => debug = d);
        var vars = debug?.Live != null ? new Dictionary<string, object>(debug.Live, StringComparer.OrdinalIgnoreCase) : new();
        return (r, vars);
    }

    private static double V(Dictionary<string, object> vars, string name) => Convert.ToDouble(vars[name]);

    private static C64Machine Machine => AmosRunner.Amos!.C64!;

    // The text on a row of the C64's screen, from its screen codes
    private static string Row(int row)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < 40; i++)
        {
            int sc = Machine.Ram[1024 + row * 40 + i] & 127;
            sb.Append(sc switch { 0 => '@', < 27 => (char)('A' + sc - 1), < 32 => '?', < 64 => (char)sc, _ => '#' });
        }
        return sb.ToString().TrimEnd();
    }

    [Fact]
    public void Lines_are_crunched_as_the_C64_crunches_them()
    {
        var t = C64Basic.Crunch("FORI=1TO10:?I:NEXT", petcat: false);
        Assert.Equal(new byte[] { 129, (byte)'I', 178, (byte)'1', 164, (byte)'1', (byte)'0', (byte)':', 153, (byte)'I', (byte)':', 130 }, t);
        // A keyword is found inside a name: SCORE holds OR
        var s = C64Basic.Crunch("score=1", petcat: true);
        Assert.Equal(new byte[] { (byte)'S', (byte)'C', 176, (byte)'E', 178, (byte)'1' }, s);
        // Not in strings, REM or DATA
        var q = C64Basic.Crunch("print \"for\":rem to:data and", petcat: true);
        Assert.Equal("print \"for\":rem to:data and", C64Basic.List(q));
    }

    [Fact]
    public void A_program_is_written_and_read_as_a_PRG_file()
    {
        var text = "10 print \"{clr}{red}hello\";a$\n20 for i=1 to 10:poke 1024+i,i:next\n30 goto 10\n";
        var prg = C64Basic.Encode(text);
        Assert.Equal(0x01, prg[0]);
        Assert.Equal(0x08, prg[1]);
        Assert.True(C64Basic.IsProgram(prg));
        Assert.Equal(text, C64Basic.Decode(prg));
        // Capitals in a listing in small letters are the shifted letters
        var shifted = C64Basic.Crunch("print \"Ab\"", petcat: true);
        Assert.Equal(new byte[] { 153, 32, 34, 193, 66, 34 }, shifted);
        Assert.Equal(new byte[] { 153, 32, 34, 65, 66, 34 }, C64Basic.Crunch("PRINT \"AB\"", petcat: false));
    }

    [Fact]
    public void Numbers_are_printed_as_on_the_C64()
    {
        Assert.Equal(" 5", C64Machine.Format(5));
        Assert.Equal("-5", C64Machine.Format(-5));
        Assert.Equal(" .5", C64Machine.Format(0.5));
        Assert.Equal(" .333333333", C64Machine.Format(1.0 / 3));
        Assert.Equal(" 33.3333333", C64Machine.Format(100.0 / 3));
        Assert.Equal(" 123456789", C64Machine.Format(123456789));
        Assert.Equal(" 1E+09", C64Machine.Format(1e9));
        Assert.Equal(" 2.14748365E+09", C64Machine.Format(2147483648));
        Assert.Equal(" .01", C64Machine.Format(0.01));
        Assert.Equal(" 1E-03", C64Machine.Format(0.001));
        Assert.Equal(" 0", C64Machine.Format(0));
        Assert.Equal(12.5, C64Machine.Val(" 12.5ABC"));
        Assert.Equal(1000, C64Machine.Val("1E3"));
        Assert.Equal(0, C64Machine.Val("A1"));
    }

    [AvaloniaFact]
    public void Print_writes_into_the_screen_memory_with_the_C64_s_rules()
    {
        var (r, _) = C64("""
            10 PRINT "{CLR}HELLO";5
            20 PRINT "A","B";
            30 PRINT TAB(12)"C"SPC(2)"D"
            40 PRINT -3;"{RVON}X{RVOF}Y"
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal("HELLO 5", Row(0));
        Assert.Equal("A         B C  D", Row(1));
        Assert.Equal("-3 XY", Row(2));
        Assert.Equal(24 | 128, Machine.Ram[1024 + 2 * 40 + 3]);   // X reversed
        Assert.Equal(25, Machine.Ram[1024 + 2 * 40 + 4]);
        Assert.Equal("READY.", Row(4));
    }

    [AvaloniaFact]
    public void Variables_are_known_by_two_letters_and_numbers_have_decimals()
    {
        var (r, v) = C64("""
            10 SCARY=5:SC=SC+1:A%=-7.5:B%=7.9:C=7/2
            20 N$="AB":NA$=N$+"C"
            30 T=(1=1):F=(1=2):X=5 AND 3:Y=NOT 1=2
            40 Q=2^3^2:M=-2^2
            50 D(3)=4:E$(2,2)="Z"
            60 DEF FN SQ(X)=X*X+1
            70 G=FN SQ(3)
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(6, V(v, "SC"));
        Assert.Equal(-8, V(v, "A__I"));     // A% takes INT's whole number
        Assert.Equal(7, V(v, "B__I"));
        Assert.Equal(3.5, V(v, "C"));
        Assert.Equal("AB", v["N$"]);
        Assert.Equal("ABC", v["NA$"]);
        Assert.Equal(-1, V(v, "T"));
        Assert.Equal(0, V(v, "F"));
        Assert.Equal(1, V(v, "X"));
        Assert.Equal(-1, V(v, "Y"));
        Assert.Equal(64, V(v, "Q"));         // ^ from left to right
        Assert.Equal(-4, V(v, "M"));
        Assert.Equal(10, V(v, "G"));
    }

    [AvaloniaFact]
    public void Every_name_of_two_letters_is_a_variable()
    {
        // All the names the C64 lets a program have (not those with a keyword in them)
        var names = new List<string>();
        for (char a = 'A'; a <= 'Z'; a++)
            foreach (var b in "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789".Prepend('\0'))
            {
                var n = b == '\0' ? a.ToString() : $"{a}{b}";
                if (n is "TI" or "ST") continue;
                if (C64Basic.Crunch(n, false).Any(t => t >= 128)) continue;
                names.Add(n);
            }
        var sb = new StringBuilder();
        int line = 10;
        for (int i = 0; i < names.Count; i += 20)
        {
            sb.Append(line).Append(' ').Append(string.Join(":", names.Skip(i).Take(20).Select((n, k) => $"{n}={i + k}:{n}$=\"{n}\""))).Append('\n');
            line += 10;
        }
        var (r, v) = C64(sb.ToString(), 10);
        Assert.True(r.Errors.Count == 0, r.Describe());
        for (int i = 0; i < names.Count; i++)
        {
            var key = v.Keys.FirstOrDefault(k => k.TrimEnd('_') == names[i]);
            Assert.True(key != null, "no variable " + names[i]);
            Assert.Equal(i, V(v, key!));
        }
    }

    [AvaloniaFact]
    public void Goto_gosub_on_and_loops_go_as_on_the_C64()
    {
        var (r, v) = C64("""
            10 A=0:B=0:C=0
            20 FOR I=1 TO 3:FOR J=1 TO 2:C=C+1:NEXT J,I
            30 FOR K=1 TO 10:IF K<5 THEN NEXT
            40 GOSUB 100:IF A<3 GOTO 40
            50 ON A-1 GOTO 60,70
            60 B=99
            70 FOR L=1 TO 5:IF L=3 THEN 90
            80 NEXT
            90 FOR L=1 TO 2:NEXT:READ X,Y$,Z$:RESTORE:READ W
            95 END
            100 A=A+1:RETURN
            200 DATA 12, HELLO THERE ,"A,B"
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(6, V(v, "C"));
        Assert.Equal(5, V(v, "K"));
        Assert.Equal(3, V(v, "A"));
        Assert.Equal(0, V(v, "B"));
        Assert.Equal(12, V(v, "X"));
        Assert.Equal("HELLO THERE ", v["Y$"]);
        Assert.Equal("A,B", v["Z$"]);
        Assert.Equal(12, V(v, "W"));
    }

    [AvaloniaFact]
    public void Poke_shows_on_the_screen_with_its_border_colours_and_sprites()
    {
        var (r, v) = C64("""
            10 POKE 53280,2:POKE 53281,0:PRINT "{CLR}"
            20 POKE 1024,1:POKE 55296,7
            30 FOR I=0 TO 62:POKE 832+I,255:NEXT
            40 POKE 2040,13:POKE 53287,5:POKE 53248,24+80:POKE 53249,50+80:POKE 53269,1
            50 POKE 2041,13:POKE 53288,6:POKE 53250,24+90:POKE 53251,50+85:POKE 53269,3
            60 X=PEEK(53278):Y=PEEK(53278):B=PEEK(53280)AND15
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        var px = new byte[C64Machine.Width * C64Machine.Height];
        Machine.Render(px);
        int At(int x, int y) => px[(C64Machine.Top + y) * C64Machine.Width + C64Machine.Left + x];
        Assert.Equal(2, px[0]);                   // the border
        Assert.Equal(0, At(100, 150));            // the background
        // The A at the top left, in yellow
        var a = Enumerable.Range(0, 8).Select(y => Enumerable.Range(0, 8).Count(x => At(x, y) == 7)).Sum();
        Assert.True(a > 10, "the A was not drawn");
        Assert.Equal(5, At(85, 85));              // sprite 0
        Assert.Equal(6, At(110, 103));            // sprite 1, where sprite 0 is not
        Assert.Equal(5, At(95, 90));              // sprite 0 is in front of sprite 1
        Assert.Equal(3, V(v, "X") );              // they hit each other
        Assert.Equal(2, V(v, "B"));
    }

    [AvaloniaFact]
    public void Input_and_get_read_the_keyboard_buffer()
    {
        // The keys a program puts in the keyboard buffer are typed, as on the C64
        var (r, v) = C64("""
            10 POKE 631,52:POKE 632,50:POKE 633,44:POKE 634,72:POKE 635,73:POKE 636,13:POKE 198,6
            20 INPUT "NUMBER";A,B$
            30 POKE 631,88:POKE 198,1:GET C$:GET D$
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(42, V(v, "A"));
        Assert.Equal("HI", v["B$"]);
        Assert.Equal("X", v["C$"]);
        Assert.Equal("", v["D$"]);
        Assert.Equal("NUMBER? 42,HI", Row(0));
    }

    [AvaloniaFact]
    public void A_delay_loop_takes_as_long_as_on_the_C64()
    {
        var (r, _) = C64("""
            10 T=TI
            20 FOR I=1 TO 500:NEXT
            30 E=TI-T
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        // 500 empty loops: about half a second, 25 frames
        Assert.InRange(Machine.Frames, 18, 35);
    }

    [AvaloniaFact]
    public void Sys_runs_machine_code_on_the_6510()
    {
        // LDA #5 : STA $D020 : LDA #65 : JSR $FFD2 : INC $C100 : LDX $030D : STX $C101 : RTS
        var (r, v) = C64("""
            10 FOR I=0 TO 19:READ B:POKE 49152+I,B:NEXT
            20 PRINT "{CLR}";:POKE 781,9:SYS 49152:X=PEEK(49409):C=PEEK(49408)
            30 DATA 169,5,141,32,208,169,65,32,210,255,238,0,193,174,13,3,142,1,193,96
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(5, Machine.Vic[0x20]);
        Assert.Equal(9, V(v, "X"));
        Assert.Equal(1, V(v, "C"));
        Assert.Equal("A", Row(0));
    }

    [AvaloniaFact]
    public void The_machine_code_of_a_PRG_runs_after_its_SYS()
    {
        var dir = Path.Combine(Path.GetTempPath(), "c64-mc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var old = ResourceLoader.ProjectFolder;
        try
        {
            var prg = C64Basic.Encode("10 SYS2061\n").ToList();
            prg.AddRange(new byte[] { 0xA9, 0x07, 0x8D, 0x20, 0xD0, 0x60 }.Concat(Enumerable.Repeat((byte)0xEA, 20)));
            File.WriteAllBytes(Path.Combine(dir, "MC.PRG"), prg.ToArray());
            ResourceLoader.ProjectFolder = dir;
            var r = BasicRunner.Run(AmosImport.ReadProgram(Path.Combine(dir, "MC.PRG")), 2);
            Assert.True(r.Errors.Count == 0, r.Describe());
            Assert.Equal(7, Machine.Vic[0x20]);
        }
        finally { ResourceLoader.ProjectFolder = old; Directory.Delete(dir, true); }
    }

    // The colour of the left border at a raster line
    private static int BorderAt(byte[] px, int rasterLine) => px[(rasterLine - 16) * C64Machine.Width + 2];

    private static C64Machine WithCode(int address, params byte[] code)
    {
        var m = new C64Machine();
        code.CopyTo(m.Ram, address);
        return m;
    }

    [Fact]
    public void Machine_code_that_waits_for_raster_lines_splits_the_border()
    {
        // Wait for line 100, red border; wait for line 200, black; again
        var m = WithCode(0xC000,
            0x78, 0xA9, 0x64, 0xCD, 0x12, 0xD0, 0xD0, 0xFB, 0xA9, 0x02, 0x8D, 0x20, 0xD0,
            0xA9, 0xC8, 0xCD, 0x12, 0xD0, 0xD0, 0xFB, 0xA9, 0x00, 0x8D, 0x20, 0xD0, 0x4C, 0x01, 0xC0);
        m.SysStart(0xC000);
        for (int f = 0; f < 4; f++) { Assert.False(m.SysFrame()); m.Frame(null, 0); }
        var px = new byte[C64Machine.Width * C64Machine.Height];
        m.Render(px);
        Assert.Equal(0, BorderAt(px, 60));
        Assert.Equal(2, BorderAt(px, 101));
        Assert.Equal(2, BorderAt(px, 199));
        Assert.Equal(0, BorderAt(px, 202));
    }

    [Fact]
    public void A_raster_interrupt_left_running_splits_the_border_every_frame()
    {
        var m = WithCode(0xC000,
            0x78, 0xA9, 0x7F, 0x8D, 0x0D, 0xDC, 0xA9, 0x40, 0x8D, 0x14, 0x03, 0xA9, 0xC0, 0x8D, 0x15, 0x03,
            0xA9, 0x64, 0x8D, 0x12, 0xD0, 0xAD, 0x11, 0xD0, 0x29, 0x7F, 0x8D, 0x11, 0xD0,
            0xA9, 0x01, 0x8D, 0x1A, 0xD0, 0x58, 0x60);
        // The interrupt: at line 100 red and the next at 150, there black and the next at 100
        new byte[]
        {
            0xAD, 0x12, 0xD0, 0xC9, 0x96, 0xB0, 0x0D, 0xA9, 0x02, 0x8D, 0x20, 0xD0, 0xA9, 0x96, 0x8D, 0x12, 0xD0,
            0x4C, 0x5E, 0xC0, 0xA9, 0x00, 0x8D, 0x20, 0xD0, 0xA9, 0x64, 0x8D, 0x12, 0xD0,
            0xA9, 0x01, 0x8D, 0x19, 0xD0, 0x4C, 0x81, 0xEA,
        }.CopyTo(m.Ram, 0xC040);
        m.SysStart(0xC000);
        Assert.True(m.SysFrame());
        Assert.True(m.Enter());
        try { for (int i = 0; i < 4000; i++) m.RunSample(); }
        finally { m.Exit(); }
        var px = new byte[C64Machine.Width * C64Machine.Height];
        m.Render(px);
        Assert.Equal(0, BorderAt(px, 60));
        Assert.Equal(2, BorderAt(px, 120));
        Assert.Equal(0, BorderAt(px, 180));
    }

    [Fact]
    public void A_raster_interrupt_that_moves_its_line_down_splits_at_every_line()
    {
        // The interrupt sets the border from a table and $D012 to the next line: 100, 200, 250, round
        var m = WithCode(0xC000,
            0x78, 0xA9, 0x7F, 0x8D, 0x0D, 0xDC, 0xA9, 0x40, 0x8D, 0x14, 0x03, 0xA9, 0xC0, 0x8D, 0x15, 0x03,
            0xA9, 0x64, 0x8D, 0x12, 0xD0, 0xAD, 0x11, 0xD0, 0x29, 0x7F, 0x8D, 0x11, 0xD0,
            0xA9, 0x01, 0x8D, 0x1A, 0xD0, 0x58, 0x60);
        new byte[]
        {
            0xAE, 0xF0, 0xC0, 0xBD, 0x00, 0xC1, 0x8D, 0x20, 0xD0, 0xE8, 0xE0, 0x03, 0xD0, 0x02, 0xA2, 0x00,
            0x8E, 0xF0, 0xC0, 0xBD, 0x10, 0xC1, 0x8D, 0x12, 0xD0, 0xA9, 0xFF, 0x8D, 0x19, 0xD0, 0x4C, 0x81, 0xEA,
        }.CopyTo(m.Ram, 0xC040);
        new byte[] { 1, 2, 3 }.CopyTo(m.Ram, 0xC100);
        new byte[] { 100, 200, 250 }.CopyTo(m.Ram, 0xC110);
        m.SysStart(0xC000);
        Assert.True(m.SysFrame());
        Assert.True(m.Enter());
        try { for (int i = 0; i < 4000; i++) m.RunSample(); }
        finally { m.Exit(); }
        var px = new byte[C64Machine.Width * C64Machine.Height];
        m.Render(px);
        Assert.Equal(3, BorderAt(px, 60));
        Assert.Equal(1, BorderAt(px, 120));
        Assert.Equal(1, BorderAt(px, 199));
        Assert.Equal(2, BorderAt(px, 220));
        Assert.Equal(2, BorderAt(px, 249));
        Assert.Equal(3, BorderAt(px, 253));
        Assert.Equal(3, BorderAt(px, 280));
    }

    [AvaloniaFact]
    public void Border_colours_poked_by_BASIC_show_as_bands()
    {
        var (r, _) = C64("10 POKE 53280,1:POKE 53280,2:GOTO 10", 1);
        Assert.True(r.Errors.Count == 0, r.Describe());
        var px = new byte[C64Machine.Width * C64Machine.Height];
        Machine.Render(px);
        var colours = Enumerable.Range(20, 260).Select(l => BorderAt(px, l)).Distinct().ToList();
        Assert.Contains(1, colours);
        Assert.Contains(2, colours);
    }

    [AvaloniaFact]
    public void Poking_the_SID_plays_it()
    {
        var (r, _) = C64("""
            10 S=54272:POKE S+24,15:POKE S+5,9:POKE S+6,0
            20 POKE S+1,25:POKE S,177:POKE S+4,33
            30 FOR T=1 TO 50:NEXT:POKE S+4,32
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.NotNull(Machine.Sound);
    }

    // A program run with the drive's folder (8) as a new, empty folder of its own
    private static (RunResult Result, Dictionary<string, object> Vars) OnDisk(string dir, string program, double seconds = 3)
    {
        var old = ResourceLoader.ProjectFolder;
        try
        {
            ResourceLoader.ProjectFolder = dir;
            return C64(program, seconds);
        }
        finally { ResourceLoader.ProjectFolder = old; }
    }

    private static string NewFolder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "c64-disk-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [AvaloniaFact]
    public void Files_are_written_and_read_on_the_disk_with_its_status()
    {
        var dir = NewFolder();
        try
        {
            var (r, v) = OnDisk(dir, """
                10 OPEN 2,8,2,"0:DATA,S,W"
                20 PRINT#2,"HELLO":PRINT#2,42;",";"X"
                30 CLOSE 2
                40 OPEN 2,8,2,"DATA,S,R":INPUT#2,A$:INPUT#2,N,B$:X1=ST:CLOSE 2
                50 OPEN 3,8,3,"DA*":GET#3,C$:CLOSE 3
                60 OPEN 15,8,15:INPUT#15,X2,E$,X3,X4:CLOSE 15
                70 OPEN 4,8,4,"DATA,S,W":CLOSE 4
                80 OPEN 15,8,15:INPUT#15,X5:CLOSE 15
                90 OPEN 1,8,1,"OUT,S,W":CMD 1:PRINT "AB";:PRINT#1:CLOSE 1
                100 OPEN 15,8,15,"S0:DATA":INPUT#15,X6:CLOSE 15
                110 OPEN 5,8,5,"MISSING":GET#5,M$:X7=ST:CLOSE 5
                120 OPEN 6,4:PRINT#6,"ON PAPER":CLOSE 6
                """);
            Assert.True(r.Errors.Count == 0, r.Describe());
            Assert.Equal("HELLO", v["A$"]);
            Assert.Equal(42, V(v, "N"));
            Assert.Equal("X", v["B$"]);
            Assert.Equal(64, V(v, "X1"));          // the end of the file
            Assert.Equal("H", v["C$"]);
            Assert.Equal(0, V(v, "X2"));
            Assert.Equal("OK", v["E$"]);
            Assert.Equal(63, V(v, "X5"));          // FILE EXISTS: written over only with @
            Assert.Equal(1, V(v, "X6"));           // FILES SCRATCHED
            Assert.False(File.Exists(Path.Combine(dir, "DATA.seq")));
            Assert.Equal("AB\r", Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(dir, "OUT.seq"))));
            Assert.Equal(66, V(v, "X7"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [AvaloniaFact]
    public void Load_in_a_program_runs_the_next_one_or_puts_its_bytes_in_memory()
    {
        var dir = NewFolder();
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "NEXT.prg"), C64Basic.Encode("10 Z=Y+1:POKE 1024,Z\n"));
            File.WriteAllBytes(Path.Combine(dir, "CODE.prg"), new byte[] { 0x00, 0xC0, 1, 2, 3 });
            // LOAD "CODE",8,1 puts it at $C000 and the program starts again, with its variables
            var (r, v) = OnDisk(dir, """
                10 IF L=0 THEN L=1:LOAD "CODE",8,1
                20 X=PEEK(49152)+PEEK(49154)
                """);
            Assert.True(r.Errors.Count == 0, r.Describe());
            Assert.Equal(4, V(v, "X"));
            Assert.Equal(1, V(v, "L"));

            // A BASIC program runs in this one's place, and has its variables
            (r, v) = OnDisk(dir, "10 Y=5:LOAD \"NEXT\",8\n20 POKE 1024,99\n");
            Assert.True(r.Errors.Count == 0, r.Describe());
            Assert.Equal(6, V(v, "Z"));
            Assert.Equal(6, Machine.Ram[1024]);

            (r, _) = OnDisk(dir, "10 LOAD \"NOTHERE\",8\n");
            Assert.Contains(r.Errors, e => e.Contains("FILE NOT FOUND"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [AvaloniaFact]
    public void Save_and_verify_write_the_program_as_a_PRG()
    {
        var dir = NewFolder();
        try
        {
            var (r, v) = OnDisk(dir, """
                10 SAVE "ME",8:VERIFY "ME",8
                20 SAVE "ME",8:OPEN 15,8,15:INPUT#15,X1:CLOSE 15
                30 SAVE "@0:ME",8:OPEN 15,8,15:INPUT#15,X2:CLOSE 15
                40 OPEN 1,8,0,"$":GET#1,A$,B$:CLOSE 1
                """);
            Assert.True(r.Errors.Count == 0, r.Describe());
            var saved = C64Basic.Decode(File.ReadAllBytes(Path.Combine(dir, "ME.prg")));
            Assert.StartsWith("10 SAVE \"ME\",8:VERIFY \"ME\",8", saved, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(63, V(v, "X1"));
            Assert.Equal(0, V(v, "X2"));
            Assert.Equal(1.0, (double)((string)v["A$"])[0]);   // the directory as a program at $0401
            Assert.Equal(4.0, (double)((string)v["B$"])[0]);
        }
        finally { Directory.Delete(dir, true); }
    }

    [AvaloniaFact]
    public void Blocks_of_the_disk_are_read_and_written_through_a_buffer()
    {
        var dir = NewFolder();
        try
        {
            File.WriteAllText(Path.Combine(dir, AdfDisk.DiskMarker), "MY DISK");
            File.WriteAllBytes(Path.Combine(dir, "GAME.prg"), new byte[] { 1, 8, 0, 0, 0 });
            var (r, v) = OnDisk(dir, """
                10 OPEN 15,8,15:OPEN 2,8,2,"#"
                20 PRINT#15,"U1:2 0 18 0":PRINT#15,"B-P:2 144":GET#2,A$,B$
                30 PRINT#15,"U1";2;0;18;1:PRINT#15,"B-P";2;5:N$="":FOR I=1 TO 4:GET#2,C$:N$=N$+C$:NEXT
                40 PRINT#15,"B-A:0 1 0":INPUT#15,E1
                50 PRINT#15,"B-P:2 0":PRINT#2,"SECRET";
                60 PRINT#15,"U2:2 0 1 0":INPUT#15,E2
                70 PRINT#15,"B-A:0 1 0":INPUT#15,E3,E$,T,S
                80 CLOSE 2:CLOSE 15
                90 OPEN 15,8,15:OPEN 3,8,3,"#":PRINT#15,"U1:3 0 1 0":X$="":FOR I=1 TO 6:GET#3,C$:X$=X$+C$:NEXT
                100 PRINT#15,"M-W"CHR$(0)CHR$(5)CHR$(2)CHR$(42)CHR$(100)
                110 PRINT#15,"M-R"CHR$(0)CHR$(5)CHR$(2):GET#15,M1$,M2$
                120 PRINT#15,"U1:3 0 41 0":INPUT#15,E4
                130 CLOSE 3:CLOSE 15
                """);
            Assert.True(r.Errors.Count == 0, r.Describe());
            Assert.Equal("MY", (string)v["A$"] + (string)v["B$"]);      // the disk's name in the BAM
            Assert.Equal("GAME", v["N$"]);                              // the first file of the directory
            Assert.Equal(0, V(v, "E1"));
            Assert.Equal(0, V(v, "E2"));
            Assert.Equal(65, V(v, "E3"));                               // NO BLOCK: it is used now
            Assert.Equal("NO BLOCK", v["E$"]);
            Assert.Equal(1, V(v, "T"));
            Assert.Equal(1, V(v, "S"));
            Assert.Equal("SECRET", v["X$"]);                            // kept in the folder
            Assert.True(File.Exists(Path.Combine(dir, C64Files.BlocksFile)));
            Assert.Equal(42, ((string)v["M1$"])[0]);
            Assert.Equal(100, C64Machine.ToPetscii(((string)v["M2$"])[0]));
            Assert.Equal(66, V(v, "E4"));                               // ILLEGAL TRACK OR SECTOR

            // The file is put around the block the program has
            var image = D64Disk.Build("X", [new D64Disk.Entry("BIG", "SEQ", new byte[254 * 30])], new HashSet<int> { D64Disk.Offset(17, 0) / 256 });
            Assert.Single(D64Disk.ReadFiles(image));
            Assert.Equal(254 * 30, D64Disk.ReadFiles(image)[0].Data.Length);
        }
        finally { Directory.Delete(dir, true); }
    }

    [AvaloniaFact]
    public void REL_files_keep_records_reached_with_P()
    {
        var dir = NewFolder();
        try
        {
            var (r, v) = OnDisk(dir, """
                10 OPEN 15,8,15:OPEN 2,8,2,"0:CARDS,L,"+CHR$(20)
                20 PRINT#15,"P"CHR$(98)CHR$(3)CHR$(0)CHR$(1):INPUT#15,E1
                30 PRINT#2,"THIRD"
                40 PRINT#15,"P"CHR$(98)CHR$(1)CHR$(0)CHR$(1):PRINT#2,"FIRST"
                50 PRINT#15,"P"CHR$(98)CHR$(3)CHR$(0)CHR$(1):INPUT#2,A$
                60 PRINT#15,"P"CHR$(98)CHR$(2)CHR$(0)CHR$(1):GET#2,B$:X1=ST
                70 PRINT#15,"P"CHR$(98)CHR$(9)CHR$(0)CHR$(1):INPUT#15,E2
                80 PRINT#15,"P"CHR$(98)CHR$(1)CHR$(0)CHR$(3):INPUT#2,C$
                90 CLOSE 2:CLOSE 15
                100 OPEN 15,8,15:OPEN 2,8,2,"CARDS"
                110 PRINT#15,"P"CHR$(98)CHR$(1)CHR$(0)CHR$(1):INPUT#2,D$
                120 CLOSE 2:CLOSE 15
                """);
            Assert.True(r.Errors.Count == 0, r.Describe());
            Assert.Equal(50, V(v, "E1"));                  // RECORD NOT PRESENT, until it is written
            Assert.Equal("THIRD", v["A$"]);
            Assert.Equal(255, C64Machine.ToPetscii(((string)v["B$"])[0]));   // an empty record
            Assert.Equal(64, V(v, "X1"));
            Assert.Equal(50, V(v, "E2"));
            Assert.Equal("RST", v["C$"]);                  // from its third byte
            Assert.Equal("FIRST", v["D$"]);                // opened again, without the length
            Assert.Equal(60, new FileInfo(Path.Combine(dir, "CARDS.rel")).Length);
            Assert.Contains("CARDS=20", File.ReadAllText(Path.Combine(dir, D64Disk.RecordsFile)));
        }
        finally { Directory.Delete(dir, true); }
    }

    [AvaloniaFact]
    public void USR_runs_machine_code_with_the_number_in_FAC1()
    {
        // JSR $B1AA (FAC1 to A/Y), ASL Y / ROL A, JSR $B391 (A/Y to FAC1), RTS: twice the number
        var (r, v) = C64("""
            10 FOR I=0 TO 11:READ B:POKE 49152+I,B:NEXT
            20 POKE 785,0:POKE 786,192
            30 X=USR(21):Y=USR(-7)
            40 Z=ASC(CHR$(100))
            50 DATA 32,170,177,72,152,10,168,104,42,76,145,179
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(42, V(v, "X"));
        Assert.Equal(-14, V(v, "Y"));
        Assert.Equal(100, V(v, "Z"));

        var (r2, _) = C64("10 X=USR(1)");
        Assert.Contains(r2.Errors, e => e.Contains("ILLEGAL QUANTITY"));

        var m = new C64Machine();
        foreach (var x in new[] { 1.0, -0.5, 3.14159265, 1e30, 123456789.0 })
        {
            m.SetMflpt(0x2000, x);
            Assert.Equal(x, m.GetMflpt(0x2000), Math.Abs(x) * 1e-9);
            m.SetFac(C64Machine.Fac1, x);
            Assert.Equal(x, m.GetFac(C64Machine.Fac1), Math.Abs(x) * 1e-9);
        }
    }

    [Fact]
    public void A_PRG_file_is_imported_in_C64_mode()
    {
        var dir = Path.Combine(Path.GetTempPath(), "c64-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "HELLO.PRG");
            File.WriteAllBytes(path, C64Basic.Encode("10 print \"hello\"\n20 goto 10\n"));
            var text = AmosImport.ReadProgram(path);
            Assert.True(C64Dialect.IsC64(text));
            Assert.Contains("10 print \"hello\"", text);
            var (data, ext, _) = AmosImport.Export(text, dir);
            Assert.Equal(".PRG", ext);
            Assert.Equal(File.ReadAllBytes(path), data);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_C64_listing_is_imported_in_C64_mode_and_machine_code_after_a_program_is_kept()
    {
        var dir = Path.Combine(Path.GetTempPath(), "c64-listing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var bas = Path.Combine(dir, "game.bas");
            File.WriteAllText(bas, "10 print \"{clr}\":poke 53280,0\n20 goto 10\n");
            Assert.True(C64Dialect.IsC64(AmosImport.ReadProgram(bas)));
            var stos = Path.Combine(dir, "game2.bas");
            File.WriteAllText(stos, "10 mode 0 : key off : curs off : hide\n20 ink 1 : bar 10,10 to 50,50\n");
            Assert.True(StosDialect.IsStos(AmosImport.ReadProgram(stos)));
            // A program that starts machine code put after it: the .PRG is put in memory as it runs
            var prg = C64Basic.Encode("10 SYS2061\n").ToList();
            prg.AddRange(new byte[] { 0xA9, 0x07, 0x8D, 0x20, 0xD0, 0x60 }.Concat(Enumerable.Repeat((byte)0xEA, 20)));
            Assert.Equal(2061, 0x0801 + prg.Count - 26 - 2);
            var path = Path.Combine(dir, "MC.PRG");
            File.WriteAllBytes(path, prg.ToArray());
            var text = AmosImport.ReadProgram(path);
            Assert.Contains("' C64 memory: MC.PRG", text);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_D64_disk_gives_its_files()
    {
        // A disk with one program: the directory on track 18, sector 1, the file on track 17, sector 0
        var d = new byte[174848];
        int Off(int t, int s) { int o = 0; for (int k = 1; k < t; k++) o += k <= 17 ? 21 : k <= 24 ? 19 : k <= 30 ? 18 : 17; return (o + s) * 256; }
        int bam = Off(18, 0);
        var name = Encoding.ASCII.GetBytes("TEST DISK");
        for (int i = 0; i < 16; i++) d[bam + 0x90 + i] = i < name.Length ? name[i] : (byte)0xA0;
        int dir = Off(18, 1);
        d[dir] = 0; d[dir + 1] = 0xFF;
        d[dir + 2] = 0x82; d[dir + 3] = 17; d[dir + 4] = 0;
        var fname = Encoding.ASCII.GetBytes("HELLO");
        for (int i = 0; i < 16; i++) d[dir + 5 + i] = i < fname.Length ? fname[i] : (byte)0xA0;
        var prg = C64Basic.Encode("10 print \"hi\"\n");
        int f = Off(17, 0);
        d[f] = 0; d[f + 1] = (byte)(prg.Length + 1);
        prg.CopyTo(d, f + 2);
        var files = D64Disk.ReadFiles(d);
        Assert.Single(files);
        Assert.Equal("HELLO", files[0].Name);
        Assert.Equal("PRG", files[0].Type);
        Assert.Equal(prg, files[0].Data);
        Assert.Equal("TEST DISK", D64Disk.DiskName(d));
    }

    [Fact]
    public void The_character_rom_has_the_C64_s_letters()
    {
        // Screen code 1 is A in the first set and a in the second
        var a = C64Font.Rom.Skip(8).Take(8).ToArray();
        Assert.Equal(new byte[] { 0x18, 0x3C, 0x66, 0x7E, 0x66, 0x66, 0x66, 0x00 }, a);
        var small = C64Font.Rom.Skip(2048 + 8).Take(8).ToArray();
        Assert.Equal(new byte[] { 0x00, 0x00, 0x3C, 0x06, 0x3E, 0x66, 0x3E, 0x00 }, small);
        // 128 – 255 reversed
        Assert.Equal(0xE7, C64Font.Rom[129 * 8]);
    }
}
