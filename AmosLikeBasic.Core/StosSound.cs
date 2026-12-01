using System;
using System.Collections.Concurrent;

namespace AmosLikeBasic;

// The sound commands of STOS BASIC on the ST's own sound chip, the YM2149: bell, shoot and boom, and
// play, noise, envel and volume, which set the chip's registers much as STOS did. The program writes
// registers; the audio thread takes them at the start of each buffer.
public sealed class StosSound : IChipMusic
{
    public const int Clock = 2000000;
    private readonly Ym2149 _chip;
    private readonly ConcurrentQueue<(int Register, int Value)> _writes = new();
    private readonly int[] _r = new int[14];
    public bool Ended => false;

    public StosSound(int sampleRate)
    {
        _chip = new Ym2149(Clock, sampleRate);
        Write(7, 0x3F);   // every tone and noise off
    }

    private void Write(int register, int value)
    {
        _r[register] = value & 0xFF;
        _writes.Enqueue((register, value & 0xFF));
    }

    public void Render(Span<float> dest)
    {
        while (_writes.TryDequeue(out var w)) _chip.WriteLive(w.Register, (byte)w.Value);
        for (int i = 0; i < dest.Length; i++) dest[i] = (float)(_chip.Next() * 0.8);
    }

    // The voices are 1 – 3, the chip's channels A – C
    private static int Voice(int v) => Math.Clamp(v - 1, 0, 2);

    private void Mixer(int channel, bool tone, bool noise)
    {
        int m = _r[7];
        m = tone ? m & ~(1 << channel) : m | 1 << channel;
        m = noise ? m & ~(8 << channel) : m | 8 << channel;
        Write(7, m);
    }

    private void Envelope(int shape, int period)
    {
        Write(11, period & 0xFF);
        Write(12, period >> 8 & 0xFF);
        Write(13, shape & 15);
    }

    public void Bell()
    {
        Write(0, 110); Write(1, 0);          // about 1100 Hz
        Mixer(0, tone: true, noise: false);
        Write(8, 16);                        // the envelope's volume
        Envelope(0, 0x1800);                 // falls once, in about three quarters of a second
    }

    public void Shoot()
    {
        Write(6, 15);
        Mixer(0, tone: false, noise: true);
        Write(8, 16);
        Envelope(0, 0x0700);
    }

    public void Boom()
    {
        Write(6, 31);
        Mixer(0, tone: false, noise: true);
        Write(8, 16);
        Envelope(0, 0x3000);
    }

    // volume voice, v (0 – 15, or 16 for the envelope), or all three voices
    public void Volume(int voice, int v)
    {
        if (voice <= 0) { for (int c = 0; c < 3; c++) Write(8 + c, Math.Clamp(v, 0, 16)); }
        else Write(8 + Voice(voice), Math.Clamp(v, 0, 16));
    }

    public void Envel(int shape, int period) => Envelope(shape, Math.Clamp(period, 0, 0xFFFF));

    // noise voice, period: 0 turns the voice's noise off
    public void Noise(int voice, int period)
    {
        int c = Voice(voice);
        bool on = period > 0;
        if (on) Write(6, Math.Clamp(period, 1, 31));
        Mixer(c, tone: (_r[7] & 1 << c) == 0, noise: on);
        if (on && (_r[8 + c] & 31) == 0) Write(8 + c, 15);
    }

    // A note: 1 is the C of the first octave, 12 notes to an octave; 0 is silence
    public void Note(int voice, int pitch)
    {
        int c = Voice(voice);
        if (pitch <= 0) { Mixer(c, tone: false, noise: (_r[7] & 8 << c) == 0); return; }
        double freq = 32.703 * Math.Pow(2, (pitch - 1) / 12.0);
        int period = Math.Clamp((int)Math.Round(Clock / 16.0 / freq), 1, 4095);
        Write(c * 2, period & 0xFF);
        Write(c * 2 + 1, period >> 8);
        Mixer(c, tone: true, noise: (_r[7] & 8 << c) == 0);
        if ((_r[8 + c] & 31) == 0) Write(8 + c, 15);
    }

    // psg r, v and psg(r): the chip's registers as they are
    public void Register(int register, int value)
    {
        if (register is >= 0 and <= 13) Write(register, value);
    }

    public int ReadRegister(int register) => register is >= 0 and <= 13 ? _r[register] : 0;

    public void Silence()
    {
        Write(7, 0x3F);
        for (int c = 0; c < 3; c++) Write(8 + c, 0);
    }
}
