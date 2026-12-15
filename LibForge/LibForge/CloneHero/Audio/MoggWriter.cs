using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using OggVorbisEncoder;

namespace LibForge.CloneHero.Audio
{
  /// <summary>One group of output channels in the multitrack mogg (e.g. "bass", 2 channels).</summary>
  public class AudioStem
  {
    public string Role;
    /// <summary>1 (downmixed to mono) or 2.</summary>
    public int Channels;
    /// <summary>Stereo source at the output sample rate.</summary>
    public IAudioSource Source;
  }

  /// <summary>
  /// Encodes stems into one multichannel Ogg Vorbis stream and wraps it in an
  /// unencrypted (version 0x0A) Harmonix mogg header with a seek table.
  /// </summary>
  public static class MoggWriter
  {
    const int ChunkFrames = 1024;
    const int MoggBufferSize = 20000;

    /// <summary>Returns the number of sample frames written.</summary>
    public static long Write(IList<AudioStem> stems, int sampleRate, string moggPath, float quality, Action<string> log)
    {
      int totalChannels = 0;
      foreach (var s in stems) totalChannels += s.Channels;
      if (totalChannels == 0) throw new ArgumentException("No audio channels to encode");

      var oggPath = moggPath + ".tmp.ogg";
      var pages = new List<long[]>(); // { byte offset of page start, granule at end of page }
      long frames;
      using (var ogg = File.Create(oggPath))
      {
        frames = EncodeOgg(stems, totalChannels, sampleRate, ogg, quality, pages, log);
      }
      try
      {
        var table = MakeMoggTable(oggPath, frames);
        using (var mogg = File.Create(moggPath))
        using (var bw = new BinaryWriter(mogg))
        {
          bw.Write(0x0A);                       // version: unencrypted
          bw.Write(20 + 8 * table.Count);       // offset of the Ogg data
          bw.Write(0x10);                       // ogg map version
          bw.Write(MoggBufferSize);             // buffer size
          bw.Write(table.Count);
          foreach (var entry in table)
          {
            bw.Write((uint)entry[0]);
            bw.Write((uint)entry[1]);
          }
          bw.Flush();
          using (var ogg = File.OpenRead(oggPath))
            ogg.CopyTo(mogg);
        }
      }
      finally
      {
        File.Delete(oggPath);
      }
      return frames;
    }

    /// <summary>Encoder back-end: takes planar float chunks, emits Ogg pages.</summary>
    interface IOggEncoder : IDisposable
    {
      void Write(float[][] channels, int frames);
      void Finish();
    }

    /// <summary>Native libvorbis (LibForgeVorbis.dll): several times faster.</summary>
    class NativeOggEncoder : IOggEncoder
    {
      readonly IntPtr enc;
      readonly int channels;
      readonly Stream output;
      readonly List<long[]> pages;
      float[] interleaved = new float[0];

      public NativeOggEncoder(int channels, int sampleRate, float quality, Stream output, List<long[]> pages)
      {
        this.channels = channels;
        this.output = output;
        this.pages = pages;
        enc = NativeVorbis.lfv_create(channels, sampleRate, quality, new Random().Next());
        if (enc == IntPtr.Zero)
          throw new NotSupportedException($"libvorbis can't encode {channels} channels at {sampleRate} Hz");
        Drain(true); // headers on their own pages
      }

      public void Write(float[][] data, int frames)
      {
        if (interleaved.Length < frames * channels) interleaved = new float[frames * channels];
        for (int c = 0; c < channels; c++)
        {
          var src = data[c];
          for (int f = 0; f < frames; f++) interleaved[f * channels + c] = src[f];
        }
        NativeVorbis.lfv_write(enc, interleaved, frames);
        Drain(false);
      }

      public void Finish()
      {
        NativeVorbis.lfv_write(enc, null, 0);
        Drain(false);
        Drain(true);
      }

      void Drain(bool force)
      {
        byte[] buf = new byte[0];
        while (NativeVorbis.lfv_page(enc, force ? 1 : 0, out var h, out var hl, out var b, out var bl, out var granule) == 1)
        {
          pages.Add(new[] { output.Position, granule });
          if (buf.Length < Math.Max(hl, bl)) buf = new byte[Math.Max(hl, bl)];
          Marshal.Copy(h, buf, 0, hl);
          output.Write(buf, 0, hl);
          Marshal.Copy(b, buf, 0, bl);
          output.Write(buf, 0, bl);
        }
      }

      public void Dispose() => NativeVorbis.lfv_destroy(enc);
    }

