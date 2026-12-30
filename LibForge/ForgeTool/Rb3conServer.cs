using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using DtxCS;
using DtxCS.DataTypes;
using GameArchives;
using GameArchives.STFS;
using LibForge.CloneHero;
using LibForge.Lipsync;
using LibForge.Midi;
using LibForge.Milo;
using LibForge.RBSong;
using LibForge.SongData;
using LibForge.Texture;
using LibForge.Util;

namespace ForgeTool
{
  /// <summary>
  /// Rock Band 3 packages (CON files) played by Rock Band 4 PC where they are, with no add-on made of them.
  ///
  /// Two commands, with the same reading of the folders (Scan) behind both:
  ///   rb3con-list   the launcher's: what is in the folders, as a text file, and it ends (List).
  ///   rb3con-serve  the game's: an index of every song, then answers on standard output to what the game asks on standard
  ///                 input, until the game ends (Serve).
  ///
  /// What the game has of a song, and where it comes from:
  ///   .songdta_ps4, .mogg.dta, .moggsong   made of songs.dta for every song at each start; a few KB, in the index
  ///   .mogg                                the package's own: the game is told where its bytes are ("audio")
  ///   .rbmid_ps4, .rbsong, .lipsync_ps4    converted when a song is about to be played ("chart")
  ///   .png_ps4                             converted when its picture is shown ("art")
  /// Everything is made by the same code as con2folder's, so a song's number, and with it its scores, are the same as those
  /// of the package converted and installed.
  ///
  /// The packages themselves are only ever read. Two files are kept, in user\rb3con next to the folders' own file:
  ///   read.bin     what was read of each package, so that only new and changed ones are opened again (LoadKept)
  ///   addons.txt   which add-on each song was given to the game in (AddOns)
  /// </summary>
  static class Rb3conServer
  {
    const int kDepth = 6;  // folders in folders that are looked into

    class Song
    {
      public Pack Pack;
      public string Text;         // its entry in songs.dta, decoded
      public string Folder;       // its name in its package: songs/<Folder>/<Folder>.mid
      public string Shortname;    // its name in the game: Folder in lower case, unless the game could not use that (Scan)
      public string Name, Artist; // as shown in the launcher's list
      public string Unreadable;   // why its reading failed; null when it did not. Kept with the package
      public string Skipped;      // why the game does not get it: Unreadable, or what Scan found; null when it does
      public string Content;      // what tells it from others of its name, when that was needed (ContentOf)
      public SongData Data;       // its .songdta_ps4, with the name and number the game gets
      public byte[] Read;         // the same as it was read, before Scan changed any of it
      public byte[] SongDta, MoggDta, MoggSong;  // the small files, as the game reads them
      public long MoggSize;
      public int Number = -1;     // the game asks for it by this: its place in the index
      public bool Renamed;        // not under its own name and number: it gets an add-on of its own (AddOns)
      public bool SameName;       // Renamed because another song has its name

      // Parsed when first needed: of a package kept from before, only the songs that are played are.
      public DataArray Dta => dta ?? (dta = (DataArray)DTX.FromDtaString(Text)[0]);
      DataArray dta;
    }

    // A CON file.
    class Pack
    {
      public string Path;
      public string Shown;     // its path in the player's folder
      public string Failed;    // why none of it could be read; null when it could
      public long Size, Time;  // the file's, as they were when it was read: unchanged, it is not read again
      public bool Doubtful;    // the disk failed somewhere in it: read again the next time
      public List<Song> Songs = new List<Song>();
      public IEnumerable<Song> Good => Songs.Where(s => s.Skipped == null);
    }

    // What the game takes for one add-on: some or all of the songs of one package.
    class AddOn
    {
      public Pack Pack;
      public string Label;  // its entitlement label, 16 characters: how the game knows it
      public List<Song> Songs;
      public byte[] Sfo;    // its param.sfo
    }

    // ---- What was read before ----

    // Reading a package means opening it, which for hundreds of them takes a while from a slow or sleeping disk. So what was
    // read is kept, and a package whose size and time are still the same is not opened again. Never kept: a package that
    // could not be read. Never used: what a ForgeTool of another build has written (Build), which may have read otherwise.
    static readonly Dictionary<string, Pack> kept = new Dictionary<string, Pack>(StringComparer.OrdinalIgnoreCase);
    static bool changed;  // something was read that is not in the file yet
    static readonly List<string> away = new List<string>();  // folders that are not there now (a drive not plugged in)

