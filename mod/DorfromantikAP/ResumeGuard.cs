using Dorfromantik.UI.MainMenu;
using HarmonyLib;

namespace DorfromantikAP
{
    /// <summary>
    /// Disables the main menu's Resume button while AP mode is on.
    ///
    /// Resume does not load a save. The main menu runs a live game session as its backdrop,
    /// and Resume simply dismisses the menu and hands that session to the player. In AP mode
    /// the backdrop is dealt before Archipelago answers, so it holds the offline stand-in
    /// deck - a run the player never started and whose tiles are not their inventory.
    ///
    /// Starting a game from Your Games is unaffected: that re-deals the stack from the live
    /// inventory, which clears the flag before the menu closes.
    /// </summary>
    [HarmonyPatch]
    internal static class ResumeGuard
    {
        [HarmonyPrefix]
        [HarmonyPatch(typeof(MainMenuUi), nameof(MainMenuUi.SwitchToScreen),
            new[] { typeof(MainMenuScreenType), typeof(bool) })]
        private static bool MainMenuUi_SwitchToScreen(MainMenuScreenType newActiveScreenType)
        {
            if (!Plugin.ApModeEnabled.Value) return true;
            if (newActiveScreenType != MainMenuScreenType.None) return true;
            if (!ApDeck.CurrentRunIsOffline) return true;

            Plugin.Log.LogWarning(
                "[Resume] Blocked - the run behind the menu was dealt before Archipelago " +
                "connected, so it is the offline stand-in deck. Start a new game instead.");
            return false;
        }
    }
}
