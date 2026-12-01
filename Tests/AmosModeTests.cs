using System.IO;
using System.Linq;
using Avalonia.Headless.XUnit;
using Xunit;

namespace AmosLikeBasic.Tests;

// AMOS mode: AMOS Professional programs run with AMOS's own rules (AmosDialect, AmosMachine)
public class AmosModeTests
{
    // Runs an AMOS program and gives its variables at the end
    private static (RunResult Result, Dictionary<string, object> Vars) Amos(string program, double seconds = 2)
    {
        DebugVariables? debug = null;
        var r = BasicRunner.Run(AmosDialect.Marker + "\n" + program, seconds, onStep: (_, d) => debug = d);
        var vars = debug?.Live != null ? new Dictionary<string, object>(debug.Live, StringComparer.OrdinalIgnoreCase) : new();
        return (r, vars);
    }

    private static double V(Dictionary<string, object> vars, string name) => Convert.ToDouble(vars[name]);

    [AvaloniaFact]
    public void Whole_numbers_stay_whole_and_AND_OR_NOT_work_on_bits()
    {
        var (r, v) = Amos("""
            A=7/2 : B=-7/2 : C=7
            C=C/2.0
            D=12 and 10 : E=12 or 3 : F=Not 0 : G=(3>2) : H=(3<2)
            K#=7/2.0
            M=$FF : N=%101
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(3, V(v, "A"));
        Assert.Equal(-3, V(v, "B"));
        Assert.Equal(3, V(v, "C"));          // a variable without # keeps no decimals
        Assert.Equal(8, V(v, "D"));
        Assert.Equal(15, V(v, "E"));
        Assert.Equal(-1, V(v, "F"));
        Assert.Equal(-1, V(v, "G"));         // true is -1 in AMOS
        Assert.Equal(0, V(v, "H"));
        Assert.Equal(3.5, V(v, "K__F"));
        Assert.Equal(255, V(v, "M"));
        Assert.Equal(5, V(v, "N"));
    }

    [AvaloniaFact]
    public void Add_wraps_and_a_variable_and_an_array_can_have_the_same_name()
    {
        var (r, v) = Amos("""
            Dim A(3)
            A=2 : A(1)=7 : B=A+A(1)
            X=1022 : Add X,4,0 To 1023
            Y=5 : Inc Y : Inc Y : Dec Y
            Z=0 : For I=1 To 16 : Add Z,64,0 To 1023 : Next I
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(9, V(v, "B"));
        Assert.Equal(0, V(v, "X"));
        Assert.Equal(6, V(v, "Y"));
        Assert.Equal(0, V(v, "Z"));          // 16 x 64 is a whole turn of 1024
    }

    [AvaloniaFact]
    public void Data_is_read_in_the_order_of_the_program_and_Restore_goes_to_a_label()
    {
        var (r, v) = Amos("""
            Read A,B
            Data 1,2
            Read C
            Restore SECOND
            Read D
            Data 3
            SECOND:
            Data $10
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(1, V(v, "A"));
        Assert.Equal(2, V(v, "B"));
        Assert.Equal(3, V(v, "C"));
        Assert.Equal(16, V(v, "D"));
    }

    [AvaloniaFact]
    public void Procedure_variables_are_their_own_unless_Global()
    {
        var (r, v) = Amos("""
            Global G
            G=1 : X=5
            DOUBLE[3]
            Proc DOUBLE[4]
            End
            Procedure DOUBLE[N]
               X=N*2 : G=G+X
            End Proc
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(5, V(v, "X"));
        Assert.Equal(15, V(v, "G"));
    }

    [AvaloniaFact]
    public void If_on_one_line_takes_the_rest_of_the_line()
    {
        var (r, v) = Amos("""
            A=1 : B=0 : C=0
            If A=1 Then B=2 : C=3
            If A=2 Then B=9 : C=9
            D=0 : If A=1 : D=4 : E=5 : End If
            F=0
            If A=1
               F=6
            Else If A=2
               F=7
            Else
               F=8
            End If
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(2, V(v, "B"));
        Assert.Equal(3, V(v, "C"));
        Assert.Equal(4, V(v, "D"));
        Assert.Equal(5, V(v, "E"));
        Assert.Equal(6, V(v, "F"));
    }

    [AvaloniaFact]
    public void Qsin_and_Qcos_go_round_in_1024_steps_and_Sin_uses_radians_until_Degree()
    {
        var (r, v) = Amos("""
            A=Qsin(256,100) : B=Qcos(512,100)
            C#=Sin(Pi#/2)
            Degree
            D#=Sin(90)
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(100, V(v, "A"));
        Assert.Equal(-100, V(v, "B"));
        Assert.Equal(1, V(v, "C__F"), 6);
        Assert.Equal(1, V(v, "D__F"), 6);
    }

    [AvaloniaFact]
    public void Drawing_goes_into_an_indexed_screen_with_a_palette()
    {
        var (r, _) = Amos("""
            Screen Open 0,320,256,16,Lowres
            Palette $000,$F00,$0F0
            Cls 0
            Ink 1 : Bar 10,10 To 50,50
            Ink 2 : Draw 0,100 To 319,100
            Polygon 100,150 To 140,150 To 120,190
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        var amos = AmosRunner.Amos!;
        var s = amos.Screen(0);
        Assert.Equal(1, s.Point(20, 20));
        Assert.Equal(2, s.Point(200, 100));
        Assert.Equal(2, s.Point(120, 160));
        Assert.Equal(0, s.Point(300, 200));
        Assert.Equal(0xFF0000, s.Palette[1]);
        Assert.Equal((320, 256), (amos.GameWidth, amos.GameHeight));
    }

    // The screens as the player sees them, 0xRRGGBB per pixel
    private static int[] Picture(AmosMachine amos)
    {
        var pic = new int[amos.GameWidth * amos.GameHeight];
        amos.Render(0, (_, buf, _, _) =>
        {
            for (int i = 0; i < buf.Length; i++) if ((buf[i] >> 24) != 0) pic[i] = (int)(buf[i] & 0xFFFFFF);
        });
        return pic;
    }

    [AvaloniaFact]
    public void A_rainbow_changes_one_colour_line_by_line()
    {
        var (r, _) = Amos("""
            Screen Open 0,320,256,4,Lowres
            Palette $000
            Cls 0
            Set Rainbow 0,0,4,"","",""
            Rain(0,0)=$F00 : Rain(0,1)=$0F0 : Rain(0,2)=$00F : Rain(0,3)=$FFF
            Rainbow 0,0,52,4
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        var amos = AmosRunner.Amos!;
        var pic = Picture(amos);
        int w = amos.GameWidth;
        // Hardware line 52 is screen line 10, with the screen at the standard place (42)
        Assert.Equal(0x000000, pic[9 * w + 5]);
        Assert.Equal(0xFF0000, pic[10 * w + 5]);
        Assert.Equal(0x00FF00, pic[11 * w + 5]);
        Assert.Equal(0x0000FF, pic[12 * w + 5]);
        Assert.Equal(0xFFFFFF, pic[13 * w + 5]);
        Assert.Equal(0x000000, pic[14 * w + 5]);
    }

    [AvaloniaFact]
    public void Lines_in_fill_mode_and_Blitter_Fill_make_a_filled_shape()
    {
        var (r, _) = Amos("""
            Screen Open 0,320,256,2,Lowres
            Cls 0
            Turbo Draw 100,50 To 150,150,1,-1
            Turbo Draw 150,150 To 50,150,1,-1
            Turbo Draw 50,150 To 100,50,1,-1
            Blitter Fill 0,0
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        var s = AmosRunner.Amos!.Screen(0);
        Assert.Equal(1, s.Point(100, 120));
        Assert.Equal(0, s.Point(30, 120));
        Assert.Equal(0, s.Point(170, 120));
        Assert.Equal(0, s.Point(100, 30));
    }

    [AvaloniaFact]
    public void Dual_playfield_shows_the_back_screen_in_colours_8_to_15_of_the_front_one()
    {
        var (r, _) = Amos("""
            Screen Open 0,320,256,8,Lowres
            Cls 1
            Screen Open 1,320,256,8,Lowres
            Cls 0
            Ink 2 : Bar 0,0 To 9,9
            Dual Playfield 1,0
            Palette $000,$F00,$0F0,,,,,,,$00F
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        var amos = AmosRunner.Amos!;
        var pic = Picture(amos);
        Assert.Equal(0x00FF00, pic[5 * amos.GameWidth + 5]);     // the front screen in its own colour 2
        Assert.Equal(0x0000FF, pic[50 * amos.GameWidth + 50]);   // the back screen's colour 1 is colour 9
    }

    [AvaloniaFact]
    public void Bobs_are_drawn_over_the_screen_without_changing_it()
    {
        var (r, _) = Amos("""
            Screen Open 0,320,256,4,Lowres
            Cls 0 : Ink 3 : Bar 0,0 To 7,7
            Get Bob 1,0,0 To 8,8
            Cls 0
            Bob 1,100,100,1
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        var amos = AmosRunner.Amos!;
        Assert.Equal(0, amos.Screen(0).Point(102, 102));
        var pic = Picture(amos);
        Assert.Equal(amos.Screen(0).Palette[3], pic[102 * amos.GameWidth + 102]);
    }

    [Fact]
    public void An_IFF_picture_is_read_with_its_palette_packed_or_not()
    {
        // 16 x 2, two planes: row 0 all colour 1, row 1 all colour 2
        byte[] Chunk(string id, byte[] data)
        {
            var c = new byte[8 + data.Length + (data.Length & 1)];
            System.Text.Encoding.ASCII.GetBytes(id).CopyTo(c, 0);
            c[4] = (byte)(data.Length >> 24); c[5] = (byte)(data.Length >> 16); c[6] = (byte)(data.Length >> 8); c[7] = (byte)data.Length;
            data.CopyTo(c, 8);
            return c;
        }
        byte[] Iff(byte compression, byte[] body)
        {
            var bmhd = new byte[20];
            bmhd[1] = 16; bmhd[3] = 2; bmhd[8] = 2; bmhd[10] = compression;
            var cmap = new byte[] { 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255 };
            var chunks = Chunk("BMHD", bmhd).Concat(Chunk("CMAP", cmap)).Concat(Chunk("BODY", body)).ToArray();
            var form = new byte[12 + chunks.Length];
            System.Text.Encoding.ASCII.GetBytes("FORM").CopyTo(form, 0);
            int len = 4 + chunks.Length;
            form[4] = (byte)(len >> 24); form[5] = (byte)(len >> 16); form[6] = (byte)(len >> 8); form[7] = (byte)len;
            System.Text.Encoding.ASCII.GetBytes("ILBM").CopyTo(form, 8);
            chunks.CopyTo(form, 12);
            return form;
        }
        var raw = new byte[] { 0xFF, 0xFF, 0, 0, 0, 0, 0xFF, 0xFF };          // row 0: plane 0 on; row 1: plane 1 on
        var packed = new byte[] { 0xFF, 0xFF, 0xFF, 0x00, 0xFF, 0x00, 0xFF, 0xFF };  // the same with ByteRun1
        foreach (var img in new[] { IffImage.Read(Iff(0, raw)), IffImage.Read(Iff(1, packed)) })
        {
            Assert.Equal((16, 2), (img.Width, img.Height));
            Assert.Equal(1, img.Pixels[5]);
            Assert.Equal(2, img.Pixels[16 + 5]);
            Assert.Equal(0xFF0000, img.Palette[1]);
        }
    }

    // A tokenised AMOS line: its length in words, the indent, the tokens and a 0 word
    private static byte[] Line(params byte[] tokens)
    {
        var l = new List<byte> { 0, 1 };
        l.AddRange(tokens);
        l.AddRange(new byte[] { 0, 0 });
        if (l.Count % 2 == 1) l.Add(0);
        l[0] = (byte)(l.Count / 2);
        return l.ToArray();
    }

    private static byte[] Tokenised(params byte[][] lines)
    {
        var body = lines.SelectMany(x => x).ToArray();
        var file = new List<byte>(System.Text.Encoding.ASCII.GetBytes("AMOS Basic v134 "));
        file.AddRange(new[] { (byte)(body.Length >> 24), (byte)(body.Length >> 16), (byte)(body.Length >> 8), (byte)body.Length });
        file.AddRange(body);
        file.AddRange(System.Text.Encoding.ASCII.GetBytes("AmBs"));
        file.AddRange(new byte[] { 0, 0 });
        return file.ToArray();
    }

    [Fact]
    public void A_tokenised_AMOS_file_is_read_as_text()
    {
        var prog = Tokenised(
            // A=5   (variable "a", "=", the whole number 5)
            Line(0x00, 0x06, 0, 0, 1, 0, (byte)'a', 0, 0xFF, 0xA2, 0x00, 0x3E, 0, 0, 0, 5),
            // Screen Open 0,320,256,8,Lowres   (Lowres as a value token is not needed here)
            Line(0x09, 0xEA, 0x00, 0x3E, 0, 0, 0, 0),
            // Print "Hi"
            Line(0x04, 0x76, 0x00, 0x26, 0, 2, (byte)'H', (byte)'i'),
            // Wait Vbl
            Line(0x0C, 0xCA));
        var p = AmosTokenised.Read(prog);
        var lines = p.Text.Split('\n').Select(x => x.Trim()).ToArray();
        Assert.Equal("A=5", lines[0]);
        Assert.Equal("Screen Open 0", lines[1]);
        Assert.Equal("Print \"Hi\"", lines[2]);
        Assert.Equal("Wait Vbl", lines[3]);
        Assert.Empty(p.Unknown);
    }

    [Fact]
    public void An_imported_program_gets_the_AMOS_mode_line()
    {
        var dir = Path.Combine(Path.GetTempPath(), "amos-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var text = Path.Combine(dir, "test.amo");
            File.WriteAllText(text, "Print \"Hello\"\r\nWait Key\r\n");
            var program = AmosImport.ReadProgram(text);
            Assert.True(AmosDialect.IsAmos(program));
            Assert.EndsWith("Print \"Hello\"\nWait Key", program);

            var binary = Path.Combine(dir, "test.amos");
            File.WriteAllBytes(binary, Tokenised(Line(0x0C, 0xCA)));
            var fromBinary = AmosImport.ReadProgram(binary);
            Assert.True(AmosDialect.IsAmos(fromBinary));
            Assert.Contains("Wait Vbl", fromBinary);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_sprite_bank_is_read_with_its_images_and_palette()
    {
        // AmSp, one sprite 16 x 2 in 2 planes, hot spot 3,1; then 32 palette words
        var d = new List<byte>(System.Text.Encoding.ASCII.GetBytes("AmSp")) { 0, 1 };
        d.AddRange(new byte[] { 0, 1, 0, 2, 0, 2, 0, 3, 0, 1 });
        d.AddRange(new byte[] { 0xFF, 0xFF, 0, 0 });        // plane 0: line 0 on
        d.AddRange(new byte[] { 0, 0, 0xFF, 0xFF });        // plane 1: line 1 on
        for (int i = 0; i < 32; i++) { d.Add((byte)(i == 1 ? 0x0F : 0)); d.Add((byte)(i == 1 ? 0x00 : 0)); }
        var banks = AmosBanks.Read(d.ToArray());
        var b = Assert.Single(banks);
        Assert.Equal("Sprites", b.Type);
        var img = Assert.Single(b.Images);
        Assert.Equal((16, 2, 3, 1), (img.Width, img.Height, img.HotX, img.HotY));
        Assert.Equal(1, img.Pixels[4]);
        Assert.Equal(2, img.Pixels[16 + 4]);
        Assert.Equal(0xFF0000, b.Palette[1]);
    }

    [AvaloniaFact]
    public void Reserved_memory_works_with_Poke_and_Peek_and_Fade_reaches_its_colours()
    {
        var (r, v) = Amos("""
            Screen Open 0,320,256,4,Lowres
            Palette $000,$F00
            Reserve As Work 6,100
            S=Start(6)
            Poke S+3,77 : Doke S+10,$1234
            A=Peek(S+3) : B=Deek(S+10) : C=Length(6)
            Fade 1,$000,$00F
            For I=1 To 20 : Wait Vbl : Next I
            """, 3);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(77, V(v, "A"));
        Assert.Equal(0x1234, V(v, "B"));
        Assert.Equal(100, V(v, "C"));
        Assert.Equal(0x0000FF, AmosRunner.Amos!.Screen(0).Palette[1]);
    }

    [Fact]
    public void Hardware_commands_are_left_out_with_a_warning()
    {
        var t = AmosDialect.Translate(AmosDialect.Marker + "\nSam Play 1\nA=Varptr(B)\nHide On\n");
        Assert.Contains(t.Warnings, w => w.Contains("Sam Play"));
        Assert.Contains(t.Warnings, w => w.Contains("Varptr"));
        Assert.DoesNotContain(t.Warnings, w => w.Contains("Hide"));
    }

    [AvaloniaFact]
    public void An_error_points_at_the_AMOS_line()
    {
        var (r, _) = Amos("""
            A=1
            For I=1 To 3 : B=I : Next I
            C=1/0
            """);
        Assert.Contains(r.Errors, e => e.Contains("line 4"));   // the mode line is line 1
    }

    [AvaloniaFact]
    public void The_example_in_the_manual_draws_a_bar_and_a_circle()
    {
        var r = BasicRunner.Run("""
            ' AMOS mode
            Screen Open 0,320,256,16,Lowres
            Palette $000,$F00,$FF0
            Cls 0
            Ink 1 : Bar 40,40 To 280,216
            Ink 2 : Circle 160,128,60
            Wait Key
            """, 1.5);
        Assert.True(r.Errors.Count == 0, r.Describe());
        var s = AmosRunner.Amos!.Screen(0);
        Assert.Equal(1, s.Point(60, 60));
        Assert.Equal(2, s.Point(220, 128));
        Assert.Equal(0, s.Point(10, 10));
    }

    [AvaloniaFact]
    public void AMAL_moves_a_bob_and_reads_the_global_registers()
    {
        var (r, v) = Amos("""
            Screen Open 0,320,256,4,Lowres
            Cls 0 : Ink 1 : Bar 0,0 To 7,7 : Get Bob 1,0,0 To 8,8 : Cls 0
            Bob 1,10,20,1 : Bob 2,0,0,1
            Channel 1 To Bob 1
            Amal 1,"Move 100,0,10 ; Pause ; End"
            Channel 2 To Bob 2
            Amal 2,"Start: Let X=RA ; Let Y=R0+7 ; Pause ; Jump Start"
            Amreg(0)=55
            Amal On
            For I=1 To 20 : Wait Vbl : Next I
            A=X Bob(1) : B=Y Bob(1) : C=X Bob(2) : D=Y Bob(2)
            """, 3);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(110, V(v, "A"));
        Assert.Equal(20, V(v, "B"));
        Assert.Equal(55, V(v, "C"));
        Assert.Equal(7, V(v, "D"));
    }

    [AvaloniaFact]
    public void The_AMAL_example_in_the_manual_moves_the_ball()
    {
        var r = BasicRunner.Run("""
            ' AMOS mode
            Screen Open 0,320,256,16,Lowres
            Ink 2 : Circle 8,8,7 : Get Bob 1,0,0 To 16,16 : Cls 0
            Bob 1,20,100,1
            Channel 1 To Bob 1
            Amal 1,"Start: Move 280,0,140 ; Move -280,0,140 ; Jump Start"
            Amal On
            Wait Key
            """, 1.5);
        Assert.True(r.Errors.Count == 0, r.Describe());
        var bob = AmosRunner.Amos!.Bobs[1].Bob;
        Assert.True(bob.X > 20 && bob.Y == 100, $"{bob.X},{bob.Y}");
    }

    [AvaloniaFact]
    public void Else_with_a_statement_after_it_on_the_same_line()
    {
        var (r, v) = Amos("""
            A=2
            If A=1
               B=1
            Else If A=3
               B=3
            Else B=9 : C=4
            End If
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(9, V(v, "B"));
        Assert.Equal(4, V(v, "C"));
    }

    [AvaloniaFact]
    public void An_AMAL_move_of_one_step_takes_a_frame_each_time()
    {
        // Jack's way of walking: one small move, then back to the start, every frame
        var (r, v) = Amos("""
            Screen Open 0,320,256,4,Lowres
            Channel 1 To Bob 1
            Bob 1,100,50,1
            Amal 1,"S: M -2,0,1 ; J S"
            Amal On
            For I=1 To 10 : Wait Vbl : Next I
            A=X Bob(1)
            """, 2);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.InRange(V(v, "A"), 76, 82);   // about 2 dots a frame, not 200
    }

    [AvaloniaFact]
    public void AMAL_animates_the_image_on_its_own()
    {
        var (r, v) = Amos("""
            Screen Open 0,320,256,4,Lowres
            Channel 1 To Bob 1
            Bob 1,0,0,1
            Amal 1,"Anim 0,(5,2)(6,2) ; Move 0,0,1000"
            Amal On
            Wait Vbl : Wait Vbl : Wait Vbl
            A=Amreg(0)
            """, 2);
        Assert.True(r.Errors.Count == 0, r.Describe());
        var img = AmosRunner.Amos!.Bobs[1].Bob.Image;
        Assert.True(img is 5 or 6, img.ToString());
    }

    [AvaloniaFact]
    public void A_copper_list_in_chip_memory_makes_the_picture()
    {
        // COLOR00 red at the top, blue from line $60; no bitplanes
        var (r, _) = Amos("""
            Screen Open 0,320,256,2,Lowres
            Reserve As Chip Work 10,64
            CL=Start(10)
            Restore COPPER
            For I=0 To 7 : Read A : Doke CL+I*2,A : Next I
            Copper Off
            Loke $DFF080,CL
            Doke $DFF088,1
            For I=1 To 3 : Wait Vbl : Next I
            End
            COPPER:
            Data $100,$0200,$180,$F00,$6001,$FF00,$180,$00F
            Data $FFFF,$FFFE
            """, 2);
        Assert.True(r.Errors.Count == 0, r.Describe());
        var amos = AmosRunner.Amos!;
        Assert.True(amos.CustomCopper);
        var pic = Picture(amos);
        int w = amos.GameWidth;
        Assert.Equal(0xFF0000, pic[(0x40 - 0x2C) * w + 10]);
        Assert.Equal(0x0000FF, pic[(0x70 - 0x2C) * w + 10]);
    }

    [AvaloniaFact]
    public void Cop_Move_and_Cop_Wait_build_a_copper_list_and_it_shows_a_screen_through_Logbase()
    {
        var (r, _) = Amos("""
            Screen Open 0,320,256,2,Lowres
            Cls 0 : Ink 1 : Bar 0,0 To 319,255
            Copper Off
            Cop Reset
            Cop Move $100,$1200
            Cop Movel $E0,Logbase(0)
            Cop Move $180,$000 : Cop Move $182,$0F0
            Cop Wait 0,$80
            Cop Move $182,$FF0
            Cop Swap
            Wait Vbl
            """, 2);
        Assert.True(r.Errors.Count == 0, r.Describe());
        var amos = AmosRunner.Amos!;
        var pic = Picture(amos);
        int w = amos.GameWidth;
        Assert.Equal(0x00FF00, pic[(0x50 - 0x2C) * w + 10]);
        Assert.Equal(0xFFFF00, pic[(0x90 - 0x2C) * w + 10]);
    }

    [AvaloniaFact]
    public void Mouse_Key_waits_for_the_mouse_button()
    {
        DebugVariables? debug = null;
        int steps = 0;
        var r = BasicRunner.Run(AmosDialect.Marker + """

            A=0
            Repeat : Wait Vbl : Until Mouse Key=1
            A=5
            """, 2, onStep: (_, d) => { debug = d; if (++steps == 30) GameMouse.Press(1); });
        GameMouse.Reset();
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(5, Convert.ToDouble(debug!.Live!["A"]));
    }

    // A small Amiga disk: block 880 is the root, with a file in it and one in a folder
    private static byte[] Disk(bool ffs, string volume, params (string Path, byte[] Data)[] files)
    {
        var d = new byte[1760 * 512];
        d[0] = (byte)'D'; d[1] = (byte)'O'; d[2] = (byte)'S'; d[3] = (byte)(ffs ? 1 : 0);
        int next = 882;
        void W(int block, int off, uint v) { int p = block * 512 + off; d[p] = (byte)(v >> 24); d[p + 1] = (byte)(v >> 16); d[p + 2] = (byte)(v >> 8); d[p + 3] = (byte)v; }
        void Name(int block, string n) { d[block * 512 + 432] = (byte)n.Length; System.Text.Encoding.ASCII.GetBytes(n).CopyTo(d, block * 512 + 433); }
        void Link(int dir, int header) { for (int i = 0; i < 72; i++) if (d[dir * 512 + 24 + i * 4 + 3] == 0 && d[dir * 512 + 24 + i * 4 + 2] == 0) { W(dir, 24 + i * 4, (uint)header); return; } }
        W(880, 0, 2); W(880, 508, 1); Name(880, volume);
        var dirs = new Dictionary<string, int> { [""] = 880 };
        foreach (var (path, data) in files)
        {
            var parts = path.Split('/');
            string at = "";
            for (int k = 0; k < parts.Length - 1; k++)
            {
                var key = at + parts[k] + "/";
                if (!dirs.ContainsKey(key))
                {
                    int db = next++;
                    W(db, 0, 2); W(db, 508, 2); Name(db, parts[k]);
                    Link(dirs[at], db);
                    dirs[key] = db;
                }
                at = key;
            }
            int h = next++;
            W(h, 0, 2); W(h, 508, unchecked((uint)-3)); Name(h, parts[^1]); W(h, 324, (uint)data.Length);
            Link(dirs[at], h);
            int per = ffs ? 512 : 488, n = (data.Length + per - 1) / per;
            W(h, 8, (uint)n);
            for (int i = 0; i < n; i++)
            {
                int b = next++;
                W(h, 24 + (71 - i) * 4, (uint)b);
                int len = Math.Min(per, data.Length - i * per);
                if (ffs) Array.Copy(data, i * per, d, b * 512, len);
                else { W(b, 0, 8); W(b, 12, (uint)len); Array.Copy(data, i * per, d, b * 512 + 24, len); }
            }
        }
        return d;
    }

    [Fact]
    public void An_Amiga_disk_is_read_in_both_file_systems()
    {
        var big = Enumerable.Range(0, 2000).Select(i => (byte)i).ToArray();
        foreach (var ffs in new[] { false, true })
        {
            var files = AdfDisk.ReadFiles(Disk(ffs, "MyDisk", ("Game.AMOS", new byte[] { 1, 2, 3 }), ("gfx/Pic.iff", big)));
            Assert.Equal(new[] { "Game.AMOS", "gfx/Pic.iff" }, files.Select(f => f.Path).OrderBy(x => x).ToArray());
            Assert.Equal(big, files.Single(f => f.Path == "gfx/Pic.iff").Data);
        }
    }

    [Fact]
    public void Files_from_a_disk_are_found_with_the_disk_name_and_any_capitals()
    {
        var dir = Path.Combine(Path.GetTempPath(), "amos-adf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var saved = ResourceLoader.ProjectFolder;
        try
        {
            var adf = Path.Combine(dir, "disk.adf");
            File.WriteAllBytes(adf, Disk(false, "MyDisk", ("Progs/Game.AMOS", Tokenised(Line(0x0C, 0xCA))), ("gfx/Pic.iff", new byte[] { 9 })));
            var folder = AdfDisk.Extract(adf, Path.Combine(dir, "disk"));
            var programs = AmosImport.FindPrograms(folder);
            Assert.Single(programs);
            ResourceLoader.ProjectFolder = Path.GetDirectoryName(programs[0]);
            var expected = Path.Combine(folder, "gfx", "Pic.iff");
            Assert.Equal(expected, AmosRunner.AmosPath("MyDisk:GFX/pic.IFF"), StringComparer.OrdinalIgnoreCase);
            Assert.Equal(expected, AmosRunner.AmosPath("df0:gfx/Pic.iff"), StringComparer.OrdinalIgnoreCase);
            Assert.Equal(expected, AmosRunner.AmosPath("gfx/pic.iff"), StringComparer.OrdinalIgnoreCase);
        }
        finally { ResourceLoader.ProjectFolder = saved; Directory.Delete(dir, true); }
    }

    [AvaloniaFact]
    public void An_ordinary_program_is_not_changed_by_AMOS_mode()
    {
        DebugVariables? debug = null;
        var r = BasicRunner.Run("A = 7 / 2\nB = 12 AND 10\nC = (3 > 2)", 2, onStep: (_, d) => debug = d);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(3.5, Convert.ToDouble(debug!.Live!["A"]));
        Assert.Equal(1, Convert.ToDouble(debug.Live["B"]));
        Assert.Equal(1, Convert.ToDouble(debug.Live["C"]));
        Assert.Null(AmosRunner.Amos);
    }

    [AvaloniaFact]
    public void The_Topaz_font_is_8_by_8_with_its_gaps()
    {
        // H: two strokes with a gap, joined in the middle
        Assert.Equal(new byte[] { 0x66, 0x66, 0x66, 0x7E, 0x66, 0x66, 0x66, 0x00 }, TopazFont.Glyph('H'));
        // j: the dot, a gap, and the tail under the line
        var j = TopazFont.Glyph('j');
        Assert.Equal(0x06, j[0]);
        Assert.Equal(0x00, j[1]);
        Assert.Equal(0x3C, j[7]);
    }
}
