# Building

LibForge targets **.NET Framework 4.7.1** and is Windows-only (WinForms GUI,
classic `packages.config` NuGet). All dependencies are vendored in
`Dependencies/`, so no submodule step is needed.

## Visual Studio (recommended)

1. Install **Visual Studio 2022** (Community is fine) with the
   **.NET desktop development** workload.
2. In the installer's *Individual components* tab, tick
   **.NET Framework 4.7.1 targeting pack**.
3. Open `LibForge\LibForge.sln`.
4. Right-click the solution → **Restore NuGet Packages**. This downloads OpenTK, MSTest and the audio codecs used by the Clone Hero converter (NVorbis, NLayer, Concentus, OggVorbisEncoder), so it needs an internet connection the first time.
5. Build → **Build Solution** (`Ctrl+Shift+B`).

Outputs:

- `LibForge\ForgeTool\bin\<Config>\ForgeTool.exe` — command line
- `LibForge\ForgeToolGUI\bin\<Config>\ForgeToolGUI.exe` — GUI

Run tests from **Test → Test Explorer**.

## Command line

From a *Developer PowerShell for VS 2022*, at the repo root:

```powershell
msbuild LibForge\LibForge.sln -t:restore -p:RestorePackagesConfig=true
msbuild LibForge\LibForge.sln -p:Configuration=Release
```

## Continuous builds

`.github/workflows/build.yml` builds the solution on every push and uploads
ForgeTool and ForgeToolGUI as downloadable artifacts, once this repository is
pushed to GitHub.
