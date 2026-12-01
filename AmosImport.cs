using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace AmosLikeBasic;

// Reading an AMOS Professional program for AMOS mode: AMOS's own tokenised files (.amos, read by
// AmosTokenised), or the text that "Save Ascii" makes (.asc; many collections have .amo text files).
// STOS BASIC programs for STOS mode come the same way: STOS's .BAS files (StosTokenised) or text.
public static class AmosImport
{
    public static string ReadProgram(string path) => ReadProgram(path, out _);

    // Ready-made Amiga or ST programs in a folder (hunk files, such as the AMOS compiler makes, or
    // GEMDOS programs, such as the STOS compiler makes): they hold no BASIC code to import
    public static int CountExecutables(string folder)
    {
        int n = 0;
        foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            try
            {
                using var s = File.OpenRead(f);
                var head = new byte[4];
                if (s.Read(head, 0, 4) == 4 && (head[0] == 0 && head[1] == 0 && head[2] == 3 && head[3] == 0xF3 || head[0] == 0x60 && head[1] == 0x1A)) n++;
            }
            catch (IOException) { }
        }
        return n;
    }

    // The AMOS and STOS programs in a folder and its folders (a disk that was unpacked), the biggest first
    public static List<string> FindPrograms(string folder)
    {
        var list = new List<string>();
        foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            try
            {
                using var s = File.OpenRead(f);
                var head = new byte[20];
                if (s.Read(head, 0, 20) == 20 && (AmosTokenised.IsTokenised(head) || StosTokenised.IsProgram(head))) list.Add(f);
            }
            catch (IOException) { }
        }
        list.Sort((a, b) => new FileInfo(b).Length.CompareTo(new FileInfo(a).Length));
        return list;
    }

    // The program written back in AMOS's or STOS's own format (.AMOS or .BAS), with its banks, so that
    // AMOS on an Amiga or STOS on an ST (or an emulator) can load it. folder: where the bank file
    // named in the program is looked for (the project's folder)
    public static (byte[] Data, string Extension, List<string> Notes) Export(string text, string? folder)
    {
        var notes = new List<string>();
        byte[]? BankFile(string marker)
        {
            var m = System.Text.RegularExpressions.Regex.Match(text, @"^'\s*" + marker + @" banks:\s*(.+?)\s*$",
                System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            var name = m.Groups[1].Value;
            var path = folder == null ? null : Directory.EnumerateFiles(folder)
                .FirstOrDefault(f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase));
            if (path == null) { notes.Add($"The banks file {name} was not found next to the project, so the program is written without its banks."); return null; }
            notes.Add($"The banks were taken from {name}.");
            return File.ReadAllBytes(path);
        }
        if (StosDialect.IsStos(text))
        {
            int comments = text.Split('\n').Skip(1).Count(l => l.TrimStart().StartsWith('\'') && !l.Contains("STOS banks:"));
            if (comments > 0) notes.Add($"{comments} comment line(s) without a line number were left out: STOS needs a number on every line.");
            return (StosEncoder.Encode(text, BankFile("STOS")), ".BAS", notes);
        }
        if (AmosDialect.IsAmos(text))
            return (AmosEncoder.Encode(text, BankFile("AMOS")), ".AMOS", notes);
        throw new InvalidOperationException("Only a program in AMOS mode or STOS mode can be written as an AMOS or STOS file (its first line chooses the mode).");
    }

    // notes: what the user should know, such as where the banks were saved
    public static string ReadProgram(string path, out List<string> notes)
    {
        notes = new List<string>();
        var bytes = File.ReadAllBytes(path);
        if (AmosTokenised.IsTokenised(bytes))
        {
            // AMOS's own format: the tokens become text, and the banks saved after the program
            // (sprites, icons, music) are kept in a file of their own next to it
            var p = AmosTokenised.Read(bytes);
            var head = AmosDialect.Marker + ": this program follows AMOS Professional's rules\n";
            if (p.Banks != null && AmosBanks.Read(p.Banks).Count > 0)
            {
                var banksFile = Path.GetFileNameWithoutExtension(path) + ".abs";
                File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(path) ?? ".", banksFile), p.Banks);
                head += $"' AMOS banks: {banksFile}\n";
                notes.Add($"The program's banks were saved as {banksFile} next to it.");
            }
            if (p.Unknown.Count > 0)
                notes.Add("Commands of extensions that are not known: " + string.Join(", ", p.Unknown));
            return head + p.Text.TrimEnd('\n', ' ');
        }
        if (StosTokenised.IsProgram(bytes))
        {
            // STOS's own format; its banks stay in the .BAS file, which the program reads them from
            var stos = StosDialect.Marker + ": this program follows STOS BASIC's rules\n";
            var banks = StosTokenised.ProgramBanks(bytes);
            if (banks.Count > 0)
            {
                stos += $"' STOS banks: {Path.GetFileName(path)}\n";
                notes.Add($"The program's banks ({string.Join(", ", banks.Select(b => $"{b.Number}: {b.Kind}"))}) are read from {Path.GetFileName(path)} when it runs.");
            }
            return stos + StosTokenised.Decode(bytes, notes).TrimEnd('\n', ' ');
        }
        // The Amiga's characters are ISO 8859-1, and its lines end with a line feed (sometimes CR)
        var text = Encoding.Latin1.GetString(bytes).Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n', '\0', ' ', '\u001a');
        if (AmosDialect.IsAmos(text) || StosDialect.IsStos(text)) return text;
        // A STOS listing has a number in front of every line
        var first = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        if (System.Text.RegularExpressions.Regex.IsMatch(first, @"^\d+\s"))
            return StosDialect.Marker + ": this program follows STOS BASIC's rules\n" + text;
        return AmosDialect.Marker + ": this program follows AMOS Professional's rules\n" + text;
    }
}
