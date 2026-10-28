<#
.SYNOPSIS
    Assembles the drop-in release zip: BepInEx, the unstripped corlib, and the plugin.

.DESCRIPTION
    The repository holds source only. Everything a player needs to actually run the mod
    is bundled here instead, for three reasons: 17 MB of third-party binaries would sit in
    every clone forever, nobody clones a repository to install a mod, and the bundle can be
    refreshed without touching the commit history.

    The zip is extract-and-done. In particular it ships a doorstop_config.ini already
    pointing at unstripped_corlib, because that is the one setting whose failure mode is a
    silent crash with no log file at all - see the check below.

.NOTES
    Requires a Release build of the plugin and a populated licenses/ folder. Both are
    verified before anything is staged, so a half-formed zip is never produced.
#>

param(
    # Where BepInEx, unstripped_corlib and the Doorstop files are taken from.
    [string]$GameDir = $(if ($env:DORFROMANTIK_DIR) { $env:DORFROMANTIK_DIR }
                         else { "${env:ProgramFiles(x86)}\Steam\steamapps\common\Dorfromantik" }),

    # Defaults to Plugin.cs's PluginVersion, so the zip cannot disagree with the assembly.
    [string]$Version = "",

    [string]$OutDir = ""
)

$ErrorActionPreference = "Stop"

# The BepInEx 5 build the zip is made to ship. Change this one line when moving to a newer
# 5.x release; the script refuses to pack any other version.
$ExpectedBepInExVersion = "5.4.23.5"

$repo = (Join-Path $PSScriptRoot "..") | Resolve-Path
$pluginBin = Join-Path $repo "mod\DorfromantikAP\bin\Release"
$licenses = Join-Path $repo "licenses"
if (-not $OutDir) { $OutDir = Join-Path $repo "release" }

# --- version -------------------------------------------------------------------------

if (-not $Version) {
    $pluginCs = Get-Content (Join-Path $repo "mod\DorfromantikAP\Plugin.cs") -Raw
    if ($pluginCs -notmatch 'PluginVersion\s*=\s*"([^"]+)"') {
        throw "Could not read PluginVersion from Plugin.cs. Pass -Version explicitly."
    }
    $Version = $Matches[1]
}

Write-Host "Building release v$Version"

# --- preflight -----------------------------------------------------------------------
# Everything is checked up front. A missing license or an unset doorstop override should
# stop the build here, not be discovered by a player.

$problems = @()

$pluginDll = Join-Path $pluginBin "DorfromantikAP.dll"
if (-not (Test-Path $pluginDll)) {
    $problems += "No Release build at '$pluginDll'. Run: dotnet build mod/DorfromantikAP/DorfromantikAP.csproj -c Release"
}

$requiredLicenses = @(
    "LGPL-2.1.txt"   # covers BepInEx and Doorstop, both LGPL-2.1
    "Mono-MIT.txt"
    "Archipelago.MultiClient.Net-MIT.txt"
    "Newtonsoft.Json-MIT.txt"
    "websocket-sharp-MIT.txt"
)
foreach ($name in $requiredLicenses) {
    if (-not (Test-Path (Join-Path $licenses $name))) {
        $problems += "Missing licenses\$name - see licenses\README.md for where to download it."
    }
}

$sources = @{
    "winhttp.dll"         = Join-Path $GameDir "winhttp.dll"
    "doorstop_config.ini" = Join-Path $GameDir "doorstop_config.ini"
    ".doorstop_version"   = Join-Path $GameDir ".doorstop_version"
    "unstripped_corlib"   = Join-Path $GameDir "unstripped_corlib"
    "BepInEx core"        = Join-Path $GameDir "BepInEx\core"
}
foreach ($entry in $sources.GetEnumerator()) {
    if (-not (Test-Path $entry.Value)) {
        $problems += "Missing $($entry.Key) at '$($entry.Value)'. Pass -GameDir or set DORFROMANTIK_DIR."
    }
}

