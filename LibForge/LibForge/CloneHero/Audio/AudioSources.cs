using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LibForge.CloneHero.Audio
{
  /// <summary>
  /// A stream of interleaved floating-point PCM audio.
  /// </summary>
  public interface IAudioSource : IDisposable
  {
    int Channels { get; }
    int SampleRate { get; }
    /// <summary>
    /// Reads up to <paramref name="frames"/> frames (one sample per channel) of interleaved audio.
    /// Returns the number of frames read; 0 means the end of the stream.
    /// </summary>
    int Read(float[] buffer, int offset, int frames);
  }

  public static class AudioDecoder
  {
    /// <summary>
    /// Opens an audio file by sniffing its contents (Ogg Vorbis, Ogg Opus, MP3 or WAV).
    /// </summary>
    public static IAudioSource Open(byte[] data, string nameForErrors)
    {
      if (data.Length >= 4 && data[0] == 'O' && data[1] == 'g' && data[2] == 'g' && data[3] == 'S')
      {
        if (OggPacketReader.FirstPacketStartsWith(data, "OpusHead"))
          return new OpusSource(new MemoryStream(data));
        return new VorbisSource(new MemoryStream(data));
      }
      if (data.Length >= 12 && data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F'
        && data[8] == 'W' && data[9] == 'A' && data[10] == 'V' && data[11] == 'E')
        return new WavSource(new MemoryStream(data));
      if (data.Length >= 3 && ((data[0] == 'I' && data[1] == 'D' && data[2] == '3') || (data[0] == 0xFF && (data[1] & 0xE0) == 0xE0)))
        return new Mp3Source(new MemoryStream(data));
      var ext = Path.GetExtension(nameForErrors).ToLowerInvariant();
      if (ext == ".mp3") return new Mp3Source(new MemoryStream(data));
      throw new NotSupportedException($"Unrecognized audio format in {nameForErrors}");
    }
  }

  /// <summary>Reads exactly the requested number of frames from a float-sample decoder.</summary>
  abstract class FloatDecoderSource : IAudioSource
  {
    public abstract int Channels { get; }
    public abstract int SampleRate { get; }
    protected abstract int ReadFloats(float[] buffer, int offset, int count);
    public abstract void Dispose();

    public int Read(float[] buffer, int offset, int frames)
    {
      var want = frames * Channels;
      var got = 0;
      while (got < want)
      {
        var n = ReadFloats(buffer, offset + got, want - got);
        if (n <= 0) break;
        got += n;
      }
      return got / Channels;
    }
  }

  class VorbisSource : FloatDecoderSource
  {
    readonly NVorbis.VorbisReader reader;
    public VorbisSource(Stream s) { reader = new NVorbis.VorbisReader(s, true); }
    public override int Channels => reader.Channels;
    public override int SampleRate => reader.SampleRate;
    protected override int ReadFloats(float[] buffer, int offset, int count) => reader.ReadSamples(buffer, offset, count);
    public override void Dispose() => reader.Dispose();
  }

  class Mp3Source : FloatDecoderSource
  {
    readonly NLayer.MpegFile mpeg;
    public Mp3Source(Stream s) { mpeg = new NLayer.MpegFile(s); }
    public override int Channels => mpeg.Channels;
    public override int SampleRate => mpeg.SampleRate;
    protected override int ReadFloats(float[] buffer, int offset, int count) => mpeg.ReadSamples(buffer, offset, count);
    public override void Dispose() => mpeg.Dispose();
  }

  /// <summary>
  /// Ogg Opus decoder (mono/stereo, channel mapping family 0) using Concentus.
  /// Opus always decodes at 48 kHz.
  /// </summary>
  class OpusSource : IAudioSource
  {
    readonly OggPacketReader packets;
    readonly Concentus.IOpusDecoder decoder;
    readonly int channels;
    int preSkip;
    float[] pending = new float[0];
    int pendingPos;

    public OpusSource(Stream s)
    {
      packets = new OggPacketReader(s);
      var head = packets.NextPacket();
      if (head == null || head.Length < 19 || System.Text.Encoding.ASCII.GetString(head, 0, 8) != "OpusHead")
        throw new InvalidDataException("Invalid Opus stream");
      channels = head[9];
      preSkip = head[10] | head[11] << 8;
      var mappingFamily = head[18];
      if (mappingFamily != 0 || channels < 1 || channels > 2)
        throw new NotSupportedException("Only mono and stereo Opus files are supported");
      packets.NextPacket(); // OpusTags
      decoder = Concentus.OpusCodecFactory.CreateDecoder(48000, channels);
    }

    public int Channels => channels;
    public int SampleRate => 48000;

    public int Read(float[] buffer, int offset, int frames)
    {
      var want = frames * channels;
      var got = 0;
      var decodeBuf = new float[5760 * channels];
      while (got < want)
      {
        if (pendingPos >= pending.Length)
        {
          var packet = packets.NextPacket();
          if (packet == null) break;
          if (packet.Length == 0) continue;
          var samples = decoder.Decode(new ReadOnlySpan<byte>(packet), new Span<float>(decodeBuf), 5760, false);
          if (samples <= 0) continue;
          var floats = samples * channels;
          var skip = Math.Min(preSkip * channels, floats);
          preSkip -= skip / channels;
          pending = new float[floats - skip];
          Array.Copy(decodeBuf, skip, pending, 0, pending.Length);
          pendingPos = 0;
          continue;
        }
        var n = Math.Min(want - got, pending.Length - pendingPos);
        Array.Copy(pending, pendingPos, buffer, offset + got, n);
        pendingPos += n;
        got += n;
      }
      return got / channels;
    }

    public void Dispose() => decoder.Dispose();
  }

  /// <summary>RIFF WAVE reader supporting 8/16/24/32-bit PCM and 32/64-bit float.</summary>
  class WavSource : IAudioSource
  {
    readonly BinaryReader br;
    readonly int channels, sampleRate, bits;
    readonly bool isFloat;
    long remaining;

    public WavSource(Stream s)
    {
      br = new BinaryReader(s);
      s.Position = 12;
      int format = 1;
      bool gotFmt = false;
      while (s.Position + 8 <= s.Length)
      {
        var id = new string(br.ReadChars(4));
        var len = br.ReadUInt32();
        var next = s.Position + len + (len & 1);
        if (id == "fmt ")
        {
          format = br.ReadUInt16();
          channels = br.ReadUInt16();
          sampleRate = br.ReadInt32();
          br.ReadInt32(); // byte rate
          br.ReadUInt16(); // block align
          bits = br.ReadUInt16();
          if (format == 0xFFFE && len >= 40)
          {
            br.ReadUInt16(); // cbSize
            br.ReadUInt16(); // valid bits
            br.ReadUInt32(); // channel mask
            format = br.ReadUInt16(); // sub-format GUID starts with the format code
          }
          gotFmt = true;
        }
        else if (id == "data")
        {
          if (!gotFmt) throw new InvalidDataException("WAV data chunk before fmt chunk");
          remaining = Math.Min(len, s.Length - s.Position);
          break;
        }
        s.Position = next;
      }
      if (!gotFmt) throw new InvalidDataException("WAV file has no fmt chunk");
      isFloat = format == 3;
      if (!isFloat && format != 1) throw new NotSupportedException($"Unsupported WAV format code {format}");
    }

    public int Channels => channels;
    public int SampleRate => sampleRate;

    public int Read(float[] buffer, int offset, int frames)
    {
      var bytesPerSample = bits / 8;
      var framesAvailable = (int)Math.Min(frames, remaining / (bytesPerSample * channels));
      for (int i = 0; i < framesAvailable * channels; i++)
      {
        float v;
        if (isFloat)
          v = bits == 64 ? (float)br.ReadDouble() : br.ReadSingle();
        else
        {
          switch (bits)
          {
            case 8: v = (br.ReadByte() - 128) / 128f; break;
            case 16: v = br.ReadInt16() / 32768f; break;
            case 24:
              {
                int b0 = br.ReadByte(), b1 = br.ReadByte(), b2 = (sbyte)br.ReadByte();
                v = (b0 | b1 << 8 | b2 << 16) / 8388608f;
                break;
              }
            case 32: v = br.ReadInt32() / 2147483648f; break;
            default: throw new NotSupportedException($"Unsupported WAV bit depth {bits}");
          }
        }
        buffer[offset + i] = v;
      }
      remaining -= (long)framesAvailable * bytesPerSample * channels;
      return framesAvailable;
    }

    public void Dispose() => br.Dispose();
  }

  /// <summary>Stereo silence that ends at once: the mogg writer pads an ended stem with silence
  /// to the end of the song.</summary>
  class SilentSource : IAudioSource
  {
    public SilentSource(int sampleRate) { SampleRate = sampleRate; }
    public int Channels => 2;
    public int SampleRate { get; }
    public int Read(float[] buffer, int offset, int frames) => 0;
    public void Dispose() { }
  }

  /// <summary>Converts any channel count to stereo.</summary>
  class StereoSource : IAudioSource
  {
    readonly IAudioSource src;
    float[] tmp = new float[0];
    public StereoSource(IAudioSource src) { this.src = src; }
    public int Channels => 2;
    public int SampleRate => src.SampleRate;

    public int Read(float[] buffer, int offset, int frames)
    {
      var ch = src.Channels;
      if (ch == 2) return src.Read(buffer, offset, frames);
      if (tmp.Length < frames * ch) tmp = new float[frames * ch];
      var n = src.Read(tmp, 0, frames);
      for (int i = 0; i < n; i++)
      {
        float l, r;
        if (ch == 1)
        {
          l = r = tmp[i];
        }
        else
        {
          // fold extra channels: even channels left, odd channels right
          l = 0; r = 0;
          for (int c = 0; c < ch; c++)
          {
            if ((c & 1) == 0) l += tmp[i * ch + c];
            else r += tmp[i * ch + c];
          }
          var scale = 2f / ch;
          l *= scale; r *= scale;
        }
        buffer[offset + 2 * i] = l;
        buffer[offset + 2 * i + 1] = r;
      }
      return n;
    }

    public void Dispose() => src.Dispose();
  }

  /// <summary>Linear-interpolation resampler for stereo streams.</summary>
  class ResampleSource : IAudioSource
  {
    readonly IAudioSource src;
    readonly int outRate;
    readonly double step;
    double position; // fractional index into the current source block, in frames
    float[] block = new float[0];
    int blockFrames;
    float prevL, prevR;
    bool started, ended;

    public ResampleSource(IAudioSource src, int outRate)
    {
      if (src.Channels != 2) throw new ArgumentException("Resampler expects stereo input");
      this.src = src;
      this.outRate = outRate;
      step = src.SampleRate / (double)outRate;
    }

    public int Channels => 2;
    public int SampleRate => outRate;

    bool Fill()
    {
      if (ended) return false;
      if (block.Length < 8192) block = new float[8192];
      if (started && blockFrames > 0)
      {
        prevL = block[(blockFrames - 1) * 2];
        prevR = block[(blockFrames - 1) * 2 + 1];
      }
      var n = src.Read(block, 0, 4096);
      if (n == 0) { ended = true; return false; }
      if (!started)
      {
        prevL = block[0];
        prevR = block[1];
        started = true;
      }
      position -= blockFrames;
      blockFrames = n;
      return true;
    }

    float Sample(int index, int channel)
    {
      if (index < 0) return channel == 0 ? prevL : prevR;
      return block[index * 2 + channel];
    }

    public int Read(float[] buffer, int offset, int frames)
    {
      int produced = 0;
      while (produced < frames)
      {
        var i0 = (int)Math.Floor(position) - 1;
        // need samples i0 and i0 + 1 in the current block (index -1 is the previous block's last sample)
        if (!started || i0 + 1 >= blockFrames)
        {
          if (!Fill()) break;
          continue;
        }
        var frac = (float)(position - Math.Floor(position));
        for (int c = 0; c < 2; c++)
        {
          var a = Sample(i0, c);
          var b = Sample(i0 + 1, c);
          buffer[offset + produced * 2 + c] = a + (b - a) * frac;
        }
        produced++;
        position += step;
      }
      return produced;
    }

    public void Dispose() => src.Dispose();
  }

  /// <summary>Pads the start with silence (positive frames) or skips audio (negative frames).</summary>
  class OffsetSource : IAudioSource
  {
    readonly IAudioSource src;
    long padFrames;
    long skipFrames;

    public OffsetSource(IAudioSource src, long offsetFrames)
    {
      this.src = src;
      if (offsetFrames > 0) padFrames = offsetFrames;
      else skipFrames = -offsetFrames;
    }

    public int Channels => src.Channels;
    public int SampleRate => src.SampleRate;

    public int Read(float[] buffer, int offset, int frames)
    {
      while (skipFrames > 0)
      {
        var tmp = new float[4096 * Channels];
        var n = src.Read(tmp, 0, (int)Math.Min(4096, skipFrames));
        if (n == 0) { skipFrames = 0; return 0; }
        skipFrames -= n;
      }
      if (padFrames > 0)
      {
        var n = (int)Math.Min(frames, padFrames);
        Array.Clear(buffer, offset, n * Channels);
        padFrames -= n;
        return n;
      }
      return src.Read(buffer, offset, frames);
    }

    public void Dispose() => src.Dispose();
  }

  /// <summary>Sums several stereo sources at the same sample rate.</summary>
  class MixSource : IAudioSource
  {
    readonly List<IAudioSource> sources;
    readonly bool[] done;
    float[] tmp = new float[0];

    public MixSource(IEnumerable<IAudioSource> sources)
    {
      this.sources = sources.ToList();
      done = new bool[this.sources.Count];
    }

    public int Channels => 2;
    public int SampleRate => sources[0].SampleRate;

    public int Read(float[] buffer, int offset, int frames)
    {
      if (tmp.Length < frames * 2) tmp = new float[frames * 2];
      Array.Clear(buffer, offset, frames * 2);
      int max = 0;
      for (int s = 0; s < sources.Count; s++)
      {
        if (done[s]) continue;
        int got = 0;
        while (got < frames)
        {
          var n = sources[s].Read(tmp, got * 2, frames - got);
          if (n == 0) { done[s] = true; break; }
          got += n;
        }
        for (int i = 0; i < got * 2; i++)
          buffer[offset + i] += tmp[i];
        max = Math.Max(max, got);
      }
      return max;
    }

    public void Dispose()
    {
      foreach (var s in sources) s.Dispose();
    }
  }
}
