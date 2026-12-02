using System;
using System.Threading;

namespace AmosLikeBasic;

// The Atari ST under a STOS program, as its machine code sees it: a 68000 (the one SNDH files play on)
// with the ST's memory map laid over STOS mode's screens and banks.
//
//   $000000 – $0FFFFF  memory: the exception vectors, the system's variables, stacks, Malloc
//   $100000 – $8FFFFF  the screens, 64 KB apart: physic, logic, back and screen banks, as ST screen
//                      memory (16 dots a word, a word for each bitplane), made from their colour numbers
//   $900000 – $CFFFFF  banks 1 – 15, 256 KB apart (start(n))
//   $FF8xxx, $FFFAxx   the hardware: the sound chip, the palette, the video registers, the MFP
//
// call runs a routine straight away, as STOS did. What the code leaves running (routines in the VBL
// list, its own VBL or MFP timer interrupts, a Dosound list) runs on the audio thread, alongside the
// sound chip, 8 million cycles a second.
public sealed class StosMachine : IM68000Bus, IStosBackground
{
    public const double CpuClock = 8_000_000;
    public const uint ScreenBase = 0x100000, ScreenStep = 0x10000;
    public const uint BankBase = 0x900000, BankStep = 0x40000;
    private const uint LowSize = 0x100000;
    private const uint Rte = 0x408, Idle = 0x500, VblHandler = 0x600, CallReturn = 0x700;
    private const uint VblList = 0x4CE, HeapStart = 0x80000, HeapEnd = 0xD0000;
    private const uint IrqStack = 0xE0000, CallStack = 0xF0000;
    private const double VblCycles = CpuClock / 50;

    private readonly AmosMachine _amos;
    public readonly M68000 Cpu;
    public readonly Mfp Mfp = new();
    private readonly byte[] _low = new byte[LowSize];
    public readonly byte[] Ym = new byte[16];
    private int _select;
    private uint _heap = HeapStart;
    public readonly object Lock = new();

    private StosSound? _sound;
    private volatile bool _active;
    private bool _onAudio;
    private double _cyclesPerSample, _target, _nextVbl;
    private long _mfpCycles;
    // Dosound (XBIOS 32): the system plays a list of chip writes, a step every VBL
    private uint _dosound;
    private int _dosoundDelay;
    private byte _dosoundTemp;

    public StosMachine(AmosMachine amos)
    {
        _amos = amos;
        Cpu = new M68000(this) { Trap = SystemCall };
        // Every vector returns at once, but the VBL's, which runs the routines in the VBL list as TOS does
        W16(Rte, 0x4E73);
        for (uint v = 2; v < 256; v++) W32(v * 4, Rte);
        W32(0x70, VblHandler);
        Code(Idle, 0x4E72, 0x2300, 0x60FA);                  // STOP #$2300; BRA.S Idle
        Code(VblHandler,
            0x48E7, 0xFFFE,                                  // MOVEM.L D0-A6,-(SP)
            0x3E38, 0x0454,                                  // MOVE.W nvbls,D7
            0x5347,                                          // SUBQ.W #1,D7
            0x6B18,                                          // BMI.S done
            0x2A78, 0x0456,                                  // MOVEA.L _vblqueue,A5
            0x201D,                                          // loop: MOVE.L (A5)+,D0
            0x670C,                                          // BEQ.S next
            0x48E7, 0x0104,                                  // MOVEM.L D7/A5,-(SP) (the routine may change them)
            0x2040,                                          // MOVEA.L D0,A0
            0x4E90,                                          // JSR (A0)
            0x4CDF, 0x2080,                                  // MOVEM.L (SP)+,D7/A5
            0x51CF, 0xFFEE,                                  // next: DBRA D7,loop
            0x4CDF, 0x7FFF,                                  // done: MOVEM.L (SP)+,D0-A6
            0x4E73);                                         // RTE
        W16(CallReturn, 0x4E71);
        // The system's variables that routines read
        W16(0x454, 8);                                       // nvbls
        W32(0x456, VblList);                                 // _vblqueue
        W32(0x42E, LowSize);                                 // phystop
        W32(0x44E, (uint)AmosMachine.StosAddress(_amos.PhysicNo));   // _v_bas_ad
        W16(0x452, 1);                                       // vblsem
        Cpu.SetState(0x2300, CallStack, IrqStack);
        Cpu.PC = Idle;
    }

    private void Code(uint address, params ushort[] words)
    {
        for (int i = 0; i < words.Length; i++) W16(address + (uint)(i * 2), words[i]);
    }

