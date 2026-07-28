"""
Static game data.

Everything here is derived from the real game rather than guessed at. The reward table
was dumped at runtime from the game's own RewardLibrary - the dump itself is not in the
repo, since it is the publisher's data rather than ours, but the mod's ProgressionDumper
regenerates it on demand. The tuning constants come from measured play; each one carries
the measurement it came from.

The reward ids below are kept because they are functional: they are what the mod passes
back to the game to unlock something, so they are interface, not content.
"""

from __future__ import annotations

import math
from typing import NamedTuple

# --------------------------------------------------------------------------- terrain

# The game's five GroupTypeIds. Grass is deliberately absent: it is the bare ground
# left where no segment covers an edge, not a terrain type.
TERRAINS: list[str] = ["Forest", "Agriculture", "Village", "Water", "TrainTracks"]

# Display names used in item and location names.
TERRAIN_DISPLAY: dict[str, str] = {
    "Forest": "Forest",
    "Agriculture": "Field",
    "Village": "Village",
    "Water": "Water",
    "TrainTracks": "Train Track",
}

# Water and TrainTracks are `constraining` in the game: at most one segment of that
# type per tile. Their quest targets are effectively connected-tile counts. Measured
# largest groups still ran 13-20x over target, so this does not affect logic - it is
# recorded because it affects how the terrains *feel*, not whether they are viable.
CONSTRAINING_TERRAINS: frozenset[str] = frozenset({"Water", "TrainTracks"})


def terrain_item_name(terrain: str) -> str:
    return f"{TERRAIN_DISPLAY[terrain]} Tiles"


# --------------------------------------------------------------------------- rewards


class RewardUnlock(NamedTuple):
    reward_id: str
    """The game's internal id, e.g. "biomes_03". This is what the mod unlocks."""
    name: str
    """Player-facing item name."""
    unlock_type: str
    """"Tile" or "Biome"."""


# The 16 Tile and 6 Biome unlocks from the vanilla reward tree. The 63 Skin unlocks
# are intentionally excluded: they are purely cosmetic and would swamp the item pool.
REWARD_UNLOCKS: list[RewardUnlock] = [
    RewardUnlock("biomes_00", "Proskana Biome", "Biome"),
    RewardUnlock("biomes_01", "Tundra Biome", "Biome"),
    RewardUnlock("biomes_02", "Juicy Biome", "Biome"),
    RewardUnlock("biomes_03", "Enchanted Biome", "Biome"),
    RewardUnlock("biomes_04", "Arctic Biome", "Biome"),
    RewardUnlock("biomes_05", "Sakura Biome", "Biome"),
    RewardUnlock("analyst_00", "Bird Lake Tile", "Tile"),
    RewardUnlock("boat_00", "Boat Tile", "Tile"),
    RewardUnlock("deer_00", "Deer Tile", "Tile"),
    RewardUnlock("explorer_00", "Ruin Tile", "Tile"),
    RewardUnlock("fountain_00", "Fountain Tile", "Tile"),
    RewardUnlock("granary_00", "Granary Tile", "Tile"),
    RewardUnlock("heavyweight_00", "Bear Tile", "Tile"),
    RewardUnlock("oldtree_00", "Old Tree Tile", "Tile"),
    RewardUnlock("overachiever_00", "Beaver Dam Tile", "Tile"),
    RewardUnlock("planner_00", "Fox Tile", "Tile"),
    RewardUnlock("questmaster_00", "Boar Tile", "Tile"),
    RewardUnlock("tower_00", "Tower Tile", "Tile"),
    RewardUnlock("train_00", "Locomotive Tile", "Tile"),
    RewardUnlock("watermill_00", "Watermill Tile", "Tile"),
    RewardUnlock("watertrainstation_00", "Water Train Station Tile", "Tile"),
    RewardUnlock("windmill_00", "Windmill Tile", "Tile"),
]

REWARD_BY_NAME: dict[str, RewardUnlock] = {r.name: r for r in REWARD_UNLOCKS}


# --------------------------------------------------------------------------- tuning

# The skill setting picks the points-per-tile rate logic sizes a score goal against, so
# the player chooses their own safety margin instead of every seed being built for the
# weakest possible player.
#
# Levels are stored as "tiles needed to reach SKILL_REFERENCE_SCORE" rather than as a rate,
# for two reasons. It is the number a player can actually feel - 27.8 points per tile means
# nothing until you know it means 180 placements - and it keeps the arithmetic in integers,
# so the reference score lands on exactly the advertised tile count instead of one above it.
SKILL_REFERENCE_SCORE = 5000

SKILL_LEVELS: list[str] = ["easy", "medium", "hard", "pro"]

SKILL_TILES_FOR_REFERENCE: dict[str, int] = {
    "easy": 200,    # 25.0 points/tile
    "medium": 180,  # 27.8
    "hard": 165,    # 30.3
    "pro": 150,     # 33.3
}

# The other half of what skill means: how many of the flags a run offers you actually
# close. Measured human play converted 70-95% of them - an 80-tile run carrying 20 quest
# tiles finished 14 to 19 - so the four levels span exactly that observed range.
#
# Stored as whole percentages so the arithmetic stays in integers, for the same reason as
# the tile table above.
SKILL_FLAG_COMPLETION: dict[str, int] = {
    "easy": 70,
    "medium": 78,
    "hard": 87,
    "pro": 95,
}

