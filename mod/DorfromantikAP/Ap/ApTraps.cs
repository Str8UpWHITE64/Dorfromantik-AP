using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Dorfromantik;

namespace DorfromantikAP.Ap
{
    /// <summary>
    /// Trap items: Tile Drain, Terrain Lock and Flag Fog.
    ///
    /// A trap replaces a filler Spare Tile in the pool, so it changes the mix of items and
    /// never the pool size, and logic ignores it. This class decides when each one bites.
    ///
    ///   Tile Drain    removes tiles from the stack. Mid-run it takes effect straight away; out
    ///                 of a run it waits for the next deal. It never takes the stack below
    ///                 <see cref="DrainFloor"/> tiles, so it can shorten a run but not end one.
    ///   Terrain Lock  leaves one owned terrain out of the next deal (its tiles and flags).
    ///                 Needs at least two owned terrains, otherwise it waits.
    ///   Flag Fog      turns about a quarter of the next deal's flag tiles into ordinary tiles
    ///                 (at least one, always leaving one flag), so the stack keeps its size.
    ///
    /// At most one Terrain Lock and one Flag Fog apply per run; extra ones wait for the next
    /// run. Tile Drains all apply, within the floor.
    ///
    /// Resend safety: Archipelago resends the whole received-item history on every
    /// connection, so each trap is identified by its position in that history. The applied
    /// positions are saved per seed, and a position already applied (or already seen on this
    /// connection) is ignored. A trap that was received but not applied yet is simply queued
    /// again when the history replays.
    /// </summary>
    internal static class ApTraps
    {
        /// <summary>A drain never takes the stack below this many tiles.</summary>
        internal const int DrainFloor = 10;

        /// <summary>Share of a run's flag tiles Flag Fog clears.</summary>
        internal const int FogPercent = 25;

        private const string FileName = "ap_traps.txt";

        private static Dictionary<string, string> _trapKeys = new Dictionary<string, string>();

        private static readonly HashSet<int> Applied = new HashSet<int>();
        private static readonly HashSet<int> Seen = new HashSet<int>();
        private static readonly List<int> DrainQueue = new List<int>();
        private static readonly List<int> LockQueue = new List<int>();
        private static readonly List<int> FogQueue = new List<int>();

        /// <summary>Tiles one Tile Drain removes (slot_data tile_drain_size).</summary>
        internal static int TileDrainSize { get; private set; } = 3;

        /// <summary>Trap items seen on this connection, history included.</summary>
        internal static int Received => Seen.Count;

        /// <summary>Traps applied for good, across connections and restarts of this seed.</summary>
        internal static int AppliedCount => Applied.Count;

        internal static int PendingDrain => DrainQueue.Count;
        internal static int PendingLock => LockQueue.Count;
        internal static int PendingFog => FogQueue.Count;
        internal static int Pending => DrainQueue.Count + LockQueue.Count + FogQueue.Count;

        /// <summary>Tiles drained from the current run so far.</summary>
        internal static int DrainedThisRun { get; private set; }

        /// <summary>The terrain left out of the current run, or null.</summary>
        internal static string LockedTerrain { get; private set; }

        /// <summary>Flag tiles cleared from the current run, 0 when there was no fog.</summary>
        internal static int FogClearedThisRun { get; private set; }

        /// <summary>The last effect that took hold, in words, for the log and automated tests.</summary>
        internal static string LastEffect { get; private set; } = "";

        internal static bool IsTrap(string itemName)
        {
            return itemName != null && _trapKeys.ContainsKey(itemName);
        }

        // ------------------------------------------------------------------ connection

        /// <summary>A new connection: its history is about to replay from the first item.</summary>
        internal static void OnConnected(Dictionary<string, object> slotData)
        {
            Seen.Clear();
            DrainQueue.Clear();
            LockQueue.Clear();
            FogQueue.Clear();
            Applied.Clear();

            _trapKeys = ApInventory.ReadMap(slotData, "trap_items");
            TileDrainSize = Math.Max(1, Math.Min(10, ApInventory.ReadNumber(slotData, "tile_drain_size", 3)));
            Load();

            ApLog.Info("items", $"Traps in this seed: {_trapKeys.Count} kind(s), Tile Drain removes {TileDrainSize} tile(s); " +
                                $"{Applied.Count} applied in earlier sessions");
            Plugin.Log.LogInfo($"[Trap] {_trapKeys.Count} trap kind(s), drain {TileDrainSize} tile(s); " +
                               $"{Applied.Count} applied before.");
        }

