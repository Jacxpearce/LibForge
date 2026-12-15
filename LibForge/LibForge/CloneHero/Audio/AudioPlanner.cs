using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace LibForge.CloneHero.Audio
{
  /// <summary>
  /// Decides how a Clone Hero song's audio stems map onto Rock Band mogg channels.
  /// Instrument stems are kept separate (so the game can mute them on a miss) only
  /// when the chart has that part; everything else is mixed into a stereo backing track.
  /// </summary>
  public class AudioPlan : IDisposable
  {
    public List<AudioStem> Stems = new List<AudioStem>();
    public int SampleRate;
    /// <summary>Rock Band drum mix number (0 = stereo kit, 3 = kick/snare/kit, 4 = mono kick + kit).</summary>
    public int DrumMix;
    public int TotalChannels => Stems.Sum(s => s.Channels);

    /// <summary>The "tracks" list for songs.dta, e.g. ((drum (0 1)) (bass (2 3))).</summary>
    public string TracksDta
    {
      get
      {
        var sb = new StringBuilder("(");
        int ch = 0;
        var byRole = new Dictionary<string, List<int>>();
        var order = new List<string>();
        foreach (var s in Stems)
        {
          var channels = Enumerable.Range(ch, s.Channels).ToList();
          ch += s.Channels;
          if (s.Role == "backing") continue;
          if (!byRole.ContainsKey(s.Role)) { byRole[s.Role] = new List<int>(); order.Add(s.Role); }
          byRole[s.Role].AddRange(channels);
        }
        foreach (var role in order)
          sb.Append($"({role} ({string.Join(" ", byRole[role])}))");
        sb.Append(")");
        return sb.ToString();
      }
    }

    public string PansDta
    {
      get
      {
        var pans = new List<string>();
        foreach (var s in Stems)
        {
          if (s.Channels == 1) pans.Add("0.0");
          else { pans.Add("-1.0"); pans.Add("1.0"); }
        }
        return "(" + string.Join(" ", pans) + ")";
      }
    }

    public string VolsDta => "(" + string.Join(" ", Enumerable.Repeat("0.0", TotalChannels)) + ")";

    public void Dispose()
    {
      foreach (var s in Stems) s.Source?.Dispose();
    }
  }

  public static class AudioPlanner
  {
    /// <param name="hasPart">Which Rock Band parts the converted chart has (drum, bass, guitar, vocals).</param>
    /// <param name="delayMs">Clone Hero chart delay: positive means notes play later relative to the audio.</param>
    public static AudioPlan Plan(CloneHeroSource src, Func<string, bool> hasPart, int delayMs, Action<string> warn)
    {
      var opened = new Dictionary<string, IAudioSource>(StringComparer.OrdinalIgnoreCase);
      IAudioSource OpenStem(string baseName)
      {
        var file = src.FindFile(baseName, CloneHeroSource.AudioExtensions);
        if (file == null) return null;
        try
        {
          var s = AudioDecoder.Open(src.ReadFile(file), file);
          opened[baseName] = s;
          return s;
        }
        catch (Exception e)
        {
          warn($"Couldn't decode {file}: {e.Message}. It will be left out.");
          return null;
        }
      }

      var names = new[] { "song", "guitar", "bass", "rhythm", "keys", "vocals", "vocals_1", "vocals_2",
        "drums", "drums_1", "drums_2", "drums_3", "drums_4", "crowd" };
      foreach (var n in names) OpenStem(n);
      if (opened.Count == 0)
        throw new Exception("No audio files found (expected song.ogg, guitar.ogg, etc.)");

      // Pick an output rate the Vorbis encoder supports well; prefer the song stem's rate
      var firstRate = (opened.ContainsKey("song") ? opened["song"] : opened.Values.First()).SampleRate;
      var rate = firstRate >= 40000 && firstRate <= 50000 ? firstRate : 44100;
      var offsetFrames = -(long)Math.Round(delayMs / 1000.0 * rate);

      IAudioSource Prepare(IAudioSource s)
      {
        IAudioSource stereo = new StereoSource(s);
        if (stereo.SampleRate != rate) stereo = new ResampleSource(stereo, rate);
        if (offsetFrames != 0) stereo = new OffsetSource(stereo, offsetFrames);
        return stereo;
      }
      IAudioSource Take(string name)
      {
        if (!opened.TryGetValue(name, out var s)) return null;
        opened.Remove(name);
        return Prepare(s);
      }
      IAudioSource Mix(params IAudioSource[] sources)
      {
        var list = sources.Where(x => x != null).ToList();
        if (list.Count == 0) return null;
        return list.Count == 1 ? list[0] : new MixSource(list);
      }

      var plan = new AudioPlan { SampleRate = rate, DrumMix = 0 };
      var backing = new List<IAudioSource>();

      // --- Drums (always first: Rock Band's drum mixes assume channels 0..n) ---
      bool d1 = opened.ContainsKey("drums_1"), d2 = opened.ContainsKey("drums_2"),
           d3 = opened.ContainsKey("drums_3"), d4 = opened.ContainsKey("drums_4"), d0 = opened.ContainsKey("drums");
      var drumStems = new List<AudioStem>();
      if (d1 && d2 && d3 && !d0)
      {
        // Clone Hero: drums_1 kick, drums_2 snare, drums_3 cymbals, drums_4 toms
        drumStems.Add(new AudioStem { Role = "drum", Channels = 2, Source = Take("drums_1") });
        drumStems.Add(new AudioStem { Role = "drum", Channels = 2, Source = Take("drums_2") });
        drumStems.Add(new AudioStem { Role = "drum", Channels = 2, Source = Mix(Take("drums_3"), Take("drums_4")) });
        plan.DrumMix = 3;
      }
      else if (d1 && d2 && !d3 && !d4 && !d0)
      {
        drumStems.Add(new AudioStem { Role = "drum", Channels = 1, Source = Take("drums_1") });
        drumStems.Add(new AudioStem { Role = "drum", Channels = 2, Source = Take("drums_2") });
        plan.DrumMix = 4;
      }
      else
      {
        var kit = Mix(Take("drums"), Take("drums_1"), Take("drums_2"), Take("drums_3"), Take("drums_4"));
        if (kit != null) drumStems.Add(new AudioStem { Role = "drum", Channels = 2, Source = kit });
        plan.DrumMix = 0;
      }
      if (hasPart("drum")) plan.Stems.AddRange(drumStems);
      else
      {
        backing.AddRange(drumStems.Select(s => s.Source));
        plan.DrumMix = 0;
      }

      void AddInstrument(string role, params string[] files)
      {
        var mixed = Mix(files.Select(Take).ToArray());
        if (mixed == null) return;
        if (hasPart(role)) plan.Stems.Add(new AudioStem { Role = role, Channels = 2, Source = mixed });
        else backing.Add(mixed);
      }
      AddInstrument("bass", "bass");
      AddInstrument("guitar", "guitar");
      AddInstrument("vocals", "vocals", "vocals_1", "vocals_2");

      // Every charted part needs audio channels of its own: Rock Band 4 looks up the playing
      // instrument's channels (to mute them on a miss) and crashes when the part has none, as
      // in a song with only song.ogg. Such a part gets two silent channels; drums go first, as
      // the drum mixes expect.
      foreach (var role in new[] { "drum", "bass", "guitar", "vocals" })
      {
        if (!hasPart(role) || plan.Stems.Any(s => s.Role == role)) continue;
        var silent = new AudioStem { Role = role, Channels = 2, Source = new SilentSource(rate) };
        if (role == "drum") { plan.Stems.Insert(0, silent); plan.DrumMix = 0; }
        else plan.Stems.Add(silent);
        warn($"No {role} audio of its own: the {role} part gets silent channels.");
      }

      // Everything left (song, keys, rhythm, crowd) is backing audio
      foreach (var name in opened.Keys.ToList())
        backing.Add(Take(name));
      var back = Mix(backing.ToArray());
      if (back != null)
        plan.Stems.Add(new AudioStem { Role = "backing", Channels = 2, Source = back });
      // libvorbis encodes six channels as 5.1: its sixth is the LFE, kept to the lowest
      // frequencies, so the last stem's right channel (usually the backing's) lost everything
      // but its bass, and the band played from the left. A seventh, silent channel makes it
      // an uncoupled stream, every channel full range.
      if (plan.TotalChannels == 6)
        plan.Stems.Add(new AudioStem { Role = "backing", Channels = 1, Source = new SilentSource(rate) });
      return plan;
    }
  }
}