# Used where a rate is needed without a skill in hand: the score-milestone floor, and the
# doc note in locations.py about how expensive a score check is. Matches "easy", so those
# estimates stay on the generous side whatever the seed picks.
CONSERVATIVE_POINTS_PER_TILE = SKILL_REFERENCE_SCORE // SKILL_TILES_FOR_REFERENCE["easy"]

# What competent play actually achieves in AP mode. Used only for reporting - never for
# logic - so a player who reads the spoiler can judge whether a score goal is interesting
# rather than trivial.
#
# Measured over a complete 185-tile run to a 5000 goal, sampled at every 500-point
# milestone: 27.3, 25.9, 25.8, 25.7, 27.0 points per tile cumulative. The rate is flat -
# a bigger map does not compound - and it is well below the 39-42 seen in the earlier
# free-play sampling. The difference is the AP economy itself: with the vanilla tile
# faucet cut, a player cannot spend tiles hunting the perfect placement, and the deck is
# randomly weighted rather than curated. Do not restore the free-play figure here.
TYPICAL_POINTS_PER_TILE = 26

# Below roughly this many tiles the sparse terrains momentarily under-deliver: at 10
# placements the largest measured Agriculture group was 2 against a target of 3.
MIN_VIABLE_DECK = 15

# Flag counts are cumulative across runs, and a run can always be replayed, so any
# cumulative total is *eventually* reachable with a single quest tile. That would be
# technically in logic but miserable to play, so logic assumes a player is willing to
# play about this many runs to satisfy a cumulative flag requirement.
EXPECTED_RUNS = 10

# Roughly how many tiles it takes to actually close one flag. Measured: a human playing
# an 80-tile run with 20 quest tiles completed 14-19 of them, so a completed flag costs
# about five placements. Used to size a deck against a flag goal - a run has to be long
# enough to service the flags it contains.
TILES_PER_FLAG = 5

# A quest tile per this many ordinary tiles, so long decks are not flag-starved. The
# sweep found 25% density completed cleanly with zero failures, so one per six (~17%)
# leaves margin.
TILES_PER_QUEST_TILE = 6

# Per-terrain flag requirements have to stay monotonic: acquiring a new terrain must
# never make an existing location harder to reach. So instead of dividing the flags a
# run produces by however many terrains the player currently owns, logic assumes the
# worst case of all five being owned.
TERRAIN_FLAG_DILUTION = len(TERRAINS)


# --------------------------------------------------------------- requirement formulas
# These live here rather than in rules.py because the item pool has to be sized against
# the same numbers logic checks against, and importing rules from items would be a cycle.


def quest_tiles_needed_for_flags(count: int) -> int:
    """
    Flags accumulate across runs and runs can be replayed, so any cumulative total is
    eventually reachable with a single quest tile. Logic instead assumes a player will
    play about EXPECTED_RUNS runs, so that the item count still means something.
    """
    return max(1, math.ceil(count / EXPECTED_RUNS))


def quest_tiles_needed_for_terrain_flags(count: int) -> int:
    """Flags of one terrain are a fraction of all flags; assume the worst case."""
    return max(1, math.ceil(count * TERRAIN_FLAG_DILUTION / EXPECTED_RUNS))


def quest_tiles_needed_for_run_flags(count: int, skill: str) -> int:
    """
    Flags completed *within a single run* cannot be spread over repeated attempts, so the
    run itself has to carry the flag tiles to close that many.

    You will not close every flag you are offered, so the requirement is the target
    divided by the share this skill level converts - a weaker player is handed more flag
    tiles to reach the same number of completions.
    """
    percent = SKILL_FLAG_COMPLETION[skill]
    return max(1, -(-count * 100 // percent))


def quest_tiles_needed_for_terrain_run_flags(count: int, skill: str) -> int:
    """
    As above, but only a fraction of a run's flags will be the terrain in question. The
    fraction depends on how many terrains are owned, and logic must stay monotonic, so
    assume the worst case of owning all five.
    """
    return max(1, quest_tiles_needed_for_run_flags(count, skill) * TERRAIN_FLAG_DILUTION)


def points_per_tile(skill: str) -> float:
    """
    The average a run must sustain at this skill level. Reporting only - the tile budget
    itself comes from tiles_needed_for_score, which avoids the float entirely.
    """
    return SKILL_REFERENCE_SCORE / SKILL_TILES_FOR_REFERENCE[skill]


def tiles_needed_for_score(score: int, skill: str) -> int:
    """
    How many placements logic assumes a score target costs.

    Scaled from the reference point with integer ceiling division rather than
    `ceil(score / points_per_tile(skill))`: the float form rounds 5000 at "medium" to
    180.00000000000003, and so would quietly ask for 181 tiles at the one score the
    setting is defined by.
    """
    tiles = SKILL_TILES_FOR_REFERENCE[skill]
    scaled = -(-score * tiles // SKILL_REFERENCE_SCORE)
    return max(MIN_VIABLE_DECK, scaled)


def packs_needed_for_tiles(tiles: int, tiles_per_pack: int) -> int:
    return math.ceil(tiles / tiles_per_pack)
