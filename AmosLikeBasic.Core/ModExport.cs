using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AmosLikeBasic;

// Writes a tracker song as a ProTracker module (.mod), for the Amiga and for other trackers and
// players. It works as XmExport does, within what a MOD can hold:
//  - one sample an instrument, 31 in all, 8-bit, at most 128 KB each;
//  - a sampled instrument goes as its sample, tuned with a finetune; any other is played by the synth
//    into a sample at one note. Samples left over go to the instruments that play over the widest
//    range of notes: each takes a part of their notes, played at a note of its own, so that a
//    sound is not stretched far from where it was played;
//  - the notes are ProTracker's three octaves (C-1 to B-3, the tracker's C-3 to B-5 as it reads a
//    MOD): a sample is tuned so that its notes land there, and notes still outside move by octaves;
//  - slides are in periods, worked out at the note the channel plays (as ModImport reads them back);
//  - patterns have 64 rows: a longer place goes over several, a shorter one ends with a Dxx;
//  - the volume column becomes Cxx, a note off C00, where the cell has no effect of its own;
//  - what a MOD has nothing for (the volume column beside an effect, Gxx, Hxx, Ixx as effects, the
//    XM-style ones, envelopes after the note off) is left out, and the notes say so.
public static class ModExport
{
    public sealed record Result(byte[] Bytes, List<string> Notes);

    private const int MaxSamples = 31, MaxBytes = 65535 * 2, MaxOrder = 128, Rows = 64;
    private const double C2Rate = 8287.137;    // PAL: period 428, the tracker's note 60
    private const int LowNote = 48, HighNote = 83;   // C-1 and B-3 in ProTracker
    private const double MaxHoldSeconds = 6;

    private static readonly int[] Periods =
    {
        856, 808, 762, 720, 678, 640, 604, 570, 538, 508, 480, 453,
        428, 404, 381, 360, 339, 320, 302, 285, 269, 254, 240, 226,
        214, 202, 190, 180, 170, 160, 151, 143, 135, 127, 120, 113,
    };

    // A sample of the module: some of an instrument's notes, and how they are played
    private sealed class Slot
    {
        public int Instrument;                  // the tracker's (1 –)
        public List<int> Notes = new();         // the notes it plays (rising)
        public int Number;                      // the MOD's sample (1 – 31)
        public bool Plain;                      // the instrument's own sample
        public int RenderNote;                  // a synth one: the note played into it
        public int Hold;                        // and for how many ticks
        public XmExport.XmSample Sample = new();
        public int Offset;                      // MOD note = the tracker's note + Offset
        public int Finetune;                    // eighths of a semitone, -8 – 7
        public double Ratio = 1;                // the sample's rate here against its source's
        public double SourceRate;               // the source plays at its pitch on SourceNote at this rate
        public int SourceNote;
        public int Volume = 64;
        public byte[] Data = Array.Empty<byte>();
        public int LoopStart, LoopLength;       // in bytes, even
    }

