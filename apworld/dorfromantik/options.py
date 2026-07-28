from dataclasses import dataclass

from Options import Choice, OptionGroup, PerGameCommonOptions, Range, Toggle


class Goal(Choice):
    """
    What finishes the seed.

    score: reach the target score in a single run.
    flags: complete the target number of flags in total, across all runs.
    """

    display_name = "Goal"
    option_score = 0
    option_flags = 1
    default = option_flags


class Skill(Choice):
    """
    How well you expect to play, which decides how many tiles a score target is worth.

    Measured Archipelago play averages about 26 points per placement, sustained flat over
    a whole run. Pick the level nearest your own: a higher setting means a shorter deck for
    the same goal, so every placement has to pull more weight and a wasted tile costs more.

    easy:   25.0 points per tile - 200 tiles to reach 5000
    medium: 27.8 points per tile - 180 tiles to reach 5000
    hard:   30.3 points per tile - 165 tiles to reach 5000
    pro:    33.3 points per tile - 150 tiles to reach 5000

    This affects score checks and a score goal only. Flag goals are unaffected.
    """

    display_name = "Skill"
    option_easy = 0
    option_medium = 1
    option_hard = 2
    option_pro = 3
    default = option_medium


class ScoreGoal(Range):
    """
    Score to reach in one run when the goal is "score".

    How many tiles this costs depends on the Skill setting - at "medium" a 5000 goal buys
    a 180-tile deck. Raising this asks for a longer game, not for better play; raising
    Skill is what asks for better play.
    """

    display_name = "Score Goal"
    range_start = 500
    range_end = 20000
    default = 5000


class FlagGoal(Range):
    """
    Total flags to complete when the goal is "flags". Counts across every run.
    """

    display_name = "Flag Goal"
    range_start = 5
    range_end = 200
    default = 50


class FlagChecks(Range):
    """
    How many cumulative "Complete N Flags" locations exist.
    """

    display_name = "Flag Checks"
    range_start = 5
    range_end = 100
    default = 40


class TerrainFlagChecks(Range):
    """
    How many "Complete N <terrain> Flags" locations exist per terrain, for each of the
    five terrains. These require actually owning that terrain, since flags of a terrain
    you do not own cannot spawn at all.
    """

    display_name = "Terrain Flag Checks"
    range_start = 0
    range_end = 20
    default = 5


class RunFlagChecks(Range):
    """
    How many "Complete N Flags in one run" locations exist.

    Unlike the cumulative flag checks, these cannot be chipped away at across attempts —
    a single run has to carry them — so they are what make starting over feel different
    rather than repetitive.
    """

    display_name = "Run Flag Checks"
    range_start = 0
    range_end = 50
    default = 12


class TerrainRunFlagChecks(Range):
    """
    How many "Complete N <terrain> Flags in one run" locations exist, per terrain.

    Kept low by default: only a fraction of a run's flags will be any one terrain, so
    these demand a lot of quest tiles.
    """

    display_name = "Terrain Run Flag Checks"
    range_start = 0
    range_end = 10
    default = 3


class ScoreChecks(Range):
    """
    How many "Reach N Points" locations exist, in steps of 500: 500, 1000, 1500, and so on.

    These are single-run scores and the main reason to accumulate a large deck - each one
    costs roughly 25 more tiles than the last. If you want small tile packs, keep this
    low, or the generator will enlarge your packs to keep the highest one reachable.
    """

    display_name = "Score Checks"
    range_start = 0
    range_end = 40
    default = 6


class TilesPerPack(Range):
    """
    How many tiles each tile item grants.

    Tiles are the entire run: the vanilla ways of earning more mid-run are disabled, so
    a run lasts exactly as many placements as you have been given tiles.
    """

    display_name = "Tiles Per Pack"
    range_start = 1
    range_end = 20
    default = 3


class TerrainPacks(Range):
    """
    How many tile packs exist per terrain. A terrain pack grants both tiles and a
    heavier presence of that terrain in the mix.
    """

    display_name = "Terrain Packs"
    range_start = 1
    range_end = 12
    default = 4


class QuestTiles(Range):
    """
    How many "Quest Tile" items exist. Each one adds a guaranteed flag tile to every
    run, and flags are where checks come from, so this is your rate of progress.
    """

    display_name = "Quest Tiles"
    range_start = 1
    range_end = 40
    default = 15


class StartingTerrains(Range):
    """
    How many terrains you start with. You always start with at least one, or there
    would be nothing to build.
    """

    display_name = "Starting Terrains"
    range_start = 1
    range_end = 5
    default = 1


class IncludeRewardUnlocks(Toggle):
    """
    Add the game's 22 tile and biome unlocks (windmills, boats, biomes, and so on) to
    the item pool. Cosmetic skins are never included.
    """

    display_name = "Include Reward Unlocks"
    default = 1


@dataclass
class DorfromantikOptions(PerGameCommonOptions):
    goal: Goal
    skill: Skill
    score_goal: ScoreGoal
    flag_goal: FlagGoal
    flag_checks: FlagChecks
    terrain_flag_checks: TerrainFlagChecks
    run_flag_checks: RunFlagChecks
    terrain_run_flag_checks: TerrainRunFlagChecks
    score_checks: ScoreChecks
    tiles_per_pack: TilesPerPack
    terrain_packs: TerrainPacks
    quest_tiles: QuestTiles
    starting_terrains: StartingTerrains
    include_reward_unlocks: IncludeRewardUnlocks


option_groups = [
    OptionGroup(
        "Goal",
        [Goal, Skill, ScoreGoal, FlagGoal],
    ),
    OptionGroup(
        "Locations",
        [FlagChecks, TerrainFlagChecks, RunFlagChecks, TerrainRunFlagChecks, ScoreChecks],
    ),
    OptionGroup(
        "Item Pool",
        [TilesPerPack, TerrainPacks, QuestTiles, StartingTerrains, IncludeRewardUnlocks],
    ),
]

option_presets = {
    "short": {
        "goal": Goal.option_flags,
        "flag_goal": 20,
        "flag_checks": 15,
        "terrain_flag_checks": 2,
        "score_checks": 5,
        "quest_tiles": 8,
        "terrain_packs": 2,
    },
    "score attack": {
        "goal": Goal.option_score,
        "score_goal": 8000,
        "flag_checks": 20,
        "terrain_flag_checks": 3,
        "score_checks": 20,
        "terrain_packs": 8,
    },
}
