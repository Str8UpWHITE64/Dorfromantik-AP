using System;
using System.Reflection;
using Dorfromantik;
using HarmonyLib;

namespace DorfromantikAP
{
    /// <summary>
    /// Keeps randomizer runs away from the player's real Steam data. While
    /// <see cref="ApMode.On"/> it skips three things, and does nothing in Vanilla:
    /// the local high score write (RewardSystem.UpdateHighscore, which also fires the
    /// upload event), the online leaderboard upload (SteamLeaderboardManager.SetHighscore
    /// and EnqueueUpload), and Steam achievements (SteamAchievementsManager.UnlockSteamAchievement).
    ///
    /// Each target is patched on its own and by name, so a game update that renames one only
    /// loses that one guard (with a warning); it never stops the plugin starting.
    /// </summary>
    internal static class LeaderboardGuard
    {
        /// <summary>Counts for automated tests and the overlay, read by reflection.</summary>
        internal static int SkippedHighscores;
        internal static int SkippedUploads;
        internal static int SkippedAchievements;
        internal static string LastAchievementId = "";
        /// <summary>How many of the guards patched in (4 when every target was found).</summary>
        internal static int Installed;

        internal static void Apply(Harmony harmony)
        {
            Patch(harmony, typeof(RewardSystem), nameof(RewardSystem.UpdateHighscore),
                new[] { typeof(bool) }, nameof(HighscorePrefix));

            var lb = AccessTools.TypeByName("SteamLeaderboardManager");
            Patch(harmony, lb, "SetHighscore",
                new[] { typeof(LeaderboardType), typeof(int), typeof(bool) }, nameof(UploadPrefix));
            // Catches a score an earlier Vanilla session left pending; found by name only.
            PatchByName(harmony, lb, "EnqueueUpload", nameof(UploadPrefix));

            var sam = AccessTools.TypeByName("SteamAchievementsManager");
            Patch(harmony, sam, "UnlockSteamAchievement",
                new[] { typeof(string) }, nameof(AchievementPrefix));
        }

        private static void Patch(Harmony harmony, Type type, string method, Type[] args, string prefix)
        {
            try
            {
                var target = type == null ? null : AccessTools.Method(type, method, args);
                Hook(harmony, target, type, method, prefix);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Leaderboard] Could not guard {type?.Name}.{method}: {e.Message}");
            }
        }

        private static void PatchByName(Harmony harmony, Type type, string method, string prefix)
        {
            try
            {
                var target = type == null ? null : AccessTools.Method(type, method);
                Hook(harmony, target, type, method, prefix);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Leaderboard] Could not guard {type?.Name}.{method}: {e.Message}");
            }
        }

        private static void Hook(Harmony harmony, MethodBase target, Type type, string method, string prefix)
        {
            if (target == null)
            {
                Plugin.Log.LogWarning($"[Leaderboard] {type?.Name ?? "type"}.{method} not found - " +
                                      "that guard is off (game update?). The rest of the mod continues.");
                return;
            }
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(LeaderboardGuard), prefix));
            Installed++;
            Plugin.Log.LogInfo($"[Leaderboard] Guarding {type.Name}.{method}");
        }

        private static bool HighscorePrefix()
        {
            if (!ApMode.On) return true;
            SkippedHighscores++;
            Plugin.Log.LogInfo("[Leaderboard] Randomizer on: skipped high score update");
            return false;
        }

        private static bool UploadPrefix()
        {
            if (!ApMode.On) return true;
            SkippedUploads++;
            Plugin.Log.LogInfo("[Leaderboard] Randomizer on: skipped upload");
            return false;
        }

        private static bool AchievementPrefix(string id)
        {
            if (!ApMode.On) return true;
            SkippedAchievements++;
            LastAchievementId = id ?? "";
            Plugin.Log.LogInfo($"[Leaderboard] Randomizer on: skipped achievement {id}");
            return false;
        }
    }
}
