using System;

namespace AmosLikeBasic;

// What the Z80 reads and writes: the memory, and the ports IN and OUT reach
public interface IZ80Bus
{
    byte Read(ushort address);
    void Write(ushort address, byte value);
    byte In(ushort port);
    void Out(ushort port, byte value);
}

// The Zilog Z80 (of the ZX Spectrum): its registers and their second set, IX and IY, I and R, the
// two interrupt flip-flops and modes 0 – 2. Every instruction with its prefixes (CB, ED, DD and FD,
// DDCB and FDCB), the undocumented ones too (IXh, SLL, the copies of (IX+d) shifts into a register),
// with the flags as the chip sets them, bits 3 and 5 included, and its T-states (memory without the
// Spectrum's contention).
public sealed class Z80
{
    public const byte FC = 1, FN = 2, FPV = 4, FX = 8, FH = 16, FY = 32, FZ = 64, FS = 128;

    public byte A, F, B, C, D, E, H, L, I, R;
    public ushort IX, IY, SP = 0xFFFF, PC;
    public ushort AF2, BC2, DE2, HL2;
    public bool IFF1, IFF2, Halted;
    public int IM;
    public long Cycles;
    private bool _eiDelay;                  // the instruction after EI takes no interrupt yet
    private readonly IZ80Bus _bus;

    public Z80(IZ80Bus bus) => _bus = bus;

    // Sign, zero and bits 3 and 5 of a result, and the same with parity
    private static readonly byte[] Sz = new byte[256], Szp = new byte[256];

    static Z80()
    {
        for (int i = 0; i < 256; i++)
        {
            Sz[i] = (byte)((i & (FS | FX | FY)) | (i == 0 ? FZ : 0));
            int bits = 0;
            for (int b = 0; b < 8; b++) bits += i >> b & 1;
            Szp[i] = (byte)(Sz[i] | ((bits & 1) == 0 ? FPV : 0));
        }
    }

    public ushort BC { get => (ushort)(B << 8 | C); set { B = (byte)(value >> 8); C = (byte)value; } }
    public ushort DE { get => (ushort)(D << 8 | E); set { D = (byte)(value >> 8); E = (byte)value; } }
    public ushort HL { get => (ushort)(H << 8 | L); set { H = (byte)(value >> 8); L = (byte)value; } }
    public ushort AF { get => (ushort)(A << 8 | F); set { A = (byte)(value >> 8); F = (byte)value; } }

    private byte Rd(int a) => _bus.Read((ushort)a);
    private void Wr(int a, byte v) => _bus.Write((ushort)a, v);
    private ushort Rd16(int a) => (ushort)(Rd(a) | Rd(a + 1) << 8);
    private void Wr16(int a, int v) { Wr(a, (byte)v); Wr(a + 1, (byte)(v >> 8)); }
    private byte Fetch() => Rd(PC++);
    private ushort Fetch16() { var v = Rd16(PC); PC += 2; return v; }
    private sbyte FetchD() => (sbyte)Fetch();

    public void Push16(int v) { SP -= 2; Wr16(SP, v); }
    public ushort Pop16() { var v = Rd16(SP); SP += 2; return v; }

    private void IncR() => R = (byte)(R & 0x80 | (R + 1) & 0x7F);

    public void Reset()
    {
        PC = 0; SP = 0xFFFF; A = F = 0xFF; I = R = 0; IFF1 = IFF2 = false; IM = 0; Halted = false;
    }

    // A maskable interrupt (the Spectrum's, fifty times a second): taken when interrupts are on
    public bool Irq(byte bus = 0xFF)
    {
        if (!IFF1 || _eiDelay) return false;
        if (Halted) { Halted = false; PC++; }
        IFF1 = IFF2 = false;
        IncR();
        Push16(PC);
        if (IM == 2) { PC = Rd16(I << 8 | bus); Cycles += 19; }
        else { PC = 0x38; Cycles += 13; }
        return true;
    }

    // One instruction (or, halted, four T-states of waiting)
    public void Step()
    {
        _eiDelay = false;
        if (Halted) { Cycles += 4; IncR(); return; }
        IncR();
        byte op = Fetch();
        switch (op)
        {
            case 0xCB: Cb(); return;
            case 0xED: Ed(); return;
            case 0xDD: Index(ref IX); return;
            case 0xFD: Index(ref IY); return;
        }
        Main(op);
    }