    private void W16(uint a, uint v) { _low[a] = (byte)(v >> 8); _low[a + 1] = (byte)v; }
    private void W32(uint a, uint v) { W16(a, v >> 16); W16(a + 2, v & 0xFFFF); }
    public uint Read32(uint a) => (uint)Read16(a) << 16 | Read16(a + 2);
    public void Write32(uint a, uint v) { Write16(a, (ushort)(v >> 16)); Write16(a + 2, (ushort)v); }

    // ── The memory map ────────────────────────────────────────────────────
    public byte Read8(uint a)
    {
        a &= 0xFFFFFF;
        if (a < LowSize) return _low[a];
        if (a < BankBase) return ScreenRead(a);
        if (a < BankBase + 16 * BankStep) return Bank(a, out int o) is { } m && o < m.Length ? m[o] : (byte)0;
        if (a is >= 0xFF8800 and < 0xFF8900) return (a & 2) == 0 ? Ym[_select] : (byte)0xFF;
        if (a is >= 0xFF8240 and < 0xFF8260)
        {
            int st = StPicture.ToSt(_amos.StosPalette[(a - 0xFF8240) / 2]);
            return (byte)((a & 1) == 0 ? st >> 8 : st);
        }
        if (a is >= 0xFFFA00 and < 0xFFFA40) return (a & 1) != 0 ? Mfp.Read((int)(a - 0xFFFA01) / 2) : (byte)0xFF;
        uint physic = (uint)AmosMachine.StosAddress(_amos.PhysicNo);
        return a switch
        {
            0xFF8201 => (byte)(physic >> 16),
            0xFF8203 => (byte)(physic >> 8),
            0xFF820A => 0x02,                                // 50 Hz
            0xFF8260 => (byte)_amos.StosResolution,
            0xFFFC00 or 0xFFFC04 => 0x02,                    // the ACIAs: ready to send, nothing received
            _ => 0,
        };
    }

    public ushort Read16(uint a)
    {
        a &= 0xFFFFFF;
        // The common cases first: code and data in memory and the banks
        if (a < LowSize - 1) return (ushort)(_low[a] << 8 | _low[a + 1]);
        if (a >= BankBase && a < BankBase + 16 * BankStep && Bank(a, out int o) is { } m && o + 1 < m.Length)
            return (ushort)(m[o] << 8 | m[o + 1]);
        return (ushort)(Read8(a) << 8 | Read8(a + 1));
    }

    public void Write8(uint a, byte v)
    {
        a &= 0xFFFFFF;
        if (a < LowSize) { _low[a] = v; return; }
        if (a < BankBase) { ScreenWrite(a, v); return; }
        if (a < BankBase + 16 * BankStep)
        {
            if (Bank(a, out int o) is { } m && o < m.Length) m[o] = v;
            return;
        }
        if (a is >= 0xFF8800 and < 0xFF8900)
        {
            // The chip is on the upper half of the bus, but a byte written goes on both halves
            if ((a & 2) == 0) _select = v & 15;
            else WriteYm(_select, v);
            return;
        }
        if (a is >= 0xFF8240 and < 0xFF8260)
        {
            int i = (int)(a - 0xFF8240) / 2;
            int st = StPicture.ToSt(_amos.StosPalette[i]);
            st = (a & 1) == 0 ? (st & 0xFF) | v << 8 : (st & 0xF00) | v;
            _amos.StosPalette[i] = StPicture.Rgb(st & 0xFFF);
            return;
        }
        if (a is >= 0xFFFA00 and < 0xFFFA40 && (a & 1) != 0) Mfp.Write((int)(a - 0xFFFA01) / 2, v);
    }

    public void Write16(uint a, ushort v)
    {
        a &= 0xFFFFFE;
        if (a is >= 0xFF8800 and < 0xFF8900) { Write8(a, (byte)(v >> 8)); return; }
        if (a is >= 0xFF8240 and < 0xFF8260) { _amos.StosPalette[(a - 0xFF8240) / 2] = StPicture.Rgb(v & 0xFFF); return; }
        Write8(a, (byte)(v >> 8));
        Write8(a + 1, (byte)v);
    }

    // The banks as they were when the code started to run (a run is short: a call, or a buffer of sound)
    private readonly byte[]?[] _banks = new byte[16][];
    private readonly bool[] _bankLooked = new bool[16];
    private void ForgetBanks() => Array.Clear(_bankLooked);

    private byte[]? Bank(uint a, out int offset)
    {
        int bank = (int)((a - BankBase) / BankStep);
        offset = (int)((a - BankBase) % BankStep);
        if (!_bankLooked[bank])
        {
            _banks[bank] = _amos.Memory.TryGetValue(bank, out var m) ? m : null;
            _bankLooked[bank] = true;
        }
        return _banks[bank];
    }

