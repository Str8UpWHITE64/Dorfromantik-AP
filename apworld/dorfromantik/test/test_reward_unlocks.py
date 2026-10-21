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
        self.assertEqual(ItemClassification.filler, items.classification_for(items.SPARE_TILE))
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


TILES = {r.name for r in data.REWARD_UNLOCKS if r.unlock_type == "Tile"}
BIOMES = {r.name for r in data.REWARD_UNLOCKS if r.unlock_type == "Biome"}
EXPECTED = {
    "none": set(), "all": TILES | BIOMES, "tiles": TILES, "biomes": BIOMES,
    # Old YAMLs used a toggle.
    True: TILES | BIOMES, False: set(),
}


def reward_names(test: bases.DorfromantikTestBase) -> set[str]:
    return {i.name for i in test.multiworld.itempool
            if i.player == test.player and i.name in data.REWARD_BY_NAME}


class TestRewardsOff(bases.DorfromantikTestBase):
    options = {"include_reward_unlocks": False}

    def test_no_rewards(self) -> None:
        self.assertEqual(set(), reward_names(self))


class TestRewardsNone(bases.DorfromantikTestBase):
    options = {"include_reward_unlocks": "none"}

    def test_no_rewards(self) -> None:
        self.assertEqual(set(), reward_names(self))


class TestRewardsTilesOnly(bases.DorfromantikTestBase):
    options = {"include_reward_unlocks": "tiles"}

    def test_only_tiles(self) -> None:
        self.assertEqual(TILES, reward_names(self))
        self.assertEqual(16, len(TILES))


class TestRewardsBiomesOnly(bases.DorfromantikTestBase):
    options = {"include_reward_unlocks": "biomes"}

    def test_only_biomes(self) -> None:
        self.assertEqual(BIOMES, reward_names(self))
        self.assertEqual(6, len(BIOMES))


class TestRewardsLegacyTrue(bases.DorfromantikTestBase):
    options = {"include_reward_unlocks": True}

    def test_true_means_all(self) -> None:
        self.assertEqual(TILES | BIOMES, reward_names(self))


class TestMatrix(bases.DorfromantikTestBase):
    """Every goal, skill and reward setting generates and is beatable."""

    options: dict[str, object] = {}
    run_default_tests = False

    def test_matrix(self) -> None:
        for goal, skill, rewards in itertools.product(
                ("score", "flags"), ("easy", "medium", "hard", "pro"), EXPECTED):
            with self.subTest(goal=goal, skill=skill, rewards=rewards):
                self.options = {
                    "goal": goal, "skill": skill, "include_reward_unlocks": rewards}
                self.world_setup()
                self.assertBeatable(rewards)

    def assertBeatable(self, rewards: object) -> None:
        self.assertTrue(self.multiworld.can_beat_game(self.multiworld.get_all_state(False)))
        self.assertEqual(
            EXPECTED[rewards], reward_names(self) | set(self.world.dropped_rewards))
        names = [i.name for i in self.multiworld.itempool if i.player == self.player]
        self.assertEqual(len(names), len(self.multiworld.get_unfilled_locations(self.player)))
