using System;
using System.Collections.Generic;
using System.Linq;
using MidiCS;
using MidiCS.Events;

namespace LibForge.CloneHero
{
  /// <summary>
  /// An editable, absolute-tick representation of a MIDI chart. Notes are stored
  /// as (start, length) pairs rather than separate on/off events, which makes the
  /// Clone Hero → Rock Band fix-ups much simpler. Converts to a MidiCS MidiFile.
  /// </summary>
  public class NoteChart
  {
    public class Note
    {
      public long Tick;
      public long Length;
      public byte Key;
      public byte Velocity = 100;
      public byte Channel;
      public long End => Tick + Length;
      public Note Clone() => (Note)MemberwiseClone();
    }

    public class Text
    {
      public long Tick;
      public string Value;
      /// <summary>MIDI meta type: 1 = text event, 5 = lyric.</summary>
      public byte MetaType = 1;
    }

    public class Sysex
    {
      public long Tick;
      public byte[] Data;
    }

    public class Track
    {
      public string Name;
      public List<Note> Notes = new List<Note>();
      public List<Text> Texts = new List<Text>();
      public List<Sysex> Sysexes = new List<Sysex>();

      public Track(string name) { Name = name; }

      public long LastTick
      {
        get
        {
          long last = 0;
          foreach (var n in Notes) last = Math.Max(last, n.End);
          foreach (var t in Texts) last = Math.Max(last, t.Tick);
          foreach (var s in Sysexes) last = Math.Max(last, s.Tick);
          return last;
        }
      }

      public void AddNote(long tick, long length, byte key, byte velocity = 100)
      {
        Notes.Add(new Note { Tick = tick, Length = length, Key = key, Velocity = velocity });
      }

      public void AddText(long tick, string text, byte metaType = 1)
      {
        Texts.Add(new Text { Tick = tick, Value = text, MetaType = metaType });
      }
    }

    public class Tempo
    {
      public long Tick;
      public uint MicrosPerQn;
    }

    public class TimeSig
    {
      public long Tick;
      public byte Numerator;
      /// <summary>Denominator as a power of two (2 = quarter note), like in MIDI.</summary>
      public byte DenominatorPow;
      public int Denominator => 1 << DenominatorPow;
    }

    public int Resolution;
    public List<Tempo> Tempos = new List<Tempo>();
    public List<TimeSig> TimeSigs = new List<TimeSig>();
    public List<Track> Tracks = new List<Track>();

    public Track GetTrack(string name) => Tracks.FirstOrDefault(t => t.Name == name);

    public Track GetOrAddTrack(string name)
    {
      var t = GetTrack(name);
      if (t == null)
      {
        t = new Track(name);
        Tracks.Add(t);
      }
      return t;
    }

    public long LastTick => Tracks.Select(t => t.LastTick).DefaultIfEmpty(0).Max();

    /// <summary>
    /// Rescales every tick to a new resolution (Rock Band requires 480).
    /// </summary>
    public void Rescale(int newResolution)
    {
      if (newResolution == Resolution) return;
      long Scale(long t) => (long)Math.Round(t * (double)newResolution / Resolution);
      foreach (var t in Tempos) t.Tick = Scale(t.Tick);
      foreach (var t in TimeSigs) t.Tick = Scale(t.Tick);
      foreach (var track in Tracks)
      {
        foreach (var n in track.Notes)
        {
          var end = Scale(n.End);
          n.Tick = Scale(n.Tick);
          n.Length = Math.Max(1, end - n.Tick);
        }
        foreach (var x in track.Texts) x.Tick = Scale(x.Tick);
        foreach (var x in track.Sysexes) x.Tick = Scale(x.Tick);
      }
      Resolution = newResolution;
    }

    /// <summary>Ensures there is a tempo and time signature at tick 0, and sorts the maps.</summary>
    public void NormalizeTempoMap()
    {
      Tempos = Tempos.GroupBy(t => t.Tick).Select(g => g.Last()).OrderBy(t => t.Tick).ToList();
      TimeSigs = TimeSigs.GroupBy(t => t.Tick).Select(g => g.Last()).OrderBy(t => t.Tick).ToList();
      if (Tempos.Count == 0 || Tempos[0].Tick != 0)
        Tempos.Insert(0, new Tempo { Tick = 0, MicrosPerQn = Tempos.Count > 0 ? Tempos[0].MicrosPerQn : 500000 });
      if (TimeSigs.Count == 0 || TimeSigs[0].Tick != 0)
        TimeSigs.Insert(0, new TimeSig { Tick = 0, Numerator = 4, DenominatorPow = 2 });
      foreach (var ts in TimeSigs)
      {
        if (ts.Numerator == 0) ts.Numerator = 4;
        if (ts.DenominatorPow > 6) ts.DenominatorPow = 2;
      }
    }

