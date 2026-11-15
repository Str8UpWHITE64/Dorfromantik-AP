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
    ///
    /// The library is one object for the whole game session and nothing reloads it when
    /// the seed changes or the randomizer is switched off, so an unlock made here would
    /// otherwise stay in force for the next seed and for vanilla play. Each reward's state
    /// from before the mod changed it is therefore remembered, and put back when the
    /// multiworld it came from is left (<see cref="RestoreAll"/>).
    /// </summary>
    internal static class ApRewards
    {
        private static readonly HashSet<string> Pending = new HashSet<string>();
        private static readonly HashSet<string> Applied = new HashSet<string>();

        /// <summary>What each reward the mod unlocked was before, and where it lives.</summary>
        private static readonly Dictionary<string, Changed> Before = new Dictionary<string, Changed>();
        private static readonly HashSet<RewardLibrary> Watched = new HashSet<RewardLibrary>();

        private static string _world;
        private static bool _applying;

        private struct Changed
        {
            internal RewardLibrary Library;
            internal RewardState State;
        }

        /// <summary>
        /// Called on every connect, before the server's item history is applied. A
        /// reconnect to the same seed and slot keeps the unlocks (the history gives the
        /// same ones again); anything else takes them back first, so the new multiworld
        /// starts from the game's own state.
        /// </summary>
        internal static void OnConnected(string seedName, string slotName)
        {
            // No seed name means there is no telling whether this is the same multiworld.
            var world = string.IsNullOrEmpty(seedName) ? null : seedName + "/" + slotName;
            if (world != null && world == _world) return;

            RestoreAll();
            _world = world;
        }

        /// <summary>
        /// Puts every reward the mod unlocked back to what it was before. Rewards that
        /// were already unlocked, and rewards the game unlocked by itself in the meantime,
        /// are never touched. Main thread only.
        /// </summary>
        internal static void RestoreAll()
        {
            _world = null;
            Pending.Clear();
            Applied.Clear();
            if (Before.Count == 0) return;

            foreach (var kv in Before)
            {
                try
                {
                    if (kv.Value.Library == null) continue;

                    // saveRewards: false - this only undoes a change that was never meant
                    // to be on disk.
                    kv.Value.Library.UpdateRewardState(kv.Key, kv.Value.State, saveRewards: false);
                    ApLog.Info("items", $"Took back the game reward {kv.Key}");
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"[AP] Restoring reward '{kv.Key}' threw: {e}");
                }
            }

            Plugin.Log.LogInfo($"[AP] Restored {Before.Count} reward(s) to their state before the randomizer.");
            Before.Clear();
        }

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
                        var before = reward.state;
                        Watch(library);

                        _applying = true;
                        try
                        {
                            library.UpdateRewardState(rewardId, RewardState.Completed, saveRewards: false);
                        }
                        finally
                        {
                            _applying = false;
                        }

                        // A reward that was already unlocked is not the mod's to take back.
                        if (before != RewardState.Completed && !Before.ContainsKey(rewardId))
                        {
                            Before[rewardId] = new Changed { Library = library, State = before };
                        }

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

        /// <summary>
        /// Listens for the game unlocking a reward by itself (a challenge level completed
        /// during play). From then on the reward is the player's own, so it is dropped from
        /// the list of things to take back.
        /// </summary>
        private static void Watch(RewardLibrary library)
        {
            if (!Watched.Add(library)) return;

            library.OnRewardUnlocked += id =>
            {
                if (!_applying) Before.Remove(id);
            };
        }
    }
}
