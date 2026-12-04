# Building

LibForge targets **.NET Framework 4.7.1** and is Windows-only (WinForms GUI,
classic `packages.config` NuGet). All dependencies are vendored in
`Dependencies/`, so no submodule step is needed.

## PowerShell (easiest)

From a PowerShell window in the repository folder:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

The script finds Visual Studio 2022 or the free Build Tools, restores NuGet packages,
builds Release and copies the programs to `dist\ForgeTool` and `dist\ForgeToolGUI`.
If the build fails, it lists the errors and saves the full log to `build.log`.

- No Visual Studio? Add `-InstallBuildTools` to install the Build Tools with winget.
- Other options: `-Clean` (delete old output first) and `-Configuration Debug`.

## Visual Studio

1. Install **Visual Studio 2022** (Community is fine) with the
   **.NET desktop development** workload.
2. No .NET Framework targeting pack is needed: the projects get the reference
   assemblies from NuGet (`Microsoft.NETFramework.ReferenceAssemblies`).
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
