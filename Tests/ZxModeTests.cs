using System.Text;
using Avalonia.Headless.XUnit;

namespace AmosLikeBasic.Tests;

// Spectrum mode: ZX Spectrum BASIC programs run on the machinery of AMOS mode (ZxDialect, ZxBasic,
// ZxMachine, AmosRunner.ZxMode.cs)
public class ZxModeTests
{
    private static (RunResult Result, Dictionary<string, object> Vars) Zx(string program, double seconds = 3, IReadOnlyCollection<string>? keys = null)
    {
        DebugVariables? debug = null;
        var r = BasicRunner.Run(ZxDialect.Marker + "\n" + program, seconds, keysDown: keys, onStep: (_, d) => debug = d);
        var vars = debug?.Live != null ? new Dictionary<string, object>(debug.Live, StringComparer.OrdinalIgnoreCase) : new();
        return (r, vars);
    }

    private static double V(Dictionary<string, object> vars, string name) => Convert.ToDouble(vars["Z_" + name]);
    private static string S(Dictionary<string, object> vars, string name) => (string)vars["Z_" + name];

    private static ZxMachine Machine => AmosRunner.Amos!.Zx!;

    // The text on a row of the screen, read back from its pixels with the font
    private static string Row(int row)
    {
        var sb = new StringBuilder();
        for (int c = 0; c < 32; c++)
        {
            var ch = Machine.ScreenChar(row, c);
            sb.Append(ch.Length == 0 ? '?' : ch[0]);
        }
        return sb.ToString().TrimEnd();
    }

    [Fact]
    public void Lines_are_tokenized_as_the_Spectrum_keeps_them()
    {
        var t = ZxBasic.Tokenize("FOR i=1 TO 10: PRINT AT 5,3;\"hi\": NEXT i");
        Assert.Equal(ZxBasic.Token("FOR"), t[0]);
        Assert.Contains(ZxBasic.Token("TO"), t);
        Assert.Contains(ZxBasic.Token("AT"), t);
        Assert.Equal("FOR i=1 TO 10: PRINT AT 5,3;\"hi\": NEXT i", ZxBasic.List(t));
        // GOTO and GO TO are one keyword; a keyword inside a name is not one
        Assert.Equal(ZxBasic.Token("GO TO"), ZxBasic.Tokenize("GOTO 10")[0]);
        Assert.DoesNotContain(ZxBasic.Token("TO"), ZxBasic.Tokenize("LET total=1"));
    }

    [Fact]
    public void A_program_goes_on_a_tape_and_comes_back()
    {
        var text = "10 PRINT \"\\a\\::£\";1.5\n20 GO TO 10\n";
        var tap = ZxBasic.WriteTape("prog", text, 10);
        var blocks = ZxBasic.ReadTape(tap);
        Assert.Equal(2, blocks.Count);
        Assert.Equal("prog", blocks[0].Name);
        var progs = ZxBasic.Programs(blocks);
        Assert.Single(progs);
        Assert.Equal(10, progs[0].Start);
        Assert.Equal(text, ZxBasic.Decode(progs[0].Program));
        // The numbers have their five bytes after their digits
        var prog = progs[0].Program;
        int mark = Array.IndexOf(prog, ZxBasic.NumberMark);
        Assert.Equal(1.5, ZxBasic.FromFloat(prog, mark + 1));
    }

    [Fact]
    public void Numbers_are_printed_as_the_Spectrum_prints_them()
    {
        Assert.Equal(".33333333", ZxMachine.Format(1.0 / 3));
        Assert.Equal("-5", ZxMachine.Format(-5));
        Assert.Equal("1E+10", ZxMachine.Format(1e10));
        Assert.Equal("4.2949673E+9", ZxMachine.Format(4294967296));
        Assert.Equal("99999999", ZxMachine.Format(99999999));
        Assert.Equal(".0001", ZxMachine.Format(0.0001));
        Assert.Equal("1E-6", ZxMachine.Format(0.000001));
    }