    /// <summary>Pure C# OggVorbisEncoder: used when the native DLL isn't available.</summary>
    class ManagedOggEncoder : IOggEncoder
    {
      readonly OggStream oggStream;
      readonly ProcessingState state;
      readonly Stream output;
      readonly List<long[]> pages;

      public ManagedOggEncoder(int channels, int sampleRate, float quality, Stream output, List<long[]> pages)
      {
        this.output = output;
        this.pages = pages;
        var info = VorbisInfo.InitVariableBitRate(channels, sampleRate, quality);
        oggStream = new OggStream(new Random().Next());
        var comments = new Comments();
        comments.AddTag("ENCODER", "LibForge");
        oggStream.PacketIn(HeaderPacketBuilder.BuildInfoPacket(info));
        oggStream.PacketIn(HeaderPacketBuilder.BuildCommentsPacket(comments));
        oggStream.PacketIn(HeaderPacketBuilder.BuildBooksPacket(info));
        FlushPages(true);
        state = ProcessingState.Create(info);
      }

      public void Write(float[][] data, int frames)
      {
        state.WriteData(data, frames, 0);
        while (!oggStream.Finished && state.PacketOut(out OggPacket packet))
        {
          oggStream.PacketIn(packet);
          FlushPages(false);
        }
      }

      public void Finish()
      {
        state.WriteEndOfStream();
        while (!oggStream.Finished && state.PacketOut(out OggPacket packet))
        {
          oggStream.PacketIn(packet);
          FlushPages(false);
        }
        FlushPages(true);
      }

      void FlushPages(bool force)
      {
        while (oggStream.PageOut(out OggPage page, force))
        {
          var granule = BitConverter.ToInt64(page.Header, 6);
          pages.Add(new[] { output.Position, granule });
          output.Write(page.Header, 0, page.Header.Length);
          output.Write(page.Body, 0, page.Body.Length);
        }
      }

      public void Dispose() { }
    }

    static IOggEncoder CreateEncoder(int channels, int sampleRate, float quality, Stream output, List<long[]> pages, Action<string> log)
    {
      if (NativeVorbis.IsAvailable)
      {
        try
        {
          return new NativeOggEncoder(channels, sampleRate, quality, output, pages);
        }
        catch (Exception e) when (!(e is OutOfMemoryException))
        {
          log?.Invoke($"  native Vorbis encoder failed ({e.Message}); using the slower built-in encoder");
          output.SetLength(0);
          pages.Clear();
        }
      }
      else if (!warnedNoNative)
      {
        warnedNoNative = true;
        log?.Invoke($"  LibForgeVorbis.dll not loaded ({NativeVorbis.LoadError}); using the slower built-in encoder");
      }
      return new ManagedOggEncoder(channels, sampleRate, quality, output, pages);
    }
    static bool warnedNoNative;

    static long EncodeOgg(IList<AudioStem> stems, int totalChannels, int sampleRate, Stream output, float quality, List<long[]> pages, Action<string> log)
    {
      var channelData = new float[totalChannels][];
      for (int c = 0; c < totalChannels; c++) channelData[c] = new float[ChunkFrames];
      var stemBuffer = new float[ChunkFrames * 2];
      var finished = new bool[stems.Count];
      long totalFrames = 0;
      long nextLog = sampleRate * 60L;

      using (var encoder = CreateEncoder(totalChannels, sampleRate, quality, output, pages, log))
      {
        while (true)
        {
          int chunkMax = 0;
          int channel = 0;
          for (int i = 0; i < stems.Count; i++)
          {
            var stem = stems[i];
            int got = 0;
            if (!finished[i])
            {
              while (got < ChunkFrames)
              {
                var n = stem.Source.Read(stemBuffer, got * 2, ChunkFrames - got);
                if (n == 0) { finished[i] = true; break; }
                got += n;
              }
            }
            Array.Clear(stemBuffer, got * 2, (ChunkFrames - got) * 2);
            chunkMax = Math.Max(chunkMax, got);
            if (stem.Channels == 1)
            {
              var dst = channelData[channel++];
              for (int f = 0; f < ChunkFrames; f++)
                dst[f] = 0.5f * (stemBuffer[2 * f] + stemBuffer[2 * f + 1]);
            }
            else
            {
              var l = channelData[channel++];
              var r = channelData[channel++];
              for (int f = 0; f < ChunkFrames; f++)
              {
                l[f] = stemBuffer[2 * f];
                r[f] = stemBuffer[2 * f + 1];
              }
            }
          }
          if (chunkMax == 0) break;
          for (int c = 0; c < totalChannels; c++)
          {
            var d = channelData[c];
            for (int f = 0; f < ChunkFrames; f++)
            {
              // keep the mix from clipping hard when stems sum above full scale
              if (d[f] > 1f) d[f] = 1f;
              else if (d[f] < -1f) d[f] = -1f;
            }
          }
          // Always write whole chunks (the tail is padded with silence)
          encoder.Write(channelData, ChunkFrames);
          totalFrames += ChunkFrames;
          if (totalFrames >= nextLog)
          {
            log?.Invoke($"  encoded {totalFrames / sampleRate / 60}:{(totalFrames / sampleRate % 60):00} of audio");
            nextLog += sampleRate * 60L;
          }
        }
        encoder.Finish();
      }
      return totalFrames;
    }

