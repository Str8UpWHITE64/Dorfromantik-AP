using System;
using System.Collections.Generic;
using System.Reflection;
using Dorfromantik;
using HarmonyLib;

namespace DorfromantikAP
{
    /// <summary>
    /// Configures a run from the Archipelago inventory: ordinary tile generation is
    /// restricted and weighted by owned terrain, and the quest-tile pool is limited to
    /// terrain the player actually holds.
    ///
    /// Modelled on CustomModeInitializer, the game's own supported path. Three details are
    /// copied deliberately:
    ///
    ///   1. Configurations are CLONED (Object.Instantiate). Both are shared
    ///      ScriptableObjects; mutating them in place would persist for the rest of the
    ///      process and leak into vanilla play after AP mode is switched off.
    ///
    ///   2. Terrain weights go through rawProbability + UpdateValues(), because
    ///      UpdateGlobalGroupTypeProbabilities normalises rawProbability into the
    ///      probabilityInPercent values the generator actually reads per segment.
    ///
    ///   3. A quest collection whose terrain is not owned gets rawProbability = 0 *and* is
    ///      added to ExcludeTypes. ExcludeTypes filters sub-collections inside
    ///      GetRandomQuestTile, but the collection is chosen first — without the zero
    ///      weight, SelectWeightedRandom could pick a collection whose sub-collections had
    ///      all been filtered away.
    ///
    /// Ordering matters: QuestManager.SetConfiguration calls Setup(), and Setup() resets
    /// excludedGroupTypes. ExcludeTypes must therefore run AFTER SetConfiguration.
    /// </summary>
    internal static class ApModeInitializer
    {
        private static readonly FieldInfo QuestManagerField =
            AccessTools.Field(typeof(TileStack), "questManager");
        private static readonly FieldInfo TileGeneratorField =
            AccessTools.Field(typeof(TileStack), "tileGenerator");

        private static QuestSystemConfiguration _originalQuestConfig;
        private static QuestSystemConfiguration _apQuestConfig;
        private static TileGenConfiguration _originalTileGen;
        private static TileGenConfiguration _apTileGen;

        internal static TileGenerator GetGenerator(TileStack tileStack)
        {
            return TileGeneratorField?.GetValue(tileStack) as TileGenerator;
        }

        /// <summary>
        /// Puts the game's own tile and quest settings back on a stack that was given the
        /// AP copies earlier this session, for when the randomizer is switched off.
        /// </summary>
        internal static void Restore(TileStack tileStack)
        {
            try
            {
                var restored = false;
                var generator = GetGenerator(tileStack);
                if (generator != null && _originalTileGen != null && generator.Configuration == _apTileGen)
                {
                    generator.SetConfiguration(_originalTileGen);
                    restored = true;
                }

                if (QuestManagerField?.GetValue(tileStack) is QuestManager qm
                    && _originalQuestConfig != null && qm.Configuration == _apQuestConfig)
                {
                    qm.SetConfiguration(_originalQuestConfig);
                    restored = true;
                }

                if (restored) Plugin.Log.LogInfo("[Gen] Restored the game's own tile and quest settings.");

                // Say which settings a vanilla run really got, so a leftover AP copy shows.
                var tileName = generator?.Configuration != null ? generator.Configuration.name : "none";
                var questName = (QuestManagerField?.GetValue(tileStack) as QuestManager)?.Configuration;
                Plugin.Log.LogInfo($"[Gen] Vanilla run: tile settings '{tileName}', quest settings " +
                                   $"'{(questName != null ? questName.name : "none")}'{(restored ? " (restored)" : "")}.");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Gen] Could not restore the game's own settings: {e}");
            }
        }

        internal static void Apply(TileStack tileStack, InventorySpec spec)
        {
            if (!ApMode.On) return;

            var generator = GetGenerator(tileStack);
            if (generator != null) ApplyTerrainWeights(generator, spec.Weights);

            GateQuestPool(tileStack, spec.Owned);
        }

