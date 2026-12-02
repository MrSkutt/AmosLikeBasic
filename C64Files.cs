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
// knows for files (S scratch, R rename, C copy, I, V, UJ) and tells its status ("00, OK,00,00").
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
        if (IsDrive(device) && secondary == 15)
        {
            ch.Command = true;
            _open[lf] = ch;
            if (name.Length > 0) DiskCommand(name);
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
        if (Cmd == lf) Cmd = -1;
        if (!_open.Remove(lf, out var ch)) return;
        if (ch.Command)
        {
            if (ch.CommandLine.Count > 0) { DiskCommand(Text(ch.CommandLine)); ch.CommandLine.Clear(); }
            return;
        }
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
        if (ch.Device == 0 || (ch.Written == null && !ch.Command && ch.Device is 1 or >= 8))
        {
            if (ch.Device == 0 || ch.Path != null || ch.Data.Length > 0 || ch.Name == "$") throw Error("NOT OUTPUT FILE");
            // A file that could not be opened for writing (see the status): nothing is kept
            return;
        }
        foreach (var b in bytes)
        {
            if (ch.Command)
            {
                if (b == 13) { DiskCommand(Text(ch.CommandLine)); ch.CommandLine.Clear(); }
                else ch.CommandLine.Add(b);
                continue;
            }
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
            sb.Append((char)b);
            if (Status != 0) break;
        }
        if (sb.Length > 0 || (any && fields.Count < count)) fields.Add(sb.ToString().TrimStart(' '));
        return fields;
    }

    // ----- The drive's commands (OPEN 15,8,15,"S0:NAME", PRINT#15,"R0:NEW=OLD") -----

    private void DiskCommand(string text)
    {
        var t = text.Trim();
        if (t.Length == 0) return;
        char c = char.ToUpperInvariant(t[0]);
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
        string diskName = "";
        if (folder != null)
        {
            var marker = System.IO.Path.Combine(folder, AdfDisk.DiskMarker);
            diskName = File.Exists(marker) ? File.ReadAllText(marker).Trim() : new DirectoryInfo(folder).Name;
        }
        diskName = diskName.ToUpperInvariant();
        if (diskName.Length > 16) diskName = diskName[..16];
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
        Line(Math.Max(0, 664 - used), "BLOCKS FREE.");
        o.Add(0); o.Add(0);
        return o.ToArray();
    }
}