    // Where it is kept: one place for the launcher and the game, so that what one has read the other need not. It is found by
    // the folders' own file, as the game's user folder is another one for each player of its online mode.
    static string KeptFor(string foldersFile)
    {
      var folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(foldersFile)), "user", "rb3con");
      try { Directory.CreateDirectory(folder); } catch (Exception) { }
      return Path.Combine(folder, "read.bin");
    }

    // This build of all the code that reads: each assembly's own number, a new one whenever its code changes.
    static string Build => string.Join(" ", new[] { typeof(Rb3conServer), typeof(SongData), typeof(DTX), typeof(STFSPackage) }
      .Select(t => t.Assembly.ManifestModule.ModuleVersionId.ToString()));

    // Fills `kept` from the file. All of it or nothing: a file cut short or damaged only means that everything is read anew.
    // (The gzip's own checksum tells a damaged one.) Its layout is SaveKept's.
    static void LoadKept(string file)
    {
      try
      {
        if (!File.Exists(file)) return;
        var memory = new MemoryStream();
        using (var packed = new GZipStream(File.OpenRead(file), CompressionMode.Decompress)) packed.CopyTo(memory);
        memory.Position = 0;
        var reader = new BinaryReader(memory, Encoding.UTF8);
        if (reader.ReadString() != Build) return;
        var packs = new List<Pack>();
        for (var left = reader.ReadInt32(); left > 0; left--)
        {
          var pack = new Pack { Path = reader.ReadString(), Size = reader.ReadInt64(), Time = reader.ReadInt64() };
          for (var songs = reader.ReadInt32(); songs > 0; songs--)
          {
            var song = new Song { Pack = pack, Text = reader.ReadString(), Name = reader.ReadString(), Artist = reader.ReadString() };
            if (reader.ReadBoolean())
            {
              song.Unreadable = song.Skipped = reader.ReadString();
            }
            else
            {
              song.Folder = reader.ReadString();
              song.Read = reader.ReadBytes(reader.ReadInt32());
              song.Data = SongDataReader.ReadStream(new MemoryStream(song.Read));
              song.Shortname = song.Data.Shortname;
              song.MoggDta = reader.ReadBytes(reader.ReadInt32());
              song.MoggSize = reader.ReadInt64();
              var content = reader.ReadString();
              if (content.Length > 0) song.Content = content;
            }
            pack.Songs.Add(song);
          }
          packs.Add(pack);
        }
        foreach (var pack in packs) kept[pack.Path] = pack;
      }
      catch (Exception) { }  // read anew
    }

    // Writes the packages there are now, when that is anything new. Those of a folder that is not there at the moment (a drive
    // not plugged in) are kept too; those deleted are not.
    //
    // It is written beside the file and then put in its place, as the launcher and the game can both be doing this.
    static void SaveKept(string file, List<Pack> packs)
    {
      var keep = packs.Where(p => p.Failed == null && !p.Doubtful).ToList();
      keep.AddRange(kept.Values.Where(p => !keep.Contains(p) && away.Any(a => p.Path.StartsWith(a + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))));
      if (!changed && keep.Count == kept.Count) return;
      var part = file + "." + System.Diagnostics.Process.GetCurrentProcess().Id + ".part";
      try
      {
        var bytes = Bytes(stream =>
        {
          var writer = new BinaryWriter(stream, Encoding.UTF8);
          writer.Write(Build);
          writer.Write(keep.Count);
          foreach (var pack in keep)
          {
            writer.Write(pack.Path);
            writer.Write(pack.Size);
            writer.Write(pack.Time);
            writer.Write(pack.Songs.Count);
            foreach (var song in pack.Songs)
            {
              writer.Write(song.Text);
              writer.Write(song.Name ?? "");
              writer.Write(song.Artist ?? "");
              writer.Write(song.Unreadable != null);
              if (song.Unreadable != null)
              {
                writer.Write(song.Unreadable);
                continue;
              }
              writer.Write(song.Folder);
              Put(writer, song.Read);
              Put(writer, song.MoggDta);
              writer.Write(song.MoggSize);
              writer.Write(song.Content ?? "");
            }
          }
          writer.Flush();
        });
        using (var packed = new GZipStream(File.Create(part), CompressionLevel.Fastest)) packed.Write(bytes, 0, bytes.Length);
        File.Delete(file);
        File.Move(part, file);
      }
      catch (Exception)
      {
        // The other one (the launcher, the game) has it open or has just written it: theirs stays.
        try { File.Delete(part); } catch (Exception) { }
      }
    }

    // ---- The packages ----

    // A package, only read, and left to every other program: the game plays from it, the launcher reads the folders, and a
    // program may synchronize them, all at the same time (GameArchives' own takes the file for itself).
    class SharedFile : IFile
    {
      readonly string path;
      public SharedFile(string path) { this.path = path; }
      public string Name => Path.GetFileName(path);
      public IDirectory Parent => null;
      public long Size => new FileInfo(path).Length;
      public bool Compressed => false;
      public long CompressedSize => Size;
      public IDictionary<string, object> ExtendedInfo { get; } = new Dictionary<string, object>();
      public byte[] GetBytes() => File.ReadAllBytes(path);
      public Stream Stream => GetStream();
      public Stream GetStream() => File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }

    // Whether a file is a package, by its first four bytes: they have no ending of their own.
    static bool IsPackage(string path)
    {
      try
      {
        using (var file = new SharedFile(path).GetStream())
        {
          var magic = new byte[4];
          if (file.Read(magic, 0, 4) != 4) return false;
          var text = Encoding.ASCII.GetString(magic);
          return text == "CON " || text == "LIVE" || text == "PIRS";
        }
      }
      catch (Exception) { return false; }
    }

    // The packages in a folder and the folders in it, in the order of their names: the ones kept from before, or new ones
    // still to be read.
    static void Find(string folder, int depth, List<Pack> found)
    {
      FileInfo[] files;
      string[] folders;
      try
      {
        files = new DirectoryInfo(folder).GetFiles();  // with their sizes and times: no file is opened for them
        folders = Directory.GetDirectories(folder);
      }
      catch (Exception) { return; }
      Array.Sort(files, (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
      Array.Sort(folders, StringComparer.OrdinalIgnoreCase);
      foreach (var file in files)
      {
        // (A program that synchronizes the folder keeps its half-written files there under such names.)
        if (file.Name.StartsWith(".") || file.Name.EndsWith(".tmp") || file.Name.EndsWith(".part")) continue;
        var pack = new Pack { Path = Path.Combine(folder, file.Name) };
        try
        {
          pack.Size = file.Length;
          pack.Time = file.LastWriteTimeUtc.Ticks;
        }
        catch (Exception) { continue; }  // gone since
        if (kept.TryGetValue(pack.Path, out var before) && before.Size == pack.Size && before.Time == pack.Time) found.Add(before);
        else if (IsPackage(pack.Path)) found.Add(pack);
      }
      if (depth >= kDepth) return;
      foreach (var inner in folders)
        if (!Path.GetFileName(inner).StartsWith(".")) Find(inner, depth + 1, found);
    }

    // Where the songs are in a package; it throws without one (a save, a title update).
    static IDirectory SongsOf(STFSPackage con) => con.RootDirectory.GetDirectory("songs");

    // Reads a package's songs, unless it is one kept from before. `folder`: the player's, that it was found in.
    static Pack Read(Pack pack, string folder)
    {
      pack.Shown = pack.Path.Substring(folder.TrimEnd('\\', '/').Length).TrimStart('\\', '/');
      if (pack.Songs.Count > 0) return pack;  // kept
      changed = true;
      try
      {
        using (var con = STFSPackage.OpenFile(new SharedFile(pack.Path)))
        {
          var root = SongsOf(con);
          foreach (var entry in Entries(root.GetFile("songs.dta").GetBytes())) pack.Songs.Add(ReadSong(entry, root, pack));
        }
        if (pack.Songs.Count == 0) pack.Failed = "no songs in it";
      }
      catch (Exception e)
      {
        pack.Failed = e.Message;
      }
      return pack;
    }

    // The entries of a songs.dta, one a song, each as its own text. Taken apart here, before any is parsed, for two reasons:
    // one entry that cannot be parsed does not take a whole package's songs with it; and each can be decoded by its own
    // (encoding ...), as a package merged of several has entries of both kinds.
    //
    // It only follows the brackets, and what may have one in it that does not count: comments, "texts" and 'symbols'.
    static List<string> Entries(byte[] bytes)
    {
      var latin1 = Encoding.GetEncoding(28591);  // each byte a character, and back
      var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
      var text = latin1.GetString(bytes, start, bytes.Length - start);
      var entries = new List<string>();
      int depth = 0, begin = 0;
      void Add(int end)
      {
        var entry = text.Substring(begin, end - begin);
        var utf8 = start == 3 || Regex.IsMatch(entry, @"\(\s*'?encoding'?\s+[""']?utf-?8", RegexOptions.IgnoreCase);
        entries.Add((utf8 ? Encoding.UTF8 : Encoding.GetEncoding(1252)).GetString(latin1.GetBytes(entry)));
      }
      for (var i = 0; i < text.Length; i++)
      {
        switch (text[i])
        {
          case ';':
            i = text.IndexOf('\n', i);
            if (i < 0) i = text.Length;
            break;
          case '"':
            i = text.IndexOf('"', i + 1);
            if (i < 0) i = text.Length;
            break;
          case '\'':
            var close = text.IndexOfAny(new[] { '\'', '\n' }, i + 1);
            if (close >= 0 && text[close] == '\'') i = close;
            break;
          case '(':
            if (depth++ == 0) begin = i;
            break;
          case ')':
            if (depth > 0 && --depth == 0) Add(i + 1);
            break;
        }
      }
      if (depth > 0) Add(text.Length);
      return entries;
    }

    // A song, from its entry and the few files of it that say whether it can be played. What is wrong with it goes into
    // Unreadable. Of its audio only the head is read.
    static Song ReadSong(string text, IDirectory root, Pack pack)
    {
      // Its name first, for the list, should the rest not be readable.
      var name = Regex.Match(text, @"\(\s*'?name'?\s+""([^""]*)""");
      var song = new Song { Pack = pack, Text = text, Name = name.Success ? name.Groups[1].Value : "?", Artist = "" };
      try
      {
        var dta = song.Dta;
        song.Name = dta.Array("name")?.String(1) ?? "?";
        song.Artist = dta.Array("artist")?.String(1) ?? "";
        song.Folder = dta.Array("song").Array("name").Any(1).Split('/').Last();
        song.Data = SongDataConverter.ToSongData(dta);
        song.Read = Bytes(s => SongDataWriter.WriteStream(song.Data, s));
        song.Shortname = song.Data.Shortname;
        var folder = root.GetDirectory(song.Folder);
        folder.GetFile(song.Folder + ".mid");
        var mogg = folder.GetFile(song.Folder + ".mogg");
        song.MoggSize = mogg.Size;
        using (var stream = mogg.GetStream())
        {
          var version = ReadInt(stream);
          // 10: plain Vorbis, as customs have it. From 11 on it is encrypted (the discs' and the store's songs).
          if (version != 10) throw new Exception(version > 10 && version < 32 ? "its audio is encrypted" : "its audio cannot be read");
          var moggDta = PkgCreator.MakeMoggDta(dta, -3.0f).ToFileString();
          song.MoggDta = Encoding.UTF8.GetBytes(TrimChannels(moggDta, Channels(stream)));
        }
      }
      catch (Exception e)
      {
        song.Unreadable = song.Skipped = e.Message;
        if (e is IOException) pack.Doubtful = true;
      }
      return song;
    }

    // Four bytes, little-endian; -1 at the end.
    static int ReadInt(Stream stream)
    {
      var b = new byte[4];
      return stream.Read(b, 0, 4) == 4 ? BitConverter.ToInt32(b, 0) : -1;
    }

    // The channels of a mogg whose version was just read, from its Vorbis header; 0 when it can't tell. (Where the audio
    // starts, then an Ogg page: 27 bytes, its segments' sizes, and in it 01 "vorbis", the version, and the channels.)
    static int Channels(Stream stream)
    {
      var at = ReadInt(stream);
      if (at <= 0 || at >= stream.Length) return 0;
      stream.Position = at;
      var page = new byte[27];
      if (stream.Read(page, 0, 27) != 27 || Encoding.ASCII.GetString(page, 0, 4) != "OggS") return 0;
      var rest = new byte[page[26] + 12];
      if (stream.Read(rest, 0, rest.Length) != rest.Length) return 0;
      var id = page[26];
      return rest[id] == 1 && Encoding.ASCII.GetString(rest, id + 1, 6) == "vorbis" ? rest[id + 11] : 0;
    }

    // A mogg.dta with no channel past those its mogg has, which would crash the game's mixer (some packs' mistake): the
    // launcher does the same to the add-ons (dlc.cpp, TrimChannelList).
    static readonly Regex kEntry = new Regex(@"\(\s*([A-Za-z_][A-Za-z0-9_]*)\s*\(([-0-9.\s]*)\)\s*\)");
    static string TrimChannels(string text, int channels)
    {
      if (channels <= 0) return text;
      return kEntry.Replace(text, m =>
      {
        var name = m.Groups[1].Value;
        var perChannel = name == "pans" || name == "vols" || name == "cores";
        var values = m.Groups[2].Value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        var kept = perChannel
          ? values.Take(channels).ToArray()
          : values.Where(v => v.Contains(".") || int.Parse(v, CultureInfo.InvariantCulture) < channels).ToArray();
        if (kept.Length == values.Length) return m.Value;
        return kept.Length == 0 ? "" : m.Value.Substring(0, m.Groups[2].Index - m.Index) + string.Join(" ", kept) +
          m.Value.Substring(m.Groups[2].Index + m.Groups[2].Length - m.Index);
      });
    }

    // What a writer that wants a stream writes, as bytes.
    static byte[] Bytes(Action<Stream> write)
    {
      using (var memory = new MemoryStream())
      {
        write(memory);
        return memory.ToArray();
      }
    }

    // The names of the songs that come with the game: they are in its archives, so they cannot be looked up as the add-ons'.
    static readonly HashSet<string> kDisc = new HashSet<string>((
      "aintmessinround albert alloveryou alonetime apassagetobangkok arabella atnightindreams bethany birthinreverse " +
      "blackcorridor blackstreak browneyedgirl btm_mode_intro casablanca caughtupinyou cedarwoodroad centuries closercloser " +
      "coldclearlight constantdisaster crossthatline deadblack dreamgenie feastandthefamine fever_bk followyoudown " +
      "freefallingwarning fridayiminlove good hailtotheking hallsofvalhalla historyrepeats hourofrats hurryupandwait iamelectric " +
      "ibetmylife igstutorial1 igstutorial2 imissthemisery irecognize iwillfollow kickitout knockemdown lazaretto lightthefuse " +
      "lightupthenight littlemisscantbewrong littlewhitechurch mainstreamkid meangirls metropolis milwaukee miracleman " +
      "mygodisthesun neverletemholdyaback noonelikeyou noplaceforme painkiller2 panama pistolwhipped prayer recession " +
      "rockandrollhoochiekoo rudeboys shadow shortskirtlongjacket sink skydiver somebodytoldme somp spiders startaband " +
      "stillintoyou superunknownrb4 suspiciousminds thatsmell theimpressionthatiget theoneilove theseeker thesehands thewarrior " +
      "thewolf tonguetied toysintheattic trueconfessional turnitaround uptownfunk vbomb violentshiver whatsup " +
      "youmakelovingfun yourlove").Split(' '));

    // The songs of the add-ons that are installed: each name, and the folders of that name. The add-ons are those the launcher
    // has turned on (rb4_addons.txt, next to the folders' own file) and those in addcont, there one or two folders down.
    static Dictionary<string, List<string>> Installed(string foldersFile)
    {
      var game = Path.GetDirectoryName(Path.GetFullPath(foldersFile));
      var addons = new List<string>();
      try
      {
        addons.AddRange(File.ReadAllLines(Path.Combine(game, "rb4_addons.txt")).Select(l => l.Trim()).Where(l => l != "" && l[0] != '#'));
      }
      catch (Exception) { }
      foreach (var root in new[] { Path.Combine(game, "addcont"), Path.Combine(game, "user", "addcont") })
      {
        try
        {
          foreach (var addon in Directory.GetDirectories(root).SelectMany(Directory.GetDirectories))
          {
            addons.Add(addon);
            if (!Directory.Exists(Path.Combine(addon, "sce_sys"))) addons.AddRange(Directory.GetDirectories(addon));
          }
        }
        catch (Exception) { }
      }
      var songs = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
      foreach (var addon in addons)
      {
        try
        {
          var folder = Path.Combine(addon, "songs");
          if (!Directory.Exists(folder)) continue;
          foreach (var song in Directory.GetDirectories(folder))
          {
            var name = Path.GetFileName(song);
            if (!songs.TryGetValue(name, out var folders)) songs.Add(name, folders = new List<string>());
            folders.Add(song);
          }
        }
        catch (Exception) { }
      }
      return songs;
    }

    // Whether a song's name is that of another one which the game has from its disc or an add-on. The same number means that it
    // is this very song, converted and installed as well: then the names have to stay the same.
    static bool IsTaken(Song song, Dictionary<string, List<string>> installed)
    {
      if (kDisc.Contains(song.Shortname)) return true;
      if (!installed.TryGetValue(song.Shortname, out var folders)) return false;
      foreach (var folder in folders)
      {
        try
        {
          using (var file = File.OpenRead(Path.Combine(folder, Path.GetFileName(folder) + ".songdta_ps4")))
          {
            file.Position = 4;
            if ((uint)ReadInt(file) == song.Data.SongId) return false;
          }
        }
        catch (Exception) { }
      }
      return true;
    }

    // Another name, and with it another number: for a song that the game has not had under its own. Its new number is made
    // of the new name, as every converted song's is, so it is the same at each start and so are the scores.
    static void Rename(Song song, string shortname)
    {
      song.Renamed = true;
      song.Shortname = song.Data.Shortname = shortname;
      song.Data.SongId = (uint)((shortname.GetHashCode() & 0xFFFFFF) + 90000000);  // as SongDataConverter's
    }

    // What a song is, whatever it is called: its notes' MD5 and the size of its audio. Only asked for when two songs have one
    // name, as the package has to be opened for it; kept with the package from then on.
    static string ContentOf(Song song)
    {
      if (song.Content != null) return song.Content;
      changed = true;
      using (var con = STFSPackage.OpenFile(new SharedFile(song.Pack.Path)))
      using (var md5 = System.Security.Cryptography.MD5.Create())
      {
        var notes = SongsOf(con).GetDirectory(song.Folder).GetFile(song.Folder + ".mid").GetBytes();
        return song.Content = BitConverter.ToString(md5.ComputeHash(notes)).Replace("-", "").ToLowerInvariant() + song.MoggSize;
      }
    }

    // Every package of the folders, its songs with the names and numbers that the game gets.
    //
    // The game finds a song's files by its name, so no two songs can have the same:
    //   - the very same song in two packages is played from the first;
    //   - another chart, or another song altogether, gets a name of its own, made of its notes (toxic_8598b3d).
    // The first is that by the order of the folders and of the files' names. (So a new package that sorts before an old one
    // and has a song of the same name takes the name over, and the old one's scores stay behind with its number.)
    //
    // Its number is 24 bits of its name's hash, so two songs can also have the same number: the second gets the next one.
    //
    // `anew`: every package is opened, also those that look unchanged (the launcher's Check now).
    static List<Pack> Scan(string foldersFile, string keptFile, bool anew)
    {
      if (!anew) LoadKept(keptFile);
      var packs = new List<Pack>();
      var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
      foreach (var line in File.ReadAllLines(foldersFile, Encoding.UTF8))
      {
        var folder = line.Trim();
        if (folder.Length == 0 || folder[0] == '#') continue;
        if (!Directory.Exists(folder)) away.Add(folder.TrimEnd('\\', '/'));
        var found = new List<Pack>();
        Find(folder, 0, found);
        packs.AddRange(found.Where(p => paths.Add(p.Path)).Select(p => Read(p, folder)));
      }
      var names = new Dictionary<string, List<Song>>(StringComparer.OrdinalIgnoreCase);
      var numbers = new HashSet<uint>();
      var installed = Installed(foldersFile);
      foreach (var pack in packs)
      {
        foreach (var song in pack.Good.ToList())
        {
          // The game looks for an add-on's songs with a pattern, "*/*.songdta*", and takes a parenthesis in a folder's name for
          // a part of that: it never finds tool-opiate(nht)1x. Nor 4.00amaltv11x, for its dot. Anything else but plain
          // letters is left out with them.
          var plain = Regex.Replace(song.Shortname, "[^a-z0-9_-]", "_");
          if (plain != song.Shortname) Rename(song, plain);
          // A song's data is kept by its name alone, not by its add-on's too. So of two add-ons with a song of one name, the
          // game shows the first it has read for both. Its number stays, and so do its scores: only its folder is called
          // otherwise. (rb3con.cpp finds it by either name, as the other song can come and go after the game has noted one.)
          if (IsTaken(song, installed)) song.Shortname = song.Data.Shortname = song.Shortname + "_con";
          // Another song of the packages has the name already: the same one, or not?
          if (!names.TryGetValue(song.Shortname, out var others))
          {
            names.Add(song.Shortname, new List<Song> { song });
            continue;
          }
          try
          {
            var same = others.FirstOrDefault(o => ContentOf(o) == ContentOf(song));
            if (same != null)
            {
              song.Skipped = $"the same chart as in {same.Pack.Shown}";
              continue;
            }
          }
          catch (Exception e)
          {
            song.Skipped = e.Message;
            continue;
          }
          others.Add(song);
          Rename(song, song.Shortname.Substring(0, Math.Min(song.Shortname.Length, 48)) + "_" + song.Content.Substring(0, 7));
          song.SameName = true;
        }
        var songs = pack.Good.ToList();
        if (songs.Count == 0) continue;
        foreach (var song in songs)
        {
          while (!numbers.Add(song.Data.SongId)) song.Data.SongId++;
          song.SongDta = Bytes(s => SongDataWriter.WriteStream(song.Data, s));  // only now: with its last name and number
          // The very text con2folder writes.
          song.MoggSong = Encoding.UTF8.GetBytes(DTX.FromDtaString(
            $"(mogg_path \"{song.Shortname}.mogg\")\r\n(midi_path \"{song.Shortname}.rbmid\")\r\n").ToFileString());
        }
      }
      SaveKept(keptFile, packs);
      return packs;
    }

    // The add-ons that the game is given for the packages.
    //
    // It would be one a package, if packages never changed. But the game keeps a list of its own, with the saves: which songs
    // are in which add-on, by the add-on's label. And
    //   - it does not look into an add-on again that is on its list, so a song that has come to it is never found;
    //   - it does not change a song's add-on once that is noted, so under a new label the old songs could not be loaded.
    // So the songs of an add-on stay together under the label they first had, and those that come to the package later get one
    // more add-on, with a label that is new to the game. addons.txt says which: a line each, "label<TAB>number<TAB>number...",
    // only ever added to.
    //
    // What this cannot help: songs moved from one package to another while some of theirs stay behind, and songs taken out of
    // a package. The game has the wrong list then until its "Rebuild Song Cache".
    static List<AddOn> AddOns(List<Pack> packs, string file)
    {
      var known = new Dictionary<uint, string>();  // a song's number -> the label it was given out under
      var labels = new HashSet<string>();          // all there ever were: none is given out twice
      try
      {
        foreach (var line in File.ReadAllLines(file))
        {
          var fields = line.Split('\t');
          labels.Add(fields[0]);
          foreach (var number in fields.Skip(1)) known[uint.Parse(number, CultureInfo.InvariantCulture)] = fields[0];
        }
      }
      catch (Exception) { }  // the first time
      var addons = new List<AddOn>();
      var used = new HashSet<string>();   // the labels in this start's list
      var fresh = new StringBuilder();    // the lines to add to the file
      void Add(Pack pack, List<Song> songs, string label)
      {
        var datas = songs.Select(s => s.Data).ToList();
        addons.Add(new AddOn { Pack = pack, Label = label, Songs = songs,
          Sfo = PkgCreator.MakeParamSfo("UP8802-CUSA02084_00-" + label, PkgCreator.GenDesc(datas), false) });
        used.Add(label);
      }
      // One with a new label, made as con2folder makes it: of the numbers and count of `named`.
      void AddNew(Pack pack, List<Song> songs, List<SongData> named)
      {
        if (songs.Count == 0) return;
        var label = PkgCreator.GenId(named);
        for (var n = 0; !labels.Add(label); n++) label = label.Substring(0, 12) + n.ToString("D4");
        Add(pack, songs, label);
        fresh.Append(label + string.Concat(songs.Select(s => "\t" + s.Data.SongId.ToString(CultureInfo.InvariantCulture))) + "\n");
      }
      // First the add-ons the game has had, then the new ones: a label is never taken from the songs that have it.
      var rest = new List<KeyValuePair<Pack, List<Song>>>();
      foreach (var pack in packs)
      {
        var left = new List<Song>();
        foreach (var group in pack.Good.GroupBy(s => known.TryGetValue(s.Data.SongId, out var label) ? label : ""))
        {
          // (Songs that went to another package, with some of their add-on's still in the first: one add-on is one package's.)
          if (group.Key == "" || used.Contains(group.Key)) left.AddRange(group);
          else Add(pack, group.ToList(), group.Key);
        }
        rest.Add(new KeyValuePair<Pack, List<Song>>(pack, left));
      }
      foreach (var pair in rest)
      {
        // Those under their own names together. Their label is made as if no song had been renamed for its characters, and as if
        // those with another's name were not there: what con2folder gives the package, and what the game may know it by.
        AddNew(pair.Key, pair.Value.Where(s => !s.Renamed).ToList(),
          pair.Value.Where(s => !s.SameName).Select(s => s.Renamed ? SongDataReader.ReadStream(new MemoryStream(s.Read)) : s.Data).ToList());
        // Each renamed one by itself: why it has its name can change with what else there is.
        foreach (var song in pair.Value.Where(s => s.Renamed)) AddNew(pair.Key, new List<Song> { song }, new List<SongData> { song.Data });
      }
      try
      {
        if (fresh.Length > 0) File.AppendAllText(file, fresh.ToString());
      }
      catch (Exception) { }  // the songs are there all the same
      return addons;
    }

    // ---- The launcher's list ----

    // A text that fits in a field of a line.
    static string Clean(string text) => (text ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

    // Two kinds of lines (rb3con_folders.cpp, Parse):
    //   P<TAB>path<TAB>name shown<TAB>why none of it is played      a package
    //   S<TAB>title<TAB>artist<TAB>why it is not played             each of its songs, after it
    // The last field is empty when all is well.
    public static void List(string foldersFile, string output, bool anew)
    {
      var text = new StringBuilder();
      foreach (var pack in Scan(foldersFile, KeptFor(foldersFile), anew))
      {
        text.Append($"P\t{Clean(pack.Path)}\t{Clean(pack.Shown)}\t{Clean(pack.Failed)}\n");
        foreach (var song in pack.Songs) text.Append($"S\t{Clean(song.Name)}\t{Clean(song.Artist)}\t{Clean(song.Skipped)}\n");
      }
      Replace(output, new UTF8Encoding(false).GetBytes(text.ToString()));
    }

    // Writes a file so that nobody finds half of it.
    static void Replace(string path, byte[] data)
    {
      File.WriteAllBytes(path + ".part", data);
      File.Delete(path);
      File.Move(path + ".part", path);
    }

    // ---- The game's index, and its songs as it asks for them ----

    // Bytes, or a text as UTF-8, after their count.
    static void Put(BinaryWriter writer, byte[] data)
    {
      writer.Write(data.Length);
      writer.Write(data);
    }

    static void Put(BinaryWriter writer, string text) => Put(writer, Encoding.UTF8.GetBytes(text));

    // The index (rb3con.cpp, Load), little-endian, a text or a file being its size and its bytes:
    //   "RBC1", count of add-ons, and for each
    //     the package's path, its label, its param.sfo, count of songs, and for each
    //       name, .songdta_ps4, .mogg.dta, .moggsong, the .mogg's size (8 bytes), whether it has a picture (4 bytes)
    //
    // Then, on standard output, "ready ..." with words for the log, and from there on a line for each line of the game's:
    //   audio N, art N, chart N   ->   ok [answer], or failed [why]
    // where N is the song's place in the index. art and chart leave their files in `work`, which the game reads before it
    // asks the next. It ends when standard input does.
    public static void Serve(string foldersFile, string index, string work)
    {
      var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
      var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
      Console.SetOut(TextWriter.Null);  // the converters' own words
      Directory.CreateDirectory(work);
      var packs = Scan(foldersFile, KeptFor(foldersFile), false);
      var songs = new List<Song>();
      var addons = AddOns(packs, Path.Combine(Path.GetDirectoryName(KeptFor(foldersFile)), "addons.txt"));
      Replace(index, Bytes(stream =>
      {
        var writer = new BinaryWriter(stream);
        writer.Write(0x31434252);  // "RBC1"
        writer.Write(addons.Count);
        foreach (var addon in addons)
        {
          Put(writer, addon.Pack.Path);
          Put(writer, addon.Label);
          Put(writer, addon.Sfo);
          writer.Write(addon.Songs.Count);
          foreach (var song in addon.Songs)
          {
            song.Number = songs.Count;
            songs.Add(song);
            Put(writer, song.Shortname);
            Put(writer, song.SongDta);
            Put(writer, song.MoggDta);
            Put(writer, song.MoggSong);
            writer.Write(song.MoggSize);
            writer.Write(song.Data.AlbumArt ? 1 : 0);
          }
        }
        writer.Flush();
      }));
      var skipped = packs.Sum(p => p.Songs.Count) - songs.Count;
      var playable = packs.Count(p => p.Good.Any());
      output.WriteLine($"ready {playable} packages, {songs.Count} songs; {packs.Count - playable} packages and {skipped} songs left out; {packs.Count(p => kept.TryGetValue(p.Path, out var before) && before == p)} as read before");
      // The first conversion takes the longest (the code is compiled as it runs): done now, before the player needs one.
      if (songs.Count > 0)
      {
        try { Convert(songs[0], "chart", work); } catch (Exception) { }
      }
      string line;
      while ((line = input.ReadLine()) != null)
      {
        try
        {
          var words = line.Split(' ');
          output.WriteLine("ok " + Convert(songs[int.Parse(words[1], CultureInfo.InvariantCulture)], words[0], work));
        }
        catch (Exception e)
        {
          output.WriteLine("failed " + Clean(e.Message));
        }
      }
    }

    // One part of a song for the game; the answer that goes with it.
    static string Convert(Song song, string part, string work)
    {
      using (var con = STFSPackage.OpenFile(new SharedFile(song.Pack.Path)))
      {
        var folder = SongsOf(con).GetDirectory(song.Folder);
        switch (part)
        {
          case "audio":
            // Where its bytes are in the package: "offset:length" each.
            return string.Join(" ", STFSPackage.ExtentsOf(folder.GetFile(song.Folder + ".mogg")).Select(e => $"{e.Key}:{e.Value}"));
          case "art":
            File.WriteAllBytes(Path.Combine(work, "art"), Bytes(s => TextureWriter.WriteStream(
              TextureConverter.MiloPngToTexture(folder.GetFileAtPath($"gen/{song.Folder}_keep.png_xbox").GetStream()), s)));
            return "";
          case "chart":
            var midi = MidiCS.MidiFileReader.FromBytes(folder.GetFile(song.Folder + ".mid").GetBytes());
            var hopo = song.Dta.Array("song").Array("hopo_threshold")?.Int(1) ?? 170;
            File.WriteAllBytes(Path.Combine(work, "rbmid"), Bytes(s => RBMidWriter.WriteStream(RBMidConverter.ToRBMid(midi, hopo, null), s)));
            File.WriteAllBytes(Path.Combine(work, "rbsong"), Bytes(s => new RBSongResourceWriter(s).WriteStream(RBSongConverter.MakeRBSong(song.Dta, midi))));
            Lipsync lipsync;
            try
            {
              lipsync = LipsyncConverter.FromMilo(MiloFile.ReadFromStream(folder.GetFileAtPath($"gen/{song.Folder}.milo_xbox").GetStream()));
            }
            catch (Exception)
            {
              lipsync = CloneHeroConverter.EmptyLipsync(song.Dta.Array("song_length")?.Int(1) ?? 300000);  // closed mouths
            }
            File.WriteAllBytes(Path.Combine(work, "lipsync"), Bytes(s => new LipsyncWriter(s).WriteStream(lipsync)));
            return "";
          default:
            throw new Exception("unknown part " + part);
        }
      }
    }
  }
}
