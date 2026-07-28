using HarmonyLib;

namespace DorfromantikAP
{
    /// <summary>
    /// Closes the vanilla tile faucets so run length is bounded purely by the Archipelago
    /// inventory.
    ///
    /// In vanilla there are two sources of tiles — perfect placements (+1) and completed
    /// quests/flags (+5) — and a perfect placement is exactly net-neutral (costs 1 to
    /// place, returns 1). A skilled player therefore never depletes the stack, which makes
    /// a limited starting hand meaningless. Blocking both sources makes the deck finite:
    /// you place what you were given, and when it runs out the run ends.
    ///
    /// RewardSystem.GainTiles(int) is the single chokepoint every grant passes through,
    /// so one prefix closes all sources at once. AP's own grants re-enter through
    /// <see cref="GrantTiles"/>, which sets a flag the prefix honours.
    ///
    /// Deliberately NOT blocked: TileStack.AdvanceAndRefill's AddRandomTiles(1) on the
    /// discard path. That call does not route through GainTiles, and its only live caller
    /// is SaveLoadSystem regenerating the preview tile while loading a save — blocking it
    /// would break save loading. There is no player-facing discard in Classic.
    /// </summary>
    [HarmonyPatch]
    internal static class TileEconomyPatches
    {
        /// <summary>Set while an AP-initiated grant is in flight so it is allowed through.</summary>
        internal static bool ApGrantInProgress;

        internal static int BlockedGrants { get; private set; }
        internal static int BlockedTiles { get; private set; }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(RewardSystem), nameof(RewardSystem.GainTiles))]
        private static bool GainTiles_Prefix(int count)
        {
            if (!Plugin.ApModeEnabled.Value) return true;   // vanilla untouched
            if (ApGrantInProgress) return true;             // our own grant

            BlockedGrants++;
            BlockedTiles += count;

            if (BlockedGrants <= 10 || BlockedGrants % 25 == 0)
            {
                Plugin.Log.LogInfo(
                    $"[Economy] Blocked vanilla tile grant of {count} " +
                    $"(total blocked: {BlockedGrants} grants / {BlockedTiles} tiles)");
            }

            return false;
        }

        /// <summary>
        /// The only sanctioned way to add tiles in AP mode. Received item packs call this.
        /// </summary>
        internal static void GrantTiles(RewardSystem rewardSystem, int count)
        {
            if (rewardSystem == null || count <= 0) return;

            ApGrantInProgress = true;
            try
            {
                rewardSystem.GainTiles(count);
                Plugin.Log.LogInfo($"[Economy] AP granted {count} tile(s).");
            }
            finally
            {
                ApGrantInProgress = false;
            }
        }

        internal static void ResetCounters()
        {
            BlockedGrants = 0;
            BlockedTiles = 0;
        }
    }
}
