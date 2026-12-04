<#
.SYNOPSIS
  Builds LibForge, ForgeTool and ForgeToolGUI, and copies the programs into .\dist.

.DESCRIPTION
  Finds MSBuild (Visual Studio 2022 or the free Build Tools), restores NuGet
  packages, builds the solution and gathers the output:
    dist\ForgeTool\ForgeTool.exe
    dist\ForgeToolGUI\ForgeToolGUI.exe
  A full log is written to build.log. If the build fails, the errors are listed
  at the end so they can be copied easily.

.PARAMETER Configuration
  Release (default) or Debug.

.PARAMETER InstallBuildTools
  Installs the Visual Studio 2022 Build Tools with everything this project
  needs (via winget), if no MSBuild is found.

.PARAMETER Clean
  Deletes previous build output (bin, obj, dist) before building.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\build.ps1

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\build.ps1 -Clean -Configuration Debug
#>
[CmdletBinding()]
param(
  [ValidateSet('Release', 'Debug')]
  [string]$Configuration = 'Release',
  [switch]$InstallBuildTools,
  [switch]$Clean
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$solution = Join-Path $root 'LibForge\LibForge.sln'
$logFile = Join-Path $root 'build.log'
$dist = Join-Path $root 'dist'

function Write-Step($text) { Write-Host "==> $text" -ForegroundColor Cyan }

function Find-MSBuild {
  $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
  if (Test-Path $vswhere) {
    $found = & $vswhere -latest -prerelease -products * -requires Microsoft.Component.MSBuild `
      -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
    if ($found) { return $found }
  }
  $cmd = Get-Command msbuild.exe -ErrorAction SilentlyContinue
  if ($cmd) { return $cmd.Source }
  return $null
}

$buildToolsArgs = '--wait --passive --norestart ' +
  '--add Microsoft.VisualStudio.Workload.ManagedDesktopBuildTools ' +
  '--add Microsoft.Net.Component.4.7.1.TargetingPack ' +
  '--add Microsoft.VisualStudio.Component.NuGet.BuildTools ' +
  '--includeRecommended'

# ---------------------------------------------------------------- MSBuild
Write-Step 'Looking for MSBuild'
$msbuild = Find-MSBuild
if (-not $msbuild) {
  if ($InstallBuildTools) {
    if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
      throw 'winget is not available. Install "Build Tools for Visual Studio 2022" from https://visualstudio.microsoft.com/downloads/ instead.'
    }
    Write-Step 'Installing Visual Studio 2022 Build Tools (this takes a while)'
    winget install --id Microsoft.VisualStudio.2022.BuildTools -e --accept-package-agreements --accept-source-agreements --override $buildToolsArgs
    $msbuild = Find-MSBuild
  }
  if (-not $msbuild) {
    Write-Host ''
    Write-Host 'MSBuild was not found. Either install Visual Studio 2022 with the ".NET desktop development"' -ForegroundColor Yellow
    Write-Host 'workload and the ".NET Framework 4.7.1 targeting pack", or run this script again with:' -ForegroundColor Yellow
    Write-Host '  powershell -ExecutionPolicy Bypass -File .\build.ps1 -InstallBuildTools' -ForegroundColor Yellow
    exit 1
  }
}
Write-Host "    $msbuild"

# ---------------------------------------------------------------- Targeting pack check
$refAssemblies = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.7.1'
if (-not (Test-Path $refAssemblies)) {
  Write-Host ''
  Write-Host 'Warning: the .NET Framework 4.7.1 targeting pack does not seem to be installed.' -ForegroundColor Yellow
  Write-Host 'If the build fails with MSB3644, add it in the Visual Studio Installer under' -ForegroundColor Yellow
  Write-Host '"Individual components", or run this script with -InstallBuildTools.' -ForegroundColor Yellow
  Write-Host ''
}

# ---------------------------------------------------------------- Clean
if ($Clean) {
  Write-Step 'Cleaning previous output'
  Get-ChildItem (Join-Path $root 'LibForge'), (Join-Path $root 'Dependencies') -Directory -Recurse -Include bin, obj -ErrorAction SilentlyContinue |
    ForEach-Object { Remove-Item $_.FullName -Recurse -Force -ErrorAction SilentlyContinue }
  if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
}

# ---------------------------------------------------------------- Restore + build
if (Test-Path $logFile) { Remove-Item $logFile -Force }

Write-Step 'Restoring NuGet packages'
& $msbuild $solution -t:Restore -p:RestorePackagesConfig=true "-p:Configuration=$Configuration" `
  -nologo -v:minimal "-flp:logfile=$logFile;verbosity=normal;append=true"
$restoreFailed = $LASTEXITCODE -ne 0

if (-not $restoreFailed) {
  Write-Step "Building ($Configuration)"
  & $msbuild $solution "-p:Configuration=$Configuration" '-p:Platform=Any CPU' -m `
    -nologo -v:minimal "-flp:logfile=$logFile;verbosity=normal;append=true"
}

if ($restoreFailed -or $LASTEXITCODE -ne 0) {
  Write-Host ''
  Write-Host 'BUILD FAILED. Errors:' -ForegroundColor Red
  $errors = Select-String -Path $logFile -Pattern ': error ' -SimpleMatch |
    ForEach-Object { $_.Line.Trim() } | Sort-Object -Unique
  if ($errors) { $errors | ForEach-Object { Write-Host "  $_" } }
  else { Write-Host '  (no error lines found; see build.log)' }
  Write-Host ''
  Write-Host "Full log: $logFile"
  exit 1
}

# ---------------------------------------------------------------- Gather output
Write-Step 'Copying programs to dist'
$apps = @('ForgeTool', 'ForgeToolGUI')
foreach ($app in $apps) {
  $out = Join-Path $root "LibForge\$app\bin\$Configuration"
  $target = Join-Path $dist $app
  if (Test-Path $target) { Remove-Item $target -Recurse -Force }
  New-Item -ItemType Directory -Path $target | Out-Null
  Copy-Item (Join-Path $out '*') $target -Recurse -Force
  $native = Join-Path $target 'x64\LibForgeVorbis.dll'
  if (-not (Test-Path $native)) {
    Write-Host "    Warning: $app is missing x64\LibForgeVorbis.dll; audio will use the slow encoder." -ForegroundColor Yellow
  }
}

Write-Host ''
Write-Host 'Build succeeded.' -ForegroundColor Green
Write-Host "  Command line: $(Join-Path $dist 'ForgeTool\ForgeTool.exe')"
Write-Host "  GUI:          $(Join-Path $dist 'ForgeToolGUI\ForgeToolGUI.exe')"