    // render: plays notes of instruments into sound (ChiptuneSynth.RenderNotes), for the instruments
    // that are not plain samples; without it they are left out
    public static Result Write(TrackerSong song,
        Func<IReadOnlyList<ChiptuneSynth.NoteJob>, int, List<float[]>>? render = null)
    {
        var notes = new List<string>();
        var lost = new SortedDictionary<string, int>();
        void Lost(string what, int n = 1) => lost[what] = lost.GetValueOrDefault(what) + n;
        int channels = Math.Max(4, song.Channels);

        // The places as heard, the filter and pulse settings made instruments of their own
        var places = Enumerable.Range(0, song.Order.Count).Select(pos => XmExport.Copy(song.Composed(pos), song.Channels)).ToList();
        var (variants, asPlayed) = XmExport.Variants(song, places, lost, MaxSamples);
        var uses = XmExport.Uses(song, places, Enumerable.Range(0, places.Count).ToList());
        double ticksPerSecond = song.Tempo * 0.4;
        int maxTicks = (int)(MaxHoldSeconds * ticksPerSecond);

        // The instruments the song plays, as many as there are samples
        var used = uses.Keys.Where(i => i <= variants.Count).OrderBy(i => i).ToList();
        if (render == null)
        {
            int synth = used.Count(i => !IsPlain(variants[i - 1]));
            if (synth > 0) notes.Add("The synth's instruments were left out.");
            used = used.Where(i => IsPlain(variants[i - 1])).ToList();
        }
        if (used.Count > MaxSamples)
        {
            notes.Add($"A MOD has at most {MaxSamples} samples: {used.Count - MaxSamples} instruments above that are left out.");
            used = used.Take(MaxSamples).ToList();
        }

        // A sample each, then the rest to the instruments that play the widest ranges
        var slots = used.Select(i => new Slot { Instrument = i, Notes = uses[i].Notes.OrderBy(n => n).ToList(), Plain = IsPlain(variants[i - 1]) }).ToList();
        while (slots.Count < MaxSamples)
        {
            var wide = slots.Where(s => !s.Plain && s.Notes.Count > 1).OrderByDescending(s => s.Notes[^1] - s.Notes[0]).FirstOrDefault();
            if (wide == null || wide.Notes[^1] - wide.Notes[0] < 3) break;
            int half = wide.Notes.Count / 2;
            slots.Insert(slots.IndexOf(wide) + 1, new Slot { Instrument = wide.Instrument, Notes = wide.Notes.Skip(half).ToList() });
            wide.Notes = wide.Notes.Take(half).ToList();
        }
        for (int k = 0; k < slots.Count; k++) slots[k].Number = k + 1;

        // The sounds: plain samples as they are, the rest played by the synth
        var jobs = new List<ChiptuneSynth.NoteJob>();
        var jobSlots = new List<Slot>();
        foreach (var s in slots)
        {
            var inst = variants[s.Instrument - 1];
            s.Volume = Math.Clamp(inst.DefaultVolume, 0, 64);
            if (s.Plain)
            {
                var data = SampleBank.Get(inst.Sample)!;
                s.Sample.Raw = data.Data.Select(v => (float)(v * inst.Volume)).ToArray();
                if (inst.LoopEnd > inst.LoopStart && inst.LoopStart < data.Data.Length)
                {
                    s.Sample.LoopStart = inst.LoopStart;
                    s.Sample.LoopLength = Math.Min(inst.LoopEnd, data.Data.Length) - inst.LoopStart;
                }
                (s.SourceRate, s.SourceNote) = (data.Rate, inst.SampleNote);
                continue;
            }
            var use = uses[s.Instrument];
            s.RenderNote = s.Notes[s.Notes.Count / 2];
            s.Hold = Math.Clamp(s.Notes.Max(n => use.Holds[n] > 0 ? use.Holds[n] : use.Hold), 1, maxTicks);
            var copy = TrackerSong.FromJson(new TrackerSong { Instruments = { inst } }.ToJson()).Instruments[0];
            copy.Pan = 0;
            copy.DefaultVolume = 64;
            jobs.Add(new ChiptuneSynth.NoteJob(copy, s.RenderNote, s.Hold, asPlayed.GetValueOrDefault(s.Instrument)));
            jobSlots.Add(s);
        }
        if (jobs.Count > 0)
        {
            // How loud the synth plays a plain square at full volume, as XmExport measures it
            var reference = new TrackerInstrument { Wave = "Square", Volume = 0.5, Attack = 0, Decay = 0, Sustain = 100, Release = 0 };
            var all = render!(jobs.Prepend(new ChiptuneSynth.NoteJob(reference, 60, (int)ticksPerSecond)).ToList(), song.Tempo);
            float gain = all[0].Skip(all[0].Length / 2).Select(Math.Abs).DefaultIfEmpty(0.5f).Max() / 0.5f;
            if (gain <= 0) gain = 1;
            for (int j = 0; j < jobSlots.Count; j++)
            {
                var s = jobSlots[j];
                s.Sample.Raw = all[j + 1].Select(v => v / gain).ToArray();
                XmExport.Shorten(s.Sample, s.RenderNote, variants[s.Instrument - 1], ticksPerSecond, s.Hold >= maxTicks);
                (s.SourceRate, s.SourceNote) = (ChiptuneSynth.SampleRate, s.RenderNote);
            }
            int instruments = jobSlots.Select(s => s.Instrument).Distinct().Count();
            notes.Add($"{instruments} instrument{(instruments == 1 ? " is" : "s are")} the synth's, played into {jobs.Count} sample{(jobs.Count == 1 ? "" : "s")}.");
        }

        Tune(slots);

        // 8-bit, one size for all: the loudest at full scale
        float peak = slots.SelectMany(s => s.Sample.Raw).Select(Math.Abs).DefaultIfEmpty(0).Max();
        float scale = peak > 0 ? 0.99f / peak : 1;
        int cut = 0;
        foreach (var s in slots) cut += Make8Bit(s, scale) ? 1 : 0;
        if (cut > 0) notes.Add($"{cut} sample{(cut == 1 ? " was" : "s were")} longer than a MOD's 128 KB and cut there.");

        // The cells, place by place, each in patterns of 64 rows
        var chunks = new List<ModRow[]>();
        var firstChunk = new int[places.Count];
        var state = Enumerable.Range(0, channels).Select(_ => new Channel()).ToArray();
        var slotOf = slots.GroupBy(s => s.Instrument).ToDictionary(g => g.Key, g => g.ToList());
        int moved = 0;
        for (int pos = 0; pos < places.Count; pos++)
        {
            var p = places[pos];
            firstChunk[pos] = chunks.Count;
            var rows = new ModRow[p.Rows];
            for (int r = 0; r < p.Rows; r++)
            {
                rows[r] = new ModRow(channels);
                for (int c = 0; c < channels; c++)
                    rows[r].Cells[c] = c < song.Channels ? Cell(p[r, c], state[c], slotOf, Lost, ref moved) : default;
            }
            for (int at = 0; at < rows.Length; at += Rows) chunks.Add(rows.Skip(at).Take(Rows).ToArray());
        }
        if (moved > 0) notes.Add($"{moved} note{(moved == 1 ? " was" : "s were")} outside ProTracker's three octaves and moved by octaves into them.");

        // The jumps go to where the places start now; a place shorter than 64 rows ends with a break
        for (int pos = 0; pos < places.Count; pos++)
        {
            int end = pos + 1 < places.Count ? firstChunk[pos + 1] : chunks.Count;
            for (int k = firstChunk[pos]; k < end; k++)
            {
                var rows = chunks[k];
                foreach (var row in rows)
                    for (int c = 0; c < channels; c++)
                    {
                        ref var cell = ref row.Cells[c];
                        if (cell.Effect == 0xB) cell.Param = cell.Param < places.Count ? Math.Min(firstChunk[cell.Param], MaxOrder - 1) : 0;
                        else if (cell.Effect == 0xD)
                        {
                            int target = (cell.Param >> 4) * 10 + (cell.Param & 15);
                            if (target >= Rows) { Lost("Dxx to a row past 64"); target = 0; }
                            cell.Param = target / 10 << 4 | target % 10;
                        }
                    }
                if (rows.Length < Rows && !rows[^1].Cells.Any(x => x.Effect is 0xB or 0xD))
                {
                    int free = Array.FindIndex(rows[^1].Cells, x => x.Effect == 0 && x.Param == 0);
                    if (free < 0) { free = channels - 1; Lost("an effect where a short pattern ends (made a Dxx)"); }
                    rows[^1].Cells[free].Effect = 0xD;
                    rows[^1].Cells[free].Param = 0;
                }
            }
        }

        // The speed and tempo, if not ProTracker's own, at the very start
        if (chunks.Count > 0 && chunks[0].Length > 0)
        {
            var first = chunks[0][0].Cells;
            var want = new List<int>();
            if (song.Speed != 6) want.Add(Math.Clamp(song.Speed, 1, 31));
            if (song.Tempo != 125) want.Add(Math.Clamp(song.Tempo, 32, 255));
            foreach (int f in want)
            {
                if (first.Any(x => x.Effect == 0xF && (x.Param < 32) == (f < 32))) continue;
                int free = Array.FindIndex(first, x => x.Effect == 0 && x.Param == 0);
                if (free < 0) { Lost("the song's speed or tempo (no room for an Fxx on the first row)"); continue; }
                first[free].Effect = 0xF;
                first[free].Param = f;
            }
        }

        // The same patterns once
        var patterns = new List<ModRow[]>();
        var order = new List<int>();
        var keys = new Dictionary<string, int>();
        foreach (var rows in chunks)
        {
            string key = string.Join(";", rows.Select(r => string.Join(",", r.Cells.Select(x => $"{x.Sample}.{x.Period}.{x.Effect}.{x.Param}")))) + ";" + rows.Length;
            if (!keys.TryGetValue(key, out int index))
            {
                keys[key] = index = patterns.Count;
                patterns.Add(rows);
            }
            order.Add(index);
        }
        if (order.Count > MaxOrder)
        {
            notes.Add($"The song is {order.Count} patterns long, and a MOD at most {MaxOrder}: the rest is left out.");
            order = order.Take(MaxOrder).ToList();
        }
        int patternCount = order.Max() + 1;

        var bytes = new MemoryStream();
        var w = new BinaryWriter(bytes);
        XmExport.Text(w, song.Title, 20);
        for (int k = 0; k < MaxSamples; k++)
        {
            var s = k < slots.Count ? slots[k] : null;
            var name = s == null ? "" : variants[s.Instrument - 1].Name + (slotOf[s.Instrument].Count > 1 ? " " + TrackerCell.NoteName(s.Notes[0]) : "");
            XmExport.Text(w, name, 22);
            Word(w, (s?.Data.Length ?? 0) / 2);
            w.Write((byte)((s?.Finetune ?? 0) & 15));
            w.Write((byte)(s?.Volume ?? 0));
            Word(w, s != null && s.LoopLength > 0 ? s.LoopStart / 2 : 0);
            Word(w, s != null && s.LoopLength > 0 ? s.LoopLength / 2 : 1);
        }
        w.Write((byte)order.Count);
        w.Write((byte)127);
        var table = new byte[MaxOrder];
        for (int i = 0; i < order.Count; i++) table[i] = (byte)order[i];
        w.Write(table);
        string tag = channels == 4 ? (patternCount > 64 ? "M!K!" : "M.K.") : channels < 10 ? $"{channels}CHN" : $"{channels}CH";
        w.Write(System.Text.Encoding.ASCII.GetBytes(tag));
        for (int i = 0; i < patternCount; i++)
        {
            var rows = patterns[i];
            for (int r = 0; r < Rows; r++)
                for (int c = 0; c < channels; c++)
                {
                    var x = r < rows.Length ? rows[r].Cells[c] : default;
                    w.Write((byte)((x.Sample & 0xF0) | (x.Period >> 8 & 15)));
                    w.Write((byte)x.Period);
                    w.Write((byte)((x.Sample & 15) << 4 | (x.Effect & 15)));
                    w.Write((byte)x.Param);
                }
        }
        foreach (var s in slots) w.Write(s.Data);
        if (lost.Count > 0)
            notes.Add("Left out, as a MOD has no room for it: " + string.Join(", ", lost.Select(kv => $"{kv.Key} ({kv.Value})")) + ".");
        return new Result(bytes.ToArray(), notes);
    }

