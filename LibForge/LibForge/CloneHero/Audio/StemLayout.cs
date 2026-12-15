using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace LibForge.CloneHero.Audio
{
  /// <summary>
  /// A Clone Hero song's audio left as it is: its stems listed in a "stem mogg" (a text file in the
  /// .mogg's place, read by RB4Native.exe), with no mixing or encoding. The channels are the stems'
  /// own, in the order Rock Band needs (drums first, as the drum mixes expect).
  ///
  /// Null when the stems can't be used as they are, and the song is encoded as before: a WAV stem,
  /// stems at different sample rates, a chart delay (the audio would have to move), or drum stems
  /// that make no Rock Band drum mix.
  /// </summary>
  public class StemLayout
  {
    /// <summary>The plan the songs.dta is written from (its stems have no Source).</summary>
    public AudioPlan Plan;
    /// <summary>The stem mogg: "STEMMOGG", then one stem path, or "silence N", per line.</summary>
    public string MoggText;
    public long Frames;

    class Stem
    {
      public string Role;
      public string Line; // the stem mogg's line
      public int Channels;
    }

    /// <param name="stemsDir">Where a .sng's stems are written (the .sng's own can't be read in place).</param>
    public static StemLayout TryPlan(CloneHeroSource src, Func<string, bool> hasPart, int delayMs,
      string stemsDir, string shortname, Action<string> log)
    {
      if (delayMs != 0)
      {
        log("The chart has a delay: the audio is encoded.");
        return null;
      }
      int rate = 0;
      long frames = 0;
      var found = new Dictionary<string, Stem>(StringComparer.OrdinalIgnoreCase);
      var names = new[] { "song", "guitar", "bass", "rhythm", "keys", "vocals", "vocals_1", "vocals_2",
        "drums", "drums_1", "drums_2", "drums_3", "drums_4", "crowd" };
      foreach (var name in names)
      {
        var file = src.FindFile(name, CloneHeroSource.AudioExtensions);
        if (file == null) continue;
        var data = src.ReadFile(file);
        if (!IsOgg(data) && !IsMp3(data))
        {
          log($"{file} is no Ogg or MP3 file: the audio is encoded.");
          return null;
        }
        int channels, stemRate;
        try
        {
          using (var s = AudioDecoder.Open(data, file))
          {
            channels = s.Channels;
            stemRate = s.SampleRate;
          }
        }
        catch (Exception e)
        {
          log($"Couldn't read {file} ({e.Message}): the audio is encoded.");
          return null;
        }
        if (channels < 1 || channels > 2 || (rate != 0 && stemRate != rate))
        {
          log($"{file} has {channels} channels at {stemRate} Hz: the audio is encoded.");
          return null;
        }
        rate = stemRate;
        frames = Math.Max(frames, IsOgg(data) ? OggFrames(data) : Mp3Frames(data, file));
        string path;
        if (src is FolderSource)
        {
          path = System.IO.Path.GetFullPath(System.IO.Path.Combine(src.Path, file));
        }
        else
        {
          var dir = System.IO.Path.Combine(stemsDir, shortname);
          Directory.CreateDirectory(dir);
          path = System.IO.Path.Combine(dir, System.IO.Path.GetFileName(file));
          File.WriteAllBytes(path, data);
        }
        found[name] = new Stem { Role = "backing", Line = path, Channels = channels };
      }
      if (found.Count == 0) return null;

      var stems = new List<Stem>();
      int drumMix = 0;
      Stem Take(string name)
      {
        if (!found.TryGetValue(name, out var s)) return null;
        found.Remove(name);
        return s;
      }
      Stem Silence(string role) => new Stem { Role = role, Line = "silence 2", Channels = 2 };

      // Drums: one kit, or kick / snare / kit as a Rock Band drum mix (mono or stereo as it allows).
      bool d0 = found.ContainsKey("drums"), d1 = found.ContainsKey("drums_1"), d2 = found.ContainsKey("drums_2"),
           d3 = found.ContainsKey("drums_3"), d4 = found.ContainsKey("drums_4");
      if (d0 || d1 || d2 || d3 || d4)
      {
        if (!hasPart("drum"))
        {
          foreach (var n in new[] { "drums", "drums_1", "drums_2", "drums_3", "drums_4" })
            if (found.ContainsKey(n)) stems.Add(Take(n));
        }
        else if (d0 && !d1 && !d2 && !d3 && !d4 && found["drums"].Channels == 2)
        {
          stems.Add(Take("drums"));
        }
        else if (!d0 && d1 && d2 && d3 && !d4)
        {
          int k = found["drums_1"].Channels, sn = found["drums_2"].Channels, kit = found["drums_3"].Channels;
          if (kit != 2) drumMix = -1;
          else if (k == 1 && sn == 1) drumMix = 1;
          else if (k == 1 && sn == 2) drumMix = 2;
          else if (k == 2 && sn == 2) drumMix = 3;
          else drumMix = -1;
          if (drumMix > 0) { stems.Add(Take("drums_1")); stems.Add(Take("drums_2")); stems.Add(Take("drums_3")); }
        }
        else if (!d0 && d1 && d2 && !d3 && !d4 && found["drums_1"].Channels == 1 && found["drums_2"].Channels == 2)
        {
          drumMix = 4;
          stems.Add(Take("drums_1"));
          stems.Add(Take("drums_2"));
        }
        else
        {
          drumMix = -1;
        }
        if (drumMix < 0)
        {
          log("The drum stems make no Rock Band drum mix: the audio is encoded.");
          return null;
        }
        if (hasPart("drum")) foreach (var s in stems) s.Role = "drum";
      }
      else if (hasPart("drum"))
      {
        stems.Add(Silence("drum"));
      }

      void Instrument(string role, params string[] files)
      {
        var taken = files.Select(Take).Where(s => s != null).ToList();
        foreach (var s in taken) s.Role = hasPart(role) ? role : "backing";
        if (taken.Count == 0 && hasPart(role)) taken.Add(Silence(role));
        stems.AddRange(taken);
      }
      Instrument("bass", "bass");
      Instrument("guitar", "guitar");
      Instrument("vocals", "vocals", "vocals_1", "vocals_2");
      // Everything left (song, keys, rhythm, crowd) is backing audio.
      foreach (var name in names)
      {
        var s = Take(name);
        if (s != null) stems.Add(s);
      }

      var plan = new AudioPlan { SampleRate = rate, DrumMix = drumMix };
      foreach (var s in stems)
        plan.Stems.Add(new AudioStem { Role = s.Role, Channels = s.Channels, Source = null });
      var text = new StringBuilder("STEMMOGG\n");
      foreach (var s in stems) text.Append(s.Line).Append('\n');
      return new StemLayout { Plan = plan, MoggText = text.ToString(), Frames = frames };
    }

    static bool IsOgg(byte[] d) => d.Length >= 4 && d[0] == 'O' && d[1] == 'g' && d[2] == 'g' && d[3] == 'S';
    static bool IsMp3(byte[] d) => d.Length >= 3 && ((d[0] == 'I' && d[1] == 'D' && d[2] == '3') || (d[0] == 0xFF && (d[1] & 0xE0) == 0xE0));

    /// <summary>An Ogg stream's length: its last granule position (Opus: less its pre-skip).</summary>
    static long OggFrames(byte[] d)
    {
      long last = 0;
      int preskip = 0;
      for (long pos = 0; pos + 27 <= d.Length && d[pos] == 'O' && d[pos + 1] == 'g' && d[pos + 2] == 'g' && d[pos + 3] == 'S';)
      {
        var granule = BitConverter.ToInt64(d, (int)pos + 6);
        int segments = d[pos + 26];
        long body = pos + 27 + segments;
        if (pos == 0 && body + 12 <= d.Length && Encoding.ASCII.GetString(d, (int)body, 8) == "OpusHead")
          preskip = d[body + 10] | (d[body + 11] << 8);
        if (granule > last) last = granule;
        long size = 0;
        for (int i = 0; i < segments && pos + 27 + i < d.Length; i++) size += d[pos + 27 + i];
        pos = body + size;
      }
      return Math.Max(0, last - preskip);
    }

    static long Mp3Frames(byte[] data, string file)
    {
      long frames = 0;
      using (var s = AudioDecoder.Open(data, file))
      {
        var buffer = new float[4096 * s.Channels];
        int n;
        while ((n = s.Read(buffer, 0, 4096)) > 0) frames += n;
      }
      return frames;
    }
  }
}