    // A byte of a screen's memory: 8 dots of one bitplane. In low resolution every 16 dots are four
    // words, one for each plane; medium has two, high one.
    private AmosScreen? ScreenByte(uint a, out int row, out int x, out int plane)
    {
        row = x = plane = 0;
        int n = (int)((a - ScreenBase) / ScreenStep), offset = (int)((a - ScreenBase) % ScreenStep);
        if (offset >= 32000) return null;
        AmosScreen? s;
        try { if (!_amos.Screens.TryGetValue(n, out s)) return null; }
        catch (InvalidOperationException) { return null; }   // the program is changing its screens
        int res = Math.Clamp(_amos.StosResolution, 0, 2);
        int planes = res switch { 1 => 2, 2 => 1, _ => 4 }, lineBytes = res == 2 ? 80 : 160;
        int y = offset / lineBytes, inLine = offset % lineBytes;
        int group = inLine / (planes * 2), within = inLine % (planes * 2);
        plane = within / 2;
        x = group * 16 + (within & 1) * 8;
        if (y >= s.Height || x + 8 > s.Width) return null;
        row = y * s.Width;
        return s;
    }

    private byte ScreenRead(uint a)
    {
        if (ScreenByte(a, out int row, out int x, out int plane) is not { } s) return 0;
        var px = s.Pixels;
        int v = 0;
        for (int k = 0; k < 8; k++)
            if ((px[row + x + k] >> plane & 1) != 0) v |= 0x80 >> k;
        return (byte)v;
    }

    private void ScreenWrite(uint a, byte v)
    {
        if (ScreenByte(a, out int row, out int x, out int plane) is not { } s) return;
        var px = s.Pixels;
        int bit = 1 << plane;
        for (int k = 0; k < 8; k++)
        {
            int i = row + x + k;
            px[i] = (byte)((v & 0x80 >> k) != 0 ? px[i] | bit : px[i] & ~bit);
        }
    }

    // peek and poke from BASIC, which may just have reserved the bank
    public byte Peek8(uint a) { ForgetBanks(); return Read8(a); }
    public void Poke8(uint a, byte v) { ForgetBanks(); Write8(a, v); }

    // A file put in memory as it is (bload to an address)
    public void Load(uint address, byte[] data)
    {
        ForgetBanks();
        for (int i = 0; i < data.Length; i++) Write8(address + (uint)i, data[i]);
    }

    private void WriteYm(int register, byte value)
    {
        register &= 15;
        Ym[register] = value;
        if (register > 13 || _sound == null) return;
        if (_onAudio) _sound.WriteLive(register, value);
        else _sound.Register(register, value);
    }

    // ── call: a routine run to its end ────────────────────────────────────
    // The registers go in from dreg and areg and come back out to them. The routine runs in
    // supervisor mode on a stack of its own; whatever the background was doing is put back after.
    public void Call(uint address, long[] dregs, long[] aregs, StosSound sound, long maxCycles = 400_000_000)
    {
        lock (Lock)
        {
            _sound = sound;
            ForgetBanks();
            var d = (uint[])Cpu.D.Clone();
            var areg = (uint[])Cpu.A.Clone();
            uint pc = Cpu.PC, usp = Cpu.UserStack, ssp = Cpu.SupervisorStack;
            ushort sr = Cpu.SR;
            bool stopped = Cpu.Stopped;
            long cycles = Cpu.Cycles;
            bool returned = false;
            try
            {
                Cpu.SetState(0x2300, CallStack - 0x4000, CallStack);
                for (int i = 0; i < 8; i++) Cpu.D[i] = (uint)dregs[i];
                for (int i = 0; i < 7; i++) Cpu.A[i] = (uint)aregs[i];
                Cpu.Push32(CallReturn);
                Cpu.PC = address & 0xFFFFFF;
                Cpu.Stopped = false;
                long end = Cpu.Cycles + maxCycles;
                while (Cpu.Cycles < end)
                {
                    if (Cpu.PC == CallReturn) { returned = true; break; }
                    if (Cpu.Stopped) break;
                    Cpu.Step();
                }
                for (int i = 0; i < 8; i++) dregs[i] = (int)Cpu.D[i];
                for (int i = 0; i < 7; i++) aregs[i] = (int)Cpu.A[i];
            }
            finally
            {
                Cpu.SetState(sr, usp, ssp);
                Array.Copy(d, Cpu.D, 8);
                Array.Copy(areg, Cpu.A, 7);
                Cpu.PC = pc;
                Cpu.Stopped = stopped;
                Cpu.Cycles = cycles;
            }
            Activate(sound);
            if (!returned) throw new Exception($"The machine code at ${address:X6} did not return");
        }
    }

