using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AmosLikeBasic;

// An Amiga floppy disk image (.adf): the files on it, read from the Amiga's own file system, the
// old one (OFS) or the fast one (FFS). Double density disks have 1760 blocks of 512 bytes and the
// root block in the middle; high density disks twice as many.
public static class AdfDisk
{
    public sealed record Entry(string Path, byte[] Data);

    private const int BlockSize = 512;
    private const int ST_ROOT = 1, ST_USERDIR = 2, ST_FILE = -3;

    private static uint L(byte[] d, int block, int offset)
    {
        int p = block * BlockSize + offset;
        return (uint)(d[p] << 24 | d[p + 1] << 16 | d[p + 2] << 8 | d[p + 3]);
    }

    private static string Name(byte[] d, int block)
    {
        int p = block * BlockSize + BlockSize - 80;
        int len = Math.Min(30, (int)d[p]);
        return Encoding.Latin1.GetString(d, p + 1, len);
    }

    public static string VolumeName(byte[] adf) => Name(adf, RootBlock(adf));

    private static int RootBlock(byte[] adf)
    {
        if (adf.Length < 4 || adf[0] != 'D' || adf[1] != 'O' || adf[2] != 'S')
            throw new InvalidDataException("not an AmigaDOS disk (it may be a game disk with its own format)");
        return adf.Length / BlockSize / 2;
    }

    public static List<Entry> ReadFiles(byte[] adf)
    {
        bool ffs = (adf[3] & 1) != 0;
        int blocks = adf.Length / BlockSize;
        var files = new List<Entry>();
        var seen = new HashSet<int>();
        int root = RootBlock(adf);
        if (unchecked((int)L(adf, root, BlockSize - 4)) != ST_ROOT)
            throw new InvalidDataException("the disk's root block is damaged");
        ReadDir(adf, root, "", ffs, blocks, files, seen);
        return files;
    }

    private static void ReadDir(byte[] d, int dirBlock, string prefix, bool ffs, int blocks, List<Entry> files, HashSet<int> seen)
    {
        // The directory's hash table: 72 entries for 512-byte blocks, each a chain of headers
        for (int i = 0; i < BlockSize / 4 - 56; i++)
        {
            int h = (int)L(d, dirBlock, 24 + i * 4);
            while (h > 0 && h < blocks && seen.Add(h))
            {
                int type = unchecked((int)L(d, h, BlockSize - 4));
                string name = Name(d, h);
                if (type == ST_USERDIR) ReadDir(d, h, prefix + name + "/", ffs, blocks, files, seen);
                else if (type == ST_FILE) files.Add(new Entry(prefix + name, ReadFile(d, h, ffs, blocks)));
                h = (int)L(d, h, BlockSize - 16);    // the next header with the same hash
            }
        }
    }

    private static byte[] ReadFile(byte[] d, int header, bool ffs, int blocks)
    {
        int size = (int)L(d, header, BlockSize - 188);
        var data = new byte[Math.Max(0, size)];
        int written = 0;
        int table = header;
        var guard = new HashSet<int>();
        while (table > 0 && table < blocks && written < size && guard.Add(table))
        {
            int count = (int)Math.Min(72, L(d, table, 8));
            for (int i = 0; i < count && written < size; i++)
            {
                // The pointers go from the end of the table towards its start
                int block = (int)L(d, table, 24 + (71 - i) * 4);
                if (block <= 0 || block >= blocks) break;
                int start = block * BlockSize, len;
                if (ffs) len = BlockSize;
                else { len = (int)L(d, block, 12); start += 24; }
                len = Math.Min(len, size - written);
                if (len <= 0) break;
                Array.Copy(d, start, data, written, len);
                written += len;
            }
            table = (int)L(d, table, BlockSize - 8);   // an extension block with more pointers
        }
        return data;
    }

    // The files of a disk into a folder, which also gets the disk's name (for paths such as
    // "Disk:gfx/pic.iff"). Returns the folder.
    public static string Extract(string adfPath, string folder)
    {
        var adf = File.ReadAllBytes(adfPath);
        Directory.CreateDirectory(folder);
        foreach (var f in ReadFiles(adf))
        {
            var target = Path.Combine(folder, f.Path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, f.Data);
        }
        File.WriteAllText(Path.Combine(folder, DiskMarker), VolumeName(adf));
        return folder;
    }

    // The file a folder made from a disk has at its root, with the disk's name
    public const string DiskMarker = ".amigadisk";
}
