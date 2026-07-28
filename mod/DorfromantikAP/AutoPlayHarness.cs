using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace DorfromantikAP
{
    /// <summary>
    /// Probes for the game's built-in AutoPlacer and, if it is usable, drives it so runs
    /// can be played unattended.
    ///
    /// Why: connectivity (largest connected group / total on board) has to be measured at
    /// the deck sizes we will actually ship. Hand-playing three 15-tile runs is feasible;
    /// hand-playing many 300-tile runs is not, and connectivity almost certainly changes
    /// with board size.
    ///
    /// AutoPlacer.PlaceTiles() scores every slot and rotation before committing, which is a
    /// competent player; PlaceTilesRandomly() takes the first valid slot and gives a floor.
    /// Both are coroutines on a scene MonoBehaviour, so once started they tick on their own
    /// — important, because this plugin's own MonoBehaviour never runs Update in this game.
    ///
    /// All of its dependencies are private [SerializeField]s, so it is only drivable if it
    /// exists as a properly wired scene object. This probe reports exactly that before we
    /// build anything on top of it.
    /// </summary>
    [HarmonyPatch]
    internal static class AutoPlayHarness
    {
        private static bool _probed;
        private static bool _started;

        /// <summary>
        /// TileStack.Setup runs twice: once for the mode scene the main menu loads in the
        /// background, and again for the real run. Starting on the first fires against the
        /// background instance, where there is nothing to place. So Setup only resets state
        /// and reports; the actual start waits for evidence the player is really playing.
        /// </summary>
        [HarmonyPostfix]
        [HarmonyPatch(typeof(TileStack), nameof(TileStack.Setup))]
        private static void TileStack_Setup()
        {
            if (!Plugin.ApModeEnabled.Value) return;

            _started = false;

            if (Plugin.ProbeAutoPlacer.Value) Probe();
            if (Plugin.AutoPlay.Value)
            {
                Plugin.Log.LogInfo("[Auto] Armed. Place one tile yourself and it will take over.");
            }
        }

        /// <summary>
        /// Fires once per player placement, which only happens in a live run — the reliable
        /// signal that the background menu scene is not what we are looking at.
        /// </summary>
        [HarmonyPostfix]
        [HarmonyPatch(typeof(RewardSystem), nameof(RewardSystem.AddTilePlacementScore))]
        private static void RewardSystem_AddTilePlacementScore()
        {
            if (!Plugin.ApModeEnabled.Value) return;
            if (!Plugin.AutoPlay.Value) return;
            if (_started) return;

            var placer = FindUsablePlacer();
            if (placer == null)
            {
                _started = true; // don't retry every placement
                Plugin.Log.LogWarning("[Auto] No usable AutoPlacer at placement time.");
                return;
            }

            StartPlaying(placer);
        }

        private static AutoPlacer FindUsablePlacer()
        {
            var placers = Resources.FindObjectsOfTypeAll<AutoPlacer>();
            if (placers == null) return null;

            foreach (var placer in placers)
            {
                if (placer == null) continue;
                Describe(placer, out var allRefsPresent);
                if (allRefsPresent) return placer;
            }
            return null;
        }

        private static void Probe()
        {
            if (_probed) return;
            _probed = true;

            try
            {
                var placers = Resources.FindObjectsOfTypeAll<AutoPlacer>();
                if (placers == null || placers.Length == 0)
                {
                    Plugin.Log.LogWarning("[Auto] No AutoPlacer instance found. It is probably " +
                                          "editor-only; a headless placement simulator would be needed instead.");
                    return;
                }

                Plugin.Log.LogInfo($"[Auto] Found {placers.Length} AutoPlacer instance(s).");

                AutoPlacer usable = null;
                foreach (var placer in placers)
                {
                    if (placer == null) continue;

                    var wired = Describe(placer, out var allRefsPresent);
                    Plugin.Log.LogInfo($"[Auto]   '{placer.name}' scene='{placer.gameObject.scene.name}' " +
                                       $"activeInHierarchy={placer.gameObject.activeInHierarchy} | {wired}");

                    if (allRefsPresent && usable == null) usable = placer;
                }

                if (usable == null)
                {
                    Plugin.Log.LogWarning("[Auto] No AutoPlacer has all dependencies wired; not drivable.");
                    return;
                }

                Plugin.Log.LogInfo($"[Auto] '{usable.name}' looks drivable.");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Auto] probe failed: {e}");
            }
        }

        private static string Describe(AutoPlacer placer, out bool allRefsPresent)
        {
            var names = new[] { "tileSlotPreviewer", "tilePlacer", "tileStack", "inputRouter", "questManager" };
            allRefsPresent = true;

            var sb = new System.Text.StringBuilder("refs: ");
            foreach (var name in names)
            {
                var field = AccessTools.Field(typeof(AutoPlacer), name);
                var value = field?.GetValue(placer);
                var present = value != null && !value.Equals(null);
                if (!present) allRefsPresent = false;
                sb.Append(name).Append('=').Append(present ? "ok" : "NULL").Append(' ');
            }
            return sb.ToString();
        }

        /// <summary>
        /// The stock scoring weights heavily favour matching edges, which for sparse
        /// terrains like Water means laying grass against grass and treating the terrain
        /// itself as an obstacle — observed as water scattering into 75 tiny groups while
        /// the largest never grew past 15 over 110 placements.
        ///
        /// Raising the quest weights makes it actually pursue groups, which is what we need
        /// to measure what a deliberate player can reach rather than what an edge-matcher
        /// stumbles into.
        /// </summary>
        private static void ApplyScoringOverrides(AutoPlacer placer)
        {
            var questValue = Plugin.AutoPlayQuestValueWeight.Value;
            var questFulfilled = Plugin.AutoPlayQuestFulfilledWeight.Value;
            var edgeWeight = Plugin.AutoPlayPerfectEdgeWeight.Value;

            if (questValue < 0 && questFulfilled < 0 && edgeWeight < 0)
            {
                Plugin.Log.LogInfo($"[Auto] Using stock scoring weights: {ReadWeights(placer)}");
                return;
            }

            Plugin.Log.LogInfo($"[Auto] Stock weights were: {ReadWeights(placer)}");

            // Both the normal and the low-stack weight sets, or the override silently stops
            // applying once the stack drops below tileStackCountToPrioritizeQuests.
            if (questValue >= 0)
            {
                SetInt(placer, "scorePerQuestValue", questValue);
                SetInt(placer, "lowTileStack_scorePerQuestValue", questValue);
            }
            if (questFulfilled >= 0)
            {
                SetInt(placer, "scorePerQuestFulfilled", questFulfilled);
                SetInt(placer, "lowTileStack_scorePerQuestFulfilled", questFulfilled);
            }
            if (edgeWeight >= 0)
            {
                SetInt(placer, "scorePerPerfectEdge", edgeWeight);
                SetInt(placer, "lowTileStack_scorePerPerfectEdge", edgeWeight);
            }

            Plugin.Log.LogInfo($"[Auto] Overridden weights: {ReadWeights(placer)}");
        }

        private static string ReadWeights(AutoPlacer placer)
        {
            var names = new[]
            {
                "scorePerPerfectEdge", "penaltyPerUnfittingEdge", "scorePerQuestValue",
                "penaltyPerQuestFailed", "scorePerQuestFulfilled", "tileStackCountToPrioritizeQuests"
            };

            var sb = new System.Text.StringBuilder();
            foreach (var name in names)
            {
                var field = AccessTools.Field(typeof(AutoPlacer), name);
                if (field == null) continue;
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(name).Append('=').Append(field.GetValue(placer));
            }
            return sb.ToString();
        }

        private static void SetInt(AutoPlacer placer, string fieldName, int value)
        {
            var field = AccessTools.Field(typeof(AutoPlacer), fieldName);
            if (field == null || field.FieldType != typeof(int)) return;
            field.SetValue(placer, value);
        }

        private static void StartPlaying(AutoPlacer placer)
        {
            if (_started) return;

            try
            {
                // Drive it as fast as it will go: these delays exist for demo visuals.
                SetFloat(placer, "interval", Plugin.AutoPlayInterval.Value);
                SetFloat(placer, "evaluationDelay", 0f);
                ApplyScoringOverrides(placer);

                var host = placer.gameObject;
                if (!host.activeInHierarchy)
                {
                    Plugin.Log.LogInfo("[Auto] Host GameObject inactive; activating it.");
                    host.SetActive(true);
                }

                // StartPlacement is private; StartRandomPlacement is public. Smart placement
                // is the one worth measuring, so reach for it directly.
                var method = AccessTools.Method(typeof(AutoPlacer),
                    Plugin.AutoPlaySmart.Value ? "StartPlacement" : "StartRandomPlacement");

                if (method == null)
                {
                    Plugin.Log.LogError("[Auto] Could not resolve the placement method.");
                    return;
                }

                method.Invoke(placer, null);
                _started = true;

                Plugin.Log.LogInfo($"[Auto] Started {(Plugin.AutoPlaySmart.Value ? "smart" : "random")} " +
                                   $"placement at interval={Plugin.AutoPlayInterval.Value}s.");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Auto] failed to start placement: {e}");
            }
        }

        private static void SetFloat(AutoPlacer placer, string fieldName, float value)
        {
            var field = AccessTools.Field(typeof(AutoPlacer), fieldName);
            if (field == null || field.FieldType != typeof(float)) return;
            field.SetValue(placer, value);
        }
    }
}
