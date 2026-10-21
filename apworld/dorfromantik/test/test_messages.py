"""
The error messages that tell a player which option to change.

These messages used to name options that have been removed ("Score Checks", "Flag Checks",
"Terrain Flag Checks"), which sent players looking for a setting that does not exist. Each
test below drives the code that raises a message with a stand-in world, so it runs offline:
no multiworld, no server, and no game.
"""

import random
import unittest
from types import SimpleNamespace
from unittest import mock

from .. import items
from .. import options as dorfromantik_options

REMOVED_NAMES = (
    "Score Checks",
    "Flag Checks",
    "Terrain Flag Checks",
    "per-run flag checks",
    "Reduce Score",
)


def _option(value: object) -> SimpleNamespace:
    return SimpleNamespace(value=value)


def _pool_world() -> SimpleNamespace:
    """Only what plan_pool reads before it raises."""
    return SimpleNamespace(options=SimpleNamespace(tiles_per_pack=_option(3)))


def _pool_world_for_create_items(unfilled: int) -> SimpleNamespace:
    """Everything create_all_items reads before the surplus check."""
    return SimpleNamespace(
        random=random.Random(0),
        player=1,
        options=SimpleNamespace(
            starting_terrains=_option(1),
            starting_terrain_choice=_option(set()),
            excluded_starting_terrains=_option(set()),
            include_reward_unlocks=_option(dorfromantik_options.IncludeRewardUnlocks.option_none),
        ),
        pool_plan=items.PoolPlan(tiles=30, quest_tiles=4, tiles_per_pack=3),
        multiworld=SimpleNamespace(
            itempool=[],
            get_unfilled_locations=lambda player: [object()] * unfilled,
        ),
        push_precollected=lambda item: None,
        create_item=lambda name: SimpleNamespace(name=name),
        create_filler=lambda: SimpleNamespace(name="filler"),
    )


class TestPoolMessages(unittest.TestCase):
    def assertNamesRealOptionsOnly(self, message: str) -> None:
        for removed in REMOVED_NAMES:
            self.assertNotIn(removed, message)

    def test_too_many_quest_tiles_names_real_options(self) -> None:
        with mock.patch.object(items, "_total_location_count", return_value=5), \
                mock.patch.object(items, "_required_quest_tiles", return_value=9):
            with self.assertRaises(ValueError) as caught:
                items.plan_pool(_pool_world())

        message = str(caught.exception)
        self.assertNamesRealOptionsOnly(message)
        self.assertIn(dorfromantik_options.FlagGoal.display_name, message)
        self.assertIn(dorfromantik_options.ScoreGoal.display_name, message)
        self.assertIn(dorfromantik_options.Skill.display_name, message)

    def test_surplus_items_names_real_options(self) -> None:
        world = _pool_world_for_create_items(unfilled=1)
        # The quest tile floor equals the tiles already planned, so trimming cannot help
        # and the surplus check is the one that fires.
        with mock.patch.object(items, "_required_quest_tiles", return_value=4):
            with self.assertRaises(ValueError) as caught:
                items.create_all_items(world)

        message = str(caught.exception)
        self.assertNamesRealOptionsOnly(message)
        self.assertIn(dorfromantik_options.FlagGoal.display_name, message)
        self.assertIn(dorfromantik_options.ScoreGoal.display_name, message)
        self.assertIn(dorfromantik_options.Skill.display_name, message)
        self.assertIn(dorfromantik_options.TilesPerPack.display_name, message)

