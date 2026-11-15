using System;
using System.Collections.Generic;
using System.Text;
using Dorfromantik;

namespace DorfromantikAP.Ap
{
    /// <summary>
    /// The player's Archipelago inventory, in the terms the deck builder needs.
    ///
    /// No persistence: on every connection Archipelago resends the full set of received
    /// items, so the inventory is rebuilt from scratch rather than saved. That also means
    /// a reloaded game can never disagree with the server about what the player owns.
    ///
    /// Item names are matched against the mapping the apworld sends in slot_data, so the
    /// player-facing names can change without touching the mod.
    /// </summary>
    internal static class ApInventory
    {
        private static readonly Dictionary<GroupTypeId, int> Terrain = new Dictionary<GroupTypeId, int>();
        private static readonly HashSet<string> Rewards = new HashSet<string>();

        private static Dictionary<string, GroupTypeId> _terrainItemNames = new Dictionary<string, GroupTypeId>();
        private static Dictionary<string, string> _rewardItemNames = new Dictionary<string, string>();
        private static string _questTileItem = "Quest Tile";
        private static string _tilePackItem = "Tile Pack";
        private static string _spareTileItem = "Spare Tile";
        private static string _emptyPackItem = "Empty Tile Pack";

        internal static int QuestTiles { get; private set; }
        internal static int GenericTilePacks { get; private set; }
        /// <summary>Spare Tiles received (the one-tile filler). Absent from old seeds.</summary>
        internal static int SpareTiles { get; private set; }
        /// <summary>"Empty Tile Pack" filler received: adds no tiles. Absent from old seeds.</summary>
        internal static int EmptyPacks { get; private set; }
        internal static int SpareTileSize { get; private set; } = 1;
        internal static int TilesPerPack { get; private set; } = 5;

        internal static IReadOnlyDictionary<GroupTypeId, int> TerrainPacks => Terrain;
        internal static IReadOnlyCollection<string> UnlockedRewards => Rewards;

        /// <summary>True once slot_data has been applied and items can be interpreted.</summary>
        internal static bool Ready { get; private set; }

        internal static void Reset()
        {
            Terrain.Clear();
            Rewards.Clear();
            QuestTiles = 0;
            GenericTilePacks = 0;
            SpareTiles = 0;
            EmptyPacks = 0;
            Ready = false;
        }

        internal static void ApplySlotData(Dictionary<string, object> slotData)
        {
            Reset();

            // Unlocks from a different seed or slot must not carry over into this one.
            ApRewards.OnConnected(ApClient.SeedName, Plugin.ApSlot.Value);

            try
            {
                _terrainItemNames = ReadTerrainMap(slotData, "terrain_items");
                _rewardItemNames = ReadStringMap(slotData, "reward_items");
                _questTileItem = ReadString(slotData, "quest_tile_item", "Quest Tile");
                _tilePackItem = ReadString(slotData, "tile_pack_item", "Tile Pack");
                _spareTileItem = ReadString(slotData, "spare_tile_item", "Spare Tile");
                _emptyPackItem = ReadString(slotData, "empty_pack_item", "Empty Tile Pack");
                SpareTileSize = Math.Max(1, ReadInt(slotData, "spare_tile_size", 1));
                TilesPerPack = Math.Max(1, ReadInt(slotData, "tiles_per_pack", 5));

                Ready = true;
                ApLog.Info("items", $"Slot data read: {_terrainItemNames.Count} terrain item(s), " +
                                    $"{_rewardItemNames.Count} reward item(s), {TilesPerPack} tiles per pack");
                Plugin.Log.LogInfo(
                    $"[AP] Slot data applied: {_terrainItemNames.Count} terrain item(s), " +
                    $"{_rewardItemNames.Count} reward item(s), tilesPerPack={TilesPerPack}.");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[AP] Could not read slot data: {e}");
            }
        }

        /// <summary>Applies one received item. Main thread only.</summary>
        internal static void Grant(string itemName)
        {
            if (string.IsNullOrEmpty(itemName)) return;

            if (_terrainItemNames.TryGetValue(itemName, out var terrain))
            {
                Terrain[terrain] = Terrain.TryGetValue(terrain, out var count) ? count + 1 : 1;
                ApLog.Info("items", $"Applied {itemName}: +{TilesPerPack} {ApSlotConfig.NameOf(terrain)} tiles in the stack (total {TotalTiles()})");
                return;
            }

            if (itemName == _questTileItem)
            {
                QuestTiles++;
                ApLog.Info("items", $"Applied {itemName}: +1 flag tile in the stack ({QuestTiles} flag tiles)");
                return;
            }

            if (itemName == _tilePackItem)
            {
                GenericTilePacks++;
                ApLog.Info("items", $"Applied {itemName}: +{TilesPerPack} tiles in the stack (total {TotalTiles()})");
                return;
            }

            if (itemName == _spareTileItem)
            {
                SpareTiles++;
                ApLog.Info("items", $"Applied {itemName}: +{SpareTileSize} tile in the stack (total {TotalTiles()})");
                return;
            }

            if (itemName == _emptyPackItem)
            {
                EmptyPacks++;
                ApLog.Info("items", $"Applied {itemName}: adds no tiles");
                return;
            }

            if (_rewardItemNames.TryGetValue(itemName, out var rewardId))
            {
                if (Rewards.Add(rewardId)) ApRewards.Unlock(rewardId);
                ApLog.Info("items", $"Applied {itemName}: unlocks the game reward {rewardId}");
                return;
            }

            Plugin.Log.LogWarning($"[AP] Unrecognised item '{itemName}' - ignored.");
        }

