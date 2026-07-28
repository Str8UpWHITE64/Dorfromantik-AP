from __future__ import annotations

from typing import TYPE_CHECKING

from BaseClasses import Region

from .locations import REGION_NAME

if TYPE_CHECKING:
    from .world import DorfromantikWorld


def create_and_connect_regions(world: DorfromantikWorld) -> None:
    """
    Dorfromantik has no map to traverse - a run is a single open board - so there is
    exactly one region and access is expressed entirely through per-location rules.
    """
    world.multiworld.regions.append(Region(REGION_NAME, world.player, world.multiworld))
