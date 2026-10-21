using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Dorfromantik;
using HarmonyLib;

namespace DorfromantikAP
{
    /// <summary>
    /// A parsed inventory: how many slots the run gets, how many of them are flags, and
    /// how heavily each terrain is weighted in generation.
    /// </summary>
    internal sealed class InventorySpec
    {
        internal readonly Dictionary<GroupTypeId, int> Weights = new Dictionary<GroupTypeId, int>();
        internal readonly HashSet<GroupTypeId> Owned = new HashSet<GroupTypeId>();
        internal int OrdinaryTiles;
        internal int QuestTiles;

        internal int StackSize => OrdinaryTiles + QuestTiles;

        internal string DescribeWeights()
        {
            if (Weights.Count == 0) return "none";

            var total = 0;
            foreach (var kv in Weights) total += kv.Value;

            var sb = new StringBuilder();
            foreach (var kv in Weights)
            {
                if (sb.Length > 0) sb.Append(", ");
                var pct = total > 0 ? kv.Value * 100f / total : 0f;
                sb.Append($"{kv.Key} {kv.Value} ({pct:0}%)");
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// Turns the Archipelago inventory into a run.
    ///
    /// "Combined" item semantics: a terrain entry grants BOTH stack size and terrain
    /// weight. "Forest:5" means five more tiles in the run and a heavier forest presence
    /// in the mix. Tiles are produced by the vanilla generator restricted to owned terrain,
    /// which keeps the varied multi-segment tiles the game is built around.
    ///
    /// Inventory format: "Forest:5,Agriculture:5,Tiles:5,Quest:3"
    ///   &lt;Terrain&gt;:N  +N stack slots and +N weight for that terrain
    ///   Tiles:N        +N stack slots, no weight ("Grass" is an alias, since grass is
    ///                  uncovered ground rather than a GroupTypeId)
    ///   Quest:N        +N stack slots that are guaranteed quest (flag) tiles
    ///
    /// Quest tiles are scheduled, not rolled: their slots are shuffled through the run and
    /// forced via GenerateTile's existing overwriteQuestProbability parameter (1 = quest,
    /// 0 = ordinary), so vanilla keeps doing its own bookkeeping.
    /// </summary>
    [HarmonyPatch]
    internal static class ApDeck
    {
        private static readonly FieldInfo InitialTileCountField =
            AccessTools.Field(typeof(TileStack), "initialTileCount");

        /// <summary>The inventory the current run was built from.</summary>
        internal static InventorySpec Current { get; private set; } = new InventorySpec();

        /// <summary>
        /// True while the live run was not dealt from the Archipelago inventory. Starts
        /// true: nothing has been dealt yet, and the menu backdrop that exists before the
        /// first deal is exactly what must not be resumed into.
        /// </summary>
        internal static bool CurrentRunIsOffline { get; set; } = true;

        private static bool[] _questSchedule = new bool[0];
        private static int _drawIndex;

        // ---------------------------------------------------------------- inventory

        internal static InventorySpec Parse(string spec)
        {
            var result = new InventorySpec();
            if (string.IsNullOrEmpty(spec)) return result;

            foreach (var rawEntry in spec.Split(','))
            {
                var entry = rawEntry.Trim();
                if (entry.Length == 0) continue;

                var parts = entry.Split(':');
                if (parts.Length != 2)
                {
                    Plugin.Log.LogWarning($"[Deck] Ignoring malformed entry '{entry}' (expected Name:Count).");
                    continue;
                }

                var name = parts[0].Trim();
                if (!int.TryParse(parts[1].Trim(), out var count) || count < 0)
                {
                    Plugin.Log.LogWarning($"[Deck] Ignoring entry '{entry}' - bad count.");
                    continue;
                }

                if (string.Equals(name, "Quest", StringComparison.OrdinalIgnoreCase))
                {
                    result.QuestTiles += count;
                    continue;
                }

                if (string.Equals(name, "Tiles", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "Grass", StringComparison.OrdinalIgnoreCase))
                {
                    result.OrdinaryTiles += count;
                    continue;
                }

                if (TryParseTerrain(name, out var id))
                {
                    result.OrdinaryTiles += count;
                    result.Weights[id] = result.Weights.TryGetValue(id, out var w) ? w + count : count;
                    if (count > 0) result.Owned.Add(id);
                    continue;
                }

                Plugin.Log.LogWarning($"[Deck] Unknown entry '{name}'. Valid: Village, Forest, " +
                                      "Agriculture, TrainTracks, Water, Tiles, Quest.");
            }

            return result;
        }

        private static bool TryParseTerrain(string name, out GroupTypeId id)
        {
            foreach (GroupTypeId candidate in Enum.GetValues(typeof(GroupTypeId)))
            {
                if (!string.Equals(name, candidate.ToString(), StringComparison.OrdinalIgnoreCase)) continue;
                id = candidate;
                return true;
            }

            id = default;
            return false;
        }

        /// <summary>
        /// Spreads the quest slots randomly through the run so flags are not clustered.
        /// </summary>
        private static void BuildQuestSchedule(InventorySpec spec)
        {
            _drawIndex = 0;
            _questSchedule = new bool[spec.StackSize];
            for (var i = 0; i < spec.QuestTiles && i < _questSchedule.Length; i++) _questSchedule[i] = true;

            var rng = new System.Random(Environment.TickCount);
            for (var i = _questSchedule.Length - 1; i > 0; i--)
            {
                var j = rng.Next(i + 1);
                var tmp = _questSchedule[i];
                _questSchedule[i] = _questSchedule[j];
                _questSchedule[j] = tmp;
            }
        }

        /// <summary>
        /// Drops the last <paramref name="count"/> draws of the schedule, for a live Tile Drain.
        /// Flag draws among them are moved to earlier undrawn ordinary slots first, so a drain
        /// shortens the run without costing it flags.
        /// </summary>
        internal static void TrimSchedule(int count)
        {
            if (count <= 0 || _questSchedule.Length == 0) return;

            var newLength = Math.Max(_drawIndex, _questSchedule.Length - count);
            var rng = new System.Random(Environment.TickCount);

            for (var i = newLength; i < _questSchedule.Length; i++)
            {
                if (!_questSchedule[i]) continue;

                var free = new List<int>();
                for (var j = _drawIndex; j < newLength; j++)
                    if (!_questSchedule[j]) free.Add(j);
                if (free.Count == 0) break;
                _questSchedule[free[rng.Next(free.Count)]] = true;
            }

            var trimmed = new bool[newLength];
            Array.Copy(_questSchedule, trimmed, newLength);
            _questSchedule = trimmed;
        }

        // ---------------------------------------------------------------- patches

        [HarmonyPrefix]
        [HarmonyPatch(typeof(TileStack), nameof(TileStack.Setup))]
        private static void TileStack_Setup_Prefix(TileStack __instance)
        {
            if (!ApMode.On)
            {
                ApModeInitializer.Restore(__instance);
                return;
            }

            // Take in anything that arrived since the last frame, so it is in this deal.
            Ap.ApRuntime.Drain();

            var connected = Ap.ApClient.IsConnected && Ap.ApInventory.Ready;

            if (!connected)
            {
                // The deck is fixed when the run starts, so starting before the connection
                // completes would silently give a vanilla stack instead of the inventory.
                // Leave the stack alone and say so, rather than dealing a run the player
                // would have to throw away.
                Plugin.Log.LogWarning(
                    "[Deck] Not connected to Archipelago yet - leaving the vanilla stack " +
                    "alone. Wait for 'Connected to ...' in the log before starting a run.");
            }

            if (!connected)
            {
                CurrentRunIsOffline = true;
                return;
            }

            var spec = Ap.ApInventory.ToSpec();

            if (spec.StackSize <= 0)
            {
                Plugin.Log.LogWarning(
                    "[Deck] Archipelago inventory is empty - falling back to vanilla stack.");
                CurrentRunIsOffline = true;
                return;
            }

            Plugin.Log.LogInfo("[Deck] Source: Archipelago");

            // The menu builds a playable session as its backdrop before Archipelago answers,
            // and Resume simply hands that session over - so ResumeGuard needs to know this
            // run came from the real inventory and is worth resuming into.
            CurrentRunIsOffline = false;

            // The main menu runs a live session behind itself. That backdrop is not a run the
            // player starts, so it must not spend queued traps; the menu closes itself before
            // a real New Game / loaded run is dealt (see ResumeGuard).
            if (ConnectionWindow.IsMenuUp())
                Plugin.Log.LogInfo($"[Trap] Menu backdrop deal: {Ap.ApTraps.Pending} queued trap(s) kept.");
            else
                Ap.ApTraps.ApplyToSpec(spec);

            Current = spec;
            BuildQuestSchedule(spec);
            InitialTileCountField?.SetValue(__instance, spec.StackSize);

            Plugin.Log.LogInfo($"[Deck] Stack {spec.StackSize} = {spec.OrdinaryTiles} ordinary + " +
                               $"{spec.QuestTiles} quest. Terrain weights: {spec.DescribeWeights()}");

            ApModeInitializer.Apply(__instance, spec);
        }

        /// <summary>
        /// Forces each stack draw to be a quest tile or an ordinary one per the schedule,
        /// by overriding the parameter vanilla already consults. The original then runs
        /// untouched.
        /// </summary>
        [HarmonyPrefix]
        [HarmonyPatch(typeof(TileGenerator), nameof(TileGenerator.GenerateTile))]
        private static void GenerateTile_Prefix(Tile baseTile, ref float overwriteQuestProbability)
        {
            if (!ApMode.On) return;
            if (_questSchedule.Length == 0) return;

            // Only the tile-stack path is scheduled. Menu previewers, the frequency
            // analysers and the yield sampler pass a null baseTile or an explicit
            // probability; leave those alone.
            if (baseTile == null || overwriteQuestProbability >= 0f) return;

            var index = _drawIndex++;
            if (index >= _questSchedule.Length)
            {
                // More draws than planned (e.g. a reload regenerating tiles) — stay ordinary
                // so the run cannot be extended by accident.
                overwriteQuestProbability = 0f;
                return;
            }

            overwriteQuestProbability = _questSchedule[index] ? 1f : 0f;
        }
    }
}
