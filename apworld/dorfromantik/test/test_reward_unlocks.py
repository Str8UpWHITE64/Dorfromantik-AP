"""
Reward unlocks are useful items: kept in the pool where there is room, trimmed only after
surplus Quest Tiles, and never required by logic.
"""

import itertools

from BaseClasses import ItemClassification

from . import bases
from .. import data, items


class TestClassification(bases.DorfromantikTestBase):
    options: dict[str, object] = {}

    def test_all_rewards_are_useful(self) -> None:
        for reward in data.REWARD_UNLOCKS:
            self.assertEqual(
                ItemClassification.useful, items.classification_for(reward.name), reward.name)

    def test_tile_pack_stays_useful_and_terrain_progression(self) -> None:
        self.assertEqual(ItemClassification.useful, items.classification_for(items.TILE_PACK))
        for name in items.ITEM_NAME_TO_TERRAIN:
            self.assertEqual(ItemClassification.progression, items.classification_for(name))

    def test_all_rewards_in_default_pool(self) -> None:
        names = {item.name for item in self.multiworld.itempool if item.player == self.player}
        for reward in data.REWARD_UNLOCKS:
            self.assertIn(reward.name, names)
        self.assertEqual([], self.world.dropped_rewards)

    def test_rewards_are_not_needed_for_logic(self) -> None:
        """Every location is reachable with only progression items."""
        state = self.multiworld.state.copy()
        for item in self.multiworld.itempool:
            if item.player == self.player and item.advancement:
                state.collect(item, True)
        for location in self.multiworld.get_locations(self.player):
            self.assertTrue(location.can_reach(state), location.name)


class TestRewardsOff(bases.DorfromantikTestBase):
    options = {"include_reward_unlocks": False}

    def test_no_rewards(self) -> None:
        names = {item.name for item in self.multiworld.itempool if item.player == self.player}
        self.assertFalse(names & set(data.REWARD_BY_NAME))


class TestMatrix(bases.DorfromantikTestBase):
    """Every goal and skill combination generates and is beatable."""

    options: dict[str, object] = {}
    run_default_tests = False

    def test_goal_skill_matrix(self) -> None:
        for goal, skill in itertools.product(("score", "flags"), ("easy", "medium", "hard", "pro")):
            for rewards in (True, False):
                with self.subTest(goal=goal, skill=skill, rewards=rewards):
                    self.options = {
                        "goal": goal, "skill": skill, "include_reward_unlocks": rewards}
                    self.world_setup()
                    self.assertBeatable(rewards)

    def assertBeatable(self, rewards: bool) -> None:
        self.assertTrue(self.multiworld.can_beat_game(self.multiworld.get_all_state(False)))
        names = [i.name for i in self.multiworld.itempool if i.player == self.player]
        count = sum(1 for n in names if n in data.REWARD_BY_NAME)
        self.assertEqual(len(data.REWARD_UNLOCKS) if rewards else 0,
                         count + len(self.world.dropped_rewards))
        self.assertEqual(len(names), len(self.multiworld.get_unfilled_locations(self.player)))
