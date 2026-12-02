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
                else if (f.EndsWith(".prg", StringComparison.OrdinalIgnoreCase) && C64Basic.IsProgram(File.ReadAllBytes(f))) list.Add(f);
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
        if (ZxDialect.IsZx(text))
        {
            int comments = text.Split('\n').Skip(1).Count(l => l.TrimStart().StartsWith('\''));
            if (comments > 0) notes.Add($"{comments} comment line(s) without a line number were left out: the Spectrum needs a number on every line.");
            var first = System.Text.RegularExpressions.Regex.Match(text, @"^\s*(\d+)", System.Text.RegularExpressions.RegexOptions.Multiline);
            int start = first.Success ? int.Parse(first.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
            notes.Add("The tape starts the program when it is loaded (LOAD \"\").");
            return (ZxBasic.WriteTape("program", text, start), ".TAP", notes);
        }
        if (C64Dialect.IsC64(text))
        {
            int comments = text.Split('\n').Skip(1).Count(l => l.TrimStart().StartsWith('\''));
            if (comments > 0) notes.Add($"{comments} comment line(s) without a line number were left out: the C64 needs a number on every line.");
            return (C64Basic.Encode(text), ".PRG", notes);
        }
        if (StosDialect.IsStos(text))
        {
            int comments = text.Split('\n').Skip(1).Count(l => l.TrimStart().StartsWith('\'') && !l.Contains("STOS banks:"));
            if (comments > 0) notes.Add($"{comments} comment line(s) without a line number were left out: STOS needs a number on every line.");
            return (StosEncoder.Encode(text, BankFile("STOS")), ".BAS", notes);
        }
        if (AmosDialect.IsAmos(text))
            return (AmosEncoder.Encode(text, BankFile("AMOS")), ".AMOS", notes);
        throw new InvalidOperationException("Only a program in AMOS, STOS, C64 or Spectrum mode can be written as an AMOS, STOS, C64 or Spectrum file (its first line chooses the mode).");
    }

    // Whether a listing is C64 BASIC rather than STOS: the C64's colour codes in braces, its chips'
    // addresses, keywords written together as the C64 lets them be; STOS's own words point the other way.
    // A listing in plain BASIC that has neither runs best in C64 mode, which has Microsoft BASIC's numbers
    // (except an .ASC file, which is what STOS saves its listings as)
    private static int CountC64(string text) =>
        System.Text.RegularExpressions.Regex.Matches(text, @"\{(clr|home|wht|red|grn|blu|blk|rvon|rvof|down|up|rght|left)\}|poke\s*(5[3-6]\d{3})|chr\$\(147\)|\bsys\s*\d|\bti\$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count;

    public static bool LooksLikeC64(string text, string extension)
    {
        var o = System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Multiline;
        int c64 = System.Text.RegularExpressions.Regex.Matches(text,
            @"\{(clr|home|wht|red|grn|blu|blk|pur|yel|cyn|rvon|rvof|rvs on|rvs off|down|up|rght|left|\d+ ?(down|right|rght|left|up|space))\}|poke\s*(5[3-6]\d{3}|1\d{3}|2040)|peek\s*\(\s*(197|56320|56321|53\d{3}|54\d{3})|chr\$\(147\)|\bsys\s*\d|\bti\$|^\d+\s*(for|if|print|goto|gosub)[a-z0-9]", o).Count;
        // STOS's words count in the code, not in its strings and remarks
        var code = System.Text.RegularExpressions.Regex.Replace(text, @"""[^""\n]*""?|\brem\b.*$", " ", o);
        int stos = System.Text.RegularExpressions.Regex.Matches(code,
            @"\b(mode\s+[012]\b|key off|curs off|hide\b|wait vbl|palette\s*\$|screen copy|logic\s*=|physic|sprite\s+\d|ink\s+\d|bar\s+\d|windopen|music\s+\d|bell\b|load\s+""[^""]*\.(mbk|neo|pi1))", o).Count;
        // .ASC is what STOS saves its listings as
        if (extension.Equals(".asc", StringComparison.OrdinalIgnoreCase)) return c64 > stos;
        return c64 >= stos;
    }

    // UTF-8 with some character beyond ASCII in it, and nothing that UTF-8 would not have
    private static bool LooksUtf8(byte[] bytes)
    {
        if (!bytes.Any(b => b >= 0x80)) return false;
        try { new UTF8Encoding(false, true).GetString(bytes); return true; }
        catch (DecoderFallbackException) { return false; }
    }

    // Whether a listing is ZX Spectrum BASIC: its own words (GO TO, BORDER, PAPER, PRINT AT ...), its
    // graphics written as \a or \:: and its system variables
    public static int ZxScore(string text)
    {
        var o = System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Multiline;
        return System.Text.RegularExpressions.Regex.Matches(text,
            @"\bgo\s+(to|sub)\b|\b(border|paper|bright|inverse|randomize|beep)\s+\S|\bprint\s+at\s+\d|\bink\s+\d\s*[;:]|\b(inkey\$|screen\$|attr\s*\(|point\s*\()|\bpause\s+\d|\bplot\s+\d|\bdraw\s+-?\d|\bcircle\s+\d|usr\s+""[a-u]""|\\[a-u]|\\[ '.:][ '.:]|poke\s+23\d{3}|\bbin\s+[01]+", o).Count;
    }

    // notes: what the user should know, such as where the banks were saved
    public static string ReadProgram(string path, out List<string> notes)
    {
        notes = new List<string>();
        var bytes = File.ReadAllBytes(path);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".tap" or ".tzx")
        {
            // A Spectrum tape: its first BASIC program; the blocks after it (a picture, machine code)
            // stay on the tape, which LOAD "" SCREEN$ and LOAD "" CODE read from as the program runs
            var skipped = new List<string>();
            var blocks = ZxBasic.ReadTape(bytes, skipped);
            var programs = ZxBasic.Programs(blocks);
            if (programs.Count == 0) throw new InvalidDataException("there is no BASIC program on the tape");
            var head = ZxDialect.Marker + ": this program follows ZX Spectrum BASIC's rules\n";
            int code = blocks.Count(b => b.IsHeader && b.Type == 3);
            if (code > 0)
            {
                head += $"' Spectrum tape: {Path.GetFileName(path)}\n";
                notes.Add($"The tape has {code} block(s) of bytes (a picture or machine code) after the program, which LOAD \"\" SCREEN$ and LOAD \"\" CODE read from {Path.GetFileName(path)}.");
            }
            // A program saved with LINE starts there when it is loaded; one saved with its variables
            // (a game's tables, filled in before it was saved) gets them back from the tape
            var vars = ZxBasic.Variables(programs[0].Variables);
            if (vars.Count > 0)
            {
                var arrays = vars.Where(v => v.Sizes != null).Select(v => $"{v.Name}({v.Sizes!.Length})").ToList();
                if (arrays.Count > 0) head += $"' Spectrum arrays: {string.Join(", ", arrays)}\n";
                head += $"' Spectrum variables: {Path.GetFileName(path)}\n";
                notes.Add($"The program was saved with {vars.Count} variable(s), which it gets back from {Path.GetFileName(path)} when it runs.");
            }
            if (programs[0].Start < 10000) head += $"' Spectrum start: {programs[0].Start}\n";
            if (programs.Count > 1) notes.Add($"The tape has {programs.Count} programs; the first, {programs[0].Name}, was imported.");
            foreach (var s in skipped.Distinct()) notes.Add($"The tape has {s}, which was not read.");
            return head + ZxBasic.Decode(programs[0].Program).TrimEnd('\n', ' ');
        }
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
        if (C64Basic.IsProgram(bytes))
        {
            // A C64 BASIC program as the C64 saves it. Machine code after it (as in programs that start
            // with SYS) stays in the .PRG file, which is put in memory when the program runs
            var c64 = C64Dialect.Marker + ": this program follows Commodore 64 BASIC's rules\n";
            int end = C64Basic.ProgramEnd(bytes);
            if (bytes.Length - end > 16)
            {
                c64 += $"' C64 memory: {Path.GetFileName(path)}\n";
                notes.Add($"{bytes.Length - end} bytes after the BASIC program (machine code, most likely) are put in memory from {Path.GetFileName(path)} when it runs.");
            }
            return c64 + C64Basic.Decode(bytes).TrimEnd('\n', ' ');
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
        // A .PRG that is machine code, loaded with LOAD "FILE",8,1 and started with SYS: a C64 program
        // of one line that puts it in memory and starts it at its first byte
        if (Path.GetExtension(path).Equals(".prg", StringComparison.OrdinalIgnoreCase) && bytes.Length > 2)
        {
            int load = bytes[0] | bytes[1] << 8;
            notes.Add($"{Path.GetFileName(path)} is machine code, put in memory at {load} (${load:X4}) when the program runs and started there with SYS. If it starts somewhere else, change the SYS line.");
            return C64Dialect.Marker + ": this program follows Commodore 64 BASIC's rules\n" +
                   $"' C64 memory: {Path.GetFileName(path)}\n10 sys {load}";
        }
        // The Amiga's characters are ISO 8859-1, and its lines end with a line feed (sometimes CR); a
        // listing from today (with Ⓐ or £ in it) may be UTF-8
        var text = (LooksUtf8(bytes) ? Encoding.UTF8.GetString(bytes) : Encoding.Latin1.GetString(bytes)).Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n', '\0', ' ', '\u001a');
        if (AmosDialect.IsAmos(text) || StosDialect.IsStos(text) || C64Dialect.IsC64(text) || ZxDialect.IsZx(text)) return text;
        // A STOS or C64 listing has a number in front of every line
        var first = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        if (System.Text.RegularExpressions.Regex.IsMatch(first, @"^\d+\s?\S") && ZxScore(text) > 0 && ZxScore(text) >= 2 * Math.Max(1, CountC64(text)))
            return ZxDialect.Marker + ": this program follows ZX Spectrum BASIC's rules\n" + text;
        if (System.Text.RegularExpressions.Regex.IsMatch(first, @"^\d+\s?\S"))
            return LooksLikeC64(text, Path.GetExtension(path))
                ? C64Dialect.Marker + ": this program follows Commodore 64 BASIC's rules\n" + text
                : StosDialect.Marker + ": this program follows STOS BASIC's rules\n" + text;
        return AmosDialect.Marker + ": this program follows AMOS Professional's rules\n" + text;
    }
}
