using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Dorfromantik;

namespace DorfromantikAP.Ap
{
    /// <summary>
    /// Tracks what the player has achieved and turns it into Archipelago location checks.
    ///
    /// Flag totals are cumulative across runs; score milestones are per-run bests. These
    /// counters are the player's own history, so unlike the inventory (which the server
    /// resends on connect) they are persisted - in the AP slot's save folder rather than
    /// the game's save file, so reloading a save cannot rewind checks that have already
    /// been sent.
    ///
    /// UNDO: the game lets you take back your last placement, which un-fulfils whatever it
    /// completed; re-placing fulfils it again. Counting our own increments therefore lets a
    /// player farm cumulative flag checks by undoing repeatedly. Rather than trying to
    /// recognise a replayed completion, this mirrors RewardSystem.QuestFulfilledCount,
    /// which the game itself rolls back on undo (UndoTracker calls SetStats with the
    /// previous turn's data). The run's completions are kept as an ordered log so the same
    /// rollback can be applied to the per-terrain tallies, which the game does not track.
    /// </summary>
    internal static class ApProgress
    {
        private const string FileName = "ap_progress.json";

        /// <summary>Totals from runs that have already ended. Persisted.</summary>
        private static int _bankedFlags;
        private static readonly Dictionary<GroupTypeId, int> BankedTerrain = new Dictionary<GroupTypeId, int>();

        /// <summary>This run's completions, in order, so an undo can drop the last one.</summary>
        private static readonly List<GroupTypeId?> RunLog = new List<GroupTypeId?>();

        internal static int BestScore { get; private set; }

        /// <summary>Best of the runs that have already ended. Persisted.</summary>
        private static int _bestRunFlags;

        /// <summary>
        /// Most flags closed in any single run, the current one included.
        ///
        /// Derived rather than accumulated: a running max would keep an undo's inflated
        /// peak after SyncWithGame rolled the run back, which is the flag-goal version of
        /// the undo exploit. Taking it from the live RunLog means a rollback lowers this
        /// with it, and only a genuinely finished run can bank a new best.
        /// </summary>
        internal static int BestRunFlags => Math.Max(_bestRunFlags, RunLog.Count);

        internal static int TotalFlags => _bankedFlags + RunLog.Count;
        internal static int RunFlags => RunLog.Count;

        /// <summary>Locations already sent this session, to avoid re-sending every update.</summary>
        private static readonly HashSet<string> Sent = new HashSet<string>();

        private static bool _loaded;
        private static bool _goalReported;

        /// <summary>Locations sent to the server so far this connection.</summary>
        internal static int SentCount => Sent.Count;

        /// <summary>True once this slot's goal is reached and sent. Re-derived from the saved
        /// best score / best-run flags on every connect, so it survives reconnects and relaunches.</summary>
        internal static bool GoalComplete => _goalReported;

        /// <summary>The progress file the in-memory counters belong to, once connected.</summary>
        private static string _trackedFile;

        /// <summary>
        /// Whether achievements count right now. While connected, always. While the
        /// connection is down, only in a run dealt from the Archipelago inventory: those
        /// flags are saved and sent on reconnect. Before the first connect there is no seed
        /// to credit, and a stand-in run is not the player's inventory.
        /// </summary>
        private static bool Tracking =>
            ApClient.IsConnected || (_trackedFile != null && !ApDeck.CurrentRunIsOffline);

        // ------------------------------------------------------------------ lifecycle

        /// <summary>
        /// Called when a connection is established. Clears the sent-set so everything the
        /// player has already earned is re-sent, which resynchronises after a crash or a
        /// server restart; Archipelago ignores duplicates.
        /// </summary>
        internal static void OnConnected()
        {
            var file = FilePath();

            // A reconnect to the same seed keeps the live counters: they already hold
            // everything saved plus this run's log, including flags closed while offline.
            if (file == null || file != _trackedFile)
            {
                // Drop anything held from a previous connection before reading this seed's
                // file - a different seed must not inherit the old counters.
                _bankedFlags = 0;
                BestScore = 0;
                _bestRunFlags = 0;
                BankedTerrain.Clear();
                RunLog.Clear();
                _loaded = false;

                Load();
                _trackedFile = file;
            }

            Sent.Clear();
            _goalReported = false;
            SendSatisfied();
        }

        /// <summary>Banks the finished run and starts a fresh one.</summary>
        internal static void OnRunStarted()
        {
            Bank();
            RunLog.Clear();
        }

        private static void Bank()
        {
            _bankedFlags += RunLog.Count;

            // Only a finished run can set the record, so an undo mid-run cannot leave an
            // inflated peak banked behind it.
            if (RunLog.Count > _bestRunFlags) _bestRunFlags = RunLog.Count;

            foreach (var terrain in RunLog)
            {
                if (!terrain.HasValue) continue;
                var id = terrain.Value;
                BankedTerrain[id] = BankedTerrain.TryGetValue(id, out var count) ? count + 1 : 1;
            }
        }

