using System;
using System.IO;
using System.Text;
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
    /// LIMITATION: PlayerPrefs are NOT isolated. Highscores, LastPlayedGameMode and
    /// CustomModeConfigString still live in the shared registry keys.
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
            if (!Plugin.ApModeEnabled.Value) return;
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
        }

        internal static void ClearSeed()
        {
            SeedName = null;
        }

        /// <summary>
        /// Folder name for the current slot, qualified by seed when one is known.
        ///
        /// Offline play falls back to the slot name alone, so simply not connecting keeps
        /// using a single stable folder rather than scattering saves.
        /// </summary>
        internal static string SlotFolder()
        {
            var slot = Sanitize(Plugin.ApSlotName.Value);
            if (string.IsNullOrEmpty(slot)) slot = "default";

            return string.IsNullOrEmpty(SeedName) ? slot : slot + "_" + SeedName;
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
    }
}
