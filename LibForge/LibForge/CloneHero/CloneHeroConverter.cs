using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using DtxCS;
using DtxCS.DataTypes;
using LibForge.CloneHero.Audio;
using LibForge.Midi;
using LibForge.RBSong;
using LibForge.SongData;
using LibForge.Util;

namespace LibForge.CloneHero
{
  public class CloneHeroConvertOptions
  {
    /// <summary>Folder for the generated .mogg files. They must stay until the PKG is built.</summary>
    public string WorkDir = Path.Combine(Path.GetTempPath(), "forgetool_ch_work");
    /// <summary>Vorbis quality from -0.1 to 1.0 (0.7 is roughly 224 kbps per stereo pair).</summary>
    public float AudioQuality = 0.7f;
    /// <summary>How many songs to convert at the same time. Each song uses about one CPU core.</summary>
    public int MaxParallelSongs = Math.Max(1, Math.Min(Environment.ProcessorCount, 6));
    /// <summary>Lower all channel volumes by 3 dB, like the CON converter's default.</summary>
    public bool PadVolumes = true;
    /// <summary>
    /// When set, a song's audio stems are kept as they are, listed in a stem mogg for RB4Native.exe
    /// (see <see cref="Audio.StemLayout"/>), with no encoding; a .sng's stems are written here. A song
    /// whose stems can't be used as they are is encoded as before.
    /// </summary>
    public string StemsDir;
  }

  /// <summary>
  /// Converts Clone Hero song folders and .sng files into RB4 DLC songs,
  /// ready for <see cref="PkgCreator.BuildPkg(List{DLCSong}, string, string, bool, string, Action{string})"/>.
  /// </summary>
  public static class CloneHeroConverter
  {
    /// <summary>Reads only the metadata, for listing songs before converting.</summary>
    public static SongData.SongData PeekMetadata(string path)
    {
      var src = CloneHeroSource.Open(path);
      var ini = src.Ini;
      var shortname = MakeShortname(ini.GetString("artist") ?? "", ini.GetString("name") ?? Path.GetFileName(path));
      return new SongData.SongData
      {
        Name = ini.GetString("name") ?? Path.GetFileNameWithoutExtension(path.TrimEnd('\\', '/')),
        Artist = ini.GetString("artist") ?? "Unknown Artist",
        Shortname = shortname,
        SongId = (uint)((shortname.GetHashCode() & 0xFFFFFF) + 90000000)
      };
    }

