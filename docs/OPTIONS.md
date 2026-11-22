# Options

Set these in your YAML. The same options, with their defaults, are in the template the
Archipelago launcher generates and on the options page.

## Goal

Both goals are single-run achievements, so your last run is the one that matters.

- **Goal**: `score` (reach a target score in one run) or `flags` (complete a target number
  of flags in one run). Default `flags`.
- **Score Goal**: the score to reach, 2000 to 20000. Default 5000.
- **Flag Goal**: the flags to complete in one run, 10 to 60. Default 15.

  Lower values from older YAMLs are raised to these minimums, with a warning: the
  starting tiles alone could come close to a 500 score goal.
- **Skill**: `easy`, `medium`, `hard` or `pro`. Default `medium`. It decides how much you
  are given to reach the goal, and means the same on both goals: how much of what you are
  handed you actually convert. Every figure is measured from real play.

| Skill | Points per tile | Tiles to reach 5000 | Flags closed |
|---|---|---|---|
| easy | 25.0 | 200 | 70% |
| medium | 27.8 | 180 | 78% |
| hard | 30.3 | 165 | 87% |
| pro | 33.3 | 150 | 95% |

Deck length, flag tiles and how many checks exist are all derived from your goal. There is
deliberately no option for pool size or check count: both would compete with the goal, and
whichever number was larger would silently win, leaving seeds finishable long before their
items arrived.

## Item pool

- **Tiles Per Pack**: how many tiles each tile item grants, 1 to 20. Default 3. It only
  controls how your tiles are parcelled out, not how many you get.
- **Starting Terrains**: how many terrains you start with, 1 to 5. Default 1.
- **Starting Terrain Choice**: terrains you always start with. Use Forest, Field, Village,
  Water and Train Track. Empty means random.
- **Excluded Starting Terrains**: terrains never picked for the random part of your start.
  They can still be found in the pool.
- **Include Reward Unlocks**: which of the game's 22 reward unlocks are shuffled. `all`
  (default), `tiles` (the 16 tile unlocks), `biomes` (the 6 biome unlocks) or `none`.
  Cosmetic skins are never included.

## Traps

Traps only replace filler (Spare Tiles and Empty Tile Packs). The pool size and the check
count stay the same, and logic never counts them.

- **Trap Percentage**: the share of filler that becomes traps, 0 to 100. Default 0, which
  is off.
- **Tile Drain Weight**, **Terrain Lock Weight**, **Flag Fog Weight**: how often each trap
  comes up compared with the other two. Defaults 50, 25 and 25.
- **Tile Drain Size**: tiles one Tile Drain removes, 1 to 10. Default 3. A stack is never
  drained below 10 tiles.

The presets `short` and `score attack` are on the options page.
