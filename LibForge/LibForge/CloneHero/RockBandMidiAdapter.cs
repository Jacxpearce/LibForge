using System;
using System.Collections.Generic;
using System.Linq;

namespace LibForge.CloneHero
{
  /// <summary>
  /// Rewrites a Clone Hero chart into the shape LibForge's RBMidConverter expects:
  /// 480 ticks per beat, a BEAT track, an EVENTS track with [end], only the parts
  /// Rock Band 4 supports, and no Clone Hero-only features (opens, taps, 5-lane drums).
  /// </summary>
  public class RockBandMidiAdapter
  {
    public const int RockBandResolution = 480;

    static readonly HashSet<string> SupportedTracks = new HashSet<string>
    {
      "PART DRUMS", "PART BASS", "PART GUITAR", "PART VOCALS",
      "HARM1", "HARM2", "HARM3", "EVENTS", "VENUE", "BEAT"
    };

    static readonly Dictionary<string, string> TrackRenames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
      { "T1 GEMS", "PART GUITAR" },
      { "PART DRUM", "PART DRUMS" },
      { "PART GUITAR", "PART GUITAR" },
      { "PART BASS", "PART BASS" },
      { "PART DRUMS", "PART DRUMS" },
      { "PART VOCALS", "PART VOCALS" },
      { "EVENTS", "EVENTS" },
      { "VENUE", "VENUE" },
      { "BEAT", "BEAT" },
      { "HARM1", "HARM1" },
      { "HARM2", "HARM2" },
      { "HARM3", "HARM3" },
    };

    static readonly byte[] DifficultyBase = { 60, 72, 84, 96 };
    static readonly string[] DifficultyNames = { "Easy", "Medium", "Hard", "Expert" };

    readonly NoteChart chart;
    readonly SongIni ini;
    readonly Action<string> warn;

    public RockBandMidiAdapter(NoteChart chart, SongIni ini, Action<string> warn)
    {
      this.chart = chart;
      this.ini = ini ?? new SongIni();
      this.warn = warn ?? (_ => { });
    }

    public NoteChart Chart => chart;

    /// <summary>Runs every fix-up except the drum mix, which depends on the audio layout.</summary>
    public void Adapt(bool fromChartFile)
    {
      chart.NormalizeTempoMap();
      chart.Rescale(RockBandResolution);
      NormalizeTrackNames();
      if (!fromChartFile)
        FixStarPowerNote();
      foreach (var name in new[] { "PART GUITAR", "PART BASS" })
      {
        var t = chart.GetTrack(name);
        if (t != null) AdaptFiveFret(t, fromChartFile);
      }
      var drums = chart.GetTrack("PART DRUMS");
      if (drums != null) AdaptDrums(drums);
      foreach (var name in new[] { "PART GUITAR", "PART BASS", "PART DRUMS" })
      {
        var t = chart.GetTrack(name);
        if (t != null) FillMissingDifficulties(t, name == "PART DRUMS");
      }
      foreach (var t in chart.Tracks)
      {
        FixOverlaps(t);
        t.Sysexes.Clear();
      }
      ClampSustains();
      EnsureEvents();
      EnsureBeatTrack();
    }

    public bool HasPart(string trackName)
    {
      var t = chart.GetTrack(trackName);
      if (t == null) return false;
      if (trackName == "PART VOCALS" || trackName.StartsWith("HARM"))
        return t.Notes.Any(n => n.Key >= 36 && n.Key <= 84);
      return t.Notes.Any(n => n.Key >= 60 && n.Key <= 100);
    }

    public int VocalParts
    {
      get
      {
        if (HasPart("HARM3")) return 3;
        if (HasPart("HARM2")) return 2;
        return HasPart("PART VOCALS") || HasPart("HARM1") ? 1 : 0;
      }
    }