    // A sampled instrument that a MOD plays as it is: its sample with nothing of the synth's, and no
    // envelope that a MOD would lose (it starts at full volume and stays there while held)
    private static bool IsPlain(TrackerInstrument i) =>
        XmExport.IsPlainSample(i) && SampleBank.Get(i.Sample) != null && i.Attack <= 1 && (i.Sustain >= 100 || i.Decay <= 1)
        && i.Envelope.Count < 2 && i.FadeOut <= 0;

    // ── Tuning ──────────────────────────────────────────────────────

    // The offset, finetune and new rate that play each sample on the MOD's notes at its pitch: on
    // note n + Offset with Finetune, as its source sounds on n. An instrument's samples share one
    // offset in whole octaves, so that its notes keep their names (the tracker's C-4 is C-2, C-5 is
    // C-3 ...) and the same notes as it was written, within ProTracker's three octaves if they fit:
    //  - a synth one the highest, so that it is played into the sample at as high a rate as can be;
    //  - a plain sample the nearest to its rate as it is, which is kept (with a finetune) when it
    //    is within half a semitone of it;
    // and lower by octaves while a sample is longer than 128 KB.
    private static void Tune(List<Slot> slots)
    {
        foreach (var group in slots.GroupBy(s => s.Instrument))
        {
            var list = group.ToList();
            int lo = list.Min(s => s.Notes[0]), hi = list.Max(s => s.Notes[^1]);
            // Too wide for three octaves: each sample on its own notes
            var sets = hi - lo > HighNote - LowNote ? list.Select(s => new List<Slot> { s }).ToList() : new List<List<Slot>> { list };
            foreach (var set in sets)
            {
                int min = LowNote - set.Min(s => s.Notes[0]), max = HighNote - set.Max(s => s.Notes[^1]);
                var first = set[0];
                double X(Slot s) => 12 * Math.Log2(s.SourceRate / C2Rate) + 60 - s.SourceNote;   // the offset at its rate
                bool Fits(int off) => set.All(s => Math.Max(1, s.Sample.Raw.Length) * Math.Pow(2, (off - X(s)) / 12) <= MaxBytes);
                var octaves = Enumerable.Range(-8, 17).Select(k => 12 * k).Where(o => o >= min && o <= max).ToList();
                if (octaves.Count == 0) octaves.Add(min <= max ? max : 12 * (int)Math.Round(((LowNote + HighNote) / 2.0 - set[0].Notes[set[0].Notes.Count / 2]) / 12));
                int off = first.Plain ? octaves.MinBy(o => Math.Abs(o - X(first))) : octaves.Max();
                while (!Fits(off) && off > -96) off -= 12;
                foreach (var s in set)
                {
                    double x = X(s);
                    s.Offset = off;
                    if (s.Plain && Math.Abs(off - x) < 0.5)
                    {
                        s.Finetune = Math.Clamp((int)Math.Round((x - off) * 8), -8, 7);
                        s.Ratio = 1;
                    }
                    else s.Ratio = Math.Pow(2, (off - x) / 12);
                }
            }
        }
    }

