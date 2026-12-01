using System;

namespace AmosLikeBasic;

// The music of STOS BASIC: a tune from a music bank played on the YM2149 fifty times a second,
// as STOS's player does it. A tune ($19631969) has a tempo and three voices, each a list of words:
//
//   - a note: the low byte is the note (1 the lowest C, 0 silence; with noise on, the noise's
//     pitch), the high byte how long it lasts (an index into 1, 2, 4, 6, 8, 12, 16, 24, 32, 48 rows);
//   - $80xx: the end of the voice: it stops, or plays again from its loop point;
//   - $C0 + k in the high byte, and a word with an offset: an envelope (k = 0 the noise's pitch,
//     1 the volume, 2 the pitch) or a loop back to the offset (k = 3, the count in the low byte,
//     0 for ever);
//   - $A0 + k in the high byte: tone or noise (k = 0 tone, 1 noise, 2 noise off, 3 noise on with its
//     pitch in the low byte), envelopes off (4 noise, 5 volume, 6 pitch), and the voice's loudest
//     volume (7, in the low byte).
//
// An envelope is a list of 4-byte steps: how fast (a step every 100 / speed frames), how many times,
// and by how much (a word) the volume, pitch or noise changes; a byte with bit 7 ends it, and with
// the rest not 0 starts it again. The volume of a voice comes from its envelope only.
public sealed class StosMusic
{
    public const uint TuneMagic = 0x19631969;

    private static readonly int[] Lengths = [1, 2, 4, 6, 8, 12, 16, 24, 32, 48];

    // The tone periods of the YM2149 at 2 MHz for notes 1 – 96, from the lowest C (32.7 Hz) up
    private static readonly int[] Periods = BuildPeriods();

    private static int[] BuildPeriods()
    {
        var p = new int[97];
        for (int n = 1; n <= 96; n++) p[n] = (int)Math.Round(125000 / (32.703 * Math.Pow(2, (n - 1) / 12.0)));
        return p;
    }

    private sealed class Voice
    {
        public int Wait, Position, LoopCount, LoopTarget;
        public bool VolumeEnvelope, PitchEnvelope, NoiseMode;
    }

    private sealed class Slot
    {
        public int Speed, Counter, Step, Multiplier = 1, Count, Index, List;
    }

    private readonly byte[] _data;
    private readonly int _tune;
    private readonly Voice[] _voices = { new(), new(), new() };
    // 0 – 5: the pitch (2v) and volume (2v + 1) envelopes of the voices, 6: the noise's pitch
    private readonly Slot[] _slots = { new(), new(), new(), new(), new(), new(), new() };
    public readonly byte[] Registers = new byte[14];
    private readonly int[] _loudest = { 15, 15, 15 };
    private int _tempoCount;
    public int Tempo;
    public int Transpose;
    public bool Ended;

    public StosMusic(byte[] bank, int tuneStart)
    {
        _data = bank;
        _tune = tuneStart;
        Tempo = Word(tuneStart + 4);
        for (int v = 0; v < 3; v++)
        {
            int start = Word(tuneStart + 6 + v * 2);
            if (start == 0) continue;
            _voices[v].Position = start;
            _voices[v].LoopTarget = start;
            _voices[v].LoopCount = 1;
            _voices[v].Wait = 1;
        }
        Registers[7] = 0x38;   // tone on and noise off in all three voices
    }

    private int Word(int p) => p >= 0 && p + 1 < _data.Length ? _data[p] << 8 | _data[p + 1] : 0;
    private int Byte(int p) => p >= 0 && p < _data.Length ? _data[p] : 0x80;

    // One frame (1/50 s): the voices move on by the tempo (100 a row every frame), the envelopes always
    public void Tick()
    {
        if (Tempo > 0)
        {
            _tempoCount -= Tempo;
            if (_tempoCount < 0)
            {
                _tempoCount += 100;
                for (int v = 2; v >= 0; v--)
                {
                    var voice = _voices[v];
                    if (voice.Wait != 0 && --voice.Wait == 0) ReadVoice(v);
                }
            }
        }
        for (int s = 6; s >= 0; s--)
        {
            var slot = _slots[s];
            if (slot.Speed == 0) continue;
            slot.Counter -= slot.Speed;
            if (slot.Counter >= 0) continue;
            slot.Counter += 100;
            Apply(s, slot);
        }
        Ended = Array.TrueForAll(_voices, v => v.Wait == 0);
    }