        /// <summary>
        /// Takes in one received item if it is a trap. Returns true when it was one (even if
        /// ignored as already applied), so the caller does not treat it as anything else.
        /// <paramref name="live"/> is false for the history replayed on connect.
        /// </summary>
        internal static bool TryReceive(string itemName, int index, bool live)
        {
            if (!IsTrap(itemName)) return false;

            // Seen counts every trap item on this connection, applied ones included, so a
            // replay shows how many traps the history holds.
            var firstSight = Seen.Add(index);
            if (Applied.Contains(index) || !firstSight)
            {
                Plugin.Log.LogInfo($"[Trap] {itemName} #{index} already handled; ignored.");
                return true;
            }

            var kind = _trapKeys[itemName];
            Plugin.Log.LogInfo($"[Trap] Received {itemName} #{index} ({(live ? "new" : "history")}).");
            ApLog.Info("items", $"Trap {itemName} #{index} is {(live ? "new" : "from the replayed history")}; " +
                                $"{(live ? "applying it" : "queued until it can apply")}");

            if (kind == "tile_drain")
            {
                if (live && TryDrainNow(index)) return true;
                DrainQueue.Add(index);
                if (live) ApOverlay.Push("trap", $"Trap: Tile Drain (-{TileDrainSize} tiles next run)", "Tile Drain", "trap");
            }
            else if (kind == "terrain_lock")
            {
                LockQueue.Add(index);
                if (live) ApOverlay.Push("trap", "Trap: Terrain Lock (next run)", "Terrain Lock", "trap");
            }
            else if (kind == "flag_fog")
            {
                FogQueue.Add(index);
                if (live) ApOverlay.Push("trap", "Trap: Flag Fog (next run)", "Flag Fog", "trap");
            }
            else
            {
                Plugin.Log.LogWarning($"[Trap] Unknown trap kind '{kind}' for '{itemName}'; ignored.");
            }

            return true;
        }

        // ------------------------------------------------------------------ mid-run drain

        private static bool TryDrainNow(int index)
        {
            var stack = ApOverlay.LiveStack;
            if (stack == null || ApDeck.CurrentRunIsOffline) return false;

            try
            {
                var height = stack.Height;
                var remove = Math.Min(TileDrainSize, height - DrainFloor);

                if (remove > 0)
                {
                    ApDeck.TrimSchedule(remove);
                    stack.SetHeight(height - remove);
                    DrainedThisRun += remove;
                }

                MarkApplied(index);
                LastEffect = remove > 0 ? $"drain -{remove} (live)" : "drain spared (live, stack at floor)";
                ApOverlay.Push("trap", remove > 0
                    ? $"Trap: Tile Drain (-{remove} tiles)"
                    : "Trap: Tile Drain (stack too small, spared)");
                Plugin.Log.LogInfo($"[Trap] Live drain: {height} -> {stack.Height} tiles.");
                ApLog.Info("items", remove > 0
                    ? $"Applied Tile Drain: removed {remove} tiles from the stack ({height} to {stack.Height})"
                    : $"Applied Tile Drain: spared, the stack ({height}) is at its floor");
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Trap] Live drain failed, queued for the next run instead: {e}");
                return false;
            }
        }

        // ------------------------------------------------------------------ at the deal

