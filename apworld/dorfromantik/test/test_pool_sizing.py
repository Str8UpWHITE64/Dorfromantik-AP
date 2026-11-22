"""
The item pool has to be sized against the locations, not just against the options.

Score requirements are measured in tiles, tiles arrive as items, and items need
locations to live in. Getting that balance wrong produced a hard fill failure during
development, so these tests pin the behaviour down at the extremes.
"""

from . import bases
from .. import data, items, locations


class TestDefaults(bases.DorfromantikTestBase):
    options: dict[str, object] = {}

    def test_starting_kit_is_playable(self) -> None:
        """
        Sphere 0 must contain something. A run needs a deck of at least MIN_VIABLE_DECK
        tiles *and* at least one flag before any check can be made, and logic only
        counts terrain packs - so the starting kit has to supply both.
        """
        state = self.multiworld.state
        reachable = [
            location
            for location in self.multiworld.get_locations(self.player)
            if location.can_reach(state)
        ]
        self.assertTrue(reachable, "No location is reachable from the starting inventory")

    def test_every_location_is_reachable_with_everything(self) -> None:
        state = self.multiworld.get_all_state(False)
        unreachable = [
            location.name
            for location in self.multiworld.get_locations(self.player)
            if not location.can_reach(state)
        ]
        self.assertEqual([], unreachable)


class TestHighScoreGoal(bases.DorfromantikTestBase):
    """A score target far above what small packs could supply."""

    options = {
        "goal": "score",
        "score_goal": 20000,
        "tiles_per_pack": 3,
    }

    def test_packs_were_enlarged_to_fit(self) -> None:
        """
        tiles_per_pack is a minimum, not a fixed value: rather than emitting more pack
        items than there are locations, the packs are made bigger.
        """
        self.assertGreater(
            self.world.pool_plan.tiles_per_pack, self.world.options.tiles_per_pack.value)

    def test_pool_is_sized_for_the_goal(self) -> None:
        """
        The tile budget must actually support the score target at the seed's own skill
        rate - otherwise the goal is unreachable no matter how well you play.
        """
        plan = self.world.pool_plan
        self.assertGreaterEqual(
            plan.tiles,
            data.tiles_needed_for_score(self.world.options.score_goal.value, self.world.skill),
        )

    def test_quest_tiles_never_crowd_out_packs(self) -> None:
        """
        Quest tiles are topped up for flag density, but that is a nicety - the packs are
        what make the goal reachable, so density must never consume the location budget
        they need.
        """
        plan = self.world.pool_plan
        location_count = len(self.multiworld.get_locations(self.player)) - 1  # minus the Goal event
        self.assertLess(plan.quest_tiles, location_count)

    def test_goal_is_reachable(self) -> None:
        state = self.multiworld.get_all_state(False)
        self.assertTrue(self.multiworld.completion_condition[self.player](state))


class TestGoalUsesMostOfThePool(bases.DorfromantikTestBase):
    """
    Finishing must take most of what you were given.

    Both the pool and the check counts used to be set directly, which put them in
    competition with the goal - whichever number was larger silently won. A big pool or a
    long check list beside a modest goal produced seeds finishable at under a third of the
    items collected, which is a dead multiworld slot. Everything is derived from the goal
    now, and this pins that down at the short end where the mismatch was worst.
    """

    options = {
        "goal": "score",
        "score_goal": 2000,
        "skill": "easy",
        "tiles_per_pack": 5,
    }

    def test_goal_needs_most_of_the_tile_budget(self) -> None:
        needed = data.tiles_needed_for_score(self.world.score_goal, self.world.skill)
        pool = (self.world.total_terrain_packs * self.world.pool_plan.tiles_per_pack
                + self.world.pool_plan.quest_tiles)

        self.assertGreaterEqual(
            needed / pool, 0.8,
            f"goal needs {needed} of {pool} tiles - finishable far too early",
        )

    def test_the_goal_is_exactly_what_was_asked_for(self) -> None:
        """The goal is the player's decision. Nothing may adjust it in either direction."""
        self.assertEqual(2000, self.world.score_goal)

    def test_no_score_check_sits_above_the_goal(self) -> None:
        """A milestone past the goal would need a deck the goal never pays for."""
        for threshold in locations.selected_score_thresholds(self.world):
            self.assertLessEqual(threshold, self.world.score_goal)


