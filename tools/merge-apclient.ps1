<#
.SYNOPSIS
    Rebuilds mod/DorfromantikAP/lib/Archipelago.MultiClient.Net.dll with Newtonsoft.Json
    merged in.

.DESCRIPTION
    Two things about this dependency are load-bearing, and neither is obvious:

    1. The NuGet package ships a DIFFERENT WebSocket implementation per target framework.
       net35/net40 use websocket-sharp; net45/netstandard2.0/net6.0 use
       System.Net.WebSockets.ClientWebSocket. On Unity's Mono the ClientWebSocket builds
       connect and then never deliver a packet - silently, with no exception. So we vendor
       the net40 build. (The official BepInEx plugin template defaults to net35 for the
       same reason.) net40 rather than net35 because our code uses Task and
       ConcurrentQueue.

    2. Dorfromantik ships a Newtonsoft.Json that Unity's managed stripping has trimmed to
       only what the game itself calls - it no longer has
       JsonConvert.DeserializeObject<T>(string, JsonConverter[]), which the client needs.
       Mono resolves assembly references by simple name, so it handed the client the
       stripped copy and parsing the first packet threw MissingMethodException. Shipping
       our own copy alongside did not help: resolution *succeeded*, so AssemblyResolve
       never fired. Merging Newtonsoft into the client removes the reference altogether.

    Newtonsoft is merged WITHOUT /internalize, so our own code can use its types from the
    merged assembly rather than needing a second copy.

.NOTES
    Only needs re-running when upgrading Archipelago.MultiClient.Net. Pristine inputs are
    kept in lib/orig.
#>

param(
    [string]$IlRepack = "",

    # Only used as an extra assembly-resolution path for ILRepack. Defaults to the
    # DORFROMANTIK_DIR environment variable, then the default Steam library; if neither
    # exists the merge still works, so a missing game install is not fatal here.
    [string]$GameDir = $(if ($env:DORFROMANTIK_DIR) { $env:DORFROMANTIK_DIR }
                         else { "${env:ProgramFiles(x86)}\Steam\steamapps\common\Dorfromantik" })
)

$ErrorActionPreference = "Stop"

$lib = Join-Path $PSScriptRoot "..\mod\DorfromantikAP\lib" | Resolve-Path
$orig = Join-Path $lib "orig"

if (-not (Test-Path $orig)) {
    throw "Missing $orig - it should hold the unmerged net40 Archipelago.MultiClient.Net.dll and Newtonsoft.Json.dll."
}

if (-not $IlRepack) {
    $IlRepack = (Get-Command ILRepack.exe -ErrorAction SilentlyContinue).Source
}
if (-not $IlRepack -or -not (Test-Path $IlRepack)) {
    throw "ILRepack.exe not found. Download the ILRepack NuGet package and pass -IlRepack <path>."
}

$ilRepackArgs = @(
    "/out:$(Join-Path $lib 'Archipelago.MultiClient.Net.dll')"
    "/lib:$lib"
    "/targetplatform:v4"
)

$managed = Join-Path $GameDir "Dorfromantik_Data\Managed"
if (Test-Path $managed) {
    $ilRepackArgs += "/lib:$managed"
} else {
    Write-Warning "No game assemblies at '$managed'; merging without them. Pass -GameDir if the merge fails to resolve a reference."
}

& $IlRepack @ilRepackArgs `
    (Join-Path $orig "Archipelago.MultiClient.Net.dll") `
    (Join-Path $orig "Newtonsoft.Json.dll")

Write-Host "Merged client written to $lib"
