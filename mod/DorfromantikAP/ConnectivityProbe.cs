using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Dorfromantik;
using HarmonyLib;
using UnityEngine;

namespace DorfromantikAP
{
    /// <summary>
    /// Measures the connectivity factor: of all the elements of a terrain that reached the
    /// board, what fraction ended up in a single connected group?
    ///
    /// This is the missing term in the logic rule. The deck yield sweep tells us how much
    /// of a terrain a run contains, but a quest needs the elements joined into ONE group,
    /// and a deck total is an upper bound assuming perfect connection. Measuring
    /// largest-group / total-on-board at the end of a real run gives the real ratio.
    ///
    /// Measured from actual play rather than simulated, so it reflects how a person
    /// actually places tiles. Every run appends a row to connectivity_samples.csv, so the
    /// data accumulates across sessions.
    ///
    /// Note this is a per-terrain ratio, not per-quest: a quest only needs to beat its
    /// target, not consume the whole board. The ratio tells us how much of the deck's
    /// supply is realistically reachable for one group.
    /// </summary>
    [HarmonyPatch]
    internal static class ConnectivityProbe
    {
        // GetGroupsByType indexes allGroups directly and throws on an absent type, so read
        // the dictionary itself and enumerate what is actually present.
        private static readonly FieldInfo AllGroupsField =
            AccessTools.Field(typeof(ElementGroupManager), "allGroups");

        [HarmonyPostfix]
        [HarmonyPatch(typeof(RewardSystem), nameof(RewardSystem.GameOver))]
        private static void RewardSystem_GameOver(RewardSystem __instance)
        {
            if (!Plugin.ApModeEnabled.Value) return;
            if (!Plugin.MeasureConnectivity.Value) return;
            Measure(__instance, "end");
        }

        /// <summary>
        /// Samples connectivity partway through a run, so a single long auto-played run
        /// yields the whole board-size curve instead of needing one restart per deck size.
        ///
        /// Not identical to running separate decks of each size — the board shape differs
        /// when more tiles are still coming — but it directly answers the question that
        /// matters: how does the largest achievable group grow as the board grows?
        /// </summary>
        [HarmonyPostfix]
        [HarmonyPatch(typeof(RewardSystem), nameof(RewardSystem.AddTilePlacementScore))]
        private static void RewardSystem_AddTilePlacementScore(RewardSystem __instance)
        {
            if (!Plugin.ApModeEnabled.Value) return;
            if (!Plugin.MeasureConnectivity.Value) return;

            var interval = Plugin.ConnectivitySampleInterval.Value;
            if (interval <= 0) return;
            if (__instance.PlacedTileCount <= 0) return;
            if (__instance.PlacedTileCount % interval != 0) return;

            Measure(__instance, "mid");
        }

        private static void Measure(RewardSystem rewardSystem, string phase)
        {
            try
            {
                var manager = FindManagerWithGroups();
                if (manager == null)
                {
                    Plugin.Log.LogInfo("[Conn] No ElementGroupManager with groups found.");
                    return;
                }

                if (!(AllGroupsField?.GetValue(manager) is System.Collections.IDictionary allGroups))
                {
                    Plugin.Log.LogWarning("[Conn] Could not read ElementGroupManager.allGroups.");
                    return;
                }

                var rows = new List<string>();

                var onBoard = CountFromPlacedTiles(out var placedTiles);

                foreach (System.Collections.DictionaryEntry entry in allGroups)
                {
                    var groupType = entry.Key as GroupType;
                    var groups = entry.Value as IEnumerable<ElementGroup>;
                    if (groupType == null || groups == null) continue;

                    var primaryType = groupType.primaryElementType;
                    if (primaryType == null) continue;

                    var total = 0;
                    var largest = 0;
                    var groupCount = 0;

                    foreach (var group in groups)
                    {
                        // Counted from the group's own segments rather than from
                        // ElementGroup.Elements: that dictionary was measured inflating by
                        // ~2x against a direct tile count, so it cannot be trusted for
                        // either the group size or the total.
                        var size = GroupSize(group, primaryType);
                        if (size <= 0) continue;

                        groupCount++;
                        total += size;
                        if (size > largest) largest = size;
                    }

                    if (total == 0) continue;

                    // Denominator is the independent count from placed tiles where possible;
                    // it is the figure that reconciles with the deck-yield sampler.
                    var denominator = onBoard.TryGetValue(groupType.id, out var direct) && direct > 0
                        ? direct
                        : total;

                    var ratio = (float)largest / denominator;
                    Plugin.Log.LogInfo(
                        $"[Conn:{phase}] {groupType.id,-12} placed={rewardSystem.PlacedTileCount,-4} " +
                        $"groups={groupCount,-3} onBoard={denominator,-5} (groupSum={total,-5}) " +
                        $"largest={largest,-5} ratio={ratio:0.00}");

                    rows.Add(string.Join(",", new[]
                    {
                        Csv(Plugin.TestInventory.Value),
                        phase,
                        groupType.id.ToString(),
                        groupCount.ToString(CultureInfo.InvariantCulture),
                        denominator.ToString(CultureInfo.InvariantCulture),
                        total.ToString(CultureInfo.InvariantCulture),
                        largest.ToString(CultureInfo.InvariantCulture),
                        ratio.ToString("0.####", CultureInfo.InvariantCulture),
                        placedTiles.ToString(CultureInfo.InvariantCulture),
                        rewardSystem.PlacedTileCount.ToString(CultureInfo.InvariantCulture),
                        rewardSystem.Score.ToString(CultureInfo.InvariantCulture),
                        rewardSystem.QuestFulfilledCount.ToString(CultureInfo.InvariantCulture),
                        rewardSystem.QuestFailedCount.ToString(CultureInfo.InvariantCulture),
                        Plugin.AutoPlay.Value ? (Plugin.AutoPlaySmart.Value ? "auto-smart" : "auto-random") : "manual"
                    }));
                }

                if (rows.Count > 0) AppendCsv(rows);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Conn] measurement failed: {e}");
            }
        }

