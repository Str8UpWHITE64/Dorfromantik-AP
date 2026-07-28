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
    /// Dumps the quest-tile pool: which prefabs exist, what terrain they carry, which
    /// quests each can host, and how the weighted selection is structured.
    ///
    /// This is the missing input for deterministic logic. Quest tiles are authored
    /// prefabs (Object.Instantiate, not generated), so they bring their own terrain onto
    /// the board regardless of the player's deck. A village quest tile can seed village
    /// segments in a run holding no village tiles at all, which means logic cannot be
    /// written against deck contents alone.
    ///
    /// The pool is structured as:
    ///   QuestTileCollection (per GroupType, has defaultQuestOptions)
    ///     └─ QuestTileSubCollection (declares allSegmentTypes — the terrains it contains)
    ///          └─ QuestTileOption (a prefab + its questOptions + an optional unlockReward)
    ///
    /// QuestTileOption.Probability already returns 0 when its unlockReward is not
    /// Completed, so the game filters its own pool by unlock state. That is the seam for
    /// restricting the pool to terrain the player actually owns.
    /// </summary>
    internal static class QuestTileDumper
    {
        internal static bool HasDumped { get; private set; }

        [HarmonyPatch]
        internal static class Trigger
        {
            [HarmonyPostfix]
            [HarmonyPatch(typeof(TileStack), nameof(TileStack.Setup))]
            private static void TileStack_Setup()
            {
                if (!Plugin.DumpQuestTiles.Value) return;
                TryDump();
            }
        }

        internal static void TryDump()
        {
            if (HasDumped) return;

            try
            {
                QuestSystemConfiguration config = null;
                var managers = Resources.FindObjectsOfTypeAll<QuestManager>();
                if (managers != null && managers.Length > 0) config = managers[0].Configuration;

                if (config == null || config.questTileCollections == null)
                {
                    Plugin.Log.LogInfo("[QTiles] Quest tile collections not available yet.");
                    return;
                }

                var json = new StringBuilder();
                json.Append("{\n");
                json.Append("  \"gameVersion\": ").Append(Json.Quote(Application.version)).Append(",\n");
                json.Append("  \"collections\": [\n");

                var collectionRows = new List<string>();
                var totalOptions = 0;

                foreach (var collection in config.questTileCollections)
                {
                    if (collection == null) continue;

                    var sb = new StringBuilder();
                    sb.Append("    {");
                    sb.Append("\"groupType\": ")
                      .Append(collection.groupType != null
                          ? Json.Quote(collection.groupType.id.ToString()) : "null");
                    sb.Append(", \"rawProbability\": ").Append(F(collection.rawProbability));
                    sb.Append(", \"defaultQuestOptions\": ").Append(QuestIdArray(collection.defaultQuestOptions));

                    sb.Append(", \"subCollections\": [");
                    if (collection.subCollections != null)
                    {
                        for (var i = 0; i < collection.subCollections.Count; i++)
                        {
                            var sub = collection.subCollections[i];
                            if (sub == null) continue;
                            if (i > 0) sb.Append(", ");
                            totalOptions += WriteSubCollection(sb, sub, collection);
                        }
                    }
                    sb.Append("]}");
                    collectionRows.Add(sb.ToString());
                }

                json.Append(string.Join(",\n", collectionRows.ToArray()));
                json.Append("\n  ]\n}\n");

                var dir = Path.GetDirectoryName(typeof(QuestTileDumper).Assembly.Location);
                var path = Path.Combine(string.IsNullOrEmpty(dir) ? BepInEx.Paths.PluginPath : dir,
                    "quest_tiles.json");
                File.WriteAllText(path, json.ToString(), new UTF8Encoding(false));

                Plugin.Log.LogInfo($"[QTiles] Wrote {collectionRows.Count} collection(s) / " +
                                   $"{totalOptions} quest tile option(s) to: {path}");
                HasDumped = true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[QTiles] dump failed: {e}");
                HasDumped = true;
            }
        }

        private static int WriteSubCollection(
            StringBuilder sb, QuestTileSubCollection sub, QuestTileCollection parent)
        {
            sb.Append("{");
            sb.Append("\"name\": ").Append(Json.Quote(sub.name));
            sb.Append(", \"groupType\": ")
              .Append(sub.groupType != null ? Json.Quote(sub.groupType.id.ToString()) : "null");
            sb.Append(", \"occupiedEdges\": ").Append(sub.occupiedEdges);
            sb.Append(", \"rawProbability\": ").Append(F(sub.subCollectionRawProbability));

            // The declared terrain content of every tile in this sub-collection. This is
            // the field to filter on when restricting the pool to owned terrain.
            sb.Append(", \"allSegmentTypes\": [");
            if (sub.allSegmentTypes != null)
            {
                for (var i = 0; i < sub.allSegmentTypes.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(Json.Quote(sub.allSegmentTypes[i].ToString()));
                }
            }
            sb.Append("]");

            var count = 0;
            sb.Append(", \"tiles\": [");
            if (sub.questTiles != null)
            {
                for (var i = 0; i < sub.questTiles.Count; i++)
                {
                    var option = sub.questTiles[i];
                    if (option == null) continue;
                    if (count > 0) sb.Append(", ");
                    WriteOption(sb, option, parent);
                    count++;
                }
            }
            sb.Append("]}");
            return count;
        }

        private static void WriteOption(
            StringBuilder sb, QuestTileOption option, QuestTileCollection parent)
        {
            sb.Append("{");
            sb.Append("\"prefab\": ")
              .Append(option.questTile != null ? Json.Quote(option.questTile.name) : "null");
            sb.Append(", \"rawProbability\": ").Append(F(option.probability));
            sb.Append(", \"unlockReward\": ")
              .Append(option.unlockReward != null ? Json.Quote(option.unlockReward.id) : "null");

            // questOptions overrides the collection's defaultQuestOptions when non-empty.
            var hasOwn = option.questOptions != null && option.questOptions.Count > 0;
            sb.Append(", \"questOptions\": ")
              .Append(QuestIdArray(hasOwn ? option.questOptions : parent.defaultQuestOptions));
            sb.Append(", \"usesDefaultQuests\": ").Append(hasOwn ? "false" : "true");

            var questTile = option.questTile != null ? option.questTile.GetComponent<QuestTile>() : null;
            sb.Append(", \"questTileId\": ")
              .Append(questTile != null ? Json.Quote(questTile.id.ToString()) : "null");
            sb.Append(", \"minTargetCount\": ").Append(questTile != null ? questTile.minTargetCount : -1);

            // Actual terrain on the prefab, with element yields — the quest tile seeds its
            // own group, so logic needs questTileYield + deckYield >= target.
            sb.Append(", \"segments\": [");
            if (option.questTile != null)
            {
                var segments = option.questTile.GetComponentsInChildren<ElementGroupSegment>(true);
                var first = true;
                foreach (var seg in segments)
                {
                    if (seg == null || seg.GroupType == null || seg.SegmentType == null) continue;
                    if (!first) sb.Append(", ");
                    first = false;

                    var counts = ElementYieldDumper.CountElements(seg);
                    var primaryName = seg.GroupType.primaryElementType != null
                        ? seg.GroupType.primaryElementType.name : null;
                    var primary = 0;
                    if (primaryName != null) counts.TryGetValue(primaryName, out primary);

                    sb.Append("{\"groupType\": ").Append(Json.Quote(seg.GroupType.id.ToString()));
                    sb.Append(", \"segmentType\": ").Append(Json.Quote(seg.SegmentType.id.ToString()));
                    sb.Append(", \"primaryElementCount\": ").Append(primary);
                    sb.Append("}");
                }
            }
            sb.Append("]}");
        }

        private static string QuestIdArray(List<Quest> quests)
        {
            if (quests == null || quests.Count == 0) return "[]";

            var sb = new StringBuilder("[");
            for (var i = 0; i < quests.Count; i++)
            {
                if (quests[i] == null) continue;
                if (i > 0) sb.Append(", ");
                sb.Append(Json.Quote(quests[i].id.ToString()));
            }
            sb.Append("]");
            return sb.ToString();
        }

        private static string F(float value)
        {
            return value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
