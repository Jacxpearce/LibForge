using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LibForge.CloneHero
{
  /// <summary>
  /// A tolerant Standard MIDI File reader that produces a <see cref="NoteChart"/>.
  /// Unlike MidiCS's reader it skips unknown meta events (e.g. port prefixes written
  /// by REAPER and Moonscraper) and decodes text as UTF-8 instead of ASCII.
  /// </summary>
  public static class MidiChartReader
  {
    public static NoteChart Read(byte[] data)
    {
      var s = new MemoryStream(data);
      if (ReadInt32BE(s) != 0x4D546864) throw new InvalidDataException("Not a MIDI file (missing MThd)");
      var headerLen = ReadInt32BE(s);
      var format = ReadUInt16BE(s);
      var numTracks = ReadUInt16BE(s);
      var division = ReadUInt16BE(s);
      s.Position = 8 + headerLen;
      if ((division & 0x8000) != 0) throw new NotSupportedException("SMPTE-timed MIDI files are not supported");
      if (format == 2) throw new NotSupportedException("MIDI format 2 is not supported");

      var chart = new NoteChart { Resolution = division };
      for (int t = 0; t < numTracks && s.Position + 8 <= s.Length; t++)
      {
        var chunkId = ReadInt32BE(s);
        var chunkLen = ReadInt32BE(s);
        var end = Math.Min(s.Length, s.Position + (uint)chunkLen);
        if (chunkId != 0x4D54726B) // not MTrk; skip unknown chunk
        {
          s.Position = end;
          t--;
          continue;
        }
        ReadTrack(s, end, chart, t);
        s.Position = end;
      }
      chart.NormalizeTempoMap();
      return chart;
    }

    static void ReadTrack(MemoryStream s, long end, NoteChart chart, int trackIndex)
    {
      var track = new NoteChart.Track("");
      var open = new Dictionary<int, Stack<NoteChart.Note>>();
      long tick = 0;
      byte runningStatus = 0;
      while (s.Position < end)
      {
        tick += ReadVarLen(s);
        if (s.Position >= end) break;
        byte status = (byte)s.ReadByte();
        if (status < 0x80)
        {
          // running status: this byte is the first data byte
          if (runningStatus == 0) throw new InvalidDataException("MIDI running status used without a previous status byte");
          s.Position--;
          status = runningStatus;
        }

        if (status == 0xFF)
        {
          var type = (byte)s.ReadByte();
          var len = (int)ReadVarLen(s);
          var data = new byte[len];
          s.Read(data, 0, len);
          switch (type)
          {
            case 0x03: // track name
              if (track.Name == "") track.Name = DecodeText(data).Trim();
              break;
            case 0x01: // text
            case 0x05: // lyric
            case 0x06: // marker
            case 0x07: // cue point
              track.Texts.Add(new NoteChart.Text
              {
                Tick = tick,
                Value = DecodeText(data),
                MetaType = (byte)(type == 0x05 ? 5 : 1)
              });
              break;
            case 0x51:
              if (len >= 3)
                chart.Tempos.Add(new NoteChart.Tempo { Tick = tick, MicrosPerQn = (uint)(data[0] << 16 | data[1] << 8 | data[2]) });
              break;
            case 0x58:
              if (len >= 2)
                chart.TimeSigs.Add(new NoteChart.TimeSig { Tick = tick, Numerator = data[0], DenominatorPow = data[1] });
              break;
            case 0x2F:
              s.Position = end;
              break;
              // everything else (sequence number, port prefix, key signature, ...) is ignored
          }
          continue;
        }
        if (status == 0xF0 || status == 0xF7)
        {
          var len = (int)ReadVarLen(s);
          var data = new byte[len];
          s.Read(data, 0, len);
          track.Sysexes.Add(new NoteChart.Sysex { Tick = tick, Data = data });
          // sysex cancels running status
          runningStatus = 0;
          continue;
        }

        runningStatus = status;
        var kind = status & 0xF0;
        var channel = (byte)(status & 0x0F);
        switch (kind)
        {
          case 0x80:
          case 0x90:
            {
              var key = (byte)s.ReadByte();
              var vel = (byte)s.ReadByte();
              var id = channel << 8 | key;
              if (kind == 0x90 && vel > 0)
              {
                if (!open.TryGetValue(id, out var stack))
                  open[id] = stack = new Stack<NoteChart.Note>();
                var note = new NoteChart.Note { Tick = tick, Key = key, Velocity = vel, Channel = channel };
                stack.Push(note);
                track.Notes.Add(note);
              }
              else if (open.TryGetValue(id, out var openNotes) && openNotes.Count > 0)
              {
                var note = openNotes.Pop();
                note.Length = tick - note.Tick;
              }
            }
            break;
          case 0xA0:
          case 0xB0:
          case 0xE0:
            s.Position += 2;
            break;
          case 0xC0:
          case 0xD0:
            s.Position += 1;
            break;
        }
      }
      // close any notes left hanging at the end of the track
      foreach (var stack in open.Values)
        foreach (var n in stack)
          n.Length = Math.Max(1, tick - n.Tick);

      // The first track of a format 1 file is the tempo map; keep it only if it has content of its own
      if (trackIndex == 0 && track.Notes.Count == 0 && track.Texts.Count == 0)
        return;
      chart.Tracks.Add(track);
    }

    static string DecodeText(byte[] data)
    {
      try
      {
        return new UTF8Encoding(false, true).GetString(data);
      }
      catch (DecoderFallbackException)
      {
        return Encoding.GetEncoding(1252).GetString(data);
      }
    }

    static long ReadVarLen(Stream s)
    {
      long value = 0;
      for (int i = 0; i < 4; i++)
      {
        var b = s.ReadByte();
        if (b < 0) return value;
        value = (value << 7) | (uint)(b & 0x7F);
        if ((b & 0x80) == 0) break;
      }
      return value;
    }

    static int ReadInt32BE(Stream s)
    {
      return s.ReadByte() << 24 | s.ReadByte() << 16 | s.ReadByte() << 8 | s.ReadByte();
    }

    static ushort ReadUInt16BE(Stream s)
    {
      return (ushort)(s.ReadByte() << 8 | s.ReadByte());
    }
  }
}
