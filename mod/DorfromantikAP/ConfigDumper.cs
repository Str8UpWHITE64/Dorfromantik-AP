using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace DorfromantikAP
{
    /// <summary>
    /// Dumps the tuning constants that govern the tile economy and quest difficulty.
    ///
    /// Two values in particular are load-bearing and were previously unknown:
    ///   - RewardSystemConfiguration.questRewardByScore — the AnimationCurve that decides
    ///     how many tiles a completed quest actually grants. GainQuestTileReward() uses
    ///     THIS, not the per-quest tileReward field.
    ///   - QuestSystemConfiguration.ExponentialQuestDifficultyFactor — the exponent applied
    ///     to RewardSystem.Level when scaling quest targets.
    ///
    /// Multiple configuration assets exist (different game modes swap them in), so every
    /// loaded instance is dumped by asset name, with the currently active one marked.
    /// </summary>
    internal static class ConfigDumper
    {
        internal static bool HasDumped { get; private set; }

        private static readonly int[] ScoreSamples =
        {
            0, 100, 250, 500, 1000, 2000, 3000, 5000, 7500, 10000, 15000, 20000,
            30000, 50000, 75000, 100000, 150000, 200000
        };

        [HarmonyPatch]
        internal static class Trigger
        {
            [HarmonyPostfix]
            [HarmonyPatch(typeof(TileStack), nameof(TileStack.Setup))]
            private static void TileStack_Setup(TileStack __instance)
            {
                if (!Plugin.DumpConfig.Value) return;
                TryDump(__instance);
            }
        }

        internal static void TryDump(TileStack tileStack)
        {
            if (HasDumped) return;

            try
            {
                var json = new StringBuilder();
                json.Append("{\n");
                json.Append("  \"gameVersion\": ").Append(Json.Quote(Application.version)).Append(",\n");

                WriteTileStack(json, tileStack);
                WriteRewardConfigs(json);
                WriteQuestConfigs(json);

                json.Append("  \"_end\": true\n}\n");

                var dir = Path.GetDirectoryName(typeof(ConfigDumper).Assembly.Location);
                var path = Path.Combine(string.IsNullOrEmpty(dir) ? BepInEx.Paths.PluginPath : dir,
                    "config_dump.json");
                File.WriteAllText(path, json.ToString(), new UTF8Encoding(false));

                Plugin.Log.LogInfo($"[Config] Wrote tuning constants to: {path}");
                HasDumped = true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Config] dump failed: {e}");
                HasDumped = true;
            }
        }

        private static void WriteTileStack(StringBuilder json, TileStack tileStack)
        {
            var initialCount = GetPrivate<int>(tileStack, "initialTileCount", -1);
            var initialTiles = GetPrivate<System.Collections.ICollection>(tileStack, "initialTiles", null);
            var fixedTiles = initialTiles?.Count ?? -1;

            Plugin.Log.LogInfo($"[Config] TileStack: initialTileCount={initialCount} " +
                               $"fixedInitialTiles={fixedTiles} startingHand={initialCount + Math.Max(fixedTiles, 0)}");

            json.Append("  \"tileStack\": {");
            json.Append("\"initialTileCount\": ").Append(initialCount);
            json.Append(", \"fixedInitialTiles\": ").Append(fixedTiles);
            json.Append("},\n");
        }

        private static void WriteRewardConfigs(StringBuilder json)
        {
            var configs = Resources.FindObjectsOfTypeAll<RewardSystemConfiguration>();
            RewardSystemConfiguration active = null;
            var systems = Resources.FindObjectsOfTypeAll<RewardSystem>();
            if (systems != null && systems.Length > 0) active = systems[0].Configuration;

            var rows = new List<string>();
            foreach (var c in configs ?? new RewardSystemConfiguration[0])
            {
                if (c == null) continue;

                var sb = new StringBuilder();
                sb.Append("    {");
                sb.Append("\"asset\": ").Append(Json.Quote(c.name));
                sb.Append(", \"isActive\": ").Append(ReferenceEquals(c, active) ? "true" : "false");
                sb.Append(", \"gainQuestRewardTiles\": ").Append(c.gainQuestRewardTiles ? "true" : "false");
                sb.Append(", \"perfectPlacementTileReward\": ").Append(c.perfectPlacementTileReward);
                sb.Append(", \"perfectPlacementScore\": ").Append(c.perfectPlacementScore);
                sb.Append(", \"questScoreReward\": ").Append(c.questScoreReward);
                sb.Append(", \"closingQuestScoreReward\": ").Append(c.closingQuestScoreReward);
                sb.Append(", \"globalDifficultyMultiplier\": ").Append(F(c.globalDifficultyMultiplier));
                sb.Append(", \"collectScore\": ").Append(c.collectScore ? "true" : "false");

                sb.Append(", \"questRewardByScore\": {");
                sb.Append("\"keys\": [");
                var curve = c.questRewardByScore;
                if (curve != null)
                {
                    for (var i = 0; i < curve.length; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        var t = curve[i].time;
                        sb.Append("{\"time\": ").Append(F(t))
                          .Append(", \"value\": ").Append(F(curve.Evaluate(t))).Append("}");
                    }
                }
                sb.Append("], \"samples\": {");
                if (curve != null)
                {
                    for (var i = 0; i < ScoreSamples.Length; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        var score = ScoreSamples[i];
                        sb.Append(Json.Quote(score.ToString())).Append(": ")
                          .Append(Mathf.RoundToInt(curve.Evaluate(score)));
                    }
                }
                sb.Append("}}}");
                rows.Add(sb.ToString());

                if (ReferenceEquals(c, active) && curve != null)
                {
                    var line = new StringBuilder();
                    foreach (var score in ScoreSamples)
                        line.Append($"{score}:{Mathf.RoundToInt(curve.Evaluate(score))}  ");
                    Plugin.Log.LogInfo($"[Config] ACTIVE reward cfg '{c.name}' " +
                                       $"perfectTiles={c.perfectPlacementTileReward} " +
                                       $"questScore={c.questScoreReward} flagScore={c.closingQuestScoreReward}");
                    Plugin.Log.LogInfo($"[Config] questRewardByScore (score:tiles) -> {line}");
                }
            }

            json.Append("  \"rewardConfigurations\": [\n")
                .Append(string.Join(",\n", rows.ToArray()))
                .Append("\n  ],\n");
        }

        private static void WriteQuestConfigs(StringBuilder json)
        {
            var configs = Resources.FindObjectsOfTypeAll<QuestSystemConfiguration>();
            QuestSystemConfiguration active = null;
            var managers = Resources.FindObjectsOfTypeAll<QuestManager>();
            if (managers != null && managers.Length > 0) active = managers[0].Configuration;

            var rows = new List<string>();
            foreach (var c in configs ?? new QuestSystemConfiguration[0])
            {
                if (c == null) continue;

                var sb = new StringBuilder();
                sb.Append("    {");
                sb.Append("\"asset\": ").Append(Json.Quote(c.name));
                sb.Append(", \"isActive\": ").Append(ReferenceEquals(c, active) ? "true" : "false");
                sb.Append(", \"exponentialQuestDifficultyFactor\": ").Append(F(c.ExponentialQuestDifficultyFactor));
                sb.Append(", \"globalQuestDifficultyMultiplier\": ").Append(F(c.GlobalQuestDifficultyMultiplier));
                sb.Append(", \"questSpawnTileLimit\": ").Append(GetPrivate<int>(c, "questSpawnTileLimit", -999));
                sb.Append(", \"globalQuestProbabilityMultiplier\": ")
                  .Append(F(GetPrivate<float>(c, "globalQuestProbabilityMultiplier", -1f)));
                sb.Append(", \"globalFlagQuestProbabilityMultiplier\": ")
                  .Append(F(GetPrivate<float>(c, "globalFlagQuestProbabilityMultiplier", -1f)));

                // QuestTileProbability is public, so sample it directly rather than
                // reading the private curve behind it.
                sb.Append(", \"questTileProbabilityByActiveQuests\": {");
                for (var n = 0; n <= 10; n++)
                {
                    if (n > 0) sb.Append(", ");
                    sb.Append(Json.Quote(n.ToString())).Append(": ").Append(F(c.QuestTileProbability(n)));
                }
                sb.Append("}}");
                rows.Add(sb.ToString());

                if (ReferenceEquals(c, active))
                {
                    var line = new StringBuilder();
                    for (var n = 0; n <= 8; n++) line.Append($"{n}:{c.QuestTileProbability(n):0.###}  ");
                    Plugin.Log.LogInfo($"[Config] ACTIVE quest cfg '{c.name}' " +
                                       $"exponent={c.ExponentialQuestDifficultyFactor:0.###} " +
                                       $"difficultyMult={c.GlobalQuestDifficultyMultiplier:0.###}");
                    Plugin.Log.LogInfo($"[Config] questTileProbability (activeQuests:p) -> {line}");
                }
            }

            json.Append("  \"questConfigurations\": [\n")
                .Append(string.Join(",\n", rows.ToArray()))
                .Append("\n  ],\n");
        }

        private static T GetPrivate<T>(object target, string fieldName, T fallback)
        {
            try
            {
                var field = AccessTools.Field(target.GetType(), fieldName);
                if (field == null) return fallback;
                var value = field.GetValue(target);
                return value is T t ? t : fallback;
            }
            catch
            {
                return fallback;
            }
        }

        private static string F(float value)
        {
            if (float.IsPositiveInfinity(value)) return "\"Infinity\"";
            if (float.IsNegativeInfinity(value)) return "\"-Infinity\"";
            if (float.IsNaN(value)) return "\"NaN\"";
            return value.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
