# Developing

## Layout

| Path | What it is |
|---|---|
| `apworld/dorfromantik/` | The Archipelago world: items, locations, logic, options |
| `mod/DorfromantikAP/` | The BepInEx 5 plugin that talks to the server |
| `tools/build_release.py` | Builds, checks and packs the whole release (zip, apworld, notes, checksums) |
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

Commit everything first, then run one command (Python 3, nothing to install):

```bash
python tools/build_release.py
```

On a machine where the game is not in the default Steam folder, add `--game-dir <path>`
(or set `DORFROMANTIK_DIR`). The game folder is only read, never written.

The script builds from the last commit only (it exports `HEAD` with `git archive`) and
refuses to run on a dirty tree. It then:

- checks that `archipelago.json`, the csproj `<Version>` and Plugin.cs `PluginVersion` agree;
- builds the Release plugin, so there is no separate `dotnet build` step;
- packs `Dorfromantik-AP-v<version>.zip` (BepInEx, `winhttp.dll`, `doorstop_config.ini`,
  `unstripped_corlib`, the plugin, the licences, `README-INSTALL.txt`) and `dorfromantik.apworld`;
- refuses to pack if the BepInEx version is wrong or the doorstop override is missing;
- scans the zip and fails on harness or devctl files, `.cfg`, `.pdb` or `.yaml` files, local
  paths inside any file, or any difference from the file list in `tools/release-files.txt`
  (update that list deliberately when the bundle changes);
- writes `release-notes-<version>.md` from the `## <version>` section of `CHANGELOG.md`,
  so the changelog needs that section before you release;
- writes `SHA256SUMS.txt` and prints the sums.

Everything lands in `release/<version>/`, which is gitignored, so it can never be committed
or pushed. The build is reproducible: the same commit built on two machines gives the same
sha256 sums (the script prints them and writes `SHA256SUMS.txt`).

### Releasing from the main PC

The release files are not synced between machines. Build them where you publish:

1. `git pull` the working branch from Gitea, so `HEAD` is the commit that was tested.
2. Run the command above. If the sums differ from those on the card for the same commit,
   stop and find out why before publishing.
3. Run the three commands the script prints at the end: `git tag`, `git push`, and
   `gh release create` with the zip, the apworld and the notes file.

The script never tags, pushes or publishes. At the end it prints the commands for that:
`git tag`, `git push`, and `gh release create` with the zip, the apworld and the notes.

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
