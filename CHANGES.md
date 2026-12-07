# 20261207 (Clone Hero fork)

First release of this fork.

* Adds Clone Hero to RB4 conversion: `ch2pkg`, `ch2gp4` and `ch2folder` in ForgeTool, plus a
  "Convert Clone Hero Songs to RB4" tab in ForgeToolGUI. Reads song folders (`notes.mid` /
  `notes.chart`) and `.sng` files. See CLONE_HERO.md.
* Charted parts with no audio of their own get silent channels, which fixes an RB4 crash
  on songs that only have `song.ogg`.
* Multichannel mogg encoding with a bundled native libvorbis (LibForgeVorbis.dll), with a
  managed fallback. Songs convert in parallel. Default Vorbis quality is 0.7.
* Extracted folder output (`--folder`, `ch2folder`, `con2folder`, and GUI options) with an
  optional 16-Char ID folder name.
* Fixes writing over an existing, larger file leaving stale bytes at its end.
* Vendors the DtxCS, GameArchives and LibOrbisPkg submodules; builds with newer Visual Studio
  / Build Tools without .NET Framework targeting packs; adds `build.ps1`.

# 20220228

* (hopefully) fix converting pack CONs to RBVR with ForgeTool (@InvoxiPlayGames)

# 20220225

Rock Band VR support by InvoxiPlayGames.

* Adds "con2rbvr" verb to ForgeTool, which converts a CON custom into an RBVR custom.
* Changes DtxCS to use my fork which adds DTB serialization.
* Writes `{split_ark}` DTA command to arkorders obtained using the "arkorder" verb.
* Adds file flags to the output arkorders and adjusts ARK building procedure to take flags into account.
* Allows specifying xor value for HDR encryption during ARK building.
* RBMid "PART_KEYS" parsing is not included in debug builds as they still cause crashes.
* Adds information on "con2rbvr", "arkorder" and "arkbuild" verbs in ForgeTool's usage section.

# 20220115

Minor bug fixes by Onyxite.

* Fix cases where an unintended kick lane would be created on drums
* Fix cases where the fake and crowd channel indices aren't assigned correctly
* Don't require a numerically sorted list of channel indices in the input
