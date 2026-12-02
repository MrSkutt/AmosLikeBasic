using System;
using System.Linq;

namespace AmosLikeBasic;

// Spectrum mode's machine code: USR runs code on an emulated Z80 (Z80.cs) with the Spectrum's memory,
// its keyboard, border and beeper on port 254 and a Kempston joystick on port 31, and an interrupt
// fifty times a second (IM 1, or IM 2 through the table I points to). The Spectrum's ROM cannot come
// with AMOS Like Basic, so the routines machine code calls most are done here when the Z80 reaches
// them (printing with RST 16, CLS, the beeper, the tape, the keyboard, the error reports); any other
// call into the ROM only returns. An IM 2 routine left running when USR returns (music, most often)
// goes on fifty times a second while BASIC runs.
public sealed partial class ZxMachine
{
    private Z80? _cpu;
    public Z80 Cpu => _cpu ??= new Z80(this) { IM = 1, I = 0x3F, IFF1 = true, IFF2 = true, SP = 0xFF40 };

    // Where USR's code returns to (STACK-BC, as in the ROM: BC is USR's value), and where an interrupt
    // run in the background returns to
    private const ushort UsrReturn = 0x2D2B, BackgroundReturn = 0x3FFE;
    private int _usrStack;                  // the stack as USR's code got it: a return there ends USR
    private bool _inUsr;
    private long _irqFrame = -1;
    private int _channel = 2;               // RST 16 prints on this stream (CHAN-OPEN)
    public int[] UsrResults = new int[8];

    // ── The bus ──────────────────────────────────────────────────────────
    byte IZ80Bus.Read(ushort a) => Ram[a];

    void IZ80Bus.Write(ushort a, byte v)
    {
        if (a >= 16384) Ram[a] = v;
    }

    byte IZ80Bus.In(ushort port) => (byte)In(port);

    void IZ80Bus.Out(ushort port, byte v)
    {
        if ((port & 1) != 0) return;
        int colour = v & 7;
        if (colour != Border)
        {
            Border = colour;
            _borderNow.Add((Cycle / LineStates, colour));
        }
        int speaker = v & 0x10;
        if (speaker != _speaker)
        {
            _speaker = speaker;
            SoundChip().Level(Time, speaker);
        }
    }

    private int _speaker;

    // ── USR ──────────────────────────────────────────────────────────────
    // The code at address starts as the ROM starts it: BC the address, IY the system variables, HL'
    // what the calculator needs, the stack under RAMTOP
    public void UsrStart(int address)
    {
        if (address < 0 || address > 65535) throw new ZxError('B');
        var z = Cpu;
        z.BC = (ushort)address;
        z.IY = 0x5C3A;
        z.HL2 = 0x2758;
        z.Halted = false;
        z.SP = (ushort)Math.Min(Peek16(RamTop) & 0xFFFE, 0xFFFE);
        z.Push16(UsrReturn);
        _usrStack = z.SP + 2;
        z.PC = (ushort)address;
        _inUsr = true;
    }

    // One frame of the code; true when it has returned to BASIC (its value then in UsrValue)
    public bool UsrFrame()
    {
        var z = Cpu;
        // The interrupt at the start of a frame
        if (_irqFrame != Frames) { _irqFrame = Frames; z.Irq(); }
        long start = z.Cycles;
        int startCycle = Cycle;
        while (Cycle < FrameStates)
        {
            if (z.PC < 16384)
            {
                if (z.PC == UsrReturn && z.SP == _usrStack || z.PC is 0x0000 or 0x1303 or 0x12A2)
                {
                    UsrValue = z.PC == UsrReturn ? z.BC : 0;
                    _inUsr = false;
                    Cycle = startCycle + (int)(z.Cycles - start);
                    return true;
                }
                TraceRom?.Invoke(z.PC);
                if (Trap(z)) { Cycle = startCycle + (int)(z.Cycles - start); continue; }
            }
            z.Step();
            Cycle = startCycle + (int)(z.Cycles - start);
        }
        return false;
    }

    public int UsrValue;
    public Action<int>? TraceRom;   // for finding which routines of the ROM a program calls

    public void UsrStop() => _inUsr = false;

    // An IM 2 routine the code left running: once a frame while BASIC runs
    private void Background()
    {
        var z = Cpu;
        if (_inUsr || !z.IFF1 || z.IM != 2 || _cpu == null) return;
        if (z.PC != BackgroundReturn) z.PC = BackgroundReturn;
        if (!z.Irq()) return;
        long start = z.Cycles;
        while (z.PC != BackgroundReturn && z.Cycles - start < FrameStates)
        {
            if (z.PC < 16384 && Trap(z)) continue;
            z.Step();
        }
        z.PC = BackgroundReturn;
    }

