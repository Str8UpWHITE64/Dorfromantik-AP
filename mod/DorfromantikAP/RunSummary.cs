using HarmonyLib;
using UnityEngine;

namespace DorfromantikAP
{
    /// <summary>
    /// Run-boundary logging, so a test run can be verified from the log alone:
    /// the stack should only ever decrease while AP mode is active.
    /// </summary>
    [HarmonyPatch]
    internal static class RunSummary
    {
        private static int _startHeight;

        [HarmonyPostfix]
        [HarmonyPatch(typeof(TileStack), nameof(TileStack.Setup))]
        private static void TileStack_Setup(TileStack __instance)
        {
            TileEconomyPatches.ResetCounters();
            _startHeight = __instance.RawHeight;

            Plugin.Log.LogInfo(
                $"[Run] Started. Stack height={_startHeight} " +
                $"(apMode={ApMode.On})");

            // The menu builds a stack of its own behind the title screen, and a deal made
            // before the connection is up is a plain stack too. Neither is a run the player
            // starts from the Archipelago inventory.
            var note = ConnectionWindow.IsMenuUp() ? " (menu backdrop)"
                : ApMode.On && Ap.ApClient.IsConnected == false ? " (not connected, plain stack)"
                : ApMode.On && ApDeck.CurrentRunIsOffline ? " (not dealt from the inventory)"
                : "";
            Ap.ApLog.Info("state",
                $"Run started with {_startHeight} tiles, randomizer {(ApMode.On ? "on" : "off")}{note}");
            if (ApMode.On && note.Length == 0) Ap.ApLog.Snapshot("run_start", _startHeight, 0);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(RewardSystem), nameof(RewardSystem.GameOver))]
        private static void RewardSystem_GameOver(RewardSystem __instance)
        {
            Plugin.Log.LogInfo(
                $"[Run] Over. startStack={_startHeight} placed={__instance.PlacedTileCount} " +
                $"score={__instance.Score} level={__instance.Level} " +
                $"questsDone={__instance.QuestFulfilledCount} questsFailed={__instance.QuestFailedCount} " +
                $"perfect={__instance.PerfectPlacementCount}");

            Ap.ApLog.Info("state",
                $"Run over: score {__instance.Score}, level {__instance.Level}, " +
                $"{__instance.PlacedTileCount} of {_startHeight} tiles placed, " +
                $"{__instance.QuestFulfilledCount} quests done, {__instance.QuestFailedCount} failed");
            if (ApMode.On) Ap.ApLog.Snapshot("run_over", 0, __instance.Score);

            if (ApMode.On)
            {
                Plugin.Log.LogInfo(
                    $"[Run] Blocked {TileEconomyPatches.BlockedGrants} vanilla grant(s) " +
                    $"totalling {TileEconomyPatches.BlockedTiles} tile(s). " +
                    $"Expected placed <= startStack: {__instance.PlacedTileCount} <= {_startHeight} " +
                    $"=> {(__instance.PlacedTileCount <= _startHeight ? "OK" : "LEAK")}");
            }
        }

        /// <summary>
        /// Periodic stack height trace — cheap and makes a slow leak obvious.
        /// </summary>
        [HarmonyPostfix]
        [HarmonyPatch(typeof(TileStack), nameof(TileStack.Advance), new[] { typeof(bool) })]
        private static void TileStack_Advance(TileStack __instance)
        {
            if (!ApMode.On) return;
            if (__instance.RawHeight % 5 != 0) return;
            Plugin.Log.LogInfo($"[Run] stack height={__instance.RawHeight}");
        }
    }
}
