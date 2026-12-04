using System;
using System.Collections.Generic;
using System.IO;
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
        var table = MakeMoggTable(pages, frames);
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

    static long EncodeOgg(IList<AudioStem> stems, int totalChannels, int sampleRate, Stream output, float quality, List<long[]> pages, Action<string> log)
    {
      var info = VorbisInfo.InitVariableBitRate(totalChannels, sampleRate, quality);
      var oggStream = new OggStream(new Random().Next());
      var comments = new Comments();
      comments.AddTag("ENCODER", "LibForge");
      oggStream.PacketIn(HeaderPacketBuilder.BuildInfoPacket(info));
      oggStream.PacketIn(HeaderPacketBuilder.BuildCommentsPacket(comments));
      oggStream.PacketIn(HeaderPacketBuilder.BuildBooksPacket(info));
      FlushPages(oggStream, output, true, pages);

      var state = ProcessingState.Create(info);
      var channelData = new float[totalChannels][];
      for (int c = 0; c < totalChannels; c++) channelData[c] = new float[ChunkFrames];
      var stemBuffer = new float[ChunkFrames * 2];
      var finished = new bool[stems.Count];
      long totalFrames = 0;
      long nextLog = sampleRate * 60L;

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
          for (int f = 0; f < ChunkFrames; f++)
          {
            // keep the mix from clipping hard when stems sum above full scale
            var v = channelData[c][f];
            if (v > 1f) channelData[c][f] = 1f;
            else if (v < -1f) channelData[c][f] = -1f;
          }
        // Always write whole chunks (the tail is padded with silence)
        state.WriteData(channelData, ChunkFrames, 0);
        totalFrames += ChunkFrames;
        while (!oggStream.Finished && state.PacketOut(out OggPacket packet))
        {
          oggStream.PacketIn(packet);
          FlushPages(oggStream, output, false, pages);
        }
        if (totalFrames >= nextLog)
        {
          log?.Invoke($"  encoded {totalFrames / sampleRate / 60}:{(totalFrames / sampleRate % 60):00} of audio");
          nextLog += sampleRate * 60L;
        }
      }
      state.WriteEndOfStream();
      while (!oggStream.Finished && state.PacketOut(out OggPacket packet))
      {
        oggStream.PacketIn(packet);
        FlushPages(oggStream, output, false, pages);
      }
      FlushPages(oggStream, output, true, pages);
      return totalFrames;
    }

    static void FlushPages(OggStream oggStream, Stream output, bool force, List<long[]> pages)
    {
      while (oggStream.PageOut(out OggPage page, force))
      {
        var granule = BitConverter.ToInt64(page.Header, 6);
        pages.Add(new[] { output.Position, granule });
        output.Write(page.Header, 0, page.Header.Length);
        output.Write(page.Body, 0, page.Body.Length);
      }
    }

    /// <summary>
    /// Builds the mogg seek table: for every 20000 samples, the byte offset (relative to
    /// the Ogg data) of a page that starts at or before that sample. Same scheme as Onyx.
    /// </summary>
    static List<long[]> MakeMoggTable(List<long[]> pages, long audioFrames)
    {
      // candidate points: (page start offset, sample position at the start of that page)
      var points = new List<long[]>();
      long lastGranule = 0;
      foreach (var p in pages)
      {
        points.Add(new[] { p[0], lastGranule });
        if (p[1] > 0) lastGranule = p[1];
      }
      var table = new List<long[]>();
      var prev = new long[] { 0, 0 };
      int idx = 0;
      for (long cur = 0; cur < audioFrames; cur += MoggBufferSize)
      {
        if (cur == 0)
        {
          // sample 0 always maps to the very start of the Ogg data, headers included
          table.Add(new long[] { 0, 0 });
          continue;
        }
        while (idx < points.Count && points[idx][1] <= cur)
        {
          prev = points[idx];
          idx++;
        }
        table.Add(prev);
      }
      if (table.Count == 0) table.Add(prev);
      return table;
    }
  }
}