    void NormalizeTrackNames()
    {
      // Some old charts keep their [section] events in the unnamed tempo track
      if (!chart.Tracks.Any(t => t.Name.Trim().Equals("EVENTS", StringComparison.OrdinalIgnoreCase)))
      {
        var unnamed = chart.Tracks.FirstOrDefault(t => !t.Name.StartsWith("PART") && t.Texts.Any(x => x.Value.Contains("[section") || x.Value.Contains("[prc_")));
        if (unnamed != null) unnamed.Name = "EVENTS";
      }
      var kept = new List<NoteChart.Track>();
      var dropped = new List<string>();
      foreach (var t in chart.Tracks)
      {
        if (TrackRenames.TryGetValue(t.Name.Trim(), out var rbName))
          t.Name = rbName;
        if (!SupportedTracks.Contains(t.Name))
        {
          if (t.Name.StartsWith("PART") && t.Notes.Count > 0) dropped.Add(t.Name);
          continue;
        }
        if (kept.Any(k => k.Name == t.Name)) continue; // duplicate track names: keep the first
        kept.Add(t);
      }
      chart.Tracks = kept;
      foreach (var name in dropped.Distinct())
      {
        string why;
        if (name.Contains("GHL")) why = "Rock Band 4 has no 6-fret instrument";
        else if (name.Contains("KEYS")) why = "Rock Band 4 has no keys";
        else if (name.Contains("RHYTHM") || name.Contains("COOP")) why = "Rock Band 4 has no rhythm/co-op guitar part";
        else if (name.Contains("REAL")) why = "Rock Band 4 has no Pro guitar/bass";
        else why = "Rock Band 4 doesn't support it";
        warn($"Dropped {name}: {why}.");
      }
      // A [section]-style vocals track named "PART VOCALS" with harmonies but no lead is fine;
      // if only HARM1 exists, RB4 still wants PART VOCALS for solo vocals.
      if (chart.GetTrack("PART VOCALS") == null && chart.GetTrack("HARM1") != null)
      {
        var harm1 = chart.GetTrack("HARM1");
        var lead = new NoteChart.Track("PART VOCALS");
        lead.Notes.AddRange(harm1.Notes.Select(n => n.Clone()));
        lead.Texts.AddRange(harm1.Texts.Select(x => new NoteChart.Text { Tick = x.Tick, Value = x.Value, MetaType = x.MetaType }));
        chart.Tracks.Add(lead);
      }
    }

    void FixStarPowerNote()
    {
      var spNote = ini.GetInt("star_power_note") ?? ini.GetInt("multiplier_note");
      var parts = new[] { "PART GUITAR", "PART BASS", "PART DRUMS" }
        .Select(n => chart.GetTrack(n)).Where(t => t != null).ToList();
      bool ghFormat;
      if (spNote == 103) ghFormat = true;
      else if (spNote == 116) ghFormat = false;
      else ghFormat = parts.Any(t => t.Notes.Any(n => n.Key == 103)) && !parts.Any(t => t.Notes.Any(n => n.Key == 116));
      if (!ghFormat) return;
      foreach (var t in parts)
      {
        foreach (var n in t.Notes.Where(x => x.Key == 103)) n.Key = 116;
      }
      warn("Star power was on note 103 (old Guitar Hero format); moved it to Rock Band's overdrive note 116.");
    }

    struct TickRange
    {
      public long Start, End;
      public bool Contains(long t) => t >= Start && t < End;
    }

    /// <summary>
    /// Phase Shift sysex: 50 53 00 00 [difficulty] [type] [enable] F7.
    /// difficulty 0-3 or FF for all; type 1 = open notes, 4 = tap notes.
    /// </summary>
    static Dictionary<int, List<TickRange>> SysexRanges(NoteChart.Track t, byte type)
    {
      var result = new Dictionary<int, List<TickRange>>();
      var open = new Dictionary<int, long>();
      foreach (var s in t.Sysexes.OrderBy(x => x.Tick))
      {
        var d = s.Data;
        int o = d.Length > 0 && d[0] == 0xF0 ? 1 : 0;
        if (d.Length < o + 7 || d[o] != 0x50 || d[o + 1] != 0x53 || d[o + 2] != 0 || d[o + 3] != 0) continue;
        if (d[o + 5] != type) continue;
        if (d[o + 4] > 3 && d[o + 4] != 0xFF) continue;
        var diffs = d[o + 4] == 0xFF ? new[] { 0, 1, 2, 3 } : new[] { (int)d[o + 4] };
        foreach (var diff in diffs)
        {
          if (d[o + 6] != 0)
            open[diff] = s.Tick;
          else if (open.TryGetValue(diff, out var start))
          {
            if (!result.TryGetValue(diff, out var list)) result[diff] = list = new List<TickRange>();
            list.Add(new TickRange { Start = start, End = Math.Max(s.Tick, start + 1) });
            open.Remove(diff);
          }
        }
      }
      foreach (var kv in open)
      {
        if (!result.TryGetValue(kv.Key, out var list)) result[kv.Key] = list = new List<TickRange>();
        list.Add(new TickRange { Start = kv.Value, End = long.MaxValue });
      }
      return result;
    }

