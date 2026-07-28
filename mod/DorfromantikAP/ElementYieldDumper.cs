using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Dorfromantik;
using HarmonyLib;
using UnityEngine;

namespace DorfromantikAP
{
    /// <summary>
    /// Builds the element-yield table: for every (GroupType, SegmentType) pair, how many
    /// countable Elements the segment contributes.
    ///
    /// This is the input Archipelago logic needs. Quests count either Elements (trees,
    /// houses, fields — <see cref="QuestConditionType.CountElements"/>) or Segments
    /// (water, train — CountSegments), so "can this deck satisfy a Village 12+ quest?"
    /// reduces to arithmetic once these yields are known.
    ///
    /// Yields are deterministic: ElementGroupSegmentCreator maps each
    /// (GroupTypeId, SegmentTypeId) to exactly one prefab, not a list of variants. So we
    /// enumerate the prefab library directly rather than sampling generated tiles.
    /// </summary>
    internal static class ElementYieldDumper
    {
        internal static bool HasDumped { get; private set; }

        private static readonly FieldInfo AllSegmentsField =
            AccessTools.Field(typeof(ElementGroupSegmentCreator), "allElementGroupSegments");

        [HarmonyPatch]
        internal static class Trigger
        {
            // TileStack.Setup runs when a run begins, by which point the tile system and
            // its ScriptableObjects are certainly loaded.
            [HarmonyPostfix]
            [HarmonyPatch(typeof(TileStack), nameof(TileStack.Setup))]
            private static void TileStack_Setup()
            {
                if (!Plugin.DumpElementYield.Value) return;
                TryDump();
            }
        }

        internal static void TryDump()
        {
            if (HasDumped) return;

            try
            {
                var creators = Resources.FindObjectsOfTypeAll<ElementGroupSegmentCreator>();
                if (creators == null || creators.Length == 0)
                {
                    Plugin.Log.LogInfo("[Yield] ElementGroupSegmentCreator not loaded yet.");
                    return;
                }

                List<ElementGroupSegment> prefabs = null;
                foreach (var creator in creators)
                {
                    if (AllSegmentsField?.GetValue(creator) is List<ElementGroupSegment> list && list.Count > 0)
                    {
                        prefabs = list;
                        break;
                    }
                }

                if (prefabs == null)
                {
                    Plugin.Log.LogWarning("[Yield] No populated allElementGroupSegments list found.");
                    return;
                }

                var rows = new List<string>();
                var summary = new Dictionary<string, int>();

                foreach (var prefab in prefabs)
                {
                    if (prefab == null || prefab.GroupType == null || prefab.SegmentType == null) continue;

                    var counts = CountElements(prefab);
                    var total = 0;
                    foreach (var kv in counts) total += kv.Value;

                    var groupId = prefab.GroupType.id;
                    var segId = prefab.SegmentType.id;
                    var edges = prefab.SegmentType.edges;

                    // The count that logic actually cares about: quests target a specific
                    // ElementType, normally the group's primary one (houses, trees, fields).
                    var primaryName = prefab.GroupType.primaryElementType != null
                        ? prefab.GroupType.primaryElementType.name : null;
                    var primaryCount = 0;
                    if (primaryName != null) counts.TryGetValue(primaryName, out primaryCount);

                    summary[$"{groupId}"] = summary.TryGetValue($"{groupId}", out var s) ? s + 1 : 1;

                    var sb = new StringBuilder();
                    sb.Append("    {");
                    sb.Append("\"groupType\": ").Append(Json.Quote(groupId.ToString()));
                    sb.Append(", \"segmentType\": ").Append(Json.Quote(segId.ToString()));
                    sb.Append(", \"edgeCount\": ").Append(edges?.Count ?? -1);
                    sb.Append(", \"edges\": [").Append(edges != null ? string.Join(",", edges.ConvertAll(e => e.ToString()).ToArray()) : "").Append("]");
                    sb.Append(", \"primaryElementType\": ")
                      .Append(prefab.GroupType.primaryElementType != null
                          ? Json.Quote(prefab.GroupType.primaryElementType.name) : "null");
                    sb.Append(", \"customRuleType\": ").Append(Json.Quote(prefab.GroupType.customRuleType.ToString()));
                    sb.Append(", \"primaryElementCount\": ").Append(primaryCount);
                    sb.Append(", \"totalElements\": ").Append(total);
                    sb.Append(", \"elementsByType\": {");
                    var first = true;
                    foreach (var kv in counts)
                    {
                        if (!first) sb.Append(", ");
                        sb.Append(Json.Quote(kv.Key)).Append(": ").Append(kv.Value);
                        first = false;
                    }
                    sb.Append("}}");
                    rows.Add(sb.ToString());

                    Plugin.Log.LogInfo(
                        $"[Yield] {groupId,-12} {segId,-20} edges={edges?.Count ?? -1} " +
                        $"primary({primaryName ?? "-"})={primaryCount} total={total}");
                }

                var json = new StringBuilder();
                json.Append("{\n");
                json.Append("  \"gameVersion\": ").Append(Json.Quote(Application.version)).Append(",\n");
                json.Append("  \"segmentPrefabCount\": ").Append(rows.Count).Append(",\n");
                json.Append("  \"segments\": [\n");
                json.Append(string.Join(",\n", rows.ToArray()));
                json.Append("\n  ]\n}\n");

                var dir = Path.GetDirectoryName(typeof(ElementYieldDumper).Assembly.Location);
                var path = Path.Combine(string.IsNullOrEmpty(dir) ? BepInEx.Paths.PluginPath : dir,
                    "element_yield.json");
                File.WriteAllText(path, json.ToString(), new UTF8Encoding(false));

                Plugin.Log.LogInfo($"[Yield] Wrote {rows.Count} segment prefab entries to: {path}");
                HasDumped = true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Yield] dump failed: {e}");
                HasDumped = true;
            }
        }

        /// <summary>
        /// Mirrors ElementGroupSegment.SetupElements, which counts TWO sources:
        ///   1. Element components in children, minus DecorationElement
        ///   2. allInstanceableElements (InstanceableVisual) — GPU-instanced visuals
        ///
        /// Source 2 is essential: village houses and forest trees are instanced, not real
        /// GameObjects, so counting only source 1 reports zero for those terrains.
        /// </summary>
        internal static Dictionary<string, int> CountElements(ElementGroupSegment prefab)
        {
            var counts = new Dictionary<string, int>();

            foreach (var element in prefab.GetComponentsInChildren<Element>(includeInactive: true))
            {
                if (element is DecorationElement) continue;
                Add(counts, element.ElementType != null ? element.ElementType.name : "<null>");
            }

            // AllElementData is [SerializeField], so it is populated on the prefab itself.
            var instanced = prefab.AllElementData;
            if (instanced != null)
            {
                foreach (var visual in instanced)
                {
                    if (visual == null) continue;
                    Add(counts, visual.ElementType != null ? visual.ElementType.name : "<null>");
                }
            }

            return counts;
        }

        private static void Add(Dictionary<string, int> counts, string key)
        {
            counts[key] = counts.TryGetValue(key, out var c) ? c + 1 : 1;
        }
    }

    internal static class Json
    {
        internal static string Quote(string value)
        {
            if (value == null) return "null";
            var sb = new StringBuilder(value.Length + 2);
            sb.Append('"');
            foreach (var c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