        /// <summary>
        /// Size of one group, counted from its own segments. ElementGroup.Elements measured
        /// ~2x high against a direct tile count, so it is not used for either the numerator
        /// or the denominator.
        /// </summary>
        private static int GroupSize(ElementGroup group, ElementType primaryType)
        {
            if (group?.Segments == null || primaryType == null) return 0;

            var size = 0;
            foreach (var seg in group.Segments)
            {
                if (seg == null) continue;
                var counts = ElementYieldDumper.CountElements(seg);
                if (counts.TryGetValue(primaryType.name, out var primary)) size += primary;
            }
            return size;
        }

        /// <summary>
        /// Authoritative count of what is on the board, taken straight from placed tiles.
        /// This is the figure that reconciles with the deck-yield sampler, so it is used as
        /// the connectivity denominator.
        /// </summary>
        private static Dictionary<GroupTypeId, int> CountFromPlacedTiles(out int placedTiles)
        {
            var direct = new Dictionary<GroupTypeId, int>();
            placedTiles = 0;

            try
            {
                foreach (var tile in Resources.FindObjectsOfTypeAll<Tile>())
                {
                    if (tile == null || tile.State != TileState.placed) continue;
                    placedTiles++;

                    foreach (var seg in tile.GetComponentsInChildren<ElementGroupSegment>(true))
                    {
                        if (seg?.GroupType?.primaryElementType == null) continue;

                        var counts = ElementYieldDumper.CountElements(seg);
                        if (!counts.TryGetValue(seg.GroupType.primaryElementType.name, out var primary)) continue;

                        var id = seg.GroupType.id;
                        direct[id] = direct.TryGetValue(id, out var d) ? d + primary : primary;
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Conn] placed-tile count failed: {e}");
            }

            return direct;
        }

        private static ElementGroupManager FindManagerWithGroups()
        {
            var managers = Resources.FindObjectsOfTypeAll<ElementGroupManager>();
            if (managers == null) return null;

            ElementGroupManager fallback = null;
            foreach (var manager in managers)
            {
                if (manager == null) continue;
                fallback = fallback ?? manager;

                if (AllGroupsField?.GetValue(manager) is System.Collections.IDictionary dict && dict.Count > 0)
                    return manager;
            }
            return fallback;
        }

        private static void AppendCsv(List<string> rows)
        {
            try
            {
                var dir = Path.GetDirectoryName(typeof(ConnectivityProbe).Assembly.Location);
                var path = Path.Combine(string.IsNullOrEmpty(dir) ? BepInEx.Paths.PluginPath : dir,
                    "connectivity_samples.csv");

                const string header = "inventory,phase,terrain,groups,onBoard,groupSum,largestGroup," +
                                      "ratio,boardTiles,placedTiles,score,questsDone,questsFailed,mode";

                // The header is only written for a new file, so adding a column would
                // otherwise leave new rows misaligned under a stale header — which already
                // happened once and silently corrupted a run's worth of data. If the
                // existing header differs, archive it and start a clean file.
                if (File.Exists(path))
                {
                    string existing = null;
                    using (var reader = new StreamReader(path)) existing = reader.ReadLine();

                    if (!string.Equals(existing, header, StringComparison.Ordinal))
                    {
                        var archive = path + ".oldschema.bak";
                        File.Delete(archive);
                        File.Move(path, archive);
                        Plugin.Log.LogWarning($"[Conn] CSV schema changed; archived previous file to {archive}");
                    }
                }

                var sb = new StringBuilder();
                if (!File.Exists(path)) sb.AppendLine(header);

                foreach (var row in rows) sb.AppendLine(row);
                File.AppendAllText(path, sb.ToString(), new UTF8Encoding(false));

                Plugin.Log.LogInfo($"[Conn] Appended {rows.Count} row(s) to {path}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Conn] could not write CSV: {e}");
            }
        }

        private static string Csv(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
    }
}
