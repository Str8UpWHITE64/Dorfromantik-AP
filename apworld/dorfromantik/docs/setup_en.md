# Dorfromantik Setup Guide

## Required Software

- Dorfromantik on Steam
- [BepInEx 5.4.23.x (x64)](https://github.com/BepInEx/BepInEx/releases)
- The Dorfromantik Archipelago mod
- An `unstripped_corlib` folder (bundled with the mod)

## Installing BepInEx

Dorfromantik ships a **stripped** `mscorlib.dll`, and BepInEx will crash the game at
startup without a full one — with no log file, which makes it look like BepInEx simply
never installed. The mod download includes an `unstripped_corlib` folder to fix this.

1. Extract BepInEx into the Dorfromantik install folder, next to `Dorfromantik.exe`.
2. Copy the `unstripped_corlib` folder into that same folder.
3. Open `doorstop_config.ini` and, under `[UnityMono]`, set the line below. The release
   download already has this set, so only check it if you assembled the install yourself:

   ```
   dll_search_path_override = unstripped_corlib
   ```

4. Run the game once. `BepInEx/config` should appear. If it does not, BepInEx did not
   load — check step 3.

## Installing the mod

Place the mod DLL in `BepInEx/plugins/DorfromantikAP/`, then launch the game once to
generate `BepInEx/config/DorfromantikAP.cfg`.

## Connecting

Start the game. A connection window opens over the main menu: fill in the host, port,
your slot name (exactly as in your YAML) and the room password if it has one, then press
**Connect**. It says "Connected" for a few seconds and closes. Once a connection works, what
you entered is saved to `BepInEx\config\DorfromantikAP.cfg` (a typo is never saved), so the
window is already filled in next time: just press **Connect**. The game never connects by
itself: it only connects when you press **Connect** (or Enter). You can also edit it by hand:

```ini
[Archipelago]
Host = archipelago.gg     # or your server
Port = 12345              # your room's port
Slot = your slot name     # exactly as it appears in your YAML
Password =                # only if the room has one
UseTls = auto            # auto picks ws or wss for you; ws or wss forces one
```

The randomizer is on at every launch. **Play Vanilla** in the window turns it off for that
session only, to play the game normally; restart (or press **Connect** again) to get it
back. The **Archipelago** button at the top middle of the main menu opens and closes the
window. If a connection fails, the window says why in a few words: "Could not connect",
"No slot named X", "Wrong password", "Wrong game" or "Incompatible version".

Archipelago runs use their own save folder (`Archipelago/<slot>/` inside the game's save
directory), so your vanilla saves, rewards and challenge progress are never touched.

## Playing

Start runs from **Your Games → New Game**, in Classic mode. Your stack will contain exactly
the tiles Archipelago has given you. When it runs out, the run ends — start another. Flags
you complete are sent as checks, and your totals carry across runs.

The **Resume** button is disabled in AP mode. The main menu runs a live game behind itself
as its backdrop, and that one is dealt before Archipelago answers, so resuming it would
give you a stand-in deck instead of your real inventory.
