using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LibForge.CloneHero
{
  /// <summary>
  /// A Clone Hero song, either an extracted song folder or a .sng container.
  /// File lookups are case-insensitive.
  /// </summary>
  public abstract class CloneHeroSource
  {
    /// <summary>Path of the folder or .sng file.</summary>
    public string Path { get; protected set; }
    public SongIni Ini { get; protected set; }
    public abstract IEnumerable<string> FileNames { get; }
    public abstract byte[] ReadFile(string name);

    public string DisplayName
    {
      get
      {
        var name = Ini.GetString("name");
        var artist = Ini.GetString("artist");
        if (name != null && artist != null) return $"{artist} - {name}";
        return name ?? System.IO.Path.GetFileNameWithoutExtension(Path.TrimEnd('\\', '/'));
      }
    }

    public bool HasFile(string name) => FindFile(name) != null;

    /// <summary>Returns the real stored name for a case-insensitive file name, or null.</summary>
    public string FindFile(string name)
    {
      return FileNames.FirstOrDefault(f => string.Equals(f, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Finds the first file with the given base name and any of the given extensions.</summary>
    public string FindFile(string baseName, params string[] extensions)
    {
      foreach (var ext in extensions)
      {
        var f = FindFile(baseName + ext);
        if (f != null) return f;
      }
      return null;
    }

    public static readonly string[] AudioExtensions = { ".ogg", ".opus", ".mp3", ".wav" };
    public static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg" };

    public static CloneHeroSource Open(string path)
    {
      if (Directory.Exists(path)) return new FolderSource(path);
      if (File.Exists(path))
      {
        if (SngFile.IsSng(path)) return new SngSource(path);
        // Allow pointing at song.ini / notes.mid inside a folder
        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        if (IsSongFolder(dir)) return new FolderSource(dir);
      }
      throw new ArgumentException($"{path} is not a Clone Hero song folder or .sng file");
    }

    public static bool IsSongFolder(string dir)
    {
      if (!Directory.Exists(dir)) return false;
      return Directory.EnumerateFiles(dir).Any(f =>
      {
        var n = System.IO.Path.GetFileName(f).ToLowerInvariant();
        return n == "notes.mid" || n == "notes.chart";
      });
    }

    /// <summary>
    /// Finds every song folder and .sng file at or below the given path.
    /// </summary>
    public static List<string> FindSongs(string path)
    {
      var results = new List<string>();
      if (File.Exists(path))
      {
        results.Add(path);
        return results;
      }
      if (!Directory.Exists(path)) return results;
      var pending = new Stack<string>();
      pending.Push(path);
      while (pending.Count > 0)
      {
        var dir = pending.Pop();
        if (IsSongFolder(dir))
        {
          results.Add(dir);
        }
        try
        {
          foreach (var f in Directory.EnumerateFiles(dir, "*.sng"))
            results.Add(f);
          foreach (var d in Directory.EnumerateDirectories(dir))
            pending.Push(d);
        }
        catch (UnauthorizedAccessException) { }
      }
      results.Sort(StringComparer.OrdinalIgnoreCase);
      return results;
    }
  }

  public class FolderSource : CloneHeroSource
  {
    readonly List<string> files;

    public FolderSource(string dir)
    {
      Path = dir;
      files = Directory.EnumerateFiles(dir).Select(f => System.IO.Path.GetFileName(f)).ToList();
      var ini = FindFile("song.ini");
      Ini = ini != null ? SongIni.Parse(ReadFile(ini)) : new SongIni();
    }

    public override IEnumerable<string> FileNames => files;

    public override byte[] ReadFile(string name)
    {
      var real = FindFile(name) ?? throw new FileNotFoundException($"{name} not found in {Path}");
      return File.ReadAllBytes(System.IO.Path.Combine(Path, real));
    }
  }

  public class SngSource : CloneHeroSource
  {
    readonly SngFile sng;

    public SngSource(string file)
    {
      Path = file;
      sng = SngFile.Open(file);
      Ini = new SongIni(sng.Metadata);
    }

    public override IEnumerable<string> FileNames => sng.Files.Select(f => f.Name);

    public override byte[] ReadFile(string name)
    {
      var entry = sng.Find(name) ?? throw new FileNotFoundException($"{name} not found in {Path}");
      return sng.ReadFile(entry);
    }
  }
}
