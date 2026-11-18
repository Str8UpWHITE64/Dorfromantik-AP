using System;
using System.Collections.Generic;
using System.Reflection;
using Dorfromantik;
using HarmonyLib;

namespace DorfromantikAP
{
    /// <summary>
    /// Reloads the game's reward and challenge progress (Rewards01.sav and
    /// SessionQuests01.sav) whenever the save root moves: Play Vanilla, switching the
    /// randomizer back on, and the seed becoming known.
    ///
    /// The game reads those two files only in MainMenuInitializer.Awake, once per launch
    /// (the MainMenu scene is loaded once and runs never reload it), and in the challenge
    /// restoration screen. It keeps the result in memory and writes the whole of it back
    /// on every game save and every challenge level. So without a reload, whatever was
    /// loaded at launch (from the randomizer folder, since every launch starts with it on)
    /// is written over the profile the save root points at after the switch: the real
    /// profile after Play Vanilla, or a seed's folder once its seed arrives.
    ///
    /// The files only list what has changed from the game's built-in state, and loading
    /// one never resets anything missing from it. So the reload first puts every reward
    /// and challenge back to how it was before the first load (remembered here), then
    /// runs the game's own load. Nothing is written to disk.
    /// </summary>
    [HarmonyPatch]
    internal static class ProfileReload
    {
        private static RewardLibrary _library;
        private static SessionQuestManager _quests;

        /// <summary>The save root the library was last loaded from.</summary>
        private static string _loadedRoot;

        private static readonly Dictionary<SessionQuestReward, RewardState> RewardsBefore =
            new Dictionary<SessionQuestReward, RewardState>();

        private static readonly Dictionary<SessionQuest, QuestState> QuestsBefore =
            new Dictionary<SessionQuest, QuestState>();

        private static readonly FieldInfo QuestStateField = AccessTools.Field(typeof(SessionQuest), "currentState");
        private static readonly FieldInfo QuestLevelField = AccessTools.Field(typeof(SessionQuest), "currentLevelIndex");
        private static readonly FieldInfo LibrarySettingsField = AccessTools.Field(typeof(RewardLibrary), "settingsRouter");
        private static readonly FieldInfo QuestsSettingsField = AccessTools.Field(typeof(SessionQuestManager), "settingsRouter");

        private struct QuestState
        {
            internal RewardState State;
            internal int Level;
            internal int Progress;
            internal bool Pinned;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(RewardLibrary), nameof(RewardLibrary.Setup))]
        private static void RewardLibrarySetup_Prefix(RewardLibrary __instance)
        {
            try
            {
                _loadedRoot = Constants.persistentDataPath;
                if (_library != null || __instance?.allRewards == null) return;

                _library = __instance;
                foreach (var reward in __instance.allRewards)
                {
                    if (reward != null && !RewardsBefore.ContainsKey(reward)) RewardsBefore[reward] = reward.state;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Profile] Could not record the reward library: {e}");
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(SessionQuestManager), nameof(SessionQuestManager.Setup))]
        private static void SessionQuestSetup_Prefix(SessionQuestManager __instance)
        {
            try
            {
                if (_quests != null || __instance?.sessionQuests == null) return;

                _quests = __instance;
                foreach (var quest in __instance.sessionQuests)
                {
                    if (quest == null || QuestsBefore.ContainsKey(quest)) continue;
                    QuestsBefore[quest] = new QuestState
                    {
                        State = (RewardState)QuestStateField.GetValue(quest),
                        Level = (int)QuestLevelField.GetValue(quest),
                        Progress = quest.currentProgress,
                        Pinned = quest.isPinned,
                    };
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Profile] Could not record the challenges: {e}");
            }
        }

        /// <summary>
        /// Reloads rewards and challenges if the save root is no longer the one they were
        /// loaded from. Call after anything that moves the root. Main thread only.
        /// </summary>
        internal static void Sync(string reason)
        {
            // Not loaded yet: the game's own load will read the right folder.
            if (_library == null || _quests == null || _loadedRoot == null) return;

            string root;
            try
            {
                root = Constants.persistentDataPath;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Profile] Could not read the save root: {e}");
                return;
            }

            if (string.Equals(Norm(root), Norm(_loadedRoot), StringComparison.OrdinalIgnoreCase)) return;

            // A live run has challenges being watched; leave them alone mid-game.
            if (ConnectionWindow.RunInProgress())
            {
                Plugin.Log.LogWarning($"[Profile] Save root moved ({reason}) during a run; rewards and challenges not reloaded.");
                return;
            }

            // The load can unlock a reward through a watched challenge, which saves at
            // once. Nothing may be written here, so saving is off for the duration.
            var settings = new List<DefaultSettings>();
            AddSettings(settings, LibrarySettingsField, _library);
            AddSettings(settings, QuestsSettingsField, _quests);
            if (settings.Count == 0)
            {
                Plugin.Log.LogError($"[Profile] Save setting not found; rewards and challenges not reloaded ({reason}).");
                return;
            }

            // Undo the randomizer's reward unlocks and forget them, before the reset below
            // makes its record of them wrong.
            Ap.ApRewards.RestoreAll();

            var saveWas = new List<bool>();
            foreach (var s in settings)
            {
                saveWas.Add(s.saveChallengesAndRewardsWhenUpdated);
                s.saveChallengesAndRewardsWhenUpdated = false;
            }

            try
            {
                foreach (var kv in RewardsBefore)
                {
                    if (kv.Key != null) kv.Key.state = kv.Value;
                }

                foreach (var kv in QuestsBefore)
                {
                    if (kv.Key == null) continue;
                    QuestStateField.SetValue(kv.Key, kv.Value.State);
                    QuestLevelField.SetValue(kv.Key, kv.Value.Level);
                    kv.Key.currentProgress = kv.Value.Progress;
                    kv.Key.isPinned = kv.Value.Pinned;
                }

                // The same steps, in the same order, as MainMenuInitializer.Awake.
                var rewards = _library.Setup();
                var challenges = _quests.Setup();
                _quests.SetupFromLoadedRewards(_library.allRewards);
                _library.SetupFromLoadedChallenges(_quests.sessionQuests);

                Plugin.Log.LogWarning($"[Profile] Rewards and challenges reloaded from {root} ({reason}): rewards {rewards}, challenges {challenges}.");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Profile] Reloading rewards and challenges threw: {e}");
            }
            finally
            {
                for (var i = 0; i < settings.Count; i++) settings[i].saveChallengesAndRewardsWhenUpdated = saveWas[i];
            }
        }

        private static void AddSettings(List<DefaultSettings> list, FieldInfo field, object owner)
        {
            try
            {
                var s = (field?.GetValue(owner) as SettingsRouter)?.defaultSettings;
                if (s != null && !list.Contains(s)) list.Add(s);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Profile] Could not reach the save setting: {e.Message}");
            }
        }

        private static string Norm(string path) => (path ?? "").Replace('\\', '/').TrimEnd('/');
    }
}
