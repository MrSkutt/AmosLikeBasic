using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AmosLikeBasic;

// C64 mode's files: OPEN, CLOSE, PRINT#, INPUT#, GET#, CMD, LOAD, SAVE and VERIFY, as the C64's
// KERNAL and its devices do them. The disk drive (8 – 11) and the datasette (1) are a folder, the
// project's: a file "HISCORE" of type SEQ is HISCORE.seq in it, a program GAME.prg, as the files of a
// .D64 disk are copied out when it is imported. The screen (3), the keyboard (0) and the printer (4, 5,
// whose lines go to the log) work too. The drive's command channel (15) takes the commands the 1541
// knows (S scratch, R rename, C copy, I, V, UJ, and P for REL files) and tells its status ("00, OK,00,00").
// Direct access ("#", U1, U2, B-P, B-A, B-F, M-R, M-W) works on a disk image made from the folder's
// files as a 1541 would write them; the blocks a program writes or allocates itself are kept in the
// folder (.c64blocks) and the files are put around them.
public sealed class C64Files
{
    public sealed class Channel
    {
        public int Device, Secondary;
        public string Name = "";
        public byte[] Data = Array.Empty<byte>();   // what is read
        public int Pos;
        public List<byte>? Written;                  // what is written, put in the file when it is closed
        public string? Path;
        public bool Command;
        public int Column;                           // for the commas of PRINT#
        public List<byte> CommandLine = new();
        // "#": one of the drive's buffers, read and written at its pointer
        public int Buffer = -1, BufPtr, BufEnd = 256;
        // A REL file: its records, the one at the pointer, and where in it
        public bool Rel;
        public int RecLen, Record, RecPos;
        public List<byte>? Records;
        public bool Changed;
    }

    private readonly C64Machine _c64;
    private readonly Dictionary<int, Channel> _open = new();
    private string _status = "73,CBM DOS V2.6 1541,00,00";

    // ST: 64 when the last byte of a file has been read, 2 when nothing more came (read timeout), 128
    // when the device is not there
    public int Status;

    // CMD n: PRINT writes to file n until PRINT#n or CLOSE n
    public int Cmd = -1;

    // The printer's lines, and the folder the drive is
    public Action<string>? Printer;
    public Func<string?> Folder = () => ResourceLoader.ProjectFolder;
    private readonly StringBuilder _printerLine = new();

    private static readonly string[] Extensions = [".prg", ".seq", ".usr", ".rel"];

    // The drive's 2 KB of memory; its buffers 0 – 4 are at $0300 – $07FF
    public readonly byte[] DriveRam = new byte[2048];
    private byte[]? _reply;                      // what M-R gives on the command channel
    private int _replyPos;
    public const string BlocksFile = ".c64blocks";

    public C64Files(C64Machine c64) => _c64 = c64;

    private static Exception Error(string what) => new($"?{what}  ERROR");

    private static bool IsDrive(int device) => device is >= 8 and <= 11;

    public void Open(int lf, int device, int secondary, string name)
    {
        if (lf < 1 || lf > 255) throw Error("ILLEGAL QUANTITY");
        if (_open.ContainsKey(lf)) throw Error("FILE OPEN");
        if (_open.Count >= 10) throw Error("TOO MANY FILES");
        if (device is 2 or 6 or 7 or > 11 or < 0) throw Error("DEVICE NOT PRESENT");
        var ch = new Channel { Device = device, Secondary = secondary, Name = name };
        Status = 0;
        if (IsDrive(device) && secondary != 15 && name.StartsWith('#'))
        {
            OpenBuffer(ch, name);
            _open[lf] = ch;
            return;
        }
        if (IsDrive(device) && secondary == 15)
        {
            ch.Command = true;
            _open[lf] = ch;
            if (name.Length > 0) DiskCommand(Bytes(name));
            return;
        }
        if (IsDrive(device) || device == 1) OpenFile(ch, device == 1);
        _open[lf] = ch;
    }

