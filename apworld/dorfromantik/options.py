import logging
from dataclasses import dataclass

from Options import Choice, OptionGroup, OptionSet, PerGameCommonOptions, Range, Toggle

from . import data


class Goal(Choice):
    """
    What finishes the seed. Both are single-run achievements, so both make the last run
    the one that matters rather than something you accumulate towards.

    score: reach the target score in a single run.
    flags: complete the target number of flags in a single run.
    """

    display_name = "Goal"
    option_score = 0
    option_flags = 1
    default = option_flags


class Skill(Choice):
    """
    How well you expect to play. It decides how much you are given to reach your goal, so
    a higher setting means a shorter game where every tile has to pull more weight.

    Both numbers below are measured from real Archipelago play, not guessed: scoring runs
    average about 26 points per placement, and players close 70-95% of the flags a run
    offers them.

                points/tile     tiles to reach 5000     flags closed
    easy            25.0                200                  70%
    medium          27.8                180                  78%
    hard            30.3                165                  87%
    pro             33.3                150                  95%

    It applies to whichever goal you picked. On Score it sets how many points a tile is
    worth; on Flags it sets how many flag tiles you are handed per flag you must close.
    """

    display_name = "Skill"
    option_easy = 0
    option_medium = 1
    option_hard = 2
    option_pro = 3
    default = option_medium


class RaisedMinimumRange(Range):
    """
    A Range whose minimum was raised after release. A YAML written for the older, lower
    minimum still generates: its value is raised to the new minimum, with a warning,
    rather than stopping generation.
    """

    def __init__(self, value: int) -> None:
        if value < self.range_start:
            logging.warning(
                "Dorfromantik: %s %d is below the minimum of %d, so %d is used instead.",
                self.display_name, value, self.range_start, self.range_start)
            value = self.range_start
        super().__init__(value)

    @classmethod
    def exactly(cls, value: int) -> "RaisedMinimumRange":
        """
        The value as a seed recorded it, even below today's minimum. Only for rebuilding
        an existing seed from its slot data, which must match the seed as it was made.
        """
        option = cls.__new__(cls)
        option.value = int(value)
        return option


class ScoreGoal(RaisedMinimumRange):
    """
    Score to reach in one run when the goal is "score".

    How many tiles this costs depends on the Skill setting - at "medium" a 5000 goal buys
    a 180-tile deck. Raising this asks for a longer game, not for better play; raising
    Skill is what asks for better play.

    The minimum is 2000, because the starting tiles alone can score up to about 1200 on
    a good run. A YAML with a lower value is raised to 2000.
    """

    display_name = "Score Goal"
    range_start = 2000
    range_end = 20000
    default = 5000


class FlagGoal(RaisedMinimumRange):
    """
    Flags to complete in a single run when the goal is "flags".

    A single run, not a running total. That makes it the direct counterpart of Score Goal:
    both ask the last run to be your best one, and both cost tiles to reach. Raising this
    asks for a longer game.

    How many flag tiles it buys depends on Skill, since you will not close every flag you
    are offered - at "medium" a 20-flag goal grants 26 of them.

    The minimum is 10. A YAML with a lower value is raised to 10.
    """

    display_name = "Flag Goal"
    range_start = 10
    range_end = 60
    default = 15





class TilesPerPack(Range):
    """
    How many tiles each tile item grants.

    Tiles are the entire run: the vanilla ways of earning more mid-run are disabled, so
    a run lasts exactly as many placements as you have been given tiles.

    This controls how your tiles are parcelled out, NOT how many you get. The size of the
    pool is worked out from your goal and your checks, so that finishing takes most of
    what you were given. Small packs mean more, smaller deliveries; large packs mean
    fewer, chunkier ones.

    If the seed cannot fit that many packs into its locations, the packs are made bigger
    rather than the tile budget being cut.
    """

    display_name = "Tiles Per Pack"
    range_start = 1
    range_end = 20
    default = 3


class StartingTerrains(Range):
    """
    How many terrains you start with. You always start with at least one, or there
    would be nothing to build.

    Terrains named in Starting Terrain Choice are taken first; the rest are picked at
    random (skipping Excluded Starting Terrains) until this many are reached. If you
    choose more terrains than this number, you simply start with all the ones you chose.
    """

    display_name = "Starting Terrains"
    range_start = 1
    range_end = 5
    default = 1


class StartingTerrainChoice(OptionSet):
    """
    Terrains you always start with, for example just Forest for a calm first run.

    Use the names Forest, Field, Village, Water and Train Track. These come first, and
    Starting Terrains then adds random ones up to that count. If you name more terrains
    than the count, you start with every one you named (the count is raised to fit).

    This only changes which terrains you start with. The number of items in the pool is
    unchanged, and every terrain you do not start with is still in the pool, so every
    seed stays beatable. Leave empty for a fully random start.
    """

    display_name = "Starting Terrain Choice"
    valid_keys = frozenset(data.TERRAIN_DISPLAY.values())


