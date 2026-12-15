// Automatic band animation for converted Clone Hero songs: character moods, camera cuts and lip-sync.
//
// Ported from Onyx (https://github.com/mtolly/onyx, GNU GPL v3): makeMoodsFromNotes and autoCamera
// (Onyx/Background.hs), autoLipsync with englishSyllables, splitSyllables, runTranscribe,
// syllablesToAnimations, animationsToStates, lipEventsStates, lipsyncFromStates and redundantZero
// (Onyx/Harmonix/RockBand/Milo/Lipsync.hs), vocalTubes (Onyx/Vocal/DryVox.hs) and the RB3 viseme
// map (resources/visemes/rb3.yml). This file is therefore under the GNU GPL v3.
//
// The lip-sync reads words from the CMU Pronouncing Dictionary (cmudict-0.7b, next to the program).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace LibForge.CloneHero
{
  public static class AutoAnimation
  {
    // ---------------- tempo ----------------

    static long SecondsToTick(NoteChart chart, double seconds)
    {
      double at = 0;
      long lastTick = 0;
      double usPerQn = 500000;
      foreach (var t in chart.Tempos)
      {
        var next = at + (t.Tick - lastTick) / (double)chart.Resolution * usPerQn / 1e6;
        if (next > seconds) break;
        at = next;
        lastTick = t.Tick;
        usPerQn = t.MicrosPerQn;
      }
      return lastTick + (long)Math.Round((seconds - at) * 1e6 / usPerQn * chart.Resolution);
    }

    // ---------------- moods (Onyx's getMoods, makeMoodsFromNotes) ----------------

    static readonly string[] MoodTexts =
      { "[idle_realtime]", "[idle]", "[idle_intense]", "[play]", "[mellow]", "[intense]", "[play_solo]" };

    /// <summary>The parts' notes as (start, end) seconds; a drum hit has no length (a blip).</summary>
    static List<Tuple<double, double, bool>> MoodNotes(NoteChart chart, NoteChart.Track track)
    {
      var notes = new List<Tuple<double, double, bool>>();
      foreach (var n in track.Notes)
      {
        bool use;
        bool blip = false;
        if (track.Name == "PART VOCALS") use = n.Key >= 36 && n.Key <= 84;
        else if (track.Name == "PART DRUMS") { use = n.Key >= 96 && n.Key <= 100; blip = true; }
        else use = n.Key >= 96 && n.Key <= 100; // expert gems
        if (use) notes.Add(Tuple.Create(chart.TickToSeconds(n.Tick), chart.TickToSeconds(n.End), blip));
      }
      return notes;
    }

    /// <summary>
    /// "play" when a part starts playing, "idle" when it stops for more than 2 seconds (a note counts
    /// 0.4 seconds past its end), "idle_realtime" after its last note.
    /// </summary>
    static List<Tuple<double, string>> MakeMoodsFromNotes(List<Tuple<double, double, bool>> notes)
    {
      const double buffer = 0.4, gap = 2;
      var edges = new SortedDictionary<double, int>();
      void Edge(double t, int d) { edges.TryGetValue(t, out var v); edges[t] = v + d; }
      foreach (var n in notes)
      {
        Edge(n.Item1, 1);
        Edge((n.Item3 ? n.Item1 : n.Item2) + buffer, -1);
      }
      var times = edges.Keys.ToList();
      var moods = new List<Tuple<double, string>>();
      int held = 0;
      for (int i = 0; i < times.Count; i++)
      {
        var next = held + edges[times[i]];
        if (held == 0 && next != 0) moods.Add(Tuple.Create(times[i], "play"));
        else if (held != 0 && next == 0)
        {
          if (i + 1 == times.Count) moods.Add(Tuple.Create(times[i], "idle_realtime"));
          else if (times[i + 1] - times[i] > gap) moods.Add(Tuple.Create(times[i], "idle"));
        }
        held = next;
      }
      // the same mood twice in a row: the first one only
      return moods.Where((m, i) => i == 0 || moods[i - 1].Item2 != m.Item2).ToList();
    }

    static readonly string[] MoodParts = { "PART DRUMS", "PART BASS", "PART GUITAR", "PART VOCALS" };

    /// <summary>
    /// Gives each part with no moods of its own (no [idle]/[play] texts) moods made from its notes, as
    /// text events the .rbsong's band intensities are read from. Returns every part's moods in seconds
    /// (authored or made), for the camera.
    /// </summary>
    public static Dictionary<string, List<Tuple<double, string>>> AddMoods(NoteChart chart)
    {
      var result = new Dictionary<string, List<Tuple<double, string>>>();
      foreach (var name in MoodParts)
      {
        var track = chart.GetTrack(name);
        if (track == null || track.Notes.Count == 0) continue;
        var authored = track.Texts.Where(t => MoodTexts.Contains(t.Value)).OrderBy(t => t.Tick).ToList();
        if (authored.Count > 0)
        {
          result[name] = authored.Select(t => Tuple.Create(chart.TickToSeconds(t.Tick), t.Value.Trim('[', ']'))).ToList();
          continue;
        }
        var moods = MakeMoodsFromNotes(MoodNotes(chart, track));
        foreach (var m in moods) track.AddText(SecondsToTick(chart, m.Item1), "[" + m.Item2 + "]");
        result[name] = moods;
      }
      return result;
    }

    // ---------------- camera (Onyx's autoCamera) ----------------

    /// <summary>
    /// A camera cut every 2.5 seconds, picked at random with the parts that are playing at that time
    /// (not idle) more likely to be shown, as (beat, shot) keys for the .rbsong's shot tracks.
    /// </summary>
    public static List<Tuple<float, string>> CameraCuts(NoteChart chart, Dictionary<string, List<Tuple<double, string>>> moods, double endSeconds, int seed)
    {
      var random = new Random(seed);
      var cuts = new List<Tuple<float, string>>();
      for (double t = 0; t <= endSeconds; t += 2.5)
      {
        bool Playing(string part)
        {
          if (!moods.TryGetValue(part, out var list)) return false;
          var now = list.LastOrDefault(m => m.Item1 <= t);
          return now != null && now.Item2 != "idle_realtime" && now.Item2 != "idle" && now.Item2 != "idle_intense";
        }
        bool d = Playing("PART DRUMS"), b = Playing("PART BASS"), g = Playing("PART GUITAR"), v = Playing("PART VOCALS");
        var options = new List<Tuple<string, double>>();
        void Add(bool when, double weight, params string[] shots)
        {
          if (when) foreach (var s in shots) options.Add(Tuple.Create(s, weight));
        }
        Add(true, 1, "coop_all_behind", "coop_all_far", "coop_all_near", "coop_front_behind", "coop_front_near");
        Add(d, 3, "coop_d_behind", "coop_d_near");
        Add(v, 3, "coop_v_behind", "coop_v_near");
        Add(b, 3, "coop_b_behind", "coop_b_near");
        Add(g, 3, "coop_g_behind", "coop_g_near");
        Add(d, 1, "coop_d_closeup_hand", "coop_d_closeup_head");
        Add(v, 1, "coop_v_closeup");
        Add(b, 1, "coop_b_closeup_hand", "coop_b_closeup_head");
        Add(g, 1, "coop_g_closeup_hand", "coop_g_closeup_head");
        Add(d && v, 0.5, "coop_dv_near");
        Add(b && d, 0.5, "coop_bd_near");
        Add(d && g, 0.5, "coop_dg_near");
        Add(b && v, 0.5, "coop_bv_behind", "coop_bv_near");
        Add(g && v, 0.5, "coop_gv_behind", "coop_gv_near");
        Add(b && g, 0.5, "coop_bg_behind", "coop_bg_near");
        // no keyboard player in Rock Band 4: Onyx's keys shots are left out
        var pick = random.NextDouble() * options.Sum(o => o.Item2);
        var shot = options[options.Count - 1].Item1;
        foreach (var o in options)
        {
          if (pick < o.Item2) { shot = o.Item1; break; }
          pick -= o.Item2;
        }
        cuts.Add(Tuple.Create((float)(SecondsToTick(chart, t) / (double)chart.Resolution), shot));
      }
      return cuts;
    }

    // ---------------- lip-sync (Onyx's autoLipsync) ----------------

    const double Transition = 0.12; // Onyx's defaultTransition

    // A set of visemes and weights, as Onyx's [(Text, Word8)].
    class Vis : List<KeyValuePair<string, byte>>
    {
      public static Vis Of(string name) => new Vis { new KeyValuePair<string, byte>(name + "_hi", 140), new KeyValuePair<string, byte>(name + "_lo", 140) };
      public static readonly Vis None = new Vis();
      public byte Weight(string name) { foreach (var p in this) if (p.Key == name) return p.Value; return 0; }
    }

    // resources/visemes/rb3.yml (vowels: main and diphthong end; consonants: visemes or none), in the
    // lower case Rock Band 4's songs use.
    static readonly Dictionary<string, Tuple<Vis, Vis>> VowelVisemes = new Dictionary<string, Tuple<Vis, Vis>>
    {
      { "AA", Tuple.Create(Vis.Of("ox"), (Vis)null) },
      { "AH", Tuple.Create(Vis.Of("if"), (Vis)null) },
      { "AY", Tuple.Create(Vis.Of("ox"), Vis.Of("if")) },
      { "EH", Tuple.Create(Vis.Of("cage"), (Vis)null) },
      { "ER", Tuple.Create(Vis.Of("church"), (Vis)null) },
      { "EY", Tuple.Create(Vis.Of("cage"), Vis.Of("if")) },
      { "IH", Tuple.Create(Vis.Of("if"), (Vis)null) },
      { "IY", Tuple.Create(Vis.Of("eat"), (Vis)null) },
      { "OW", Tuple.Create(Vis.Of("oat"), Vis.Of("wet")) },
      { "UW", Tuple.Create(Vis.Of("wet"), (Vis)null) },
      { "AE", Tuple.Create(Vis.Of("cage"), (Vis)null) },
      { "AO", Tuple.Create(Vis.Of("earth"), (Vis)null) },
      { "AW", Tuple.Create(Vis.Of("ox"), Vis.Of("wet")) },
      { "OY", Tuple.Create(Vis.Of("oat"), Vis.Of("if")) },
      { "UH", Tuple.Create(Vis.Of("though"), (Vis)null) },
    };
    static readonly Dictionary<string, string> ConsonantVisemes = new Dictionary<string, string>
    {
      { "B", "bump" }, { "CH", "told" }, { "D", "told" }, { "DH", "told" }, { "F", "fave" }, { "G", null },
      { "HH", null }, { "JH", "told" }, { "K", null }, { "L", "told" }, { "M", "bump" }, { "N", "told" },
      { "NG", null }, { "P", "bump" }, { "R", "roar" }, { "S", "size" }, { "SH", "size" }, { "T", "told" },
      { "TH", "told" }, { "V", "fave" }, { "W", "wet" }, { "Y", "eat" }, { "Z", "size" }, { "ZH", "size" },
    };

    class Syllable
    {
      public List<string> Initial = new List<string>(), Final = new List<string>();
      public string Vowel;
    }

    static readonly Lazy<Dictionary<string, List<List<string>>>> CmuDict = new Lazy<Dictionary<string, List<List<string>>>>(LoadCmuDict);

    // cmudict-0.7b: "WORD  PH PH1 ..." lines (vowels with a stress digit), "WORD(1)" for another
    // pronunciation; empty when the file is not there (every syllable is then "AH").
    static Dictionary<string, List<List<string>>> LoadCmuDict()
    {
      var dict = new Dictionary<string, List<List<string>>>();
      var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cmudict-0.7b");
      if (!File.Exists(path)) return dict;
      foreach (var line in File.ReadLines(path, Encoding.GetEncoding("ISO-8859-1")))
      {
        if (line.Length == 0 || !char.IsLetter(line[0])) continue;
        var words = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2) continue;
        var word = words[0];
        var paren = word.IndexOf('(');
        if (paren >= 0) word = word.Substring(0, paren);
        var phones = new List<string>();
        foreach (var p in words.Skip(1))
        {
          var bare = p.TrimEnd('0', '1', '2');
          if (VowelVisemes.ContainsKey(bare) || ConsonantVisemes.ContainsKey(bare)) phones.Add(bare);
          else { phones = null; break; }
        }
        if (phones == null) continue;
        if (!dict.TryGetValue(word, out var list)) dict[word] = list = new List<List<string>>();
        list.Add(phones);
      }
      return dict;
    }

    // Onyx's splitSyllables: a consonant goes to the next vowel's syllable, except that one
    // consonant after a vowel not followed by another vowel ends that vowel's syllable.
    static List<Syllable> SplitSyllables(List<string> phones, int at = 0)
    {
      if (at >= phones.Count) return new List<Syllable>();
      var p = phones[at];
      if (ConsonantVisemes.ContainsKey(p))
      {
        var rest = SplitSyllables(phones, at + 1);
        if (rest.Count > 0) rest[0].Initial.Insert(0, p);
        return rest;
      }
      bool ConsonantAt(int i) => i < phones.Count && ConsonantVisemes.ContainsKey(phones[i]);
      bool VowelAt(int i) => i < phones.Count && VowelVisemes.ContainsKey(phones[i]);
      if (ConsonantAt(at + 1) && !VowelAt(at + 2))
      {
        var syl = new Syllable { Vowel = p };
        syl.Final.Add(phones[at + 1]);
        var rest = SplitSyllables(phones, at + 2);
        rest.Insert(0, syl);
        return rest;
      }
      var plain = SplitSyllables(phones, at + 1);
      plain.Insert(0, new Syllable { Vowel = p });
      return plain;
    }

    // Onyx's englishSyllables: the word's pronunciation with as many syllables as it has notes, else
    // "AH" for each. (Commas, periods and quotes are also taken off, which Onyx does not do.)
    static List<Syllable> EnglishSyllables(List<string> lyrics)
    {
      var sb = new StringBuilder();
      foreach (var l in lyrics)
        foreach (var c in l)
          if ("-#^$!?,.;:\"()".IndexOf(c) < 0) sb.Append(c == '=' ? '-' : c);
      var word = sb.ToString().ToUpperInvariant();
      if (CmuDict.Value.TryGetValue(word, out var prons))
        foreach (var pron in prons)
        {
          var syls = SplitSyllables(pron);
          if (syls.Count == lyrics.Count) return syls;
        }
      return lyrics.Select(_ => new Syllable { Vowel = "AH" }).ToList();
    }

    class Tube { public double Start, End; public string Lyric; public Syllable Syl; }

    // Onyx's vocalTubes: the vocal notes with their lyrics, a "+" note (a slide) joined to the one before.
    static List<Tube> VocalTubes(NoteChart chart, NoteChart.Track track)
    {
      var lyrics = new Dictionary<long, string>();
      foreach (var t in track.Texts)
        if (!t.Value.StartsWith("[") && !lyrics.ContainsKey(t.Tick)) lyrics[t.Tick] = t.Value.Trim();
      var tubes = new List<Tube>();
      foreach (var n in track.Notes.Where(n => n.Key >= 36 && n.Key <= 84).OrderBy(n => n.Tick))
      {
        lyrics.TryGetValue(n.Tick, out var lyric);
        lyric = lyric ?? "";
        var start = chart.TickToSeconds(n.Tick);
        var end = chart.TickToSeconds(n.End);
        if ((lyric == "+" || lyric == "+$") && tubes.Count > 0)
        {
          tubes[tubes.Count - 1].End = Math.Max(tubes[tubes.Count - 1].End, end);
          continue;
        }
        if (tubes.Count > 0 && tubes[tubes.Count - 1].End > start) tubes[tubes.Count - 1].End = start; // overlaps: cut
        tubes.Add(new Tube { Start = start, End = end, Lyric = lyric });
      }
      return tubes;
    }

    // Onyx's runTranscribe: notes are grouped into words (a lyric ending in "-" or "=" goes on into the
    // next note), and each word's notes get its syllables.
    static void Transcribe(List<Tube> tubes)
    {
      int i = 0;
      while (i < tubes.Count)
      {
        int j = i;
        while (j < tubes.Count - 1)
        {
          var l = tubes[j].Lyric.TrimEnd('$', '#', '^');
          if (!(l.EndsWith("-") || l.EndsWith("="))) break;
          j++;
        }
        var word = tubes.Skip(i).Take(j - i + 1).ToList();
        var syls = EnglishSyllables(word.Select(t => t.Lyric).ToList());
        for (int k = 0; k < word.Count; k++) word[k].Syl = k < syls.Count ? syls[k] : new Syllable { Vowel = "AH" };
        i = j + 1;
      }
    }

    enum AnimKind { Hold, Line, Fall }
    class Anim
    {
      public double Time; public AnimKind Kind; public Vis A, B;
      public Anim(double time, AnimKind kind, Vis a, Vis b = null) { Time = time; Kind = kind; A = a; B = b; }
    }

    static void Consonants(IEnumerable<string> cs, List<Vis> into)
    {
      foreach (var c in cs) if (ConsonantVisemes[c] != null) into.Add(Vis.Of(ConsonantVisemes[c]));
    }

    // Onyx's syllablesToAnimations: into each note, a line from closed through its initial consonants
    // to its vowel; the vowel held (a diphthong falling to its end); out of it, a line through its
    // final consonants back to closed.
    static List<Anim> SyllablesToAnimations(List<Tube> tubes)
    {
      const double half = Transition / 2;
      var anims = new List<Anim> { new Anim(0, AnimKind.Hold, Vis.None) };
      double pos = 0;
      double LineSequence(double now, double len, Vis x, List<Vis> ys, Vis z)
      {
        while (ys.Count > 0)
        {
          var first = len / (ys.Count + 1);
          anims.Add(new Anim(now, AnimKind.Line, x, ys[0]));
          now += first;
          len -= first;
          x = ys[0];
          ys = ys.Skip(1).ToList();
        }
        anims.Add(new Anim(now, AnimKind.Line, x, z));
        return now + len;
      }
      for (int i = 0; i < tubes.Count; i++)
      {
        var tube = tubes[i];
        var vowel = VowelVisemes[tube.Syl.Vowel];
        var initial = new List<Vis>();
        var final = new List<Vis>();
        Consonants(tube.Syl.Initial, initial);
        Consonants(tube.Syl.Final, final);
        double length = tube.End - tube.Start;
        double initialFront = Math.Min(half, tube.Start - pos);
        double initialBack = Math.Min(half, length / 2);
        double finalFront = Math.Min(half, length / 2);
        double finalBack = i + 1 < tubes.Count ? Math.Min(half, (tubes[i + 1].Start - tube.End) / 2) : half;
        LineSequence(tube.Start - initialFront, initialFront + initialBack, Vis.None, initial, vowel.Item1);
        anims.Add(vowel.Item2 == null
          ? new Anim(tube.Start + initialBack, AnimKind.Hold, vowel.Item1)
          : new Anim(tube.Start + initialBack, AnimKind.Fall, vowel.Item1, vowel.Item2));
        LineSequence(tube.End - finalFront, finalFront + finalBack, vowel.Item2 ?? vowel.Item1, final, Vis.None);
        anims.Add(new Anim(tube.End + finalBack, AnimKind.Hold, Vis.None));
        pos = tube.End + finalBack;
      }
      // removeCancelled: an animation followed by another at the same time is dropped
      return anims.Where((a, k) => k + 1 == anims.Count || anims[k + 1].Time != a.Time).ToList();
    }

    // Onyx's animationsToStates and lipEventsStates: the animations as viseme weights at 30 frames a
    // second (each frame the weights of the last events within it).
    static List<Dictionary<string, byte>> AnimationsToStates(List<Anim> anims)
    {
      var all = anims.SelectMany(a => (a.A ?? Vis.None).Concat(a.B ?? Vis.None)).Select(p => p.Key).Distinct().ToList();
      var events = new List<Tuple<double, Dictionary<string, byte>>>();
      void Event(double t, Func<string, byte> weight) => events.Add(Tuple.Create(t, all.ToDictionary(v => v, weight)));
      for (int i = 0; i < anims.Count; i++)
      {
        var a = anims[i];
        if (a.Kind == AnimKind.Hold || i + 1 == anims.Count)
        {
          Event(a.Time, v => a.A.Weight(v));
          continue;
        }
        var len = anims[i + 1].Time - a.Time;
        if (len <= 0)
        {
          Event(a.Time, v => a.A.Weight(v));
          var next = anims[i + 1];
          if (next.Kind != AnimKind.Hold && next.A.SequenceEqual(a.B)) next.A = a.A;
          continue;
        }
        int steps = (int)Math.Ceiling(len * 30);
        double step = len / steps;
        for (int k = 0; k < steps; k++)
        {
          double x = (double)k / steps;
          double progress = a.Kind == AnimKind.Line ? x : (x == 0 ? 0 : Math.Pow(2, 10 * x - 10));
          Event(a.Time + k * step, v => (byte)(a.A.Weight(v) + (int)Math.Round((a.B.Weight(v) - a.A.Weight(v)) * progress)));
        }
      }
      // frames: the events shifted by half a frame, so the first frame's events end in its middle
      var states = new List<Dictionary<string, byte>>();
      var cur = new Dictionary<string, byte>();
      int e = 0;
      for (int frame = 0; e < events.Count; frame++)
      {
        double end = (frame + 1) / 30.0 - 1 / 60.0;
        cur = new Dictionary<string, byte>(cur);
        for (; e < events.Count && events[e].Item1 < end; e++)
          foreach (var kv in events[e].Item2)
          {
            if (kv.Value == 0) cur.Remove(kv.Key);
            else cur[kv.Key] = kv.Value;
          }
        states.Add(cur);
      }
      return states;
    }

    /// <summary>
    /// The lead vocals' lip-sync (the "mic" player) from PART VOCALS' notes and lyrics, as a
    /// .lipsync_ps4 for the whole song; null when there are no vocals.
    /// </summary>
    public static Lipsync.Lipsync MakeLipsync(NoteChart chart, int songLengthMs)
    {
      var track = chart.GetTrack("PART VOCALS");
      if (track == null) return null;
      var tubes = VocalTubes(chart, track);
      if (tubes.Count == 0) return null;
      Transcribe(tubes);
      var states = AnimationsToStates(SyllablesToAnimations(tubes));

      // lipsyncFromStates: each frame the weights of the visemes on before or after it (0 for off),
      // with redundantZero's second 0 for a viseme turned off
      var visemes = states.SelectMany(s => s.Keys).Distinct().OrderBy(v => v, StringComparer.Ordinal).ToList();
      var index = visemes.Select((v, i) => new { v, i }).ToDictionary(x => x.v, x => x.i);
      var frames = new List<List<KeyValuePair<int, byte>>>();
      var prev = new Dictionary<string, byte>();
      foreach (var next in states)
      {
        frames.Add(prev.Keys.Union(next.Keys).Select(v =>
          new KeyValuePair<int, byte>(index[v], next.TryGetValue(v, out var w) ? w : (byte)0)).ToList());
        prev = next;
      }
      if (frames.Count == 1) frames.Add(frames[0]);
      var plain = frames.ToList();
      for (int i = 0; i + 1 < plain.Count; i++)
      {
        var offs = plain[i].Where(p => p.Value == 0 && !plain[i + 1].Any(q => q.Key == p.Key)).ToList();
        if (offs.Count > 0) frames[i + 1] = offs.Concat(plain[i + 1]).ToList();
      }

      int total = Math.Max(frames.Count, songLengthMs * 30 / 1000 + 30);
      var offsets = new uint[total + 1];
      using (var ms = new MemoryStream())
      {
        for (int i = 0; i < total; i++)
        {
          if (i < frames.Count)
            foreach (var p in frames[i].OrderBy(q => q.Key).ThenBy(q => q.Value))
            {
              ms.WriteByte((byte)p.Key);
              ms.WriteByte(p.Value);
            }
          offsets[i + 1] = (uint)ms.Position;
        }
        return new Lipsync.Lipsync
        {
          Version = 0,
          Subtype = 0,
          FrameRate = 30,
          Visemes = visemes.ToArray(),
          Players = new[] { "mic" },
          FrameIndices = offsets,
          FrameData = ms.ToArray()
        };
      }
    }
  }
}