    // A file on the disk (or the tape): "@0:NAME,S,W" – @ writes over it, the type is P, S, U or L,
    // R reads, W writes and A adds to the end
    private void OpenFile(Channel ch, bool tape)
    {
        var spec = ParseName(ch.Name);
        if (!tape && ch.Secondary is >= 2 and <= 14 && (spec.Type == 'L' || (spec.Type == null && spec.Mode == null && Find(spec.Name, 'L', false) != null)))
        {
            OpenRel(ch, spec);
            return;
        }
        bool write = spec.Mode is 'W' or 'A' || (tape ? ch.Secondary is 1 or 2 : ch.Secondary == 1);
        char type = spec.Type ?? (ch.Secondary is 0 or 1 || tape ? 'P' : 'S');
        if (tape && spec.Type == null) type = 'S';
        if (!write)
        {
            if (spec.Name == "$")
            {
                ch.Data = DirectoryBytes(ch.Secondary == 0 ? 0x0401 : -1);
                SetStatus("00, OK,00,00");
                return;
            }
            var path = Find(spec.Name, spec.Type, tape, programsFirst: ch.Secondary == 0);
            if (path == null) { SetStatus("62,FILE NOT FOUND,00,00"); Status = 66; ch.Data = Array.Empty<byte>(); return; }
            ch.Path = path;
            ch.Data = File.ReadAllBytes(path);
            SetStatus("00, OK,00,00");
            return;
        }
        if (spec.Name.Length == 0 || spec.Name.IndexOfAny(['*', '?']) >= 0)
        {
            SetStatus(spec.Name.Length == 0 ? "34,SYNTAX ERROR,00,00" : "33,SYNTAX ERROR,00,00");
            return;
        }
        var existing = Find(spec.Name, null, tape);
        if (spec.Mode == 'A')
        {
            if (existing == null) { SetStatus("62,FILE NOT FOUND,00,00"); return; }
            ch.Path = existing;
            ch.Written = File.ReadAllBytes(existing).ToList();
            SetStatus("00, OK,00,00");
            return;
        }
        if (existing != null && !spec.Replace && !tape) { SetStatus("63,FILE EXISTS,00,00"); return; }
        var folder = Folder() ?? throw Error("DEVICE NOT PRESENT");
        if (existing != null) File.Delete(existing);
        ch.Path = System.IO.Path.Combine(folder, SafeName(spec.Name) + "." + TypeName(type).ToLowerInvariant());
        ch.Written = new List<byte>();
        SetStatus("00, OK,00,00");
    }