class ExcludedStartingTerrains(OptionSet):
    """
    Terrains that are never picked for the random part of your start.

    Use the names Forest, Field, Village, Water and Train Track. A terrain listed here
    can still be found in the pool, you just will not begin with it. Naming a terrain in
    both this and Starting Terrain Choice, or excluding all five with nothing chosen,
    stops generation with a clear error. If excluding leaves fewer terrains than
    Starting Terrains asks for, you start with the ones that remain.
    """

    display_name = "Excluded Starting Terrains"
    valid_keys = frozenset(data.TERRAIN_DISPLAY.values())


class IncludeRewardUnlocks(Choice):
    """
    Which of the game's 22 reward unlocks go into the item pool. They are useful items:
    they widen which special flag tiles the game can offer you, but no check requires one.
    Cosmetic skins are never included.

    all: the 16 tile unlocks (windmill, boat, deer and so on) and the 6 biome unlocks.
    tiles: only the 16 tile unlocks.
    biomes: only the 6 biome unlocks, which are mostly visual.
    none: neither.

    Older YAMLs that set this to true or false still work: true means all, false means none.
    """

    display_name = "Include Reward Unlocks"
    option_none = 0
    option_all = 1
    option_tiles = 2
    option_biomes = 3
    alias_true = option_all
    alias_false = option_none
    default = option_all


class TrapPercentage(Range):
    """
    How much of the filler becomes traps, as a percentage. 0 turns traps off.

    Traps only ever replace filler (Spare Tiles or Empty Tile Packs). They never add items, never take a place
    from anything else, and are never needed for a check, so the pool size, the check
    count and the logic are the same with traps on or off. Only the mix of filler changes.

    Tile Drain removes a few tiles from your stack. Terrain Lock leaves one of your
    terrains out of the next run. Flag Fog gives the next run fewer flag tiles. None of
    them can end a run on the spot, and none of them takes anything permanent from you.
    """

    display_name = "Trap Percentage"
    range_start = 0
    range_end = 100
    default = 0


class TileDrainWeight(Range):
    """How likely a trap is to be Tile Drain, compared with the other two trap weights."""

    display_name = "Tile Drain Weight"
    range_start = 0
    range_end = 100
    default = 50


class TerrainLockWeight(Range):
    """How likely a trap is to be Terrain Lock, compared with the other two trap weights."""

    display_name = "Terrain Lock Weight"
    range_start = 0
    range_end = 100
    default = 25


class FlagFogWeight(Range):
    """How likely a trap is to be Flag Fog, compared with the other two trap weights."""

    display_name = "Flag Fog Weight"
    range_start = 0
    range_end = 100
    default = 25


class TileDrainSize(Range):
    """
    How many tiles one Tile Drain removes. The mod never drains a stack below 10 tiles, so
    a drain can shorten a run but never end one.
    """

    display_name = "Tile Drain Size"
    range_start = 1
    range_end = 10
    default = 3


@dataclass
class DorfromantikOptions(PerGameCommonOptions):
    goal: Goal
    skill: Skill
    score_goal: ScoreGoal
    flag_goal: FlagGoal
    tiles_per_pack: TilesPerPack
    starting_terrains: StartingTerrains
    starting_terrain_choice: StartingTerrainChoice
    excluded_starting_terrains: ExcludedStartingTerrains
    include_reward_unlocks: IncludeRewardUnlocks
    trap_percentage: TrapPercentage
    tile_drain_weight: TileDrainWeight
    terrain_lock_weight: TerrainLockWeight
    flag_fog_weight: FlagFogWeight
    tile_drain_size: TileDrainSize


option_groups = [
    OptionGroup(
        "Goal",
        [Goal, Skill, ScoreGoal, FlagGoal],
    ),
    OptionGroup(
        "Item Pool",
        [TilesPerPack, StartingTerrains, StartingTerrainChoice, ExcludedStartingTerrains, IncludeRewardUnlocks],
    ),
    OptionGroup(
        "Traps",
        [TrapPercentage, TileDrainWeight, TerrainLockWeight, FlagFogWeight, TileDrainSize],
    ),
]

option_presets = {
    "short": {
        "goal": Goal.option_flags,
        "flag_goal": 20,
        "skill": Skill.option_easy,
    },
    "score attack": {
        "goal": Goal.option_score,
        "score_goal": 8000,
        "skill": Skill.option_hard,
    },
}
