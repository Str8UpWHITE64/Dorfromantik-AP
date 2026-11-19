"""
Universal Tracker rebuilds a world from slot data alone, with no player YAML. The rebuilt
world must offer the same locations, the same item pool and the same access rules as the
one that made the seed, including the values that were rolled at random.
"""

import json
from typing import Any

from BaseClasses import CollectionState
from Options import PerGameCommonOptions
from test.general import setup_solo_multiworld
from worlds.AutoWorld import call_all

from .. import items
from ..world import DorfromantikWorld
from .bases import DorfromantikTestBase

GEN_STEPS = ("generate_early", "create_regions", "create_items", "set_rules")

MIXES: dict[str, dict[str, Any]] = {
    "random start, flags": {"goal": "flags", "flag_goal": 20, "starting_terrains": 3,
                            "skill": "easy"},
    "chosen start, score, tiles only": {"goal": "score", "score_goal": 8000, "skill": "hard",
                                        "include_reward_unlocks": "tiles",
                                        "starting_terrain_choice": ["Water"],
                                        "starting_terrains": 2,
                                        "excluded_starting_terrains": ["Village"]},
    "biomes, traps": {"goal": "flags", "include_reward_unlocks": "biomes",
                      "trap_percentage": 60, "tiles_per_pack": 5, "tile_drain_size": 7},
    "no rewards, score": {"goal": "score", "include_reward_unlocks": "none",
                          "starting_terrains": 5, "trap_percentage": 30},
    "all rewards, traps": {"goal": "score", "score_goal": 3000, "include_reward_unlocks": "all",
                           "trap_percentage": 100, "flag_fog_weight": 100,
                           "tile_drain_weight": 0, "terrain_lock_weight": 0},
}


def rebuild(slot_data: dict[str, Any], seed: int | None = None) -> DorfromantikWorld:
    """Rebuilds the way Universal Tracker does: default options, plus the passthrough."""
    multiworld = setup_solo_multiworld(DorfromantikWorld, ())
    if seed is not None:
        multiworld.worlds[1].random.seed(seed)
    multiworld.re_gen_passthrough = {
        DorfromantikWorld.game: DorfromantikWorld.interpret_slot_data(slot_data)}
    for step in GEN_STEPS:
        call_all(multiworld, step)
    return multiworld.worlds[1]


def pool(world: DorfromantikWorld) -> list[str]:
    multiworld = world.multiworld
    precollected = [item.name for item in multiworld.precollected_items[world.player]]
    in_pool = [item.name for item in multiworld.itempool if item.player == world.player]
    # Filler is shuffled by the seed's random and carries no logic, so only its count is
    # compared; everything else must match exactly.
    filler_names = (items.SPARE_TILE, items.EMPTY_TILE_PACK, *items.TRAP_KEYS)
    fixed = [n for n in in_pool if n not in filler_names]
    return sorted(precollected) + sorted(fixed) + [f"filler x{len(in_pool) - len(fixed)}"]


def state_with(world: DorfromantikWorld, item_names: list[str]) -> CollectionState:
    state = CollectionState(world.multiworld)
    for name in item_names:
        state.collect(world.create_item(name), prevent_sweep=True)
    return state


def reachable(world: DorfromantikWorld, item_names: list[str]) -> set[str]:
    state = state_with(world, item_names)
    return {loc.name for loc in world.multiworld.get_locations(world.player)
            if loc.can_reach(state)}


class TestRebuildMatches(DorfromantikTestBase):
    auto_construct = False

    def check(self, options: dict[str, Any]) -> None:
        self.options = options
        self.world_setup()
        original = self.world
        slot_data = json.loads(json.dumps(original.fill_slot_data()))
        rebuilt = rebuild(slot_data)

        def names(w: DorfromantikWorld) -> list[str]:
            return sorted(loc.name for loc in w.multiworld.get_locations(w.player))

        self.assertEqual(names(original), names(rebuilt))
        self.assertEqual(original.starting_terrains, rebuilt.starting_terrains)
        self.assertEqual(original.dropped_rewards, rebuilt.dropped_rewards)
        self.assertEqual(original.pool_plan, rebuilt.pool_plan)
        self.assertEqual(pool(original), pool(rebuilt))

        # Same access rules: the same locations open for several collections.
        terrains = list(items.TERRAIN_ITEM_NAMES.values())
        collections = [
            [],
            [items.QUEST_TILE] * 3,
            [items.QUEST_TILE] * 12 + terrains * 2,
            [items.QUEST_TILE] * 40 + terrains * 30,
            terrains[:1] * 4 + [items.QUEST_TILE] * 8,
        ]
        for collected in collections:
            self.assertEqual(reachable(original, collected), reachable(rebuilt, collected))
            self.assertEqual(
                original.multiworld.completion_condition[original.player](
                    state_with(original, collected)),
                rebuilt.multiworld.completion_condition[rebuilt.player](
                    state_with(rebuilt, collected)))

    def test_every_mix(self) -> None:
        for label, options in MIXES.items():
            with self.subTest(label):
                self.check(options)

    def test_random_start_is_not_rolled_again(self) -> None:
        # A different seed would roll different starting terrains; the rebuild must keep
        # the original's, whatever its own random says.
        self.options = {"starting_terrains": 2}
        self.world_setup()
        slot_data = json.loads(json.dumps(self.world.fill_slot_data()))
        for seed in range(12):
            self.assertEqual(slot_data["starting_terrains"],
                             rebuild(slot_data, seed).starting_terrains)


class TestSlotDataForRebuild(DorfromantikTestBase):
    options = {"include_reward_unlocks": "tiles", "trap_percentage": 20}

    def test_tracker_can_generate_without_yaml(self) -> None:
        self.assertTrue(DorfromantikWorld.ut_can_gen_without_yaml)

    def test_every_world_option_is_in_slot_data(self) -> None:
        slot_data = self.world.fill_slot_data()
        own = set(type(self.world.options).__dataclass_fields__) \
            - set(PerGameCommonOptions.__dataclass_fields__)
        self.assertEqual(own, set(slot_data["tracker_options"]))

    def test_slot_data_is_json(self) -> None:
        json.dumps(self.world.fill_slot_data())

    def test_existing_keys_still_present(self) -> None:
        slot_data = self.world.fill_slot_data()
        for key in ("goal", "score_goal", "flag_goal", "tiles_per_pack", "terrain_items",
                    "reward_items", "starting_terrains", "trap_items", "tile_drain_size",
                    "score_checks", "flag_checks", "terrain_flag_checks", "run_flag_checks",
                    "terrain_run_flag_checks"):
            self.assertIn(key, slot_data)


class TestOldSlotData(DorfromantikTestBase):
    def test_seed_made_before_the_keys_existed_is_declined(self) -> None:
        slot_data = self.world.fill_slot_data()
        for key in ("tracker_options", "tracker_dropped_rewards"):
            del slot_data[key]
        self.assertIsNone(DorfromantikWorld.interpret_slot_data(slot_data))

    def test_malformed_data_is_declined_not_raised(self) -> None:
        for bad in ({}, {"tracker_options": 5},
                    {"tracker_options": {}, "starting_terrains": []}, None):
            self.assertIsNone(DorfromantikWorld.interpret_slot_data(bad))

    def test_a_world_without_passthrough_rolls_normally(self) -> None:
        self.assertIsNone(self.world.restored)
