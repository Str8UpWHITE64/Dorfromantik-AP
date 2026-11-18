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

            if (!ApMode.On) return;
            ApCheckPatches.PollForUndo();
        }

        /// <summary>The per-frame pump. Runs at most once a frame, whichever Update calls first.</summary>
        private static void Tick()
        {
            var frame = UnityEngine.Time.frameCount;
            if (frame == _lastTickFrame) return;
            _lastTickFrame = frame;

            // The connection window lives outside AP mode: it is how you get in and out.
            ConnectionWindow.Tick();

            if (!ApMode.On) return;

            EnsureConnected();
            Drain();
            ApOverlay.Tick();
            LogStateIfDue();

            if (!ApClient.IsConnected) return;

            ApRewards.RetryPending();
        }

        private const float StateEverySeconds = 300f;
        private static float _nextState = -1f;
        private static float _connectState = -1f;

        /// <summary>
        /// Writes a state line shortly after a connect (once the replayed item history has
        /// been taken in) and then every five minutes. Rides the same per-frame pump as
        /// everything else, because the plugin's own MonoBehaviour never ticks.
        /// </summary>
        private static void LogStateIfDue()
        {
            var now = UnityEngine.Time.unscaledTime;

            if (_connectState > 0f && now >= _connectState)
            {
                _connectState = -1f;
                _nextState = now + StateEverySeconds;
                ApLog.Snapshot(StatePhase());
                return;
            }

            if (_nextState < 0f) _nextState = now + StateEverySeconds;
            if (now < _nextState) return;

            _nextState = now + StateEverySeconds;
            ApLog.Snapshot(StatePhase());
        }

        private static string StatePhase() => ApOverlay.LiveStack != null ? "in_game" : "menu";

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
                ApClient.ItemIndex = 0;
                // The server replays the received-item history just after login; the first
                // state line waits until it has been taken in.
                _connectState = ApClient.ConnectedAt + 3.5f;
                ApplySlotData();
            }

            // Pump even while disconnected: the connect thread reports its progress and
            // failures through the same queue.
            ApClient.Pump();
        }

        private static void EnsureConnected()
        {
            if (ApClient.IsConnected || ApClient.IsConnecting) return;

            // Nothing connects until the player presses Connect (or Enter) in the window.
            if (!ConnectionWindow.ConnectRequested) return;

            // Retry on a timer rather than every frame: a refused connection would
            // otherwise spawn one connect attempt per frame.
            var now = UnityEngine.Time.unscaledTime;
            if (_connectAttempted && now < _nextRetry) return;

            _connectAttempted = true;

            // Back off while it keeps failing: the configured gap, then double it each miss,
            // up to a minute. A server restart usually clears within a couple of tries; a
            // wrong slot name never will, and need not be hammered every 10 seconds.
            var gap = Math.Max(2f, Plugin.ApReconnectSeconds.Value);
            for (var i = 1; i < ApClient.ConsecutiveFailures && gap < 60f; i++) gap *= 2f;
            _nextRetry = now + Math.Min(gap, Math.Max(60f, Plugin.ApReconnectSeconds.Value));

            var host = Plugin.ApHost.Value;
            var port = Plugin.ApPort.Value;
            var slot = Plugin.ApSlot.Value;

            if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(slot))
            {
                Plugin.Log.LogWarning("[AP] Host or Slot is empty; not connecting.");
                return;
            }

            Plugin.Log.LogInfo($"[AP] Connecting to {host}:{port} as '{slot}'...");
            ApLog.Info("conn", ApClient.HadConnection
                ? $"Reconnecting to {host}:{port} as {slot} (attempt after {ApClient.ConsecutiveFailures} failure(s))"
                : $"Connecting to {host}:{port} as {slot}");
            ApClient.BeginConnect(host, port, slot, Plugin.ApPassword.Value, Plugin.ForcedScheme());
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
                ProfileReload.Sync("seed known");

                CheckVersion(ApClient.SlotData);

                ApInventory.ApplySlotData(ApClient.SlotData);
                ApTraps.OnConnected(ApClient.SlotData);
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

        /// <summary>
        /// Warns when the seed's apworld and this mod are different versions. Never blocks
        /// play. Seeds made before the apworld sent its version lack the key; that means
        /// "unknown" and produces no warning.
        /// </summary>
        private static void CheckVersion(System.Collections.Generic.Dictionary<string, object> slotData)
        {
            ApClient.VersionWarning = null;

            if (slotData == null || !slotData.TryGetValue("apworld_version", out var raw) || raw == null)
                return;

            var theirs = Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture)?.Trim();
            if (string.IsNullOrEmpty(theirs)) return;

            var mine = Plugin.PluginVersion;
            if (SameVersion(theirs, mine)) return;

            ApClient.VersionWarning = $"Mod v{mine} and apworld v{theirs} differ";
            Plugin.Log.LogWarning($"[AP] Version mismatch: mod v{mine}, apworld v{theirs}.");
            ApLog.Warn("start", $"Mod {mine} and apworld {theirs} are different versions");
            ApOverlay.Push("error", ApClient.VersionWarning);
        }

        private static bool SameVersion(string a, string b)
        {
            if (Version.TryParse(a, out var va) && Version.TryParse(b, out var vb)) return va == vb;
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        internal static void HandleItem(string itemName)
        {
            if (!ApInventory.Ready)
            {
                Plugin.Log.LogWarning($"[AP] Item '{itemName}' arrived before slot data; ignored.");
                return;
            }

            // Traps are tracked by their place in the received history so a replay never
            // applies one twice. Everything else is rebuilt from scratch on each connection.
            var live = UnityEngine.Time.unscaledTime - ApClient.ConnectedAt > 3f;
            if (ApTraps.TryReceive(itemName, ApClient.ItemIndex, live)) return;

            ApInventory.Grant(itemName);
        }

        internal static void HandleInventoryChanged()
        {
            Plugin.Log.LogInfo($"[AP] Inventory: {ApInventory.Describe()}");
            ApLog.Debug("items", $"Inventory: {ApInventory.Describe()}");
        }
    }
}