    // ── The registers by their number in an opcode: B C D E H L (HL) A ──
    private byte Get(int r) => r switch
    {
        0 => B, 1 => C, 2 => D, 3 => E, 4 => H, 5 => L, 6 => Rd(HL), _ => A,
    };

    private void Set(int r, byte v)
    {
        switch (r)
        {
            case 0: B = v; break;
            case 1: C = v; break;
            case 2: D = v; break;
            case 3: E = v; break;
            case 4: H = v; break;
            case 5: L = v; break;
            case 6: Wr(HL, v); break;
            default: A = v; break;
        }
    }

    private ushort GetRp(int p) => p switch { 0 => BC, 1 => DE, 2 => HL, _ => SP };

    private void SetRp(int p, ushort v)
    {
        switch (p)
        {
            case 0: BC = v; break;
            case 1: DE = v; break;
            case 2: HL = v; break;
            default: SP = v; break;
        }
    }

    private ushort GetRp2(int p) => p == 3 ? AF : GetRp(p);
    private void SetRp2(int p, ushort v) { if (p == 3) AF = v; else SetRp(p, v); }

    private bool Cond(int y) => y switch
    {
        0 => (F & FZ) == 0, 1 => (F & FZ) != 0, 2 => (F & FC) == 0, 3 => (F & FC) != 0,
        4 => (F & FPV) == 0, 5 => (F & FPV) != 0, 6 => (F & FS) == 0, _ => (F & FS) != 0,
    };

    // ── Arithmetic ──────────────────────────────────────────────────────
    private void Add(byte v, int carry = 0)
    {
        int r = A + v + carry;
        F = (byte)(Sz[r & 0xFF] | (r >> 8 & FC) | ((A ^ v ^ r) & FH) | (((A ^ ~v) & (A ^ r) & 0x80) != 0 ? FPV : 0));
        A = (byte)r;
    }

    private void Sub(byte v, int carry = 0, bool store = true)
    {
        int r = A - v - carry;
        byte f = (byte)(Sz[r & 0xFF] | (r >> 8 & FC) | FN | ((A ^ v ^ r) & FH) | (((A ^ v) & (A ^ r) & 0x80) != 0 ? FPV : 0));
        if (store) { F = f; A = (byte)r; }
        else F = (byte)(f & ~(FX | FY) | v & (FX | FY));   // CP: bits 3 and 5 from the operand
    }

    private void Alu(int y, byte v)
    {
        switch (y)
        {
            case 0: Add(v); break;
            case 1: Add(v, F & FC); break;
            case 2: Sub(v); break;
            case 3: Sub(v, F & FC); break;
            case 4: A &= v; F = (byte)(Szp[A] | FH); break;
            case 5: A ^= v; F = Szp[A]; break;
            case 6: A |= v; F = Szp[A]; break;
            default: Sub(v, 0, store: false); break;
        }
    }

    private byte Inc(byte v)
    {
        byte r = (byte)(v + 1);
        F = (byte)(F & FC | Sz[r] | (r == 0x80 ? FPV : 0) | ((r & 0x0F) == 0 ? FH : 0));
        return r;
    }

    private byte Dec(byte v)
    {
        byte r = (byte)(v - 1);
        F = (byte)(F & FC | FN | Sz[r] | (r == 0x7F ? FPV : 0) | ((r & 0x0F) == 0x0F ? FH : 0));
        return r;
    }

    private ushort Add16(ushort a, ushort b)
    {
        int r = a + b;
        F = (byte)(F & (FS | FZ | FPV) | (r >> 16 & FC) | ((a ^ b ^ r) >> 8 & FH) | (r >> 8 & (FX | FY)));
        return (ushort)r;
    }

    private void Adc16(ushort v)
    {
        int hl = HL, r = hl + v + (F & FC);
        F = (byte)((r >> 8 & (FS | FX | FY)) | ((r & 0xFFFF) == 0 ? FZ : 0) | ((hl ^ v ^ r) >> 8 & FH)
                   | (((hl ^ ~v) & (hl ^ r) & 0x8000) != 0 ? FPV : 0) | (r >> 16 & FC));
        HL = (ushort)r;
    }