        /// <summary>
        /// Applies queued traps to a run that is about to be dealt. Called with the inventory
        /// spec before the quest schedule and terrain weights are built from it.
        /// </summary>
        internal static void ApplyToSpec(InventorySpec spec)
        {
            DrainedThisRun = 0;
            LockedTerrain = null;
            FogClearedThisRun = 0;

            try
            {
                ApplyDrains(spec);
                ApplyLock(spec);
                ApplyFog(spec);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Trap] Applying traps to the deal failed: {e}");
            }
        }

        private static void ApplyDrains(InventorySpec spec)
        {
            if (DrainQueue.Count == 0) return;

            var removed = 0;
            foreach (var index in DrainQueue)
            {
                var room = spec.StackSize - DrainFloor;
                var take = Math.Max(0, Math.Min(Math.Min(TileDrainSize, room), spec.OrdinaryTiles));
                spec.OrdinaryTiles -= take;
                removed += take;
                MarkApplied(index, save: false);
            }

            var count = DrainQueue.Count;
            DrainQueue.Clear();
            Save();

            DrainedThisRun = removed;
            LastEffect = $"drain -{removed} ({count} trap(s), at the deal)";
            ApLog.Info("items", $"Applied Tile Drain: removed {removed} tiles from the new stack ({count} trap(s))");
            ApOverlay.Push("trap", removed > 0
                ? $"Tile Drain: -{removed} tiles this run"
                : "Tile Drain: stack too small, spared");
        }

        private static void ApplyLock(InventorySpec spec)
        {
            if (LockQueue.Count == 0) return;

            if (spec.Owned.Count < 2)
            {
                // Locking the only terrain would leave nothing to build with; wait until
                // there are two.
                Plugin.Log.LogInfo("[Trap] Terrain Lock waits: fewer than two terrains owned.");
                ApOverlay.Push("trap", "Terrain Lock waits (only one terrain)");
                return;
            }

            var owned = new List<GroupTypeId>(spec.Owned);
            owned.Sort();
            var pick = owned[new System.Random(Environment.TickCount).Next(owned.Count)];

            spec.Owned.Remove(pick);
            spec.Weights.Remove(pick);

            var index = LockQueue[0];
            LockQueue.RemoveAt(0);
            MarkApplied(index);

            LockedTerrain = pick.ToString();
            LastEffect = $"lock {LockedTerrain}";
            ApOverlay.Push("trap", $"Terrain Lock: {DisplayName(pick)} is out this run");
            Plugin.Log.LogInfo($"[Trap] Terrain Lock: {pick} left out of this run.");
            ApLog.Info("items", $"Applied Terrain Lock: {ApSlotConfig.NameOf(pick)} is left out of this run");
        }

        private static void ApplyFog(InventorySpec spec)
        {
            if (FogQueue.Count == 0) return;

            if (spec.QuestTiles < 2)
            {
                Plugin.Log.LogInfo("[Trap] Flag Fog waits: fewer than two flag tiles in the deal.");
                ApOverlay.Push("trap", "Flag Fog waits (too few flags)");
                return;
            }

            var clear = Math.Max(1, (int)Math.Round(spec.QuestTiles * FogPercent / 100.0));
            clear = Math.Min(clear, spec.QuestTiles - 1);

            spec.QuestTiles -= clear;
            spec.OrdinaryTiles += clear;

            var index = FogQueue[0];
            FogQueue.RemoveAt(0);
            MarkApplied(index);

            FogClearedThisRun = clear;
            LastEffect = $"fog -{clear} flags";
            ApOverlay.Push("trap", $"Flag Fog: {clear} fewer flag{(clear == 1 ? "" : "s")} this run");
            Plugin.Log.LogInfo($"[Trap] Flag Fog: {clear} flag tile(s) turned ordinary.");
            ApLog.Info("items", $"Applied Flag Fog: {clear} flag tile(s) turned into ordinary tiles");
        }

        internal static string DisplayName(GroupTypeId id)
        {
            switch (id)
            {
                case GroupTypeId.Agriculture: return "Field";
                case GroupTypeId.TrainTracks: return "Train Track";
                default: return id.ToString();
            }
        }

        internal static string Describe()
        {
            return $"received {Received}, applied {AppliedCount}, pending drain {PendingDrain} / " +
                   $"lock {PendingLock} / fog {PendingFog}, last: {(LastEffect.Length == 0 ? "none" : LastEffect)}";
        }

        // ------------------------------------------------------------------ persistence

        private static void MarkApplied(int index, bool save = true)
        {
            Applied.Add(index);
            if (save) Save();
        }

        private static string FilePath()
        {
            try { return Path.Combine(SaveIsolation.SlotRoot(), FileName); }
            catch { return null; }
        }

        private static void Load()
        {
            try
            {
                var path = FilePath();
                if (path == null || !File.Exists(path)) return;

                foreach (var token in File.ReadAllText(path).Split(new[] { ',', '\r', '\n', ' ' },
                             StringSplitOptions.RemoveEmptyEntries))
                {
                    if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
                        Applied.Add(index);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Trap] Could not load applied traps: {e.Message}");
            }
        }

        private static void Save()
        {
            try
            {
                var path = FilePath();
                if (path == null) return;

                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var sorted = new List<int>(Applied);
                sorted.Sort();
                var sb = new StringBuilder();
                for (var i = 0; i < sorted.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(sorted[i].ToString(CultureInfo.InvariantCulture));
                }
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Trap] Could not save applied traps: {e.Message}");
            }
        }
    }
}
