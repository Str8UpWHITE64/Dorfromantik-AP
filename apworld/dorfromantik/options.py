from dataclasses import dataclass

from Options import Choice, OptionGroup, PerGameCommonOptions, Range, Toggle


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
    Flags to complete in a single run when the goal is "flags".

    A single run, not a running total. That makes it the direct counterpart of Score Goal:
    both ask the last run to be your best one, and both cost tiles to reach. Raising this
    asks for a longer game.

    How many flag tiles it buys depends on Skill, since you will not close every flag you
    are offered - at "medium" a 20-flag goal grants 26 of them.
    """

    display_name = "Flag Goal"
    range_start = 5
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
    """

    display_name = "Starting Terrains"
    range_start = 1
    range_end = 5
    default = 1


class IncludeRewardUnlocks(Toggle):
    """
    Add the game's 22 tile and biome unlocks (windmills, boats, biomes, and so on) to
    the item pool. They are useful items: they widen which special
    flag tiles the game can offer you, but no check requires one. Cosmetic skins are never
    included.
    """

    display_name = "Include Reward Unlocks"
    default = 1


@dataclass
class DorfromantikOptions(PerGameCommonOptions):
    goal: Goal
    skill: Skill
    score_goal: ScoreGoal
    flag_goal: FlagGoal
    tiles_per_pack: TilesPerPack
    starting_terrains: StartingTerrains
    include_reward_unlocks: IncludeRewardUnlocks


option_groups = [
    OptionGroup(
        "Goal",
        [Goal, Skill, ScoreGoal, FlagGoal],
    ),
    OptionGroup(
        "Item Pool",
        [TilesPerPack, StartingTerrains, IncludeRewardUnlocks],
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