    private void ReadVoice(int v)
    {
        var voice = _voices[v];
        for (int guard = 0; guard < 1000; guard++)
        {
            int at = _tune + voice.Position;
            int w = Word(at);
            if ((w & 0x8000) == 0)
            {
                Note(v, voice, w);
                return;
            }
            int command = w >> 8 & 0x7F;
            if (command == 0)
            {
                // The end of the voice: again from the loop point, as many times as the loop says
                if (voice.LoopCount != 0 && --voice.LoopCount == 0) { voice.Wait = 0; return; }
                voice.Position = voice.LoopTarget;
                continue;
            }
            if ((command & 0x40) != 0)
            {
                int offset = (short)Word(at + 2);
                voice.Position += 4;
                switch (command & 0x3F)
                {
                    case 0: StartList(_slots[6], offset, 1); break;
                    case 1: voice.VolumeEnvelope = true; StartList(_slots[2 * v + 1], offset, 1); break;
                    case 2: voice.PitchEnvelope = true; StartList(_slots[2 * v], offset, _slots[2 * v].Multiplier); break;
                    case 3: voice.LoopCount = w & 0xFF; voice.LoopTarget = offset; break;
                }
                continue;
            }
            voice.Position += 2;
            if ((command & 0x20) == 0) continue;
            int tone = 1 << v, noise = 8 << v;
            switch (command & 0x1F)
            {
                case 0: voice.NoiseMode = false; Registers[7] = (byte)(Registers[7] & ~tone | noise); break;
                case 1: voice.NoiseMode = true; Registers[7] = (byte)(Registers[7] & ~noise | tone); break;
                case 2: Registers[7] |= (byte)noise; break;
                case 3: Registers[7] &= (byte)~noise; Registers[6] = (byte)(w & 0x3F); break;
                case 4: _slots[6].Speed = 0; break;
                case 5: voice.VolumeEnvelope = false; _slots[2 * v + 1].Speed = 0; break;
                case 6: voice.PitchEnvelope = false; _slots[2 * v].Speed = 0; break;
                case 7: _loudest[v] = w & 15; break;
            }
        }
    }

    private void Note(int v, Voice voice, int w)
    {
        int note = 0;
        if (voice.NoiseMode) Registers[6] = (byte)(w & 0x1F);
        else
        {
            note = w & 0xFF;
            if (note != 0)
            {
                note += Transpose;
                if (note >= 96 || note < 0) note = 0;
            }
            int period = Periods[note];
            Registers[2 * v] = (byte)period;
            Registers[2 * v + 1] = (byte)(period >> 8);
        }
        voice.Wait = Lengths[Math.Min(w >> 8, Lengths.Length - 1)];
        voice.Position += 2;
        if (voice.PitchEnvelope && !voice.NoiseMode)
        {
            // The pitch steps are a quarter of the way to the next note down
            int diff = note > 0 ? Periods[note - 1] - Periods[note] : 0;
            int m = note > 1 ? diff >> 2 : 0;
            if (diff != 0 && m == 0) m = 1;
            var slot = _slots[2 * v];
            StartList(slot, slot.List, m, absolute: true);
        }
        if (voice.VolumeEnvelope)
        {
            Registers[8 + v] = 0;
            var slot = _slots[2 * v + 1];
            StartList(slot, slot.List, slot.Multiplier, absolute: true);
        }
    }

    private void StartList(Slot slot, int list, int multiplier, bool absolute = false)
    {
        slot.List = absolute ? list : _tune + list;
        slot.Multiplier = multiplier;
        StartStep(slot, 0);
    }

    private void StartStep(Slot slot, int index)
    {
        slot.Speed = Byte(slot.List + index);
        slot.Count = Byte(slot.List + index + 1);
        slot.Step = (short)Word(slot.List + index + 2) * slot.Multiplier;
        slot.Index = index + 4;
        slot.Counter = 0;
    }

    private void Apply(int s, Slot slot)
    {
        if (s == 6) Registers[6] = (byte)Math.Clamp(Registers[6] + slot.Step, 0, 31);
        else if ((s & 1) == 0)
        {
            int period = (Registers[s] | Registers[s + 1] << 8) - slot.Step & 0xFFFF;
            Registers[s] = (byte)period;
            Registers[s + 1] = (byte)(period >> 8);
        }
        else
        {
            int v = s >> 1;
            Registers[8 + v] = (byte)Math.Clamp(Registers[8 + v] + slot.Step, 0, _loudest[v]);
        }
        slot.Count = slot.Count - 1 & 0xFF;     // a byte, as in STOS: 0 steps is 256
        if (slot.Count != 0) return;
        int b = Byte(slot.List + slot.Index);
        if ((b & 0x80) == 0) StartStep(slot, slot.Index);
        else if ((b & 0x7F) == 0) slot.Speed = 0;
        else StartStep(slot, 0);
    }
}
