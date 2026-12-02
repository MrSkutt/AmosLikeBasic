using System;
using System.Collections.Concurrent;

namespace AmosLikeBasic;

// The SID of C64 mode, played live. A program pokes the chip's registers on its own thread; every
// write carries the C64's time when it was made (in the 6510's cycles), and the audio thread plays
// the writes at those times, a little later, so that a note held for a delay loop is held as long as
// it was on the C64, wherever the audio buffers begin and end.
// Machine code left running in the background (an interrupt routine a SYS put in) runs on the audio
// thread, one sample at a time, through Background, as in STOS mode.
public sealed class C64Sound : IChipMusic
{
    public const double Clock = SidChip.PalClock;
    private readonly SidChip _chip;
    private readonly object _chipLock = new();
    private readonly ConcurrentQueue<(long Cycle, int Register, byte Value)> _writes = new();
    private readonly double _cyclesPerSample;
    private double _audioCycle;
    private double? _offset;              // the audio's time minus the program's, for the writes
    private double _lastWrite = double.MinValue;
    public readonly int SampleRate;
    public IStosBackground? Background;
    public bool Ended => false;

    public C64Sound(int sampleRate, bool mos8580 = false)
    {
        SampleRate = sampleRate;
        _chip = new SidChip(sampleRate, mos8580);
        _cyclesPerSample = Clock / sampleRate;
    }

    // A write made by the program at its time cycle
    public void Write(long cycle, int register, byte value) => _writes.Enqueue((cycle, register & 31, value));

    // A write made on the audio thread itself (machine code in the background): heard at once
    public void WriteLive(int register, byte value)
    {
        lock (_chipLock) _chip.Write(register & 31, value);
    }

    // Reading the chip: voice 3's wave and envelope (a source of random numbers), the paddles
    public byte Read(int register)
    {
        lock (_chipLock) return _chip.Read(register & 31);
    }

    public void Silence()
    {
        while (_writes.TryDequeue(out _)) { }
        lock (_chipLock)
            for (int v = 0; v < 3; v++) _chip.Write(v * 7 + 4, 0);
    }

    // How far behind the program the sound may play, at most, before it catches up (in cycles)
    private const double MaxBehind = Clock * 0.25;

    public void Render(Span<float> dest)
    {
        var bg = Background;
        bool background = bg != null && bg.Enter();
        try
        {
            lock (_chipLock)
            {
                int step = (int)Math.Round(_cyclesPerSample);
                for (int i = 0; i < dest.Length; i++)
                {
                    _audioCycle += _cyclesPerSample;
                    while (_writes.TryPeek(out var w))
                    {
                        // The first write after a quiet while sets how far behind the program the sound is
                        if (_offset == null || _audioCycle - _lastWrite > Clock) _offset = _audioCycle - w.Cycle;
                        double at = w.Cycle + _offset.Value;
                        if (at > _audioCycle) break;
                        // Late (the program ran ahead of the sound): heard now, and the next ones after it
                        if (_audioCycle - at > MaxBehind) _offset = _audioCycle - w.Cycle;
                        _writes.TryDequeue(out _);
                        _chip.Write(w.Register, w.Value);
                        _lastWrite = _audioCycle;
                    }
                    if (background) bg!.RunSample();
                    _chip.Clock(step);
                    dest[i] = (float)_chip.Output();
                }
            }
        }
        finally
        {
            if (background) bg!.Exit();
        }
    }
}
