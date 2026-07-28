using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Dorfromantik;
using HarmonyLib;
using UnityEngine;

namespace DorfromantikAP
{
    /// <summary>
    /// Dumps the Quest definitions and GroupType metadata.
    ///
    /// Together with element_yield.json this completes the logic inputs: a quest's
    /// effective target at difficulty level L is
    ///     targetValue + DifficultyIncrease(conditionIndex, L)
    /// and the tiles needed to satisfy it is roughly
    ///     ceil(effectiveTarget / yieldPerTile)
    /// where yieldPerTile comes from the element table for CountElements quests, or is
    /// simply 1 for CountSegments quests (water and train).
    ///
    /// Also records GroupType.hybridSegmentVariants, which settles which terrains have
    /// dual-terrain edge segments.
    /// </summary>
    internal static class QuestDumper
    {
        internal static bool HasDumped { get; private set; }

        [HarmonyPatch]
        internal static class Trigger
        {
            [HarmonyPostfix]
            [HarmonyPatch(typeof(TileStack), nameof(TileStack.Setup))]
            private static void TileStack_Setup()
            {
                if (!Plugin.DumpQuests.Value) return;
                TryDump();
            }
        }

        internal static void TryDump()
        {
            if (HasDumped) return;

            try
            {
                var quests = Resources.FindObjectsOfTypeAll<Quest>();
                var groupTypes = Resources.FindObjectsOfTypeAll<GroupType>();

                if (quests == null || quests.Length == 0)
                {
                    Plugin.Log.LogInfo("[Quests] Quest assets not loaded yet.");
                    return;
                }

                var json = new StringBuilder();
                json.Append("{\n");
                json.Append("  \"gameVersion\": ").Append(Json.Quote(Application.version)).Append(",\n");
                json.Append("  \"questCount\": ").Append(quests.Length).Append(",\n");

                json.Append("  \"quests\": [\n");
                WriteQuests(json, quests);
                json.Append("  ],\n");

                json.Append("  \"groupTypes\": [\n");
                WriteGroupTypes(json, groupTypes);
                json.Append("  ]\n");

                json.Append("}\n");

                var dir = Path.GetDirectoryName(typeof(QuestDumper).Assembly.Location);
                var path = Path.Combine(string.IsNullOrEmpty(dir) ? BepInEx.Paths.PluginPath : dir,
                    "quest_dump.json");
                File.WriteAllText(path, json.ToString(), new UTF8Encoding(false));

                Plugin.Log.LogInfo($"[Quests] Wrote {quests.Length} quest(s) and " +
                                   $"{groupTypes?.Length ?? 0} group type(s) to: {path}");
                HasDumped = true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Quests] dump failed: {e}");
                HasDumped = true;
            }
        }

