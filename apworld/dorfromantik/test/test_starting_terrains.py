"""
Choosing the starting terrains: chosen ones first, random fill up to the count, excluded
ones skipped, and no combination can make a seed unbeatable.
"""

import itertools

from Options import OptionError

from . import bases
from .. import data, items


def precollected_terrains(test: bases.DorfromantikTestBase) -> set[str]:
    return {
        items.ITEM_NAME_TO_TERRAIN[item.name]
        for item in test.multiworld.precollected_items[test.player]
        if item.name in items.ITEM_NAME_TO_TERRAIN
    }


class TestChosenStart(bases.DorfromantikTestBase):
    options = {"starting_terrain_choice": ["Forest"], "starting_terrains": 1}

    def test_chosen_is_precollected(self) -> None:
        self.assertEqual({"Forest"}, precollected_terrains(self))
        self.assertEqual(["Forest"], self.world.starting_terrains)

    def test_goal_reachable(self) -> None:
        state = self.multiworld.get_all_state(False)
        self.assertTrue(self.multiworld.completion_condition[self.player](state))


class TestCountFills(bases.DorfromantikTestBase):
    options = {"starting_terrain_choice": ["Water"], "starting_terrains": 3,
               "excluded_starting_terrains": ["Village"]}

    def test_fill_up_to_count_and_skips_excluded(self) -> None:
        terrains = self.world.starting_terrains
        self.assertEqual(3, len(set(terrains)))
        self.assertIn("Water", terrains)
        self.assertNotIn("Village", terrains)


class TestChosenOverCountRaisesCount(bases.DorfromantikTestBase):
    options = {"starting_terrain_choice": ["Forest", "Water", "Village"], "starting_terrains": 1}

    def test_all_chosen_kept(self) -> None:
        self.assertEqual({"Forest", "Water", "Village"}, set(self.world.starting_terrains))


class TestExcludeLeavesFewer(bases.DorfromantikTestBase):
    options = {"excluded_starting_terrains": ["Forest", "Field", "Village", "Water"],
               "starting_terrains": 4}

    def test_only_remaining_used(self) -> None:
        self.assertEqual(["TrainTracks"], self.world.starting_terrains)


class TestConflicts(bases.DorfromantikTestBase):
    auto_construct = False

    def test_chosen_and_excluded_errors(self) -> None:
        self.options = {"starting_terrain_choice": ["Forest"],
                        "excluded_starting_terrains": ["Forest"]}
        with self.assertRaises(OptionError):
            self.world_setup()

    def test_everything_excluded_errors(self) -> None:
        self.options = {"excluded_starting_terrains": sorted(data.TERRAIN_DISPLAY.values())}
        with self.assertRaises(OptionError):
            self.world_setup()


class TestEveryGoalSkillStart(bases.DorfromantikTestBase):
    auto_construct = False

    def test_beatable_everywhere(self) -> None:
        for goal, skill, terrain in itertools.product(
                ("score", "flags"), ("easy", "medium", "hard", "pro"),
                data.TERRAIN_DISPLAY.values()):
            with self.subTest(goal=goal, skill=skill, terrain=terrain):
                self.options = {"goal": goal, "skill": skill,
                                "starting_terrain_choice": [terrain]}
                self.world_setup()
                state = self.multiworld.get_all_state(False)
                self.assertTrue(self.multiworld.completion_condition[self.player](state))
                self.assertEqual(1, len(precollected_terrains(self)))