    /// <summary>Converts a tick to seconds using the tempo map.</summary>
    public double TickToSeconds(long tick)
    {
      double seconds = 0;
      long lastTick = 0;
      double usPerQn = 500000;
      foreach (var t in Tempos)
      {
        if (t.Tick > tick) break;
        seconds += (t.Tick - lastTick) / (double)Resolution * usPerQn / 1e6;
        lastTick = t.Tick;
        usPerQn = t.MicrosPerQn;
      }
      seconds += (tick - lastTick) / (double)Resolution * usPerQn / 1e6;
      return seconds;
    }

    /// <summary>
    /// Builds a MidiCS MidiFile. The first track is the tempo map.
    /// Within a tick, note-offs are written before note-ons so back-to-back notes work.
    /// </summary>
    public MidiFile ToMidiFile(string tempoTrackName = "")
    {
      var tracks = new List<MidiTrack>();
      var tempoEvents = new List<KeyValuePair<long, IMidiMessage>>();
      tempoEvents.Add(new KeyValuePair<long, IMidiMessage>(0, new TrackName(0, tempoTrackName)));
      foreach (var ts in TimeSigs)
        tempoEvents.Add(new KeyValuePair<long, IMidiMessage>(ts.Tick, new TimeSignature(0, ts.Numerator, ts.DenominatorPow, 24, 8)));
      foreach (var t in Tempos)
        tempoEvents.Add(new KeyValuePair<long, IMidiMessage>(t.Tick, new TempoEvent(0, t.MicrosPerQn)));
      tracks.Add(BuildTrack(tempoTrackName, tempoEvents));

      foreach (var track in Tracks)
      {
        var events = new List<KeyValuePair<long, IMidiMessage>>();
        // Order key within a tick: track name, then note offs, then texts/sysex, then note ons
        var ordered = new List<Tuple<long, int, IMidiMessage>>();
        ordered.Add(Tuple.Create(0L, 0, (IMidiMessage)new TrackName(0, track.Name)));
        foreach (var n in track.Notes)
        {
          ordered.Add(Tuple.Create(n.Tick, 3, (IMidiMessage)new NoteOnEvent(0, n.Channel, n.Key, Math.Max((byte)1, n.Velocity))));
          ordered.Add(Tuple.Create(n.End, 1, (IMidiMessage)new NoteOffEvent(0, n.Channel, n.Key, 0)));
        }
        foreach (var t in track.Texts)
        {
          IMidiMessage msg = t.MetaType == 5
            ? (IMidiMessage)new Lyric(0, t.Value)
            : new TextEvent(0, t.Value);
          ordered.Add(Tuple.Create(t.Tick, 2, msg));
        }
        // Sysex events are intentionally not written: the RB4 midi resource writer can't store them.
        foreach (var o in ordered.OrderBy(x => x.Item1).ThenBy(x => x.Item2))
          events.Add(new KeyValuePair<long, IMidiMessage>(o.Item1, o.Item3));
        tracks.Add(BuildTrack(track.Name, events));
      }
      return new MidiFile(MidiFormat.MultiTrack, tracks, (ushort)Resolution);
    }

    static MidiTrack BuildTrack(string name, List<KeyValuePair<long, IMidiMessage>> absolute)
    {
      // Stable sort by tick (the input is already in the desired order within a tick)
      var sorted = absolute.Select((kv, i) => new { kv, i }).OrderBy(x => x.kv.Key).ThenBy(x => x.i).Select(x => x.kv).ToList();
      var messages = new List<IMidiMessage>(sorted.Count + 1);
      long last = 0;
      foreach (var kv in sorted)
      {
        var delta = (uint)(kv.Key - last);
        last = kv.Key;
        messages.Add(WithDelta(kv.Value, delta));
      }
      messages.Add(new EndOfTrackEvent(0));
      return new MidiTrack(messages, last, name);
    }

    static IMidiMessage WithDelta(IMidiMessage m, uint delta)
    {
      switch (m)
      {
        case NoteOnEvent e: return new NoteOnEvent(delta, e.Channel, e.Key, e.Velocity);
        case NoteOffEvent e: return new NoteOffEvent(delta, e.Channel, e.Key, e.Velocity);
        case TrackName e: return new TrackName(delta, e.Text);
        case TextEvent e: return new TextEvent(delta, e.Text);
        case Lyric e: return new Lyric(delta, e.Text);
        case TempoEvent e: return new TempoEvent(delta, e.MicrosPerQn);
        case TimeSignature e: return new TimeSignature(delta, e.Numerator, e.Denominator, e.ClocksPerTick, e.ThirtySecondNotesPer24Clocks);
        case SysexEvent e: return new SysexEvent(delta, e.Data);
        default: throw new NotSupportedException(m.GetType().Name);
      }
    }
  }
}