    // From now on the background runs: what the code left in the VBL list or on the MFP's timers
    public void Activate(StosSound sound)
    {
        if (_active) return;
        _sound = sound;
        _cyclesPerSample = CpuClock / sound.SampleRate;
        _target = Cpu.Cycles;
        _nextVbl = Cpu.Cycles + VblCycles;
        _mfpCycles = Cpu.Cycles;
        sound.Background = this;
        _active = true;
    }

    // ── The background, on the audio thread ───────────────────────────────
    public bool Enter()
    {
        if (!_active || !Monitor.TryEnter(Lock)) return false;
        _onAudio = true;
        ForgetBanks();
        // Behind by more than a frame (the program had the machine): start again from here
        if (_target - Cpu.Cycles > VblCycles) _target = Cpu.Cycles;
        return true;
    }

    public void Exit()
    {
        _onAudio = false;
        Monitor.Exit(Lock);
    }

    public void RunSample()
    {
        _target += _cyclesPerSample;
        int guard = 0;
        while (Cpu.Cycles < _target)
        {
            if (++guard > 20_000)
            {
                // Code that takes longer than the time it has: let the sound go on regardless
                _target = Cpu.Cycles;
                break;
            }
            if (Cpu.Cycles >= _nextVbl)
            {
                _nextVbl += VblCycles;
                Vbl();
            }
            Step(_target);
        }
    }

    private void Vbl()
    {
        W32(0x466, Read32(0x466) + 1);                       // _frclock
        W32(0x462, Read32(0x462) + 1);                       // _vbclock
        W32(0x4BA, Read32(0x4BA) + 4);                       // _hz_200
        DosoundTick();
        Cpu.Interrupt(4, 28);                                // the VBL ($70), when the mask allows it
    }

    // One instruction (or, stopped, a jump to the next thing that happens), then the MFP's timers and
    // their interrupts, run to where the 68000's clock is
    private void Step(double until)
    {
        if (Cpu.Stopped)
        {
            double toTimer = Mfp.ClocksToNextEvent() * CpuClock / Mfp.Clock;
            double next = Math.Min(Math.Min(toTimer, _nextVbl - Cpu.Cycles), until - Cpu.Cycles);
            Cpu.Cycles += (long)Math.Clamp(next, 4, 2000);
        }
        else Cpu.Step();
        Mfp.Run((Cpu.Cycles - _mfpCycles) * Mfp.Clock / CpuClock);
        _mfpCycles = Cpu.Cycles;
        if (Cpu.InterruptMask < 6 && Mfp.Acknowledge() is { } vector) Cpu.Interrupt(6, vector);
    }

    private void DosoundTick()
    {
        if (_dosound == 0) return;
        if (_dosoundDelay > 0) { _dosoundDelay--; return; }
        uint p = _dosound;
        for (int guard = 0; guard < 256; guard++)
        {
            byte command = Read8(p++);
            if (command < 0x80) WriteYm(command & 15, Read8(p++));
            else if (command == 0x80) _dosoundTemp = Read8(p++);
            else if (command == 0x81)
            {
                int register = Read8(p) & 15;
                sbyte step = (sbyte)Read8(p + 1);
                byte last = Read8(p + 2);
                WriteYm(register, _dosoundTemp);
                _dosoundTemp = (byte)(_dosoundTemp + step);
                if (_dosoundTemp == last) p += 3;
                else p--;
                break;
            }
            else
            {
                _dosoundDelay = Read8(p++);
                if (_dosoundDelay == 0) p = 0;
                break;
            }
        }
        _dosound = p;
    }

    // ── The system calls routines make ────────────────────────────────────
    private bool SystemCall(int trap)
    {
        uint sp = Cpu.A[7];
        int function = Read16(sp);
        switch (trap)
        {
            case 1:   // GEMDOS
                switch (function)
                {
                    case 0x20:                                                         // Super: always supervisor here
                        Cpu.D[0] = Read32(sp + 2) == 1 ? 0xFFFFFFFF : Cpu.A[7];
                        break;
                    case 0x30: Cpu.D[0] = 0x1500; break;                               // Sversion
                    case 0x48:                                                         // Malloc
                    {
                        uint size = Read32(sp + 2);
                        if (size == 0xFFFFFFFF) { Cpu.D[0] = HeapEnd - _heap; break; }
                        if (_heap + size > HeapEnd) { Cpu.D[0] = 0; break; }
                        Cpu.D[0] = _heap;
                        _heap = (_heap + size + 15) & ~15u;
                        break;
                    }
                    case 0x00 or 0x4C:                                                 // Pterm: back to BASIC
                        Cpu.PC = CallReturn;
                        break;
                    default: Cpu.D[0] = 0; break;
                }
                return true;
            case 13:  // BIOS
                if (function == 5)                                                     // Setexc
                {
                    int vector = Read16(sp + 2);
                    uint address = Read32(sp + 4);
                    Cpu.D[0] = Read32((uint)vector * 4);
                    if (address != 0xFFFFFFFF) Write32((uint)vector * 4, address);
                }
                else Cpu.D[0] = 0;
                return true;
            case 14:  // XBIOS
                Xbios(function, sp);
                return true;
        }
        return false;
    }

