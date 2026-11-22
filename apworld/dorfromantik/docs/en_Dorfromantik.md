# Dorfromantik

## Where is the options page?

The [player options page](../player-options) has all the options you need to configure and export a config file.

## What does randomization do to this game?

Normally, Dorfromantik gives you a stack of 40 tiles and lets you earn more by placing
tiles perfectly and by completing quests. In Archipelago, both of those are turned off.

Your tile stack is your Archipelago inventory. A run lasts exactly as many placements as
you have been given tiles, and when the stack runs out the run ends and you start another.
Progress is kept between runs, so a bad run costs you nothing but time.

You also start with only a few types of terrain (one by default). You can pick which ones with
Starting Terrain Choice, keep some out with Excluded Starting Terrains, and set how many with
Starting Terrains. Until you receive more, the game will only
generate tiles containing terrain you own, and — because Dorfromantik picks quest tiles to
match the landscape — flags for terrain you do not own will not appear at all.

## What items and locations get shuffled?

Items:

- **Terrain tiles** (Forest, Field, Village, Water, Train Track). Each grants both more
  tiles and a heavier presence of that terrain in the mix.
- **Quest Tiles**, each adding one guaranteed flag tile to every run.
- **Spare Tiles**, part of the filler: one generic tile each, with no terrain preference.
  There are at most a tenth as many as the tiles your goal needs.
- **Empty Tile Packs**, the rest of the filler: it adds no tiles. (Older seeds
  may hold generic Tile Packs instead.)
- **Traps**, if you turn them on (see below).
- The game's **tile and biome unlocks**, such as the windmill, the boat, and the Sakura
  biome. The Include Reward Unlocks option picks which of them are shuffled: all of them,
  only the 16 tile unlocks, only the 6 biome unlocks (mostly visual), or none. Cosmetic
  skins are not shuffled.

Locations are the checks described below. Each one holds an item for someone's world.

## What is a check?

A check is a named achievement in your world, such as "Complete 3 Flags" or "Reach 2500
Points". Each check holds one item from the multiworld. When you complete it in the game,
the mod sends the check to Archipelago, and the item is delivered to whichever player's
world it belongs to.

Some checks count across all your runs, so progress carries over. Others must happen
inside a single run, so the run itself has to carry them.

## What are traps?

Off by default. The Trap Percentage option turns that share of your filler (Spare Tiles and Empty Tile Packs) into
traps. They take the place of filler only, so the number of items and checks does not change
and no check ever needs one. A pop-up tells you when one arrives.

- **Tile Drain** removes a few tiles from your stack (3 by default, set by Tile Drain Size).
  Mid-run it hits straight away; otherwise it hits the next run you start. It never takes
  the stack below 10 tiles, so it can shorten a run but not end it.
- **Terrain Lock** leaves one of your terrains out of the next run, tiles and flags both.
  It waits until you own at least two terrains.
- **Flag Fog** turns about a quarter of the next run's flag tiles into ordinary tiles
  (at least one, and it always leaves one flag). The stack keeps its size.

At most one Terrain Lock and one Flag Fog apply per run; extra ones wait for later runs.
Reconnecting never applies a trap twice. The weight options set how often each kind comes up.

## What are the locations?

There are five groups. How many of each your seed contains is worked out from your goal
and Skill. It is not a setting you choose.

- **Flag checks** (across runs): "Complete 1 Flag", "Complete 2 Flags", and so on. Flags you
  close in any run count towards these.
- **Terrain flag checks** (across runs): one set per terrain, such as "Complete 1 Field
  Flag" or "Complete 2 Village Flags". Terrains are Forest, Field, Village, Water and
  Train Track.
- **Per-run flag checks** (single run): "Complete 2 Flags in one run", "Complete 3 Flags in
  one run", and so on. The list starts at 2, because "Complete 1 Flag in one run" is earned
  by the same moment as "Complete 1 Flag", so it would be a duplicate.
- **Per-run terrain flag checks** (single run): one set per terrain, such as "Complete 1
  Forest Flag in one run". These do start at 1, since getting a specific terrain's flag in
  one run is a real constraint.
- **Score checks** (single run): "Reach 500 Points", "Reach 1000 Points", and so on, in
  steps of 500. The list stops at what your deck can realistically reach, so no milestone
  asks for more than your goal pays for.

## What is the goal?

Whichever you choose: reach a target score in one run, or complete a target number of
flags in one run. Both ask your last run to be your best one.

How much you are given to get there depends on the Skill setting — a higher one means a
shorter deck for the same goal, so every tile has to pull more weight.

The goal also decides how many checks exist. Raising the goal makes the seed longer and
adds more checks. The goal itself is never changed to fit the checks.

## Which items can be in another player's world?

Any of them.
