"""
No goal the options allow may be reachable with the starting tiles alone, and the filler
may not hand out more tiles than the goal itself needs.

Score Goal starts at 2000 and Flag Goal at 10. Older YAMLs with lower values still
generate, raised to the minimum with a warning. Spare Tiles are capped at a tenth of the
goal's tile budget; the rest of the filler is Empty Tile Packs.
"""

import json
import logging

from .. import data, items
from ..options import FlagGoal, ScoreGoal
from . import bases
from .test_spare_tile import pool
from .test_tracker_rebuild import rebuild

# Above anything a starting deck can average. Measured Archipelago play averages about
# 26 points per tile, and even unconstrained free play measured 39-42.
GENEROUS_POINTS_PER_TILE = 42


class TestOlderYamlsAreRaised(bases.DorfromantikTestBase):
    options: dict[str, object] = {}

    def test_minimums(self) -> None:
        self.assertEqual(2000, ScoreGoal.range_start)
        self.assertEqual(10, FlagGoal.range_start)
        self.assertEqual(5000, ScoreGoal.default)
        self.assertEqual(15, FlagGoal.default)

    def test_low_values_are_raised_with_a_warning(self) -> None:
        for option, low, minimum in ((ScoreGoal, 500, 2000), (ScoreGoal, "1500", 2000),
                                     (FlagGoal, 5, 10), (FlagGoal, "8", 10)):
            with self.subTest(option=option.__name__, value=low):
                with self.assertLogs(level=logging.WARNING) as logs:
                    self.assertEqual(minimum, option.from_any(low).value)
                self.assertIn("below the minimum", "\n".join(logs.output))

    def test_values_in_range_are_untouched(self) -> None:
        self.assertEqual(2000, ScoreGoal.from_any(2000).value)
        self.assertEqual(7500, ScoreGoal.from_any(7500).value)
        self.assertEqual(10, FlagGoal.from_any("low").value)
        self.assertEqual(60, FlagGoal.from_any("high").value)

    def test_a_low_yaml_generates_the_minimum_seed(self) -> None:
        for goal, option, low, minimum in (("score", "score_goal", 500, 2000),
                                           ("flags", "flag_goal", 5, 10)):
            with self.subTest(goal=goal):
                self.options = {"goal": goal, option: low}
                self.world_setup()
                self.assertEqual(minimum, getattr(self.world.options, option).value)
                self.assertEqual(minimum, self.world.fill_slot_data()[option])


class TestStartingTilesCannotFinish(bases.DorfromantikTestBase):
    """If the starting tiles alone can beat a goal, the goal is too easy."""

    options: dict[str, object] = {}

    def starting_tiles(self) -> tuple[int, int]:
        size = self.world.pool_plan.tiles_per_pack
        kit = [item.name for item in self.multiworld.precollected_items[self.player]]
        terrain = sum(1 for name in kit if name in items.ITEM_NAME_TO_TERRAIN)
        quest = kit.count(items.QUEST_TILE)
        return terrain * size + quest, quest

    def test_every_pack_size_and_skill(self) -> None:
        for size in range(1, 21):
            for skill in data.SKILL_LEVELS:
                for goal in ("score", "flags"):
                    with self.subTest(tiles_per_pack=size, skill=skill, goal=goal):
                        self.options = {"goal": goal, "skill": skill, "tiles_per_pack": size,
                                        "score_goal": ScoreGoal.range_start,
                                        "flag_goal": FlagGoal.range_start}
                        self.world_setup()
                        tiles, quest = self.starting_tiles()
                        if goal == "score":
                            # with room to spare: even 42 points a tile stays well short
                            self.assertLess(tiles * GENEROUS_POINTS_PER_TILE * 1.5,
                                            ScoreGoal.range_start)
                        else:
                            # a run closes at most one flag per flag tile it holds
                            self.assertLess(quest * 2, FlagGoal.range_start)


