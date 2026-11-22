# Changelog

## Unreleased

- Small goals are harder to reach early. Score Goal now starts at 2000 and Flag Goal at 10,
  since the starting tiles alone could nearly reach a 500 score goal. Lower values in older
  YAMLs are raised to the minimum with a warning. Defaults are unchanged.
- Spare Tiles are now at most a tenth of the goal's tile budget, and the rest of the filler is
  Empty Tile Packs, so the filler no longer adds more tiles than a small goal needs.
- Universal Tracker still rebuilds older seeds with their recorded goal, even one below the new
  minimum.

## 1.0.0

- The game connects only when Connect (or Enter) is pressed in the connection window.
  The `AutoConnect` setting is gone, and an old line for it in the config file is ignored.
- Randomizer runs no longer post to the leaderboard, set the local high score or unlock
  Steam achievements.
- Quest Tiles now count inside the tile budget.
- Leftover filler is a one-tile Spare Tile, and half of it is an Empty Tile Pack.
- Pop-ups colour item names by item class.
- Release builds no longer record local paths.
- Each session writes its own readable log to `BepInEx\DorfromantikAP\logs`, with state snapshots,
  so a bug report needs only the newest `AP_*.log`. The `DebugLog` setting adds more detail.
- Universal Tracker no longer needs the player's YAML: the world is rebuilt from the seed's slot
  data. Seeds made with an earlier apworld can't be tracked with this one; track them with the
  apworld they were made with.
- Fixed: starting items could be lost if they arrived before the seed's settings were applied,
  leaving an empty tile stack for the whole session.
- Fixed: retrying a server that could not be reached could throw an error after the timeout.
- Fixed: reward unlocks (Windmill, Boat, biomes) from one multiworld stayed unlocked after connecting
  to another seed or slot, and after Play Vanilla.
- Fixed: saving by hand in a randomizer run, or loading a randomizer save, could hide the
  ordinary game's autosave, so it was no longer offered as Resume or listed in Your Games.
- Fixed: "flags in one run" checks were lost after loading a saved run, and were never sent
  for a run that ended while the connection was down.
- Fixed: a connect attempt that timed out could still log in later and deliver items and traps
  a second time, and right after connecting the previous seed's save folder could be picked.
- Fixed: after Play Vanilla, switching back, or the seed arriving, the game kept the reward and
  challenge profile it had loaded at launch and wrote it over the profile for the new mode.

## 0.1.0

- First release.