    void AdaptFiveFret(NoteChart.Track t, bool fromChartFile)
    {
      // --- Open notes ---
      int opens = 0;
      bool enhancedOpens = t.Texts.Any(x => x.Value.Trim() == "[ENHANCED_OPENS]" || x.Value.Trim() == "ENHANCED_OPENS");
      if (enhancedOpens)
      {
        // open notes sit one below green: 59, 71, 83, 95
        opens += t.Notes.RemoveAll(n => DifficultyBase.Any(b => n.Key == b - 1));
        t.Texts.RemoveAll(x => x.Value.Contains("ENHANCED_OPENS"));
      }
      var openRanges = SysexRanges(t, 1);
      foreach (var kv in openRanges)
      {
        var green = DifficultyBase[kv.Key];
        opens += t.Notes.RemoveAll(n => n.Key == green && kv.Value.Any(r => r.Contains(n.Tick)));
      }
      if (opens > 0)
        warn($"{t.Name}: removed {opens} open note(s); Rock Band has no open notes.");

      // --- Tap notes: become forced HOPOs on Hard and Expert ---
      var tapRanges = new List<TickRange>();
      foreach (var n in t.Notes.Where(x => x.Key == 104))
        tapRanges.Add(new TickRange { Start = n.Tick, End = n.End });
      t.Notes.RemoveAll(n => n.Key == 104);
      foreach (var kv in SysexRanges(t, 4))
        tapRanges.AddRange(kv.Value.Select(r => new TickRange { Start = r.Start, End = r.End == long.MaxValue ? t.LastTick + 1 : r.End }));
      if (tapRanges.Count > 0)
      {
        int tapped = 0;
        foreach (var r in tapRanges)
        {
          var len = Math.Max(1, r.End - r.Start);
          t.AddNote(r.Start, len, 101); // expert HOPO on
          t.AddNote(r.Start, len, 89);  // hard HOPO on
          tapped += t.Notes.Count(n => n.Key >= 96 && n.Key <= 100 && r.Contains(n.Tick));
        }
        warn($"{t.Name}: turned {tapped} tap note(s) into HOPOs.");
      }
      // A note that falls inside both a forced-strum and forced-HOPO marker confuses RB; let HOPO-on win
      RemoveConflictingForceMarkers(t, 101, 102);
      RemoveConflictingForceMarkers(t, 89, 90);
    }

    /// <summary>
    /// RBMidConverter needs gems on every difficulty of a part. Clone Hero charts often
    /// only have Expert, so missing difficulties are copied down from the next one up
    /// (Easy keeps only the lowest gem of each chord).
    /// </summary>
    void FillMissingDifficulties(NoteChart.Track t, bool drums)
    {
      bool HasGems(int d) => t.Notes.Any(n => n.Key >= DifficultyBase[d] && n.Key <= DifficultyBase[d] + 4);
      if (!Enumerable.Range(0, 4).Any(HasGems))
      {
        chart.Tracks.Remove(t);
        return;
      }
      var generated = new List<string>();
      for (int d = 3; d >= 0; d--)
      {
        if (HasGems(d)) continue;
        // source: nearest difficulty above, otherwise nearest below
        int src = -1;
        for (int k = d + 1; k < 4 && src < 0; k++) if (HasGems(k)) src = k;
        for (int k = d - 1; k >= 0 && src < 0; k--) if (HasGems(k)) src = k;
        var from = DifficultyBase[src];
        var to = DifficultyBase[d];
        var gems = t.Notes.Where(n => n.Key >= from && n.Key <= from + 4).ToList();
        if (d == 0)
        {
          // Easy: one gem per chord (for drums, prefer the kick)
          gems = gems.GroupBy(n => n.Tick).Select(g => g.OrderBy(n => n.Key).First()).ToList();
        }
        foreach (var n in gems)
        {
          var copy = n.Clone();
          copy.Key = (byte)(to + (n.Key - from));
          t.Notes.Add(copy);
        }
        if (!drums && d == 2 && src == 3)
        {
          // copy Expert forced HOPO/strum markers to Hard
          foreach (var m in t.Notes.Where(n => n.Key == 101 || n.Key == 102).ToList())
          {
            var copy = m.Clone();
            copy.Key = (byte)(m.Key - 12);
            t.Notes.Add(copy);
          }
        }
        generated.Add($"{DifficultyNames[d]} (from {DifficultyNames[src]})");
      }
      if (generated.Count > 0)
        warn($"{t.Name}: generated missing difficulties: {string.Join(", ", generated)}.");
    }

