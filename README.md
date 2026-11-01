# Dorfromantik Archipelago

An [Archipelago](https://archipelago.gg) randomizer for
[Dorfromantik](https://store.steampowered.com/app/1455840/Dorfromantik/), the quiet
tile-laying game.

Your stack of tiles becomes your Archipelago inventory. A run lasts exactly as many
placements as you have been given, and the terrain you may build with is unlocked piece
by piece. A run that ends short is not a dead seed, just the next attempt.

## What you need

- Dorfromantik on Steam (Windows)
- [Archipelago](https://github.com/ArchipelagoMW/Archipelago/releases) 0.6.8 or newer
- Two files from the [releases page](https://github.com/Str8UpWHITE64/Dorfromantik-AP/releases):
  `Dorfromantik-AP-v<version>.zip` (the mod, with BepInEx 5 and the fix it needs already
  inside) and `dorfromantik.apworld`

## Install

1. In Steam, right-click Dorfromantik, then Manage, then Browse local files.
2. Extract the whole `Dorfromantik-AP` zip into that folder, next to `Dorfromantik.exe`.
   Overwrite if asked.
3. Double-click `dorfromantik.apworld` to install it into Archipelago, or copy it to the
   `custom_worlds` folder of your Archipelago install.
4. Start the game once. A connection window opens over the main menu. If the game closes
   at startup and there is no `BepInEx\LogOutput.log`, see
   [Troubleshooting](docs/TROUBLESHOOTING.md).

## Play

1. Make your YAML: in the Archipelago launcher, Generate Template Options, then edit
   `Dorfromantik.yaml`. Set your slot name (for example `Player1`) and your goal. Every
   option is explained in [docs/OPTIONS.md](docs/OPTIONS.md).
2. Generate and host the multiworld, or join one that someone else hosts.
3. Start Dorfromantik. In the connection window enter the server (for example
   `localhost` and the port), your slot name exactly as in your YAML, and the password if
   the room has one. Press **Connect**. The game never connects by itself.
4. Start runs from **Your Games, New Game**, in Classic mode. Resume is disabled while the
   randomizer is on.

Good to know:

- What you entered is saved to `BepInEx\config\DorfromantikAP.cfg`, so next time you only
  press **Connect**.
- **Play Vanilla** in the window turns the randomizer off for that session. The
  **Archipelago** button at the top middle of the main menu opens and closes the window.
- Randomizer runs use their own save folder and do not post to the leaderboard, set your
  high score or unlock Steam achievements. Your vanilla saves are never touched.

More in [the setup guide](apworld/dorfromantik/docs/setup_en.md). What the randomizer
shuffles is on [the game page](apworld/dorfromantik/docs/en_Dorfromantik.md).

## Logs

Each time the game starts, the mod writes a log of that session to
`BepInEx\DorfromantikAP\logs\AP_<date>_<time>.log` in the game folder. It lists the connection,
the items you receive and the checks you send, by name, with a status line every five
minutes. The newest 10 are kept. Send the newest one with your bug report, along with your
YAML and what you were doing.

If the game crashed, also send `BepInEx\LogOutput.log`. BepInEx overwrites it on the next
launch, so copy it right after the problem.

## Known issues

- Resume is disabled in randomizer mode, because the main menu deals its backdrop game
  before Archipelago answers. Use New Game.

Others are on the [issues page](https://github.com/Str8UpWHITE64/Dorfromantik-AP/issues).

## More

- [Options](docs/OPTIONS.md)
- [Troubleshooting](docs/TROUBLESHOOTING.md)
- [Building and contributing](docs/DEVELOPING.md)
- [Changelog](CHANGELOG.md)
- [Third-party notices](THIRD_PARTY_NOTICES.md)

Licensed under the [MIT licence](LICENSE).

Dorfromantik is a trademark of Toukana Interactive. This project is unaffiliated with and
unendorsed by Toukana Interactive, and contains none of the game's code or data.
