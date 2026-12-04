using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace LibForge.CloneHero
{
  /// <summary>
  /// Reads a Clone Hero / Moonscraper ".chart" file and converts it into a
  /// <see cref="NoteChart"/> laid out like a Rock Band MIDI (PART GUITAR etc.,
  /// note 96-100 for expert gems, explicit HOPO markers, 116 for overdrive).
  /// Spec: https://github.com/TheNathannator/GuitarGame_ChartFormats/blob/main/doc/FileFormats/.chart/Core%20Infrastructure.md
  /// </summary>
  public class ChartFileReader
  {
    public NoteChart Chart { get; private set; }
    /// <summary>Key/value pairs from the [Song] section (Name, Artist, Offset, ...).</summary>
    public Dictionary<string, string> SongSection { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    readonly Action<string> warn;
    readonly int? hopoFrequency480;
    readonly bool eighthNoteHopo;

    class RawEvent
    {
      public long Tick;
      public string Type;   // N, S, E, B, TS, A
      public string[] Args;
    }

    static readonly string[] Difficulties = { "Easy", "Medium", "Hard", "Expert" };
    static readonly byte[] DifficultyBase = { 60, 72, 84, 96 };

    public ChartFileReader(Action<string> warn, int? hopoFrequency480 = null, bool eighthNoteHopo = false)
    {
      this.warn = warn ?? (_ => { });
      this.hopoFrequency480 = hopoFrequency480;
      this.eighthNoteHopo = eighthNoteHopo;
    }

    public NoteChart Read(string text)
    {
      var sections = ParseSections(text);
      if (sections.TryGetValue("Song", out var songLines))
      {
        foreach (var line in songLines)
        {
          var eq = line.IndexOf('=');
          if (eq <= 0) continue;
          SongSection[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim().Trim('"');
        }
      }
      var resolution = 192;
      if (SongSection.TryGetValue("Resolution", out var res) && int.TryParse(res, out var r) && r > 0)
        resolution = r;

      Chart = new NoteChart { Resolution = resolution };

      if (sections.TryGetValue("SyncTrack", out var syncLines))
        ReadSyncTrack(ParseEvents(syncLines));
      Chart.NormalizeTempoMap();

      if (sections.TryGetValue("Events", out var eventLines))
        ReadGlobalEvents(ParseEvents(eventLines));

      ReadInstrument(sections, "Single", "PART GUITAR", false);
      ReadInstrument(sections, "DoubleBass", "PART BASS", false);
      ReadInstrument(sections, "DoubleRhythm", "PART RHYTHM", false);
      ReadInstrument(sections, "DoubleGuitar", "PART GUITAR COOP", false);
      ReadInstrument(sections, "Keyboard", "PART KEYS", false);
      ReadInstrument(sections, "Drums", "PART DRUMS", true);
      foreach (var ghl in new[] { "GHLGuitar", "GHLBass", "GHLRhythm", "GHLCoop" })
      {
        if (Difficulties.Any(d => sections.ContainsKey(d + ghl)))
          warn($"Skipping 6-fret part \"{ghl}\": Rock Band 4 has no 6-fret instrument.");
      }
      return Chart;
    }

    static Dictionary<string, List<string>> ParseSections(string text)
    {
      var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
      List<string> current = null;
      foreach (var raw in text.Split('\n'))
      {
        var line = raw.Trim();
        if (line.Length == 0) continue;
        if (line.StartsWith("[") && line.EndsWith("]"))
        {
          var name = line.Substring(1, line.Length - 2).Trim();
          current = new List<string>();
          result[name] = current;
          continue;
        }
        if (line == "{" || line == "}") continue;
        current?.Add(line);
      }
      return result;
    }

    static readonly Regex EventLine = new Regex(@"^\s*(\d+)\s*=\s*(\w+)\s*(.*)$");

    static List<RawEvent> ParseEvents(List<string> lines)
    {
      var events = new List<RawEvent>();
      foreach (var line in lines)
      {
        var m = EventLine.Match(line);
        if (!m.Success) continue;
        var rest = m.Groups[3].Value.Trim();
        string[] args;
        if (m.Groups[2].Value == "E")
          args = new[] { rest.Trim('"') }; // text events keep spaces
        else
          args = rest.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        events.Add(new RawEvent
        {
          Tick = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture),
          Type = m.Groups[2].Value,
          Args = args
        });
      }
      return events.OrderBy(e => e.Tick).ToList();
    }

    static long Arg(RawEvent e, int i, long fallback = 0)
    {
      if (e.Args.Length > i && long.TryParse(e.Args[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
        return v;
      return fallback;
    }

    void ReadSyncTrack(List<RawEvent> events)
    {
      foreach (var e in events)
      {
        switch (e.Type)
        {
          case "B":
            var milliBpm = Arg(e, 0, 120000);
            if (milliBpm <= 0) continue;
            Chart.Tempos.Add(new NoteChart.Tempo
            {
              Tick = e.Tick,
              MicrosPerQn = (uint)Math.Round(60_000_000_000.0 / milliBpm)
            });
            break;
          case "TS":
            Chart.TimeSigs.Add(new NoteChart.TimeSig
            {
              Tick = e.Tick,
              Numerator = (byte)Math.Max(1, Math.Min(255, Arg(e, 0, 4))),
              DenominatorPow = (byte)Math.Max(0, Math.Min(6, Arg(e, 1, 2)))
            });
            break;
        }
      }
    }

    void ReadGlobalEvents(List<RawEvent> events)
    {
      var eventsTrack = Chart.GetOrAddTrack("EVENTS");
      bool sawLyrics = false;
      foreach (var e in events.Where(x => x.Type == "E"))
      {
        var text = e.Args[0];
        if (text.StartsWith("section ", StringComparison.OrdinalIgnoreCase))
        {
          eventsTrack.AddText(e.Tick, "[section " + text.Substring(8).Trim() + "]");
        }
        else if (text.StartsWith("lyric", StringComparison.OrdinalIgnoreCase)
          || text.StartsWith("phrase_", StringComparison.OrdinalIgnoreCase))
        {
          sawLyrics = true;
        }
        else if (text.Equals("end", StringComparison.OrdinalIgnoreCase))
        {
          eventsTrack.AddText(e.Tick, "[end]");
        }
        else if (text.StartsWith("["))
        {
          eventsTrack.AddText(e.Tick, text);
        }
      }
      if (sawLyrics)
        warn("The .chart has lyrics but no vocal pitches, so no vocal part can be made from it.");
    }

    class ChordInfo
    {
      public long Tick;
      public Dictionary<int, long> Frets = new Dictionary<int, long>(); // fret -> sustain length
      public bool Open;
      public long OpenLength;
      public bool Forced;
      public bool Tap;
      public bool IsChord => Frets.Count + (Open ? 1 : 0) > 1;
    }

    void ReadInstrument(Dictionary<string, List<string>> sections, string instrument, string trackName, bool drums)
    {
      var present = Difficulties.Where(d => sections.ContainsKey(d + instrument)).ToList();
      if (present.Count == 0) return;
      var track = Chart.GetOrAddTrack(trackName);
      // Overdrive, solos and drum lanes come from the highest difficulty present
      var primary = present.Last();
      for (int d = 0; d < Difficulties.Length; d++)
      {
        if (!sections.TryGetValue(Difficulties[d] + instrument, out var lines)) continue;
        var events = ParseEvents(lines);
        var isPrimary = Difficulties[d] == primary;
        if (drums)
          ReadDrumDifficulty(track, events, d);
        else
          ReadGuitarDifficulty(track, events, d, trackName);
        if (isPrimary)
          ReadPhrases(track, events, drums);
      }
    }

    void ReadPhrases(NoteChart.Track track, List<RawEvent> events, bool drums)
    {
      long? soloStart = null;
      foreach (var e in events)
      {
        if (e.Type == "S")
        {
          var type = Arg(e, 0);
          var len = Math.Max(1, Arg(e, 1));
          if (type == 2) track.AddNote(e.Tick, len, 116);
          else if (drums && type == 64)
          {
            for (byte k = 120; k <= 124; k++) track.AddNote(e.Tick, len, k);
          }
          else if (drums && type == 65) track.AddNote(e.Tick, len, 126);
          else if (drums && type == 66) track.AddNote(e.Tick, len, 127);
        }
        else if (e.Type == "E")
        {
          var text = e.Args[0].Trim();
          if (text == "solo") soloStart = e.Tick;
          else if (text == "soloend" && soloStart.HasValue)
          {
            track.AddNote(soloStart.Value, Math.Max(1, e.Tick - soloStart.Value), 103);
            soloStart = null;
          }
        }
      }
    }

    long HopoThresholdTicks()
    {
      var res = Chart.Resolution;
      if (hopoFrequency480.HasValue) return (long)Math.Round(hopoFrequency480.Value * res / 480.0);
      if (eighthNoteHopo) return res / 2 + 1;
      return (long)Math.Round(65.0 * res / 192.0);
    }

    void ReadGuitarDifficulty(NoteChart.Track track, List<RawEvent> events, int diff, string trackName)
    {
      var chords = new SortedDictionary<long, ChordInfo>();
      ChordInfo At(long tick)
      {
        if (!chords.TryGetValue(tick, out var c)) chords[tick] = c = new ChordInfo { Tick = tick };
        return c;
      }
      foreach (var e in events.Where(x => x.Type == "N"))
      {
        var fret = (int)Arg(e, 0, -1);
        var len = Math.Max(0, Arg(e, 1));
        if (fret >= 0 && fret <= 4) { var c = At(e.Tick); c.Frets[fret] = len; }
        else if (fret == 5) At(e.Tick).Forced = true;
        else if (fret == 6) At(e.Tick).Tap = true;
        else if (fret == 7) { var c = At(e.Tick); c.Open = true; c.OpenLength = len; }
      }

      var threshold = HopoThresholdTicks();
      var baseKey = DifficultyBase[diff];
      int openCount = 0, tapCount = 0;
      ChordInfo prev = null;
      foreach (var chord in chords.Values)
      {
        if (chord.Frets.Count == 0 && !chord.Open)
          continue; // modifier with no notes
        // Clone Hero natural HOPO rule
        bool natural = false;
        if (prev != null && !chord.IsChord && chord.Tick - prev.Tick <= threshold)
        {
          var thisFret = chord.Open ? 7 : chord.Frets.Keys.First();
          var prevHas = thisFret == 7 ? prev.Open : prev.Frets.ContainsKey(thisFret);
          natural = !prevHas;
        }
        var hopo = chord.Forced ? !natural : natural;
        if (chord.Tap)
        {
          hopo = true;
          tapCount++;
        }
        if (chord.Open)
        {
          openCount++;
        }
        prev = chord;

        if (chord.Frets.Count == 0)
          continue; // open-only chord: dropped

        foreach (var kv in chord.Frets)
          track.AddNote(chord.Tick, Math.Max(1, kv.Value), (byte)(baseKey + kv.Key));
        if (diff >= 2) // HOPOs only exist on Hard and Expert in Rock Band
          track.AddNote(chord.Tick, 1, (byte)(baseKey + (hopo ? 5 : 6)));
      }
      if (openCount > 0 && trackName != "PART RHYTHM" && trackName != "PART GUITAR COOP" && trackName != "PART KEYS")
        warn($"{trackName} {Difficulties[diff]}: removed {openCount} open note(s); Rock Band has no open notes.");
      if (tapCount > 0 && trackName != "PART RHYTHM" && trackName != "PART GUITAR COOP" && trackName != "PART KEYS")
        warn($"{trackName} {Difficulties[diff]}: turned {tapCount} tap note(s) into HOPOs.");
    }

    void ReadDrumDifficulty(NoteChart.Track track, List<RawEvent> events, int diff)
    {
      var baseKey = DifficultyBase[diff];
      var notes = events.Where(x => x.Type == "N").ToList();
      // .chart cymbal flags: 66 = yellow, 67 = blue, 68 = green. If any appear, the chart is "pro":
      // un-flagged Y/B/G are toms. Otherwise Rock Band's default (cymbals) is kept.
      var cymbalTicks = new HashSet<Tuple<long, int>>();
      bool pro = false;
      foreach (var e in notes)
      {
        var n = (int)Arg(e, 0, -1);
        if (n >= 66 && n <= 68)
        {
          pro = true;
          cymbalTicks.Add(Tuple.Create(e.Tick, n - 64)); // 66->2 (yellow), 67->3 (blue), 68->4 (green)
        }
      }
      foreach (var e in notes)
      {
        var n = (int)Arg(e, 0, -1);
        var len = Math.Max(1, Arg(e, 1));
        if (n >= 0 && n <= 5)
        {
          track.AddNote(e.Tick, len, (byte)(baseKey + n));
          if (pro && diff == 3 && n >= 2 && n <= 4 && !cymbalTicks.Contains(Tuple.Create(e.Tick, n)))
          {
            // tom marker: 110 yellow, 111 blue, 112 green
            track.AddNote(e.Tick, len, (byte)(108 + n));
          }
        }
        // 32 = double kick (expert+), 34-44 = accents/ghosts: not supported by RB4, dropped
      }
    }
  }
}
