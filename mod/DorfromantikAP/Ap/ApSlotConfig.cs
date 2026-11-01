using System;
using System.Collections.Generic;
using Dorfromantik;

namespace DorfromantikAP.Ap
{
    /// <summary>
    /// The per-seed settings the apworld sends in slot_data: which locations exist, what
    /// thresholds they use, and what the goal is.
    ///
    /// These are read rather than assumed so the mod does not hardcode anything the
    /// generator decides. Score milestones in particular are scaled per seed, so their
    /// thresholds cannot be derived on this side.
    /// </summary>
    internal static class ApSlotConfig
    {
        internal static IReadOnlyList<int> FlagChecks { get; private set; } = new List<int>();
        internal static IReadOnlyList<int> TerrainFlagChecks { get; private set; } = new List<int>();
        internal static IReadOnlyList<int> RunFlagChecks { get; private set; } = new List<int>();
        internal static IReadOnlyList<int> TerrainRunFlagChecks { get; private set; } = new List<int>();
        internal static IReadOnlyList<int> ScoreChecks { get; private set; } = new List<int>();

        internal static bool GoalIsScore { get; private set; }
        internal static int ScoreGoal { get; private set; } = int.MaxValue;
        internal static int FlagGoal { get; private set; } = int.MaxValue;

        private static Dictionary<GroupTypeId, string> _display = new Dictionary<GroupTypeId, string>();

        /// <summary>How many locations this seed has, from the same thresholds the checks are sent from.</summary>
        internal static int TotalChecks =>
            FlagChecks.Count + RunFlagChecks.Count + ScoreChecks.Count +
            (TerrainFlagChecks.Count + TerrainRunFlagChecks.Count) * _display.Count;

        /// <summary>The terrain's player-facing name: the seed's own display name when it sent one.</summary>
        internal static string NameOf(GroupTypeId terrain)
        {
            return DisplayFor(terrain) ?? ApTraps.DisplayName(terrain);
        }

        internal static string DisplayFor(GroupTypeId terrain)
        {
            return _display.TryGetValue(terrain, out var name) ? name : null;
        }

        internal static void Apply(Dictionary<string, object> slotData)
        {
            try
            {
                FlagChecks = ReadIntList(slotData, "flag_checks");
                TerrainFlagChecks = ReadIntList(slotData, "terrain_flag_checks");
                RunFlagChecks = ReadIntList(slotData, "run_flag_checks");
                TerrainRunFlagChecks = ReadIntList(slotData, "terrain_run_flag_checks");
                ScoreChecks = ReadIntList(slotData, "score_checks");

                // The apworld's Goal option is a Choice: 0 = score, 1 = flags.
                GoalIsScore = ReadInt(slotData, "goal", 1) == 0;
                ScoreGoal = ReadInt(slotData, "score_goal", int.MaxValue);
                FlagGoal = ReadInt(slotData, "flag_goal", int.MaxValue);

                _display = new Dictionary<GroupTypeId, string>();
                foreach (var kv in ReadStringMap(slotData, "terrain_display"))
                {
                    if (Enum.TryParse(kv.Key, ignoreCase: true, result: out GroupTypeId id))
                    {
                        _display[id] = kv.Value;
                    }
                }

                ApLog.Info("config", $"Seed has {TotalChecks} locations. Goal: " +
                    (GoalIsScore ? $"reach a score of {ScoreGoal} in one run" : $"close {FlagGoal} flags in one run"));
                Plugin.Log.LogInfo(
                    $"[AP] Locations: {FlagChecks.Count} flag, {TerrainFlagChecks.Count} per terrain, " +
                    $"{RunFlagChecks.Count} per-run, {TerrainRunFlagChecks.Count} per-run per terrain, " +
                    $"{ScoreChecks.Count} score. " +
                    $"Goal: {(GoalIsScore ? $"score {ScoreGoal}" : $"{FlagGoal} flags")} in one run.");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[AP] Could not read slot config: {e}");
            }
        }

        // slot_data is loosely typed JSON, so every read is defensive.

        private static List<int> ReadIntList(Dictionary<string, object> slotData, string key)
        {
            var result = new List<int>();
            if (!slotData.TryGetValue(key, out var raw) || raw == null) return result;

            if (raw is Newtonsoft.Json.Linq.JArray array)
            {
                foreach (var token in array)
                {
                    if (int.TryParse(token?.ToString(), out var value)) result.Add(value);
                }
                return result;
            }

            if (raw is System.Collections.IEnumerable enumerable && !(raw is string))
            {
                foreach (var item in enumerable)
                {
                    if (int.TryParse(item?.ToString(), out var value)) result.Add(value);
                }
            }

            return result;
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

        private static int ReadInt(Dictionary<string, object> slotData, string key, int fallback)
        {
            if (!slotData.TryGetValue(key, out var raw) || raw == null) return fallback;
            return int.TryParse(raw.ToString(), out var value) ? value : fallback;
        }
    }
}
