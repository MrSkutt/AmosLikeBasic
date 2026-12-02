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
        Assert.Equal(0xEE0000, amos.StosPalette[1]);   // $700: the ST's 7 is 14 of 15 steps, as Hatari shows it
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
        Assert.Equal(0xEEEEEE, amos.StosPalette[0]);
        Assert.Equal(0x00EE00, amos.StosPalette[1]);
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
        var t = StosDialect.ToAmos(StosDialect.Marker + "\n10 get sprite 1,0,0,1\n20 if a=1 then trap 1\n30 a=1");
        Assert.Contains(t.Warnings, w => w.Contains("grabbing sprites") && w.Contains("Line 2"));
        Assert.Contains(t.Warnings, w => w.Contains("machine code") && w.Contains("Line 3"));
        var (r, v) = Stos("10 get sprite 1,0,0,1\n20 if 1=1 then trap 1\n30 a=5");
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(5, V(v, "a"));
    }

    // Machine code poked into a bank, word by word
    private static string Code(int bank, params int[] words) =>
        $"10 reserve as work {bank},256\n" + string.Join("\n", words.Select((w, i) => $"{11 + i} doke start({bank})+{i * 2},{w}"));

    [AvaloniaFact]
    public void Call_runs_machine_code_with_the_registers_of_dreg_and_areg()
    {
        // moveq #42,d0 : add.l d1,d0 : movea.l d0,a2 : rts
        var (r, v) = Stos(Code(5, 0x702A, 0xD081, 0x2440, 0x4E75) + "\n100 dreg(1)=8 : call 5 : a=dreg(0) : b=areg(2) : c=dreg(1)");
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(50, V(v, "a"));
        Assert.Equal(50, V(v, "b"));
        Assert.Equal(8, V(v, "c"));
    }

    [AvaloniaFact]
    public void Machine_code_reaches_the_sound_chip_the_screen_and_the_palette()
    {
        // move.b #8,$ff8800 : move.b #15,$ff8802 : move.w #-1,(a0) : move.w #$700,$ff8242 : rts
        var (r, v) = Stos(Code(6, 0x11FC, 0x0008, 0x8800, 0x11FC, 0x000F, 0x8802, 0x30BC, 0xFFFF, 0x31FC, 0x0700, 0x8242, 0x4E75)
            + "\n100 mode 0 : cls physic,0 : areg(0)=physic : call 6 : a=psg(8) : b=point(3,0) : c=point(16,0) : d=colour(1)");
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(15, V(v, "a"));
        Assert.Equal(1, V(v, "b"));
        Assert.Equal(0, V(v, "c"));
        Assert.Equal(0x700, V(v, "d"));
    }

    [AvaloniaFact]
    public void Copy_fill_and_peek_work_on_the_STs_memory()
    {
        var (r, v) = Stos("10 reserve as work 5,64 : fill start(5) to start(5)+8,$12345678\n"
            + "20 copy start(5),start(5)+8 to start(5)+16 : a=leek(start(5)+20) : loke $4D2,start(5) : b=leek($4D2) : c=peek(start(5)+1)");
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(0x12345678, V(v, "a"));
        Assert.Equal((double)StosMachine.BankBase + 5 * StosMachine.BankStep, V(v, "b"));
        Assert.Equal(0x34, V(v, "c"));
    }

    [AvaloniaFact]
    public void A_routine_in_the_VBL_list_runs_fifty_times_a_second_with_the_sound()
    {
        var amos = new AmosMachine { Stos = true };
        var st = new StosMachine(amos);
        var sound = new StosSound(48000);
        // at $2000: addq.l #1,$1000.w : moveq #-1,d7 : suba.l a5,a5 : rts, put in the VBL list (the
        // system keeps its own d7 and a5 round it); a call of an rts starts the background
        int[] code = [0x52B8, 0x1000, 0x7EFF, 0x9BCD, 0x4E75];
        for (int i = 0; i < code.Length; i++) st.Write16(0x2000u + (uint)i * 2, (ushort)code[i]);
        st.Write32(0x4D2, 0x2000);
        st.Call(0x2008, new long[8], new long[7], sound);
        sound.Render(new float[48000]);
        Assert.InRange((int)st.Read32(0x1000), 49, 51);
    }

    [AvaloniaFact]
    public void Machine_code_that_does_not_return_stops_with_an_error()
    {
        var (r, _) = Stos(Code(5, 0x60FE) + "\n100 call 5", 30);   // bra.s *
        Assert.Contains(r.Errors, e => e.Contains("did not return"));
    }

    [AvaloniaFact]
    public void A_text_variable_without_a_value_is_empty()
    {
        // Zoltar's menu: "if t$<>"" then ... print t$" must not print a 0
        var (r, v) = Stos("10 if t$ <> \"\" then b=1\n20 a$=t$+\"x\" : c=len(u$)");
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.False(v.ContainsKey("b"));
        Assert.Equal("x", v["a$"]);
        Assert.Equal(0, V(v, "c"));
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

    [AvaloniaFact]
    public void Def_fn_lof_and_moving_the_mouse_work()
    {
        var file = Path.Combine(Path.GetTempPath(), "stos-lof.dat").Replace('\\', '/');
        File.WriteAllText(file, "12345");
        var (r, v) = Stos("10 def fn area (w,h) = w*h+1\n" +
                          "20 a=fn area (3,4) : x mouse = 160 : y mouse = 100\n" +
                          "30 open in #1,\"" + file + "\" : l = lof (#1)\n");
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(13, V(v, "a"));
        Assert.Equal(5, V(v, "l"));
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

    // ── Step 2: sprites, packed pictures, music and disks ─────────────────
    private static byte[] Word(int v) => [(byte)(v >> 8), (byte)v];

    [Fact]
    public void A_sprite_bank_gives_images_with_their_hot_spots()
    {
        // One low resolution sprite, 16 x 2: line 0 is colour 1 at the left dot, line 1 colour 8
        var d = new List<byte>();
        d.AddRange(Long((int)StosBank.SpriteMagic));
        d.AddRange(Long(18));            // the low resolution list, 18 bytes on from here (at 22)
        d.AddRange(Long(100)); d.AddRange(Long(100));
        d.AddRange(Word(1)); d.AddRange(Word(0)); d.AddRange(Word(0));
        d.AddRange(Long(8 + 36));        // the sprite's data, after its entry and the palette
        d.AddRange(new byte[] { 1, 2, 3, 1 });   // 1 word wide, 2 high, hot spot 3, 1
        d.AddRange("PALT"u8.ToArray());
        for (int i = 0; i < 16; i++) d.AddRange(Word(i == 1 ? 0x700 : 0));
        d.AddRange(new byte[] { 0x7F, 0xFF, 0x7F, 0xFF });           // the mask first: only the left dots cover
        d.AddRange(new byte[] { 0x80, 0, 0, 0, 0, 0, 0, 0 });        // line 0: plane 0
        d.AddRange(new byte[] { 0, 0, 0, 0, 0, 0, 0x80, 0 });        // line 1: plane 3
        var (sprites, palette) = StosBanks.ReadSprites(d.ToArray(), 0);
        Assert.Single(sprites);
        Assert.Equal(16, sprites[0].Width);
        Assert.Equal(2, sprites[0].Height);
        Assert.Equal(3, sprites[0].HotX);
        Assert.Equal(1, sprites[0].Pixels[0]);
        Assert.Equal(8, sprites[0].Pixels[16]);
        Assert.Equal(1, sprites[0].Mask[0]);
        Assert.Equal(0, sprites[0].Mask[1]);
        Assert.Equal(0xEE0000, palette[1]);
    }

    [Fact]
    public void A_picture_packed_by_Compact_is_unpacked_into_screen_memory()
    {
        // 16 dots by 2 lines at group 1, line 3: every byte new (all bits of both streams set)
        var d = new List<byte>();
        d.AddRange(Long((int)StosBank.PackedMagic));
        d.AddRange(Word(0)); d.AddRange(Word(1)); d.AddRange(Word(3));   // low resolution, at x group 1, line 3
        d.AddRange(Word(1)); d.AddRange(Word(1)); d.AddRange(Word(0)); d.AddRange(Word(2)); // 1 group, 1 block of 2 lines
        d.AddRange(Word(2));                                         // flags: show its colours
        d.AddRange(Long(70 + 17)); d.AddRange(Long(70 + 17 + 4));     // the two bit streams
        d.AddRange(new byte[4]);
        while (d.Count < 38) d.Add(0);
        for (int i = 0; i < 16; i++) d.AddRange(Word(i == 3 ? 0x077 : 0));
        while (d.Count < 70) d.Add(0);
        d.Add(0);                                                    // the byte before the first
        for (int i = 1; i <= 16; i++) d.Add((byte)i);                // plane 0: even line 3, 4, odd 3, 4; plane 1 ...
        d.AddRange(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF });
        var screen = new byte[32000];
        var p = StosBanks.UnpackInto(d.ToArray(), screen);
        Assert.NotNull(p);
        int at = 3 * 160 + 8;
        Assert.Equal(1, screen[at]);          // plane 0, the even byte, line 3
        Assert.Equal(2, screen[at + 160]);    // line 4
        Assert.Equal(3, screen[at + 1]);      // the odd byte
        Assert.Equal(5, screen[at + 2]);      // plane 1
        Assert.Equal(0x00EEEE, p!.Palette[3]);
    }

    [Fact]
    public void A_tune_plays_its_notes_with_the_volume_envelope()
    {
        // Bank: magic, tune 1 at 8, 0; tune: magic, tempo 100, voice A at 12
        var t = new List<byte>();
        t.AddRange(Long((int)StosMusic.TuneMagic));
        t.AddRange(Word(100)); t.AddRange(Word(12)); t.AddRange(Word(0)); t.AddRange(Word(0));
        t.AddRange(Word(0xC100)); t.AddRange(Word(30));     // the volume envelope at 30
        t.AddRange(Word(0x0225));                            // note 37 (middle C), 4 rows
        t.AddRange(Word(0x8000));                            // the end
        while (t.Count < 30) t.Add(0);
        t.AddRange(new byte[] { 100, 3, 0, 5, 0x80 });       // up by 5 three times, every frame; then it stops
        var bank = new List<byte>();
        bank.AddRange(Long((int)StosBank.MusicMagic)); bank.AddRange(Long(12)); bank.AddRange(Long(0));
        bank.AddRange(t);
        var data = bank.ToArray();
        int start = StosBanks.TuneStart(data, 1);
        Assert.Equal(12, start);
        var m = new StosMusic(data, start);
        m.Tick();
        int period = m.Registers[0] | m.Registers[1] << 8;
        Assert.InRange(period, 470, 482);                    // 2 MHz / 16 / 261.6 Hz
        m.Tick(); m.Tick(); m.Tick();
        Assert.Equal(15, m.Registers[8]);
        for (int i = 0; i < 10; i++) m.Tick();
        Assert.True(m.Ended);
    }

    [Fact]
    public void An_ST_disk_is_read_as_ST_and_as_MSA()
    {
        // A FAT12 disk: boot sector, one sector of FAT, 16 root entries, a file of 3 bytes
        var disk = new byte[9 * 512 * 2];
        disk[11] = 0; disk[12] = 2; disk[13] = 1; disk[14] = 1; disk[16] = 1; disk[17] = 16; disk[22] = 1;
        disk[19] = (byte)(disk.Length / 512); disk[20] = (byte)(disk.Length / 512 >> 8);
        int fat = 512, root = 1024, data = root + 16 * 32;
        disk[fat] = 0xF9; disk[fat + 1] = 0xFF; disk[fat + 2] = 0xFF; disk[fat + 3] = 0xFF; disk[fat + 4] = 0x0F;   // cluster 2: the end
        System.Text.Encoding.ASCII.GetBytes("GAMEDISK   ").CopyTo(disk, root); disk[root + 11] = 0x08;
        System.Text.Encoding.ASCII.GetBytes("GAME    BAS").CopyTo(disk, root + 32);
        disk[root + 32 + 26] = 2; disk[root + 32 + 28] = 3;
        disk[data] = (byte)'L'; disk[data + 1] = (byte)'i'; disk[data + 2] = (byte)'o';
        var files = StDisk.ReadFiles(disk);
        Assert.Single(files);
        Assert.Equal("GAME.BAS", files[0].Path);
        Assert.Equal("Lio"u8.ToArray(), files[0].Data);
        Assert.Equal("GAMEDISK", StDisk.VolumeName(disk));

        // The same disk as MSA: 9 sectors, 1 side, tracks 0 – 1; track 0 packed, track 1 as it is
        var msa = new List<byte>();
        msa.AddRange(Word(0x0E0F)); msa.AddRange(Word(9)); msa.AddRange(Word(0)); msa.AddRange(Word(0)); msa.AddRange(Word(1));
        var track0 = new List<byte>();
        for (int i = 0; i < 4608; )
        {
            int run = 1;
            while (i + run < 4608 && disk[i + run] == disk[i] && run < 1000) run++;
            if (run > 4 || disk[i] == 0xE5) { track0.Add(0xE5); track0.Add(disk[i]); track0.AddRange(Word(run)); }
            else for (int k = 0; k < run; k++) track0.Add(disk[i]);
            i += run;
        }
        msa.AddRange(Word(track0.Count)); msa.AddRange(track0);
        msa.AddRange(Word(4608)); msa.AddRange(disk.Skip(4608).Take(4608));
        Assert.Equal(disk, StDisk.Sectors(msa.ToArray()));
    }

    [AvaloniaFact]
    public void Music_and_unpack_run_from_a_program()
    {
        var (r, _) = Stos("10 reserve as screen 5 : tempo 50 : music off : transpose 2", 1);
        Assert.True(r.Errors.Count == 0, r.Describe());
    }

    [AvaloniaFact]
    public void Files_are_read_with_ST_paths_from_the_top_of_the_disk()
    {
        var disk = Path.Combine(Path.GetTempPath(), "stos-disk-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(disk, "DATA"));
        Directory.CreateDirectory(Path.Combine(disk, "GAME"));
        File.WriteAllText(Path.Combine(disk, AdfDisk.DiskMarker), "GAMEDISK");
        File.WriteAllText(Path.Combine(disk, "DATA", "LEVEL.TXT"), "7\r\nSEVEN\r\n");
        var old = ResourceLoader.ProjectFolder;
        ResourceLoader.ProjectFolder = Path.Combine(disk, "GAME");
        try
        {
            var (r, v) = Stos("""
                10 open in #1,"\data\level.txt" : input #1,a,b$ : close #1
                20 c$="a\t" : c=len(c$)
                """);
            Assert.True(r.Errors.Count == 0, r.Describe());
            Assert.Equal(7, V(v, "a"));
            Assert.Equal("SEVEN", v["b$"]);
            Assert.Equal(3, V(v, "c"));                // STOS's strings have no escapes
        }
        finally { ResourceLoader.ProjectFolder = old; }
    }

    // ── Step 3: sprites that move and animate by themselves ───────────────
    [Fact]
    public void A_move_string_steps_loops_and_ends()
    {
        var m = StosMove.Parse("10(2,3,2)(1,-1,1)L");
        int x = 0;
        m.Begin(ref x);
        Assert.Equal(10, x);                     // the start
        var seen = new List<int>();
        for (int f = 0; f < 6; f++) { m.Tick(ref x); seen.Add(x); }
        Assert.Equal(new[] { 10, 13, 13, 16, 15, 10 }, seen.Take(6));   // every 2nd frame +3, twice; then -1; then again from 10
        var e = StosMove.Parse("(1,4,0)e10");
        int y = 0;
        e.Begin(ref y);
        for (int f = 0; f < 10; f++) e.Tick(ref y);
        Assert.Equal(10, y);                     // stops where E says, though 4 does not go into 10
        Assert.False(e.Active);
    }

    [Fact]
    public void An_anim_string_shows_each_image_for_its_frames()
    {
        var a = StosAnim.Parse("(5,2)(6,1)");
        int img = 0;
        a.Begin(ref img);
        var seen = new List<int> { img };
        for (int f = 0; f < 4; f++) { a.Tick(ref img); seen.Add(img); }
        Assert.Equal(new[] { 5, 5, 6, 6, 6 }, seen);   // no L: it stays on the last image
        Assert.False(a.Active);
    }

    [AvaloniaFact]
    public void A_program_can_wait_for_a_sprite_to_stop_moving()
    {
        // No wait vbl: the sprite moves on by itself while the program loops, as in STOS
        var (r, v) = Stos("""
            10 sprite 1,10,50,1
            20 move x 1,"(1,2,20)" : anim 1,"(3,1)(4,1)L" : move on : anim on
            30 repeat : until movon(1)=0
            40 x=x sprite(1) : i=1
            """, 4);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(50, V(v, "x"));
        Assert.Equal(1, V(v, "i"));
    }

    [AvaloniaFact]
    public void Move_on_starts_new_moves_but_not_ones_that_have_ended()
    {
        // The fall has ended; moving right must not make the sprite fall again (Parabellum)
        var (r, v) = Stos("""
            10 sprite 1,50,50,1
            20 move y 1,"(1,1,16)" : move on 1
            30 repeat : until movon(1)=0
            40 move x 1,"(1,2,8)" : move on 1
            50 repeat : until movon(1)=0
            60 x=x sprite(1) : y=y sprite(1)
            70 move off 1 : move x 1,"(1,1,4)" : move on 1 : move off 1 : move on 1
            80 if movon(1) > 0 then goto 80
            90 z=x sprite(1)
            """, 4);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(66, V(v, "x"));
        Assert.Equal(66, V(v, "y"));
        Assert.Equal(70, V(v, "z"));      // stopped by move off, started again by move on
    }

    [AvaloniaFact]
    public void Taking_a_string_from_a_string_takes_out_every_copy()
    {
        var (r, v) = Stos("10 wave=1 : r$=\"phase\"+(str$(wave)-\" \")+\".zol\" : s$=\"banana\"-\"an\"");
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal("phase1.zol", v["r$"]);
        Assert.Equal("ba", v["s$"]);
    }

    [AvaloniaFact]
    public void An_else_belongs_to_the_nearest_if()
    {
        // Zoltar: "if t=0 then x=... : if x<255 then ... else ..." - the Else is the inner If's
        var (r, v) = Stos("""
            10 t=0 : x=3 : a=0 : b=0 : c=0
            20 if t=0 then a=1 : if x<255 then b=1 else b=2 : c=9
            30 if t=1 then d=1 : if x<255 then e=1 else e=2
            40 if t=0 then if x>5 then f=1 else f=2 else f=3
            """);
        Assert.True(r.Errors.Count == 0, r.Describe());
        Assert.Equal(1, V(v, "a"));
        Assert.Equal(1, V(v, "b"));
        Assert.Equal(0, V(v, "c"));       // c=9 is the inner Else's
        Assert.False(v.ContainsKey("e") && V(v, "e") != 0);
        Assert.Equal(2, V(v, "f"));
    }

    [AvaloniaFact]
    public void The_mouse_is_found_inside_a_monitor_frame()
    {
        // The picture drawn at (40, 30), twice as big as the game: the mouse at its middle is the game's middle
        var g = new AmosGraphics();
        g.Screen(320, 200);
        g.PictureRect = new Avalonia.Rect(40, 30, 640, 400);
        Assert.Equal((160, 100), g.ToGamePixels(new Avalonia.Point(40 + 320, 30 + 200)));
        Assert.Equal((0, 0), g.ToGamePixels(new Avalonia.Point(40, 30)));
    }

    // ── Export: back to STOS's and AMOS's own files ──────────────────────
    [Fact]
    public void A_STOS_program_is_written_back_as_a_BAS_file()
    {
        var text = "10 print \"HI\": a = 5\n20 if a = 5 then goto 10 else b$ = \"x\" + str$ (a)\n30 screen copy back to physic : x# = 2.5\n40 a = 1 : rem hi\n";
        var bas = StosEncoder.Encode(StosDialect.Marker + "\n' STOS banks: X.BAS\n" + text, Program([Line(10, 0x8A)], (5, 0x82, new byte[32032])));
        Assert.True(StosTokenised.IsProgram(bas));
        Assert.Equal(text, StosTokenised.Decode(bas));
        Assert.Equal(5, Assert.Single(StosTokenised.ProgramBanks(bas)).Number);
        Assert.Throws<InvalidDataException>(() => StosEncoder.EncodeLines("print 1"));   // STOS needs line numbers
    }

    [Fact]
    public void An_AMOS_program_is_written_back_as_an_AMOS_file()
    {
        var typed = AmosDialect.Marker + "\nScreen Open 0,320,256,16,Lowres\nFor I=1 To 10\n  Ink I : Plot I,I\nNext I\nHELLO[3]\nProcedure HELLO[A]\n  Print A;\" \";Qsin(A,10)\nEnd Proc\n";
        var file = AmosEncoder.Encode(typed);
        Assert.True(AmosTokenised.IsTokenised(file));
        Assert.StartsWith("AMOS Basic v134 ", System.Text.Encoding.ASCII.GetString(file, 0, 16));   // not tested: AMOS tests it
        var text = AmosTokenised.Read(file).Text;
        // As AMOS lists it, and the same again when written once more
        Assert.Contains("Ink I : Plot I,I", text);
        Assert.Equal(text, AmosTokenised.Read(AmosEncoder.Encode(text)).Text);
        // Ink with one parameter is its own token ($1044), Plot with two too ($0E3C)
        var src = file.Skip(20).ToArray();
        bool Has(int token) => Enumerable.Range(0, src.Length / 2).Any(i => (src[2 * i] << 8 | src[2 * i + 1]) == token);
        Assert.True(Has(0x1044));
        Assert.True(Has(0x0E3C));
    }

    [Fact]
    public void ST_colours_are_shown_as_Hatari_shows_them()
    {
        // Measured in Hatari: each of the ST's 8 steps is 34 of 255
        Assert.Equal(0xEEEEEE, StPicture.Rgb(0x777));
        Assert.Equal(0x884400, StPicture.Rgb(0x420));
        Assert.Equal(0x666666, StPicture.Rgb(0x333));
        Assert.Equal(0xFFFFFF, StPicture.Rgb(0xFFF));      // the STE's brightest
        Assert.Equal(0x777, StPicture.ToSt(StPicture.Rgb(0x777)));
        Assert.Equal(0xFFF, StPicture.ToSt(0xFFFFFF));
        Assert.Equal(0x377, StPicture.ToSt(StPicture.Rgb(AmosMachine.StosDefaultPalette[15])));
    }

    [AvaloniaFact]
    public void Shift_turns_only_the_colours_from_the_first_one_given()
    {
        // Zoltar: shift 4,13 makes the stars (colours 13 - 15) twinkle and leaves the rest
        var (r, _) = Stos("10 palette $0,$111,$222,$333,$444,$555,$666,$777,$1,$2,$3,$4,$5,$6,$7,$70\n20 shift 1,13\n30 wait 3", 1);
        Assert.True(r.Errors.Count == 0, r.Describe());
        var p = AmosRunner.Amos!.StosPalette;
        Assert.Equal(StPicture.Rgb(0x111), p[1]);         // stays
        Assert.Equal(StPicture.Rgb(0x5), p[12]);          // stays
        var turned = new[] { p[13], p[14], p[15] }.Select(StPicture.ToSt).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { 0x6, 0x7, 0x70 }, turned);   // the same three colours, gone round
    }
}
