using System;
using Dorfromantik.UI.MainMenu;
using HarmonyLib;

namespace DorfromantikAP
{
    /// <summary>
    /// Disables the main menu's Resume button while AP mode is on.
    ///
    /// Resume does not load a save. The main menu runs a live session as its backdrop,
    /// and Resume simply dismisses the menu and hands that session to the player. In AP mode
    /// the backdrop is dealt before Archipelago answers, so it holds the offline stand-in
    /// deck - a run the player never started and whose tiles are not their inventory.
    ///
    /// Starting a game from Your Games is unaffected. Once its scene has loaded, the menu
    /// closes itself through the same SwitchToScreen(None) call, before the new run's stack
    /// is dealt - so at that moment the flag still describes the old backdrop, and the
    /// close has to be let through regardless.
    /// </summary>
    [HarmonyPatch]
    internal static class ResumeGuard
    {
        /// <summary>True while the menu is closing itself after a scene load.</summary>
        private static bool _closingAfterSceneLoad;

        [HarmonyPrefix]
        [HarmonyPatch(typeof(MainMenuUi), "SceneLoadFinished")]
        private static void MainMenuUi_SceneLoadFinished_Prefix()
        {
            _closingAfterSceneLoad = true;
        }

        [HarmonyFinalizer]
        [HarmonyPatch(typeof(MainMenuUi), "SceneLoadFinished")]
        private static Exception MainMenuUi_SceneLoadFinished_Finalizer(Exception __exception)
        {
            _closingAfterSceneLoad = false;
            return __exception;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(MainMenuUi), nameof(MainMenuUi.SwitchToScreen),
            new[] { typeof(MainMenuScreenType), typeof(bool) })]
        private static bool MainMenuUi_SwitchToScreen(MainMenuScreenType newActiveScreenType)
        {
            if (!Plugin.ApModeEnabled.Value) return true;
            if (newActiveScreenType != MainMenuScreenType.None) return true;
            if (_closingAfterSceneLoad) return true;
            if (!ApDeck.CurrentRunIsOffline) return true;

            Plugin.Log.LogWarning(
                "[Resume] Blocked - the run behind the menu was dealt before Archipelago " +
                "connected, so it is the offline stand-in deck. Start a new game instead.");
            return false;
        }
    }
}
