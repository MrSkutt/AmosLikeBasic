using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AmosLikeBasic;

// Reading an AMOS Professional program for AMOS mode: AMOS's own tokenised files (.amos, read by
// AmosTokenised), or the text that "Save Ascii" makes (.asc; many collections have .amo text files).
public static class AmosImport
{
    public static string ReadProgram(string path) => ReadProgram(path, out _);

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
        // The Amiga's characters are ISO 8859-1, and its lines end with a line feed (sometimes CR)
        var text = Encoding.Latin1.GetString(bytes).Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n', '\0', ' ');
        return AmosDialect.IsAmos(text) ? text : AmosDialect.Marker + ": this program follows AMOS Professional's rules\n" + text;
    }
}