        /// <summary>Total tiles the next run should contain.</summary>
        internal static int TotalTiles()
        {
            var packs = GenericTilePacks;
            foreach (var kv in Terrain) packs += kv.Value;
            return packs * TilesPerPack + SpareTiles * SpareTileSize;
        }

        /// <summary>
        /// Converts the inventory into the shape the deck builder consumes.
        ///
        /// Terrain pack *counts* become generation weights directly - that is the whole
        /// point of the combined item design: receiving forest tiles both lengthens the
        /// run and makes forest more common in it.
        /// </summary>
        internal static InventorySpec ToSpec()
        {
            var spec = new InventorySpec { QuestTiles = QuestTiles };

            foreach (var kv in Terrain)
            {
                if (kv.Value <= 0) continue;
                spec.Weights[kv.Key] = kv.Value;
                spec.Owned.Add(kv.Key);
                spec.OrdinaryTiles += kv.Value * TilesPerPack;
            }

            spec.OrdinaryTiles += GenericTilePacks * TilesPerPack;
            spec.OrdinaryTiles += SpareTiles * SpareTileSize;
            return spec;
        }

        internal static string Describe()
        {
            var sb = new StringBuilder();
            foreach (var kv in Terrain)
            {
                if (sb.Length > 0) sb.Append(", ");
                sb.Append($"{kv.Key} x{kv.Value}");
            }
            if (sb.Length == 0) sb.Append("no terrain");
            return $"{sb} | generic x{GenericTilePacks} | spare x{SpareTiles} | empty x{EmptyPacks} | quest x{QuestTiles} | " +
                   $"{TotalTiles()} tiles @ {TilesPerPack}/pack";
        }

        // ------------------------------------------------------------------- slot data
        // slot_data arrives as loosely typed JSON, so every read is defensive.

        private static Dictionary<string, GroupTypeId> ReadTerrainMap(
            Dictionary<string, object> slotData, string key)
        {
            var result = new Dictionary<string, GroupTypeId>();

            foreach (var kv in ReadStringMap(slotData, key))
            {
                if (Enum.TryParse(kv.Value, ignoreCase: true, result: out GroupTypeId id))
                {
                    result[kv.Key] = id;
                }
                else
                {
                    Plugin.Log.LogWarning($"[AP] Unknown terrain '{kv.Value}' for item '{kv.Key}'.");
                }
            }

            return result;
        }

        /// <summary>A string-to-string slot_data map (empty when absent). For ApTraps.</summary>
        internal static Dictionary<string, string> ReadMap(Dictionary<string, object> slotData, string key)
        {
            return ReadStringMap(slotData, key);
        }

        /// <summary>An integer slot_data value. For ApTraps.</summary>
        internal static int ReadNumber(Dictionary<string, object> slotData, string key, int fallback)
        {
            return ReadInt(slotData, key, fallback);
        }

        private static Dictionary<string, string> ReadStringMap(
            Dictionary<string, object> slotData, string key)
        {
            var result = new Dictionary<string, string>();
            if (!slotData.TryGetValue(key, out var raw) || raw == null) return result;

            if (raw is Newtonsoft.Json.Linq.JObject jObject)
            {
                foreach (var property in jObject.Properties())
                {
                    result[property.Name] = property.Value?.ToString();
                }
                return result;
            }

            if (raw is IDictionary<string, object> dictionary)
            {
                foreach (var kv in dictionary) result[kv.Key] = kv.Value?.ToString();
            }

            return result;
        }

        private static string ReadString(Dictionary<string, object> slotData, string key, string fallback)
        {
            return slotData.TryGetValue(key, out var raw) && raw != null ? raw.ToString() : fallback;
        }

        private static int ReadInt(Dictionary<string, object> slotData, string key, int fallback)
        {
            if (!slotData.TryGetValue(key, out var raw) || raw == null) return fallback;
            return int.TryParse(raw.ToString(), out var value) ? value : fallback;
        }
    }
}
