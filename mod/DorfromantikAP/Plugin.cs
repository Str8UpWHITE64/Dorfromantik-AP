using System;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace DorfromantikAP
{
    /// <summary>
    /// Entry point: reads the config, then applies every patch class.
    ///
    /// The config is deliberately small. Anything a seed depends on comes from the server
    /// rather than from a setting, so a player cannot produce a run their own multiworld
    /// disagrees with; what remains is the room to connect to (also editable in the
    /// in-game connection window) and a few troubleshooting knobs.
    /// </summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "io.github.dorfromantik.archipelago";
        public const string PluginName = "Dorfromantik Archipelago";
        public const string PluginVersion = "1.0.0";

        internal static ManualLogSource Log;

        // ------------------------------------------------------------------ what a player sets
        internal static ConfigEntry<string> ApHost;
        internal static ConfigEntry<int> ApPort;
        internal static ConfigEntry<string> ApSlot;
        internal static ConfigEntry<string> ApPassword;
        internal static ConfigEntry<string> ApUseTls;

        /// <summary>Connect on its own at startup. Off: wait for Connect in the connection window.</summary>

        // ---------------------------------------------------------------------- advanced
        internal static ConfigEntry<float> ApReconnectSeconds;
        internal static ConfigEntry<float> ApConnectTimeout;
        internal static ConfigEntry<bool> ApTraceExceptions;

        /// <summary>Adds DEBUG lines (raw packets, every queued message) to the AP log file.</summary>
        internal static ConfigEntry<bool> DebugLog;

        /// <summary>The on-screen status line and item pop-ups.</summary>
        internal static ConfigEntry<bool> ShowOverlay;

        /// <summary>
        /// Writes the game's own tables and this mod's measurements to JSON beside the
        /// plugin. One switch for the whole research toolkit, which is off for players: it
        /// is how the tuning constants were derived, and how they would be re-derived if a
        /// game update moved them.
        /// </summary>
        internal static ConfigEntry<bool> DebugDumps;

        // ------------------------------------------------------------------------ fixed
        // Formerly settings, now constants. Each is either load-bearing for the randomizer
        // (so making it optional only creates broken seeds) or a research knob no player
        // has a reason to touch.

        /// <summary>Restrict the quest pool to owned terrain. Core to how gating works.</summary>
        internal const bool GateQuestPool = true;

        /// <summary>
        /// Chance a drawn tile is a flag tile. The vanilla curve decays to 0.05, which
        /// starves a short AP deck of the flags its checks are made of.
        /// </summary>
        internal const float QuestTileProbability = 0.2f;

        private ConfigFile _cfg;

        /// <summary>The config file, for the connection window to save through.</summary>
        internal static ConfigFile Config { get; private set; }

        internal static void SaveConfig() => Config?.Save();

        /// <summary>
        /// null when the scheme should be guessed from the host, which is the default.
        /// Anything unrecognised counts as auto rather than failing over a typo.
        /// </summary>
        internal static bool? ForcedScheme()
        {
            var value = (ApUseTls.Value ?? "auto").Trim().ToLowerInvariant();
            if (value == "wss" || value == "true") return true;
            if (value == "ws" || value == "false") return false;
            return null;
        }
        /// <summary>The scheme setting in words for the log: auto, ws or wss.</summary>
        private static string SchemeText()
        {
            var forced = ForcedScheme();
            return forced == null ? "auto" : forced.Value ? "wss" : "ws";
        }

        private Harmony _harmony;
        private int _tickCount;

        private void Awake()
        {
            Log = Logger;

            // BepInEx names the config after the plugin GUID by default, which produces
            // "io.github.dorfromantik.archipelago.cfg" - accurate and unhelpful. Players
            // have to find and edit this file, so it gets a name they can recognise.
            _cfg = new ConfigFile(
                Path.Combine(Paths.ConfigPath, "DorfromantikAP.cfg"), true, Info.Metadata);

            // Nothing is written until SaveConfig: the connection window applies what the player
            // typed at once, but only writes it to the file after a connection has worked, so
            // a typo never replaces a good config.
            _cfg.SaveOnConfigSet = false;

            // ------------------------------------------------------------ [Archipelago]
            // Bound in the order a player reads them; BepInEx sorts sections but not entries.

            ApHost = _cfg.Bind(
                "Archipelago", "Host", "archipelago.gg",
                "Server hostname. Use 'localhost' for a server running on this machine.");

            ApPort = _cfg.Bind(
                "Archipelago", "Port", 38281,
                "Server port. Rooms on archipelago.gg give you one when you host.");

            ApSlot = _cfg.Bind(
                "Archipelago", "Slot", "",
                "Your player name in the multiworld, exactly as it appears in your YAML.");

            ApPassword = _cfg.Bind(
                "Archipelago", "Password", "",
                "Room password. Leave empty if the room has none.");

            ApUseTls = _cfg.Bind(
                "Archipelago", "UseTls", "auto",
                "auto, ws or wss. Leave on auto: the scheme is guessed from the host (ws for " +
                "localhost, wss otherwise) and the other is tried if that fails, so there is " +
                "nothing to get wrong. Set it explicitly only to force one.");

            ShowOverlay = _cfg.Bind(
                "Archipelago", "ShowOverlay", true,
                "Show a small status line (connection, tiles left, next checks) and pop-ups " +
                "for items you receive and checks you send.");

            // ------------------------------------------------------- [Troubleshooting]

            ApReconnectSeconds = _cfg.Bind(
                "Troubleshooting", "ReconnectSeconds", 10f,
                "Seconds to wait between connection attempts.");

            ApConnectTimeout = _cfg.Bind(
                "Troubleshooting", "ConnectTimeoutSeconds", 30f,
                "How long to allow for the socket handshake and for the login exchange, " +
                "each. The client library's own helper hardcodes 4 seconds, which is not " +
                "always enough under Unity's Mono.");

            ApTraceExceptions = _cfg.Bind(
                "Troubleshooting", "TraceExceptions", true,
                "Log exceptions thrown inside the client library even when nothing observes " +
                "them. Its receive loop is fire-and-forget, so a fault there is otherwise " +
                "completely silent. Leave on unless the log is too noisy.");

            DebugLog = _cfg.Bind(
                "Troubleshooting", "DebugLog", false,
                "Add detailed DEBUG lines to the AP log (BepInEx\\DorfromantikAP\\logs). " +
                "The log is always written; this only adds the noisy lines.");

            DebugDumps = _cfg.Bind(
                "Troubleshooting", "DebugDumps", false,
                "Write the game's reward, quest and tuning tables - plus this mod's own " +
                "deck and connectivity measurements - to JSON files beside the plugin. " +
                "Read-only, and only useful for developing the randomizer itself.");

            Config = _cfg;
            _cfg.Save();   // writes any entry this version added to an older file

            Log.LogInfo($"{PluginName} v{PluginVersion} starting up.");

            // The readable per-session log. It also copies this plugin's warnings and errors
            // from the BepInEx log, stacks included.
            BepInEx.Logging.Logger.Listeners.Add(new Ap.ApLog.ErrorMirror());
            Ap.ApLog.Info("start", $"{PluginName} {PluginVersion} started. " +
                                   $"Game {UnityEngine.Application.version}, " +
                                   $"BepInEx {typeof(BaseUnityPlugin).Assembly.GetName().Version}, " +
                                   $"apworld {PluginVersion} expected");
            Ap.ApLog.Info("start", $"Writing this log to {Ap.ApLog.RelativePath}");
            Ap.ApLog.Info("config", $"Server {ApHost.Value}:{ApPort.Value}, slot " +
                                    $"{(string.IsNullOrEmpty(ApSlot.Value) ? "(not set)" : ApSlot.Value)}, " +
                                    $"password {(string.IsNullOrEmpty(ApPassword.Value) ? "not set" : "set")}, " +
                                    $"scheme {SchemeText()}, overlay {(ShowOverlay.Value ? "on" : "off")}, " +
                                    $"debug log {(DebugLog.Value ? "on" : "off")}");
            // Every launch starts with the randomizer on. The connection window's Vanilla
            // button turns it off for the session only; nothing about it is saved.
            Log.LogWarning($"AP MODE ACTIVE - slot '{SaveIsolation.SlotFolder()}'. Saves are " +
                           "redirected and vanilla tile rewards are disabled.");
            Log.LogWarning($"AP save root: {SaveIsolation.SlotRoot()}");

            LogAssemblyIdentity();

            // If the host object does not survive the first scene load, Update() stops and
            // OnDestroy() tears the patches back down. Make survival explicit rather than
            // assuming the loader arranged it.
            UnityEngine.Object.DontDestroyOnLoad(gameObject);
            Log.LogInfo($"Host GameObject '{gameObject.name}' in scene " +
                        $"'{gameObject.scene.name}' marked DontDestroyOnLoad.");

            _harmony = new Harmony(PluginGuid);

            // Each class is patched independently so one bad patch cannot take the mod with
            // it. A single PatchAll throwing - AmbiguousMatchException on an overload is the
            // easy way to do it - used to abort Awake here, silently leaving every class
            // below it unpatched. That presents as the game running with no deck override
            // and no Archipelago connection, with nothing in the log to say why.
            PatchOrWarn(typeof(DiagnosticPatches));
            PatchOrWarn(typeof(TileDeckExperiment));
            PatchOrWarn(typeof(ElementYieldDumper.Trigger));
            PatchOrWarn(typeof(QuestDumper.Trigger));
            PatchOrWarn(typeof(ConfigDumper.Trigger));
            PatchOrWarn(typeof(SaveIsolation));
            PatchOrWarn(typeof(ProfileReload));
            PatchOrWarn(typeof(ResumeGuard));
            PatchOrWarn(typeof(TileEconomyPatches));
            PatchOrWarn(typeof(RunSummary));
            PatchOrWarn(typeof(ApDeck));
            PatchOrWarn(typeof(QuestTileDumper.Trigger));
            PatchOrWarn(typeof(DeckYieldSampler.Trigger));
            PatchOrWarn(typeof(ConnectivityProbe));
            PatchOrWarn(typeof(Ap.ApRuntime));
            PatchOrWarn(typeof(Ap.ApSocketProbe));
            PatchOrWarn(typeof(Ap.ApCheckPatches));
            LeaderboardGuard.Apply(_harmony);

            Ap.ApClient.OnItemReceived += Ap.ApRuntime.HandleItem;
            Ap.ApClient.OnConnected += Ap.ApRuntime.HandleInventoryChanged;

            // Log the resolved targets by name, not just a count. A bare count is
            // indistinguishable from patches that bound to nothing we care about.
            var patched = _harmony.GetPatchedMethods().ToList();
            Log.LogInfo($"Harmony bound {patched.Count} method(s):");
            foreach (var method in patched)
            {
                Log.LogInfo($"  -> {method.DeclaringType?.FullName}.{method.Name} " +
                            $"[decl asm: {method.DeclaringType?.Assembly.GetName().Name}]");
            }

            if (patched.Count == 0)
            {
                Log.LogError("No methods were patched — diagnostics will produce no output.");
            }
        }

        /// <summary>
        /// Applies one class's patches, reporting a failure loudly instead of letting it
        /// abort the rest of startup. Whatever else broke, the mod carries on.
        /// </summary>
        private void PatchOrWarn(Type type)
        {
            try
            {
                _harmony.PatchAll(type);
            }
            catch (Exception e)
            {
                Log.LogError($"PATCH FAILED for {type.Name} - that feature is disabled " +
                             $"for this session, the rest of the mod continues: {e}");
            }
        }

        /// <summary>
        /// If our compile-time reference to Assembly-CSharp resolves to a different
        /// assembly instance than the one Unity loaded, Harmony will happily patch our
        /// copy's methods while the game runs the other copy — patches report success
        /// and never fire. This makes that situation visible.
        /// </summary>
        private void LogAssemblyIdentity()
        {
            try
            {
                var rewardLibraryAsm = typeof(RewardLibrary).Assembly;
                Log.LogInfo($"typeof(RewardLibrary).Assembly = {rewardLibraryAsm.FullName}");
                Log.LogInfo($"  location: '{rewardLibraryAsm.Location}'");

                var loaded = AppDomain.CurrentDomain.GetAssemblies()
                    .Where(a => a.GetName().Name == "Assembly-CSharp")
                    .ToList();

                Log.LogInfo($"Assembly-CSharp copies loaded in AppDomain: {loaded.Count}");
                foreach (var asm in loaded)
                {
                    var same = ReferenceEquals(asm, rewardLibraryAsm) ? " <-- ours" : "";
                    Log.LogInfo($"  {asm.FullName} @ '{asm.Location}'{same}");
                }

                if (loaded.Count > 1)
                {
                    Log.LogError("Multiple Assembly-CSharp copies are loaded. Harmony patches will not " +
                                 "affect the game's copy.");
                }
            }
            catch (Exception e)
            {
                Log.LogError($"Assembly identity check failed: {e}");
            }
        }

        /// <summary>
        /// Patch-independent fallback: poll for the progression ScriptableObjects and dump
        /// them as soon as they exist. This gets us the Phase 2 data even if patching is
        /// misbehaving, and it doubles as evidence about which mechanism actually works.
        /// </summary>
        /// <summary>
        /// NOTE: this never runs. Dorfromantik destroys the BepInEx host GameObject
        /// shortly after startup (even with DontDestroyOnLoad applied), so the plugin
        /// component gets no Update, no coroutines, and no OnGUI.
        ///
        /// Consequence for later phases: the Archipelago client cannot live on this
        /// MonoBehaviour. It needs either a GameObject we create and re-create ourselves,
        /// or a plain background thread marshalling work into Harmony patch callbacks.
        /// </summary>
        private void Update()
        {
            if (_tickCount < 3)
            {
                _tickCount++;
                Log.LogInfo($"Update() tick {_tickCount} at t={UnityEngine.Time.unscaledTime:F1}s");
            }
        }

        private void OnDestroy()
        {
            // Deliberately does NOT unpatch. An earlier version called UnpatchSelf() here,
            // which silently removed every patch before the main menu initialised and made
            // the mod look like it had bound correctly while doing nothing.
            Log.LogWarning("OnDestroy() called on the plugin host - patches are left in place.");
        }
    }
}
