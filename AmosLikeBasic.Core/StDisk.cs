using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AmosLikeBasic;

// An Atari ST floppy disk image: .ST (the sectors one after the other) or .MSA (Magic Shadow
// Archiver: track by track, each packed or not). The ST's disks have the FAT12 file system of MS-DOS.
public static class StDisk
{
    public sealed record Entry(string Path, byte[] Data);

    private static int Le16(byte[] d, int p) => d[p] | d[p + 1] << 8;
    private static int Be16(byte[] d, int p) => d[p] << 8 | d[p + 1];

    // The sectors of the disk, from an .ST or an .MSA file
    public static byte[] Sectors(byte[] file)
    {
        if (file.Length < 10 || Be16(file, 0) != 0x0E0F) return file;
        // MSA: sectors a track, sides - 1, the first and the last track; then every track: its
        // length, and its bytes, packed when the length is less than a track: $E5, a byte, a count
        int sectors = Be16(file, 2), sides = Be16(file, 4) + 1, first = Be16(file, 6), last = Be16(file, 8);
        int trackBytes = sectors * 512;
        var disk = new byte[(last + 1) * sides * trackBytes];
        int p = 10;
        for (int t = first * sides; t < (last + 1) * sides && p + 2 <= file.Length; t++)
        {
            int len = Be16(file, p);
            p += 2;
            int o = t * trackBytes, end = Math.Min(p + len, file.Length);
            if (len == trackBytes) Array.Copy(file, p, disk, o, Math.Min(len, file.Length - p));
            else
                for (int i = p, n = 0; i < end && n < trackBytes;)
                {
                    byte b = file[i++];
                    if (b == 0xE5 && i + 2 < end)
                    {
                        byte v = file[i];
                        int count = Be16(file, i + 1);
                        i += 3;
                        for (int k = 0; k < count && n < trackBytes; k++) disk[o + n++] = v;
                    }
                    else disk[o + n++] = b;
                }
            p += len;
        }
        return disk;
    }

    public static List<Entry> ReadFiles(byte[] file)
    {
        var d = Sectors(file);
        if (d.Length < 512) throw new InvalidDataException("the disk image is too short");
        int bps = Le16(d, 11), spc = d[13], reserved = Le16(d, 14), fats = d[16], rootEntries = Le16(d, 17);
        int spf = Le16(d, 22);
        if (bps is not (512 or 1024 or 2048) || spc == 0 || fats == 0 || spf == 0)
            throw new InvalidDataException("not an ST disk with files (it may be a game disk with its own format)");
        int fat = reserved * bps, root = (reserved + fats * spf) * bps;
        int data = root + rootEntries * 32, cluster = spc * bps;
        var files = new List<Entry>();
        var seen = new HashSet<int>();

        IEnumerable<int> Chain(int c)
        {
            var guard = new HashSet<int>();
            while (c >= 2 && c < 0xFF0 && guard.Add(c))
            {
                yield return c;
                int at = fat + c * 3 / 2;
                if (at + 1 >= d.Length) yield break;
                int v = Le16(d, at);
                c = (c & 1) != 0 ? v >> 4 : v & 0xFFF;
            }
        }

        byte[] ReadChain(int start, int size)
        {
            var bytes = new List<byte>();
            foreach (var c in Chain(start))
            {
                int at = data + (c - 2) * cluster;
                if (at >= d.Length) break;
                bytes.AddRange(new ArraySegment<byte>(d, at, Math.Min(cluster, d.Length - at)));
                if (size >= 0 && bytes.Count >= size) break;
            }
            return size >= 0 && bytes.Count > size ? bytes.GetRange(0, size).ToArray() : bytes.ToArray();
        }

        void ReadDir(byte[] dir, string prefix)
        {
            for (int e = 0; e + 32 <= dir.Length; e += 32)
            {
                if (dir[e] == 0) break;
                if (dir[e] == 0xE5 || dir[e] == '.') continue;
                int attr = dir[e + 11];
                if ((attr & 0x08) != 0) continue;   // the volume's name
                var name = Encoding.Latin1.GetString(dir, e, 8).TrimEnd();
                var ext = Encoding.Latin1.GetString(dir, e + 8, 3).TrimEnd();
                if (ext.Length > 0) name += "." + ext;
                int start = Le16(dir, e + 26);
                int size = (int)(dir[e + 28] | dir[e + 29] << 8 | dir[e + 30] << 16 | (uint)dir[e + 31] << 24);
                if ((attr & 0x10) != 0)
                {
                    if (seen.Add(start)) ReadDir(ReadChain(start, -1), prefix + name + "/");
                }
                else files.Add(new Entry(prefix + name, ReadChain(start, size)));
            }
        }

        ReadDir(d[root..Math.Min(d.Length, data)], "");
        return files;
    }

    public static string VolumeName(byte[] file)
    {
        var d = Sectors(file);
        int bps = Le16(d, 11), reserved = Le16(d, 14), fats = d[16], rootEntries = Le16(d, 17), spf = Le16(d, 22);
        int root = (reserved + fats * spf) * bps;
        for (int e = root; e + 32 <= Math.Min(d.Length, root + rootEntries * 32); e += 32)
            if (d[e] != 0 && d[e] != 0xE5 && (d[e + 11] & 0x08) != 0)
                return Encoding.Latin1.GetString(d, e, 11).Replace(" ", "");
        return "";
    }

    // The files of a disk into a folder, with the disk's name in it (see AdfDisk.DiskMarker)
    public static string Extract(string imagePath, string folder)
    {
        var file = File.ReadAllBytes(imagePath);
        Directory.CreateDirectory(folder);
        foreach (var f in ReadFiles(file))
        {
            var target = Path.Combine(folder, f.Path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, f.Data);
        }
        File.WriteAllText(Path.Combine(folder, AdfDisk.DiskMarker), VolumeName(file));
        return folder;
    }
}