# The BepInEx being packed must be the expected 5.x build, not whatever the folder holds.
$bepinexDll = Join-Path $GameDir "BepInEx\core\BepInEx.dll"
$bepinexVersion = $null
if (Test-Path $bepinexDll) {
    $bepinexVersion = (Get-Item $bepinexDll).VersionInfo.FileVersion
    if ($bepinexVersion -ne $ExpectedBepInExVersion) {
        $problems += "BepInEx in '$GameDir' is version '$bepinexVersion', but this release packs BepInEx $ExpectedBepInExVersion. Install that version there, or change `$ExpectedBepInExVersion at the top of this script."
    }
}

# The whole point of the bundle. Shipping a config without this produces a game that
# crashes on launch writing no log, which reads as "the mod is broken".
$doorstopIni = $sources["doorstop_config.ini"]
if (Test-Path $doorstopIni) {
    if ((Get-Content $doorstopIni -Raw) -notmatch 'dll_search_path_override\s*=\s*unstripped_corlib') {
        $problems += "doorstop_config.ini does not set dll_search_path_override = unstripped_corlib. Fix it in '$GameDir' before packaging."
    }
}

if ($problems.Count -gt 0) {
    Write-Host ""
    Write-Host "Cannot build the release:" -ForegroundColor Red
    $problems | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    throw "$($problems.Count) problem(s) found."
}

# --- stage ---------------------------------------------------------------------------

$stage = Join-Path ([System.IO.Path]::GetTempPath()) "dorfap-release-$Version"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage | Out-Null

Copy-Item $sources["winhttp.dll"] $stage
Copy-Item $sources["doorstop_config.ini"] $stage
Copy-Item $sources[".doorstop_version"] $stage
Copy-Item $sources["unstripped_corlib"] (Join-Path $stage "unstripped_corlib") -Recurse

$bepinex = Join-Path $stage "BepInEx"
New-Item -ItemType Directory -Path $bepinex | Out-Null
Copy-Item $sources["BepInEx core"] (Join-Path $bepinex "core") -Recurse
Write-Host "Packed BepInEx $bepinexVersion"

# The plugin comes from bin\Release, never from the installed plugins folder - the
# diagnostics write their dumps into that folder, and those are the game's data, not ours.
$pluginOut = Join-Path $bepinex "plugins\DorfromantikAP"
New-Item -ItemType Directory -Path $pluginOut -Force | Out-Null
Get-ChildItem $pluginBin -File -Filter *.dll | Copy-Item -Destination $pluginOut

Copy-Item (Join-Path $repo "LICENSE") $stage
Copy-Item (Join-Path $repo "THIRD_PARTY_NOTICES.md") $stage
$licenseOut = Join-Path $stage "licenses"
New-Item -ItemType Directory -Path $licenseOut | Out-Null
Get-ChildItem $licenses -File -Filter *.txt | Copy-Item -Destination $licenseOut

@"
Dorfromantik Archipelago v$Version
==================================

INSTALL
  Extract everything in this zip into your Dorfromantik folder, next to
  Dorfromantik.exe. Overwrite if asked. That is the whole install - BepInEx and the
  corlib fix are already configured.

  Steam: right-click Dorfromantik > Manage > Browse local files.

CONNECT
  Start the game. A connection window opens over the main menu. Type your server
  (host and port), your slot name exactly as it appears in your YAML, and the password
  if the room has one, then press Connect. The game only connects when you press
  Connect.

  Once a connection works, what you entered is saved to
  BepInEx\config\DorfromantikAP.cfg, so next time the window is already filled in.
  The Archipelago button at the top middle of the main menu opens and closes the
  window, and Play Vanilla switches the randomizer off for that session.

PLAY
  Start runs from "Your Games > New Game", in Classic mode. Your stack holds exactly
  the tiles Archipelago has given you - when it runs out, the run ends and you start
  another. Completed flags are sent as checks and your totals carry across runs.

  The Resume button is disabled in AP mode. The main menu runs a live game behind
  itself as its backdrop, and that one is dealt before Archipelago answers, so
  resuming it would give you a stand-in deck instead of your real inventory.

  Archipelago runs use their own save folder, so your vanilla saves, rewards and
  challenge progress are never touched.

