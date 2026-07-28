using System;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace DorfromantikAP
{
    /// <summary>
    /// Phase 1 scaffold: proves the BepInEx + Harmony toolchain end to end.
    ///
    /// This build is deliberately READ-ONLY. It never writes a save file and never
    /// alters reward or challenge state, so it cannot damage existing progress.
    /// Save redirection lands in Phase 4, gated behind <see cref="ApModeEnabled"/>.
    /// </summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "io.github.dorfromantik.archipelago";
        public const string PluginName = "Dorfromantik Archipelago";
        public const string PluginVersion = "0.1.0";

        internal static ManualLogSource Log;

        /// <summary>
        /// Master switch for anything that mutates game state. Phase 1 honours this by
        /// simply having nothing to switch on; every later phase must check it before
        /// touching rewards, challenges, or save paths.
        /// </summary>
        internal static ConfigEntry<bool> ApModeEnabled;
        internal static ConfigEntry<string> ApSlotName;
        internal static ConfigEntry<bool> ApConnect;
        internal static ConfigEntry<string> ApHost;
        internal static ConfigEntry<int> ApPort;
        internal static ConfigEntry<string> ApSlot;
        internal static ConfigEntry<string> ApPassword;
        internal static ConfigEntry<float> ApReconnectSeconds;
        internal static ConfigEntry<bool> ApUseTls;
        internal static ConfigEntry<bool> ApProbeSocket;
        internal static ConfigEntry<float> ApConnectTimeout;
        internal static ConfigEntry<bool> ApTraceExceptions;

        internal static ConfigEntry<bool> DumpProgressionTables;
        internal static ConfigEntry<bool> LogSavePaths;
        internal static ConfigEntry<string> TestInventory;
        internal static ConfigEntry<float> QuestTileProbability;
        internal static ConfigEntry<bool> GateQuestPool;
        internal static ConfigEntry<bool> SampleDeckYield;
        internal static ConfigEntry<int> SampleDeckCount;
        internal static ConfigEntry<string> SampleInventories;
        internal static ConfigEntry<bool> MeasureConnectivity;
        internal static ConfigEntry<int> ConnectivitySampleInterval;
        internal static ConfigEntry<bool> ProbeAutoPlacer;
        internal static ConfigEntry<bool> AutoPlay;
        internal static ConfigEntry<bool> AutoPlaySmart;
        internal static ConfigEntry<float> AutoPlayInterval;
        internal static ConfigEntry<int> AutoPlayQuestValueWeight;
        internal static ConfigEntry<int> AutoPlayQuestFulfilledWeight;
        internal static ConfigEntry<int> AutoPlayPerfectEdgeWeight;
        internal static ConfigEntry<ForcedTerrain> ForceTerrain;
        internal static ConfigEntry<bool> DumpElementYield;
        internal static ConfigEntry<bool> DumpQuests;
        internal static ConfigEntry<bool> DumpConfig;
        internal static ConfigEntry<bool> DumpQuestTiles;

        private Harmony _harmony;
        private int _tickCount;

        private void Awake()
        {
            Log = Logger;


            ApModeEnabled = Config.Bind(
                "General", "ApModeEnabled", false,
                "Enable Archipelago mode. While false the mod is strictly read-only and vanilla play is " +
                "completely untouched. While true: saves are redirected into a per-slot Archipelago " +
                "folder, and the vanilla tile faucets (perfect placement, quest rewards) are disabled " +
                "so run length is bounded by the AP inventory.");

            ApSlotName = Config.Bind(
                "General", "ApSlotName", "default",
                "Slot/seed name. Saves for this slot live under " +
                "<persistentDataPath>/Archipelago/<slot>/, keeping seeds separate from each other and " +
                "from vanilla. Only letters, digits, '-' and '_' are kept.");

            DumpProgressionTables = Config.Bind(
                "Diagnostics", "DumpProgressionTables", true,
                "Dump the reward and challenge tables to progression_dump.json once loaded. Read-only.");

            LogSavePaths = Config.Bind(
                "Diagnostics", "LogSavePaths", false,
                "Log every save/load path the game resolves. Read-only reconnaissance for save isolation, " +
                "which is now done - this fires several times per placement and drowns out everything else.");

            DumpElementYield = Config.Bind(
                "Diagnostics", "DumpElementYield", true,
                "Dump the per-(GroupType, SegmentType) element yield table to element_yield.json " +
                "when a run starts. Read-only; this is the input for Archipelago logic.");

            DumpQuests = Config.Bind(
                "Diagnostics", "DumpQuests", true,
                "Dump quest definitions (targets, difficulty scaling, tile rewards) and GroupType " +
                "metadata to quest_dump.json when a run starts. Read-only.");

            ApConnect = Config.Bind(
                "Archipelago", "Connect", false,
                "Connect to an Archipelago server. When false the mod runs offline against " +
                "TestInventory, which is how all the deck and terrain work was developed and tested.");

            ApHost = Config.Bind("Archipelago", "Host", "localhost", "Archipelago server hostname.");
            ApPort = Config.Bind("Archipelago", "Port", 38281, "Archipelago server port.");
            ApSlot = Config.Bind("Archipelago", "Slot", "", "Your slot name in the multiworld.");
            ApPassword = Config.Bind("Archipelago", "Password", "", "Room password, if the room has one.");

            ApUseTls = Config.Bind(
                "Archipelago", "UseTls", false,
                "Connect with wss:// instead of ws://. Local servers and most self-hosted rooms are " +
                "plain ws; hosted rooms on archipelago.gg need this on.");

            ApTraceExceptions = Config.Bind(
                "Archipelago", "TraceExceptions", true,
                "Log exceptions thrown inside the client library even when nothing observes them. " +
                "Its receive loop is fire-and-forget, so a fault there is otherwise completely silent.");

            ApConnectTimeout = Config.Bind(
                "Archipelago", "ConnectTimeoutSeconds", 30f,
                "How long to allow for the socket handshake and for the login exchange, each. The " +
                "client library's own helper hardcodes 4 seconds, which is not always enough under " +
                "Unity's Mono.");

            ApProbeSocket = Config.Bind(
                "Archipelago", "ProbeSocket", false,
                "Diagnostic: on run start, test TCP reachability and whether this runtime's " +
                "ClientWebSocket can complete a handshake. Use when a connection times out with no " +
                "other error.");

            ApReconnectSeconds = Config.Bind(
                "Archipelago", "ReconnectSeconds", 10f,
                "Seconds to wait between connection attempts.");

            DumpQuestTiles = Config.Bind(
                "Diagnostics", "DumpQuestTiles", true,
                "Dump the quest-tile pool (prefabs, their terrain, and which quests each can host) " +
                "to quest_tiles.json when a run starts. Read-only.");

            TestInventory = Config.Bind(
                "General", "TestInventory", "Forest:5,Agriculture:5,Grass:5",
                "Stand-in for the Archipelago inventory until the client exists. Format " +
                "'Name:Count,Name:Count'. Valid names: Grass, Village, Forest, Agriculture, " +
                "TrainTracks, Water. The run's stack is exactly this many tiles. Only used when " +
                "ApModeEnabled is true.");

            SampleDeckYield = Config.Bind(
                "Diagnostics", "SampleDeckYield", false,
                "Simulate many complete decks at run start and report per-terrain element totals " +
                "(min/median/mean/max) to the log and deck_yield_sample.json. These are the numbers " +
                "Archipelago logic should be written against. Costs a few seconds; off by default.");

            SampleDeckCount = Config.Bind(
                "Diagnostics", "SampleDeckCount", 300,
                "How many decks to simulate per inventory when SampleDeckYield is enabled.");

            SampleInventories = Config.Bind(
                "Diagnostics", "SampleInventories", "",
                "Semicolon-separated inventories to sweep, e.g. " +
                "'Forest:5,Agriculture:5,Tiles:5;Forest:14,Agriculture:1'. Leave empty to sample only " +
                "the active TestInventory. Sampling restores the run's real weights afterwards.");

            MeasureConnectivity = Config.Bind(
                "Diagnostics", "MeasureConnectivity", true,
                "At the end of each run, record what fraction of each terrain's elements ended up in " +
                "a single connected group. Appends to connectivity_samples.csv. This is the missing " +
                "term in the Archipelago logic rule; every run you play adds a data point.");

            ConnectivitySampleInterval = Config.Bind(
                "Diagnostics", "ConnectivitySampleInterval", 0,
                "Also sample connectivity every N placed tiles, not just at the end of the run. Lets " +
                "one long auto-played run produce the whole board-size curve. 0 disables.");

            ProbeAutoPlacer = Config.Bind(
                "Diagnostics", "ProbeAutoPlacer", true,
                "Report whether the game's built-in AutoPlacer exists in the scene and has its " +
                "dependencies wired. Read-only unless AutoPlay is also enabled.");

            AutoPlay = Config.Bind(
                "Diagnostics", "AutoPlay", false,
                "Let the AutoPlacer play the run automatically. Used to measure connectivity at deck " +
                "sizes that are impractical to play by hand. Requires ProbeAutoPlacer.");

            AutoPlaySmart = Config.Bind(
                "Diagnostics", "AutoPlaySmart", true,
                "true uses AutoPlacer's scoring placement (a competent player, an upper bound on " +
                "connectivity); false uses random placement (a lower bound).");

            AutoPlayInterval = Config.Bind(
                "Diagnostics", "AutoPlayInterval", 0.05f,
                "Seconds between automated placements. The stock value is 0.5 for demo visuals; " +
                "lower runs faster but slot evaluation slows as the board grows.");

            AutoPlayQuestValueWeight = Config.Bind(
                "Diagnostics", "AutoPlayQuestValueWeight", -1,
                "Override AutoPlacer's score per point of quest progress. -1 keeps the stock value. " +
                "The stock weighting favours matching edges, so on sparse terrain (Water, TrainTracks) " +
                "it matches grass and ignores the terrain entirely. Raise this to make it pursue groups.");

            AutoPlayQuestFulfilledWeight = Config.Bind(
                "Diagnostics", "AutoPlayQuestFulfilledWeight", -1,
                "Override AutoPlacer's score for fulfilling a quest. -1 keeps the stock value.");

            AutoPlayPerfectEdgeWeight = Config.Bind(
                "Diagnostics", "AutoPlayPerfectEdgeWeight", -1,
                "Override AutoPlacer's score per perfectly matched edge. -1 keeps the stock value. " +
                "Lowering it stops grass-on-grass matching from dominating placement.");

            GateQuestPool = Config.Bind(
                "General", "GateQuestPool", true,
                "Restrict the quest-tile pool to terrain present in your inventory, so flags always " +
                "match your deck. Uses the game's own ExcludeTypes mechanism on a cloned config, so " +
                "vanilla play is unaffected. Only used when ApModeEnabled is true.");

            QuestTileProbability = Config.Bind(
                "General", "QuestTileProbability", 0.2f,
                "Chance that a drawn stack tile is a quest (flag) tile instead of one of your own. " +
                "Vanilla uses a curve from 1.0 at zero active quests down to 0.05 at eight, which " +
                "crowds out a short AP deck. Set -1 to restore the vanilla curve. Only used when " +
                "ApModeEnabled is true.");

            DumpConfig = Config.Bind(
                "Diagnostics", "DumpConfig", true,
                "Dump tile-economy and quest-difficulty tuning constants to config_dump.json when a " +
                "run starts, including the questRewardByScore curve. Read-only.");

            ForceTerrain = Config.Bind(
                "Experiments", "ForceTerrain", ForcedTerrain.Off,
                "EXPERIMENT: force every generated tile to a single terrain, to prove exact tile " +
                "construction works. 'Grass' builds a tile with no segments at all. WARNING: while " +
                "this is not Off, the vanilla generator is bypassed and NO quest tiles/flags spawn. " +
                "Diagnostic only - do not play a real run with this enabled.");

            Log.LogInfo($"{PluginName} v{PluginVersion} starting up.");
            if (ApModeEnabled.Value)
            {
                Log.LogWarning($"AP MODE ACTIVE - slot '{SaveIsolation.SlotFolder()}'. Saves are " +
                               "redirected and vanilla tile rewards are disabled.");
                Log.LogWarning($"AP save root: {SaveIsolation.SlotRoot()}");
            }
            else
            {
                Log.LogInfo("ApModeEnabled=False (read-only; vanilla play and saves untouched)");
            }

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
            PatchOrWarn(typeof(ResumeGuard));
            PatchOrWarn(typeof(TileEconomyPatches));
            PatchOrWarn(typeof(RunSummary));
            PatchOrWarn(typeof(ApDeck));
            PatchOrWarn(typeof(QuestTileDumper.Trigger));
            PatchOrWarn(typeof(DeckYieldSampler.Trigger));
            PatchOrWarn(typeof(ConnectivityProbe));
            PatchOrWarn(typeof(AutoPlayHarness));
            PatchOrWarn(typeof(Ap.ApRuntime));
            PatchOrWarn(typeof(Ap.ApSocketProbe));
            PatchOrWarn(typeof(Ap.ApCheckPatches));

            Ap.ApClient.OnItemReceived += Ap.ApRuntime.HandleItem;
            Ap.ApClient.OnConnected += Ap.ApRuntime.HandleInventoryChanged;

            if (ForceTerrain.Value != ForcedTerrain.Off)
            {
                Log.LogWarning($"ForceTerrain={ForceTerrain.Value} - vanilla tile generation is " +
                               "bypassed and no flags will spawn. Diagnostic mode.");
            }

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
