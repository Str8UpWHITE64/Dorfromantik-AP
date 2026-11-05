# License texts for redistributed components

The release zip bundles software other people wrote. Two of those licenses require their
full text to travel with the binaries, so `tools/build_release.py` refuses to build a zip
until every file listed here is present in this folder.

The texts are committed, so a fresh clone can build a release. They are **not** written by
hand — a license text that is subtly wrong is worse than one that is missing. Each was
downloaded from its canonical source below, and `.gitattributes` keeps git from changing
line endings, so they stay byte-for-byte identical to it.

| File | Component | License | Source |
|---|---|---|---|
| `LGPL-2.1.txt` | BepInEx 5.4.23.5 **and** Unity Doorstop 4.5.0 | LGPL-2.1 | https://github.com/BepInEx/BepInEx/blob/master/LICENSE |
| `Mono-MIT.txt` | Mono class libraries (`unstripped_corlib/`) | MIT | https://github.com/mono/mono/blob/main/LICENSE |
| `Archipelago.MultiClient.Net-MIT.txt` | AP client | MIT | https://github.com/ArchipelagoMW/Archipelago.MultiClient.Net/blob/main/LICENSE.txt |
| `Newtonsoft.Json-MIT.txt` | JSON library | MIT | https://github.com/JamesNK/Newtonsoft.Json/blob/master/LICENSE.md |
| `websocket-sharp-MIT.txt` | WebSocket transport | MIT | https://github.com/sta/websocket-sharp/blob/master/LICENSE.txt |

BepInEx and Doorstop are both LGPL-2.1, so one copy of that text serves both; the notices
file names each component and points at the shared file.
