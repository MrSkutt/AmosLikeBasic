using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using SkiaSharp;

namespace AmosLikeBasic;

// The Commodore 64 of C64 mode: 64 KB of RAM with the chips in it as the 6510 sees them, the
// screen editor that PRINT and INPUT go through (as the C64's operating system has it: the text is
// in screen memory at 1024 and its colours at 55296, and a POKE there shows), the keyboard and the
// joysticks, the clock, and the VIC-II that draws all of it with its border at every frame: text,
// multicolour, extended colour and bitmap modes, sprites and their collisions. The SID is played by
// C64Sound. SYS runs machine code on the 6510 (Mos6502); what it leaves running in an interrupt runs
// on the audio thread, as STOS mode does with the 68000. The C64's ROMs cannot come with the program:
// a small stand-in for the operating system handles the calls machine code makes most.
public sealed class C64Machine : IMos6502Bus, IStosBackground
{
    public const int CyclesPerLine = 63, Lines = 312, FrameCycles = CyclesPerLine * Lines;   // PAL
    public const int Width = 384, Height = 272, Left = 32, Top = 35;   // the picture, with its border

    public readonly byte[] Ram = new byte[65536];
    public readonly byte[] ColourRam = new byte[1024];
    public readonly byte[] Vic = new byte[64];
    private readonly byte[] _cia1 = new byte[16], _cia2 = new byte[16];
    private readonly byte[] _kernal = new byte[8192];
    public readonly Mos6502 Cpu;
    public readonly object Lock = new();
    public C64Sound? Sound;

    // The C64's time: frames gone by and the cycle within this one
    public long Frames;
    public int Cycle;
    public long Time => Frames * FrameCycles + Cycle;
    private long _jiffyBase;

    public int Joystick1, Joystick2;           // bits: up, down, left, right, fire, as the C64 reads them
    private byte _spriteHits, _backHits;       // the collision registers, until read
    private byte _ciaFlags, _ciaMask = 1;      // CIA 1's interrupt flags and which of them interrupt
    public bool CursorShown;                   // INPUT shows the cursor, blinking
    public List<object?> InputItems = new();
    // The files, the disk drive and the printer (C64Files), and the program as it was typed, for SAVE
    public readonly C64Files Files;
    public string ProgramText = "";
    private readonly Random _rnd = new();
    private double _lastRnd = 0.5;

    // The colours, as the Colodore palette (VICE's) shows them
    public static readonly int[] Palette =
    [
        0x000000, 0xFFFFFF, 0x813338, 0x75CEC8, 0x8E3C97, 0x56AC4D, 0x2E2C9B, 0xEDF171,
        0x8E5029, 0x553800, 0xC46C71, 0x4A4A4A, 0x7B7B7B, 0xA9FF9F, 0x706DEB, 0xB2B2B2,
    ];

    // The stand-in for the operating system's ROM (see SidPlayer's C64): the interrupt entry that goes
    // on through $0314, the routines that end an interrupt, and these addresses of our own
    private const ushort Idle = 0xE000, SysReturn = 0xE003;

    public C64Machine()
    {
        Files = new C64Files(this);
        Cpu = new Mos6502(this) { S = 0xF6 };
        Array.Fill(_kernal, (byte)0x60);
        void Code(int address, params byte[] code) => code.CopyTo(_kernal, address - 0xE000);
        Code(Idle, 0x4C, 0x00, 0xE0);                                                     // JMP $E000
        Code(0xFF48, 0x48, 0x8A, 0x48, 0x98, 0x48, 0xBA, 0xBD, 0x04, 0x01, 0x29, 0x10,
             0xF0, 0x03, 0x6C, 0x16, 0x03, 0x6C, 0x14, 0x03);
        Code(0xEA31, 0x4C, 0x7E, 0xEA);
        Code(0xEA7E, 0xAD, 0x0D, 0xDC, 0x68, 0xA8, 0x68, 0xAA, 0x68, 0x40);
        Code(0xFE43, 0x78, 0x6C, 0x18, 0x03);
        Code(0xFE47, 0x40);
        Code(0xFE66, 0x4C, 0x81, 0xEA);
        Code(0xFEBC, 0x68, 0xA8, 0x68, 0xAA, 0x68, 0x40);
        Code(0xFFFA, 0x43, 0xFE, 0xE2, 0xFC, 0x48, 0xFF);

        // As the C64 is after it starts: the vectors, the editor's colours and the screen at 1024
        Ram[0] = 0x2F; Ram[1] = 0x37;
        Ram[0x0314] = 0x31; Ram[0x0315] = 0xEA;
        Ram[0x0316] = 0x66; Ram[0x0317] = 0xFE;
        Ram[0x0318] = 0x47; Ram[0x0319] = 0xFE;
        Ram[0x2B] = 0x01; Ram[0x2C] = 0x08;               // where BASIC starts
        Ram[0x37] = 0x00; Ram[0x38] = 0xA0;               // and ends
        Ram[0x0286] = 14;                                 // the text's colour: light blue
        Ram[0x0288] = 4;                                  // the editor's screen at $0400
        Ram[0x028A] = 0;                                  // keys that repeat: the cursor keys, space, del
        Ram[0x0289] = 10;                                 // keyboard buffer: 10 keys
        Ram[0xC5] = Ram[0xCB] = 64;                       // no key held
        Ram[0x030C] = Ram[0x030D] = Ram[0x030E] = 0;
        Ram[0x0310] = 0x4C; Ram[0x0311] = 0x48; Ram[0x0312] = 0xB2;   // USR: JMP $B248, ?ILLEGAL QUANTITY
        Vic[0x11] = 0x1B; Vic[0x16] = 0xC8; Vic[0x18] = 0x15; Vic[0x19] = 0x71; Vic[0x1A] = 0xF0;
        Vic[0x20] = 14; Vic[0x21] = 6; Vic[0x22] = 1; Vic[0x23] = 2; Vic[0x24] = 3;
        Vic[0x25] = 4; Vic[0x26] = 0;
        for (int i = 0; i < 8; i++) Vic[0x27 + i] = (byte)(i + 1);
        _cia1[0] = 0x7F; _cia1[2] = 0xFF; _cia1[4] = 0x25; _cia1[5] = 0x40; _cia1[0x0E] = 0x11;
        _cia2[0] = 0x97; _cia2[2] = 0x3F;
        ClearScreen();
    }

    // A .PRG put in memory at its load address; a BASIC program also sets where BASIC's variables start
    public void Load(byte[] prg, bool basic = false)
    {
        int at = prg[0] | prg[1] << 8;
        int n = Math.Min(prg.Length - 2, 0x10000 - at);
        Array.Copy(prg, 2, Ram, at, n);
        if (basic)
        {
            int end = at + n;
            Ram[0x2D] = (byte)end; Ram[0x2E] = (byte)(end >> 8);
            Ram[0x2F] = Ram[0x31] = (byte)end; Ram[0x30] = Ram[0x32] = (byte)(end >> 8);
        }
    }

    // ── Memory as the 6510 sees it ────────────────────────────────────────
    private int Port => Ram[1] | ~Ram[0] & 0x17;
    private bool IoVisible => (Port & 3) != 0 && (Port & 4) != 0;
    private bool CharRomVisible => (Port & 3) != 0 && (Port & 4) == 0;
    private bool KernalVisible => (Port & 2) != 0;

    public byte Read(ushort a)
    {
        if (a >= 0xD000 && a < 0xE000)
        {
            if (IoVisible) return ReadIo(a);
            if (CharRomVisible) return C64Font.Rom[a & 0xFFF];
        }
        else if (a >= 0xE000 && KernalVisible) return _kernal[a - 0xE000];
        if (a is >= 0xA0 and <= 0xA2) UpdateJiffies();
        return Ram[a];
    }

