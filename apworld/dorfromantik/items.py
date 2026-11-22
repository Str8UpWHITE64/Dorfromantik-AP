from __future__ import annotations

import logging
import math
from typing import TYPE_CHECKING, NamedTuple

from BaseClasses import Item, ItemClassification
from Options import OptionError

from . import data, locations
from .options import IncludeRewardUnlocks

if TYPE_CHECKING:
    from .world import DorfromantikWorld

# Item ids are fixed and independent of options, so a given id always means the same
# item regardless of how a seed was rolled.
TERRAIN_ID_BASE = 100
QUEST_TILE_ID = 200
TILE_PACK_ID = 201
SPARE_TILE_ID = 202
EMPTY_TILE_PACK_ID = 203
REWARD_ID_BASE = 300
TRAP_ID_BASE = 400

QUEST_TILE = "Quest Tile"
TILE_PACK = "Tile Pack"
SPARE_TILE = "Spare Tile"
# The filler grants exactly one tile, whatever Tiles Per Pack says.
SPARE_TILE_SIZE = 1
# The rest of the leftover filler: an item that is just a location marker and adds no
# tiles at all, so the filler cannot pay for the goal a second time.
EMPTY_TILE_PACK = "Empty Tile Pack"
# Spare Tiles are at most this share of the goal's tile budget, the rest of the filler
# being Empty Tile Packs. Half the filler as Spare Tiles added more tiles than a small
# goal needed in the first place, so the goal could be reached long before its checks.
SPARE_TILE_BUDGET_PERCENT = 10

TILE_DRAIN = "Tile Drain"
TERRAIN_LOCK = "Terrain Lock"
FLAG_FOG = "Flag Fog"
# Name -> the key the mod uses for it (sent in slot_data as trap_items).
TRAP_KEYS: dict[str, str] = {
    TILE_DRAIN: "tile_drain",
    TERRAIN_LOCK: "terrain_lock",
    FLAG_FOG: "flag_fog",
}


def _build_item_name_to_id() -> dict[str, int]:
    ids: dict[str, int] = {}

    for index, terrain in enumerate(data.TERRAINS):
        ids[data.terrain_item_name(terrain)] = TERRAIN_ID_BASE + index

    ids[QUEST_TILE] = QUEST_TILE_ID
    ids[TILE_PACK] = TILE_PACK_ID
    ids[SPARE_TILE] = SPARE_TILE_ID
    ids[EMPTY_TILE_PACK] = EMPTY_TILE_PACK_ID

    for index, reward in enumerate(data.REWARD_UNLOCKS):
        ids[reward.name] = REWARD_ID_BASE + index

    for index, trap in enumerate(TRAP_KEYS):
        ids[trap] = TRAP_ID_BASE + index

    return ids


ITEM_NAME_TO_ID: dict[str, int] = _build_item_name_to_id()


def selected_rewards(world: "DorfromantikWorld") -> list[data.RewardUnlock]:
    """The reward unlocks the Include Reward Unlocks option puts in the pool."""
    wanted = {
        IncludeRewardUnlocks.option_all: ("Tile", "Biome"),
        IncludeRewardUnlocks.option_tiles: ("Tile",),
        IncludeRewardUnlocks.option_biomes: ("Biome",),
    }.get(world.options.include_reward_unlocks.value, ())
    return [reward for reward in data.REWARD_UNLOCKS if reward.unlock_type in wanted]

TERRAIN_ITEM_NAMES: dict[str, str] = {
    terrain: data.terrain_item_name(terrain) for terrain in data.TERRAINS
}
ITEM_NAME_TO_TERRAIN: dict[str, str] = {name: terrain for terrain, name in TERRAIN_ITEM_NAMES.items()}


class DorfromantikItem(Item):
    game = "Dorfromantik"


def classification_for(name: str) -> ItemClassification:
    # Terrain tiles gate every flag of that terrain, since the mod restricts the quest
    # pool to terrain the player owns - a Village flag cannot even spawn without
    # Village tiles - and they are the only tiles logic counts toward score.
    if name in ITEM_NAME_TO_TERRAIN:
        return ItemClassification.progression

    # Flags are the check source, so how many a run contains is progression.
    if name == QUEST_TILE:
        return ItemClassification.progression

    # Generic tiles genuinely lengthen a run, but no rule ever requires them, so they
    # are safe as repeatable filler.
    if name == TILE_PACK:
        return ItemClassification.useful

    # The one-tile leftover filler.
    if name in (SPARE_TILE, EMPTY_TILE_PACK):
        return ItemClassification.filler

    # Reward unlocks change this player's game: each one adds quest-tile types and biome
    # palettes to what the game can offer. No check requires a particular one, because a
    # run's flag count is forced by the Quest Tile schedule whichever quest types fill it,
    # so they stay out of logic and are not progression. But they are not junk either.
    if name in data.REWARD_BY_NAME:
        return ItemClassification.useful

    # Traps only ever replace filler and no rule mentions them.
    if name in TRAP_KEYS:
        return ItemClassification.trap

    return ItemClassification.filler


