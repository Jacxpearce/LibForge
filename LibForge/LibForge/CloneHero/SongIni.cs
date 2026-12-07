using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace LibForge.CloneHero
{
  /// <summary>
  /// Clone Hero song metadata, from a song.ini file or an SNG metadata section.
  /// Keys are case-insensitive. See
  /// https://github.com/TheNathannator/GuitarGame_ChartFormats/tree/main/doc/FileFormats/song.ini
  /// </summary>
  public class SongIni
  {
    public Dictionary<string, string> Values { get; }

    public SongIni()
    {
      Values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public SongIni(IDictionary<string, string> values) : this()
    {
      foreach (var kv in values)
        Values[kv.Key] = kv.Value;
    }

    public static SongIni Parse(byte[] data)
    {
      var ini = new SongIni();
      foreach (var rawLine in DecodeText(data).Split('\n'))
      {
        var line = rawLine.Trim();
        if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#") || line.StartsWith("//"))
          continue;
        if (line.StartsWith("[")) continue; // section header, e.g. [song]
        var eq = line.IndexOf('=');
        if (eq <= 0) continue;
        var key = line.Substring(0, eq).Trim();
        var value = line.Substring(eq + 1).Trim();
        if (key.Length > 0)
          ini.Values[key] = value;
      }
      return ini;
    }

    /// <summary>
    /// Decodes text that may be UTF-8 (with or without a BOM), UTF-16 with a BOM, or Latin-1.
    /// </summary>
    public static string DecodeText(byte[] data)
    {
      if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
        return Encoding.UTF8.GetString(data, 3, data.Length - 3);
      if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
        return Encoding.Unicode.GetString(data, 2, data.Length - 2);
      if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
        return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
      try
      {
        return new UTF8Encoding(false, true).GetString(data);
      }
      catch (DecoderFallbackException)
      {
        return Encoding.GetEncoding(1252).GetString(data);
      }
    }

    public string GetString(string key, string fallback = null)
    {
      return Values.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? StripFormatting(v) : fallback;
    }

    public int? GetInt(string key)
    {
      if (!Values.TryGetValue(key, out var v)) return null;
      v = v.Trim();
      if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)) return i;
      if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return (int)Math.Round(d);
      return null;
    }

    public int GetInt(string key, int fallback) => GetInt(key) ?? fallback;

    public double? GetDouble(string key)
    {
      if (!Values.TryGetValue(key, out var v)) return null;
      if (double.TryParse(v.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
      return null;
    }

    public bool? GetBool(string key)
    {
      if (!Values.TryGetValue(key, out var v)) return null;
      switch (v.Trim().ToLowerInvariant())
      {
        case "true":
        case "1":
        case "yes":
          return true;
        case "false":
        case "0":
        case "no":
          return false;
      }
      return null;
    }

    public bool GetBool(string key, bool fallback) => GetBool(key) ?? fallback;

    /// <summary>
    /// Removes Clone Hero rich-text tags like &lt;color=#FF0000&gt; and &lt;b&gt; from display strings.
    /// </summary>
    public static string StripFormatting(string s)
    {
      var sb = new StringBuilder(s.Length);
      int i = 0;
      while (i < s.Length)
      {
        if (s[i] == '<')
        {
          var close = s.IndexOf('>', i);
          if (close > i)
          {
            var tag = s.Substring(i + 1, close - i - 1).TrimStart('/').ToLowerInvariant();
            if (tag.StartsWith("color") || tag == "b" || tag == "i" || tag == "u" || tag == "s"
              || tag.StartsWith("size") || tag.StartsWith("alpha") || tag.StartsWith("material"))
            {
              i = close + 1;
              continue;
            }
          }
        }
        sb.Append(s[i]);
        i++;
      }
      return sb.ToString().Trim();
    }
  }
}