class TestSpareTileCap(bases.DorfromantikTestBase):
    options: dict[str, object] = {}

    def test_spare_tiles_are_a_tenth_of_the_budget_at_most(self) -> None:
        for extra in ({"goal": "score", "score_goal": 2000}, {"goal": "score", "score_goal": 5000},
                      {"goal": "score", "score_goal": 20000}, {"goal": "flags", "flag_goal": 10},
                      {"goal": "flags", "flag_goal": 15}, {"goal": "flags", "flag_goal": 60}):
            for size in (1, 3, 20):
                with self.subTest(tiles_per_pack=size, **extra):
                    self.options = {"tiles_per_pack": size, **extra}
                    self.world_setup()
                    names = pool(self)
                    spare = names.count(items.SPARE_TILE)
                    empty = names.count(items.EMPTY_TILE_PACK)
                    self.assertLessEqual(spare, self.world.pool_plan.tiles // 10)
                    self.assertLessEqual(spare, empty + 1)
                    state = self.multiworld.get_all_state(False)
                    self.assertTrue(self.multiworld.completion_condition[self.player](state))

    def test_the_filler_count_is_unchanged(self) -> None:
        # The cap only turns Spare Tiles into Empty Tile Packs: one item per location still.
        self.options = {"goal": "score", "score_goal": 2000, "tiles_per_pack": 3}
        self.world_setup()
        unfilled = [loc for loc in self.multiworld.get_locations(self.player)
                    if loc.address is not None]
        self.assertEqual(len(unfilled), len(pool(self)))

    def test_traps_still_take_their_share(self) -> None:
        self.options = {"goal": "score", "score_goal": 2000, "trap_percentage": 50}
        self.world_setup()
        names = pool(self)
        filler = sum(names.count(n) for n in (items.SPARE_TILE, items.EMPTY_TILE_PACK, *items.TRAP_KEYS))
        traps = sum(names.count(n) for n in items.TRAP_KEYS)
        self.assertAlmostEqual(traps, filler / 2, delta=1)
        self.assertLessEqual(names.count(items.SPARE_TILE), self.world.pool_plan.tiles // 10)


class TestTrackerKeepsAnOlderGoal(bases.DorfromantikTestBase):
    """
    A seed made before the minimums were raised records its real goal in slot data. The
    rebuild uses that value, not the raised one, or the tracker would show another world.
    """

    auto_construct = False

    def made_with_old_minimums(self, options: dict[str, object]):
        old = ScoreGoal.range_start, FlagGoal.range_start
        ScoreGoal.range_start, FlagGoal.range_start = 500, 5
        try:
            self.options = options
            self.world_setup()
        finally:
            ScoreGoal.range_start, FlagGoal.range_start = old
        return self.world

    def check(self, options: dict[str, object], option: str, value: int) -> None:
        original = self.made_with_old_minimums(options)
        self.assertEqual(value, getattr(original.options, option).value)
        slot_data = json.loads(json.dumps(original.fill_slot_data()))
        self.assertEqual(value, slot_data["tracker_options"][option])

        with self.assertNoLogs(level=logging.WARNING):
            rebuilt = rebuild(slot_data)
        self.assertEqual(value, getattr(rebuilt.options, option).value)
        self.assertEqual(original.pool_plan, rebuilt.pool_plan)
        self.assertEqual(
            sorted(loc.name for loc in original.multiworld.get_locations(original.player)),
            sorted(loc.name for loc in rebuilt.multiworld.get_locations(rebuilt.player)))
        state = rebuilt.multiworld.get_all_state(False)
        self.assertTrue(rebuilt.multiworld.completion_condition[rebuilt.player](state))

    def test_score_goal_500(self) -> None:
        self.check({"goal": "score", "score_goal": 500}, "score_goal", 500)

    def test_flag_goal_5(self) -> None:
        self.check({"goal": "flags", "flag_goal": 5}, "flag_goal", 5)
