namespace AmosLikeBasic.Tests;

// Songs written as ProTracker modules, and read back
public class ModExportTests
{
    private static string Folder()
    {
        var f = Path.Combine(Path.GetTempPath(), "amos-mod-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(f);
        return f;
    }

    // A song with a sampled instrument and a synth one, in 16-row patterns
    private static TrackerSong Song(string folder)
    {
        string wav = Path.Combine(folder, "tone.wav");
        var tone = Enumerable.Range(0, 2205).Select(i => (float)Math.Sin(2 * Math.PI * i * 100 / 22050)).ToArray();
        SampleBank.WriteWav(wav, new SampleData(tone, 22050));
        var song = new TrackerSong { Title = "Export", Speed = 4, Tempo = 140, Channels = 4, Mode = "MOD" };
        song.Instruments.Clear();
        song.Instruments.Add(new TrackerInstrument { Name = "Sampled", Wave = "Sample", Sample = wav, SampleNote = 60, LoopStart = 0, LoopEnd = 2205,
            Volume = 0.5, DefaultVolume = 48, Attack = 0, Decay = 0, Sustain = 100, Release = 15 });
        song.Instruments.Add(new TrackerInstrument { Name = "Synth", Wave = "Square", Volume = 0.3, Attack = 0, Decay = 0, Sustain = 100, Release = 50 });
        song.Patterns.Clear();
        song.Order.Clear();
        for (int i = 0; i < 2; i++)
        {
            song.Patterns.Add(new TrackerPattern(16));
            song.Order.Add(i);
        }
        var p = song.Patterns[0];
        p[0, 0] = TrackerCell.Parse("C-4 01 30 ...");
        p[1, 0] = TrackerCell.Parse("--- .. .. 210");
        p[0, 1] = TrackerCell.Parse("A-4 02 .. J47");
        p[2, 1] = TrackerCell.Parse("E-5 .. .. ...");
        p[4, 2] = TrackerCell.Parse("--- .. .. V20");
        p[8, 1] = TrackerCell.Parse("=== .. .. ...");
        song.Patterns[1][0, 0] = TrackerCell.Parse("G-4 01 .. ...");
        song.Patterns[1][4, 3] = TrackerCell.Parse("--- .. .. B00");
        return song;
    }

    private static TrackerSong Back(byte[] mod, string folder) => ModImport.Import(mod, "back", folder, folder).Song;

    [Fact]
    public void A_song_goes_to_MOD_and_comes_back_with_its_notes_and_effects()
    {
        string folder = Folder();
        var r = ModExport.Write(Song(folder), (n, t) => ChiptuneSynth.RenderNotes(n, t));
        Assert.Equal("M.K.", System.Text.Encoding.ASCII.GetString(r.Bytes, 1080, 4));
        var back = Back(r.Bytes, folder);

        Assert.Equal(2, back.Order.Count);
        var p = back.Patterns[back.Order[0]];
        // The notes as they were: the sample's tuned onto ProTracker's octaves comes back moved, but
        // sounds at the same pitch (below); the synth's notes are where they were struck
        Assert.True(p[0, 0].Note >= 0 && p[0, 1].Note >= 0 && p[2, 1].Note >= 0);
        Assert.Equal(7, p[2, 1].Note - p[0, 1].Note);
        // The volume column as Cxx, the arpeggio as 0xy, a note off as C00, the speed and tempo as Fxx
        Assert.Equal(('C', 0x30), (p[0, 0].Effect, p[0, 0].Param));
        Assert.Equal(('0', 0x47), (p[0, 1].Effect, p[0, 1].Param));
        Assert.Equal(('C', 0), (p[8, 1].Effect, p[8, 1].Param));
        Assert.Contains(Enumerable.Range(0, 4).Select(c => p[0, c]), c => c.Effect == 'F' && c.Param == 4);
        Assert.Contains(Enumerable.Range(0, 4).Select(c => p[0, c]), c => c.Effect == 'F' && c.Param == 140);
        // A slide of a semitone a tick in sixteenths comes back as about that
        Assert.Equal('2', p[1, 0].Effect);
        Assert.InRange(p[1, 0].Param, 14, 18);
        // V (the song's volume) has nothing in a MOD
        Assert.Equal('\0', p[4, 2].Effect);
        Assert.Contains(r.Notes, n => n.Contains("Vxx"));
        // The 16-row places end with a break, and the jump goes to where place 0 starts
        Assert.Contains(Enumerable.Range(0, 4).Select(c => p[15, c]), c => c.Effect == 'D' && c.Param == 0);
        var q = back.Patterns[back.Order[1]];
        Assert.Equal(('B', 0), (q[4, 3].Effect, q[4, 3].Param));
        Assert.Contains(r.Notes, n => n.Contains("played into"));
    }

    [Fact]
    public void A_sample_plays_at_its_pitch()
    {
        string folder = Folder();
        var song = Song(folder);
        var r = ModExport.Write(song, (n, t) => ChiptuneSynth.RenderNotes(n, t));
        var back = Back(r.Bytes, folder);
        var p = back.Patterns[back.Order[0]];
        var inst = back.Instruments[p[0, 0].Instrument - 1];
        var data = SampleBank.Get(inst.Sample)!;
        Assert.Equal(48, inst.DefaultVolume);
        // C-4 played the WAV's 100 Hz tone at its own rate: 100 Hz still, on the note it has come back on
        double rate = data.Rate * Math.Pow(2, (p[0, 0].Note - inst.SampleNote) / 12.0);
        var ups = Enumerable.Range(1, data.Data.Length - 1).Where(i => data.Data[i - 1] < 0 && data.Data[i] >= 0).ToList();
        Assert.InRange(rate * (ups.Count - 1) / (ups[^1] - ups[0]), 98.5, 101.5);
        // in whole octaves from where it was written: C-4 as C-2 or C-3
        Assert.Equal(0, (p[0, 0].Note - 60) % 12);
        Assert.True(data.Data.Max(Math.Abs) > 0.3);
    }

    [Fact]
    public void A_synth_instrument_over_a_wide_range_is_played_into_several_samples()
    {
        string folder = Folder();
        var song = Song(folder);
        var p = song.Patterns[1];
        p[8, 1] = TrackerCell.Parse("C-2 02 .. ...");
        p[10, 1] = TrackerCell.Parse("C-7 .. .. ...");
        var r = ModExport.Write(song, (n, t) => ChiptuneSynth.RenderNotes(n, t));
        var back = Back(r.Bytes, folder);
        var q = back.Patterns[back.Order[1]];
        // Five octaves apart, so two samples, each with its notes inside ProTracker's octaves
        Assert.NotEqual(0, q[8, 1].Instrument);
        Assert.NotEqual(0, q[10, 1].Instrument);
        Assert.NotEqual(q[8, 1].Instrument, q[10, 1].Instrument);
        Assert.DoesNotContain(r.Notes, n => n.Contains("moved by octaves"));
        foreach (var inst in back.Instruments.Where(i => i.Name.StartsWith("Synth")))
            Assert.True(SampleBank.Get(inst.Sample)!.Data.Max(Math.Abs) > 0.05, inst.Name + " has sound");
    }

    [Fact]
    public void A_longer_pattern_goes_over_two_and_more_channels_get_their_tag()
    {
        string folder = Folder();
        var song = new TrackerSong { Channels = 6 };
        song.Patterns.Clear();
        song.Order.Clear();
        song.Patterns.Add(new TrackerPattern(96));
        song.Order.Add(0);
        string wav = Path.Combine(folder, "noise.wav");
        SampleBank.WriteWav(wav, new SampleData(Enumerable.Range(0, 1000).Select(i => (float)Math.Sin(i * 0.3)).ToArray(), 8287));
        song.Instruments.Clear();
        song.Instruments.Add(new TrackerInstrument { Name = "S", Wave = "Sample", Sample = wav, SampleNote = 60, Attack = 0, Decay = 0, Sustain = 100 });
        song.Patterns[0][0, 5] = TrackerCell.Parse("C-4 01 .. ...");
        song.Patterns[0][70, 5] = TrackerCell.Parse("D-4 01 .. ...");
        var r = ModExport.Write(song);
        Assert.Equal("6CHN", System.Text.Encoding.ASCII.GetString(r.Bytes, 1080, 4));
        var back = Back(r.Bytes, folder);
        Assert.Equal(2, back.Order.Count);
        Assert.Equal(60, back.Patterns[back.Order[0]][0, 5].Note);
        Assert.Equal(62, back.Patterns[back.Order[1]][6, 5].Note);
        // The second half is 32 rows: it ends with a break
        Assert.Contains(Enumerable.Range(0, 6).Select(c => back.Patterns[back.Order[1]][31, c]), c => c.Effect == 'D');
    }
}
