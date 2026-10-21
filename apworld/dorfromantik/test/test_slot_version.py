"""
The apworld version in slot data, which lets the mod warn when it and the seed's apworld
are different versions. Seeds made before the key existed lack it, and the mod reads a
missing key as "unknown", so the key must only ever appear with a real version.
"""

import json
import unittest
from pathlib import Path
from unittest import mock

from .. import world as dorfromantik_world
from .bases import DorfromantikTestBase


def _manifest_version() -> str:
    manifest = Path(dorfromantik_world.__file__).parent / "archipelago.json"
    return json.loads(manifest.read_text(encoding="utf-8-sig"))["world_version"]


class TestApworldVersionInSlotData(DorfromantikTestBase):
    def test_slot_data_carries_the_manifest_version(self) -> None:
        slot_data = self.world.fill_slot_data()
        self.assertEqual(_manifest_version(), slot_data["apworld_version"])

    def test_version_is_dotted_numbers(self) -> None:
        slot_data = self.world.fill_slot_data()
        self.assertRegex(slot_data["apworld_version"], r"^\d+\.\d+\.\d+$")

    def test_key_is_omitted_when_the_version_is_unknown(self) -> None:
        with mock.patch.object(dorfromantik_world, "apworld_version", return_value=""):
            slot_data = self.world.fill_slot_data()
        self.assertNotIn("apworld_version", slot_data)

    def test_slot_data_is_still_json_serialisable(self) -> None:
        json.dumps(self.world.fill_slot_data())


class TestApworldVersionHelper(unittest.TestCase):
    def test_reads_manifest(self) -> None:
        self.assertEqual(_manifest_version(), dorfromantik_world.apworld_version())

    def test_unreadable_manifest_gives_empty(self) -> None:
        with mock.patch.object(dorfromantik_world.pkgutil, "get_data", side_effect=OSError):
            self.assertEqual("", dorfromantik_world.apworld_version())
