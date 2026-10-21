using System;
using Dorfromantik;
using HarmonyLib;

namespace DorfromantikAP.Ap
{
    /// <summary>
    /// Ties the Archipelago connection to the game's lifecycle.
    ///
    /// The plugin's own MonoBehaviour never ticks in Dorfromantik - the host GameObject is
    /// destroyed during startup - so there is no Update to pump the connection from.
    /// Instead the pump rides two game Updates:
    ///   - UiSelectionManager sits on the EventSystem and runs on the main menu, in runs
    ///     and across scene loads. TileStack.Update alone was not enough: it stops a couple
    ///     of frames after the menu comes up, so items, connects and retries stalled there.
    ///   - TileStack.Update, as a fallback, and for undo detection, which only makes sense
    ///     while a run is live (the game zeroes its flag counter while a new scene loads).
    /// </summary>
    [HarmonyPatch]
    internal static class ApRuntime
    {
        private static bool _connectAttempted;
        private static float _nextRetry;
        private static int _lastTickFrame = -1;

        internal static void ResetForNewSession()
        {
            _connectAttempted = false;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(UiSelectionManager), "Update")]
        private static void UiSelectionManager_Update()
        {
            Tick();
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(TileStack), "Update")]
        private static void TileStack_Update(TileStack __instance)
        {
            ApOverlay.NoteStack(__instance);
            Tick();

            if (!Plugin.ApModeEnabled.Value) return;
            ApCheckPatches.PollForUndo();
        }

        /// <summary>The per-frame pump. Runs at most once a frame, whichever Update calls first.</summary>
        private static void Tick()
        {
            if (!Plugin.ApModeEnabled.Value) return;

            var frame = UnityEngine.Time.frameCount;
            if (frame == _lastTickFrame) return;
            _lastTickFrame = frame;

            EnsureConnected();
            Drain();
            ApOverlay.Tick();

            if (!ApClient.IsConnected) return;

            ApRewards.RetryPending();
        }

        /// <summary>
        /// Applies a finished connect and everything queued since the last frame. Also
        /// called right before a new run is dealt, so nothing that has already arrived
        /// misses the deal.
        /// </summary>
        internal static void Drain()
        {
            // Slot data MUST be applied before draining the item queue. Archipelago sends
            // the whole received-item history immediately on connect, so those items are
            // usually already queued by the time we get here - and without slot data the
            // mod cannot map their names to terrain and would discard the lot.
            if (ApClient.JustConnected)
            {
                ApClient.JustConnected = false;
                ApClient.ConnectedAt = UnityEngine.Time.unscaledTime;
                ApplySlotData();
            }

            // Pump even while disconnected: the connect thread reports its progress and
            // failures through the same queue.
            ApClient.Pump();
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