    // ── The ROM's routines, done here ────────────────────────────────────
    // True when the Z80 is at one (it has been done, and the Z80 has returned from it)
    private bool Trap(Z80 z)
    {
        void Ret() => z.PC = z.Pop16();
        switch (z.PC)
        {
            case 0x0008:
            {
                // RST 8: an error, its code in the byte after the RST
                int code = Ram[z.Pop16()];
                _inUsr = false;
                char report = code == 0xFF ? '0' : code < 9 ? (char)('1' + code) : (char)('A' + code - 9);
                throw new ZxError(report);
            }
            case 0x0010:
            {
                // RST 16: a character to the stream CHAN-OPEN chose
                bool lower = Lower;
                Lower = _channel < 2;
                try { Print(((char)z.A).ToString()); }
                finally { Lower = lower; }
                z.Cycles += 600;
                Ret();
                return true;
            }
            case 0x0018: case 0x0020: z.A = 13; Ret(); return true;
            case 0x0028:
            {
                // The calculator: its literals, after the RST, are stepped over to their end (38h);
                // nothing is worked out
                int a = z.Pop16();
                for (int n = 0; n < 256 && Ram[a & 0xFFFF] != 0x38; n++) a++;
                z.PC = (ushort)(a + 1);
                return true;
            }
            case 0x0038:
                // The ROM's interrupt: FRAMES and the keyboard are done by the frame; EI and back
                z.IFF1 = z.IFF2 = true;
                Ret();
                return true;
            case 0x0066: z.IFF1 = z.IFF2; Ret(); return true;
            case 0x028E:
            {
                // KEY-SCAN: E the key held (0xFF for none), D a shift
                int k = KeyNumber();
                z.E = (byte)k;
                z.D = 0xFF;
                z.F = (byte)(z.F | Z80.FZ);
                Ret();
                return true;
            }
            case 0x02BF: Ret(); return true;
            case 0x03B5:
            {
                // BEEPER: HL the pitch (437500 / f - 30.125), DE the length in cycles of it
                double f = 437500.0 / (z.HL + 30.125);
                long states = (long)(z.DE / f * Clock);
                if (z.DE > 0) SoundChip().Tone(Time, states, f);
                z.Cycles += states;
                z.IFF1 = z.IFF2 = true;
                Ret();
                return true;
            }
            case 0x04C2: z.F |= Z80.FC; Ret(); return true;
            case 0x0556: LoadBytes(z); Ret(); return true;
            case 0x0D6B: case 0x0DAF: ClearAll(); z.Cycles += 30000; Ret(); return true;
            case 0x1601:
                _channel = z.A;
                Ret();
                return true;
            case 0x15D4: case 0x15DE:
            {
                // WAIT-KEY: the next key typed; until then the Z80 waits here
                int k = NextKey();
                if (k < 0) { z.Cycles += FrameStates - Cycle; return true; }
                z.A = (byte)k;
                Ret();
                return true;
            }
            case 0x1F54:
                // BREAK-KEY: carry clear when BREAK is pressed
                z.F = (byte)(Break ? z.F & ~Z80.FC : z.F | Z80.FC);
                Ret();
                return true;
            case 0x203C:
            {
                // PR-STRING: BC characters from DE
                bool lower = Lower;
                Lower = _channel < 2;
                try { Print(new string(Enumerable.Range(0, z.BC).Select(i => (char)Ram[(z.DE + i) & 0xFFFF]).ToArray())); }
                finally { Lower = lower; }
                z.DE += z.BC;
                z.Cycles += z.BC * 600L;
                z.BC = 0;
                Ret();
                return true;
            }
            case 0x22E5:
                // PLOT-SUB: the point C across, B up
                Plot(z.C, Math.Min((int)z.B, 175));
                Ret();
                return true;
            case 0x1A1B:
                // OUT-NUM-1: BC as a number
                Print(z.BC.ToString(System.Globalization.CultureInfo.InvariantCulture));
                Ret();
                return true;
            case 0x2DA2: z.BC = 0; Ret(); return true;
            default:
                // Any other routine of the ROM only returns
                Ret();
                z.Cycles += 10;
                return true;
        }
    }

    // LD-BYTES: the next block on the tape with the flag in A, DE bytes to IX; carry set when it loaded
    private void LoadBytes(Z80 z)
    {
        z.IFF1 = z.IFF2 = true;
        for (int i = TapePosition; i < Tape.Count; i++)
        {
            if (Tape[i].Flag != z.A) continue;
            var data = Tape[i].Data;
            int n = Math.Min(z.DE, data.Length);
            for (int k = 0; k < n; k++) if (z.IX + k is var at && at >= 16384 && at < 65536) Ram[at] = data[k];
            TapePosition = i + 1;
            z.IX = (ushort)(z.IX + n);
            z.DE = (ushort)(z.DE - n);
            z.Cycles += n * 200L;
            z.F = (byte)(n == data.Length || z.DE == 0 ? z.F | Z80.FC : z.F & ~Z80.FC);
            return;
        }
        z.F = (byte)(z.F & ~Z80.FC);
    }

    // The ROM's number of the key held (0 – 39), or 0xFF
    private int KeyNumber()
    {
        for (int r = 0; r < 8; r++)
            for (int b = 0; b < 5; b++)
                if ((_rows[r] & 1 << b) == 0 && Matrix[r][b] is not ("CAPS" or "SYM")) return (4 - b) * 8 + r;
        return 0xFF;
    }
}