    // The sample at its new rate, as 8-bit, cut at 128 KB (true if it had to be)
    private static bool Make8Bit(Slot s, float scale)
    {
        var src = s.Sample.Raw;
        double ratio = s.Ratio;
        int n = Math.Max(2, (int)Math.Round(src.Length * ratio));
        var dst = new float[n];
        for (int i = 0; i < n; i++)
        {
            if (Math.Abs(ratio - 1) < 1e-9) { dst[i] = i < src.Length ? src[i] : 0; continue; }
            if (ratio < 1)
            {
                // Fewer samples: the average of those each one stands for
                int a = (int)(i / ratio), b = Math.Max(a + 1, (int)((i + 1) / ratio));
                double sum = 0;
                for (int k = a; k < b && k < src.Length; k++) sum += src[k];
                dst[i] = (float)(sum / (b - a));
            }
            else
            {
                double at = i / ratio;
                int k = (int)at;
                float f = (float)(at - k);
                float v0 = k < src.Length ? src[k] : 0, v1 = k + 1 < src.Length ? src[k + 1] : v0;
                dst[i] = v0 + (v1 - v0) * f;
            }
        }
        int loopStart = (int)Math.Round(s.Sample.LoopStart * ratio) & ~1;
        int loopLength = s.Sample.LoopLength > 0 ? Math.Max(2, (int)Math.Round(s.Sample.LoopLength * ratio) & ~1) : 0;
        int length = loopLength > 0 ? loopStart + loopLength : n + (n & 1);
        bool cut = length > MaxBytes;
        if (cut)
        {
            length = MaxBytes;
            if (loopStart + loopLength > length) loopLength = 0;
        }
        s.Data = new byte[length];
        for (int i = 0; i < length; i++)
            s.Data[i] = (byte)(sbyte)Math.Clamp((int)Math.Round((i < n ? dst[i] : 0) * scale * 127), -128, 127);
        s.LoopStart = loopLength > 0 ? loopStart : 0;
        s.LoopLength = loopLength;
        return cut;
    }

