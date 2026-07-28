from BaseClasses import Tutorial
from worlds.AutoWorld import WebWorld

from .options import option_groups, option_presets


class DorfromantikWebWorld(WebWorld):
    game = "Dorfromantik"
    theme = "grassFlowers"

    setup_en = Tutorial(
        "Multiworld Setup Guide",
        "A guide to setting up Dorfromantik for Archipelago.",
        "English",
        "setup_en.md",
        "setup/en",
        ["Str8UpWHITE64"],
    )

    tutorials = [setup_en]
    option_groups = option_groups
    options_presets = option_presets
