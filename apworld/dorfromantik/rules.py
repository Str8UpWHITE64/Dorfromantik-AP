from __future__ import annotations

from typing import TYPE_CHECKING

from BaseClasses import CollectionState

from . import data, items, locations

if TYPE_CHECKING:
    from .world import DorfromantikWorld


def terrain_tiles_in_logic(state: CollectionState, world: DorfromantikWorld) -> int:
    """Tiles from terrain packs alone."""
    per_pack = world.pool_plan.tiles_per_pack
    total = 0
    for name in items.TERRAIN_ITEM_NAMES.values():
        total += state.count(name, world.player) * per_pack
    return total


def tiles_in_logic(state: CollectionState, world: DorfromantikWorld) -> int:
    """
    Tiles logic is willing to assume the player has.

    Terrain packs and Quest Tiles are counted: a Quest Tile is a stack slot the player
    places like any other, and the pool's tile budget includes them. Spare Tiles also
    lengthen runs, but leaving them out keeps every estimate on the pessimistic side.
    """
    return terrain_tiles_in_logic(state, world) + state.count(items.QUEST_TILE, world.player)


def quest_tiles(state: CollectionState, world: DorfromantikWorld) -> int:
    return state.count(items.QUEST_TILE, world.player)


def has_any_terrain(state: CollectionState, world: DorfromantikWorld) -> bool:
    return any(state.has(name, world.player) for name in items.TERRAIN_ITEM_NAMES.values())


def can_play(state: CollectionState, world: DorfromantikWorld) -> bool:
    """A run needs terrain to build with and enough tiles to form anything."""
    return has_any_terrain(state, world) and terrain_tiles_in_logic(state, world) >= data.MIN_VIABLE_DECK


quest_tiles_needed_for_flags = data.quest_tiles_needed_for_flags
quest_tiles_needed_for_terrain_flags = data.quest_tiles_needed_for_terrain_flags
tiles_needed_for_score = data.tiles_needed_for_score


def set_all_rules(world: DorfromantikWorld) -> None:
    player = world.player

    for count in locations.selected_flag_counts(world):
        needed = quest_tiles_needed_for_flags(count)
        world.get_location(locations.flag_location_name(count)).access_rule = (
            lambda state, needed=needed: can_play(state, world) and quest_tiles(state, world) >= needed
        )

    for terrain in data.TERRAINS:
        terrain_item = items.TERRAIN_ITEM_NAMES[terrain]
        for count in locations.selected_terrain_flag_counts(world):
            needed = quest_tiles_needed_for_terrain_flags(count)
            name = locations.terrain_flag_location_name(terrain, count)
            world.get_location(name).access_rule = (
                lambda state, terrain_item=terrain_item, needed=needed: state.has(terrain_item, player)
                and can_play(state, world)
                and quest_tiles(state, world) >= needed
            )

    # Per-run flags cannot be accumulated over attempts: one run has to contain them all,
    # so the run itself must hold at least that many flag tiles.
    for count in locations.selected_run_flag_counts(world):
        needed = data.quest_tiles_needed_for_run_flags(count, world.skill)
        world.get_location(locations.run_flag_location_name(count)).access_rule = (
            lambda state, needed=needed: can_play(state, world) and quest_tiles(state, world) >= needed
        )

    for terrain in data.TERRAINS:
        terrain_item = items.TERRAIN_ITEM_NAMES[terrain]
        for count in locations.selected_terrain_run_flag_counts(world):
            needed = data.quest_tiles_needed_for_terrain_run_flags(count, world.skill)
            name = locations.terrain_run_flag_location_name(terrain, count)
            world.get_location(name).access_rule = (
                lambda state, terrain_item=terrain_item, needed=needed: state.has(terrain_item, player)
                and can_play(state, world)
                and quest_tiles(state, world) >= needed
            )

    for score in locations.selected_score_thresholds(world):
        needed_tiles = tiles_needed_for_score(score, world.skill)
        world.get_location(locations.score_location_name(score)).access_rule = (
            lambda state, needed_tiles=needed_tiles: has_any_terrain(state, world)
            and tiles_in_logic(state, world) >= needed_tiles
        )

    set_goal_rule(world)


def set_goal_rule(world: DorfromantikWorld) -> None:
    goal_location = world.get_location("Goal")

    if world.options.goal == world.options.goal.option_score:
        needed_tiles = tiles_needed_for_score(world.score_goal, world.skill)
        goal_location.access_rule = lambda state: has_any_terrain(state, world) and (
            tiles_in_logic(state, world) >= needed_tiles
        )
    else:
        # A single run has to carry them all, so this is the per-run requirement - not the
        # cumulative one, which any number of replays would eventually satisfy.
        needed = data.quest_tiles_needed_for_run_flags(
            world.options.flag_goal.value, world.skill)
        goal_location.access_rule = lambda state: can_play(state, world) and quest_tiles(state, world) >= needed

    world.multiworld.completion_condition[world.player] = lambda state: state.has("Victory", world.player)