    private static readonly int[] TimerChannel = { 13, 8, 5, 4 };   // the MFP interrupt channels of timers A – D

    private void Xbios(int function, uint sp)
    {
        switch (function)
        {
            case 2: Cpu.D[0] = (uint)AmosMachine.StosAddress(_amos.PhysicNo); break;           // Physbase
            case 3: Cpu.D[0] = (uint)AmosMachine.StosAddress(_amos.LogicNo); break;            // Logbase
            case 4: Cpu.D[0] = (uint)_amos.StosResolution; break;                              // Getrez
            case 6:                                                                            // Setpalette
            {
                uint p = Read32(sp + 2);
                for (int i = 0; i < 16; i++) _amos.StosPalette[i] = StPicture.Rgb(Read16(p + (uint)i * 2) & 0xFFF);
                break;
            }
            case 7:                                                                            // Setcolor
            {
                int n = Read16(sp + 2) & 15, c = (short)Read16(sp + 4);
                Cpu.D[0] = (uint)StPicture.ToSt(_amos.StosPalette[n]);
                if (c >= 0) _amos.StosPalette[n] = StPicture.Rgb(c & 0xFFF);
                break;
            }
            case 17: Cpu.D[0] = (uint)Random.Shared.Next(1 << 24); break;                      // Random
            case 26:                                                                           // Jdisint
            case 27:                                                                           // Jenabint
            {
                int channel = Read16(sp + 2) & 15, bit = 1 << (channel & 7);
                int enable = channel >= 8 ? 3 : 4, mask = channel >= 8 ? 9 : 10;
                foreach (int r in new[] { enable, mask })
                    Mfp.Write(r, (byte)(function == 27 ? Mfp.Read(r) | bit : Mfp.Read(r) & ~bit));
                break;
            }
            case 28:                                                                           // Giaccess
            {
                int data = Read16(sp + 2) & 0xFF, register = Read16(sp + 4);
                if ((register & 0x80) != 0) WriteYm(register & 15, (byte)data);
                Cpu.D[0] = Ym[register & 15];
                break;
            }
            case 29:                                                                           // Offgibit
            case 30:                                                                           // Ongibit
            {
                int bits = Read16(sp + 2);
                WriteYm(14, (byte)(function == 30 ? Ym[14] | bits : Ym[14] & bits));
                break;
            }
            case 31:                                                                           // Xbtimer
            {
                int timer = Read16(sp + 2) & 3, control = Read16(sp + 4) & 0xFF, data = Read16(sp + 6) & 0xFF;
                uint routine = Read32(sp + 8);
                uint[] vectors = { 0x134, 0x120, 0x114, 0x110 };
                Write32(vectors[timer], routine);
                Mfp.Write(15 + timer, (byte)data);
                if (timer < 2) Mfp.Write(12 + timer, (byte)control);
                else
                {
                    byte cd = Mfp.Read(14);
                    Mfp.Write(14, timer == 2 ? (byte)((cd & 0x0F) | (control & 7) << 4) : (byte)((cd & 0xF0) | (control & 7)));
                }
                int channel = TimerChannel[timer], bit = 1 << (channel & 7);
                int enable = channel >= 8 ? 3 : 4, mask = channel >= 8 ? 9 : 10;
                Mfp.Write(enable, (byte)(Mfp.Read(enable) | bit));
                Mfp.Write(mask, (byte)(Mfp.Read(mask) | bit));
                break;
            }
            case 32:                                                                           // Dosound
            {
                uint list = Read32(sp + 2);
                Cpu.D[0] = _dosound;
                if ((int)list >= 0) { _dosound = list & 0xFFFFFF; _dosoundDelay = 0; }
                break;
            }
            case 38:                                                                           // Supexec
            {
                uint routine = Read32(sp + 2);
                Cpu.Push32(Cpu.PC);
                Cpu.PC = routine;
                break;
            }
            default: Cpu.D[0] = 0; break;
        }
    }
}
