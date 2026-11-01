# Developing

## Layout

| Path | What it is |
|---|---|
| `apworld/dorfromantik/` | The Archipelago world: items, locations, logic, options |
| `mod/DorfromantikAP/` | The BepInEx 5 plugin that talks to the server |
| `tools/make-release.ps1` | Builds the drop-in release zip and the apworld |
| `tools/merge-apclient.ps1` | Rebuilds the vendored Archipelago client |

## Building the plugin

You need a Dorfromantik install to reference the game assemblies against, and BepInEx 5.x
(x64) already unpacked into it:

```bash
dotnet build mod/DorfromantikAP/DorfromantikAP.csproj -c Release
```

The build looks for the game in this order, and stops with a message naming the path it
tried if none of them work:

1. `-p:GameDir=...` on the command line
2. `Directory.Build.local.props` next to `Directory.Build.props`
3. a `DORFROMANTIK_DIR` environment variable
4. the default Steam library

For a checkout you will build more than once, option 2 is the least friction. It is
gitignored, so it never follows you into a commit:

```xml
<Project>
  <PropertyGroup>
    <GameDir>D:\SteamLibrary\steamapps\common\Dorfromantik</GameDir>
  </PropertyGroup>
</Project>
```

A successful build deploys straight into `BepInEx/plugins/DorfromantikAP/`.

## Building the world

The world is a plain directory. Symlink or copy `apworld/dorfromantik` into your
Archipelago checkout's `worlds/`, then:

```bash
python -m unittest worlds.dorfromantik.test.test_pool_sizing
```

## Making a release

`tools/make-release.ps1` needs a Release build of the plugin, a populated `licenses/`
folder, and a game folder holding the BepInEx version the script expects. It writes
`Dorfromantik-AP-v<version>.zip` and `dorfromantik.apworld` into `release/`.

The zip holds BepInEx, `winhttp.dll`, `doorstop_config.ini`, `unstripped_corlib`, the
plugin, the licences and a `README-INSTALL.txt`. The script refuses to pack if the doorstop
override is missing, because that failure is a silent crash with no log.

## The Archipelago client is vendored, and not the stock package

`mod/DorfromantikAP/lib/` holds a net40 build of `Archipelago.MultiClient.Net` with
Newtonsoft.Json merged into it. Both details are load-bearing, and both fail silently if
you swap in the stock NuGet package. See [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md)
for the full explanation. `tools/merge-apclient.ps1` reproduces the merged assembly when
the client is upgraded.

## Contributing

Forks and pull requests are welcome. The tuning constants in `apworld/dorfromantik/data.py`
come from measured play rather than intuition, and each carries the measurement it came
from. If you change one, please say what you measured.
