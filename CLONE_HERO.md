# Clone Hero → Rock Band 4 conversion

This fork can convert Clone Hero songs into an RB4 PS4 package, the same way
LibForge already converts RB3 CON customs.

## What it accepts

- Song folders containing `notes.mid` or `notes.chart`, plus `song.ini` and audio
- `.sng` files (Clone Hero / YARG single-file songs)
- A parent folder: every song folder and `.sng` file underneath it is converted into one pack

Audio stems can be `.ogg` (Vorbis or Opus), `.opus`, `.mp3` or `.wav`.

## Using it

**Command line**

```
ForgeTool.exe ch2pkg [--scee] [--id 16CHARIDENTIFIER] [--desc "Description"] [--quality 0.7] [--jobs N] [--no-volume-pad] <input...> <output_dir>
ForgeTool.exe ch2gp4 [same options] <input...> <output_dir>
```

`ch2pkg` writes `<content id>.pkg` into the output folder. `ch2gp4` writes a
`.gp4` project and the song files instead.

- `--quality` sets Vorbis quality from -0.1 to 1.0. The default 0.7 is about 224 kbps per
  stereo pair.
- `--jobs` sets how many songs convert at the same time. The default is the number of CPU
  cores, up to 6.
- `--folder` also writes the extracted PKG contents to `<output_dir>\<content id>\`:
  `sce_sys\param.sfo` plus `songs\<shortname>\...`, the same layout you get by extracting the
  PKG with a PKG editor. `ch2folder` writes only the folder, with no PKG.
- `--short-folder-name` names that folder with only the 16-character ID, dropping the
  `UP8802-CUSA02084_00-` (or `EP8802-CUSA02901_00-`) prefix.

The CON converter has the same option: `con2folder <input_con_or_folder> <output_dir>` on
the command line, and an **Extracted folder** checkbox in the GUI. Both converters also
have the **Short folder name** option (`--short-folder-name` on the command line).

**GUI**

On ForgeToolGUI's start screen, click **Convert Clone Hero Songs to RB4** (it's also under
**Tools → Convert Clone Hero songs to PKG**). Add folders or `.sng` files, or drag them
onto the list, choose an **Output** (PKG file, Extracted folder, or both) and optionally **Short folder name**, then build. The work runs in the background and the log
shows progress and warnings.

## What gets converted, and how

| Clone Hero | Rock Band 4 result |
|---|---|
| `PART GUITAR`, `PART BASS`, `PART DRUMS`, `PART VOCALS`, `HARM1-3` | Kept |
| `.chart` files | Turned into a Rock Band–style MIDI first (`ChartFileReader`) |
| Charts with only some difficulties (often just Expert) | Missing difficulties are copied from the nearest one; Easy keeps one gem per chord |
| Open notes | Removed (RB has no opens) |
| Tap notes | Become forced HOPOs |
| 5-lane drums | Folded to 4-lane: orange → green cymbal, green → green tom |
| Star power on note 103 (old GH format) | Moved to overdrive note 116 |
| Rhythm, co-op guitar, keys, 6-fret (GHL), Pro guitar | Dropped with a warning |
| `.chart` lyrics (no pitches) | Can't become a vocal part; skipped with a warning |
| Missing BEAT track, `[end]` event or drum mix events | Generated |
| `song.ini` `delay` / `.chart` `Offset` | Applied by trimming or padding the audio |
| Audio stems | Decoded, resampled if needed, and encoded into one multichannel `.mogg` |
| `album.png` / `album.jpg` | Album art |
| `diff_*` values | Rock Band difficulty tiers |
| Genre text | Nearest Rock Band genre (unknown genres map to "Other") |

**Audio layout.** Instrument stems are kept on their own channels only when the chart has
that part, so the game can mute them when you miss. Everything else (`song`, `keys`,
`rhythm`, `crowd`) is mixed into one stereo backing track. Drum stems map to Rock Band
drum mixes:

- `drums_1` + `drums_2` + `drums_3` (+ `drums_4`) → kick / snare / kit (mix 3)
- `drums_1` + `drums_2` → mono kick + kit (mix 4)
- `drums` alone, or anything else → stereo kit (mix 0)

**Lipsync.** Clone Hero songs have no lip sync, so a silent one is generated.

**Encoding speed.** Audio is encoded by `LibForgeVorbis.dll`, which is the official libvorbis
compiled for this project (see `Dependencies/LibForgeVorbis`). The build copies it into `x64\`
and `x86\` folders next to the program. On Linux, the same code encoded 60 seconds of
14-channel audio in about 5 seconds on one core. If the DLL is missing or fails to load,
the converter logs a note and falls back to the much slower pure-C# encoder. Songs also
convert in parallel, one per CPU core.

## Code map

All of the new code is in `LibForge/LibForge/CloneHero/`:

| File | Role |
|---|---|
| `CloneHeroSource.cs` | Opens a folder or `.sng`; case-insensitive file lookup; `FindSongs` scans folders |
| `SngFile.cs` | `.sng` container reader |
| `SongIni.cs` | `song.ini` / SNG metadata parser |
| `NoteChart.cs` | Editable absolute-tick chart model; converts to a MidiCS `MidiFile` |
| `MidiChartReader.cs` | Tolerant MIDI reader (MidiCS's reader crashes on some meta events) |
| `ChartFileReader.cs` | `.chart` parser, including Clone Hero HOPO rules |
| `RockBandMidiAdapter.cs` | All of the Clone Hero → Rock Band chart fixes |
| `Audio/AudioSources.cs` | Decoders (NVorbis, NLayer, Concentus, WAV) plus stereo, resample, offset and mix stages |
| `Audio/AudioPlanner.cs` | Maps stems to mogg channels and builds the DTA `tracks`/`pans`/`vols` |
| `Audio/MoggWriter.cs` | Multichannel Vorbis encode (native libvorbis, or OggVorbisEncoder as a fallback) and the mogg header/seek table |
| `Audio/NativeVorbis.cs` | Loads `LibForgeVorbis.dll` for the right CPU architecture |
| `CloneHeroConverter.cs` | Ties everything together into a `DLCSong`; builds the `songs.dta` entry |

The command-line verbs are in `ForgeTool/Program.cs`. The GUI tab is
`ForgeToolGUI/Inspectors/CloneHeroConversionInspector.cs`.

## Status

This code was written without being compiled or run. Expect to fix some compile
errors on the first build, and test on a console before sharing packages. Things to check first:

1. A `.mid` song with separate stems: audio sync, and that a missed note mutes its stem
2. A `.chart` song: HOPOs and sustains look right
3. A `.sng` with Opus audio
4. A chart with only Expert: the generated lower difficulties
5. A 5-lane drum chart

Known gaps: no venue or lighting, no lip sync, and no vocal pitches from `.chart`.
`LibForgeVorbis.dll` has been tested on Linux built from the same source, but not yet on Windows.
