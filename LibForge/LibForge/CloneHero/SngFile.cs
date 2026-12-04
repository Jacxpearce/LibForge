using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LibForge.CloneHero
{
  /// <summary>
  /// Reader for the Clone Hero / YARG ".sng" container format.
  /// Spec: https://github.com/mdsitton/SngFileFormat
  /// </summary>
  public class SngFile
  {
    public class Entry
    {
      public string Name;
      public ulong Length;
      public ulong Offset;
    }

    static readonly byte[] Magic = Encoding.ASCII.GetBytes("SNGPKG");

    public uint Version { get; private set; }
    public Dictionary<string, string> Metadata { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public List<Entry> Files { get; } = new List<Entry>();

    readonly string path;
    byte[] xorMask;

    SngFile(string path)
    {
      this.path = path;
    }

    public static bool IsSng(string path)
    {
      if (!File.Exists(path)) return false;
      using (var fs = File.OpenRead(path))
      {
        if (fs.Length < Magic.Length) return false;
        var buf = new byte[Magic.Length];
        fs.Read(buf, 0, buf.Length);
        for (int i = 0; i < Magic.Length; i++)
          if (buf[i] != Magic[i]) return false;
        return true;
      }
    }

    public static SngFile Open(string path)
    {
      var sng = new SngFile(path);
      using (var fs = File.OpenRead(path))
      using (var br = new BinaryReader(fs))
      {
        var magic = br.ReadBytes(6);
        for (int i = 0; i < Magic.Length; i++)
        {
          if (magic.Length != 6 || magic[i] != Magic[i])
            throw new InvalidDataException($"{Path.GetFileName(path)} is not an SNG file");
        }
        sng.Version = br.ReadUInt32();
        sng.xorMask = br.ReadBytes(16);

        // Metadata section
        var metadataLen = br.ReadUInt64();
        var metadataEnd = fs.Position + (long)metadataLen;
        var metadataCount = br.ReadUInt64();
        for (ulong i = 0; i < metadataCount; i++)
        {
          var key = ReadString(br, br.ReadInt32());
          var value = ReadString(br, br.ReadInt32());
          sng.Metadata[key] = value;
        }
        fs.Position = metadataEnd;

        // File index section
        var fileMetaLen = br.ReadUInt64();
        var fileMetaEnd = fs.Position + (long)fileMetaLen;
        var fileCount = br.ReadUInt64();
        for (ulong i = 0; i < fileCount; i++)
        {
          var name = ReadString(br, br.ReadByte());
          var length = br.ReadUInt64();
          var offset = br.ReadUInt64();
          sng.Files.Add(new Entry { Name = name, Length = length, Offset = offset });
        }
        fs.Position = fileMetaEnd;
      }
      return sng;
    }

    static string ReadString(BinaryReader br, int length)
    {
      if (length < 0) throw new InvalidDataException("Negative string length in SNG file");
      return Encoding.UTF8.GetString(br.ReadBytes(length));
    }

    public Entry Find(string name)
    {
      foreach (var f in Files)
      {
        if (string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))
          return f;
      }
      return null;
    }

    /// <summary>
    /// Reads and unmasks the full contents of a file in the container.
    /// </summary>
    public byte[] ReadFile(Entry entry)
    {
      if (entry.Length > int.MaxValue)
        throw new NotSupportedException($"{entry.Name} is too large to load");
      var data = new byte[(int)entry.Length];
      using (var fs = File.OpenRead(path))
      {
        fs.Position = (long)entry.Offset;
        int read = 0;
        while (read < data.Length)
        {
          var n = fs.Read(data, read, data.Length - read);
          if (n <= 0) throw new EndOfStreamException($"Unexpected end of SNG file while reading {entry.Name}");
          read += n;
        }
      }
      for (int i = 0; i < data.Length; i++)
      {
        data[i] ^= (byte)(xorMask[i & 15] ^ (byte)i);
      }
      return data;
    }
  }
}