    static void RemoveConflictingForceMarkers(NoteChart.Track t, byte on, byte off)
    {
      var ons = t.Notes.Where(n => n.Key == on).ToList();
      if (ons.Count == 0) return;
      t.Notes.RemoveAll(n => n.Key == off && ons.Any(o => n.Tick < o.End && o.Tick < n.End));
    }

    void AdaptDrums(NoteChart.Track t)
    {
      bool fiveLane = ini.GetBool("five_lane_drums", false)
        || t.Notes.Any(n => n.Key == 101 || n.Key == 89 || n.Key == 77 || n.Key == 65);
      if (fiveLane)
      {
        FoldFiveLaneDrums(t);
        warn("PART DRUMS: converted 5-lane drums to 4-lane (orange → green cymbal, green → green tom).");
      }
      // double kick (95) and flams etc. have no RB4 equivalent
      t.Notes.RemoveAll(n => n.Key == 95);
    }

    static void FoldFiveLaneDrums(NoteChart.Track t)
    {
      // 5-lane lanes: +0 kick, +1 red, +2 yellow (cymbal), +3 blue (tom), +4 orange (cymbal), +5 green (tom)
      t.Notes.RemoveAll(n => n.Key >= 110 && n.Key <= 112); // 5-lane charts don't use pro markers
      var toms = new List<NoteChart.Note>();
      foreach (var b in DifficultyBase)
      {
        var byTick = t.Notes.Where(n => n.Key >= b && n.Key <= b + 5).GroupBy(n => n.Tick).ToList();
        foreach (var group in byTick)
        {
          var orange = group.FirstOrDefault(n => n.Key == b + 4);
          var green = group.FirstOrDefault(n => n.Key == b + 5);
          var blue = group.FirstOrDefault(n => n.Key == b + 3);
          if (blue != null && b == 96)
            toms.Add(new NoteChart.Note { Tick = blue.Tick, Length = blue.Length, Key = 111 });
          if (green != null)
          {
            if (orange == null)
            {
              green.Key = (byte)(b + 4);
              if (b == 96) toms.Add(new NoteChart.Note { Tick = green.Tick, Length = green.Length, Key = 112 });
            }
            else if (blue == null)
            {
              green.Key = (byte)(b + 3);
              if (b == 96) toms.Add(new NoteChart.Note { Tick = green.Tick, Length = green.Length, Key = 111 });
            }
            else
            {
              t.Notes.Remove(green);
            }
          }
          // orange stays on b+4 as a green cymbal (no tom marker)
        }
      }
      t.Notes.AddRange(toms);
    }

    /// <summary>
    /// Writes [mix N drumsX] events for every difficulty so the game knows which
    /// audio channels to mute. Existing mix events keep their disco-flip suffix.
    /// </summary>
    public void SetDrumMix(int mix)
    {
      var drums = chart.GetTrack("PART DRUMS");
      if (drums == null) return;
      var regex = new System.Text.RegularExpressions.Regex(@"^\[mix\s+([0-3])\s+drums\d(\w*)\]$");
      var seen = new HashSet<int>();
      foreach (var t in drums.Texts)
      {
        var m = regex.Match(t.Value.Trim());
        if (!m.Success) continue;
        var diff = int.Parse(m.Groups[1].Value);
        seen.Add(diff);
        var suffix = m.Groups[2].Value;
        if (suffix == "easy" || suffix == "easynokick") suffix = "";
        t.Value = $"[mix {diff} drums{mix}{suffix}]";
      }
      for (int d = 0; d < 4; d++)
      {
        if (!seen.Contains(d))
          drums.AddText(0, $"[mix {d} drums{mix}]");
      }
    }

    static void FixOverlaps(NoteChart.Track t)
    {
      foreach (var group in t.Notes.GroupBy(n => (n.Channel << 8) | n.Key).ToList())
      {
        var list = group.OrderBy(n => n.Tick).ToList();
        for (int i = 0; i < list.Count - 1; i++)
        {
          if (list[i].Tick == list[i + 1].Tick)
          {
            // exact duplicate: keep the longer one
            list[i + 1].Length = Math.Max(list[i].Length, list[i + 1].Length);
            t.Notes.Remove(list[i]);
            continue;
          }
          if (list[i].End > list[i + 1].Tick)
            list[i].Length = Math.Max(1, list[i + 1].Tick - list[i].Tick);
        }
      }
      foreach (var n in t.Notes)
        if (n.Length < 1) n.Length = 1;
    }

