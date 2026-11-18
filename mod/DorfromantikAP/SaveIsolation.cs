using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Dorfromantik;
using HarmonyLib;
using UnityEngine;

namespace DorfromantikAP
{
    /// <summary>
    /// Redirects the game's entire save root into a per-slot Archipelago folder while AP
    /// mode is active, so randomizer runs can never touch vanilla progress.
    ///
    /// This patches Constants.persistentDataPath rather than BinarySaveLoad.ConstructPath.
    /// An earlier version patched ConstructPath and was INCOMPLETE AND DESTRUCTIVE: paths
    /// built outside BinarySaveLoad bypassed it entirely, so
    ///   - SaveFileManager.LoadAllSaveFiles enumerated the vanilla Saves folder, and
    ///   - SaveFileManager.DeleteFileAtPath(gameMode.FullAutoSavePath) deleted the real
    ///     vanilla autosave.
    /// Constants.persistentDataPath is the common root behind ConstructPath,
    /// GameMode.FullAutoSavePath, Constants.SaveGamePathWithinPersistentDataPath,
    /// FullRewardDataPath, FullChallengeDataPath, DataLocationPath, JsonSaver and
    /// SaveFileManager, so redirecting it covers reads, writes, enumeration and deletion
    /// in one place.
    ///
    /// Code that calls UnityEngine.Application.persistentDataPath directly (crash handler,
    /// render/CSV debug dumps) is intentionally unaffected — none of it is save data.
    ///
    /// LIMITATION: PlayerPrefs are NOT isolated, with one exception. Highscores,
    /// LastPlayedGameMode and CustomModeConfigString still live in the shared registry
    /// keys. The exception is each mode's "active save" key, which names the save the
    /// menu resumes: see RedirectActiveSaveKey.
    /// </summary>
    [HarmonyPatch]
    internal static class SaveIsolation
    {
        internal const string ApFolder = "Archipelago";

        private static bool _loggedRoot;

        [HarmonyPostfix]
        [HarmonyPatch(typeof(Constants), nameof(Constants.persistentDataPath), MethodType.Getter)]
        private static void PersistentDataPath_Postfix(ref string __result)
        {
            if (!ApMode.On) return;
            if (string.IsNullOrEmpty(__result)) return;

            try
            {
                var slot = SlotFolder();

                // Guard against double-application if this ever re-enters.
                var norm = __result.Replace('\\', '/');
                if (norm.EndsWith("/" + ApFolder + "/" + slot, StringComparison.OrdinalIgnoreCase)) return;

                __result = norm.TrimEnd('/') + "/" + ApFolder + "/" + slot;

                if (!_loggedRoot)
                {
                    _loggedRoot = true;
                    Plugin.Log.LogInfo($"[SaveIso] Save root redirected to: {__result}");
                }
            }
            catch (Exception e)
            {
                // Never let an isolation bug produce a broken path.
                Plugin.Log.LogError($"[SaveIso] redirect failed, using original root: {e}");
            }
        }

        /// <summary>
        /// Gives the randomizer its own copy of each mode's "active save" key
        /// (GameMode.playerPrefsActiveGame), one per slot and seed.
        ///
        /// The key holds the file name of the save a mode resumes. The game writes it when
        /// the player saves by hand or loads a game from Your Games, and LoadAllSaveFiles
        /// only treats the autosave file as the mode's autosave while the key is unset or
        /// names that file. Sharing the key meant a manual save in a randomizer run left
        /// it naming a file that only exists in the Archipelago folder. Back in the
        /// ordinary game the autosave then matched nothing: no Resume, and not listed in
        /// Your Games either. The same happened in the other direction.
        ///
        /// Every read, write and delete of the key goes through PlayerPrefsAccessor, so
        /// renaming the key here covers them all. The ordinary key is never touched while
        /// the randomizer is on, and no save file is moved or deleted.
        /// </summary>
        [HarmonyPrefix]
        [HarmonyPatch(typeof(PlayerPrefsAccessor), nameof(PlayerPrefsAccessor.GetString))]
        private static void GetString_Prefix(ref string key) => RedirectActiveSaveKey(ref key);

