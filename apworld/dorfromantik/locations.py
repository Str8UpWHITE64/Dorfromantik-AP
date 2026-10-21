from __future__ import annotations

import math
from typing import TYPE_CHECKING, NamedTuple

from BaseClasses import Location

from . import data, items

if TYPE_CHECKING:
    from .world import DorfromantikWorld

# Location ids are fixed and independent of options. The upper bounds below match the
# range_end of the corresponding options, so ids never shift when a setting changes.
MAX_FLAG_CHECKS = 100
MAX_TERRAIN_FLAG_CHECKS = 20
MAX_SCORE_CHECKS = 40
MAX_RUN_FLAG_CHECKS = 50
MAX_TERRAIN_RUN_FLAG_CHECKS = 10

# Per-run flag counts begin here; see selected_run_flag_counts for why.
RUN_FLAG_START = 2

# Score milestones are fixed multiples of this, so "Reach 2500 Points" always means the
# same thing and can have a stable id. See score_location_name.
SCORE_STEP = 500

FLAG_ID_BASE = 1000
TERRAIN_FLAG_ID_BASE = 2000
TERRAIN_FLAG_STRIDE = 100
SCORE_ID_BASE = 3000
RUN_FLAG_ID_BASE = 4000
TERRAIN_RUN_FLAG_ID_BASE = 5000
TERRAIN_RUN_FLAG_STRIDE = 100

REGION_NAME = "Dorfromantik"


def flag_word(count: int) -> str:
    """The mod builds these same names client-side, so both must pluralise identically."""
    return "Flag" if count == 1 else "Flags"


def flag_location_name(count: int) -> str:
    return f"Complete {count} {flag_word(count)}"


def terrain_flag_location_name(terrain: str, count: int) -> str:
    return f"Complete {count} {data.TERRAIN_DISPLAY[terrain]} {flag_word(count)}"


def run_flag_location_name(count: int) -> str:
    return f"Complete {count} {flag_word(count)} in one run"


def terrain_run_flag_location_name(terrain: str, count: int) -> str:
    return f"Complete {count} {data.TERRAIN_DISPLAY[terrain]} {flag_word(count)} in one run"


def score_for_check(index: int) -> int:
    """Score threshold for the index-th score check, 1-based."""
    return index * SCORE_STEP


def score_location_name(score: int) -> str:
    """
    Named by the score itself, so a check reads "Reach 2500 Points".

    This requires the thresholds to be FIXED rather than scaled to the seed's goal:
    location names are the id lookup key and must be identical in every seed, so a
    per-seed threshold could not appear in the name.

    The consequence is that score checks are expensive in items - each one needs roughly
    SCORE_STEP / (the skill level's points-per-tile) more tiles than the last, and tiles
    arrive as items that need locations to live in. plan_pool absorbs this by enlarging
    packs when a seed asks for more than its locations can hold, so a seed that wants small
    packs should ask for a lower Score Goal (or Flag Goal) rather than a higher one.
    """
    return f"Reach {score} Points"


def _build_location_name_to_id() -> dict[str, int]:
    ids: dict[str, int] = {}

    for count in range(1, MAX_FLAG_CHECKS + 1):
        ids[flag_location_name(count)] = FLAG_ID_BASE + count

    for terrain_index, terrain in enumerate(data.TERRAINS):
        base = TERRAIN_FLAG_ID_BASE + terrain_index * TERRAIN_FLAG_STRIDE
        for count in range(1, MAX_TERRAIN_FLAG_CHECKS + 1):
            ids[terrain_flag_location_name(terrain, count)] = base + count

    # Runs to START + MAX so the highest configurable count still has an id.
    for count in range(RUN_FLAG_START, RUN_FLAG_START + MAX_RUN_FLAG_CHECKS):
        ids[run_flag_location_name(count)] = RUN_FLAG_ID_BASE + count

    for terrain_index, terrain in enumerate(data.TERRAINS):
        base = TERRAIN_RUN_FLAG_ID_BASE + terrain_index * TERRAIN_RUN_FLAG_STRIDE
        for count in range(1, MAX_TERRAIN_RUN_FLAG_CHECKS + 1):
            ids[terrain_run_flag_location_name(terrain, count)] = base + count

    for index in range(1, MAX_SCORE_CHECKS + 1):
        ids[score_location_name(score_for_check(index))] = SCORE_ID_BASE + index

    return ids


LOCATION_NAME_TO_ID: dict[str, int] = _build_location_name_to_id()


class DorfromantikLocation(Location):
    game = "Dorfromantik"


class CheckPlan(NamedTuple):
    """How many of each check the goal's deck can support."""

    flag: int
    terrain_flag: int
    run_flag: int
    terrain_run_flag: int
    score: int


