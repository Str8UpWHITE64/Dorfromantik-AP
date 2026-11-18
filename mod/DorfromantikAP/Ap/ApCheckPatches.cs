using System;
using Dorfromantik;
using HarmonyLib;

namespace DorfromantikAP.Ap
{
    /// <summary>
    /// Turns in-game events into Archipelago checks.
    ///
    /// Both hooks are public methods on RewardSystem rather than the private
    /// QuestWatcher.ExecuteFulfillmentStatus that actually decides fulfilment - the
    /// RewardSystem calls are the game's own reporting points, so they are stabler and
    /// carry exactly the information we need.
    /// </summary>
    [HarmonyPatch]
    internal static class ApCheckPatches
    {
        /// <summary>
        /// Fires once per quest resolution. Called from QuestWatcher for both bubble
        /// quests and closing (flag) quests, so it covers every check source.
        /// </summary>
        [HarmonyPostfix]
        [HarmonyPatch(typeof(RewardSystem), nameof(RewardSystem.QuestStatusExecuted))]
        private static void RewardSystem_QuestStatusExecuted(
            QuestWatcher questWatcher, FulfillmentStatus fulfillmentStatus)
        {
            if (!ApMode.On) return;
            if (fulfillmentStatus != FulfillmentStatus.Fulfilled) return;

            try
            {
                ApProgress.RecordFlag(TerrainOf(questWatcher));
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[AP] Recording flag threw: {e}");
            }
        }

        /// <summary>Per-run counters reset when a new run's stack is built.</summary>
        [HarmonyPostfix]
        [HarmonyPatch(typeof(TileStack), nameof(TileStack.Setup))]
        private static void TileStack_Setup()
        {
            if (!ApMode.On) return;
            ApProgress.OnRunStarted();
        }

        /// <summary>
        /// The game calls this once when a scene starts, with nothing, and again a frame
        /// or more later with the save when it is loading one. The stack is built in
        /// between, so the second call is the only sign that this run is a loaded one and
        /// that the game's fulfilment counter now starts above zero.
        ///
        /// Both calls also take the new scene's RewardSystem. Until the first score of a
        /// run, Current would otherwise still be the previous scene's, and the undo poll
        /// would compare this run against the old run's counter.
        /// </summary>
        [HarmonyPostfix]
        [HarmonyPatch(typeof(RewardSystem), nameof(RewardSystem.ResetLevelAndScore))]
        private static void RewardSystem_ResetLevelAndScore(RewardSystem __instance, SaveGameData_003 loadedData)
        {
            if (!ApMode.On) return;

            Current = __instance;
            if (loadedData == null) return;

            try
            {
                ApProgress.OnRunResumed(__instance.QuestFulfilledCount);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[AP] Picking up a loaded run threw: {e}");
            }
        }

        /// <summary>
        /// Watches the game's own fulfilment counter for a drop, which is what an undo
        /// looks like. There is no event for it - UndoTracker restores RewardSystem's
        /// stats wholesale - so it has to be observed rather than hooked.
        /// </summary>
        internal static void PollForUndo()
        {
            if (Current == null) return;

            try
            {
                ApProgress.SyncWithGame(Current.QuestFulfilledCount);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[AP] Undo poll threw: {e}");
            }
        }

        /// <summary>
        /// The terrain a quest was about, so per-terrain flag locations can be credited.
        /// Closing quests may have no group type, in which case the completion still
        /// counts toward the cumulative total.
        /// </summary>
        private static GroupTypeId? TerrainOf(QuestWatcher questWatcher)
        {
            var groupType = questWatcher?.CurrentQuest?.groupType;
            return groupType != null ? groupType.id : (GroupTypeId?)null;
        }

        /// <summary>
        /// The live RewardSystem, so the runtime pump can watch its fulfilment counter for
        /// undo without having to search for the object every frame.
        /// </summary>
        internal static RewardSystem Current { get; private set; }

        /// <summary>
        /// Score milestones are single-run scores, so this tracks the best score seen
        /// rather than a running total across runs.
        /// </summary>
        [HarmonyPostfix]
        [HarmonyPatch(typeof(RewardSystem), nameof(RewardSystem.AddScore))]
        private static void RewardSystem_AddScore(RewardSystem __instance)
        {
            if (!ApMode.On) return;

            Current = __instance;

            try
            {
                ApProgress.RecordScore(__instance.Score);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[AP] Recording score threw: {e}");
            }
        }
    }
}
