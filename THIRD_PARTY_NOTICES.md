# Third-party notices

Two different sets of components, because the repository and the release zip do not
contain the same things:

- **In this repository** — the three assemblies under `mod/DorfromantikAP/lib/`, all MIT.
- **Additionally in the release zip** — BepInEx, Unity Doorstop, and the Mono class
  libraries. Full license texts for everything ship in the zip's `licenses/` folder;
  `tools/build_release.py` refuses to build without them (they are committed in `licenses/`).

The Dorfromantik game itself is not redistributed in any form, and neither is any data
extracted from it.

---

# In the repository

`mod/DorfromantikAP/lib/`. All three are MIT licensed.

They are committed rather than fetched at build time because one of them is not the stock
NuGet artifact: `lib/Archipelago.MultiClient.Net.dll` is the **net40** build with
Newtonsoft.Json merged into it by `tools/merge-apclient.ps1`. Pristine inputs are kept in
`lib/orig/` so the merge can be reproduced.

Neither the target framework nor the merge is optional, and both failures are silent:

- **net40, not netstandard2.0.** The NuGet package ships a different WebSocket transport
  per target. net35/net40 use websocket-sharp; net45 and above use
  `System.Net.WebSockets.ClientWebSocket`, which under Unity's Mono connects successfully
  and then never delivers a packet — no exception, no error. net40 rather than net35
  because this plugin uses `Task` and `ConcurrentQueue`.
- **Newtonsoft merged in.** Dorfromantik ships a Newtonsoft.Json that Unity's managed
  stripping has trimmed to only what the game itself calls, and Mono resolves assembly
  references by simple name — so the client was handed the stripped copy and threw
  `MissingMethodException` on the first packet. Shipping a second copy alongside does not
  help: resolution *succeeds*, so `AssemblyResolve` never fires. Merging removes the
  reference altogether.

---

## Archipelago.MultiClient.Net

- Upstream: https://github.com/ArchipelagoMW/Archipelago.MultiClient.Net
- Version: 6.7.1 (net40 target)
- License: MIT
- Modification: Newtonsoft.Json merged in with ILRepack, without `/internalize`.
  No source changes.

## Newtonsoft.Json

- Upstream: https://github.com/JamesNK/Newtonsoft.Json
- License: MIT
- Modification: none. Merged into the assembly above; also present unmodified in
  `lib/orig/`.

## websocket-sharp

- Upstream: https://github.com/sta/websocket-sharp
- License: MIT
- Modification: none. Shipped as the transport the net40 Archipelago client requires.

---

# Additionally in the release zip

The zip is a drop-in install, so it carries the mod loader as well as the mod. None of
these are modified; only `doorstop_config.ini`, a plain-text settings file, is pre-edited
to point at the corlib.

## BepInEx

- Upstream: https://github.com/BepInEx/BepInEx
- Version: 5.4.23.5 (win-x64, Unity Mono)
- License: **LGPL-2.1** — `licenses/LGPL-2.1.txt`
- Modification: none. Redistributed as built upstream.

BepInEx is dynamically loaded, not linked into this project, and the plugin is MIT source
that anyone can rebuild — so the LGPL's relinking requirement is satisfied by the ordinary
plugin mechanism.

BepInEx bundles HarmonyX, Mono.Cecil and MonoMod, all MIT, all unmodified.

## Unity Doorstop

- Upstream: https://github.com/NeighTools/UnityDoorstop
- Version: 4.5.0 (`winhttp.dll`, plus `doorstop_config.ini` and `.doorstop_version`)
- License: **LGPL-2.1** — `licenses/LGPL-2.1.txt`, the same text as BepInEx
- Modification: none to the binary. `doorstop_config.ini` is a plain-text settings file and
  is pre-set to `dll_search_path_override = unstripped_corlib`, without which the game
  crashes at startup writing no log.

Doorstop is what actually starts BepInEx: Windows loads `winhttp.dll` from the game folder
in preference to the system copy, and Doorstop uses that foothold to boot the Mono runtime
with BepInEx's preloader attached. It ships as part of the BepInEx download and is not
optional — without it the game simply launches unmodified.

## Mono class libraries

- Upstream: https://github.com/mono/mono
- Version: 4.6.57.0, per the assemblies' own metadata ("Mono development team", "Mono
  Common Language Infrastructure")
- License: **MIT** — `licenses/Mono-MIT.txt`
- Modification: none.

These are the `unstripped_corlib/` folder. Dorfromantik ships an `mscorlib.dll` that
Unity's managed stripping has trimmed, and BepInEx cannot load against it, so a complete
set has to be supplied alongside.

---

## Not redistributed

**Dorfromantik's own assemblies** — `Assembly-CSharp.dll` and the UnityEngine assemblies —
are never included. The build references them from your own installed copy of the game via
the `GameDir` property or the `DORFROMANTIK_DIR` environment variable; see
`Directory.Build.props`.