def goal_tile_budget(world: DorfromantikWorld) -> int:
    """
    The deck the player's goal implies. Everything else is measured against this.

    A score goal converts directly at the skill rate. A flag goal converts through the
    flag tiles the run has to carry, then through the density those need: packing flags
    tighter than TILES_PER_QUEST_TILE is what the deck sweep found starts to fail.
    """
    if world.options.goal == world.options.goal.option_score:
        return data.tiles_needed_for_score(world.score_goal, world.skill)

    quest_tiles = data.quest_tiles_needed_for_run_flags(
        world.options.flag_goal.value, world.skill)
    return max(data.MIN_VIABLE_DECK, quest_tiles * data.TILES_PER_QUEST_TILE)


def quest_tiles_for_budget(tiles: int) -> int:
    """Flag tiles a deck of this size carries, at the density the sweep found safe."""
    return max(1, math.ceil(tiles / data.TILES_PER_QUEST_TILE))


def checks_supported_by_goal(world: DorfromantikWorld) -> CheckPlan:
    """
    Derives the number of checks from the goal, rather than asking for it.

    The goal is the player's decision and is never adjusted. That makes it the fixed point
    everything else answers to: a check demanding a longer deck than the goal provides
    would either be unreachable, or - if the deck were grown to fit - would let the player
    finish long before their items arrived. Asking for both a goal and a check count let
    the two disagree, and whichever was larger silently won.

    Each cap below is the inverse of the matching requirement formula in data.py, so a
    generated check can always be satisfied by the deck the goal pays for.
    """
    tiles = goal_tile_budget(world)
    quest_tiles = quest_tiles_for_budget(tiles)

    # Cumulative flags accrue across runs, so the deck's flags multiply by the number of
    # runs logic expects a player to sit through.
    flag = min(MAX_FLAG_CHECKS, max(5, quest_tiles * data.EXPECTED_RUNS))

    # One terrain's share of those, worst case being all five owned.
    terrain_flag = min(MAX_TERRAIN_FLAG_CHECKS,
                       max(1, (quest_tiles * data.EXPECTED_RUNS) // data.TERRAIN_FLAG_DILUTION))

    # Per-run flags cannot be spread over attempts: the run itself must carry the tiles.
    # Note this is the inverse of quest_tiles_needed_for_run_flags, completion rate and
    # all - not a 1:1 count. Treating a flag as costing one flag tile understated it and
    # let the run-flag checks quietly push the deck past what the goal pays for.
    closable = quest_tiles * data.SKILL_FLAG_COMPLETION[world.skill] // 100

    run_flag = min(MAX_RUN_FLAG_CHECKS, max(0, closable - RUN_FLAG_START + 1))

    terrain_run_flag = min(MAX_TERRAIN_RUN_FLAG_CHECKS,
                           closable // data.TERRAIN_FLAG_DILUTION)

    # Milestones stop at the goal. One above it would need a deck the goal never pays for.
    reachable_score = (
        world.score_goal if world.options.goal == world.options.goal.option_score
        else int(tiles * data.points_per_tile(world.skill))
    )
    score = min(MAX_SCORE_CHECKS, reachable_score // SCORE_STEP)

    return CheckPlan(flag, terrain_flag, run_flag, terrain_run_flag, score)


def selected_flag_counts(world: DorfromantikWorld) -> list[int]:
    return list(range(1, world.check_plan.flag + 1))


def selected_terrain_flag_counts(world: DorfromantikWorld) -> list[int]:
    return list(range(1, world.check_plan.terrain_flag + 1))


def selected_run_flag_counts(world: DorfromantikWorld) -> list[int]:
    """
    Starts at 2, not 1.

    "Complete 1 Flag in one run" is satisfied by the same moment that already awards
    "Complete 1 Flag", so it is pure duplication. The per-terrain variants do start at 1,
    since getting a specific terrain's flag within a single run is a real constraint.
    """
    return list(range(RUN_FLAG_START, RUN_FLAG_START + world.check_plan.run_flag))


def selected_terrain_run_flag_counts(world: DorfromantikWorld) -> list[int]:
    return list(range(1, world.check_plan.terrain_run_flag + 1))


def selected_score_indices(world: DorfromantikWorld) -> list[int]:
    return list(range(1, world.check_plan.score + 1))


def selected_score_thresholds(world: DorfromantikWorld) -> list[int]:
    """Fixed ladder: SCORE_STEP, 2x SCORE_STEP, and so on."""
    return [score_for_check(index) for index in selected_score_indices(world)]


def create_all_locations(world: DorfromantikWorld) -> None:
    region = world.get_region(REGION_NAME)

    names: list[str] = [flag_location_name(count) for count in selected_flag_counts(world)]

    for terrain in data.TERRAINS:
        names += [terrain_flag_location_name(terrain, count) for count in selected_terrain_flag_counts(world)]

    names += [run_flag_location_name(count) for count in selected_run_flag_counts(world)]

    for terrain in data.TERRAINS:
        names += [
            terrain_run_flag_location_name(terrain, count)
            for count in selected_terrain_run_flag_counts(world)
        ]

    names += [score_location_name(score) for score in selected_score_thresholds(world)]

    region.add_locations({name: LOCATION_NAME_TO_ID[name] for name in names}, DorfromantikLocation)

    region.add_event("Goal", "Victory", location_type=DorfromantikLocation, item_type=items.DorfromantikItem)