    // ── The cells ───────────────────────────────────────────────────

    private struct ModCell
    {
        public int Sample, Period, Effect, Param;
    }

    private sealed class ModRow
    {
        public readonly ModCell[] Cells;
        public ModRow(int channels) => Cells = new ModCell[channels];
    }

    // What a channel has: the tracker's instrument, the sample it plays, the note and the volume
    private sealed class Channel
    {
        public int Instrument;
        public Slot? Slot;
        public int Note = 60;          // the MOD's note it plays (for the slides)
        public int Volume = -1;        // -1: not known (a volume slide)
    }

    private static ModCell Cell(TrackerCell cell, Channel ch, Dictionary<int, List<Slot>> slotOf, Action<string, int> lost, ref int moved)
    {
        var m = new ModCell();
        if (cell.Instrument > 0) ch.Instrument = cell.Instrument;
        slotOf.TryGetValue(ch.Instrument, out var slots);
        bool glide = cell.Effect is '3' or '5';
        int modNote = -1;

        if (cell.Note >= 0 && slots != null)
        {
            var slot = glide && ch.Slot != null && ch.Slot.Instrument == ch.Instrument ? ch.Slot
                : slots.MinBy(s => Math.Min(Math.Abs(cell.Note - s.Notes[0]), Math.Abs(cell.Note - s.Notes[^1])))!;
            modNote = cell.Note + slot.Offset;
            if (modNote < LowNote || modNote > HighNote)
            {
                moved++;
                while (modNote < LowNote) modNote += 12;
                while (modNote > HighNote) modNote -= 12;
            }
            m.Period = Periods[modNote - LowNote];
            if (cell.Instrument > 0 || slot != ch.Slot)
            {
                m.Sample = slot.Number;
                // A sample number sets the sample's volume; a volume set before is set again
                if (cell.Instrument == 0 && ch.Volume >= 0 && ch.Volume != slot.Volume && cell.Effect == '\0' && cell.Volume < 0)
                    cell = new TrackerCell(cell.Note, cell.Instrument, 'C', ch.Volume, cell.Volume);
                ch.Volume = slot.Volume;
            }
            ch.Slot = slot;
            if (!glide) ch.Note = modNote;
        }
        else if (cell.Instrument > 0 && slots != null)
        {
            // An instrument without a note: its volume, and the sample for the notes after
            var slot = ch.Slot != null && ch.Slot.Instrument == cell.Instrument ? ch.Slot : slots[0];
            m.Sample = slot.Number;
            ch.Slot = slot;
            ch.Volume = slot.Volume;
        }
        else if (cell.Note >= 0 && cell.Note != TrackerCell.NoteOff && slots == null && ch.Instrument > 0)
            lost("notes of instruments left out", 1);

        var (e, p) = Effect(cell, ch, modNote, lost);
        if (cell.Note == TrackerCell.NoteOff)
        {
            if (e == 0 && p == 0 && cell.Volume < 0) (e, p) = (0xC, 0);
            else lost("note offs beside an effect", 1);
        }
        if (cell.Volume >= 0)
        {
            if (e == 0 && p == 0) (e, p) = (0xC, Math.Min(cell.Volume, 64));
            else lost("the volume column beside an effect", 1);
        }
        if (e == 0xC) ch.Volume = p;
        else if (e == 0xA || (e == 0xE && (p >> 4) is 0xA or 0xB) || e is 5 or 6) ch.Volume = -1;
        m.Effect = e;
        m.Param = p;
        return m;
    }