    private void Sbc16(ushort v)
    {
        int hl = HL, r = hl - v - (F & FC);
        F = (byte)((r >> 8 & (FS | FX | FY)) | ((r & 0xFFFF) == 0 ? FZ : 0) | ((hl ^ v ^ r) >> 8 & FH) | FN
                   | (((hl ^ v) & (hl ^ r) & 0x8000) != 0 ? FPV : 0) | (r >> 16 & FC));
        HL = (ushort)r;
    }

    private void Daa()
    {
        int a = A, diff = 0, c = F & FC;
        bool n = (F & FN) != 0, h = (F & FH) != 0;
        if (h || (a & 0x0F) > 9) diff = 6;
        if (c != 0 || a > 0x99) { diff |= 0x60; c = 1; }
        int r = n ? a - diff : a + diff;
        bool nh = n ? h && (a & 0x0F) < 6 : (a & 0x0F) > 9;
        A = (byte)r;
        F = (byte)(Szp[A] | c | (n ? FN : 0) | (nh ? FH : 0));
    }

    // The CB shifts and rotates (0 – 7: RLC RRC RL RR SLA SRA SLL SRL)
    private byte Shift(int y, byte v)
    {
        int c, r;
        switch (y)
        {
            case 0: c = v >> 7; r = v << 1 | c; break;
            case 1: c = v & 1; r = v >> 1 | c << 7; break;
            case 2: c = v >> 7; r = v << 1 | (F & FC); break;
            case 3: c = v & 1; r = v >> 1 | (F & FC) << 7; break;
            case 4: c = v >> 7; r = v << 1; break;
            case 5: c = v & 1; r = v >> 1 | v & 0x80; break;
            case 6: c = v >> 7; r = v << 1 | 1; break;
            default: c = v & 1; r = v >> 1; break;
        }
        byte b = (byte)r;
        F = (byte)(Szp[b] | c);
        return b;
    }

    private void Bit(int b, byte v, int xy)
    {
        bool zero = (v & 1 << b) == 0;
        F = (byte)(F & FC | FH | (xy & (FX | FY)) | (zero ? FZ | FPV : 0) | (b == 7 && !zero ? FS : 0));
    }