        [HarmonyPrefix]
        [HarmonyPatch(typeof(PlayerPrefsAccessor), nameof(PlayerPrefsAccessor.SetString))]
        private static void SetString_Prefix(ref string key) => RedirectActiveSaveKey(ref key);

        [HarmonyPrefix]
        [HarmonyPatch(typeof(PlayerPrefsAccessor), nameof(PlayerPrefsAccessor.DeleteKey))]
        private static void DeleteKey_Prefix(ref string key) => RedirectActiveSaveKey(ref key);

        private static void RedirectActiveSaveKey(ref string key)
        {
            if (!ApMode.On) return;

            try
            {
                if (!IsActiveSaveKey(key)) return;

                // SlotFolder can contain a slash (the pending folder); keep the key flat.
                key = key + "_AP_" + SlotFolder().Replace('/', '_');
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[SaveIso] active-save key not redirected: {e}");
            }
        }

        /// <summary>True when the key is some game mode's "active save" key.</summary>
        private static bool IsActiveSaveKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;

            // Setup gives every game mode a bucket here before anything reads the key.
            var modes = Manager?.loadedSaveGames;
            if (modes == null) return false;

            foreach (var mode in modes.Keys)
            {
                if (mode != null && mode.playerPrefsActiveGame == key) return true;
            }

            return false;
        }

        /// <summary>
        /// Captures the manager before the first save scan reads the active-save keys, so
        /// that very first read is already redirected.
        /// </summary>
        [HarmonyPrefix]
        [HarmonyPatch(typeof(SaveFileManager), "LoadAllSaveFiles")]
        private static void LoadAllSaveFiles_Prefix(SaveFileManager __instance)
        {
            Manager = __instance;
        }

        /// <summary>
        /// The seed the server reported, once connected. Null while offline.
        ///
        /// Set from RoomState.Seed so each multiworld gets its own save folder. Without
        /// it, a second seed played under the same slot name inherits the first seed's
        /// saves *and* its progress counters - which shows up as the client sending a pile
        /// of checks the player never earned in this seed.
        /// </summary>
        internal static string SeedName { get; private set; }

        internal static void SetSeed(string seedName)
        {
            var cleaned = Sanitize(seedName);
            if (cleaned == SeedName) return;

            SeedName = cleaned;
            Plugin.Log.LogInfo($"[SaveIso] Save root now: {SlotRoot()}");

            // The save list was built before this point, against the pending folder, so it
            // is empty and the game believes this seed has no saves. Rebuild it now that
            // the real folder is known, or Resume offers nothing and a fresh menu-backdrop
            // game gets autosaved over the seed's actual save.
            RescanSaveFiles();
        }

        internal static void ClearSeed()
        {
            SeedName = null;
        }

        /// <summary>
        /// Rebuilds the save list for whichever root is current now. Called when the
        /// randomizer is switched on or off on the main menu, so Resume and Your Games show
        /// the right saves (the seed's, or the ordinary ones).
        /// </summary>
        internal static void RefreshSaveList()
        {
            RescanSaveFiles();
        }

        /// <summary>Sub-folder that absorbs everything written before the seed is known.</summary>
        internal const string PendingFolder = "_pending";

        /// <summary>
        /// Folder name for the current slot, qualified by seed when one is known.
        ///
        /// Before the seed arrives everything goes to a throwaway "_pending" folder. The
        /// game writes real saves before Archipelago answers - the menu runs a live session
        /// as its backdrop and the AutoSaver can persist it - and pointing that at the bare
        /// slot folder let an offline stand-in run overwrite a seed's real autosave.
        /// </summary>
        internal static string SlotFolder()
        {
            var slot = Sanitize(Plugin.ApSlot.Value);
            if (string.IsNullOrEmpty(slot)) slot = "default";

            if (!string.IsNullOrEmpty(SeedName)) return slot + "_" + SeedName;

            // Offline play lands here too: with no seed there is no way to tell whose save
            // it would be.
            return slot + "/" + PendingFolder;
        }

