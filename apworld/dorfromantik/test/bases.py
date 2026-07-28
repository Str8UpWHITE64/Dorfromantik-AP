from test.bases import WorldTestBase

from ..world import DorfromantikWorld


class DorfromantikTestBase(WorldTestBase):
    game = "Dorfromantik"
    world: DorfromantikWorld
