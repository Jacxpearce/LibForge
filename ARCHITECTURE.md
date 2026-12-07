# LibForge architecture

A map of the codebase for anyone adding features. LibForge reads, writes and
converts the file formats of Harmonix's **Forge** engine (Rock Band 4, Rock
Band VR, Fuser), and converts Rock Band 3 era customs (Xbox 360 CON packages)
into RB4 PS4 packages and RBVR archives.

## Layout

```
010/                     010 Editor binary templates — the format "specs"
Dependencies/            Vendored libraries (formerly git submodules)
  DtxCS/                 Harmonix DTA/DTB script format (read, write, DTB serialize)
  GameArchives/          Reads archives: STFS/CON, ARK, PS4 PKG/PFS, ...
  LibOrbisPkg/           Builds PS4 .pkg files from .gp4 projects
  MidiCS.dll             Prebuilt MIDI file library (no source in repo)
LibForge/LibForge.sln    The solution — open this
  LibForge/              Core library (namespace LibForge.*)
  ForgeTool/             Command-line front end (Program.cs is one big switch)
  ForgeToolGUI/          WinForms browser + per-format "inspectors" (OpenTK for 3D)
  LibForgeTests/         MSTest tests (MIDI round-trips, HOPO handling)
fuser_songfmt.md, rbsong_contents.txt, files-in-DLC-packages.md   research notes
```

## Dependency graph

```
ForgeTool ─┐
           ├─> LibForge ─> DtxCS, GameArchives, LibOrbisPkg, MidiCS.dll
ForgeToolGUI ┘   NuGet: NVorbis, NLayer, Concentus, OggVorbisEncoder (GUI also: OpenTK 3.0.1)
LibForgeTests ─> LibForge
```

## The core pattern: Model / Reader / Writer / Converter

Almost every format folder in `LibForge/LibForge/` has the same four pieces:

| Piece | Example | Role |
|---|---|---|
| Model | `Midi/RBMid.cs` | Plain classes/fields mirroring the binary layout, 1:1 with the `.bt` template |
| Reader | `Midi/RBMidReader.cs` | `ReaderBase<T>` subclass; `ReadStream(Stream)` → model |
| Writer | `Midi/RBMidWriter.cs` | `WriterBase<T>` subclass; `WriteStream(model)` |
| Converter | `Midi/RBMidConverter.cs` | Static methods translating to/from a standard format |

Readers and writers sit on `Util/BinReader` and `Util/BinWriter`, which give you
`Int()`, `UInt()`, `Float()`, `String()`, `Bool()`, `Arr(readFn, max)`,
and validation helpers `Check(value, expected)` / `CheckRange(...)`. `Check`
throws with the stream offset on mismatch — fields the researchers didn't
understand are read through `Check` against the only value ever observed, so
unexpected files fail loudly instead of being silently misread.
`Extensions/StreamExtensions.cs` provides the lower-level little-endian
stream primitives.

To add a new format, copy this shape: write/extend the `.bt` template in `010/`
first, then model → reader → writer → (converter), then wire it into
`ForgeTool/Program.cs` and `ForgeToolGUI/Inspectors/Inspector.cs`.

## Format modules

| Folder | Files handled | Converts to/from |
|---|---|---|
| `Midi/` | `.rbmid_ps4/_pc` (charts) | Standard MIDI (`RBMidConverter`, ~2,000 lines; the heart of song conversion: gems, HOPOs, sustains, drum fills, overdrive/solos, vocals, pro markers, hand positions) |
| `Midi/MidiFileResource*` | Fuser MIDI resources | Standard MIDI |
| `RBSong/` | `.rbsong` (song entity: venue anims, intensities) | Built from DTA + MIDI venue tracks (`RBSongConverter`) |
| `SongData/` | `.songdta_ps4` (metadata) | From `songs.dta` entries |
| `Texture/` | `.png_ps4`, `.bmp_pc`, etc. | PNG/Bitmap, plus RB3 `.png_xbox` album art |
| `Mesh/` | `.fbx` (HxMesh — not real FBX) | Read + write; exports to Wavefront OBJ |
| `Lipsync/` | `.lipsync_ps4` | From RB3 `.milo_xbox` CharLipSync |
| `Milo/` | `.milo_xbox` (RB3 scene container) | Read only, enough for lipsync and art |
| `Ark/` | `.hdr` + `.ark` (RBVR archives) | Build ARKs, emit arkorder DTA; `Hash.cs` is the filename hash |
| `CSV/` | Forge CSV resources | Text |
| `Engine/` | Forge entity/component object model (`DataTypes`, `Entity`, `GameObject`, `Property`) used by `.rbsong` and other entity resources |
| `Fuser/` | Fuser `.uexp` assets, fusion patches, mogg samples | Inspect only |
| `CloneHero/` | Clone Hero song folders and `.sng` files | Full conversion to RB4 songs (see [CLONE_HERO.md](CLONE_HERO.md)) |

## End-to-end: `con2pkg`

The headline feature, implemented in `Util/PkgCreator.cs`:

1. `GameArchives` opens the CON (STFS) and walks `songs/songs.dta` (parsed by DtxCS).
2. `ConvertDLCSong` builds a `DLCSong` (see `DLCSong.cs`) per song:
   `SongDataConverter` (metadata), `RBMidConverter.ToRBMid` (chart),
   `RBSongConverter.MakeRBSong` (venue), `LipsyncConverter.FromMilo`,
   `TextureConverter.MiloPngToTexture` (art), and `MakeMoggDta` (audio
   volumes; the `.mogg` is copied unchanged).
3. `DLCSongsToGP4` writes the files plus `param.sfo` and a `.gp4` project.
4. `BuildPkg` hands the project to LibOrbisPkg to produce a fake-signed PS4 `.pkg`.

`con2rbvr` follows the same path but writes RBVR-format files and packs them with
`Ark/ArkBuilder`.

## Front ends

- **ForgeTool** — `Program.cs` switches on the first argument (`rbmid2mid`,
  `mid2rbmid`, `tex2png`, `png2tex`, `mesh2obj`, `milo2lipsync`, `con2gp4`,
  `con2pkg`, `ch2pkg`, `ch2gp4`, `con2rbvr`, `arkorder`, `arkbuild`, `dta2b`, `csv2txt`, plus
  debug verbs `test`, `simpletest`, `testrbsong`). New verbs go here.
- **ForgeToolGUI** — `ForgeBrowser` opens a PKG/folder through GameArchives and
  shows a tree. `InspectorFactory` in `Inspectors/Inspector.cs` picks a loader by
  filename (`.rbmid_`, `.songdta`, `.fbx`, `.lipsync`, `.rbsong`, `.dtb`, ...)
  and an inspector by object type (`Texture`, `SongData`, `RBMid`, `HxMesh`,
  `MiloFile`, `FuserAsset`, fallback `ObjectInspector`).

## Known rough edges

- `BinReader.Object<T>()` is broken (it returns `default` and never assigns) —
  any code path that falls through to reflection-based reading won't work.
- Many fields in `RBMid` are still named `Unknown*` / `UNKSTRUCT*`.
- RBVR `PART_KEYS` parsing is excluded from debug builds (it crashes).
- `MidiCS.dll` ships as a binary only.
- Tests are thin: three MIDI conversion tests and one RBMid file test.
- Windows-only: .NET Framework 4.7.1 and WinForms. NuGet packages use PackageReference, except LibForgeTests, which still uses packages.config.
