using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LibForge.CloneHero.Audio
{
  /// <summary>
  /// Minimal Ogg demuxer: reassembles packets of the first logical stream.
  /// </summary>
  class OggPacketReader
  {
    readonly Stream s;
    readonly Queue<byte[]> ready = new Queue<byte[]>();
    readonly MemoryStream partial = new MemoryStream();
    int serial = -1;
    bool eof;

    public OggPacketReader(Stream s) { this.s = s; }

    public static bool FirstPacketStartsWith(byte[] data, string magic)
    {
      try
      {
        var r = new OggPacketReader(new MemoryStream(data));
        var p = r.NextPacket();
        return p != null && p.Length >= magic.Length && Encoding.ASCII.GetString(p, 0, magic.Length) == magic;
      }
      catch
      {
        return false;
      }
    }

    /// <summary>Returns the next packet, or null at the end of the stream.</summary>
    public byte[] NextPacket()
    {
      while (ready.Count == 0)
      {
        if (eof || !ReadPage())
        {
          eof = true;
          return null;
        }
      }
      return ready.Dequeue();
    }

    bool ReadPage()
    {
      var header = new byte[27];
      if (!ReadFully(header, 27)) return false;
      if (header[0] != 'O' || header[1] != 'g' || header[2] != 'g' || header[3] != 'S')
        throw new InvalidDataException("Lost Ogg page sync");
      var pageSerial = BitConverter.ToInt32(header, 14);
      var segments = header[26];
      var lacing = new byte[segments];
      if (!ReadFully(lacing, segments)) return false;
      int bodyLen = 0;
      foreach (var l in lacing) bodyLen += l;
      var body = new byte[bodyLen];
      if (!ReadFully(body, bodyLen)) return false;

      if (serial == -1) serial = pageSerial;
      if (pageSerial != serial) return true; // ignore other logical streams

      bool continued = (header[5] & 1) != 0;
      if (!continued) partial.SetLength(0);
      int pos = 0;
      foreach (var l in lacing)
      {
        partial.Write(body, pos, l);
        pos += l;
        if (l < 255)
        {
          ready.Enqueue(partial.ToArray());
          partial.SetLength(0);
        }
      }
      return true;
    }

    bool ReadFully(byte[] buf, int count)
    {
      int got = 0;
      while (got < count)
      {
        var n = s.Read(buf, got, count - got);
        if (n <= 0) return false;
        got += n;
      }
      return true;
    }
  }
}
