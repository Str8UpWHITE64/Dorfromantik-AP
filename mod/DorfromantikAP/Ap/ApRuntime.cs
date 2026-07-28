using System;
using HarmonyLib;

namespace DorfromantikAP.Ap
{
    /// <summary>
    /// Ties the Archipelago connection to the game's lifecycle.
    ///
    /// The plugin's own MonoBehaviour never ticks in Dorfromantik - the host GameObject is
    /// destroyed during startup - so there is no Update to pump the connection from.
    /// TileStack, however, is an ordinary scene component with a working Update, so a
    /// Harmony postfix on it provides the main thread whenever a mode scene is loaded
    /// (including the one the main menu loads in the background).
    /// </summary>
    [HarmonyPatch]
    internal static class ApRuntime
    {
        private static bool _connectAttempted;
        private static float _nextRetry;

        internal static void ResetForNewSession()
        {
            _connectAttempted = false;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(TileStack), "Update")]
        private static void TileStack_Update()
        {
            if (!Plugin.ApModeEnabled.Value) return;
            if (!Plugin.ApConnect.Value) return;

            EnsureConnected();

            // Slot data MUST be applied before draining the item queue. Archipelago sends
            // the whole received-item history immediately on connect, so those items are
            // usually already queued by the time we get here - and without slot data the
            // mod cannot map their names to terrain and would discard the lot.
            if (ApClient.JustConnected)
            {
                ApClient.JustConnected = false;
                ApplySlotData();
            }

            // Pump even while disconnected: the connect thread reports its progress and
            // failures through the same queue.
            ApClient.Pump();

            if (!ApClient.IsConnected) return;

            ApRewards.RetryPending();
            ApCheckPatches.PollForUndo();
        }

        private static void EnsureConnected()
        {
            if (ApClient.IsConnected || ApClient.IsConnecting) return;

            // Retry on a timer rather than every frame: a refused connection would
            // otherwise spawn one connect attempt per frame.
            var now = UnityEngine.Time.unscaledTime;
            if (_connectAttempted && now < _nextRetry) return;

            _connectAttempted = true;
            _nextRetry = now + Plugin.ApReconnectSeconds.Value;

            var host = Plugin.ApHost.Value;
            var port = Plugin.ApPort.Value;
            var slot = Plugin.ApSlot.Value;

            if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(slot))
            {
                Plugin.Log.LogWarning("[AP] Host or Slot is empty; not connecting.");
                return;
            }

            Plugin.Log.LogInfo($"[AP] Connecting to {host}:{port} as '{slot}'...");
            ApClient.BeginConnect(host, port, slot, Plugin.ApPassword.Value, Plugin.ApUseTls.Value);
        }

        private static void ApplySlotData()
        {
            try
            {
                // Must come first: it moves the save root to this seed's folder, and the
                // progress file lives under that root. Without it, a new seed would load
                // the previous seed's counters and immediately send checks the player
                // never earned here.
                SaveIsolation.SetSeed(ApClient.SeedName);

                ApInventory.ApplySlotData(ApClient.SlotData);
                ApSlotConfig.Apply(ApClient.SlotData);

                // Must come after the slot config: re-sending everything already earned
                // needs to know which locations exist and what their thresholds are.
                ApProgress.OnConnected();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[AP] Applying slot data threw: {e}");
            }
        }

        internal static void HandleItem(string itemName)
        {
            if (!ApInventory.Ready)
            {
                Plugin.Log.LogWarning($"[AP] Item '{itemName}' arrived before slot data; ignored.");
                return;
            }

            ApInventory.Grant(itemName);
        }

        internal static void HandleInventoryChanged()
        {
            Plugin.Log.LogInfo($"[AP] Inventory: {ApInventory.Describe()}");
        }
    }
}