        // -------------------------------------------------------------------- recording

        internal static void RecordFlag(GroupTypeId? terrain)
        {
            if (!Tracking) return;

            Load();
            RunLog.Add(terrain);

            ApLog.Info("state", $"Flag completed ({(terrain.HasValue ? ApSlotConfig.NameOf(terrain.Value) : "no terrain")}): " +
                                $"{TotalFlags} in total, {RunLog.Count} this run");
            Plugin.Log.LogInfo(
                $"[AP] Flag completed ({terrain?.ToString() ?? "no terrain"}). " +
                $"Total {TotalFlags}, this run {RunLog.Count}, best run {BestRunFlags}." +
                (ApClient.IsConnected ? "" : " Offline: sent on reconnect."));

            Save();
            SendSatisfied();
        }

        /// <summary>
        /// Reconciles with the game's own fulfilment counter, which it rolls back on undo.
        ///
        /// Called every frame from the runtime pump, because an undo happens outside any
        /// hook of ours - there is no completion event to observe, the number simply drops.
        /// </summary>
        internal static void SyncWithGame(int questFulfilledCount)
        {
            if (!Tracking) return;
            if (questFulfilledCount >= RunLog.Count) return;

            var removed = RunLog.Count - questFulfilledCount;
            RunLog.RemoveRange(questFulfilledCount, removed);

            ApLog.Info("state", $"Undo took back {removed} flag(s); {RunLog.Count} this run");
            Plugin.Log.LogInfo(
                $"[AP] Undo detected: dropped {removed} flag(s). " +
                $"Total {TotalFlags}, this run {RunLog.Count}.");

            Save();
            // Deliberately no re-send: a check already sent cannot be taken back, and the
            // rollback exists to stop the counter being farmed, not to revoke anything.
        }

        internal static void RecordScore(int score)
        {
            if (!Tracking) return;
            if (score <= BestScore) return;

            Load();
            BestScore = score;
            Save();
            SendSatisfied();
        }

        // ------------------------------------------------------------------ persistence

        private static string FilePath()
        {
            try
            {
                return Path.Combine(SaveIsolation.SlotRoot(), FileName);
            }
            catch
            {
                return null;
            }
        }

        private static void Load()
        {
            if (_loaded) return;
            _loaded = true;

            try
            {
                var path = FilePath();
                if (path == null || !File.Exists(path)) return;

                foreach (var line in File.ReadAllLines(path))
                {
                    var parts = line.Split('=');
                    if (parts.Length != 2) continue;

                    var key = parts[0].Trim();
                    if (!int.TryParse(parts[1].Trim(), NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out var value)) continue;

                    if (key == "totalFlags") _bankedFlags = value;
                    else if (key == "bestScore") BestScore = value;
                    else if (key == "bestRunFlags") _bestRunFlags = value;
                    else if (key.StartsWith("terrain.") &&
                             Enum.TryParse(key.Substring("terrain.".Length), out GroupTypeId id))
                    {
                        BankedTerrain[id] = value;
                    }
                }

                Plugin.Log.LogInfo($"[AP] Progress loaded: {Describe()}");
                ApLog.Info("state", $"Progress loaded: {Describe(true)}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[AP] Could not load progress: {e.Message}");
            }
        }

        private static void Save()
        {
            try
            {
                var path = FilePath();
                if (path == null) return;

                Directory.CreateDirectory(Path.GetDirectoryName(path));

                // Persist the derived totals, so a crash mid-run keeps this run's flags.
                var sb = new StringBuilder();
                sb.AppendLine($"totalFlags={TotalFlags}");
                sb.AppendLine($"bestScore={BestScore}");
                sb.AppendLine($"bestRunFlags={BestRunFlags}");
                foreach (var kv in TerrainTotals()) sb.AppendLine($"terrain.{kv.Key}={kv.Value}");

                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[AP] Could not save progress: {e.Message}");
            }
        }

        // ----------------------------------------------------------------------- totals

        private static Dictionary<GroupTypeId, int> TerrainTotals()
        {
            var totals = new Dictionary<GroupTypeId, int>(BankedTerrain);
            foreach (var terrain in RunLog)
            {
                if (!terrain.HasValue) continue;
                var id = terrain.Value;
                totals[id] = totals.TryGetValue(id, out var count) ? count + 1 : 1;
            }
            return totals;
        }

        private static Dictionary<GroupTypeId, int> RunTerrainTotals()
        {
            var totals = new Dictionary<GroupTypeId, int>();
            foreach (var terrain in RunLog)
            {
                if (!terrain.HasValue) continue;
                var id = terrain.Value;
                totals[id] = totals.TryGetValue(id, out var count) ? count + 1 : 1;
            }
            return totals;
        }