    // The tracker's effect as the MOD's number and parameter (0 0: none). Slides in sixteenths of a
    // semitone become periods at the note the channel plays (or glides to)
    private static (int, int) Effect(TrackerCell cell, Channel ch, int modNote, Action<string, int> lost)
    {
        char e = cell.Effect;
        int p = cell.Param, x = p >> 4, y = p & 15;
        int period = Periods[Math.Clamp((e is '3' or '5' && modNote >= 0 ? modNote : ch.Note) - LowNote, 0, Periods.Length - 1)];
        int Units(int sixteenths) => sixteenths == 0 ? 0 : (int)Math.Round(period * (1 - Math.Pow(2, -sixteenths / 192.0)));
        switch (e)
        {
            case '\0': return (0, 0);
            case '0': case 'J': return (0, p);
            case '1': case '2': case '3': return (e - '0', p == 0 ? 0 : Math.Clamp(Units(p), 1, 255));
            case '9': return (9, Math.Clamp((int)Math.Round(p * (ch.Slot?.Ratio ?? 1)), 0, 255));   // the sample at its new rate
            case >= '4' and <= '8': return (e - '0', p);
            case 'A': return (0xA, p);
            case 'B': return (0xB, p);
            case 'C': return (0xC, Math.Min(p, 64));
            case 'D': return (0xD, p);
            case 'F': return (0xF, p);
            case 'E':
                if (x is 1 or 2) return (0xE, x << 4 | (y == 0 ? 0 : Math.Clamp(Units(y), 1, 15)));
                return (0xE, p);
            case 'G': lost("Gxx (filter frequency)", 1); return (0, 0);
            case 'H': lost("Hxx (filter resonance)", 1); return (0, 0);
            case 'I': lost("Ixx (pulse width)", 1); return (0, 0);
            default: lost(e + "xx", 1); return (0, 0);
        }
    }

    private static void Word(BinaryWriter w, int v)
    {
        w.Write((byte)(v >> 8));
        w.Write((byte)v);
    }
}