    const int MoggBlockSize = 32768;

    /// <summary>
    /// Builds the mogg seek table as Harmonix's own moggs have it, which the game needs to start
    /// playing anywhere but the beginning (the song list's preview): for every 20000 samples, a byte
    /// offset (relative to the Ogg data) on a 32 KB block boundary, and the first sample the decoder
    /// gives when it starts reading there: the end of the first audio packet that begins on a page
    /// at or after the block. Each entry is the last block whose sample is at or before its own. A
    /// table pointing at page starts instead (as Onyx writes it) plays from the start, but the game
    /// finds no preview in it. Checked against official moggs: every entry the same.
    /// </summary>
    static List<long[]> MakeMoggTable(string oggPath, long audioFrames)
    {
      var points = MoggBlockPoints(File.ReadAllBytes(oggPath));
      var table = new List<long[]>();
      int k = 0;
      for (long cur = 0; cur < audioFrames; cur += MoggBufferSize)
      {
        while (k + 1 < points.Count && points[k + 1][1] <= cur) k++;
        table.Add(points[k]);
      }
      if (table.Count == 0) table.Add(points[0]);
      return table;
    }

    /// <summary>
    /// Each 32 KB block of the Ogg data with the first sample decoded when reading starts there
    /// (block 0: sample 0). Vorbis with two modes (short and long blocks), as libvorbis writes it: an
    /// audio packet's first byte has its mode in bit 1, and a packet adds a quarter of the previous
    /// packet's block size and a quarter of its own.
    /// </summary>
    public static List<long[]> MoggBlockPoints(byte[] ogg)
    {
      var firstSample = new List<long[]>(); // { page offset, end sample of the first packet starting on it }
      int blockShort = 0, blockLong = 0, packetIndex = 0, previous = 0;
      long granule = 0, packetPage = -1;
      int firstByte = -1;
      bool inPacket = false;
      long pos = 0;
      while (pos + 27 <= ogg.Length && ogg[pos] == 'O' && ogg[pos + 1] == 'g' && ogg[pos + 2] == 'g' && ogg[pos + 3] == 'S')
      {
        int segments = ogg[pos + 26];
        long body = pos + 27 + segments;
        long at = body;
        for (int i = 0; i < segments; i++)
        {
          int length = ogg[pos + 27 + i];
          if (!inPacket)
          {
            inPacket = true;
            packetPage = pos;
            firstByte = length > 0 && at < ogg.Length ? ogg[at] : -1;
            if (packetIndex == 0 && at + 29 <= ogg.Length)
            {
              blockShort = 1 << (ogg[at + 28] & 15);
              blockLong = 1 << (ogg[at + 28] >> 4);
            }
          }
          at += length;
          if (length < 255)
          {
            // a whole packet: the three headers, then audio
            if (packetIndex >= 3 && firstByte >= 0 && (firstByte & 1) == 0)
            {
              int size = ((firstByte >> 1) & 1) != 0 ? blockLong : blockShort;
              if (previous != 0) granule += previous / 4 + size / 4;
              previous = size;
              if (firstSample.Count == 0 || firstSample[firstSample.Count - 1][0] != packetPage)
                firstSample.Add(new[] { packetPage, granule });
            }
            packetIndex++;
            inPacket = false;
          }
        }
        pos = at;
      }
      var points = new List<long[]> { new long[] { 0, 0 } };
      int j = 0;
      for (long block = MoggBlockSize; block < ogg.Length; block += MoggBlockSize)
      {
        while (j < firstSample.Count && firstSample[j][0] < block) j++;
        if (j >= firstSample.Count) break;
        points.Add(new[] { block, firstSample[j][1] });
      }
      return points;
    }
  }
}