        /// <summary>
        /// Drives ordinary tile generation from the inventory. Weight 0 means the terrain
        /// is never picked, so tiles stay varied but only contain owned terrain.
        /// Reusable so the yield sampler can sweep hypothetical inventories.
        /// </summary>
        internal static bool ApplyTerrainWeights(
            TileGenerator generator, Dictionary<GroupTypeId, int> terrainWeights)
        {
            if (generator == null) return false;

            if (terrainWeights == null || terrainWeights.Count == 0)
            {
                Plugin.Log.LogWarning("[Gen] No terrain weights; vanilla generation left in place.");
                return false;
            }

            try
            {
                if (_apTileGen == null)
                {
                    var current = generator.Configuration;
                    if (current == null) return false;

                    _originalTileGen = current;
                    _apTileGen = UnityEngine.Object.Instantiate(current);
                    _apTileGen.name = current.name + " (AP)";
                    UnityEngine.Object.DontDestroyOnLoad(_apTileGen);
                    Plugin.Log.LogInfo($"[Gen] Cloned '{current.name}' -> '{_apTileGen.name}'.");
                }

                var applied = new List<string>();
                foreach (var entry in _apTileGen.globalGroupTypeProbabilities)
                {
                    if (entry?.groupType == null) continue;

                    var weight = terrainWeights.TryGetValue(entry.groupType.id, out var w) ? w : 0;
                    entry.rawProbability = weight;
                    if (weight > 0) applied.Add($"{entry.groupType.id}={weight}");
                }

                _apTileGen.UpdateValues();
                generator.SetConfiguration(_apTileGen);

                Plugin.Log.LogInfo($"[Gen] Terrain weights: [{string.Join(", ", applied.ToArray())}] " +
                                   "(all others 0).");
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Gen] Failed to apply terrain weights: {e}");
                return false;
            }
        }

        private static void GateQuestPool(TileStack tileStack, HashSet<GroupTypeId> ownedTerrain)
        {
            if (!Plugin.GateQuestPool) return;

            try
            {
                if (!(QuestManagerField?.GetValue(tileStack) is QuestManager questManager))
                {
                    Plugin.Log.LogWarning("[Gate] Could not reach TileStack.questManager; " +
                                          "quest pool left ungated.");
                    return;
                }

                if (ownedTerrain == null || ownedTerrain.Count == 0)
                {
                    // Zeroing every collection would leave SelectWeightedRandom with nothing
                    // to choose from.
                    Plugin.Log.LogWarning("[Gate] Inventory owns no terrain; quest pool left ungated.");
                    return;
                }

                if (_apQuestConfig == null)
                {
                    var current = questManager.Configuration;
                    if (current == null) return;

                    _originalQuestConfig = current;
                    _apQuestConfig = UnityEngine.Object.Instantiate(current);
                    _apQuestConfig.name = current.name + " (AP)";
                    UnityEngine.Object.DontDestroyOnLoad(_apQuestConfig);
                    Plugin.Log.LogInfo($"[Gate] Cloned '{current.name}' -> '{_apQuestConfig.name}'.");
                }

                var excluded = new List<GroupTypeId>();
                var kept = new List<string>();

                foreach (var collection in _apQuestConfig.questTileCollections)
                {
                    if (collection?.groupType == null) continue;

                    var id = collection.groupType.id;
                    if (ownedTerrain.Contains(id))
                    {
                        collection.rawProbability = OriginalProbability(id, collection.rawProbability);
                        kept.Add($"{id}({collection.rawProbability:0.##})");
                    }
                    else
                    {
                        collection.rawProbability = 0f;
                        excluded.Add(id);
                    }
                }

                _apQuestConfig.UpdateValues();
                questManager.SetConfiguration(_apQuestConfig);  // calls Setup(), clearing exclusions
                _apQuestConfig.ExcludeTypes(excluded);          // ...so this must come after

                Plugin.Log.LogInfo($"[Gate] Quest pool limited to [{string.Join(", ", kept.ToArray())}]; " +
                                   $"excluded [{string.Join(", ", excluded.ConvertAll(x => x.ToString()).ToArray())}].");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Gate] Failed to gate quest pool, leaving it ungated: {e}");
            }
        }

        /// <summary>
        /// The collection weight as authored, read from the untouched original so repeated
        /// runs cannot progressively zero everything out.
        /// </summary>
        private static float OriginalProbability(GroupTypeId id, float fallback)
        {
            if (_originalQuestConfig?.questTileCollections == null) return fallback;

            foreach (var collection in _originalQuestConfig.questTileCollections)
            {
                if (collection?.groupType == null) continue;
                if (collection.groupType.id == id) return collection.rawProbability;
            }
            return fallback;
        }
    }
}
