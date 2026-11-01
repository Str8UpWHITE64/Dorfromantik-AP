using System;
using System.Collections.Generic;
using UnityEngine;

namespace DorfromantikAP.Ap
{
    /// <summary>
    /// Applies received reward unlocks to the game's own reward library.
    ///
    /// Unlocking a reward does more than add a cosmetic: 48 of the 82 quest-tile options
    /// are gated behind one, so these items genuinely widen the pool of flags that can
    /// appear.
    ///
    /// Rewards may arrive before the library has loaded (items are resent on connect,
    /// which can happen at the main menu), so anything that cannot be applied yet is held
    /// and retried.
    /// </summary>
    internal static class ApRewards
    {
        private static readonly HashSet<string> Pending = new HashSet<string>();
        private static readonly HashSet<string> Applied = new HashSet<string>();

        internal static void Unlock(string rewardId)
        {
            if (string.IsNullOrEmpty(rewardId) || Applied.Contains(rewardId)) return;

            if (!TryApply(rewardId))
            {
                Pending.Add(rewardId);
            }
        }

        /// <summary>Retries anything that could not be applied earlier. Main thread only.</summary>
        internal static void RetryPending()
        {
            if (Pending.Count == 0) return;

            var applied = new List<string>();
            foreach (var rewardId in Pending)
            {
                if (TryApply(rewardId)) applied.Add(rewardId);
            }

            foreach (var rewardId in applied) Pending.Remove(rewardId);
        }

        private static bool TryApply(string rewardId)
        {
            try
            {
                var libraries = Resources.FindObjectsOfTypeAll<RewardLibrary>();
                if (libraries == null || libraries.Length == 0) return false;

                foreach (var library in libraries)
                {
                    if (library?.allRewards == null) continue;

                    foreach (var reward in library.allRewards)
                    {
                        if (reward == null || reward.id != rewardId) continue;

                        // saveRewards: false - AP state is the source of truth and is
                        // rebuilt from the server on every connect, so there is nothing
                        // to gain from writing it to disk, and writing could desync a
                        // reloaded save from the server.
                        library.UpdateRewardState(rewardId, RewardState.Completed, saveRewards: false);
                        Applied.Add(rewardId);
                        Plugin.Log.LogInfo($"[AP] Unlocked reward '{rewardId}'.");
                        ApLog.Info("items", $"Unlocked the game reward {rewardId}");
                        return true;
                    }
                }

                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[AP] Unlocking reward '{rewardId}' threw: {e}");
                return true; // don't retry forever on a persistent failure
            }
        }
    }
}
