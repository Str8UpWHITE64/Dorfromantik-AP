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
    /// Measures what an inventory can actually produce, by simulating whole decks.
    ///
    /// With vanilla generation restricted to owned terrain, tile composition is random, so
    /// Archipelago logic has to reason about expected yields. This samples many complete
    /// decks per inventory and reports, per terrain, the total primary elements a deck
    /// contains — min, p10, median, mean, p90, max — plus how often the terrain appears at
    /// all. Sweeping several inventories shows where a low-weight terrain stops being
    /// reliably usable, which is the constant the logic rule needs.
    ///
    /// Caveat when reading the output: a deck total is an UPPER BOUND on what can go into
    /// one quest group. It assumes every segment of that terrain can be joined into a
    /// single group, which good play approaches but rarely achieves.
    ///
    /// Opt-in, and run before any real tiles are drawn. Generator counters are saved and
    /// restored, and the run's real weights are re-applied afterwards, so sampling cannot
    /// disturb the actual run.
    /// </summary>
    internal static class DeckYieldSampler
    {
        internal static bool HasSampled { get; private set; }

        [HarmonyPatch]
        internal static class Trigger
        {
            [HarmonyPostfix]
            [HarmonyPatch(typeof(TileStack), nameof(TileStack.Setup))]
            private static void TileStack_Setup(TileStack __instance)
            {
                if (!Plugin.ApModeEnabled.Value) return;
                if (!Plugin.SampleDeckYield.Value) return;
                Run(__instance);
            }
        }

        private static void Run(TileStack tileStack)
        {
            if (HasSampled) return;
            HasSampled = true;

            var generator = ApModeInitializer.GetGenerator(tileStack);
            if (generator == null)
            {
                Plugin.Log.LogWarning("[Sample] Could not reach TileStack.tileGenerator.");
                return;
            }

            var specs = BuildSweepList();
            if (specs.Count == 0)
            {
                Plugin.Log.LogWarning("[Sample] No inventories to sample.");
                return;
            }

            // Sampling must be invisible to the run.
            var savedTiles = generator.GeneratedTileCount;
            var savedQuests = generator.GeneratedQuestCount;
            var deckCount = Mathf.Clamp(Plugin.SampleDeckCount.Value, 1, 2000);

            var json = new StringBuilder();
            json.Append("{\n  \"deckCount\": ").Append(deckCount).Append(",\n  \"inventories\": [\n");
            var blocks = new List<string>();

            try
            {
                Plugin.Log.LogInfo($"[Sample] Sweeping {specs.Count} inventory/inventories " +
                                   $"x {deckCount} decks each. Totals are per DECK.");

                foreach (var raw in specs)
                {
                    var spec = ApDeck.Parse(raw);
                    if (spec.OrdinaryTiles <= 0 || spec.Weights.Count == 0)
                    {
                        Plugin.Log.LogWarning($"[Sample] Skipping '{raw}' (no ordinary tiles or no terrain).");
                        continue;
                    }

                    if (!ApModeInitializer.ApplyTerrainWeights(generator, spec.Weights)) continue;

                    var block = SampleOne(generator, raw, spec, deckCount);
                    if (block != null) blocks.Add(block);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Sample] failed: {e}");
            }
            finally
            {
                // Put the run back exactly as it was.
                ApModeInitializer.ApplyTerrainWeights(generator, ApDeck.Current.Weights);
                generator.SetGeneratedTileCount(savedTiles, savedQuests);
                Randomizer.RandomizeSeed();
            }

            json.Append(string.Join(",\n", blocks.ToArray())).Append("\n  ]\n}\n");
            WriteJson(json.ToString());
        }

        private static List<string> BuildSweepList()
        {
            var result = new List<string>();
            var configured = Plugin.SampleInventories.Value;

            if (string.IsNullOrEmpty(configured))
            {
                result.Add(Plugin.TestInventory.Value);
                return result;
            }

            foreach (var part in configured.Split(';'))
            {
                var trimmed = part.Trim();
                if (trimmed.Length > 0) result.Add(trimmed);
            }
            return result;
        }

        private static string SampleOne(
            TileGenerator generator, string raw, InventorySpec spec, int deckCount)
        {
            var deckSize = spec.OrdinaryTiles;
            var totals = new Dictionary<GroupTypeId, List<int>>();
            var tilesContaining = new Dictionary<GroupTypeId, int>();
            var totalTiles = 0;

            for (var d = 0; d < deckCount; d++)
            {
                var deckTotal = new Dictionary<GroupTypeId, int>();

                for (var t = 0; t < deckSize; t++)
                {
                    // 0f forces an ordinary tile: quest tiles are scheduled separately and
                    // are not part of the terrain budget.
                    var tile = generator.GenerateTile(null, 0f);
                    if (tile == null) continue;
                    totalTiles++;

                    var seen = new HashSet<GroupTypeId>();
                    foreach (var seg in tile.GetComponentsInChildren<ElementGroupSegment>(true))
                    {
                        if (seg?.GroupType == null) continue;

                        var id = seg.GroupType.id;
                        var primaryName = seg.GroupType.primaryElementType != null
                            ? seg.GroupType.primaryElementType.name : null;

                        var counts = ElementYieldDumper.CountElements(seg);
                        var primary = 0;
                        if (primaryName != null) counts.TryGetValue(primaryName, out primary);

                        deckTotal[id] = deckTotal.TryGetValue(id, out var dt) ? dt + primary : primary;
                        seen.Add(id);
                    }

                    foreach (var id in seen)
                        tilesContaining[id] = tilesContaining.TryGetValue(id, out var c) ? c + 1 : 1;

                    tile.DestroyTile();
                }

                foreach (var kv in deckTotal)
                {
                    if (!totals.TryGetValue(kv.Key, out var list))
                    {
                        list = new List<int>();
                        totals[kv.Key] = list;
                    }
                    list.Add(kv.Value);
                }
            }

            Plugin.Log.LogInfo($"[Sample] --- '{raw}' ({deckSize} ordinary tiles) ---");

            var rows = new List<string>();
            foreach (var kv in spec.Weights)
            {
                if (!totals.TryGetValue(kv.Key, out var list) || list.Count == 0)
                {
                    Plugin.Log.LogInfo($"[Sample] {kv.Key,-12} never appeared.");
                    continue;
                }

                list.Sort();
                var min = list[0];
                var max = list[list.Count - 1];
                var median = list[list.Count / 2];
                var p10 = list[(int)(list.Count * 0.10f)];
                var p90 = list[(int)(list.Count * 0.90f)];

                long sum = 0;
                foreach (var v in list) sum += v;
                var mean = (float)sum / list.Count;

                tilesContaining.TryGetValue(kv.Key, out var containing);
                var pctTiles = totalTiles > 0 ? containing * 100f / totalTiles : 0f;

                var totalWeight = 0;
                foreach (var w in spec.Weights) totalWeight += w.Value;
                var weightPct = totalWeight > 0 ? kv.Value * 100f / totalWeight : 0f;

                Plugin.Log.LogInfo(
                    $"[Sample] {kv.Key,-12} w={weightPct,3:0}% | min={min,-4} p10={p10,-4} " +
                    $"median={median,-4} mean={mean,-6:0.0} p90={p90,-4} max={max,-4} " +
                    $"| on {pctTiles:0}% of tiles");

                rows.Add($"      {{\"terrain\": {Json.Quote(kv.Key.ToString())}, " +
                         $"\"weightPct\": {N(weightPct)}, \"min\": {min}, \"p10\": {p10}, " +
                         $"\"median\": {median}, \"mean\": {N(mean)}, \"p90\": {p90}, " +
                         $"\"max\": {max}, \"pctTilesContaining\": {N(pctTiles)}}}");
            }

            return $"    {{\"inventory\": {Json.Quote(raw)}, \"ordinaryTiles\": {deckSize}, " +
                   $"\"questTiles\": {spec.QuestTiles}, \"terrains\": [\n" +
                   string.Join(",\n", rows.ToArray()) + "\n    ]}";
        }

        private static string N(float v)
        {
            return v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static void WriteJson(string json)
        {
            try
            {
                var dir = Path.GetDirectoryName(typeof(DeckYieldSampler).Assembly.Location);
                var path = Path.Combine(string.IsNullOrEmpty(dir) ? BepInEx.Paths.PluginPath : dir,
                    "deck_yield_sample.json");
                File.WriteAllText(path, json, new UTF8Encoding(false));
                Plugin.Log.LogInfo($"[Sample] Wrote {path}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Sample] could not write JSON: {e}");
            }
        }
    }
}