    // ── The main opcodes (no prefix) ─────────────────────────────────────
    private void Main(byte op)
    {
        int x = op >> 6, y = op >> 3 & 7, z = op & 7, p = y >> 1, q = y & 1;
        switch (x)
        {
            case 0:
                switch (z)
                {
                    case 0:
                        switch (y)
                        {
                            case 0: Cycles += 4; break;
                            case 1: { var t = AF; AF = AF2; AF2 = t; Cycles += 4; break; }
                            case 2:
                            {
                                var d = FetchD();
                                B--;
                                if (B != 0) { PC = (ushort)(PC + d); Cycles += 13; } else Cycles += 8;
                                break;
                            }
                            case 3: { var d = FetchD(); PC = (ushort)(PC + d); Cycles += 12; break; }
                            default:
                            {
                                var d = FetchD();
                                if (Cond(y - 4)) { PC = (ushort)(PC + d); Cycles += 12; } else Cycles += 7;
                                break;
                            }
                        }
                        return;
                    case 1:
                        if (q == 0) { SetRp(p, Fetch16()); Cycles += 10; }
                        else { HL = Add16(HL, GetRp(p)); Cycles += 11; }
                        return;
                    case 2:
                        switch (y)
                        {
                            case 0: Wr(BC, A); Cycles += 7; break;
                            case 1: A = Rd(BC); Cycles += 7; break;
                            case 2: Wr(DE, A); Cycles += 7; break;
                            case 3: A = Rd(DE); Cycles += 7; break;
                            case 4: Wr16(Fetch16(), HL); Cycles += 16; break;
                            case 5: HL = Rd16(Fetch16()); Cycles += 16; break;
                            case 6: Wr(Fetch16(), A); Cycles += 13; break;
                            default: A = Rd(Fetch16()); Cycles += 13; break;
                        }
                        return;
                    case 3:
                        SetRp(p, (ushort)(GetRp(p) + (q == 0 ? 1 : -1)));
                        Cycles += 6;
                        return;
                    case 4: Set(y, Inc(Get(y))); Cycles += y == 6 ? 11 : 4; return;
                    case 5: Set(y, Dec(Get(y))); Cycles += y == 6 ? 11 : 4; return;
                    case 6: { var n = Fetch(); Set(y, n); Cycles += y == 6 ? 10 : 7; return; }
                    default:
                        Cycles += 4;
                        switch (y)
                        {
                            case 0: { int c = A >> 7; A = (byte)(A << 1 | c); F = (byte)(F & (FS | FZ | FPV) | A & (FX | FY) | c); break; }
                            case 1: { int c = A & 1; A = (byte)(A >> 1 | c << 7); F = (byte)(F & (FS | FZ | FPV) | A & (FX | FY) | c); break; }
                            case 2: { int c = A >> 7; A = (byte)(A << 1 | F & FC); F = (byte)(F & (FS | FZ | FPV) | A & (FX | FY) | c); break; }
                            case 3: { int c = A & 1; A = (byte)(A >> 1 | (F & FC) << 7); F = (byte)(F & (FS | FZ | FPV) | A & (FX | FY) | c); break; }
                            case 4: Daa(); break;
                            case 5: A = (byte)~A; F = (byte)(F & (FS | FZ | FPV | FC) | FH | FN | A & (FX | FY)); break;
                            case 6: F = (byte)(F & (FS | FZ | FPV) | FC | A & (FX | FY)); break;
                            default: F = (byte)(F & (FS | FZ | FPV) | ((F & FC) != 0 ? FH : FC) | A & (FX | FY)); break;
                        }
                        return;
                }
            case 1:
                if (y == 6 && z == 6) { Halted = true; PC--; Cycles += 4; return; }
                Set(y, Get(z));
                Cycles += y == 6 || z == 6 ? 7 : 4;
                return;
            case 2:
                Alu(y, Get(z));
                Cycles += z == 6 ? 7 : 4;
                return;
        }
        switch (z)
        {
            case 0:
                if (Cond(y)) { PC = Pop16(); Cycles += 11; } else Cycles += 5;
                return;
            case 1:
                if (q == 0) { SetRp2(p, Pop16()); Cycles += 10; return; }
                switch (p)
                {
                    case 0: PC = Pop16(); Cycles += 10; break;
                    case 1:
                    {
                        var t = BC; BC = BC2; BC2 = t;
                        t = DE; DE = DE2; DE2 = t;
                        t = HL; HL = HL2; HL2 = t;
                        Cycles += 4;
                        break;
                    }
                    case 2: PC = HL; Cycles += 4; break;
                    default: SP = HL; Cycles += 6; break;
                }
                return;
            case 2:
            {
                var nn = Fetch16();
                if (Cond(y)) PC = nn;
                Cycles += 10;
                return;
            }
            case 3:
                switch (y)
                {
                    case 0: PC = Fetch16(); Cycles += 10; break;
                    case 2: { var n = Fetch(); _bus.Out((ushort)(A << 8 | n), A); Cycles += 11; break; }
                    case 3: { var n = Fetch(); A = _bus.In((ushort)(A << 8 | n)); Cycles += 11; break; }
                    case 4: { var t = Rd16(SP); Wr16(SP, HL); HL = t; Cycles += 19; break; }
                    case 5: { var t = DE; DE = HL; HL = t; Cycles += 4; break; }
                    case 6: IFF1 = IFF2 = false; Cycles += 4; break;
                    default: IFF1 = IFF2 = true; _eiDelay = true; Cycles += 4; break;
                }
                return;
            case 4:
            {
                var nn = Fetch16();
                if (Cond(y)) { Push16(PC); PC = nn; Cycles += 17; } else Cycles += 10;
                return;
            }
            case 5:
                if (q == 0) { Push16(GetRp2(p)); Cycles += 11; return; }
                { var nn = Fetch16(); Push16(PC); PC = nn; Cycles += 17; }
                return;
            case 6: Alu(y, Fetch()); Cycles += 7; return;
            default: Push16(PC); PC = (ushort)(y * 8); Cycles += 11; return;
        }
    }

    // ── CB: shifts, BIT, RES and SET ─────────────────────────────────────
    private void Cb()
    {
        IncR();
        byte op = Fetch();
        int x = op >> 6, y = op >> 3 & 7, z = op & 7;
        byte v = Get(z);
        switch (x)
        {
            case 0: Set(z, Shift(y, v)); Cycles += z == 6 ? 15 : 8; break;
            case 1: Bit(y, v, z == 6 ? H : v); Cycles += z == 6 ? 12 : 8; break;
            case 2: Set(z, (byte)(v & ~(1 << y))); Cycles += z == 6 ? 15 : 8; break;
            default: Set(z, (byte)(v | 1 << y)); Cycles += z == 6 ? 15 : 8; break;
        }
    }