def create_item(world: DorfromantikWorld, name: str) -> DorfromantikItem:
    return DorfromantikItem(name, classification_for(name), ITEM_NAME_TO_ID[name], world.player)


def get_random_filler_item_name(world: DorfromantikWorld) -> str:
    return SPARE_TILE


def trap_weights(world: DorfromantikWorld) -> dict[str, int]:
    options = world.options
    return {
        TILE_DRAIN: options.tile_drain_weight.value,
        TERRAIN_LOCK: options.terrain_lock_weight.value,
        FLAG_FOG: options.flag_fog_weight.value,
    }


def spare_tile_cap(world: DorfromantikWorld) -> int:
    """The most Spare Tiles the filler may hold: SPARE_TILE_BUDGET_PERCENT of the tile budget."""
    return world.pool_plan.tiles * SPARE_TILE_BUDGET_PERCENT // 100


def pick_filler_names(world: DorfromantikWorld, count: int) -> list[str]:
    """
    The names of the filler items: one-tile Spare Tiles, half the filler at most and never
    more than spare_tile_cap, and Empty Tile Packs (which add no tiles) for the rest,
    shuffled with the world's random so a seed is reproducible. The Trap Percentage
    option turns that share of the whole filler, of either kind, into traps. This only swaps
    filler for filler, so the number of items is exactly `count` whatever the option says.
    """
    percentage = world.options.trap_percentage.value
    weights = trap_weights(world)
    empty_count = max(count // 2, count - spare_tile_cap(world))
    plain = [EMPTY_TILE_PACK] * empty_count + [SPARE_TILE] * (count - empty_count)
    world.random.shuffle(plain)
    if percentage <= 0 or count <= 0 or not any(weights.values()):
        return plain

    trap_count = min(count, int(count * percentage / 100 + 0.5))
    names = list(weights)
    traps = world.random.choices(names, weights=[weights[n] for n in names], k=trap_count)
    result = traps + plain[trap_count:]
    world.random.shuffle(result)
    return result


def _top_score_target(world: DorfromantikWorld) -> int:
    targets = list(locations.selected_score_thresholds(world))
    if world.options.goal == world.options.goal.option_score:
        targets.append(world.options.score_goal.value)
    return max(targets) if targets else 0


class PoolPlan(NamedTuple):
    """The pool sized from the seed's goal, rather than from the options in isolation."""

    tiles: int
    """Total tiles the run should be able to reach: terrain packs plus Quest Tiles."""
    quest_tiles: int
    """Total flag tiles, including the precollected one. They count toward `tiles`."""
    tiles_per_pack: int
    """May exceed the option, so the required tiles fit the location budget."""


def plan_pool(world: DorfromantikWorld) -> PoolPlan:
    """
    Derives the item pool from the goal.

    A score goal and a flag goal both imply a run length: score needs tiles to earn
    points on, and flags need tiles to build the groups that close them. Sizing those
    independently via options lets a player pick a goal their pool can never reach, so
    the goal drives the pool and the options act as minimums.

    Quest tiles scale alongside, both to satisfy the flag requirements and to keep a
    long deck from being flag-starved.
    """
    configured_pack_size = world.options.tiles_per_pack.value
    total_locations = _total_location_count(world)

    # 1. Flags first: driven by the locations and the goal, and independent of deck size.
    required_quest_tiles = _required_quest_tiles(world)

    if required_quest_tiles >= total_locations:
        raise ValueError(
            f"Dorfromantik: this seed needs {required_quest_tiles} Quest Tiles but only has "
            f"{total_locations} locations to put items in. Lower Flag Goal (or Score Goal, if "
            f"Goal is Score), or raise Skill so the same goal needs fewer tiles."
        )

    # 2. Tiles: enough for the score target, and enough to actually service the flags.
    #
    # Nothing here is a player-set pool size, deliberately. Asking how many tiles the pool
    # should hold puts it in competition with the goal, and whichever number was larger
    # won: a big pool with a small goal finished at under a third of the items collected.
    # The deck is a consequence of what the seed asks of you, so it is derived only.
    top_score = _top_score_target(world)
    tiles = max(
        data.MIN_VIABLE_DECK,
        data.tiles_needed_for_score(top_score, world.skill) if top_score else 0,
        required_quest_tiles * data.TILES_PER_FLAG,
    )

    # 3. Top the flags up so a long deck is not flag-starved - but only with locations to
    #    spare. This is a quality-of-life nicety, whereas the packs are what actually make
    #    the goal reachable, so it must never crowd them out.
    density_target = math.ceil(tiles / data.TILES_PER_QUEST_TILE)
    quest_ceiling = max(required_quest_tiles, total_locations // 3)
    quest_tiles = min(max(required_quest_tiles, density_target), quest_ceiling)

    # 4. Pack size: tiles arrive as items and items need locations. If the required tiles
    #    cannot fit as separate packs, packs grow rather than overflowing the pool.
    pack_budget = total_locations - quest_tiles
    if pack_budget < 1:
        raise ValueError(
            "Dorfromantik: not enough locations to hold a usable item pool. "
            "Lower Flag Goal (or Score Goal, if Goal is Score), or raise Skill so the same "
            "goal needs fewer tiles."
        )

    tiles_per_pack = max(configured_pack_size, math.ceil(tiles / pack_budget))

    return PoolPlan(tiles=tiles, quest_tiles=quest_tiles, tiles_per_pack=tiles_per_pack)


def _total_location_count(world: DorfromantikWorld) -> int:
    return (
        len(locations.selected_flag_counts(world))
        + len(data.TERRAINS) * len(locations.selected_terrain_flag_counts(world))
        + len(locations.selected_run_flag_counts(world))
        + len(data.TERRAINS) * len(locations.selected_terrain_run_flag_counts(world))
        + len(locations.selected_score_indices(world))
    )


def _required_quest_tiles(world: DorfromantikWorld) -> int:
    needed = [1]

    for count in locations.selected_flag_counts(world):
        needed.append(data.quest_tiles_needed_for_flags(count))
    for count in locations.selected_terrain_flag_counts(world):
        needed.append(data.quest_tiles_needed_for_terrain_flags(count))
    for count in locations.selected_run_flag_counts(world):
        needed.append(data.quest_tiles_needed_for_run_flags(count, world.skill))
    for count in locations.selected_terrain_run_flag_counts(world):
        needed.append(data.quest_tiles_needed_for_terrain_run_flags(count, world.skill))
    if world.options.goal == world.options.goal.option_flags:
        needed.append(data.quest_tiles_needed_for_run_flags(
            world.options.flag_goal.value, world.skill))

    return max(needed)


def choose_starting_terrains(world: DorfromantikWorld) -> list[str]:
    """
    Chosen terrains first (in the game's terrain order), then random fill up to the
    Starting Terrains count, never picking an excluded terrain.

    Conflicts: choosing more than the count raises the count to fit; a terrain both
    chosen and excluded, or everything excluded with nothing chosen, is an error.
    Choosing a start never changes the pool, and every other terrain stays in it, so
    logic is unaffected.
    """
    by_display = {display: terrain for terrain, display in data.TERRAIN_DISPLAY.items()}
    chosen = {by_display[name] for name in world.options.starting_terrain_choice.value}
    excluded = {by_display[name] for name in world.options.excluded_starting_terrains.value}

    both = chosen & excluded
    if both:
        raise OptionError(
            f"Dorfromantik: {', '.join(sorted(data.TERRAIN_DISPLAY[t] for t in both))} is in both "
            "Starting Terrain Choice and Excluded Starting Terrains. Remove it from one.")
    if not chosen and len(excluded) >= len(data.TERRAINS):
        raise OptionError(
            "Dorfromantik: every terrain is excluded from the start and none is chosen, "
            "so there would be nothing to build with. Remove one from Excluded Starting Terrains.")

    if getattr(world, "restored", None) is not None:
        # Rebuilding from slot data: use what the seed rolled rather than rolling again.
        return [t for t in world.restored["starting_terrains"] if t in data.TERRAINS]

    result = [t for t in data.TERRAINS if t in chosen]
    wanted = min(max(world.options.starting_terrains.value, len(result)), len(data.TERRAINS))
    candidates = [t for t in data.TERRAINS if t not in chosen and t not in excluded]
    fill = min(wanted - len(result), len(candidates))
    if fill > 0:
        result += world.random.sample(candidates, fill)
    return result


def create_all_items(world: DorfromantikWorld) -> None:
    plan = world.pool_plan
    tiles_per_pack = plan.tiles_per_pack

    starting_terrains = choose_starting_terrains(world)
    world.starting_terrains = starting_terrains

    # --- terrain packs -----------------------------------------------------------
    # Every terrain gets at least one so its flags are reachable, then the rest are
    # spread evenly until the plan's tile budget is covered.
    per_terrain = {terrain: 1 for terrain in data.TERRAINS}

    # Quest Tiles are stack slots the player places too, so they count toward the budget
    # and the terrain packs only supply the rest.
    terrain_tiles = max(data.MIN_VIABLE_DECK, plan.tiles - plan.quest_tiles)
    total_needed = data.packs_needed_for_tiles(terrain_tiles, tiles_per_pack)

    # The starting kit is part of these totals, so a starting terrain must hold at least as
    # many packs as the kit gives it; otherwise taking them back out below would undercut
    # the budget.
    starting_packs = data.packs_needed_for_tiles(data.MIN_VIABLE_DECK, tiles_per_pack)
    kit_share: dict[str, int] = {}
    for offset in range(starting_packs):
        terrain = starting_terrains[offset % len(starting_terrains)]
        kit_share[terrain] = kit_share.get(terrain, 0) + 1
    for terrain, share in kit_share.items():
        per_terrain[terrain] = max(per_terrain[terrain], share)

    index = 0
    while sum(per_terrain.values()) < total_needed:
        per_terrain[data.TERRAINS[index % len(data.TERRAINS)]] += 1
        index += 1

    # A run needs a playable deck from the very first sphere, and logic only counts
    # terrain packs - so the starting kit has to be terrain packs, not generic tiles.
    for offset in range(starting_packs):
        terrain = starting_terrains[offset % len(starting_terrains)]
        world.push_precollected(world.create_item(TERRAIN_ITEM_NAMES[terrain]))
        per_terrain[terrain] -= 1

    itempool: list[Item] = []
    for terrain, count in per_terrain.items():
        itempool += [world.create_item(TERRAIN_ITEM_NAMES[terrain]) for _ in range(count)]

    # Recorded for the spoiler: how many tiles a run can ever contain caps the score that
    # is physically achievable, which is the thing that makes a score goal reasonable or
    # impossible.
    world.total_terrain_packs = sum(per_terrain.values()) + starting_packs

    # --- quest tiles -------------------------------------------------------------
    # One is granted up front: without a flag there is no way to make any check at all,
    # so sphere 0 would otherwise be empty.
    world.push_precollected(world.create_item(QUEST_TILE))

    itempool += [world.create_item(QUEST_TILE) for _ in range(max(0, plan.quest_tiles - 1))]

    # --- flavour -----------------------------------------------------------------
    itempool += [world.create_item(reward.name) for reward in selected_rewards(world)]

    # --- balance against the location count --------------------------------------
    unfilled = len(world.multiworld.get_unfilled_locations(world.player))
    surplus = len(itempool) - unfilled

    if surplus > 0:
        # Trim the least load-bearing items first. Order:
        #   1. Quest Tiles above what logic requires. These are a density nicety, so they
        #      go before anything the player would notice missing.
        #   2. Reward unlocks, only if that was not enough. Useful, so they are a last
        #      resort, and the loss is reported rather than silent.
        # Quest Tiles are never cut below the logic floor and terrain packs are never
        # touched - both are progression.
        quest_floor = _required_quest_tiles(world)
        while surplus > 0:
            remaining = sum(1 for item in itempool if item.name == QUEST_TILE)
            if remaining <= quest_floor:
                break
            # Quest Tiles are part of the tile budget logic relies on, so one is only
            # cut while the packs plus the Quest Tiles left still cover it.
            terrain_total = world.total_terrain_packs * tiles_per_pack
            if terrain_total + remaining - 1 < plan.tiles:
                break
            itempool.remove(next(item for item in itempool if item.name == QUEST_TILE))
            surplus -= 1

        if surplus > 0:
            rewards = [item for item in itempool if item.name in data.REWARD_BY_NAME]
            if getattr(world, "restored", None) is not None:
                recorded = set(world.restored["dropped_rewards"])
                dropped = [item for item in rewards if item.name in recorded]
            else:
                world.random.shuffle(rewards)
                dropped = rewards[:surplus]
            for item in dropped:
                itempool.remove(item)
            surplus -= len(dropped)
            if dropped:
                world.dropped_rewards = sorted(item.name for item in dropped)
                logging.warning(
                    "Dorfromantik (%s): not enough locations, dropped %d reward unlock(s): %s",
                    world.player_name, len(dropped), ", ".join(world.dropped_rewards))

        if surplus > 0:
            raise ValueError(
                f"Dorfromantik: the item pool needs {len(itempool)} items but only {unfilled} "
                f"locations exist. Lower Flag Goal (or Score Goal, if Goal is Score), or raise "
                f"Skill, so the goal needs fewer tiles. Raising Tiles Per Pack also packs the "
                f"tiles into fewer items."
            )

    filler_count = max(0, unfilled - len(itempool))
    itempool += [world.create_item(name) for name in pick_filler_names(world, filler_count)]

    world.multiworld.itempool += itempool

