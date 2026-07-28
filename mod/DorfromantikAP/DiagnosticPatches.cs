using System;
using System.IO;
using HarmonyLib;

namespace DorfromantikAP
{
    /// <summary>
    /// Read-only observation patches. Every one of these is a postfix that only reads
    /// and logs — none of them alter arguments, return values, or game state.
    ///
    /// The bare [HarmonyPatch] on the class is load-bearing: PatchAll(Type) reads the
    /// class-level attributes first and returns immediately if there are none, so
    /// without it the per-method attributes below are never processed.
    /// </summary>
    [HarmonyPatch]
    internal static class DiagnosticPatches
    {
        /// <summary>
        /// Dumps the reward table. Each <see cref="SessionQuestReward"/> is a candidate
        /// Archipelago *item*; the challenge level that grants it is the matching *location*.
        /// </summary>
        [HarmonyPostfix]
        [HarmonyPatch(typeof(RewardLibrary), nameof(RewardLibrary.Setup))]
        private static void RewardLibrary_Setup(RewardLibrary __instance)
        {
            if (!Plugin.DumpProgressionTables.Value) return;

            try
            {
                var rewards = __instance.allRewards;
                if (rewards == null)
                {
                    Plugin.Log.LogWarning("[Rewards] allRewards is null.");
                    return;
                }

                Plugin.Log.LogInfo($"[Rewards] {rewards.Count} reward(s) in library:");
                foreach (var reward in rewards)
                {
                    if (reward == null)
                    {
                        Plugin.Log.LogWarning("[Rewards]   <null entry>");
                        continue;
                    }

                    // A reward is granted either by a plain challenge level or by a
                    // composite challenge (the Windmill line) — record whichever applies.
                    var source = reward.sessionQuest != null
                        ? $"{reward.sessionQuest.id}#{reward.rewardLevel}"
                        : reward.compositeSessionQuest != null
                            ? $"composite:{reward.compositeSessionQuest.id}#{reward.compositeLevel}"
                            : "<unattached>";

                    Plugin.Log.LogInfo(
                        $"[Rewards]   id={reward.id} type={reward.unlockType} " +
                        $"key={reward.unlockObjectKey} state={reward.state} from={source}");
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Rewards] dump failed: {e}");
            }
        }

        /// <summary>
        /// Dumps the challenge table, including per-level target counts — these become
        /// the Archipelago location list and feed the apworld's logic thresholds.
        /// </summary>
        [HarmonyPostfix]
        [HarmonyPatch(typeof(SessionQuestManager), nameof(SessionQuestManager.Setup))]
        private static void SessionQuestManager_Setup(SessionQuestManager __instance)
        {
            if (!Plugin.DumpProgressionTables.Value) return;

            try
            {
                var quests = __instance.sessionQuests;
                if (quests == null)
                {
                    Plugin.Log.LogWarning("[Challenges] sessionQuests is null.");
                    return;
                }

                Plugin.Log.LogInfo($"[Challenges] {quests.Count} challenge(s):");
                foreach (var quest in quests)
                {
                    if (quest == null)
                    {
                        Plugin.Log.LogWarning("[Challenges]   <null entry>");
                        continue;
                    }

                    var levels = quest.AllLevels;
                    var levelCount = levels?.Count ?? 0;
                    Plugin.Log.LogInfo(
                        $"[Challenges]   id={quest.id} stringId={quest.stringId} type={quest.GetType().Name} " +
                        $"levels={levelCount} state={quest.CurrentState} currentLevel={quest.CurrentLevelIndex} " +
                        $"passive={quest.Passive} classic={quest.SelectableInClassicMode} " +
                        $"composite={(quest.compositeParentQuest != null ? quest.compositeParentQuest.id.ToString() : "<none>")}");

                    if (levels == null) continue;
                    for (var i = 0; i < levels.Count; i++)
                    {
                        var level = levels[i];
                        if (level == null)
                        {
                            Plugin.Log.LogWarning($"[Challenges]     level {i}: <null>");
                            continue;
                        }

                        Plugin.Log.LogInfo(
                            $"[Challenges]     level {i}: target={level.count} " +
                            $"reward={(level.reward != null ? level.reward.id : "<null>")}");
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Challenges] dump failed: {e}");
            }

            // Write the JSON from here rather than from Update(): the plugin's
            // MonoBehaviour host is destroyed early in this game and never ticks, so a
            // polling loop never runs. SessionQuestManager.Setup is called immediately
            // after RewardLibrary.Setup, so both tables are populated by this point.
            ProgressionDumper.TryDump();
        }

        /// <summary>
        /// Every save and load funnels through this one non-generic method, which makes it
        /// the natural chokepoint for per-seed save isolation in Phase 4. For now we only
        /// watch it, so we learn exactly which files a session touches and when.
        /// </summary>
        [HarmonyPostfix]
        [HarmonyPatch(typeof(BinarySaveLoad), "ConstructPath")]
        private static void BinarySaveLoad_ConstructPath(string path, string __result)
        {
            if (!Plugin.LogSavePaths.Value) return;
            Plugin.Log.LogInfo($"[SavePath] '{path}' -> '{__result}'");
        }

        /// <summary>
        /// Captures the live SaveFileManager, and optionally records which folder the save
        /// list was built from.
        ///
        /// The capture is load-bearing, not diagnostic: SaveFileManager is a
        /// ScriptableObject with no static accessor, so this is the only reliable point at
        /// which to get hold of it, and SaveIsolation needs it to rebuild the save list once
        /// the seed arrives.
        ///
        /// LoadAllSaveFiles calls Directory.GetFiles directly rather than going through
        /// BinarySaveLoad.ConstructPath, so the [SavePath] trace above never shows it.
        /// </summary>
        [HarmonyPostfix]
        [HarmonyPatch(typeof(SaveFileManager), "LoadAllSaveFiles")]
        private static void SaveFileManager_LoadAllSaveFiles(SaveFileManager __instance)
        {
            try
            {
                SaveIsolation.Manager = __instance;

                if (!Plugin.LogSavePaths.Value) return;

                var root = Path.Combine(Constants.persistentDataPath, "Saves");
                var found = Directory.Exists(root) ? Directory.GetFiles(root, "*.sav").Length : -1;

                Plugin.Log.LogInfo(
                    $"[SaveScan] Enumerated '{root}' -> {found} save file(s). " +
                    $"Seed known: {SaveIsolation.SeedName ?? "NO - pre-connect"}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[SaveScan] failed: {e.Message}");
            }
        }
    }
}