        private static string Sanitize(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;

            var sb = new StringBuilder(raw.Length);
            foreach (var c in raw)
            {
                if (char.IsLetterOrDigit(c) || c == '-' || c == '_') sb.Append(c);
                else sb.Append('_');
            }

            var cleaned = sb.ToString().Trim('_');
            return cleaned.Length == 0 ? null : cleaned;
        }

        /// <summary>
        /// The AP save root. Deliberately built from Application.persistentDataPath, not
        /// Constants.persistentDataPath, so it does not re-enter the patched getter.
        /// </summary>
        internal static string SlotRoot()
        {
            return Path.Combine(Path.Combine(Application.persistentDataPath, ApFolder), SlotFolder());
        }

        /// <summary>
        /// The live SaveFileManager, captured when it first enumerates saves. It is a
        /// ScriptableObject rather than a singleton, so there is no static accessor and no
        /// reliable way to find it other than catching it as it runs.
        /// </summary>
        internal static SaveFileManager Manager { get; set; }

        /// <summary>
        /// Re-runs the game's own save enumeration against the now-known seed folder, then
        /// re-derives the active autosave the same way SaveFileManager.Setup does.
        ///
        /// Calls the game's LoadAllSaveFiles rather than reimplementing it, so the save
        /// list is built by exactly the code that normally builds it - including its
        /// .bac fallback and per-mode bucketing.
        /// </summary>
        private static void RescanSaveFiles()
        {
            if (Manager == null)
            {
                // Nothing has enumerated yet; SaveFileManager.Setup will do it against the
                // correct folder on its own.
                return;
            }

            try
            {
                var loadAll = AccessTools.Method(typeof(SaveFileManager), "LoadAllSaveFiles");
                if (loadAll == null)
                {
                    Plugin.Log.LogWarning("[SaveIso] LoadAllSaveFiles not found; save list not refreshed.");
                    return;
                }

                // Empty the per-mode buckets WITHOUT removing them: LoadAllSaveFiles indexes
                // into buckets that Setup created, so clearing the outer dictionary makes
                // the reload throw KeyNotFoundException and leaves no save list at all.
                if (Manager.loadedSaveGames != null)
                {
                    foreach (var bucket in Manager.loadedSaveGames.Values) bucket?.Clear();
                }

                if (Manager.autoSaveGames != null)
                {
                    foreach (var mode in new List<GameMode>(Manager.autoSaveGames.Keys))
                    {
                        Manager.autoSaveGames[mode] = null;
                    }
                }

                loadAll.Invoke(Manager, null);

                RestoreActiveSaveGame();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[SaveIso] Could not refresh the save list: {e}");
            }
        }

        /// <summary>
        /// Points ActiveSaveGame at the autosave for the mode the player last used, which
        /// is what decides whether the menu offers Resume and which game it resumes.
        /// </summary>
        private static void RestoreActiveSaveGame()
        {
            if (Manager?.autoSaveGames == null) return;

            var session = OverwritingSingleton<GameSession>.Instance;
            GameMode mode = null;

            if (session != null)
            {
                mode = session.GameMode;
            }
            else
            {
                // Mirrors SaveFileManager.Setup: fall back to the last-played mode. This
                // reads an un-isolated PlayerPref, but it only names a mode, not a save.
                var id = (GameModeId)PlayerPrefsAccessor.GetInt("LastPlayedGameMode", 0);
                foreach (var kv in Manager.autoSaveGames)
                {
                    if (kv.Key != null && kv.Key.id == id) { mode = kv.Key; break; }
                }
            }

            if (mode == null || !Manager.autoSaveGames.ContainsKey(mode))
            {
                Plugin.Log.LogInfo("[SaveIso] No autosaving mode active; Resume left alone.");
                return;
            }

            var autoSave = Manager.autoSaveGames[mode];
            Manager.ActiveSaveGame = autoSave;

            Plugin.Log.LogWarning(
                $"[SaveIso] Save list rebuilt for seed {SeedName}: " +
                $"{(autoSave == null ? "no autosave" : "autosave '" + autoSave.fileName + "'")} for {mode.id}.");
        }
    }
}
