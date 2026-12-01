using System.IO;
using System.Linq;
using Avalonia.Headless.XUnit;
using Xunit;

namespace AmosLikeBasic.Tests;

// STOS mode: STOS BASIC programs of the Atari ST run on the machinery of AMOS mode (StosDialect,
// StosTokenised, AmosRunner.StosMode.cs)
public class StosModeTests
{
    private static (RunResult Result, Dictionary<string, object> Vars) Stos(string program, double seconds = 2)
    {
        DebugVariables? debug = null;
        var r = BasicRunner.Run(StosDialect.Marker + "\n" + program, seconds, onStep: (_, d) => debug = d);
        var vars = debug?.Live != null ? new Dictionary<string, object>(debug.Live, StringComparer.OrdinalIgnoreCase) : new();
        return (r, vars);
    }

    private static double V(Dictionary<string, object> vars, string name) => Convert.ToDouble(vars[name]);

    [AvaloniaFact]
    public void Line_numbers_are_where_goto_gosub_and_restore_go()
    {
        var (r, v) = Stos("""
            10 a=0 : b=0
            20 gosub 100
            30 restore 210 : read c
            40 m=2 : gosub 300+m*100
            50 if a<3 then 20
            60 goto 1000
            100 a=a+1 : return
            200 data 1
            210 data 7
            500 b=b+5 : return
            1000 d=7/2
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(3, V(v, "a"));
        Assert.Equal(7, V(v, "c"));
        Assert.Equal(15, V(v, "b"));
        Assert.Equal(3, V(v, "d"));              // whole numbers, as in AMOS
    }

    [AvaloniaFact]
    public void Physic_logic_and_back_are_screens_and_the_colours_are_the_ST_s()
    {
        var (r, _) = Stos("""
            10 mode 0 : key off : curs off : hide
            20 palette $000,$700,$070
            30 logic=back : ink 1 : bar 10,10 to 50,50
            40 screen copy back to physic
            50 logic=physic : ink 2 : plot 100,100
            60 cls back
            70 screen copy back,0,0,20,20 to physic,200,100
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        var amos = AmosRunner.Amos!;
        var physic = amos.Screens[amos.PhysicNo];
        Assert.Equal(1, physic.Point(20, 20));
        Assert.Equal(2, physic.Point(100, 100));
        Assert.Equal(0, physic.Point(210, 110));
        Assert.Equal(0, amos.Screens[amos.BackNo].Point(20, 20));
        Assert.Equal(0xFF0000, amos.StosPalette[1]);   // $700 is full red: the ST has 8 steps
        Assert.Equal(320, physic.Width);
        Assert.Equal(200, physic.Height);
    }

    [AvaloniaFact]
    public void Screen_swap_shows_the_logical_screen()
    {
        var (r, _) = Stos("""
            10 logic=back : ink 3 : bar 0,0 to 10,10
            20 screen swap : wait vbl
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        var amos = AmosRunner.Amos!;
        Assert.Equal(1, amos.PhysicNo);
        Assert.True(amos.Screens[1].Visible);
        Assert.False(amos.Screens[0].Visible);
        Assert.Equal(3, amos.Screens[1].Point(5, 5));
    }

    [AvaloniaFact]
    public void A_Degas_picture_loads_into_a_screen_bank()
    {
        // A .PI1: resolution, 16 colours, and 32000 bytes where every 16 dots are four words
        var pi1 = new byte[32034];
        pi1[2] = 0x07; pi1[3] = 0x77;                    // colour 0: white
        pi1[4] = 0x00; pi1[5] = 0x70;                    // colour 1: green
        pi1[34] = 0x80;                                  // the first dot of line 0 in plane 0: colour 1
        var file = Path.Combine(Path.GetTempPath(), "stos-test.pi1");
        File.WriteAllBytes(file, pi1);
        var (r, _) = Stos($"""
            10 reserve as screen 5
            20 load "{file}",5
            30 get palette (5)
            40 screen copy 5 to physic
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        var amos = AmosRunner.Amos!;
        Assert.Equal(1, amos.Screens[amos.PhysicNo].Point(0, 0));
        Assert.Equal(0, amos.Screens[amos.PhysicNo].Point(1, 0));
        Assert.Equal(0xFFFFFF, amos.StosPalette[0]);
        Assert.Equal(0x00FF00, amos.StosPalette[1]);
    }

    [AvaloniaFact]
    public void A_text_window_keeps_the_text_inside_it()
    {
        var (r, _) = Stos("""
            10 windopen 1,10,5,12,6,1 : title "Hi"
            20 pen 2 : print "AAAA"
            30 clw : print "B"
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        var amos = AmosRunner.Amos!;
        var s = amos.Screens[amos.LogicNo];
        // The text starts inside the border, at column 11 and row 6
        bool inked = false;
        for (int y = 48; y < 56; y++) for (int x = 88; x < 96; x++) if (s.Point(x, y) == 2) inked = true;
        Assert.True(inked);
        Assert.Equal(1, s.CursorY);
    }

    [AvaloniaFact]
    public void Commands_not_done_yet_are_reported_and_left_out()
    {
        var t = StosDialect.ToAmos(StosDialect.Marker + "\n10 anim 1,\"(1,5)(2,5)L\" : anim on\n20 if a=1 then move x 1,\"(1,1,1)\"\n30 a=1");
        Assert.Contains(t.Warnings, w => w.Contains("sprite animation") && w.Contains("Line 2"));
        Assert.Contains(t.Warnings, w => w.Contains("sprite movement") && w.Contains("Line 3"));
        var (r, v) = Stos("10 anim 1,\"(1,5)L\"\n20 if 1=1 then move x 1,\"(1,1,1)\"\n30 a=5");
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(5, V(v, "a"));
    }

    [AvaloniaFact]
    public void Joystick_and_mouse_functions_need_no_brackets()
    {
        var (r, v) = Stos("10 a=jleft : b=fire : c=x mouse : d=joy", 1);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(0, V(v, "a"));
        Assert.Equal(0, V(v, "b"));
    }

    [Fact]
    public void Bell_sounds_on_the_sound_chip_and_dies_away()
    {
        var snd = new StosSound(44100);
        var buf = new float[44100];
        snd.Render(buf);
        Assert.True(buf.Max(Math.Abs) < 0.01);          // silent until told otherwise
        snd.Bell();
        snd.Render(buf);
        float start = buf.Take(4410).Max(Math.Abs), end = buf.Skip(39690).Max(Math.Abs);
        Assert.True(start > 0.1, $"start {start}");
        Assert.True(end < start / 4, $"start {start}, end {end}");
    }

    // ── STOS's own files ──────────────────────────────────────────────────
    private static byte[] Long(int v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];

    // A line: its length, its number, tokens, a 0 (and a pad to an even length)
    private static byte[] Line(int number, params byte[] tokens)
    {
        var l = new List<byte> { 0, 0, (byte)(number >> 8), (byte)number };
        l.AddRange(tokens);
        l.Add(0);
        if (l.Count % 2 == 1) l.Add(0);
        l[0] = (byte)(l.Count >> 8); l[1] = (byte)l.Count;
        return l.ToArray();
    }

    private static byte[] Program(byte[][] lines, params (int Number, int Flags, byte[] Data)[] banks)
    {
        var body = lines.SelectMany(x => x).Concat(new byte[] { 0, 0 }).ToArray();
        var file = new List<byte>(System.Text.Encoding.ASCII.GetBytes("Lionpoulos"));
        var bankData = banks.OrderBy(b => b.Number).SelectMany(b => b.Data).ToArray();
        file.AddRange(Long(body.Length + bankData.Length));
        file.AddRange(Long(body.Length));
        for (int n = 1; n <= 15; n++)
        {
            var b = banks.FirstOrDefault(x => x.Number == n);
            file.AddRange(b.Data == null ? Long(0) : Long(b.Flags << 24 | b.Data.Length));
        }
        file.AddRange(body);
        file.AddRange(bankData);
        return file.ToArray();
    }

    [Fact]
    public void A_STOS_program_file_is_read_as_text()
    {
        // 10 print "HI" : a=5      (a variable's name and kind come after a pad to an even place)
        // 20 goto 10
        var d = Program(
        [
            Line(10, 0xA1, 0xFC, 0, 0, 0, 2, (byte)'H', (byte)'I', (byte)':', 0xFA, 1, 0, 0, 0, (byte)'A', 0xF1, 0xFE, 0, 0, 0, 0, 5),
            Line(20, 0x98, 0, 0, 0, 0, 0, 0xFE, 0, 0, 0, 0, 10),
            Line(30, 0x8A, (byte)' ', (byte)'h', (byte)'i'),
        ], (5, 0x82, new byte[32032]));
        Assert.True(StosTokenised.IsProgram(d));
        var text = StosTokenised.Decode(d);
        Assert.Equal("10 print \"HI\": a = 5\n20 goto 10\n30 rem hi\n", text);
        var banks = StosTokenised.ProgramBanks(d);
        Assert.Single(banks);
        Assert.Equal(5, banks[0].Number);
        Assert.Equal("Screen", banks[0].Kind);
    }

    [Fact]
    public void A_STOS_listing_is_imported_in_STOS_mode()
    {
        var file = Path.Combine(Path.GetTempPath(), "stos-listing.asc");
        File.WriteAllText(file, "10 print \"hello\"\r\n20 goto 10\r\n");
        var text = AmosImport.ReadProgram(file);
        Assert.True(StosDialect.IsStos(text));
        Assert.Contains("20 goto 10", text);
    }
}