class TestMinimalPool(bases.DorfromantikTestBase):
    """The smallest seed the options allow."""

    options = {
        "goal": "flags",
        "flag_goal": 10,
        "tiles_per_pack": 3,
        "include_reward_unlocks": False,
    }

    def test_goal_is_reachable(self) -> None:
        state = self.multiworld.get_all_state(False)
        self.assertTrue(self.multiworld.completion_condition[self.player](state))


class TestProSkill(bases.DorfromantikTestBase):
    """The tightest tile budget the skill option allows, at the default goal."""

    options = {
        "goal": "score",
        "score_goal": 5000,
        "skill": "pro",
    }

    def test_pool_is_smaller_than_easy(self) -> None:
        self.assertLess(
            data.tiles_needed_for_score(5000, "pro"),
            data.tiles_needed_for_score(5000, "easy"),
        )

    def test_goal_is_reachable(self) -> None:
        state = self.multiworld.get_all_state(False)
        self.assertTrue(self.multiworld.completion_condition[self.player](state))


class TestTerrainGating(bases.DorfromantikTestBase):
    options = {
        "starting_terrains": 1,
    }

    def test_terrain_flags_require_their_terrain(self) -> None:
        """
        A flag of a terrain the player does not own cannot spawn at all - the mod
        restricts the quest pool to owned terrain - so the location must depend on it.

        Terrains granted in the starting kit are skipped: their flags are reachable
        immediately by design, so there is no dependency to assert.

        Names come from the world's own helper rather than being written out here, so a
        rename cannot silently turn this into a test of a location that does not exist.
        """
        precollected = {item.name for item in self.multiworld.precollected_items[self.player]}

        for terrain in data.TERRAINS:
            terrain_item = items.TERRAIN_ITEM_NAMES[terrain]
            if terrain_item in precollected:
                continue

            self.assertAccessDependency(
                [locations.terrain_flag_location_name(terrain, 1)],
                [[terrain_item]],
                only_check_listed=True,
            )

    def test_flag_locations_are_grammatical(self) -> None:
        """A count of one reads "Flag"; anything else reads "Flags"."""
        self.assertEqual("Complete 1 Flag", locations.flag_location_name(1))
        self.assertEqual("Complete 2 Flags", locations.flag_location_name(2))
        self.assertEqual("Complete 1 Field Flag", locations.terrain_flag_location_name("Agriculture", 1))
        self.assertEqual("Complete 3 Field Flags", locations.terrain_flag_location_name("Agriculture", 3))

    def test_skill_levels_land_on_their_advertised_tile_counts(self) -> None:
        """
        The option descriptions promise exact tile counts at 5000 points, and players pick
        a level by those numbers. Float division would return 181 for "medium" here, which
        is why the scaling is integer arithmetic.
        """
        self.assertEqual(200, data.tiles_needed_for_score(5000, "easy"))
        self.assertEqual(180, data.tiles_needed_for_score(5000, "medium"))
        self.assertEqual(165, data.tiles_needed_for_score(5000, "hard"))
        self.assertEqual(150, data.tiles_needed_for_score(5000, "pro"))

    def test_higher_skill_never_asks_for_more_tiles(self) -> None:
        """
        The whole point of the setting is that raising it shortens the deck. Checked across
        a spread of scores, since the scaling is a ceiling and could round the wrong way.
        """
        for score in (500, 1234, 2500, 5000, 7500, 12345, 20000):
            budgets = [data.tiles_needed_for_score(score, s) for s in data.SKILL_LEVELS]
            self.assertEqual(
                budgets, sorted(budgets, reverse=True),
                f"score {score} gave non-decreasing tile budgets across skill levels: {budgets}",
            )

    def test_per_run_flag_checks_start_above_one(self) -> None:
        """
        "Complete 1 Flag in one run" would be earned by the same moment as
        "Complete 1 Flag", so it is not generated.
        """
        counts = locations.selected_run_flag_counts(self.world)
        self.assertNotIn(1, counts)
        if counts:
            self.assertEqual(2, min(counts))