    public void Write(ushort a, byte v)
    {
        if (a >= 0xD000 && a < 0xE000 && IoVisible) { WriteIo(a, v); return; }
        Ram[a] = v;
        if (a is >= 0xA0 and <= 0xA2) _jiffyBase += JiffiesIn(a, v);
        // A sprite's pointer, changed in the frame by a multiplexer
        if ((a & 0x3F8) == 0x3F8 && (a & 0xC000) == VicBank && (a & 0x3C00) == (Vic[0x18] >> 4 & 15) * 0x400)
            LogWrite(PointerReg + (a & 7), v);
    }

    public byte Peek(int address) => Read((ushort)address);

    public void Poke(int address, int value)
    {
        if (address < 0 || address > 65535) throw new Exception("?ILLEGAL QUANTITY  ERROR (POKE " + address + ")");
        if (value < 0 || value > 255) throw new Exception("?ILLEGAL QUANTITY  ERROR (POKE ," + value + ")");
        Write((ushort)address, (byte)value);
    }

    private byte ReadIo(ushort a)
    {
        if (a < 0xD400)
        {
            int r = a & 63;
            int raster = Raster;
            switch (r)
            {
                case 0x11: return (byte)(Vic[0x11] & 0x7F | (raster & 0x100) >> 1);
                case 0x12: return (byte)raster;
                case 0x13: case 0x14: return 0;
                case 0x16: return (byte)(Vic[0x16] | 0xC0);
                case 0x18: return (byte)(Vic[0x18] | 0x01);
                case 0x19: return (byte)(Vic[0x19] | 0x70 | ((Vic[0x19] & Vic[0x1A] & 15) != 0 ? 0x80 : 0));
                case 0x1A: return (byte)(Vic[0x1A] | 0xF0);
                case 0x1E: { Collisions(); var h = _spriteHits; _spriteHits = 0; return h; }
                case 0x1F: { Collisions(); var h = _backHits; _backHits = 0; return h; }
            }
            if (r is >= 0x20 and <= 0x2E) return (byte)(Vic[r] | 0xF0);
            return r > 0x2E ? (byte)0xFF : Vic[r];
        }
        if (a < 0xD800)
        {
            int r = a & 31;
            if (r >= 0x19) return Sound != null ? Sound.Read(r) : r is 0x19 or 0x1A ? (byte)0xFF : (byte)0;
            return 0;
        }
        if (a < 0xDC00) return (byte)(ColourRam[a - 0xD800] & 15);
        if (a < 0xDD00) return ReadCia1(a & 15);
        if (a < 0xDE00)
        {
            int r = a & 15;
            return r == 0 ? (byte)(_cia2[0] | ~_cia2[2] & 0xFF) : _cia2[r];
        }
        return 0;
    }

    private byte ReadCia1(int r)
    {
        switch (r)
        {
            case 0:
            {
                // Port A: the keyboard's columns (as written) and joystick 2
                int v = (_cia1[0] | ~_cia1[2]) & 0xFF;
                return (byte)(v & ~Joystick2 & 0xFF);
            }
            case 1:
            {
                // Port B: the keyboard's rows of the columns chosen on port A, and joystick 1
                int cols = ~((_cia1[0] | ~_cia1[2]) & ~Joystick2) & 0xFF;
                int rows = 0xFF;
                foreach (var code in _held)
                    if (code < 64 && (cols & 1 << (code >> 3)) != 0) rows &= ~(1 << (code & 7));
                return (byte)(rows & ~Joystick1 & 0xFF);
            }
            case 4: case 5:
            {
                // Timer A counts down from its latch, 60 times a second as the system sets it
                int latch = _cia1[4] | _cia1[5] << 8;
                int v = latch - (int)(Time % (latch + 1));
                return (byte)(r == 4 ? v : v >> 8);
            }
            case 6: return (byte)(0xFF - Time % 256);
            case 7: return (byte)(0xFF - Time / 256 % 256);
            case 8: return (byte)(Time / 98525 % 10);
            case 9: return (byte)ToBcd((int)(Time / 985248 % 60));
            case 10: return (byte)ToBcd((int)(Time / 985248 / 60 % 60));
            case 11: return (byte)ToBcd((int)(Time / 985248 / 3600 % 12));
            case 13: { var f = _ciaFlags; _ciaFlags = 0; return (byte)(f | ((f & _ciaMask) != 0 ? 0x80 : 0)); }
        }
        return _cia1[r];
    }

    private static int ToBcd(int v) => v / 10 << 4 | v % 10;

    private void WriteIo(ushort a, byte v)
    {
        if (a < 0xD400)
        {
            int r = a & 63;
            if (r == 0x19) { Vic[0x19] &= (byte)~(v & 15); return; }
            if (r is 0x1E or 0x1F) return;
            Vic[r] = v;
            _vicChanged = true;
            if (r < 0x2F && r is not (0x12 or 0x13 or 0x14 or 0x1A)) LogWrite(r, v);
            return;
        }
        if (a < 0xD800)
        {
            var s = SoundChip();
            if (Thread.CurrentThread.ManagedThreadId == _audioThread) s.WriteLive(a & 31, v);
            else s.Write(Time + _sysCycles, a & 31, v);
            return;
        }
        if (a < 0xDC00) { ColourRam[a - 0xD800] = (byte)(v & 15); return; }
        if (a < 0xDD00)
        {
            int r = a & 15;
            if (r == 13)
            {
                if ((v & 0x80) != 0) _ciaMask |= (byte)(v & 0x1F);
                else _ciaMask &= (byte)~(v & 0x1F);
                return;
            }
            _cia1[r] = v;
            return;
        }
        if (a < 0xDE00)
        {
            _cia2[a & 15] = v;
            if ((a & 15) is 0 or 2) LogWrite(BankReg, (byte)(VicBank >> 14));
        }
    }

    public C64Sound SoundChip()
    {
        if (Sound == null)
        {
            Sound = new C64Sound(ChiptuneSynth.SampleRate);
            ChiptuneSynth.PlayChipMusic(Sound);
        }
        return Sound;
    }

    // The line the VIC draws now
    public int Raster => FrameCycle() / CyclesPerLine % Lines;

    // Where in the frame the code that is running is: the background's interrupts keep their own time
    // (the CPU's cycles), SYS the frame's cycles and what it has run of them
    private int FrameCycle() => Thread.CurrentThread.ManagedThreadId == _audioThread
        ? (int)(Cpu.Cycles % FrameCycles)
        : (int)((Cycle + _sysCycles) % FrameCycles);

    // ── The clock: TI counts sixtieths of a second, and is kept at 160 – 162 ──
    public long Jiffies => (Time * 60 / 985248 + _jiffyBase) % 5184000;

    private void UpdateJiffies()
    {
        long j = Jiffies;
        Ram[0xA0] = (byte)(j >> 16); Ram[0xA1] = (byte)(j >> 8); Ram[0xA2] = (byte)j;
    }

    // A POKE to the clock moves it
    private long JiffiesIn(ushort a, byte v)
    {
        long old = Jiffies;
        int shift = (0xA2 - a) * 8;
        long now = old & ~(0xFFL << shift) | (long)v << shift;
        return now - old;
    }