    // ── ED: the rest ─────────────────────────────────────────────────────
    private void Ed()
    {
        IncR();
        byte op = Fetch();
        int x = op >> 6, y = op >> 3 & 7, z = op & 7, p = y >> 1, q = y & 1;
        if (x == 1)
        {
            switch (z)
            {
                case 0:
                {
                    var v = _bus.In(BC);
                    if (y != 6) Set(y, v);
                    F = (byte)(F & FC | Szp[v]);
                    Cycles += 12;
                    return;
                }
                case 1: _bus.Out(BC, y == 6 ? (byte)0 : Get(y)); Cycles += 12; return;
                case 2:
                    if (q == 0) Sbc16(GetRp(p)); else Adc16(GetRp(p));
                    Cycles += 15;
                    return;
                case 3:
                    if (q == 0) Wr16(Fetch16(), GetRp(p)); else SetRp(p, Rd16(Fetch16()));
                    Cycles += 20;
                    return;
                case 4: { var a = A; A = 0; Sub(a); Cycles += 8; return; }
                case 5: PC = Pop16(); IFF1 = IFF2; Cycles += 14; return;
                case 6: IM = (y & 3) switch { 2 => 1, 3 => 2, _ => 0 }; Cycles += 8; return;
                default:
                    switch (y)
                    {
                        case 0: I = A; Cycles += 9; break;
                        case 1: R = A; Cycles += 9; break;
                        case 2: A = I; F = (byte)(F & FC | Sz[A] | (IFF2 ? FPV : 0)); Cycles += 9; break;
                        case 3: A = R; F = (byte)(F & FC | Sz[A] | (IFF2 ? FPV : 0)); Cycles += 9; break;
                        case 4:
                        {
                            byte v = Rd(HL);
                            Wr(HL, (byte)(A << 4 | v >> 4));
                            A = (byte)(A & 0xF0 | v & 0x0F);
                            F = (byte)(F & FC | Szp[A]);
                            Cycles += 18;
                            break;
                        }
                        case 5:
                        {
                            byte v = Rd(HL);
                            Wr(HL, (byte)(v << 4 | A & 0x0F));
                            A = (byte)(A & 0xF0 | v >> 4);
                            F = (byte)(F & FC | Szp[A]);
                            Cycles += 18;
                            break;
                        }
                        default: Cycles += 8; break;
                    }
                    return;
            }
        }
        if (x == 2 && y >= 4 && z <= 3)
        {
            Block(y, z);
            return;
        }
        Cycles += 8;   // an ED opcode that does nothing
    }

    // LDI, CPI, INI, OUTI and their D and repeating forms
    private void Block(int y, int z)
    {
        int dir = (y & 1) == 0 ? 1 : -1;
        bool repeat = y >= 6;
        switch (z)
        {
            case 0:
            {
                byte v = Rd(HL);
                Wr(DE, v);
                HL = (ushort)(HL + dir); DE = (ushort)(DE + dir); BC--;
                int n = v + A;
                F = (byte)(F & (FS | FZ | FC) | (BC != 0 ? FPV : 0) | n & FX | (n & 2) << 4);
                if (repeat && BC != 0) { PC -= 2; Cycles += 21; } else Cycles += 16;
                return;
            }
            case 1:
            {
                byte v = Rd(HL);
                int r = A - v;
                HL = (ushort)(HL + dir); BC--;
                int h = (A ^ v ^ r) & FH;
                F = (byte)(F & FC | Sz[r & 0xFF] & ~(FX | FY) | h | FN | (BC != 0 ? FPV : 0));
                int n = r - (h != 0 ? 1 : 0);
                F |= (byte)(n & FX | (n & 2) << 4);
                if (repeat && BC != 0 && (r & 0xFF) != 0) { PC -= 2; Cycles += 21; } else Cycles += 16;
                return;
            }
            case 2:
            {
                byte v = _bus.In(BC);
                Wr(HL, v);
                HL = (ushort)(HL + dir); B--;
                F = (byte)(Sz[B] | ((v & 0x80) != 0 ? FN : 0));
                if (repeat && B != 0) { PC -= 2; Cycles += 21; } else Cycles += 16;
                return;
            }
            default:
            {
                byte v = Rd(HL);
                B--;
                _bus.Out(BC, v);
                HL = (ushort)(HL + dir);
                F = (byte)(Sz[B] | ((v & 0x80) != 0 ? FN : 0));
                if (repeat && B != 0) { PC -= 2; Cycles += 21; } else Cycles += 16;
                return;
            }
        }
    }