    public static List<DLCSong> ConvertSongs(IEnumerable<string> paths, CloneHeroConvertOptions options, Action<string> log, Action<string> warn = null)
    {
      options = options ?? new CloneHeroConvertOptions();
      log = log ?? (_ => { });
      var list = paths.ToList();
      var results = new DLCSong[list.Count];
      var usedShortnames = new HashSet<string>();
      var parallel = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.MaxParallelSongs) };
      if (list.Count > 1 && parallel.MaxDegreeOfParallelism > 1)
        log($"Converting {list.Count} songs, up to {Math.Min(list.Count, parallel.MaxDegreeOfParallelism)} at a time.");
      Parallel.For(0, list.Count, parallel, i =>
      {
        var path = list[i];
        var label = Path.GetFileName(path.TrimEnd('\\', '/'));
        try
        {
          log($"[{label}] converting {path}...");
          results[i] = ConvertSong(path, options,
            msg => log($"[{label}] {msg.TrimStart()}"),
            msg => (warn ?? log)($"[{label}] Warning: {msg}"),
            usedShortnames);
          log($"[{label}] done.");
        }
        catch (Exception e)
        {
          log($"[{label}] Error: {e.Message}");
        }
      });
      return results.Where(r => r != null).ToList();
    }

    /// <param name="usedShortnames">Shortnames already in the package; the new song's is added. Prevents collisions.</param>
    public static DLCSong ConvertSong(string path, CloneHeroConvertOptions options, Action<string> log, Action<string> warn,
      ISet<string> usedShortnames = null)
    {
      options = options ?? new CloneHeroConvertOptions();
      log = log ?? (_ => { });
      warn = warn ?? log;
      var src = CloneHeroSource.Open(path);
      var ini = src.Ini;

      // ---------- Chart ----------
      NoteChart chart;
      bool fromChartFile;
      int delayMs = ini.GetInt("delay", 0);
      var midFile = src.FindFile("notes.mid");
      var chartFile = src.FindFile("notes.chart");
      if (midFile != null)
      {
        chart = MidiChartReader.Read(src.ReadFile(midFile));
        fromChartFile = false;
      }
      else if (chartFile != null)
      {
        var reader = new ChartFileReader(warn, ini.GetInt("hopo_frequency"), ini.GetBool("eighthnote_hopo", false));
        chart = reader.Read(SongIni.DecodeText(src.ReadFile(chartFile)));
        fromChartFile = true;
        // .chart [Song] values fill in anything song.ini doesn't have
        foreach (var kv in reader.SongSection)
        {
          var key = kv.Key.ToLowerInvariant();
          if (key == "previewstart") key = "preview_start_time_seconds";
          if (!ini.Values.ContainsKey(key)) ini.Values[key] = kv.Value;
        }
        if (delayMs == 0 && reader.SongSection.TryGetValue("Offset", out var offset)
          && double.TryParse(offset, NumberStyles.Float, CultureInfo.InvariantCulture, out var offsetSec))
          delayMs = (int)Math.Round(offsetSec * 1000);
      }
      else
      {
        throw new Exception("No notes.mid or notes.chart found");
      }

      var adapter = new RockBandMidiAdapter(chart, ini, warn);
      adapter.Adapt(fromChartFile);
      Func<string, bool> hasPart = role =>
      {
        switch (role)
        {
          case "drum": return adapter.HasPart("PART DRUMS");
          case "bass": return adapter.HasPart("PART BASS");
          case "guitar": return adapter.HasPart("PART GUITAR");
          case "vocals": return adapter.VocalParts > 0;
        }
        return false;
      };
      if (!new[] { "drum", "bass", "guitar", "vocals" }.Any(hasPart))
        throw new Exception("The chart has no guitar, bass, drums or vocals part that Rock Band 4 can play");

      var name = Truncate(ini.GetString("name") ?? Path.GetFileNameWithoutExtension(path.TrimEnd('\\', '/')), 200);
      var artist = Truncate(ini.GetString("artist") ?? "Unknown Artist", 200);
      var shortname = MakeShortname(artist, name);
      if (usedShortnames != null)
      {
        lock (usedShortnames)
        {
          var baseName = shortname;
          for (int n = 2; !usedShortnames.Add(shortname); n++)
            shortname = baseName + "_" + n;
        }
      }

      // ---------- Audio ----------
      Directory.CreateDirectory(options.WorkDir);
      var moggPath = Path.Combine(options.WorkDir, shortname + "_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".mogg");
      AudioPlan plan;
      long frames;
      var stems = options.StemsDir == null ? null
        : StemLayout.TryPlan(src, hasPart, delayMs, options.StemsDir, shortname, log);
      if (stems != null)
      {
        log("listing the audio stems (no encoding)...");
        plan = stems.Plan;
        frames = stems.Frames;
        File.WriteAllText(moggPath, stems.MoggText);
      }
      else
      {
        log("mixing and encoding audio...");
        using (plan = AudioPlanner.Plan(src, hasPart, delayMs, warn))
        {
          frames = MoggWriter.Write(plan.Stems, plan.SampleRate, moggPath, options.AudioQuality, log);
        }
      }
      var songLengthMs = (int)(frames * 1000L / plan.SampleRate);

      // ---------- MIDI ----------
      adapter.SetDrumMix(plan.DrumMix);
      var hopoThreshold = fromChartFile ? 170 : (ini.GetInt("hopo_frequency") ?? (ini.GetBool("eighthnote_hopo", false) ? 250 : 170));
      // Band animation (made from the chart, as Onyx does): the parts' moods as [idle]/[play] texts
      var moods = AutoAnimation.AddMoods(chart);
      MidiCS.MidiFile mf = chart.ToMidiFile(name);
      RBMid rbmid;
      try
      {
        rbmid = RBMidConverter.ToRBMid(mf, hopoThreshold, warn);
      }
      catch (Exception e) when (adapter.VocalParts > 0)
      {
        warn($"Vocals couldn't be converted ({e.Message}); converting without them.");
        chart.Tracks.RemoveAll(t => t.Name == "PART VOCALS" || t.Name.StartsWith("HARM"));
        mf = chart.ToMidiFile(name);
        rbmid = RBMidConverter.ToRBMid(mf, hopoThreshold, warn);
      }

      // ---------- songs.dta entry ----------
      var previewMs = ini.GetInt("preview_start_time") ?? -1;
      if (previewMs < 0 && ini.GetDouble("preview_start_time_seconds") is double previewSec)
        previewMs = (int)(previewSec * 1000);
      if (previewMs >= 0) previewMs -= delayMs;
      if (previewMs < 0 || previewMs >= songLengthMs) previewMs = (int)(songLengthMs * 0.3);
      var previewEnd = Math.Min(songLengthMs, previewMs + 30000);

      var albumArtFile = src.FindFile("album", CloneHeroSource.ImageExtensions);
      Texture.Texture artwork = null;
      if (albumArtFile != null)
      {
        try
        {
          using (var ms = new MemoryStream(src.ReadFile(albumArtFile)))
          using (var img = Image.FromStream(ms))
            artwork = Texture.TextureConverter.ToTexture(img);
        }
        catch (Exception e)
        {
          warn($"Couldn't convert album art: {e.Message}");
        }
      }

      var dtaText = BuildDta(ini, shortname, name, artist, plan, adapter, hasPart, songLengthMs, previewMs, previewEnd, hopoThreshold, artwork != null);
      var songDta = DTX.FromDtaString(dtaText).Array(0);
      var songData = SongDataConverter.ToSongData(songDta);

      // Camera cuts and the singer's lip-sync, made from the chart (AutoAnimation)
      var cameraCuts = AutoAnimation.CameraCuts(chart, moods, songLengthMs / 1000.0, shortname.Aggregate(17, (h, c) => h * 31 + c));
      Lipsync.Lipsync lipsync = null;
      try
      {
        lipsync = AutoAnimation.MakeLipsync(chart, songLengthMs);
      }
      catch (Exception e)
      {
        warn($"Couldn't make the lip-sync ({e.Message}); the singer's mouth won't move.");
      }

      return new DLCSong
      {
        SongData = songData,
        Lipsync = lipsync ?? EmptyLipsync(songLengthMs),
        Mogg = GameArchives.Util.LocalFile(moggPath),
        MoggDta = PkgCreator.MakeMoggDta(songDta, options.PadVolumes ? -3.0f : 0.0f),
        MoggSong = DTX.FromDtaString($"(mogg_path \"{songData.Shortname}.mogg\")\r\n(midi_path \"{songData.Shortname}.rbmid\")\r\n"),
        RBMidi = rbmid,
        Artwork = artwork,
        RBSong = RBSongConverter.MakeRBSong(songDta, mf, cameraCuts)
      };
    }

    // ---------------- helpers ----------------

    public static string MakeShortname(string artist, string name)
    {
      string Clean(string s) => Regex.Replace(RemoveDiacritics(s ?? "").ToLowerInvariant(), "[^a-z0-9]", "");
      var a = Clean(artist);
      var n = Clean(name);
      var core = (a.Length > 0 ? a.Substring(0, Math.Min(10, a.Length)) : "") + n;
      if (core.Length == 0) core = "song";
      if (core.Length > 24) core = core.Substring(0, 24);
      // stable short hash so different songs with similar names don't collide
      uint hash = 2166136261;
      foreach (var c in (artist ?? "") + "\u0001" + (name ?? ""))
      {
        hash ^= c;
        hash *= 16777619;
      }
      return "ch" + core + (hash % 10000).ToString("0000");
    }

    static string RemoveDiacritics(string s)
    {
      var normalized = s.Normalize(NormalizationForm.FormD);
      var sb = new StringBuilder();
      foreach (var c in normalized)
        if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
          sb.Append(c);
      return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    static string Truncate(string s, int maxUtf8Bytes)
    {
      s = s.Replace("\r", " ").Replace("\n", " ").Trim();
      while (Encoding.UTF8.GetByteCount(s) > maxUtf8Bytes)
        s = s.Substring(0, s.Length - 1);
      return s;
    }

    static string DtaString(string s) => "\"" + s.Replace("\\", "/").Replace("\"", "'").Replace(";", ",") + "\"";

    // Rock Band 3 difficulty tier thresholds (tiers 1-6; anything below the first is tier 0 "warmup")
    static readonly Dictionary<string, int[]> RankTiers = new Dictionary<string, int[]>
    {
      { "drum",   new[] { 124, 151, 178, 242, 345, 448 } },
      { "guitar", new[] { 139, 176, 221, 267, 333, 409 } },
      { "bass",   new[] { 135, 181, 228, 293, 364, 436 } },
      { "vocals", new[] { 132, 175, 218, 279, 353, 427 } },
      { "band",   new[] { 163, 215, 243, 267, 292, 345 } },
    };

    static int RankValue(string instrument, int? chDifficulty, bool present)
    {
      if (!present) return 0;
      var tier = chDifficulty.HasValue && chDifficulty.Value >= 0 ? Math.Min(6, chDifficulty.Value) : 3;
      return tier == 0 ? 1 : RankTiers[instrument][tier - 1];
    }

    static readonly string[][] GenreMap =
    {
      new[] { "alternative", "alternative", "alt" },
      new[] { "blues", "blues" },
      new[] { "classical", "classical", "orchestral" },
      new[] { "classicrock", "classic rock" },
      new[] { "country", "country", "bluegrass", "folk" },
      new[] { "emo", "emo", "post-hardcore" },
      new[] { "fusion", "fusion", "jazz fusion" },
      new[] { "glam", "glam", "hair metal" },
      new[] { "grunge", "grunge" },
      new[] { "hiphoprap", "hip hop", "hip-hop", "rap", "hiphop" },
      new[] { "indierock", "indie" },
      new[] { "jazz", "jazz", "swing", "big band" },
      new[] { "jrock", "j-rock", "jrock", "j-pop", "anime", "visual kei" },
      new[] { "latin", "latin", "salsa" },
      new[] { "numetal", "nu metal", "nu-metal", "numetal" },
      new[] { "metal", "metal", "metalcore", "djent", "thrash", "death", "black metal", "doom", "deathcore" },
      new[] { "new_wave", "new wave", "synthpop", "synth-pop" },
      new[] { "novelty", "novelty", "comedy", "meme", "video game", "game", "soundtrack" },
      new[] { "popdanceelectronic", "electronic", "edm", "dance", "dubstep", "techno", "house", "trance", "electro" },
      new[] { "poprock", "pop rock", "pop-rock", "pop punk", "pop" },
      new[] { "prog", "prog", "progressive" },
      new[] { "punk", "punk", "hardcore", "ska punk" },
      new[] { "reggaeska", "reggae", "ska" },
      new[] { "rbsoulfunk", "r&b", "rnb", "soul", "funk", "disco", "motown" },
      new[] { "southernrock", "southern rock", "southern" },
      new[] { "inspirational", "christian", "gospel", "worship" },
      new[] { "rock", "rock", "hard rock", "post-rock", "surf", "rockabilly" },
    };

    static string MapGenre(string chGenre)
    {
      if (string.IsNullOrWhiteSpace(chGenre)) return "rock";
      var g = chGenre.ToLowerInvariant();
      foreach (var entry in GenreMap)
        for (int i = 1; i < entry.Length; i++)
          if (g.Contains(entry[i])) return entry[0];
      return "other";
    }

    /// <summary>
    /// The song's source: its song.ini's icon (Clone Hero's source icon, such as gh3), as "ch_" and the
    /// icon (so a chart of a Rock Band game's song stays apart from that game's own songs), else
    /// ugc_plus, which Rock Band 4 PC shows as "Customs". --origin replaces it for every song.
    /// </summary>
    static string OriginOf(SongIni ini)
    {
      var icon = (ini.GetString("icon") ?? "").Trim().ToLowerInvariant();
      var code = new StringBuilder();
      foreach (var c in icon)
        if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) code.Append(c);
      if (code.Length == 0) return "ugc_plus";
      var origin = "ch_" + code;
      return origin.Length > 17 ? origin.Substring(0, 17) : origin;
    }

    static string BuildDta(SongIni ini, string shortname, string name, string artist, AudioPlan plan,
      RockBandMidiAdapter adapter, Func<string, bool> hasPart, int songLengthMs, int previewStart, int previewEnd,
      int hopoThreshold, bool hasArt)
    {
      var yearMatch = Regex.Match(ini.GetString("year") ?? "", @"\d{4}");
      var year = yearMatch.Success ? int.Parse(yearMatch.Value) : 2000;
      var album = Truncate(ini.GetString("album") ?? "", 200);
      var track = ini.GetInt("album_track") ?? ini.GetInt("track") ?? 1;
      if (track < 0 || track > short.MaxValue) track = 1;
      var gender = (ini.GetString("vocal_gender") ?? "").ToLowerInvariant().StartsWith("f") ? "female" : "male";

      var drum = RankValue("drum", ini.GetInt("diff_drums"), hasPart("drum"));
      var guitar = RankValue("guitar", ini.GetInt("diff_guitar"), hasPart("guitar"));
      var bass = RankValue("bass", ini.GetInt("diff_bass"), hasPart("bass"));
      var vocals = RankValue("vocals", ini.GetInt("diff_vocals"), hasPart("vocals"));
      int? bandDiff = ini.GetInt("diff_band");
      if (!bandDiff.HasValue || bandDiff < 0)
      {
        var diffs = new[] { "diff_drums", "diff_guitar", "diff_bass", "diff_vocals" }
          .Select(k => ini.GetInt(k)).Where(d => d.HasValue && d >= 0).Select(d => d.Value).ToList();
        bandDiff = diffs.Count > 0 ? (int)Math.Round(diffs.Average()) : 3;
      }
      var band = RankValue("band", bandDiff, true);

      var sb = new StringBuilder();
      sb.AppendLine($"({shortname}");
      sb.AppendLine($"  (name {DtaString(name)})");
      sb.AppendLine($"  (artist {DtaString(artist)})");
      sb.AppendLine("  (master TRUE)");
      sb.AppendLine("  (song");
      sb.AppendLine($"    (name \"songs/{shortname}/{shortname}\")");
      sb.AppendLine($"    (tracks {plan.TracksDta})");
      sb.AppendLine($"    (vocal_parts {adapter.VocalParts})");
      sb.AppendLine($"    (pans {plan.PansDta})");
      sb.AppendLine($"    (vols {plan.VolsDta})");
      sb.AppendLine($"    (cores ({string.Join(" ", Enumerable.Repeat("-1", plan.TotalChannels))}))");
      sb.AppendLine("  )");
      sb.AppendLine("  (song_id 0)");
      sb.AppendLine($"  (rank (drum {drum}) (guitar {guitar}) (bass {bass}) (vocals {vocals}) (keys 0) (real_keys 0) (band {band}))");
      sb.AppendLine($"  (genre {MapGenre(ini.GetString("genre"))})");
      sb.AppendLine($"  (vocal_gender {gender})");
      sb.AppendLine($"  (year_released {year})");
      sb.AppendLine($"  (album_art {(hasArt ? "TRUE" : "FALSE")})");
      if (album.Length > 0) sb.AppendLine($"  (album_name {DtaString(album)})");
      sb.AppendLine($"  (album_track_number {track})");
      sb.AppendLine($"  (preview {previewStart} {previewEnd})");
      sb.AppendLine($"  (song_length {songLengthMs})");
      sb.AppendLine($"  (hopo_threshold {hopoThreshold})");
      sb.AppendLine($"  (game_origin {OriginOf(ini)})");
      sb.AppendLine(")");
      return sb.ToString();
    }

    /// <summary>A lipsync file with one silent player, long enough for the song.</summary>
    static Lipsync.Lipsync EmptyLipsync(int songLengthMs)
    {
      var frames = Math.Max(1, songLengthMs * 30 / 1000 + 30);
      return new Lipsync.Lipsync
      {
        Version = 0,
        Subtype = 0,
        FrameRate = 30,
        Visemes = new string[0],
        Players = new[] { "mic" },
        FrameIndices = new uint[frames + 1],
        FrameData = new byte[0]
      };
    }
  }
}
