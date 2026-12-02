using System;
using System.Collections.Concurrent;

namespace AmosLikeBasic;

// The ZX Spectrum's beeper, played live: one bit to a loudspeaker. A program's BEEPs (a square wave
// of a pitch for a while) and its writes to port 254 (the bit set or cleared) carry the Spectrum's
// time when they were made, in T-states, and the audio thread plays them at those times, a little
// later, as C64Sound plays the SID's writes.
public sealed class ZxSound : IChipMusic
{
    public const double Clock = 3_500_000;
    private readonly ConcurrentQueue<(long Start, long End, double HalfPeriod, int Level)> _events = new();
    private readonly double _statesPerSample;
    private double _audioState;
    private double? _offset;
    private double _lastEvent = double.MinValue;
    private (long Start, long End, double HalfPeriod, int Level)? _tone;
    private int _level;
    private double _out;
    public readonly int SampleRate;
    public bool Ended => false;

    public ZxSound(int sampleRate)
    {
        SampleRate = sampleRate;
        _statesPerSample = Clock / sampleRate;
    }

    // BEEP: a square wave of frequency hz from T-state start for length T-states
    public void Tone(long start, long length, double hz) =>
        _events.Enqueue((start, start + length, Clock / hz / 2, 0));

    // OUT 254: the speaker's bit (4) at T-state at
    public void Level(long at, int bit) => _events.Enqueue((at, at, 0, bit != 0 ? 1 : 0));

    public void Silence()
    {
        while (_events.TryDequeue(out _)) { }
        _tone = null;
        _level = 0;
    }

    // How far behind the program the sound may play before it catches up (in T-states)
    private const double MaxBehind = Clock * 0.25;

    public void Render(Span<float> dest)
    {
        for (int i = 0; i < dest.Length; i++)
        {
            _audioState += _statesPerSample;
            while (_events.TryPeek(out var e))
            {
                if (_offset == null || _audioState - _lastEvent > Clock) _offset = _audioState - e.Start;
                double at = e.Start + _offset.Value;
                if (at > _audioState) break;
                if (_audioState - at > MaxBehind) _offset = _audioState - e.Start;
                _events.TryDequeue(out _);
                _lastEvent = _audioState;
                if (e.HalfPeriod > 0) _tone = e;
                else { _tone = null; _level = e.Level; }
            }
            int level = _level;
            if (_tone is { } t)
            {
                double now = _audioState - _offset!.Value;
                if (now >= t.End) { _tone = null; _level = 0; level = 0; }
                else level = (int)Math.Floor((now - t.Start) / t.HalfPeriod) & 1;
            }
            // The loudspeaker does not move at once: a little smoothing takes the edge off
            double target = level != 0 ? 0.35 : _tone != null ? -0.35 : 0;
            _out += (target - _out) * 0.45;
            dest[i] = (float)_out;
        }
    }
}
