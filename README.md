# Dorfromantik Archipelago

An [Archipelago](https://archipelago.gg) randomizer for
[Dorfromantik](https://store.steampowered.com/app/1455840/Dorfromantik/).

Dorfromantik is a quiet tile-laying game about building a landscape from a limited stack
of hexagons. This randomizer turns that stack into your inventory. The vanilla ways of
earning tiles mid-run are switched off, so **a run lasts exactly as many placements as
Archipelago has given you** — and the terrain you may build with, which decides the flags
you can even be offered, is unlocked piece by piece.

The result leans into what the game already is: a score-attack roguelike you replay. A run
that ends short is not a dead seed, just the next attempt.

## Repository layout

| Path | What it is |
|---|---|
| `apworld/dorfromantik/` | The Archipelago world — items, locations, logic, options |
| `mod/DorfromantikAP/` | The BepInEx 5 plugin that talks to the server |
| `tools/merge-apclient.ps1` | Rebuilds the vendored Archipelago client (see below) |

## Playing

See the [setup guide](apworld/dorfromantik/docs/setup_en.md) for the full walkthrough.

One thing is worth repeating here, because it looks like a broken install rather than a
missing step: **Dorfromantik ships a stripped `mscorlib.dll`, and BepInEx crashes the game
at startup without a complete one — silently, with no log file at all.** The release
download includes an `unstripped_corlib` folder and a `doorstop_config.ini` already
pointing at it. If you assemble your own install instead, set this under `[UnityMono]`:

```ini
dll_search_path_override = unstripped_corlib
```

## Building

**The plugin** needs a Dorfromantik install to reference the game assemblies against, and
BepInEx 5.x (x64) already unpacked into it:

```bash
dotnet build mod/DorfromantikAP/DorfromantikAP.csproj -c Release
```

The build looks for the game in this order, and stops with a message naming the path it
tried if none of them work:

1. `-p:GameDir=...` on the command line
2. `Directory.Build.local.props` next to `Directory.Build.props`
3. a `DORFROMANTIK_DIR` environment variable
4. the default Steam library

For a checkout you will build more than once, option 2 is the least friction — it is
gitignored, so it never follows you into a commit:

```xml
<Project>
  <PropertyGroup>
    <GameDir>D:\SteamLibrary\steamapps\common\Dorfromantik</GameDir>
  </PropertyGroup>
</Project>
```

A successful build deploys straight into `BepInEx/plugins/DorfromantikAP/`.

**The world** is a plain directory — symlink or copy `apworld/dorfromantik` into your
Archipelago checkout's `worlds/`, then:

```bash
python -m unittest worlds.dorfromantik.test.test_pool_sizing
```

## The Archipelago client is vendored, and not the stock package

`mod/DorfromantikAP/lib/` holds a **net40** build of `Archipelago.MultiClient.Net` with
Newtonsoft.Json merged into it. Both details are load-bearing, and both fail *silently* if
you swap in the stock NuGet package — see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)
for the full explanation. `tools/merge-apclient.ps1` reproduces the merged assembly when
the client is upgraded.

## Contributing

Forks and pull requests are welcome. The tuning constants in `apworld/dorfromantik/data.py`
come from measured play rather than intuition, and each carries the measurement it came
from — if you change one, please say what you measured.

## License

[MIT](LICENSE). Third-party components are listed in
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

Dorfromantik is a trademark of Toukana Interactive. This project is unaffiliated with and
unendorsed by Toukana Interactive, and contains none of the game's code or data.
