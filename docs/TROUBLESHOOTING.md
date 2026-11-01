# Troubleshooting

## The game closes at startup and there is no `BepInEx\LogOutput.log`

Dorfromantik ships a stripped `mscorlib.dll`, and BepInEx crashes the game at startup
without a complete one. It does so silently, with no log file, so it looks like BepInEx
never installed.

The release zip includes an `unstripped_corlib` folder and a `doorstop_config.ini` that
already points at it. Check that the zip was extracted next to `Dorfromantik.exe` and that
`doorstop_config.ini` was not overwritten. Under `[UnityMono]` it must contain:

```ini
dll_search_path_override = unstripped_corlib
```

If you assembled your own BepInEx 5 install (5.4.23.x, x64), copy `unstripped_corlib` from
the release zip into the game folder and set that line yourself. Run the game once;
`BepInEx\config` should appear. If it does not, BepInEx did not load.

## The connection window says why a connection failed

- "Could not connect": check the host and port.
- "No slot named X": the slot must match your YAML exactly.
- "Wrong password": the room has a password you did not enter, or the wrong one.
- "Wrong game": that slot is not a Dorfromantik slot.
- "Incompatible version": the mod and the Archipelago server are on versions that do not
  match. Use the latest release of both.

## Editing the settings by hand

`BepInEx\config\DorfromantikAP.cfg` holds what the connection window saves:

```ini
[Archipelago]
Host = localhost
Port = 38281
Slot = Player1
Password =
UseTls = auto
```

`UseTls = auto` picks `ws` or `wss` for you. Set `ws` or `wss` to force one.

## The Resume button is greyed out

That is intended in randomizer mode. The main menu runs a live game behind itself, dealt
before Archipelago answers, so resuming it would give you a stand-in deck instead of your
real items. Use Your Games, New Game.

## Reporting a bug

Send the newest `BepInEx\DorfromantikAP\logs\AP_<date>_<time>.log` from the game folder, your
YAML, and what you were doing. The mod writes one such file per launch and keeps the newest
10. The password is never written to it, and paths are shortened to be relative to the game
folder.

If the game crashed, also send `BepInEx\LogOutput.log`. BepInEx overwrites it at every launch,
so copy it before you start the game again.

### More detail in the log

In `BepInEx\config\DorfromantikAP.cfg`, under `[Troubleshooting]`, setting `DebugLog = true`
adds DEBUG lines to the session log: every message from the Archipelago library and its
internal exceptions. It is off by default because it is noisy. Turn it on before reproducing
a connection problem.