    public void Close(int lf)
    {
        _image = null;
        if (Cmd == lf) Cmd = -1;
        if (!_open.Remove(lf, out var ch)) return;
        if (ch.Command)
        {
            if (ch.CommandLine.Count > 0) { DiskCommand(ch.CommandLine.ToArray()); ch.CommandLine.Clear(); }
            return;
        }
        if (ch.Rel) { SaveRel(ch); return; }
        if (ch.Device is 4 or 5 && _printerLine.Length > 0) { Printer?.Invoke(_printerLine.ToString()); _printerLine.Clear(); }
        if (ch.Written != null && ch.Path != null)
        {
            try { File.WriteAllBytes(ch.Path, ch.Written.ToArray()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SetStatus("26,WRITE PROTECT ON,00,00");
                throw new Exception($"?DEVICE NOT PRESENT  ERROR ({ex.Message})");
            }
        }
    }

    // When the program stops: what was written is kept, as if the files were closed
    public void CloseAll()
    {
        foreach (var lf in _open.Keys.ToList())
            try { Close(lf); } catch (Exception) { /* the program has ended */ }
        Cmd = -1;
    }

    private Channel Get(int lf) => _open.TryGetValue(lf, out var ch) ? ch : throw Error("FILE NOT OPEN");

    public bool IsOpen(int lf) => _open.ContainsKey(lf);

    // PRINT#: bytes to a file, the screen, the printer or the drive's commands
    public void Write(int lf, IEnumerable<byte> bytes)
    {
        var ch = Get(lf);
        Status = 0;
        if (ch.Buffer >= 0)
        {
            foreach (var b in bytes) { DriveRam[0x300 + ch.Buffer * 256 + ch.BufPtr] = b; ch.BufPtr = (ch.BufPtr + 1) & 255; }
            return;
        }
        if (ch.Rel) { WriteRecord(ch, bytes.ToList()); return; }
        if (ch.Command)
        {
            // The drive does a command when the PRINT# ends; a RETURN at its end is not part of it
            ch.CommandLine.AddRange(bytes);
            if (ch.CommandLine.Count > 0 && ch.CommandLine[^1] == 13) ch.CommandLine.RemoveAt(ch.CommandLine.Count - 1);
            var line = ch.CommandLine.ToArray();
            ch.CommandLine.Clear();
            DiskCommand(line);
            return;
        }
        if (ch.Device == 0 || (ch.Written == null && ch.Device is 1 or >= 8))
        {
            if (ch.Device == 0 || ch.Path != null || ch.Data.Length > 0 || ch.Name == "$") throw Error("NOT OUTPUT FILE");
            // A file that could not be opened for writing (see the status): nothing is kept
            return;
        }
        foreach (var b in bytes)
        {
            switch (ch.Device)
            {
                case 3: _c64.Out(b); break;
                case 4: case 5:
                    if (b == 13) { Printer?.Invoke(_printerLine.ToString()); _printerLine.Clear(); }
                    else _printerLine.Append(Petscii.ToAscii([b]));
                    break;
                default: ch.Written!.Add(b); break;
            }
            ch.Column = b == 13 ? 0 : ch.Column + 1;
        }
    }

    public int Column(int lf) => Get(lf).Column;

    // GET#: the next byte, or -1 when there are no more (ST 64 comes with the last one)
    public int Read(int lf)
    {
        var ch = Get(lf);
        Status = 0;
        if (ch.Device is 4 or 5 || (ch.Device == 1 && ch.Written != null)) throw Error("NOT INPUT FILE");
        if (ch.Written != null) { Status = 66; return -1; }
        if (ch.Device == 0) { int k = _c64.NextKey(); return k; }
        if (ch.Device == 3) return 13;
        if (ch.Buffer >= 0)
        {
            int v = DriveRam[0x300 + ch.Buffer * 256 + ch.BufPtr];
            ch.BufPtr = (ch.BufPtr + 1) & 255;
            if (ch.BufPtr == 0 || ch.BufPtr >= ch.BufEnd) Status = 64;
            return v;
        }
        if (ch.Rel) return ReadRecord(ch);
        if (ch.Command && _reply != null)
        {
            int v = _reply[_replyPos++];
            if (_replyPos >= _reply.Length) { _reply = null; Status = 64; }
            return v;
        }
        if (ch.Command)
        {
            if (ch.Data.Length == 0 || ch.Pos >= ch.Data.Length)
            {
                ch.Data = Encoding.Latin1.GetBytes(_status + "\r");
                ch.Pos = 0;
                SetStatus("00, OK,00,00");
            }
        }
        if (ch.Pos >= ch.Data.Length) { Status = 66; return -1; }
        int b2 = ch.Data[ch.Pos++];
        if (ch.Pos >= ch.Data.Length) Status = ch.Command ? 0 : 64;
        if (ch.Command && ch.Pos >= ch.Data.Length) ch.Data = Array.Empty<byte>();
        return b2;
    }

    // INPUT#: the things of a line, split at commas (not those in quotes) and ending at RETURN
    public List<string> ReadFields(int lf, int count)
    {
        var fields = new List<string>();
        var sb = new StringBuilder();
        bool q = false, any = false;
        while (true)
        {
            int b = Read(lf);
            if (b < 0) break;
            any = true;
            if (b == 10 && sb.Length == 0 && !q) continue;   // the LF of a PC's line ends
            if (b == '"') { q = !q; continue; }
            if ((b == ',' || b == ':') && !q) { fields.Add(sb.ToString().TrimStart(' ')); sb.Clear(); continue; }
            if ((b == 13 || b == 10) && !q)
            {
                fields.Add(sb.ToString().TrimStart(' '));
                sb.Clear();
                if (fields.Count >= count) return fields;
                continue;
            }
            sb.Append(C64Machine.FromPetscii(b));
            if (Status != 0) break;
        }
        if (sb.Length > 0 || (any && fields.Count < count)) fields.Add(sb.ToString().TrimStart(' '));
        return fields;
    }

    // ----- The drive's commands (OPEN 15,8,15,"S0:NAME", PRINT#15,"R0:NEW=OLD") -----

    private void DiskCommand(byte[] raw)
    {
        if (raw.Length == 0) return;
        _image = null;
        // P and M- carry bytes, not text
        if (raw[0] == 'P') { Position(raw); return; }
        if (raw.Length >= 3 && raw[0] == 'M' && raw[1] == '-') { MemoryCommand(raw); return; }
        var t = Text(raw).Trim();
        if (t.Length == 0) return;
        char c = char.ToUpperInvariant(t[0]);
        if (c == 'B' && t.Length >= 3 && t[1] == '-') { BlockCommand(char.ToUpperInvariant(t[2]), Numbers(t[3..])); return; }
        if (c == 'U' && t.Length >= 2 && char.ToUpperInvariant(t[1]) is '1' or 'A' or '2' or 'B')
        {
            BlockCommand(char.ToUpperInvariant(t[1]) is '1' or 'A' ? '1' : '2', Numbers(t[2..]));
            return;
        }
        string arg = t.Contains(':') ? t[(t.IndexOf(':') + 1)..] : "";
        try
        {
            switch (c)
            {
                case 'S':
                {
                    int n = 0;
                    foreach (var name in arg.Split(','))
                        foreach (var path in FindAll(name.Trim(), tape: false))
                        {
                            File.Delete(path);
                            n++;
                        }
                    SetStatus($"01, FILES SCRATCHED,{n:00},00");
                    return;
                }
                case 'R':
                {
                    var (to, from) = Split(arg);
                    var old = Find(from, null, false);
                    if (old == null) { SetStatus("62,FILE NOT FOUND,00,00"); return; }
                    if (Find(to, null, false) != null) { SetStatus("63,FILE EXISTS,00,00"); return; }
                    File.Move(old, System.IO.Path.Combine(System.IO.Path.GetDirectoryName(old)!, SafeName(to) + System.IO.Path.GetExtension(old)));
                    SetStatus("00, OK,00,00");
                    return;
                }
                case 'C':
                {
                    var (to, from) = Split(arg);
                    var sources = from.Split(',').Select(f => Find(f.Trim(), null, false)).ToList();
                    if (sources.Any(s => s == null)) { SetStatus("62,FILE NOT FOUND,00,00"); return; }
                    if (Find(to, null, false) != null) { SetStatus("63,FILE EXISTS,00,00"); return; }
                    var bytes = sources.SelectMany(s => File.ReadAllBytes(s!)).ToArray();
                    File.WriteAllBytes(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(sources[0])!,
                        SafeName(to) + System.IO.Path.GetExtension(sources[0])), bytes);
                    SetStatus("00, OK,00,00");
                    return;
                }
                case 'U':
                    SetStatus(t.Length > 1 && char.ToUpperInvariant(t[1]) is 'J' or ':' or 'I' ? "73,CBM DOS V2.6 1541,00,00" : "00, OK,00,00");
                    return;
                // I(nitialize), V(alidate) and N(ew) leave the folder as it is: a new disk is not made by
                // emptying the project's folder
                case 'I': case 'V': case 'N':
                    SetStatus("00, OK,00,00");
                    return;
                default:
                    SetStatus("31,SYNTAX ERROR,00,00");
                    return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus("26,WRITE PROTECT ON,00,00");
        }
    }

    // The numbers of a command such as "U1:2 0 18 0" or "B-P 2,1": spaces, commas and cursor moves between them
    private static List<int> Numbers(string text) =>
        Regex.Matches(text, @"\d+").Select(m => int.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();

    // A string of the program as the bytes the C64 sends
    private static byte[] Bytes(string s) => s.Select(ch => (byte)(C64Machine.ToPetscii(ch) & 0xFF)).ToArray();

    private static string Ts(int t, int s) => $"{t:00},{s:00}";

    // ----- Direct access: the drive's buffers and the blocks of the disk -----

    // OPEN 2,8,2,"#" (or "#1"): a buffer of the drive's, 256 bytes
    private void OpenBuffer(Channel ch, string name)
    {
        var used = _open.Values.Where(o => o.Buffer >= 0).Select(o => o.Buffer).ToHashSet();
        int want = name.Length > 1 && char.IsDigit(name[1]) ? name[1] - '0' : -1;
        int buffer = want >= 0
            ? (want <= 4 && !used.Contains(want) ? want : -1)
            : new[] { 3, 2, 1, 0, 4 }.FirstOrDefault(b => !used.Contains(b), -1);
        if (buffer < 0) { SetStatus("70,NO CHANNEL,00,00"); return; }
        ch.Buffer = buffer;
        SetStatus("00, OK,00,00");
    }

    private Channel? BufferChannel(int secondary)
    {
        var ch = _open.Values.FirstOrDefault(o => o.Buffer >= 0 && o.Secondary == secondary);
        if (ch == null) SetStatus("70,NO CHANNEL,00,00");
        return ch;
    }

    // U1 / B-R read a block into a channel's buffer, U2 / B-W write it; B-P sets the buffer's
    // pointer; B-A and B-F allocate and free a block in the BAM
    private void BlockCommand(char op, List<int> n)
    {
        int Arg(int i) => i < n.Count ? n[i] : 0;
        switch (op)
        {
            case 'P':
            {
                var ch = BufferChannel(Arg(0));
                if (ch == null) return;
                ch.BufPtr = Arg(1) & 255;
                SetStatus("00, OK,00,00");
                return;
            }
            case 'R': case '1': case 'W': case '2':
            {
                var ch = BufferChannel(Arg(0));
                if (ch == null) return;
                int t = Arg(2), sec = Arg(3);
                int o = D64Disk.Offset(t, sec);
                if (o < 0 || t > D64Disk.Tracks) { SetStatus("66,ILLEGAL TRACK OR SECTOR," + Ts(t, sec)); return; }
                var buf = DriveRam.AsSpan(0x300 + ch.Buffer * 256, 256);
                if (op is 'R' or '1')
                {
                    Image().AsSpan(o, 256).CopyTo(buf);
                    // B-R reads as many bytes as its first says, from the second
                    if (op == 'R') { ch.BufPtr = 1; ch.BufEnd = buf[0] == 0 ? 256 : buf[0] + 1; }
                    else { ch.BufPtr = 0; ch.BufEnd = 256; }
                }
                else
                {
                    if (op == 'W') buf[0] = (byte)Math.Max(0, ch.BufPtr - 1);
                    var blocks = LoadBlocks();
                    blocks[o / 256] = buf.ToArray();
                    SaveBlocks(blocks);
                    _image = null;
                    if (op == 'W') ch.BufPtr = 1;
                }
                SetStatus("00, OK,00,00");
                return;
            }
            case 'A': case 'F':
            {
                int t = Arg(1), sec = Arg(2);
                int o = D64Disk.Offset(t, sec);
                if (o < 0 || t > D64Disk.Tracks) { SetStatus("66,ILLEGAL TRACK OR SECTOR," + Ts(t, sec)); return; }
                var blocks = LoadBlocks();
                int b = o / 256;
                if (op == 'F')
                {
                    blocks.Remove(b);
                    SaveBlocks(blocks);
                    _image = null;
                    SetStatus("00, OK,00,00");
                    return;
                }
                if (blocks.ContainsKey(b) || !Free(t, sec))
                {
                    // In use: the drive tells the next block that is free
                    var next = NextFree(t, sec);
                    SetStatus(next == null ? "72,DISK FULL,00,00" : "65,NO BLOCK," + Ts(next.Value.T, next.Value.S));
                    return;
                }
                blocks[b] = Image().AsSpan(o, 256).ToArray();
                SaveBlocks(blocks);
                _image = null;
                SetStatus("00, OK,00,00");
                return;
            }
            case 'E':
                SetStatus("00, OK,00,00");   // code run in the drive's 6502: not done
                return;
            default:
                SetStatus("31,SYNTAX ERROR,00,00");
                return;
        }
    }

    private bool Free(int t, int sec)
    {
        var d = Image();
        int bam = D64Disk.Offset(18, 0) + 4 * t;
        return (d[bam + 1 + sec / 8] & (1 << (sec % 8))) != 0;
    }

    private (int T, int S)? NextFree(int t, int sec)
    {
        for (int tt = t; tt <= D64Disk.Tracks; tt++)
            for (int ss = tt == t ? sec + 1 : 0; ss < D64Disk.Sectors(tt); ss++)
                if (tt != 18 && Free(tt, ss)) return (tt, ss);
        for (int tt = 1; tt < t; tt++)
            for (int ss = 0; ss < D64Disk.Sectors(tt); ss++)
                if (tt != 18 && Free(tt, ss)) return (tt, ss);
        return null;
    }

    // M-R and M-W read and write the drive's memory: "M-R" CHR$(lo) CHR$(hi) CHR$(count); M-E runs
    // code there, which is not done
    private void MemoryCommand(byte[] raw)
    {
        char op = (char)raw[2];
        int address = (raw.Length > 3 ? raw[3] : 0) | (raw.Length > 4 ? raw[4] : 0) << 8;
        switch (op)
        {
            case 'R':
            {
                int count = raw.Length > 5 && raw[5] > 0 ? raw[5] : 1;
                _reply = Enumerable.Range(0, count).Select(i => DriveByte(address + i)).ToArray();
                _replyPos = 0;
                return;
            }
            case 'W':
            {
                int count = raw.Length > 5 ? raw[5] : 0;
                for (int i = 0; i < count && 6 + i < raw.Length; i++)
                    if (((address + i) & 0xFFFF) < DriveRam.Length) DriveRam[(address + i) & 0xFFFF] = raw[6 + i];
                SetStatus("00, OK,00,00");
                return;
            }
            default:
                SetStatus("00, OK,00,00");
                return;
        }
    }

    // A byte of the drive's memory; its ROM is not there, but it tells it is a 1541
    private byte DriveByte(int a)
    {
        a &= 0xFFFF;
        if (a < DriveRam.Length) return DriveRam[a];
        if (a is >= 0xE5C5 and < 0xE5C5 + 18) return (byte)"CBM DOS V2.6 1541"[a - 0xE5C5 < 17 ? a - 0xE5C5 : 16];
        return 0;
    }

    // The disk as an image, made from the folder's files; the blocks the program wrote are on it
    private byte[]? _image;
    private DateTime _imageMade;

    private byte[] Image()
    {
        var folder = Folder();
        if (_image != null && (folder == null || Directory.GetLastWriteTimeUtc(folder) <= _imageMade)) return _image;
        var blocks = LoadBlocks();
        var lengths = RecordLengths();
        var files = FindAll("*", false).Select(f => new D64Disk.Entry(
            System.IO.Path.GetFileNameWithoutExtension(f).ToUpperInvariant(),
            System.IO.Path.GetExtension(f).TrimStart('.').ToUpperInvariant(),
            File.ReadAllBytes(f),
            lengths.TryGetValue(System.IO.Path.GetFileNameWithoutExtension(f), out var l) ? l : 0)).ToList();
        var d = D64Disk.Build(DiskName(), files, blocks.Keys.ToHashSet());
        foreach (var (b, bytes) in blocks) bytes.CopyTo(d, b * 256);
        _imageMade = DateTime.UtcNow;
        return _image = d;
    }

    private Dictionary<int, byte[]> LoadBlocks()
    {
        var map = new Dictionary<int, byte[]>();
        var folder = Folder();
        var path = folder == null ? null : System.IO.Path.Combine(folder, BlocksFile);
        if (path == null || !File.Exists(path)) return map;
        var all = File.ReadAllBytes(path);
        for (int i = 0; i + 258 <= all.Length; i += 258)
        {
            int o = D64Disk.Offset(all[i], all[i + 1]);
            if (o >= 0) map[o / 256] = all.AsSpan(i + 2, 256).ToArray();
        }
        return map;
    }

    private void SaveBlocks(Dictionary<int, byte[]> blocks)
    {
        var folder = Folder() ?? throw Error("DEVICE NOT PRESENT");
        var path = System.IO.Path.Combine(folder, BlocksFile);
        if (blocks.Count == 0) { if (File.Exists(path)) File.Delete(path); return; }
        var o = new List<byte>();
        foreach (var (b, bytes) in blocks.OrderBy(k => k.Key))
        {
            var (t, sec) = TrackSector(b);
            o.Add((byte)t); o.Add((byte)sec); o.AddRange(bytes);
        }
        File.WriteAllBytes(path, o.ToArray());
    }

    private static (int T, int S) TrackSector(int block)
    {
        for (int t = 1; t <= D64Disk.Tracks; t++)
        {
            if (block < D64Disk.Sectors(t)) return (t, block);
            block -= D64Disk.Sectors(t);
        }
        return (0, 0);
    }

    // ----- REL files: records of a length, reached with P on the command channel -----

    private Dictionary<string, int> RecordLengths()
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var folder = Folder();
        var path = folder == null ? null : System.IO.Path.Combine(folder, D64Disk.RecordsFile);
        if (path == null || !File.Exists(path)) return map;
        foreach (var line in File.ReadAllLines(path))
        {
            int eq = line.LastIndexOf('=');
            if (eq > 0 && int.TryParse(line[(eq + 1)..], out var n)) map[line[..eq]] = n;
        }
        return map;
    }

    private void SetRecordLength(string name, int length)
    {
        var folder = Folder() ?? throw Error("DEVICE NOT PRESENT");
        var map = RecordLengths();
        map[name] = length;
        File.WriteAllLines(System.IO.Path.Combine(folder, D64Disk.RecordsFile), map.OrderBy(k => k.Key).Select(k => k.Key + "=" + k.Value));
    }

    // OPEN 2,8,2,"NAME,L,"+CHR$(64) makes a REL file of 64-byte records, or opens it; without the
    // length an existing one opens
    private void OpenRel(Channel ch, Spec spec)
    {
        var raw = Bytes(ch.Name);
        int len = 0;
        for (int i = 0; i + 2 < raw.Length; i++)
            if (raw[i] == ',' && raw[i + 1] == 'L' && raw[i + 2] == ',') { len = i + 3 < raw.Length ? raw[i + 3] : 0; break; }
        var existing = Find(spec.Name, 'L', false);
        var safe = SafeName(spec.Name);
        if (existing != null)
        {
            safe = System.IO.Path.GetFileNameWithoutExtension(existing);
            int have = RecordLengths().TryGetValue(safe, out var l) ? l : 0;
            if (have == 0) have = len;
            if (len != 0 && have != len) { SetStatus("50,RECORD NOT PRESENT,00,00"); ch.Rel = true; ch.RecLen = have; ch.Records = new(); return; }
            ch.RecLen = have;
            ch.Path = existing;
            ch.Records = File.ReadAllBytes(existing).ToList();
        }
        else
        {
            if (len is < 1 or > 254) { SetStatus(len == 0 ? "62,FILE NOT FOUND,00,00" : "51,OVERFLOW IN RECORD,00,00"); Status = 66; return; }
            var folder = Folder() ?? throw Error("DEVICE NOT PRESENT");
            ch.RecLen = len;
            ch.Path = System.IO.Path.Combine(folder, safe + ".rel");
            ch.Records = new List<byte>();
            ch.Changed = true;
        }
        if (ch.RecLen < 1) ch.RecLen = 254;
        ch.Rel = true;
        ch.Record = 0;
        ch.RecPos = 0;
        SetStatus("00, OK,00,00");
    }

    private int RecordCount(Channel ch) => ch.Records!.Count / ch.RecLen;

    // A record that has not been written: 255 and then zeros
    private static IEnumerable<byte> EmptyRecord(int len) => new byte[] { 255 }.Concat(new byte[len - 1]);

    // "P" CHR$(channel) CHR$(record lo) CHR$(record hi) CHR$(position): the record to read or write next
    private void Position(byte[] raw)
    {
        int sa = (raw.Length > 1 ? raw[1] : 0) & 0x0F;
        int record = (raw.Length > 2 ? raw[2] : 1) | (raw.Length > 3 ? raw[3] : 0) << 8;
        int pos = raw.Length > 4 ? raw[4] : 1;
        var ch = _open.Values.FirstOrDefault(o => o.Rel && o.Secondary == sa);
        if (ch == null) { SetStatus("70,NO CHANNEL,00,00"); return; }
        ch.Record = Math.Max(1, record) - 1;
        ch.RecPos = Math.Max(1, pos) - 1;
        if (ch.RecPos >= ch.RecLen) { SetStatus("51,OVERFLOW IN RECORD,00,00"); ch.RecPos = 0; return; }
        SetStatus(ch.Record >= RecordCount(ch) ? "50,RECORD NOT PRESENT,00,00" : "00, OK,00,00");
    }

    // PRINT# to a REL file: the bytes go in the record from the pointer, the rest of it is zeros, and
    // the pointer goes on to the next record. A record that is not there yet is made, with the ones before it
    private void WriteRecord(Channel ch, List<byte> bytes)
    {
        var rec = ch.Records!;
        while (RecordCount(ch) <= ch.Record) rec.AddRange(EmptyRecord(ch.RecLen));
        int at = ch.Record * ch.RecLen;
        int room = ch.RecLen - ch.RecPos;
        bool over = bytes.Count > room;
        for (int i = ch.RecPos; i < ch.RecLen; i++)
        {
            int k = i - ch.RecPos;
            rec[at + i] = k < bytes.Count ? bytes[k] : (byte)0;
        }
        ch.Changed = true;
        ch.Record++;
        ch.RecPos = 0;
        SetStatus(over ? "51,OVERFLOW IN RECORD,00,00" : "00, OK,00,00");
    }

    // GET# and INPUT# from a REL file: the record from the pointer to its last byte that is not 0;
    // ST is 64 at that byte, and the next read is from the next record
    private int ReadRecord(Channel ch)
    {
        if (ch.Record >= RecordCount(ch)) { SetStatus("50,RECORD NOT PRESENT,00,00"); Status = 66; return -1; }
        int at = ch.Record * ch.RecLen;
        int last = ch.RecLen - 1;
        while (last > 0 && ch.Records![at + last] == 0) last--;
        int v = ch.Records![at + ch.RecPos];
        if (ch.RecPos >= last)
        {
            Status = 64;
            ch.Record++;
            ch.RecPos = 0;
        }
        else ch.RecPos++;
        return v;
    }

    private void SaveRel(Channel ch)
    {
        if (!ch.Changed || ch.Path == null || ch.Records == null) return;
        try
        {
            File.WriteAllBytes(ch.Path, ch.Records.ToArray());
            SetRecordLength(System.IO.Path.GetFileNameWithoutExtension(ch.Path), ch.RecLen);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus("26,WRITE PROTECT ON,00,00");
            throw new Exception($"?DEVICE NOT PRESENT  ERROR ({ex.Message})");
        }
        _image = null;
    }

    private static (string To, string From) Split(string arg)
    {
        int eq = arg.IndexOf('=');
        if (eq < 0) return (arg.Trim(), "");
        var from = arg[(eq + 1)..].Trim();
        // "0:OLD" after the = has its drive too
        from = Regex.Replace(from, @"(^|,)\s*\d?:", "$1");
        return (arg[..eq].Trim(), from);
    }

    private void SetStatus(string s) => _status = s;

    // ----- LOAD, SAVE and VERIFY -----

    // The file's bytes with its address in front, or null when it is not there
    public byte[]? Load(string name, int device)
    {
        Status = 0;
        if (!(IsDrive(device) || device == 1)) throw Error("DEVICE NOT PRESENT");
        var spec = ParseName(name);
        if (spec.Name == "$" && IsDrive(device)) return DirectoryBytes(0x0401);
        var path = Find(spec.Name, null, device == 1, programsFirst: true);
        if (path == null) { SetStatus("62,FILE NOT FOUND,00,00"); return null; }
        SetStatus("00, OK,00,00");
        Status = 64;
        return File.ReadAllBytes(path);
    }

    public void Save(string name, int device, byte[] prg)
    {
        Status = 0;
        if (!(IsDrive(device) || device == 1)) throw Error("DEVICE NOT PRESENT");
        var spec = ParseName(name);
        if (spec.Name.Length == 0) throw Error("MISSING FILE NAME");
        var existing = Find(spec.Name, null, device == 1);
        if (existing != null && !spec.Replace && device != 1) { SetStatus("63,FILE EXISTS,00,00"); return; }
        var folder = Folder() ?? throw Error("DEVICE NOT PRESENT");
        if (existing != null) File.Delete(existing);
        File.WriteAllBytes(System.IO.Path.Combine(folder, SafeName(spec.Name) + ".prg"), prg);
        _image = null;
        SetStatus("00, OK,00,00");
    }

    // ----- Names -----

    private sealed record Spec(string Name, char? Type, char? Mode, bool Replace);

    // "@0:NAME,S,W" as the drive reads it; the name in PETSCII becomes text
    private static Spec ParseName(string raw)
    {
        var t = Text(raw.Select(ch => (byte)(C64Machine.ToPetscii(ch) & 0xFF)));
        bool replace = t.StartsWith('@');
        if (replace) t = t[1..];
        var m = Regex.Match(t, @"^\d?:");
        if (m.Success) t = t[m.Length..];
        var parts = t.Split(',');
        char? type = null, mode = null;
        foreach (var p in parts.Skip(1))
        {
            if (type == 'L') break;   // what comes after ,L, is the record length, a byte
            var k = p.Trim().ToUpperInvariant();
            if (k.Length == 0) continue;
            if (k[0] is 'P' or 'S' or 'U' or 'L') type = k[0];
            else if (k[0] is 'R' or 'W' or 'A' or 'M') mode = k[0] == 'M' ? 'R' : k[0];
        }
        return new Spec(parts[0].Trim(), type, mode, replace);
    }

    private static string Text(IEnumerable<byte> bytes) => Petscii.ToAscii(bytes);

    private static string TypeName(char t) => t switch { 'S' => "SEQ", 'U' => "USR", 'L' => "REL", _ => "PRG" };

    // A character as D64Disk.FileName keeps it in a file name
    private static char SafeChar(char c) =>
        System.IO.Path.GetInvalidFileNameChars().Contains(c) || c is '*' or '?' or ':' or '/' or '\\' ? '_' : c;

    private static string SafeName(string name) => System.IO.Path.GetFileNameWithoutExtension(
        D64Disk.FileName(new D64Disk.Entry(name, "PRG", Array.Empty<byte>())));

    // The C64 file a name (with * and ?) means, in the drive's folder
    private string? Find(string name, char? type, bool tape, bool programsFirst = false)
    {
        var all = FindAll(name, tape, type);
        if (programsFirst) all = all.OrderBy(p => System.IO.Path.GetExtension(p).Equals(".prg", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList();
        return all.FirstOrDefault();
    }

    private List<string> FindAll(string name, bool tape, char? type = null)
    {
        var folder = Folder();
        if (folder == null || !Directory.Exists(folder)) return new List<string>();
        var files = Directory.GetFiles(folder)
            .Where(f => Extensions.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant()))
            .Where(f => type == null || System.IO.Path.GetExtension(f).Equals("." + TypeName(type.Value), StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        // The datasette with no name: the first file on the tape
        if (tape && name.Length == 0) return files.Take(1).ToList();
        var pattern = "^" + string.Concat(name.Select(ch => ch switch
        {
            '*' => ".*", '?' => ".", _ => Regex.Escape(SafeChar(ch).ToString())
        })) + "$";
        // A * ends the name on the C64: what comes after it does not count
        if (name.Contains('*')) pattern = pattern[..(pattern.IndexOf(".*", StringComparison.Ordinal) + 2)] + "$";
        return files.Where(f => Regex.IsMatch(System.IO.Path.GetFileNameWithoutExtension(f), pattern, RegexOptions.IgnoreCase)).ToList();
    }

    private string DiskName()
    {
        var folder = Folder();
        string name = "";
        if (folder != null)
        {
            var marker = System.IO.Path.Combine(folder, AdfDisk.DiskMarker);
            name = File.Exists(marker) ? File.ReadAllText(marker).Trim() : new DirectoryInfo(folder).Name;
        }
        name = name.ToUpperInvariant();
        return name.Length > 16 ? name[..16] : name;
    }

    // LOAD "$",8: the disk's list of files as a BASIC program (or the bytes to read with OPEN)
    private byte[] DirectoryBytes(int address)
    {
        var folder = Folder();
        var o = new List<byte>();
        if (address >= 0) { o.Add((byte)address); o.Add((byte)(address >> 8)); }
        int at = address < 0 ? 0x0401 : address;
        void Line(int number, string text)
        {
            var body = Encoding.Latin1.GetBytes(text);
            at += 4 + body.Length + 1;
            o.Add((byte)at); o.Add((byte)(at >> 8));
            o.Add((byte)number); o.Add((byte)(number >> 8));
            o.AddRange(body);
            o.Add(0);
        }
        var diskName = DiskName();
        Line(0, "\x12\"" + diskName.PadRight(16) + "\" 00 2A");
        int used = 0;
        foreach (var f in FindAll("*", false))
        {
            var bytes = new FileInfo(f).Length;
            int blocks = (int)Math.Max(1, (bytes + 253) / 254);
            used += blocks;
            var n = System.IO.Path.GetFileNameWithoutExtension(f).ToUpperInvariant();
            if (n.Length > 16) n = n[..16];
            var quoted = "\"" + n + "\"";
            var pad = new string(' ', blocks < 10 ? 3 : blocks < 100 ? 2 : 1);
            Line(blocks, pad + quoted.PadRight(18) + System.IO.Path.GetExtension(f).TrimStart('.').ToUpperInvariant());
        }
        Line(Math.Max(0, 664 - used - LoadBlocks().Keys.Count(b => TrackSector(b).T != 18)), "BLOCKS FREE.");
        o.Add(0); o.Add(0);
        return o.ToArray();
    }
}