        private static void WriteQuests(StringBuilder json, Quest[] quests)
        {
            var rows = new List<string>();

            foreach (var quest in quests)
            {
                if (quest == null) continue;

                var sb = new StringBuilder();
                sb.Append("    {");
                sb.Append("\"id\": ").Append(Json.Quote(quest.id.ToString()));
                sb.Append(", \"stringId\": ").Append(Json.Quote(quest.stringId));
                sb.Append(", \"probability\": ").Append(F(quest.Probability));
                sb.Append(", \"tileReward\": ").Append(quest.tileReward);
                sb.Append(", \"displayType\": ").Append(Json.Quote(quest.displayType.ToString()));
                sb.Append(", \"countsTowardsQuestLimit\": ").Append(quest.countsTowardsQuestLimit ? "true" : "false");
                sb.Append(", \"lockQuestProbability\": ").Append(F(quest.lockQuestProbability));
                sb.Append(", \"groupType\": ")
                  .Append(quest.groupType != null ? Json.Quote(quest.groupType.id.ToString()) : "null");

                sb.Append(", \"conditions\": [");
                if (quest.conditions != null)
                {
                    for (var i = 0; i < quest.conditions.Count; i++)
                    {
                        var c = quest.conditions[i];
                        if (i > 0) sb.Append(", ");
                        sb.Append("{\"index\": ").Append(i);
                        sb.Append(", \"conditionType\": ").Append(Json.Quote(c.conditionType.ToString()));
                        sb.Append(", \"equalityComparer\": ").Append(Json.Quote(c.equalityComparer.ToString()));
                        sb.Append(", \"targetValue\": ").Append(c.targetValue);
                        sb.Append(", \"groupType\": ")
                          .Append(c.groupType != null ? Json.Quote(c.groupType.id.ToString()) : "null");
                        sb.Append(", \"elementType\": ")
                          .Append(c.elementType != null ? Json.Quote(c.elementType.name) : "null");
                        sb.Append("}");
                    }
                }
                sb.Append("]");

                sb.Append(", \"difficultyIncreases\": [");
                if (quest.difficultyIncreases != null)
                {
                    for (var i = 0; i < quest.difficultyIncreases.Count; i++)
                    {
                        var d = quest.difficultyIncreases[i];
                        if (i > 0) sb.Append(", ");
                        sb.Append("{\"targetCondition\": ").Append(d.targetCondition);
                        sb.Append(", \"levelsNeededPerIncrease\": ").Append(d.levelsNeededPerIncrease);
                        sb.Append(", \"targetValueIncrease\": ").Append(F(d.targetValueIncrease));
                        sb.Append("}");
                    }
                }
                sb.Append("]}");

                rows.Add(sb.ToString());

                var first = quest.conditions != null && quest.conditions.Count > 0 ? quest.conditions[0] : null;
                Plugin.Log.LogInfo(
                    $"[Quests] {quest.id,-24} display={quest.displayType,-6} tiles={quest.tileReward} " +
                    $"target={(first != null ? first.targetValue.ToString() : "-")} " +
                    $"cmp={(first != null ? first.equalityComparer.ToString() : "-")} " +
                    $"type={(first != null ? first.conditionType.ToString() : "-")}");
            }

            json.Append(string.Join(",\n", rows.ToArray())).Append("\n");
        }

        private static void WriteGroupTypes(StringBuilder json, GroupType[] groupTypes)
        {
            var rows = new List<string>();
            if (groupTypes != null)
            {
                foreach (var g in groupTypes)
                {
                    if (g == null) continue;

                    var sb = new StringBuilder();
                    sb.Append("    {");
                    sb.Append("\"id\": ").Append(Json.Quote(g.id.ToString()));
                    sb.Append(", \"customRuleType\": ").Append(Json.Quote(g.customRuleType.ToString()));
                    sb.Append(", \"constraining\": ").Append(g.constraining ? "true" : "false");
                    sb.Append(", \"primaryElementType\": ")
                      .Append(g.primaryElementType != null ? Json.Quote(g.primaryElementType.name) : "null");

                    sb.Append(", \"hybridSegmentVariants\": [");
                    if (g.hybridSegmentVariants != null)
                    {
                        for (var i = 0; i < g.hybridSegmentVariants.Count; i++)
                        {
                            var h = g.hybridSegmentVariants[i];
                            if (i > 0) sb.Append(", ");
                            sb.Append("{\"originalType\": ")
                              .Append(h.originalType != null ? Json.Quote(h.originalType.id.ToString()) : "null");
                            sb.Append(", \"hybridType\": ")
                              .Append(h.hybridType != null ? Json.Quote(h.hybridType.id.ToString()) : "null");
                            sb.Append(", \"hybridProbability\": ").Append(F(h.hybridProbability));
                            sb.Append("}");
                        }
                    }
                    sb.Append("]}");
                    rows.Add(sb.ToString());

                    Plugin.Log.LogInfo(
                        $"[Quests] group {g.id,-12} rule={g.customRuleType,-24} " +
                        $"constraining={g.constraining} " +
                        $"hybrids={(g.hybridSegmentVariants != null ? g.hybridSegmentVariants.Count : 0)}");
                }
            }
            json.Append(string.Join(",\n", rows.ToArray())).Append("\n");
        }

        private static string F(float value)
        {
            return value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