    // ── DD and FD: HL is IX (or IY), H and L its halves, (HL) is (IX+d) ──
    private void Index(ref ushort ix)
    {
        IncR();
        byte op = Fetch();
        switch (op)
        {
            case 0xDD: case 0xFD: case 0xED:
                // Another prefix: this one counts as a NOP
                Cycles += 4;
                PC--;
                return;
            case 0xCB: IndexCb(ix); return;
        }
        int x = op >> 6, y = op >> 3 & 7, z = op & 7, p = y >> 1, q = y & 1;

        // The instructions that use HL, H or L: the rest are as without the prefix, 4 T-states longer
        byte GetI(int r, ushort i) => r switch { 4 => (byte)(i >> 8), 5 => (byte)i, _ => Get(r) };
        void SetI(int r, byte v, ref ushort i)
        {
            if (r == 4) i = (ushort)(i & 0x00FF | v << 8);
            else if (r == 5) i = (ushort)(i & 0xFF00 | v);
            else Set(r, v);
        }

        switch (op)
        {
            case 0x09: case 0x19: case 0x29: case 0x39:
                ix = Add16(ix, p == 2 ? ix : GetRp(p)); Cycles += 15; return;
            case 0x21: ix = Fetch16(); Cycles += 14; return;
            case 0x22: Wr16(Fetch16(), ix); Cycles += 20; return;
            case 0x2A: ix = Rd16(Fetch16()); Cycles += 20; return;
            case 0x23: ix++; Cycles += 10; return;
            case 0x2B: ix--; Cycles += 10; return;
            case 0x24: case 0x25: case 0x2C: case 0x2D:
            {
                byte v = GetI(y, ix);
                v = z == 4 ? Inc(v) : Dec(v);
                SetI(y, v, ref ix);
                Cycles += 8;
                return;
            }
            case 0x26: case 0x2E: SetI(y, Fetch(), ref ix); Cycles += 11; return;
            case 0x34: case 0x35:
            {
                int a = ix + FetchD();
                Wr(a, z == 4 ? Inc(Rd(a)) : Dec(Rd(a)));
                Cycles += 23;
                return;
            }
            case 0x36: { int a = ix + FetchD(); Wr(a, Fetch()); Cycles += 19; return; }
            case 0xE1: ix = Pop16(); Cycles += 14; return;
            case 0xE3: { var t = Rd16(SP); Wr16(SP, ix); ix = t; Cycles += 23; return; }
            case 0xE5: Push16(ix); Cycles += 15; return;
            case 0xE9: PC = ix; Cycles += 8; return;
            case 0xF9: SP = ix; Cycles += 10; return;
        }
        if (x == 1 && !(y == 6 && z == 6))
        {
            if (y == 6) { int a = ix + FetchD(); Wr(a, Get(z)); Cycles += 19; return; }
            if (z == 6) { int a = ix + FetchD(); Set(y, Rd(a)); Cycles += 19; return; }
            if (y is 4 or 5 || z is 4 or 5) { SetI(y, GetI(z, ix), ref ix); Cycles += 8; return; }
        }
        if (x == 2)
        {
            if (z == 6) { int a = ix + FetchD(); Alu(y, Rd(a)); Cycles += 19; return; }
            if (z is 4 or 5) { Alu(y, GetI(z, ix)); Cycles += 8; return; }
        }
        // Not one that uses HL: as without the prefix
        Cycles += 4;
        R = (byte)(R & 0x80 | (R - 1) & 0x7F);   // Main does not count it again
        IncR();
        Main(op);
    }

    // DDCB d op and FDCB d op: on (IX+d), the result also copied into a register (undocumented)
    private void IndexCb(ushort ix)
    {
        int a = ix + FetchD();
        byte op = Fetch();
        int x = op >> 6, y = op >> 3 & 7, z = op & 7;
        byte v = Rd(a);
        if (x == 1) { Bit(y, v, a >> 8); Cycles += 20; return; }
        byte r = x switch { 0 => Shift(y, v), 2 => (byte)(v & ~(1 << y)), _ => (byte)(v | 1 << y) };
        Wr(a, r);
        if (z != 6) Set(z, r);
        Cycles += 23;
    }
}
