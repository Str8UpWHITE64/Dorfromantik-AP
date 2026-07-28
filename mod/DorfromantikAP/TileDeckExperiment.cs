using System;
using System.Collections.Generic;
using System.Reflection;
using Dorfromantik;
using HarmonyLib;

namespace DorfromantikAP
{
    /// <summary>
    /// Which terrain to force onto every generated tile. Grass is not a GroupTypeId —
    /// it is the bare ground left where no segment covers an edge, so "Grass" here means
    /// a tile built from an empty segment list.
    /// </summary>
    internal enum ForcedTerrain
    {
        Off = 0,
        Grass,
        Village,
        Forest,
        Agriculture,
        TrainTracks,
        Water
    }

    /// <summary>
    /// EXPERIMENT: proves we can construct exact tile contents rather than accepting
    /// whatever the generator rolls. This is the foundation of the AP "deck" concept.
    ///
    /// KNOWN LIMITATION: this bypasses the vanilla generator entirely, including the
    /// quest-tile roll, so no flags spawn while it is enabled. That is acceptable for a
    /// diagnostic but NOT for real play — flags are the check source. The real deck
    /// implementation must let the quest roll happen and only substitute terrain on
    /// ordinary tiles.
    ///
    /// Disabled by default (ForcedTerrain.Off) so normal play is untouched.
    /// </summary>
    [HarmonyPatch]
    internal static class TileDeckExperiment
    {
        private static readonly FieldInfo TileFactoryField =
            AccessTools.Field(typeof(TileGenerator), "tileFactory");

        private static int _built;

        [HarmonyPrefix]
        [HarmonyPatch(typeof(TileGenerator), nameof(TileGenerator.GenerateTile))]
        private static bool GenerateTile_Prefix(TileGenerator __instance, Tile baseTile, ref Tile __result)
        {
            var forced = Plugin.ForceTerrain.Value;
            if (forced == ForcedTerrain.Off) return true; // fall through to vanilla

            try
            {
                var factory = TileFactoryField?.GetValue(__instance) as TileFactory;
                if (factory == null)
                {
                    Plugin.Log.LogError("Could not reach TileGenerator.tileFactory; running vanilla generation.");
                    return true;
                }

                if (baseTile == null) baseTile = __instance.GenerateBaseTile();

                var segments = BuildSegments(forced);
                __result = factory.CreateTile(baseTile, segments);
                __result.Initialize();

                // Keep the generator's bookkeeping consistent — save/load and the
                // preplaced-tile seeding both read these counters.
                __instance.SetGeneratedTileCount(
                    __instance.GeneratedTileCount + 1, __instance.GeneratedQuestCount);

                _built++;
                if (_built <= 5 || _built % 25 == 0)
                {
                    Plugin.Log.LogInfo(
                        $"[Deck] Built forced '{forced}' tile #{_built} " +
                        $"({segments.Count} segment(s)).");
                }

                return false; // skip vanilla generation
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Deck] Forced tile construction failed, falling back to vanilla: {e}");
                return true;
            }
        }

        /// <summary>
        /// A SegmentType6A segment covers all six edges, producing a pure single-terrain
        /// hex. An empty list leaves every edge uncovered, which is what grass is.
        /// </summary>
        private static List<SegmentData002> BuildSegments(ForcedTerrain forced)
        {
            if (forced == ForcedTerrain.Grass) return new List<SegmentData002>();

            return new List<SegmentData002>
            {
                new SegmentData002
                {
                    groupType = ToGroupType(forced),
                    segmentType = SegmentTypeId.SegmentType6A,
                    rotation = 0
                }
            };
        }

        private static GroupTypeId ToGroupType(ForcedTerrain forced)
        {
            switch (forced)
            {
                case ForcedTerrain.Village: return GroupTypeId.Village;
                case ForcedTerrain.Forest: return GroupTypeId.Forest;
                case ForcedTerrain.Agriculture: return GroupTypeId.Agriculture;
                case ForcedTerrain.TrainTracks: return GroupTypeId.TrainTracks;
                case ForcedTerrain.Water: return GroupTypeId.Water;
                default:
                    throw new ArgumentOutOfRangeException(nameof(forced), forced, "No GroupTypeId mapping");
            }
        }
    }
}
