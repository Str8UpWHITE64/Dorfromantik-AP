import json
import pkgutil
from collections.abc import Mapping
from typing import Any, TextIO

from Options import PerGameCommonOptions
from worlds.AutoWorld import World

from . import data, items, locations, regions, rules, web_world
from . import options as dorfromantik_options


# Slot data keys read back by interpret_slot_data. Every option that shapes the world is
# listed, so a rebuild never depends on the defaults.
SLOT_OPTIONS = "tracker_options"
SLOT_DROPPED_REWARDS = "tracker_dropped_rewards"
TRACKER_OPTIONS = tuple(
    name for name in dorfromantik_options.DorfromantikOptions.__dataclass_fields__
    if name not in PerGameCommonOptions.__dataclass_fields__
)


def apworld_version() -> str:
    """
    This apworld's version as "major.minor.patch", from archipelago.json - the one place
    it is written. The loader fills World.world_version from the same file, but only when
    it loads the manifest, so read the file itself and the answer never depends on that.
    """
    try:
        raw = pkgutil.get_data(__name__.rpartition(".")[0] or __name__, "archipelago.json")
        return str(json.loads(raw.decode("utf-8-sig")).get("world_version", "")) or ""
    except Exception:
        return ""


class DorfromantikWorld(World):
    """
    Dorfromantik is a peaceful tile-laying game about building a landscape from a
    limited stack of hexagonal tiles. This randomizer turns that stack into your
    inventory: the vanilla ways of earning tiles mid-run are disabled, so a run lasts
    exactly as many placements as Archipelago has given you, and the terrain you are
    allowed to build with - and therefore the flags you can be offered - is unlocked
    piece by piece.
    """

    game = "Dorfromantik"
    web = web_world.DorfromantikWebWorld()

    options_dataclass = dorfromantik_options.DorfromantikOptions
    options: dorfromantik_options.DorfromantikOptions

    item_name_to_id = items.ITEM_NAME_TO_ID
    location_name_to_id = locations.LOCATION_NAME_TO_ID

    origin_region_name = locations.REGION_NAME

    # Universal Tracker can rebuild this world from slot data alone, with no player YAML.
    ut_can_gen_without_yaml = True

    def __init__(self, *args: Any, **kwargs: Any) -> None:
        super().__init__(*args, **kwargs)
        # Chosen in create_items and reported to the client via slot_data.
        self.starting_terrains: list[str] = []
        # Both derived from the goal in generate_early.
        self.check_plan: locations.CheckPlan = None
        self.pool_plan: items.PoolPlan = None
        # Total terrain packs, including the precollected starting kit. Set in create_items.
        self.total_terrain_packs: int = 0
        # Reward unlocks left out because the pool had no room (normally empty).
        self.dropped_rewards: list[str] = []
        # Set when this world is rebuilt from slot data (see interpret_slot_data) rather
        # than rolled: the values that were decided at random when the seed was made.
        self.restored: dict[str, Any] | None = None

    @property
    def skill(self) -> str:
        """
        The skill level as the key data.py indexes by ("easy", "medium", ...), rather than
        the option's integer. Everything that sizes a score target goes through here, so
        the option and the tuning table can never drift apart.
        """
        return self.options.skill.current_key

    @property
    def score_goal(self) -> int:
        """
        The score target. Exactly what the player asked for - never adjusted.

        An earlier version raised this to match the deck when the checks demanded a longer
        one. That was the wrong way round: the goal is the player's decision, so the checks
        answer to it instead. See locations.checks_supported_by_goal.
        """
        return self.options.score_goal.value

    @staticmethod
    def interpret_slot_data(slot_data: Mapping[str, Any]) -> dict[str, Any] | None:
        """
        What Universal Tracker needs to rebuild this world without the player's YAML:
        every option that shapes it, and the values that were rolled at random.

        Returns None for slot data from a seed made before those were recorded, which
        cannot be rebuilt exactly (the skill level, for one, was never sent).
        """
        if not isinstance(slot_data, Mapping):
            return None
        options = slot_data.get(SLOT_OPTIONS)
        starting = slot_data.get("starting_terrains")
        if not isinstance(options, Mapping) or not isinstance(starting, list) or not starting:
            return None
        return {
            "options": dict(options),
            "starting_terrains": list(starting),
            "dropped_rewards": list(slot_data.get(SLOT_DROPPED_REWARDS) or []),
        }

    def _restore_from_slot_data(self) -> None:
        passthrough = getattr(self.multiworld, "re_gen_passthrough", None)
        restored = passthrough.get(self.game) if isinstance(passthrough, Mapping) else None
        if not restored:
            return
        for name, value in restored["options"].items():
            option = getattr(self.options, name, None)
            if option is None:
                continue
            # A goal recorded below a minimum raised since the seed was made is kept as it
            # was, so the rebuilt world is the one the seed was made from.
            kind = type(option)
            if issubclass(kind, dorfromantik_options.RaisedMinimumRange) and isinstance(value, int):
                setattr(self.options, name, kind.exactly(value))
            else:
                setattr(self.options, name, kind.from_any(value))
        self.restored = restored

    def generate_early(self) -> None:
        self._restore_from_slot_data()
        # Checks first: the pool is sized against the locations, and the locations are
        # sized against the goal.
        self.check_plan = locations.checks_supported_by_goal(self)
        self.pool_plan = items.plan_pool(self)

    def create_regions(self) -> None:
        regions.create_and_connect_regions(self)
        locations.create_all_locations(self)

    def set_rules(self) -> None:
        rules.set_all_rules(self)

    def create_items(self) -> None:
        items.create_all_items(self)

    def create_item(self, name: str) -> items.DorfromantikItem:
        return items.create_item(self, name)

    def get_filler_item_name(self) -> str:
        return items.get_random_filler_item_name(self)

    def write_spoiler(self, spoiler_handle: TextIO) -> None:
        """
        Reports the tile budget and what it implies.

        In this randomizer the vanilla ways of earning tiles mid-run are disabled, so a
        run is exactly as long as the tiles you were granted - so a score goal is really a
        demand for a points-per-tile average, and the Skill option is what sets it. That
        rate is invisible from the options alone, so it is spelled out here alongside what
        real play actually achieves.
        """
        tiles = self.total_terrain_packs * self.pool_plan.tiles_per_pack
        quest_tiles = sum(
            1 for item in self.multiworld.itempool
            if item.player == self.player and item.name == items.QUEST_TILE
        ) + 1  # plus the precollected one

        spoiler_handle.write(f"\n\nDorfromantik ({self.player_name}):\n")
        spoiler_handle.write(
            f"  Tiles: {self.total_terrain_packs} packs x {self.pool_plan.tiles_per_pack} "
            f"= {tiles} total, plus the Quest Tiles below (they count toward the same budget)\n")
        spoiler_handle.write(
            f"  Skill: {self.skill} - assumes {data.points_per_tile(self.skill):.1f} points/tile "
            f"(measured play averages {data.TYPICAL_POINTS_PER_TILE})\n")
        spoiler_handle.write(f"  Quest tiles: {quest_tiles} (most flags obtainable in one run)\n")

        if self.dropped_rewards:
            spoiler_handle.write(
                f"  Reward unlocks dropped for lack of room: {', '.join(self.dropped_rewards)}\n")

        if self.options.goal == self.options.goal.option_score:
            goal = self.score_goal

            required = goal / tiles
            ratio = required / data.TYPICAL_POINTS_PER_TILE
            verdict = (
                "comfortable" if ratio <= 0.9
                else "achievable" if ratio <= 1.1
                else "demanding" if ratio <= 1.3
                else "very demanding"
            )
            spoiler_handle.write(
                f"  Score goal {goal}: needs {required:.1f} points/tile "
                f"across {tiles} tiles - {verdict}\n")
        else:
            goal = self.options.flag_goal.value
            required = data.quest_tiles_needed_for_run_flags(goal, self.skill)
            spoiler_handle.write(
                f"  Flag goal {goal} in one run: needs {required} of the {quest_tiles} "
                f"flag tiles in the pool, closing "
                f"{data.SKILL_FLAG_COMPLETION[self.skill]}% of what a run offers\n")

    def fill_slot_data(self) -> Mapping[str, Any]:
        slot_data: dict[str, Any] = self.options.as_dict("goal", "score_goal", "flag_goal")

        # Effective values, which may exceed their options. The client must be told what it
        # is actually working towards, or it would report the goal reached early.
        slot_data["score_goal"] = self.score_goal
        slot_data["tiles_per_pack"] = self.pool_plan.tiles_per_pack

        # The mod needs to translate item names into game concepts, and the game's own
        # identifiers are not guessable from the player-facing names.
        slot_data["terrain_items"] = dict(items.ITEM_NAME_TO_TERRAIN)
        slot_data["reward_items"] = {
            reward.name: reward.reward_id for reward in data.REWARD_UNLOCKS
        }
        slot_data["quest_tile_item"] = items.QUEST_TILE
        slot_data["tile_pack_item"] = items.TILE_PACK
        slot_data["spare_tile_item"] = items.SPARE_TILE
        slot_data["spare_tile_size"] = items.SPARE_TILE_SIZE
        slot_data["empty_pack_item"] = items.EMPTY_TILE_PACK
        slot_data["starting_terrains"] = self.starting_terrains
        slot_data["trap_items"] = dict(items.TRAP_KEYS)
        slot_data["tile_drain_size"] = self.options.tile_drain_size.value

        # The mod builds location names itself ("Complete 3 Field Flags"), so it needs the
        # same terrain display names this world uses. Sending them keeps one source of
        # truth instead of the mod duplicating the table and drifting from it.
        slot_data["terrain_display"] = dict(data.TERRAIN_DISPLAY)

        # Everything Universal Tracker needs to rebuild this world without the player's
        # YAML: the options as rolled, and the reward unlocks that did not fit.
        slot_data[SLOT_OPTIONS] = self.options.as_dict(*TRACKER_OPTIONS)
        slot_data[SLOT_DROPPED_REWARDS] = list(self.dropped_rewards)

        # So the client can report progress against the same thresholds logic used.
        slot_data["score_checks"] = locations.selected_score_thresholds(self)
        slot_data["flag_checks"] = locations.selected_flag_counts(self)
        slot_data["terrain_flag_checks"] = locations.selected_terrain_flag_counts(self)
        slot_data["run_flag_checks"] = locations.selected_run_flag_counts(self)
        slot_data["terrain_run_flag_checks"] = locations.selected_terrain_run_flag_counts(self)

        # Lets the mod warn when it and the apworld that made this seed are different
        # versions. Seeds made before this key existed simply lack it. Left out entirely
        # when unknown, so "no key" always means "unknown".
        version = apworld_version()
        if version:
            slot_data["apworld_version"] = version

        return slot_data