    public void SetTime(string hhmmss)
    {
        var d = hhmmss.Trim();
        if (d.Length != 6 || !int.TryParse(d, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            throw new Exception("?ILLEGAL QUANTITY  ERROR");
        int h = int.Parse(d[..2], CultureInfo.InvariantCulture), m = int.Parse(d[2..4], CultureInfo.InvariantCulture), s = int.Parse(d[4..], CultureInfo.InvariantCulture);
        long want = ((h * 60L + m) * 60 + s) * 60;
        _jiffyBase += want - Jiffies;
    }

    public string TimeText
    {
        get
        {
            long s = Jiffies / 60;
            return $"{s / 3600 % 24:00}{s / 60 % 60:00}{s % 60:00}";
        }
    }

    // RND as the C64's: a negative number starts the numbers again from it, 0 takes them from the
    // clock, a positive one gives the next
    public double Rnd(double x)
    {
        if (x < 0)
        {
            var r = new Random(BitConverter.DoubleToInt64Bits(x).GetHashCode());
            _seeded = r;
            _lastRnd = r.NextDouble();
            return _lastRnd;
        }
        if (x == 0) return _lastRnd = (Time % 65536) / 65536.0 * 0.999 + _rnd.NextDouble() * 0.001;
        return _lastRnd = (_seeded ?? _rnd).NextDouble();
    }

    private Random? _seeded;

    // ── The screen editor: PRINT goes through it, as through the C64's CHROUT ──
    private int ScreenAddress => Ram[0x0288] << 8;
    public int Column { get => Math.Min(Ram[0xD3], (byte)39); set => Ram[0xD3] = (byte)value; }
    public int Row { get => Math.Min(Ram[0xD6], (byte)24); set => Ram[0xD6] = (byte)value; }
    private bool Reverse { get => Ram[0xC7] != 0; set => Ram[0xC7] = (byte)(value ? 0x12 : 0); }
    private int TextColour => Ram[0x0286] & 15;

    public void ClearScreen()
    {
        int s = ScreenAddress;
        for (int i = 0; i < 1000; i++)
        {
            Ram[(s + i) & 0xFFFF] = 32;
            if (s == 0x400) ColourRam[i] = (byte)(Vic[0x21] & 15);
        }
        if (s != 0x400) for (int i = 0; i < 1000; i++) ColourRam[i] = (byte)(Vic[0x21] & 15);
        Column = 0; Row = 0;
    }

    private void ScrollUp()
    {
        int s = ScreenAddress;
        for (int i = 0; i < 960; i++)
        {
            Ram[(s + i) & 0xFFFF] = Ram[(s + i + 40) & 0xFFFF];
            ColourRam[i] = ColourRam[i + 40];
        }
        for (int i = 960; i < 1000; i++)
        {
            Ram[(s + i) & 0xFFFF] = 32;
            ColourRam[i] = (byte)(Vic[0x21] & 15);
        }
    }

    private void NewLine()
    {
        Column = 0;
        if (Row >= 24) ScrollUp();
        else Row = Row + 1;
    }

    private static readonly Dictionary<int, int> ColourCodes = new()
    {
        [144] = 0, [5] = 1, [28] = 2, [159] = 3, [156] = 4, [30] = 5, [31] = 6, [158] = 7,
        [129] = 8, [149] = 9, [150] = 10, [151] = 11, [152] = 12, [153] = 13, [154] = 14, [155] = 15,
    };

    // One PETSCII character to the screen
    public void Out(int c)
    {
        c &= 0xFF;
        int s = ScreenAddress;
        switch (c)
        {
            case 13: case 141: NewLine(); Reverse = false; return;
            case 147: ClearScreen(); return;
            case 19: Column = 0; Row = 0; return;
            case 17: if (Row >= 24) ScrollUp(); else Row = Row + 1; return;
            case 145: if (Row > 0) Row = Row - 1; return;
            case 29: if (Column >= 39) NewLine(); else Column = Column + 1; return;
            case 157: if (Column > 0) Column = Column - 1; else if (Row > 0) { Row = Row - 1; Column = 39; } return;
            case 18: Reverse = true; return;
            case 146: Reverse = false; return;
            case 14: Vic[0x18] |= 2; return;
            case 142: Vic[0x18] &= unchecked((byte)~2); return;
            case 20:
            {
                // DEL: the rest of the line moves one place left
                if (Column == 0) { if (Row > 0) { Row = Row - 1; Column = 39; Put(s, 32); } return; }
                int at = Row * 40;
                for (int x = Column - 1; x < 39; x++) { Ram[(s + at + x) & 0xFFFF] = Ram[(s + at + x + 1) & 0xFFFF]; ColourRam[at + x] = ColourRam[at + x + 1]; }
                Ram[(s + at + 39) & 0xFFFF] = 32;
                Column = Column - 1;
                return;
            }
            case 148:
            {
                int at = Row * 40;
                for (int x = 39; x > Column; x--) { Ram[(s + at + x) & 0xFFFF] = Ram[(s + at + x - 1) & 0xFFFF]; ColourRam[at + x] = ColourRam[at + x - 1]; }
                Ram[(s + at + Column) & 0xFFFF] = 32;
                return;
            }
        }
        if (ColourCodes.TryGetValue(c, out var colour)) { Ram[0x0286] = (byte)colour; return; }
        int sc = Petscii.ScreenCode(c);
        if (sc < 0) return;
        if (Reverse) sc |= 0x80;
        Put(s, sc);
        if (Column >= 39) NewLine();
        else Column = Column + 1;
    }

    private void Put(int s, int sc)
    {
        int i = Row * 40 + Column;
        Ram[(s + i) & 0xFFFF] = (byte)sc;
        ColourRam[i] = (byte)TextColour;
    }

    public void Print(string text)
    {
        foreach (var ch in text) Out(ToPetscii(ch));
    }

    // A character of a string as PETSCII: strings hold PETSCII codes (0 – 255); the C64 font's
    // characters (U+E000 + code) are taken too, and small letters are the C64's unshifted ones
    public static int ToPetscii(char ch) => ch switch
    {
        < (char)256 when ch is >= 'a' and <= 'z' => ch - 32,
        < (char)256 => ch,
        >= '' and <= '' => ch - 0xE000,
        >= '' and <= '' => ch - 0xE100,
        _ => '?',
    };

    // A PETSCII code as a character of a string, so that ToPetscii gives it back: 97 – 122 are the
    // C64's graphics there, not small letters
    public static char FromPetscii(int c) => c is >= 97 and <= 122 ? (char)(0xE000 + c) : (char)c;

    // ── Numbers as the C64 prints them: 9 digits, a space or a minus in front, E from 1E9 and below .01 ──
    public static string Format(double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) return v < 0 ? "-1.70141183E+38" : " 1.70141183E+38";
        if (v == 0) return " 0";
        var sign = v < 0 ? "-" : " ";
        double a = Math.Abs(v);
        var e9 = a.ToString("E8", CultureInfo.InvariantCulture);      // d.ddddddddE+xxx
        var digits = (e9[0] + e9[2..10]).TrimEnd('0');
        int exp = int.Parse(e9[11..], CultureInfo.InvariantCulture) + 1;  // a = 0.digits × 10^exp
        if (digits.Length == 0) return " 0";
        string s;
        if (a >= 0.01 && exp <= 9)
        {
            if (exp <= 0) s = "." + new string('0', -exp) + digits;
            else if (digits.Length <= exp) s = digits + new string('0', exp - digits.Length);
            else s = digits[..exp] + "." + digits[exp..];
        }
        else
        {
            int e = exp - 1;
            s = digits[..1] + (digits.Length > 1 ? "." + digits[1..] : "") + "E" + (e < 0 ? "-" : "+") + Math.Abs(e).ToString("00", CultureInfo.InvariantCulture);
        }
        return sign + s;
    }

    // VAL: a number at the start of a text, as the C64 reads it (spaces do not count); 0 if none
    public static double Val(string text)
    {
        var sb = new StringBuilder();
        int i = 0;
        string t = text.Replace(" ", "");
        if (i < t.Length && t[i] is '+' or '-') sb.Append(t[i++]);
        bool dot = false, digits = false;
        while (i < t.Length && (char.IsAsciiDigit(t[i]) || t[i] == '.' && !dot))
        {
            if (t[i] == '.') dot = true; else digits = true;
            sb.Append(t[i++]);
        }
        if (!digits) return 0;
        if (i < t.Length && t[i] == 'E')
        {
            int j = i + 1;
            var es = new StringBuilder("E");
            if (j < t.Length && t[j] is '+' or '-') es.Append(t[j++]);
            int start = es.Length;
            while (j < t.Length && char.IsAsciiDigit(t[j])) es.Append(t[j++]);
            if (es.Length > start) sb.Append(es);
        }
        return double.TryParse(sb.ToString().TrimEnd('.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    // A text the user typed, as a number for INPUT: null when it is not one ("?REDO FROM START")
    public static double? InputNumber(string text)
    {
        var t = text.Trim();
        if (t.Length == 0) return 0;
        var plain = t.Replace(" ", "");
        return System.Text.RegularExpressions.Regex.IsMatch(plain, @"^[+-]?(\d+\.?\d*|\.\d+)(E[+-]?\d+)?$")
            ? double.Parse(plain, NumberStyles.Float, CultureInfo.InvariantCulture) : null;
    }

    // ── The keyboard ─────────────────────────────────────────────────────
    // A key of the computer: the C64 key in the keyboard's matrix, the character it types, and with shift
    private sealed record Key(string Name, int Code, int Char, int Shifted, bool Repeats = false);

    private static readonly Key[] Keys = BuildKeys();

    private static Key[] BuildKeys()
    {
        var k = new List<Key>();
        int[] letterCodes = [10, 28, 20, 18, 14, 21, 26, 29, 33, 34, 37, 42, 36, 39, 38, 41, 62, 17, 13, 22, 30, 31, 9, 23, 25, 12];
        for (int i = 0; i < 26; i++) k.Add(new Key(((char)('A' + i)).ToString(), letterCodes[i], 65 + i, 193 + i));
        int[] digitCodes = [35, 56, 59, 8, 11, 16, 19, 24, 27, 32];
        string shiftedDigits = "0!\"#$%&'()";
        for (int i = 0; i < 10; i++)
        {
            k.Add(new Key("D" + i, digitCodes[i], '0' + i, i == 0 ? '0' : shiftedDigits[i]));
            k.Add(new Key("NumPad" + i, digitCodes[i], '0' + i, '0' + i));
        }
        k.AddRange([
            new Key("Space", 60, 32, 160, true), new Key("Return", 1, 13, 141), new Key("Enter", 1, 13, 141),
            new Key("Back", 0, 20, 148, true), new Key("Delete", 0, 20, 20, true), new Key("Insert", 0, 148, 148, true),
            new Key("Home", 51, 19, 147), new Key("Down", 7, 17, 145, true), new Key("Up", 7, 145, 145, true),
            new Key("Right", 2, 29, 157, true), new Key("Left", 2, 157, 157, true),
            new Key("F1", 4, 133, 137), new Key("F2", 4, 137, 137), new Key("F3", 5, 134, 138), new Key("F4", 5, 138, 138),
            new Key("F5", 6, 135, 139), new Key("F6", 6, 139, 139), new Key("F7", 3, 136, 140), new Key("F8", 3, 140, 140),
            new Key("Escape", 63, 3, 131), new Key("OemComma", 47, ',', '<'), new Key("OemPeriod", 44, '.', '>'),
            new Key("OemMinus", 43, '-', 221), new Key("Subtract", 43, '-', '-'), new Key("OemPlus", 40, '+', 219),
            new Key("Add", 40, '+', '+'), new Key("Multiply", 49, '*', 192), new Key("Divide", 55, '/', '?'),
            new Key("OemQuestion", 55, '/', '?'), new Key("OemSemicolon", 50, ';', ']'), new Key("Oem1", 45, ':', '['),
            new Key("OemQuotes", 50, ';', ']'), new Key("Oem7", 53, '=', '='), new Key("OemPipe", 48, 92, 169),
            new Key("OemOpenBrackets", 46, '@', 186), new Key("OemCloseBrackets", 49, '*', 192),
            new Key("Decimal", 44, '.', '.'),
        ]);
        return k.ToArray();
    }

    private readonly HashSet<int> _held = new();
    private readonly Dictionary<string, int> _heldFrames = new();

    private void Type(int petscii)
    {
        int n = Ram[0xC6];
        if (n >= Math.Clamp((int)Ram[0x0289], 1, 10)) return;
        Ram[0x0277 + n] = (byte)petscii;
        Ram[0xC6] = (byte)(n + 1);
    }

    // The keys looked at once a frame, as the C64's interrupt does: a key that goes down is typed into
    // the keyboard buffer (631 – 640, how many at 198), held keys repeat, 197 tells the key held
    private void ScanKeys(Func<string, bool>? down)
    {
        _held.Clear();
        int shiftFlags = 0;
        if (down != null)
        {
            bool shift = down("LeftShift") || down("RightShift");
            bool ctrl = down("LeftCtrl") || down("RightCtrl");
            bool cbm = down("LeftAlt") || down("RightAlt");
            if (shift) { shiftFlags |= 1; _held.Add(15); }
            if (cbm) { shiftFlags |= 2; _held.Add(61); }
            if (ctrl) { shiftFlags |= 4; _held.Add(58); }
            int first = 64;
            foreach (var key in Keys)
            {
                if (!down(key.Name)) { _heldFrames.Remove(key.Name); continue; }
                _held.Add(key.Code);
                if (key.Name is "Up" or "Left" or "Insert" or "F2" or "F4" or "F6" or "F8") _held.Add(15);
                if (first == 64) first = key.Code;
                _heldFrames.TryGetValue(key.Name, out var frames);
                _heldFrames[key.Name] = frames + 1;
                bool repeat = key.Repeats || Ram[0x028A] == 0x80;
                if (frames == 0 || repeat && Ram[0x028A] != 0x40 && frames >= 16 && (frames - 16) % 3 == 0)
                {
                    int ch = shift ? key.Shifted : key.Char;
                    if (cbm && key.Code is >= 9 and < 64 && key.Char is >= 65 and <= 90) ch = CbmLetter(key.Char);
                    if (ctrl && key.Char is >= 49 and <= 56) ch = new[] { 144, 5, 28, 159, 156, 30, 31, 158 }[key.Char - 49];
                    if (cbm && key.Char is >= 49 and <= 56) ch = new[] { 129, 149, 150, 151, 152, 153, 154, 155 }[key.Char - 49];
                    Type(ch);
                }
            }
            Ram[0xC5] = Ram[0xCB] = (byte)first;
        }
        else Ram[0xC5] = Ram[0xCB] = 64;
        Ram[0x028D] = (byte)shiftFlags;
    }

    private static int CbmLetter(int c) =>
        new byte[] { 176, 191, 188, 172, 177, 187, 165, 180, 162, 181, 161, 182, 167, 170, 185, 175, 171, 178, 174, 163, 184, 190, 179, 189, 183, 173 }[c - 65];

    // GET: the next key in the keyboard buffer, or 0
    public int NextKey()
    {
        int n = Ram[0xC6];
        if (n == 0) return 0;
        int c = Ram[0x0277];
        for (int i = 1; i < Math.Min((int)n, 10); i++) Ram[0x0276 + i] = Ram[0x0277 + i];
        Ram[0xC6] = (byte)(n - 1);
        return c;
    }

    // ── A frame ──────────────────────────────────────────────────────────
    public void Frame(Func<string, bool>? keyDown, int joystick)
    {
        Frames++;
        Cycle = Math.Max(0, Cycle - FrameCycles);
        lock (_logLock)
        {
            NextFrame(_mainLog);
            if (!_background) { _bgLog.Now.Clear(); _bgLog.Done.Clear(); }
        }
        Joystick2 = joystick & 0x1F;
        ScanKeys(keyDown);
        UpdateJiffies();
        // The raster interrupt's flag, as it would have been raised in the frame
        if ((Vic[0x1A] & 1) != 0) Vic[0x19] |= 1;
    }

    // ── The VIC-II: the frame drawn from memory, with its border ──────────
    private int VicBank => (3 - ((_cia2[0] | ~_cia2[2]) & 3)) * 0x4000;

    private byte VicRead(int bank, int a)
    {
        a &= 0x3FFF;
        if ((bank == 0 || bank == 0x8000) && (a & 0x3000) == 0x1000) return C64Font.Rom[a & 0xFFF];
        return Ram[bank + a];
    }

    // The VIC finds collisions as it draws; a program that looks before the next frame is drawn
    // gets them as the sprites are now
    private bool _vicChanged;
    private byte[]? _scratch;

    private void Collisions()
    {
        if (!_vicChanged) return;
        _scratch ??= new byte[Width * Height];
        Render(_scratch);
    }

    private readonly bool[] _fore = new bool[320 * 200];
    private readonly byte[] _spriteAt = new byte[Width * Height];

    // ── Raster effects: the registers as they were at each line of the frame ──
    // What the code wrote to the VIC (0 – $2E), the bank (CIA 2) and the sprites' pointers in the last
    // frame, with the raster line of each write: the picture is drawn a band of lines at a time, with
    // the registers as they were there. BASIC's own writes are kept for the colours of the border and
    // the background only, so that a sprite moved by POKE is not cut in two
    private const int RegCount = 73, BankReg = 64, PointerReg = 65;
    private const int FirstLine = 16;          // the raster line of the picture's top row

    private sealed class LineLog
    {
        public List<(int Line, int Reg, byte V)> Now = new(), Done = new();
        public long Frame = -1;
    }

    private readonly LineLog _mainLog = new(), _bgLog = new();
    private readonly object _logLock = new();

    private void LogWrite(int reg, byte v)
    {
        bool bg = Thread.CurrentThread.ManagedThreadId == _audioThread;
        if (!bg && !_inSys && reg is not (>= 0x20 and <= 0x24)) return;
        lock (_logLock)
        {
            var log = bg ? _bgLog : _mainLog;
            if (bg) TickBackground();
            if (log.Now.Count < 8192) log.Now.Add((FrameCycle() / CyclesPerLine, reg, v));
        }
    }

    private static void NextFrame(LineLog log)
    {
        (log.Done, log.Now) = (log.Now, log.Done);
        log.Now.Clear();
    }

    // The background's frames follow the CPU's cycles
    private void TickBackground()
    {
        long f = Cpu.Cycles / FrameCycles;
        if (f == _bgLog.Frame) return;
        if (f == _bgLog.Frame + 1) NextFrame(_bgLog);
        else { _bgLog.Now.Clear(); _bgLog.Done.Clear(); }
        _bgLog.Frame = f;
    }

    // The registers as they are now
    private byte[] Registers()
    {
        var r = new byte[RegCount];
        Array.Copy(Vic, r, 64);
        r[BankReg] = (byte)(VicBank >> 14);
        int pointers = VicBank + (Vic[0x18] >> 4 & 15) * 0x400 + 0x3F8;
        for (int n = 0; n < 8; n++) r[PointerReg + n] = Ram[pointers + n];
        return r;
    }

    public void Render(byte[] pixels)
    {
        _vicChanged = false;
        Array.Clear(_fore);
        Array.Clear(_spriteAt);
        List<(int Line, int Reg, byte V)> writes;
        lock (_logLock)
        {
            writes = new List<(int, int, byte)>(_mainLog.Done.Count + _bgLog.Done.Count);
            writes.AddRange(_mainLog.Done);
            writes.AddRange(_bgLog.Done);
        }
        var regs = Registers();
        if (writes.Count == 0) { RenderLines(pixels, regs, 0, Height); return; }

        // At the top of the frame the registers are as the last frame left them: its last writes
        foreach (var w in writes) regs[w.Reg] = w.V;
        var sorted = writes.Select((w, i) => (w, i)).OrderBy(x => x.w.Line).ThenBy(x => x.i).Select(x => x.w).ToList();
        int next = 0, from = 0;
        var band = (byte[])regs.Clone();
        for (int py = 0; py < Height; py++)
        {
            bool changed = false;
            while (next < sorted.Count && sorted[next].Line <= py + FirstLine)
            {
                var w = sorted[next++];
                if (regs[w.Reg] != w.V) { regs[w.Reg] = w.V; changed = true; }
            }
            if (!changed) continue;
            if (py > from) RenderLines(pixels, band, from, py);
            from = py;
            band = (byte[])regs.Clone();
        }
        RenderLines(pixels, band, from, Height);
    }

    // The rows from `top` to `bottom` (not included) of the picture, with these registers
    private void RenderLines(byte[] pixels, byte[] vic, int top, int bottom)
    {
        int bank = vic[BankReg] << 14;
        int d011 = vic[0x11], d016 = vic[0x16], d018 = vic[0x18];
        bool den = (d011 & 0x10) != 0;
        int border = vic[0x20] & 15;
        Array.Fill(pixels, (byte)border, top * Width, (bottom - top) * Width);
        if (!den) return;

        bool ecm = (d011 & 0x40) != 0, bmm = (d011 & 0x20) != 0, mcm = (d016 & 0x10) != 0;
        int yscroll = d011 & 7, xscroll = d016 & 7;
        int screen = (d018 >> 4 & 15) * 0x400;
        int chars = (d018 >> 1 & 7) * 0x800;
        int bitmap = (d018 >> 3 & 1) * 0x2000;
        int bg0 = vic[0x21] & 15, bg1 = vic[0x22] & 15, bg2 = vic[0x23] & 15, bg3 = vic[0x24] & 15;
        bool blink = CursorShown && Frames / 20 % 2 == 0;
        int cursorCell = Row * 40 + Column;

        for (int y = Math.Max(0, top - Top); y < Math.Min(200, bottom - Top); y++)
        {
            int sy = y - (yscroll - 3);
            int prow = Top + y;
            for (int x = 0; x < 320; x++)
            {
                int sx = x - xscroll;
                int colour;
                bool fore = false;
                if (sy < 0 || sy >= 200 || sx < 0) colour = bg0;
                else
                {
                    int cell = sy / 8 * 40 + sx / 8, line = sy & 7, bit = 7 - (sx & 7);
                    int code = VicRead(bank, screen + cell);
                    int cram = ColourRam[cell] & 15;
                    if (blink && cell == cursorCell && screen + bank == ScreenAddress) code ^= 0x80;
                    if (!bmm)
                    {
                        int glyphCode = ecm ? code & 63 : code;
                        int g = VicRead(bank, chars + glyphCode * 8 + line);
                        if (ecm && mcm) { colour = 0; }
                        else if (ecm)
                        {
                            fore = (g >> bit & 1) != 0;
                            colour = fore ? cram : (code >> 6) switch { 0 => bg0, 1 => bg1, 2 => bg2, _ => bg3 };
                        }
                        else if (mcm && (cram & 8) != 0)
                        {
                            int pair = g >> (bit & 6) & 3;
                            fore = pair >= 2;
                            colour = pair switch { 0 => bg0, 1 => bg1, 2 => bg2, _ => cram & 7 };
                        }
                        else
                        {
                            fore = (g >> bit & 1) != 0;
                            colour = fore ? (mcm ? cram & 7 : cram) : bg0;
                        }
                    }
                    else
                    {
                        int b = VicRead(bank, bitmap + cell * 8 + line);
                        if (ecm) colour = 0;
                        else if (mcm)
                        {
                            int pair = b >> (bit & 6) & 3;
                            fore = pair >= 2;
                            colour = pair switch { 0 => bg0, 1 => code >> 4, 2 => code & 15, _ => cram };
                        }
                        else
                        {
                            fore = (b >> bit & 1) != 0;
                            colour = fore ? code >> 4 : code & 15;
                        }
                    }
                }
                _fore[y * 320 + x] = fore;
                pixels[prow * Width + Left + x] = (byte)colour;
            }
        }

        DrawSprites(pixels, vic, bank, screen, top, bottom);

        // The border over everything: 38 columns and 24 rows cover more of the picture
        int left = Left + ((d016 & 8) == 0 ? 7 : 0), right = Left + 320 - ((d016 & 8) == 0 ? 9 : 0);
        int topEdge = Top + ((d011 & 8) == 0 ? 4 : 0), bottomEdge = Top + 200 - ((d011 & 8) == 0 ? 4 : 0);
        for (int y = top; y < bottom; y++)
        {
            int row = y * Width;
            if (y < topEdge || y >= bottomEdge) { Array.Fill(pixels, (byte)border, row, Width); continue; }
            Array.Fill(pixels, (byte)border, row, left);
            Array.Fill(pixels, (byte)border, row + right, Width - right);
        }
    }

    private void DrawSprites(byte[] pixels, byte[] vic, int bank, int screen, int top, int bottom)
    {
        int enabled = vic[0x15];
        if (enabled == 0) return;
        for (int n = 7; n >= 0; n--)
        {
            if ((enabled & 1 << n) == 0) continue;
            int sx = vic[n * 2] | ((vic[0x10] >> n & 1) << 8);
            int sy = vic[n * 2 + 1];
            bool mc = (vic[0x1C] >> n & 1) != 0, wide = (vic[0x1D] >> n & 1) != 0, tall = (vic[0x17] >> n & 1) != 0;
            bool behind = (vic[0x1B] >> n & 1) != 0;
            int colour = vic[0x27 + n] & 15, mc0 = vic[0x25] & 15, mc1 = vic[0x26] & 15;
            int data = vic[PointerReg + n] * 64;
            int px0 = sx - 24 + Left, py0 = sy - 50 + Top;
            for (int line = 0; line < 21 * (tall ? 2 : 1); line++)
            {
                int py = py0 + line;
                if (py < top) continue;
                if (py >= bottom) break;
                int r = line / (tall ? 2 : 1);
                int bits = VicRead(bank, data + r * 3) << 16 | VicRead(bank, data + r * 3 + 1) << 8 | VicRead(bank, data + r * 3 + 2);
                for (int dot = 0; dot < 24 * (wide ? 2 : 1); dot++)
                {
                    int px = px0 + dot;
                    if (px < 0 || px >= Width) continue;
                    int d = dot / (wide ? 2 : 1);
                    int c;
                    if (mc)
                    {
                        int pair = bits >> (22 - (d & ~1)) & 3;
                        if (pair == 0) continue;
                        c = pair switch { 1 => mc0, 2 => colour, _ => mc1 };
                    }
                    else
                    {
                        if ((bits >> (23 - d) & 1) == 0) continue;
                        c = colour;
                    }
                    int at = py * Width + px;
                    // Collisions: with another sprite, and with the picture's foreground
                    if (_spriteAt[at] != 0) _spriteHits |= (byte)(_spriteAt[at] | 1 << n);
                    _spriteAt[at] |= (byte)(1 << n);
                    int gx = px - Left, gy = py - Top;
                    bool onFore = gx >= 0 && gx < 320 && gy >= 0 && gy < 200 && _fore[gy * 320 + gx];
                    if (onFore) _backHits |= (byte)(1 << n);
                    if (behind && onFore) continue;
                    // Sprite 0 is in front: drawn last
                    pixels[at] = (byte)c;
                }
            }
        }
    }

    // ── SYS: machine code on the 6510 ────────────────────────────────────
    private int _audioThread = -1;
    private long _sysCycles;                  // cycles run by SYS in this frame
    private volatile bool _inSys;

    // Runs the code at an address until it returns, a frame at a time: true when it has returned.
    // A, X, Y and the flags come from 780 – 783 and go back there, as on the C64
    public bool SysStart(int address)
    {
        lock (Lock)
        {
            _inSys = true;
            Cpu.A = Ram[0x030C]; Cpu.X = Ram[0x030D]; Cpu.Y = Ram[0x030E];
            Cpu.P = (byte)(Ram[0x030F] & ~Mos6502.B | Mos6502.U);
            Cpu.Push16(SysReturn - 1);
            Cpu.PC = (ushort)address;
            Cpu.Jammed = false;
        }
        return false;
    }

    // One frame of a SYS; true when the code has returned
    public bool SysFrame()
    {
        lock (Lock)
        {
            _sysCycles = 0;
            long end = FrameCycles - Cycle;
            long start = Cpu.Cycles;
            long nextIrq = NextCiaIrq(start);
            while (Cpu.Cycles - start < end)
            {
                if (Cpu.PC == SysReturn && KernalVisible)
                {
                    Ram[0x030C] = Cpu.A; Ram[0x030D] = Cpu.X; Ram[0x030E] = Cpu.Y; Ram[0x030F] = Cpu.P;
                    Cycle += (int)(Cpu.Cycles - start);
                    _sysCycles = 0;
                    _inSys = false;
                    CheckBackground();
                    return true;
                }
                if (Cpu.Jammed) throw new Exception($"The machine code stopped (a JAM at ${Cpu.PC - 1:X4})");
                if (Trap()) continue;
                Cpu.Step();
                _sysCycles = Cpu.Cycles - start;
                // CIA 1's timer and the raster interrupt, as the code would see them
                if (Cpu.Cycles - start >= nextIrq - start)
                {
                    if (TimerRuns) _ciaFlags |= 1;
                    nextIrq += CiaPeriod;
                }
                if (RasterIrqDue(Cycle + (int)(Cpu.Cycles - start))) Vic[0x19] |= 1;
                if (IrqLine) Cpu.Irq();
            }
            Cycle += (int)(Cpu.Cycles - start);
            _sysCycles = 0;
            return false;
        }
    }

    // ── USR: machine code that takes a number in FAC1 and leaves one there ──

    public const int Fac1 = 0x61, Fac2 = 0x69;

    // USR(X): X in FAC1, the code at USR's vector (785/786) runs until it returns, and what it left in
    // FAC1 is the value. It runs at once, within the expression, for at most a second of the C64's time
    public double Usr(double x)
    {
        int vector = Ram[0x0311] | Ram[0x0312] << 8;
        if (Ram[0x0310] != 0x4C || vector == 0xB248) throw new Exception("?ILLEGAL QUANTITY  ERROR");
        lock (Lock)
        {
            SetFac(Fac1, x);
            byte a = Cpu.A, xr = Cpu.X, y = Cpu.Y, p = Cpu.P, s = Cpu.S;
            ushort pc = Cpu.PC;
            try
            {
                Cpu.Push16(SysReturn - 1);
                Cpu.PC = (ushort)vector;
                Cpu.Jammed = false;
                long start = Cpu.Cycles;
                while (!(Cpu.PC == SysReturn && KernalVisible))
                {
                    if (Cpu.Jammed) throw new Exception($"The machine code stopped (a JAM at ${Cpu.PC - 1:X4})");
                    if (Cpu.Cycles - start > 985248) throw new Exception("?USR: the machine code did not return within a second");
                    if (Trap()) continue;
                    Cpu.Step();
                }
                Cycle += (int)(Cpu.Cycles - start);
            }
            finally
            {
                Cpu.A = a; Cpu.X = xr; Cpu.Y = y; Cpu.P = p; Cpu.S = s; Cpu.PC = pc;
            }
            return GetFac(Fac1);
        }
    }

    // A floating accumulator (FAC1 at $61, FAC2 at $69): the exponent, four bytes of mantissa with
    // its top bit set, and the sign
    public double GetFac(int at)
    {
        if (Ram[at] == 0) return 0;
        uint m = (uint)(Ram[at + 1] << 24 | Ram[at + 2] << 16 | Ram[at + 3] << 8 | Ram[at + 4]);
        double v = m / 4294967296.0 * Math.Pow(2, Ram[at] - 128);
        return (Ram[at + 5] & 0x80) != 0 ? -v : v;
    }

    public void SetFac(int at, double v)
    {
        var (e, m) = Mantissa(v);
        Ram[at] = (byte)e;
        Ram[at + 1] = (byte)(m >> 24); Ram[at + 2] = (byte)(m >> 16); Ram[at + 3] = (byte)(m >> 8); Ram[at + 4] = (byte)m;
        Ram[at + 5] = (byte)(v < 0 ? 0xFF : 0);
        if (at == Fac1) Ram[0x70] = 0;   // the rounding byte
    }

    private static (int Exponent, uint Mantissa) Mantissa(double v)
    {
        double a = Math.Abs(v);
        if (a == 0 || double.IsNaN(a)) return (0, 0);
        int e = (int)Math.Floor(Math.Log2(a)) + 1;
        double f = a / Math.Pow(2, e);
        if (f >= 1) { f /= 2; e++; }
        if (f < 0.5) { f *= 2; e--; }
        double r = Math.Round(f * 4294967296.0);
        if (r >= 4294967296.0) { r = 2147483648.0; e++; }
        if (e + 128 > 255) throw new Exception("?OVERFLOW  ERROR");
        if (e + 128 < 1) return (0, 0);
        return (e + 128, (uint)r);
    }

    // A number in memory as BASIC keeps it in its variables: five bytes, the sign in the mantissa's top bit
    public double GetMflpt(int at)
    {
        byte e = Ram[at & 0xFFFF];
        if (e == 0) return 0;
        byte m1 = Ram[(at + 1) & 0xFFFF];
        uint m = (uint)((m1 | 0x80) << 24 | Ram[(at + 2) & 0xFFFF] << 16 | Ram[(at + 3) & 0xFFFF] << 8 | Ram[(at + 4) & 0xFFFF]);
        double v = m / 4294967296.0 * Math.Pow(2, e - 128);
        return (m1 & 0x80) != 0 ? -v : v;
    }

    public void SetMflpt(int at, double v)
    {
        var (e, m) = Mantissa(v);
        Ram[at & 0xFFFF] = (byte)e;
        Ram[(at + 1) & 0xFFFF] = (byte)((m >> 24 & 0x7F) | (v < 0 && e != 0 ? 0x80 : 0));
        Ram[(at + 2) & 0xFFFF] = (byte)(m >> 16); Ram[(at + 3) & 0xFFFF] = (byte)(m >> 8); Ram[(at + 4) & 0xFFFF] = (byte)m;
    }

    // BASIC's routines for numbers that USR code calls most, done here
    private bool FloatTrap(int pc)
    {
        double f = GetFac(Fac1);
        int Ay() => Cpu.A | Cpu.Y << 8;
        int Int16(double v)
        {
            v = Math.Floor(v);
            if (v < -32768 || v > 32767) throw new Exception("?ILLEGAL QUANTITY  ERROR");
            return (int)v;
        }
        switch (pc)
        {
            case 0xB1AA:   // FAC1 to a signed whole number: A high, Y low
            {
                int n = Int16(f);
                Ram[0x64] = Cpu.A = (byte)(n >> 8); Ram[0x65] = Cpu.Y = (byte)n;
                return true;
            }
            case 0xB1BF:   // AYINT: the same into $64/$65
            {
                int n = Int16(f);
                Ram[0x64] = (byte)(n >> 8); Ram[0x65] = (byte)n;
                return true;
            }
            case 0xB7F7:   // GETADR: FAC1 as an address (0 – 65535) in $14/$15, and Y low, A high
            {
                double v = Math.Floor(f);
                if (v < 0 || v > 65535) throw new Exception("?ILLEGAL QUANTITY  ERROR");
                int n = (int)v;
                Ram[0x14] = Cpu.Y = (byte)n; Ram[0x15] = Cpu.A = (byte)(n >> 8);
                return true;
            }
            case 0xBC9B:   // QINT: FAC1 as a 32-bit whole number in $62 – $65
            {
                long n = (long)Math.Floor(f);
                Ram[0x62] = (byte)(n >> 24); Ram[0x63] = (byte)(n >> 16); Ram[0x64] = (byte)(n >> 8); Ram[0x65] = (byte)n;
                return true;
            }
            case 0xB391: SetFac(Fac1, (short)(Cpu.Y | Cpu.A << 8)); return true;   // GIVAYF: A high, Y low
            case 0xB3A2: SetFac(Fac1, Cpu.Y); return true;                           // SNGFT: Y
            case 0xBBA2: SetFac(Fac1, GetMflpt(Ay())); return true;                  // MOVFM: memory at A/Y to FAC1
            case 0xBA8C: SetFac(Fac2, GetMflpt(Ay())); return true;                  // CONUPK: to FAC2
            case 0xBBD4: SetMflpt(Cpu.X | Cpu.Y << 8, f); return true;               // MOVMF: FAC1 to memory at X/Y
            case 0xBC0C: case 0xBC0F: SetFac(Fac2, f); return true;                  // MOVAF: FAC1 to FAC2
            case 0xBBFC: SetFac(Fac1, GetFac(Fac2)); return true;                    // MOVFA: FAC2 to FAC1
            case 0xB867: SetFac(Fac1, GetMflpt(Ay()) + f); return true;              // FADD: memory + FAC1
            case 0xB86A: SetFac(Fac1, GetFac(Fac2) + f); return true;                // FADDT: FAC2 + FAC1
            case 0xB850: SetFac(Fac1, GetMflpt(Ay()) - f); return true;              // FSUB: memory - FAC1
            case 0xB853: SetFac(Fac1, GetFac(Fac2) - f); return true;                // FSUBT
            case 0xBA28: SetFac(Fac1, GetMflpt(Ay()) * f); return true;              // FMULT
            case 0xBA2B: SetFac(Fac1, GetFac(Fac2) * f); return true;                // FMULTT
            case 0xBB0F:                                                             // FDIV: memory / FAC1
            case 0xBB12:                                                             // FDIVT: FAC2 / FAC1
                if (f == 0) throw new Exception("?DIVISION BY ZERO  ERROR");
                SetFac(Fac1, (pc == 0xBB0F ? GetMflpt(Ay()) : GetFac(Fac2)) / f);
                return true;
            case 0xBC2B:   // SIGN: A is 0, 1 or $FF
                Cpu.A = (byte)(f > 0 ? 1 : f < 0 ? 0xFF : 0);
                return true;
            case 0xBC58: SetFac(Fac1, Math.Abs(f)); return true;                     // ABS
            case 0xBFB4: SetFac(Fac1, -f); return true;                              // NEGOP
            case 0xBCCC: SetFac(Fac1, Math.Floor(f)); return true;                   // INT
            case 0xBDDD:   // FOUT: FAC1 as text at $0100, A/Y pointing at it
            {
                var t = Format(f);
                for (int i = 0; i < t.Length; i++) Ram[0x100 + i] = (byte)t[i];
                Ram[0x100 + t.Length] = 0;
                Cpu.A = 0x00; Cpu.Y = 0x01;
                return true;
            }
            default:
                return false;
        }
    }

    public void SysStop()
    {
        _inSys = false;
        CheckBackground();
    }

    private bool TimerRuns => (_cia1[0x0E] & 1) != 0;
    private int CiaPeriod => Math.Max(64, (_cia1[4] | _cia1[5] << 8) + 1);
    private long NextCiaIrq(long now) => now + CiaPeriod - Time % CiaPeriod;
    private bool IrqLine => (_ciaFlags & _ciaMask & 0x1F) != 0 || (Vic[0x19] & Vic[0x1A] & 15) != 0;

    private int _rasterSeen = -1;

    private bool RasterIrqDue(int cycle)
    {
        if ((Vic[0x1A] & 1) == 0) return false;
        int line = cycle / CyclesPerLine % Lines;
        int want = Vic[0x12] | (Vic[0x11] & 0x80) << 1;
        if (line == want && _rasterSeen != line) { _rasterSeen = line; return true; }
        if (line != want) _rasterSeen = -1;
        return false;
    }

    // The operating system's routines that machine code calls most, done here: the CPU returns from
    // them as from a JSR. False when the CPU is not at one
    private bool Trap()
    {
        int pc = Cpu.PC;
        if (pc < 0xA000) return false;
        if (pc >= 0xE000 && !KernalVisible) return false;
        if (pc is >= 0xA000 and < 0xC000 && (Port & 3) != 3) return false;
        switch (pc)
        {
            case 0xFFD2: case 0xF1CA: Out(Cpu.A); break;                                   // CHROUT
            case 0xFFE4: case 0xF13E: Cpu.A = (byte)NextKey(); Cpu.P &= unchecked((byte)~Mos6502.C); break;  // GETIN
            case 0xFFCF: Cpu.A = (byte)NextKey(); if (Cpu.A == 0) Cpu.A = 13; break;        // CHRIN
            case 0xFFF0:                                                                    // PLOT
                if ((Cpu.P & Mos6502.C) != 0) { Cpu.X = (byte)Row; Cpu.Y = (byte)Column; }
                else { Row = Math.Min((int)Cpu.X, 24); Column = Math.Min((int)Cpu.Y, 39); }
                break;
            case 0xE544: ClearScreen(); break;
            case 0xE566: Row = 0; Column = 0; break;
            case 0xFF81: ClearScreen(); break;                                              // CINT
            case 0xAB1E:                                                                    // STROUT: the text at A/Y
            {
                int a = Cpu.A | Cpu.Y << 8;
                for (int i = 0; i < 256 && Ram[(a + i) & 0xFFFF] != 0; i++) Out(Ram[(a + i) & 0xFFFF]);
                break;
            }
            case 0xBDCD: Print(Format(Cpu.X | Cpu.A << 8).TrimStart()); break;                // LINPRT: A/X as a number
            case 0xE5B4: Cpu.A = (byte)NextKey(); break;
            case 0xFFE1: Cpu.P &= unchecked((byte)~Mos6502.Z); break;                         // STOP: not pressed
            case 0xFF9F: case 0xEA87: break;                                                // SCNKEY: the frame does it
            default:
                if (pc < 0xC000 && FloatTrap(pc)) break;
                if (pc >= 0xE000 && _kernal[pc - 0xE000] != 0x60) return false;
                if (pc < 0xE000) return false;
                // Any other routine of the stand-in only returns
                break;
        }
        Cpu.PC = (ushort)(Cpu.Pull16() + 1);
        Cpu.Cycles += 20;
        return true;
    }

    // ── What machine code leaves running: its interrupts on the audio thread ──
    private bool _background;
    private double _bgCycles;
    private long _bgNextCia;

    private void CheckBackground()
    {
        int irq = Ram[0x0314] | Ram[0x0315] << 8;
        bool own = irq != 0xEA31 || (Vic[0x1A] & 1) != 0;
        if (own && !_background)
        {
            _background = true;
            _bgChecked = Cpu.Cycles;
            Cpu.PC = Idle;
            Cpu.P = Mos6502.U;
            var s = SoundChip();
            s.Background = this;
        }
        else if (!own && _background)
        {
            _background = false;
            if (Sound != null) Sound.Background = null;
        }
        if (_background) { Cpu.PC = Idle; Cpu.P &= unchecked((byte)~Mos6502.I); }
    }

    public bool Enter()
    {
        if (_inSys || !_background) return false;
        if (!Monitor.TryEnter(Lock)) return false;
        _audioThread = Thread.CurrentThread.ManagedThreadId;
        return true;
    }

    public void Exit()
    {
        _audioThread = -1;
        Monitor.Exit(Lock);
    }

    // One sample's time of the 6510 in the background: it waits at Idle until an interrupt
    public void RunSample()
    {
        _bgCycles += C64Sound.Clock / (Sound?.SampleRate ?? 44100);
        int guard = 0;
        while (_bgCycles > 0 && guard++ < 20000)
        {
            if (Cpu.PC == Idle && !IrqLine)
            {
                // Waiting: on to the next interrupt
                long now = Cpu.Cycles;
                if (_bgNextCia <= now) _bgNextCia = now + CiaPeriod;
                long next = TimerRuns && (_ciaMask & 1) != 0 ? _bgNextCia : long.MaxValue;
                long rasterAt = (Vic[0x1A] & 1) != 0 ? NextRaster(now) : long.MaxValue;
                long soon = Math.Min(next, rasterAt);
                long step = Math.Min((long)Math.Ceiling(_bgCycles), Math.Max(1, soon - now));
                Cpu.Cycles += step;
                _bgCycles -= step;
            }
            else
            {
                if (Trap()) continue;
                long before = Cpu.Cycles;
                Cpu.Step();
                _bgCycles -= Cpu.Cycles - before;
                if (Cpu.Jammed) { _background = false; if (Sound != null) Sound.Background = null; return; }
            }
            if (TimerRuns && Cpu.Cycles >= _bgNextCia) { _ciaFlags |= 1; _bgNextCia += CiaPeriod; }
            // The raster interrupt: the start of the line in $D012 was passed since the last look
            if ((Vic[0x1A] & 1) != 0 && NextRaster(_bgChecked) <= Cpu.Cycles) Vic[0x19] |= 1;
            _bgChecked = Cpu.Cycles;
            if (IrqLine) Cpu.Irq();
        }
        lock (_logLock) TickBackground();
    }

    // The cycle up to which the background has looked for the raster line
    private long _bgChecked;

    // The cycle at which the line in $D012 next starts, after `now`
    private long NextRaster(long now)
    {
        int want = Vic[0x12] | (Vic[0x11] & 0x80) << 1;
        long frameStart = now - now % FrameCycles;
        long at = frameStart + want * CyclesPerLine;
        if (at <= now) at += FrameCycles;
        return at;
    }
}

// The C64's character ROM (two sets of 256 characters, 8 x 8), read from the C64 Pro Mono font in
// fonts/, which has the C64's characters at U+E000 + PETSCII (capitals and graphics) and U+E100 +
// PETSCII (small and capital letters). Characters 128 – 255 of each set are 0 – 127 reversed
public static class C64Font
{
    private static byte[]? _rom;
    public static byte[] Rom => _rom ??= Build();

    // The PETSCII character that a screen code (0 – 127) shows
    private static int PetsciiOf(int sc) => sc switch { < 32 => sc + 64, < 64 => sc, < 96 => sc + 128, _ => sc + 64 };

    private static byte[] Build()
    {
        var rom = new byte[4096];
        try
        {
            using var tf = SKTypeface.FromFile(ResourceLoader.GetPath("fonts/C64_Pro_Mono-STYLE.ttf"));
            using var font = new SKFont(tf, 80) { Edging = SKFontEdging.Alias, Hinting = SKFontHinting.None };
            font.GetFontMetrics(out var m);
            using var bmp = new SKBitmap(100, 100, SKColorType.Gray8, SKAlphaType.Opaque);
            using var canvas = new SKCanvas(bmp);
            using var paint = new SKPaint { Color = SKColors.White, IsAntialias = false };
            float baseline = -m.Ascent;
            for (int set = 0; set < 2; set++)
                for (int sc = 0; sc < 128; sc++)
                {
                    canvas.Clear(SKColors.Black);
                    canvas.DrawText(((char)(0xE000 + set * 0x100 + PetsciiOf(sc))).ToString(), 0, baseline, font, paint);
                    for (int r = 0; r < 8; r++)
                    {
                        byte bits = 0;
                        for (int k = 0; k < 8; k++)
                            if (bmp.GetPixel(k * 10 + 5, r * 10 + 5).Red > 127) bits |= (byte)(0x80 >> k);
                        rom[set * 2048 + sc * 8 + r] = bits;
                        rom[set * 2048 + (sc + 128) * 8 + r] = (byte)~bits;
                    }
                }
        }
        catch (Exception)
        {
            for (int c = 0; c < 512; c++)
                for (int r = 0; r < 8; r++) rom[c * 8 + r] = (c & 127) == 32 ? (byte)0 : r is 0 or 7 ? (byte)0x7E : (byte)0x42;
        }
        return rom;
    }
}