    [AvaloniaFact]
    public void A_program_prints_on_the_screen()
    {
        var (r, v) = Zx("""
            10 LET a=7: LET high score=a*6
            20 PRINT "Hello";high score
            30 PRINT AT 5,3;"There"
            40 LET b$="Spectrum": PRINT b$(1 TO 4)
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(42, V(v, "HIGHSCORE"));
        Assert.Equal("Hello42", Row(0));
        Assert.Equal("   There", Row(5));
        Assert.Equal("Spec", Row(6));
    }

    [AvaloniaFact]
    public void True_is_one_and_AND_OR_work_as_on_the_Spectrum()
    {
        var (r, v) = Zx("""
            10 LET a=(3>2): LET b=(3<2)
            20 LET c=5 AND 1: LET d=5 AND 0: LET e=0 OR 7: LET f=NOT 0
            30 LET g$="yes" AND 1: LET h$="no" AND 0
            40 LET x=SIN PI/2*2: LET y=SQR 16+1: LET z=-2^2
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(1, V(v, "A"));
        Assert.Equal(0, V(v, "B"));
        Assert.Equal(5, V(v, "C"));
        Assert.Equal(0, V(v, "D"));
        Assert.Equal(1, V(v, "E"));
        Assert.Equal(1, V(v, "F"));
        Assert.Equal("yes", S(v, "G$"));
        Assert.Equal("", S(v, "H$"));
        Assert.Equal(0, V(v, "X"), 6);        // SIN takes PI only: (SIN PI)/2*2
        Assert.Equal(5, V(v, "Y"));
        Assert.Equal(-4, V(v, "Z"));
    }

    [AvaloniaFact]
    public void Arrays_count_from_one_and_string_arrays_have_strings_of_their_length()
    {
        var (r, v) = Zx("""
            10 DIM a(5): LET a(5)=9: LET s=a(5)+a(1)
            20 DIM n$(3,4): LET n$(2)="abcdefg": LET x$=n$(2): LET y$=n$(1): LET n$(3,2)="Z": LET z$=n$(3)
            30 LET t$="hello": LET t$(2 TO 3)="EY": LET u$=t$( TO 2)+t$(5)
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(9, V(v, "S"));
        Assert.Equal("abcd", S(v, "X$"));
        Assert.Equal("    ", S(v, "Y$"));
        Assert.Equal(" Z  ", S(v, "Z$"));
        Assert.Equal("hE" + "o", S(v, "U$"));
    }

    [AvaloniaFact]
    public void GO_TO_a_line_that_is_not_there_goes_to_the_next()
    {
        var (r, v) = Zx("""
            10 LET n=0
            20 GO SUB 95: GO TO 45
            30 LET n=n+100
            50 LET n=n+1: GO TO 2*35
            70 STOP
            100 LET n=n+10: RETURN
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(11, V(v, "N"));
        Assert.Contains("9 STOP statement", Row(22) + Row(23));
    }

    [AvaloniaFact]
    public void DEF_FN_and_READ_DATA_RESTORE()
    {
        var (r, v) = Zx("""
            10 DEF FN m(x,y)=x*10+y
            20 READ a,b$: RESTORE 100: READ c
            30 LET d=FN m(a,c)
            90 DATA 4,"four"
            100 DATA 7
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(4, V(v, "A"));
        Assert.Equal("four", S(v, "B$"));
        Assert.Equal(7, V(v, "C"));
        Assert.Equal(47, V(v, "D"));
    }

    [AvaloniaFact]
    public void Colours_and_attributes()
    {
        var (r, v) = Zx("""
            10 PAPER 1: INK 6: CLS
            20 PRINT AT 0,0;"A"; INK 2; BRIGHT 1;"B";"C"
            30 LET a=ATTR (0,0): LET b=ATTR (0,1): LET c=ATTR (0,2)
            40 BORDER 2
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(1 * 8 + 6, V(v, "A"));
        Assert.Equal(64 + 8 + 2, V(v, "B"));
        Assert.Equal(64 + 8 + 2, V(v, "C"));
        Assert.Equal(2, Machine.Border);
    }

    [AvaloniaFact]
    public void PLOT_DRAW_CIRCLE_and_POINT()
    {
        var (r, v) = Zx("""
            10 PLOT 0,0: DRAW 255,175
            20 LET a=POINT (0,0): LET b=POINT (255,175): LET c=POINT (128,88): LET d=POINT (10,100)
            30 CIRCLE 128,88,40: LET e=POINT (168,88)
            40 LET x=PEEK 23677: LET y=PEEK 23678
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(1, V(v, "A"));
        Assert.Equal(1, V(v, "B"));
        Assert.Equal(0, V(v, "D"));
        Assert.Equal(1, V(v, "E"));
        Assert.Equal(168, V(v, "X"));
        Assert.Equal(88, V(v, "Y"));
    }

    [AvaloniaFact]
    public void Errors_are_reported_as_the_Spectrum_reports_them()
    {
        var (r, _) = Zx("""
            10 PRINT "x"
            20 PRINT 1/0
            """);
        Assert.True(r.Errors.Concat(r.Prints).Any(e => e.Contains("6 Number too big")), r.Describe());
        Assert.True((Row(22) + Row(23)).Contains("6 Number too big, 20:1"), Row(22) + "|" + Row(23));
    }

    [AvaloniaFact]
    public void The_screen_fills_and_asks_scroll()
    {
        var (r, _) = Zx("""
            10 FOR i=1 TO 30: PRINT i: NEXT i
            """, 4);
        Assert.Equal("scroll?", Row(22));
        Assert.False(r.Completed);
    }

    [AvaloniaFact]
    public void POKE_23692_lets_it_scroll_on()
    {
        var (r, _) = Zx("""
            10 FOR i=1 TO 30: POKE 23692,255: PRINT i: NEXT i
            """, 8);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal("30", Row(21));
    }

    [AvaloniaFact]
    public void User_defined_graphics()
    {
        var (r, v) = Zx("""
            10 FOR i=0 TO 7: POKE USR "a"+i,BIN 10101010: NEXT i
            20 PRINT "\a": LET a=PEEK 16384: LET u=USR "a"
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(0b10101010, V(v, "A"));
        Assert.Equal(65368, V(v, "U"));
    }

    [AvaloniaFact]
    public void RND_follows_the_Spectrums_sequence()
    {
        var (r, v) = Zx("""
            10 RANDOMIZE 1: LET a=RND: LET b=RND
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        // SEED 1: (1+1)*75 mod 65537 - 1 = 149, then (150*75) mod 65537 - 1 = 11249
        Assert.Equal(149 / 65536.0, V(v, "A"), 9);
        Assert.Equal(11249 / 65536.0, V(v, "B"), 9);
    }

    [AvaloniaFact]
    public void A_delay_loop_takes_as_long_as_on_the_Spectrum()
    {
        var (r, _) = Zx("""
            10 FOR k=1 TO 100: NEXT k
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        // 100 empty loops: about 0.44 seconds, 22 frames
        Assert.InRange(Machine.Frames, 15, 35);
    }

    [AvaloniaFact]
    public void INKEY_and_the_keyboards_half_rows()
    {
        var (r, v) = Zx("""
            10 PAUSE 2: LET k$=INKEY$: LET a=IN 64510: LET b=IN 65022
            """, 3, new[] { "Q" });
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal("q", S(v, "K$"));
        Assert.Equal(0xA0 | 0x1E, V(v, "A"));   // Q is bit 0 of the row Q W E R T
        Assert.Equal(0xBF, V(v, "B"));
    }

    [AvaloniaFact]
    public void BEEP_plays_and_takes_its_time()
    {
        var (r, _) = Zx("""
            10 BEEP .5,0: BEEP .5,12
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.NotNull(Machine.Sound);
        Assert.InRange(Machine.Frames, 48, 60);
    }

    [AvaloniaFact]
    public void A_stream_can_change_in_a_PRINT()
    {
        var (r, _) = Zx("""
            10 PRINT AT 3,0;"up";#0;AT 1,2;"down";: PAUSE 0
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal("up", Row(3));
        Assert.True(Row(23).StartsWith("  down"), Row(22) + "|" + Row(23) + "|" + r.Describe());
    }

    [AvaloniaFact]
    public void NEXT_finds_its_loop_by_its_variable()
    {
        var (r, v) = Zx("""
            10 LET n=0
            20 FOR i=1 TO 3
            30 FOR j=1 TO 10
            40 IF j=2 THEN GO TO 60
            50 NEXT j
            60 LET n=n+1: NEXT i
            70 NEXT i
            80 LET ink=5: LET rnd=2: LET t=ink+rnd
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        // The inner loop left with GO TO; NEXT i after the loop has ended only counts on
        Assert.Equal(3, V(v, "N"));
        Assert.Equal(5, V(v, "I"));
        Assert.Equal(7, V(v, "T"));
    }

    [Fact]
    public void A_tapes_program_starts_at_its_LINE_and_DATA_sums_are_worked_out()
    {
        var tap = ZxBasic.WriteTape("prog", "10 PRINT 1\n20 DATA 128+64+1,2*(3+1)\n", 20);
        var file = Path.Combine(Path.GetTempPath(), "zx-" + Guid.NewGuid().ToString("N") + ".tap");
        File.WriteAllBytes(file, tap);
        try
        {
            var text = AmosImport.ReadProgram(file, out _);
            Assert.Contains("' Spectrum start: 20", text);
            var amos = ZxDialect.ToAmos(text).Program;
            Assert.Contains("Goto 20", amos);
            Assert.Contains("Data 193,8", amos);
        }
        finally { File.Delete(file); }
    }

    [AvaloniaFact]
    public void A_program_saved_with_its_variables_gets_them_back()
    {
        var prog = ZxBasic.Encode("10 LET x$=c$(2): LET y=d(2,1)+a\n");
        var vars = new List<byte> { 0x61 };
        vars.AddRange(ZxBasic.Float(42));                        // a = 42
        vars.AddRange(new byte[] { 0x42, 2, 0, (byte)'h', (byte)'i' });   // b$ = "hi"
        vars.AddRange(new byte[] { 0xC3, 11, 0, 2, 2, 0, 3, 0 });  // c$(2,3) = "abc","def"
        vars.AddRange("abcdef"u8.ToArray());
        vars.AddRange(new byte[] { 0x84, 26, 0, 2, 2, 0, 2, 0 }); // d(2,2) = 1,2,3,4
        foreach (var n in new[] { 1, 2, 3, 4 }) vars.AddRange(ZxBasic.Float(n));
        vars.Add(0x80);
        // The tape: a header that says how long the program is, and the program with its variables
        var tap = new List<byte>();
        void Block(byte flag, byte[] data)
        {
            int len = data.Length + 2;
            tap.Add((byte)len); tap.Add((byte)(len >> 8)); tap.Add(flag); tap.AddRange(data);
            byte sum = flag; foreach (var b in data) sum ^= b; tap.Add(sum);
        }
        var header = new byte[17];
        "prog      "u8.ToArray().CopyTo(header, 1);
        int total = prog.Length + vars.Count;
        header[11] = (byte)total; header[12] = (byte)(total >> 8);
        header[13] = 10; header[14] = 0;
        header[15] = (byte)prog.Length; header[16] = (byte)(prog.Length >> 8);
        Block(0, header);
        Block(255, prog.Concat(vars).ToArray());
        var dir = Path.Combine(Path.GetTempPath(), "zx-vars-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var old = ResourceLoader.ProjectFolder;
        try
        {
            var file = Path.Combine(dir, "PROG.tap");
            File.WriteAllBytes(file, tap.ToArray());
            ResourceLoader.ProjectFolder = dir;
            DebugVariables? debug = null;
            var r = BasicRunner.Run(AmosImport.ReadProgram(file, out _), 3, onStep: (_, d) => debug = d);
            Assert.True(r.Errors.Count == 0, r.Describe());
            var v = new Dictionary<string, object>(debug!.Live!, StringComparer.OrdinalIgnoreCase);
            Assert.Equal("def", S(v, "X$"));
            Assert.Equal(45, V(v, "Y"));
            Assert.Equal("hi", S(v, "B$"));
        }
        finally { ResourceLoader.ProjectFolder = old; Directory.Delete(dir, true); }
    }
}
