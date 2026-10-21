"""
Leftover locations are filled with one-tile Spare Tiles, not Tile Packs, so the filler
cannot quietly pay for the goal a second time.
"""

import itertools

from BaseClasses import ItemClassification

from . import bases
from .. import data, items


def pool(test: bases.DorfromantikTestBase) -> list[str]:
    return [i.name for i in test.multiworld.itempool if i.player == test.player]


def total_tiles(test: bases.DorfromantikTestBase) -> int:
    """Everything the mod would deal: terrain packs, Tile Packs, Spare Tiles, Quest Tiles."""
    size = test.world.pool_plan.tiles_per_pack
    names = pool(test)
    precollected = [i.name for i in test.multiworld.precollected_items[test.player]]
    everything = names + precollected
    terrain = sum(1 for n in everything if n in items.ITEM_NAME_TO_TERRAIN)
    return (
        terrain * size
        + everything.count(items.TILE_PACK) * size
        + everything.count(items.SPARE_TILE) * items.SPARE_TILE_SIZE
        + everything.count(items.QUEST_TILE)
    )


class TestSpareTileItem(bases.DorfromantikTestBase):
    options: dict[str, object] = {}

    def test_new_id_and_old_ids_unchanged(self) -> None:
        self.assertEqual(202, items.ITEM_NAME_TO_ID[items.SPARE_TILE])
        self.assertEqual(201, items.ITEM_NAME_TO_ID[items.TILE_PACK])
        self.assertEqual(200, items.ITEM_NAME_TO_ID[items.QUEST_TILE])

    def test_classification_is_filler(self) -> None:
        self.assertEqual(ItemClassification.filler, items.classification_for(items.SPARE_TILE))
        self.assertEqual(items.SPARE_TILE, self.world.get_filler_item_name())

    def test_no_tile_packs_in_the_pool(self) -> None:
        self.assertEqual(0, pool(self).count(items.TILE_PACK))
        self.assertGreater(pool(self).count(items.SPARE_TILE), 0)

    def test_slot_data_names_it(self) -> None:
        slot = self.world.fill_slot_data()
        self.assertEqual(items.SPARE_TILE, slot["spare_tile_item"])
        self.assertEqual(1, slot["spare_tile_size"])


class TestTenThousandMedium(bases.DorfromantikTestBase):
    options = {"goal": "score", "score_goal": 10000, "skill": "medium", "tiles_per_pack": 3}

    def test_total_tiles_near_534(self) -> None:
        total = total_tiles(self)
        self.assertGreaterEqual(total, 500)
        self.assertLessEqual(total, 570)

    def test_filler_is_one_tile_each(self) -> None:
        spare = pool(self).count(items.SPARE_TILE)
        self.assertLess(spare, 150)


class TestEveryGoalAndSkill(bases.DorfromantikTestBase):
    options: dict[str, object] = {}

    def test_all_combinations_generate_and_are_beatable(self) -> None:
        goals = [("score", {"score_goal": 5000}), ("score", {"score_goal": 10000}),
                 ("flags", {"flag_goal": 50})]
        for (goal, extra), skill in itertools.product(goals, data.SKILL_LEVELS):
            with self.subTest(goal=goal, extra=extra, skill=skill):
                self.options = {"goal": goal, "skill": skill, **extra}
                self.world_setup()
                state = self.multiworld.get_all_state(False)
                self.assertTrue(self.multiworld.completion_condition[self.player](state))