    void ClampSustains()
    {
      // RB4 stores gem lengths as 16-bit ticks and 16-bit milliseconds
      foreach (var name in new[] { "PART GUITAR", "PART BASS", "PART DRUMS" })
      {
        var t = chart.GetTrack(name);
        if (t == null) continue;
        foreach (var n in t.Notes.Where(x => x.Key >= 60 && x.Key <= 100))
        {
          if (n.Length > 60000) n.Length = 60000;
          var ms = (chart.TickToSeconds(n.End) - chart.TickToSeconds(n.Tick)) * 1000;
          if (ms > 60000) n.Length = Math.Max(1, (long)(n.Length * 60000 / ms));
        }
      }
    }

    long LastNoteTick()
    {
      long last = 0;
      foreach (var t in chart.Tracks)
      {
        if (t.Name == "EVENTS" || t.Name == "BEAT" || t.Name == "VENUE") continue;
        foreach (var n in t.Notes) last = Math.Max(last, n.End);
      }
      return last;
    }

    long FirstNoteTick()
    {
      long first = long.MaxValue;
      foreach (var t in chart.Tracks)
      {
        if (t.Name == "EVENTS" || t.Name == "BEAT" || t.Name == "VENUE") continue;
        foreach (var n in t.Notes) first = Math.Min(first, n.Tick);
      }
      return first == long.MaxValue ? 0 : first;
    }

    void EnsureEvents()
    {
      var events = chart.GetOrAddTrack("EVENTS");
      var lastNote = LastNoteTick();
      var beat = RockBandResolution;

      // Clone Hero sometimes writes section names without brackets
      foreach (var t in events.Texts)
      {
        var v = t.Value.Trim();
        if (!v.StartsWith("[") && (v.StartsWith("section ") || v.StartsWith("prc_")))
          t.Value = "[" + v + "]";
      }
      events.Texts.RemoveAll(x => !x.Value.Trim().StartsWith("["));

      // [coda] makes RBMidConverter mark the last drum fill as a Big Rock Ending; without fills it crashes
      var drums = chart.GetTrack("PART DRUMS");
      if (drums == null || !drums.Notes.Any(n => n.Key == 120))
        events.Texts.RemoveAll(x => x.Value.Trim() == "[coda]");

      if (!events.Texts.Any(x => x.Value.Trim() == "[music_start]"))
      {
        var start = Math.Min(FirstNoteTick(), (long)beat * 4);
        events.AddText(Math.Max(0, start), "[music_start]");
      }
      events.Texts.RemoveAll(x => x.Value.Trim() == "[end]" && x.Tick <= lastNote);
      events.Texts.RemoveAll(x => x.Value.Trim() == "[music_end]" && x.Tick < lastNote);
      if (!events.Texts.Any(x => x.Value.Trim() == "[music_end]"))
        events.AddText(lastNote + beat, "[music_end]");
      var musicEnd = events.Texts.Where(x => x.Value.Trim() == "[music_end]").Max(x => x.Tick);
      if (!events.Texts.Any(x => x.Value.Trim() == "[end]"))
        events.AddText(Math.Max(musicEnd, lastNote) + beat * 2, "[end]");
      // [end] must be the final event of the EVENTS track
      var end = events.Texts.First(x => x.Value.Trim() == "[end]").Tick;
      foreach (var x in events.Texts)
        if (x.Tick > end) x.Tick = end;
    }

    void EnsureBeatTrack()
    {
      var existing = chart.GetTrack("BEAT");
      if (existing != null && existing.Notes.Any(n => n.Key == 12 || n.Key == 13))
        return;
      if (existing != null) chart.Tracks.Remove(existing);
      var beatTrack = new NoteChart.Track("BEAT");
      var endTick = chart.GetTrack("EVENTS").Texts.Select(x => x.Tick).DefaultIfEmpty(0).Max();
      var sigs = chart.TimeSigs;
      for (int i = 0; i < sigs.Count; i++)
      {
        var sig = sigs[i];
        var sigEnd = i + 1 < sigs.Count ? sigs[i + 1].Tick : endTick + 1;
        // a "beat" follows the time signature denominator (an eighth note in 6/8)
        long beatLen = RockBandResolution * 4 / sig.Denominator;
        if (beatLen <= 0) beatLen = RockBandResolution;
        int beatInMeasure = 0;
        for (long tick = sig.Tick; tick < sigEnd; tick += beatLen)
        {
          beatTrack.AddNote(tick, Math.Min(beatLen / 2, RockBandResolution / 4), (byte)(beatInMeasure == 0 ? 12 : 13));
          beatInMeasure = (beatInMeasure + 1) % sig.Numerator;
        }
      }
      chart.Tracks.Add(beatTrack);
    }
  }
}