TROUBLE
  Game will not start, no BepInEx\LogOutput.log appears:
    doorstop_config.ini must contain, under [UnityMono]:
      dll_search_path_override = unstripped_corlib
    Dorfromantik ships a stripped mscorlib and BepInEx cannot load without a full
    one. This zip sets it already, so check the file was not overwritten.

LICENSES
  This mod is MIT (see LICENSE). It bundles BepInEx, Unity Doorstop and the Mono
  class libraries - see THIRD_PARTY_NOTICES.md and the licenses\ folder.
"@ | Set-Content (Join-Path $stage "README-INSTALL.txt") -Encoding utf8

# --- zip -----------------------------------------------------------------------------

if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir | Out-Null }
$zip = Join-Path $OutDir "Dorfromantik-AP-v$Version.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }

# Entries are added one at a time so their names can be forced to forward slashes.
# On .NET Framework - which is what Windows PowerShell 5.1 runs on - BOTH Compress-Archive
# and ZipFile.CreateFromDirectory write BACKSLASH separators, which the zip spec does not
# permit. Windows Explorer copes; 7-Zip and unzip on macOS/Linux instead create files
# literally named "BepInEx\core\BepInEx.dll", and the install silently does nothing.
# Both assemblies: ZipFile/ZipFileExtensions live in .FileSystem, ZipArchiveMode does not.
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$stageRoot = (Resolve-Path $stage).Path.TrimEnd('\')
$archive = [System.IO.Compression.ZipFile]::Open($zip, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in Get-ChildItem $stageRoot -Recurse -File) {
        $entryName = $file.FullName.Substring($stageRoot.Length + 1).Replace('\', '/')
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $archive, $file.FullName, $entryName,
            [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
} finally {
    $archive.Dispose()
}

# Guard the above, since the failure is invisible until someone on another platform tries
# to install.
$check = [System.IO.Compression.ZipFile]::OpenRead($zip)
try {
    $bad = @($check.Entries | Where-Object { $_.FullName -like '*\*' }).Count
} finally {
    $check.Dispose()
}
if ($bad -gt 0) { throw "$bad zip entries contain backslash separators; the archive would not extract correctly." }

Remove-Item $stage -Recurse -Force

$mb = [math]::Round((Get-Item $zip).Length / 1MB, 2)
Write-Host ""
Write-Host "Wrote $zip ($mb MB)" -ForegroundColor Green

# --- apworld ---------------------------------------------------------------------------
# An .apworld is just the world package zipped with its folder name as the root entry.
# Same manual entry-writing as above, for the same forward-slash reason.

$worldSrc = Join-Path $repo "apworld\dorfromantik"
if (-not (Test-Path (Join-Path $worldSrc "archipelago.json"))) {
    throw "No archipelago.json under '$worldSrc' - that is not a packageable world."
}

$apworld = Join-Path $OutDir "dorfromantik.apworld"
if (Test-Path $apworld) { Remove-Item $apworld -Force }

$worldRoot = (Resolve-Path $worldSrc).Path.TrimEnd('\')
$archive = [System.IO.Compression.ZipFile]::Open($apworld, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in Get-ChildItem $worldRoot -Recurse -File) {
        # __pycache__ is build output and test/ is not needed by a player's install.
        $rel = $file.FullName.Substring($worldRoot.Length + 1)
        if ($rel -match '(^|\\)__pycache__(\\|$)') { continue }
        if ($rel -match '(^|\\)test(\\|$)') { continue }

        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $archive, $file.FullName, "dorfromantik/" + $rel.Replace('\', '/'),
            [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
} finally {
    $archive.Dispose()
}

$kb = [math]::Round((Get-Item $apworld).Length / 1KB)
Write-Host "Wrote $apworld ($kb KB)" -ForegroundColor Green
