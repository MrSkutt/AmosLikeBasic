using System;
using System.IO;
using System.Text;

namespace AmosLikeBasic;

// Reading an AMOS Professional program for AMOS mode. AMOS saves its programs tokenised (.amos);
// "Save Ascii" makes a text file (.asc), and many collections share both (.amo is text).
public static class AmosImport
{
    public static string ReadProgram(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 8 && Encoding.ASCII.GetString(bytes, 0, 8) is "AMOS Bas" or "AMOS Pro")
            throw new InvalidDataException(
                "this is AMOS's own tokenised format, which cannot be read yet. In AMOS, save it with \"Save Ascii\", or use the .amo or .asc file next to it");
        // The Amiga's characters are ISO 8859-1, and its lines end with a line feed (sometimes CR)
        var text = Encoding.Latin1.GetString(bytes).Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n', '\0', ' ');
        return AmosDialect.IsAmos(text) ? text : AmosDialect.Marker + ": this program follows AMOS Professional's rules\n" + text;
    }
}