        internal static string Describe(bool readableNames = false)
        {
            var sb = new StringBuilder();
            foreach (var kv in TerrainTotals())
            {
                if (sb.Length > 0) sb.Append(", ");
                sb.Append($"{(readableNames ? ApSlotConfig.NameOf(kv.Key) : kv.Key.ToString())} {kv.Value}");
            }
            return $"{TotalFlags} flags ({(sb.Length > 0 ? sb.ToString() : "none by terrain")}), " +
                   $"best score {BestScore}";
        }

        /// <summary>
        /// The nearest unmet total-flag, single-run flag and score checks, as short text
        /// for the on-screen status line ("flags 8/10, run 3/5, score 1800/2500").
        /// Terrain-specific checks are left out to keep the line short.
        /// </summary>
        internal static string DescribeNextChecks()
        {
            var parts = new List<string>();
            AddNext(parts, "flags", ApSlotConfig.FlagChecks, TotalFlags);
            AddNext(parts, "run", ApSlotConfig.RunFlagChecks, RunLog.Count);
            AddNext(parts, "score", ApSlotConfig.ScoreChecks, BestScore);
            return parts.Count > 0 ? string.Join(", ", parts.ToArray()) : "none left";
        }

        private static void AddNext(List<string> parts, string label, IReadOnlyList<int> thresholds, int have)
        {
            int? next = null;
            foreach (var t in thresholds)
            {
                if (t > have && (next == null || t < next.Value)) next = t;
            }
            if (next != null) parts.Add($"{label} {have}/{next.Value}");
        }

        // ---------------------------------------------------------------------- sending

        /// <summary>
        /// Works out every location the current totals satisfy and sends the ones not yet
        /// sent. Recomputing from totals rather than sending incrementally means a missed
        /// send is repaired on the next update instead of being lost.
        /// </summary>
        private static void SendSatisfied()
        {
            // Offline progress is saved; OnConnected re-sends everything on reconnect.
            if (!ApClient.IsConnected) return;

            try
            {
                var names = new List<string>();
                var totalFlags = TotalFlags;

                foreach (var count in ApSlotConfig.FlagChecks)
                {
                    if (totalFlags >= count) names.Add($"Complete {count} {FlagWord(count)}");
                }

                foreach (var kv in TerrainTotals())
                {
                    var display = ApSlotConfig.DisplayFor(kv.Key);
                    if (display == null) continue;

                    foreach (var count in ApSlotConfig.TerrainFlagChecks)
                    {
                        if (kv.Value >= count) names.Add($"Complete {count} {display} {FlagWord(count)}");
                    }
                }

                foreach (var count in ApSlotConfig.RunFlagChecks)
                {
                    if (RunLog.Count >= count) names.Add($"Complete {count} {FlagWord(count)} in one run");
                }

                foreach (var kv in RunTerrainTotals())
                {
                    var display = ApSlotConfig.DisplayFor(kv.Key);
                    if (display == null) continue;

                    foreach (var count in ApSlotConfig.TerrainRunFlagChecks)
                    {
                        if (kv.Value >= count)
                            names.Add($"Complete {count} {display} {FlagWord(count)} in one run");
                    }
                }

                // Named by the threshold itself ("Reach 2500 Points"), matching the
                // apworld. slot_data carries the exact thresholds, so the step is never
                // assumed on this side.
                foreach (var threshold in ApSlotConfig.ScoreChecks)
                {
                    if (BestScore >= threshold) names.Add($"Reach {threshold} Points");
                }

                var ids = new List<long>();
                foreach (var name in names)
                {
                    if (!Sent.Add(name)) continue;

                    var id = ApClient.LocationId(name);
                    if (id.HasValue)
                    {
                        ids.Add(id.Value);
                        ApLog.Info("checks", $"Checked {name}");
                    }
                    else Plugin.Log.LogWarning($"[AP] No location id for '{name}'.");
                }

                if (ids.Count > 0) ApClient.SendLocations(ids);

                CheckGoal();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[AP] Sending checks threw: {e}");
            }
        }

        /// <summary>
        /// Must match the apworld's locations.flag_word exactly: location names are the
        /// lookup key, so "1 Flags" would simply fail to resolve to an id.
        /// </summary>
        private static string FlagWord(int count)
        {
            return count == 1 ? "Flag" : "Flags";
        }

        private static void CheckGoal()
        {
            if (_goalReported) return;

            // Both goals are single-run achievements, so both compare against the best
            // single run - not a running total, which any number of replays would
            // eventually satisfy regardless of how well the player was doing.
            var reached = ApSlotConfig.GoalIsScore
                ? BestScore >= ApSlotConfig.ScoreGoal
                : BestRunFlags >= ApSlotConfig.FlagGoal;

            if (!reached) return;

            _goalReported = true;
            Plugin.Log.LogInfo("[AP] Goal reached!");
            ApLog.Info("goal", ApSlotConfig.GoalIsScore
                ? $"Goal complete: reached {BestScore} points (goal {ApSlotConfig.ScoreGoal})"
                : $"Goal complete: closed {BestRunFlags} flags in one run (goal {ApSlotConfig.FlagGoal})");
            ApClient.ReportGoalReached();
        }
    }
}
