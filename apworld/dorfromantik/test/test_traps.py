"""
Traps replace filler Spare Tiles and nothing else: the pool size, the check count and
logic are the same with traps on or off.
"""

import itertools

from BaseClasses import ItemClassification

from . import bases
from .. import items


def pool(test: bases.DorfromantikTestBase) -> list[str]:
    return [i.name for i in test.multiworld.itempool if i.player == test.player]


def traps_in(names: list[str]) -> list[str]:
    return [n for n in names if n in items.TRAP_KEYS]


def without_filler(names: list[str]) -> list[str]:
    return sorted(n for n in names if n not in (items.SPARE_TILE, items.EMPTY_TILE_PACK) and n not in items.TRAP_KEYS)


class TestTrapsOff(bases.DorfromantikTestBase):
    options: dict[str, object] = {}

    def test_default_has_no_traps(self) -> None:
        self.assertEqual(0, self.world.options.trap_percentage.value)
        self.assertEqual([], traps_in(pool(self)))

    def test_trap_items_are_traps(self) -> None:
        for name in items.TRAP_KEYS:
            self.assertEqual(ItemClassification.trap, items.classification_for(name))

    def test_trap_ids_are_distinct(self) -> None:
        ids = [items.ITEM_NAME_TO_ID[n] for n in items.TRAP_KEYS]
        self.assertEqual(3, len(set(ids)))
        self.assertEqual(3, len({i for i in ids if i not in
                                 {v for k, v in items.ITEM_NAME_TO_ID.items()
                                  if k not in items.TRAP_KEYS}}))


class TestTrapsOn(bases.DorfromantikTestBase):
    options = {"trap_percentage": 50}

    def test_traps_replace_only_filler(self) -> None:
        names = pool(self)
        traps = traps_in(names)
        self.assertGreater(len(traps), 0)
        # Everything that is not filler is exactly what a trap-free seed holds. Same seed,
        # or the starting terrains (and so the terrain packs) are drawn differently.
        seed = self.multiworld.seed
        self.options = {}
        self.world_setup(seed)
        plain = pool(self)
        self.assertEqual([], traps_in(plain))
        self.assertEqual(len(plain), len(names))
        self.assertEqual(without_filler(plain), without_filler(names))
        packs_plain = plain.count(items.SPARE_TILE) + plain.count(items.EMPTY_TILE_PACK)
        packs_trap = names.count(items.SPARE_TILE) + names.count(items.EMPTY_TILE_PACK)
        self.assertEqual(packs_plain, packs_trap + len(traps))

    def test_share_is_about_half_the_filler(self) -> None:
        names = pool(self)
        filler = len(traps_in(names)) + names.count(items.SPARE_TILE) + names.count(items.EMPTY_TILE_PACK)
        self.assertEqual(int(filler * 0.5 + 0.5), len(traps_in(names)))

    def test_logic_ignores_traps(self) -> None:
        state = self.multiworld.state.copy()
        for item in self.multiworld.itempool:
            if item.player == self.player and item.advancement:
                state.collect(item, True)
        for location in self.multiworld.get_locations(self.player):
            self.assertTrue(location.can_reach(state), location.name)

    def test_slot_data_names_the_traps(self) -> None:
        data = self.world.fill_slot_data()
        self.assertEqual(items.TRAP_KEYS, data["trap_items"])
        self.assertEqual(3, data["tile_drain_size"])


class TestTrapWeights(bases.DorfromantikTestBase):
    options = {
        "trap_percentage": 100, "tile_drain_weight": 0, "terrain_lock_weight": 0,
        "flag_fog_weight": 10, "tile_drain_size": 5,
    }

    def test_only_weighted_traps_appear(self) -> None:
        traps = traps_in(pool(self))
        self.assertGreater(len(traps), 0)
        self.assertEqual({items.FLAG_FOG}, set(traps))
        self.assertEqual(0, pool(self).count(items.SPARE_TILE) + pool(self).count(items.EMPTY_TILE_PACK))

    def test_drain_size_goes_to_slot_data(self) -> None:
        self.assertEqual(5, self.world.fill_slot_data()["tile_drain_size"])


class TestAllWeightsZero(bases.DorfromantikTestBase):
    options = {
        "trap_percentage": 100, "tile_drain_weight": 0, "terrain_lock_weight": 0,
        "flag_fog_weight": 0,
    }

    def test_no_weight_means_no_traps(self) -> None:
        self.assertEqual([], traps_in(pool(self)))


class TestMatrix(bases.DorfromantikTestBase):
    """Every goal and skill still generates and is beatable with traps on, at the same size."""

    options: dict[str, object] = {}
    run_default_tests = False

    def test_matrix(self) -> None:
        for goal, skill, share in itertools.product(
                ("score", "flags"), ("easy", "medium", "hard", "pro"), (0, 30, 100)):
            with self.subTest(goal=goal, skill=skill, share=share):
                self.options = {"goal": goal, "skill": skill, "trap_percentage": share}
                self.world_setup()
                names = pool(self)
                self.assertTrue(
                    self.multiworld.can_beat_game(self.multiworld.get_all_state(False)))
                self.assertEqual(
                    len(names), len(self.multiworld.get_unfilled_locations(self.player)))
                if share == 0:
                    self.assertEqual([], traps_in(names))
                else:
                    self.options = {"goal": goal, "skill": skill}
                    self.world_setup()
                    self.assertEqual(len(names), len(pool(self)))
