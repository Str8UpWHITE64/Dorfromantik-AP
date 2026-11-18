using System;
using System.Collections.Generic;
using System.Reflection;
using DorfromantikAP.Ap;
using Dorfromantik;
using Dorfromantik.UI.MainMenu;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DorfromantikAP
{
    /// <summary>
    /// The in-game connection window: host, port, slot name and password, a Connect button
    /// and a Play Vanilla button, with one status line. Shown over the main menu, never in a
    /// run. It follows the look and behaviour of other Archipelago game mods on purpose.
    ///
    /// The fields start from the config. Connect applies them at once and writes them to the
    /// config file only after a connection has worked, so a typo never replaces a good
    /// config. The password is masked on screen.
    ///
    /// When it shows (main menu only): whenever the game is not connected, until it is closed
    /// by hand. The game never connects before Connect (or Enter) is pressed here. After a
    /// connect it stays for a few seconds saying "Connected", then
    /// closes. A small "Archipelago" button in a corner of the menu opens and closes it by
    /// hand.
    ///
    /// Play Vanilla turns the randomizer off for this session only; nothing about it is
    /// saved. Connect switches it back on. Neither is allowed part-way through a run (see
    /// <see cref="VanillaUntilRestart"/> for the one switch that decides how long Vanilla lasts).
    ///
    /// The game's Unity build is code-stripped: IMGUI's text field, toggle, focus helpers
    /// and background textures are not in it. The fields are drawn and edited by hand from
    /// raw key events, and colours come from the skin's box texture, tinted and layered.
    ///
    /// KEYBOARD: the game reads keys through its own input system, so typing in a field
    /// would also fire the game's hotkeys. While a field has focus, or the pointer is over
    /// the window, the game's enabled input actions are switched off. Exactly those actions
    /// are remembered and switched back on afterwards, never "whatever is disabled now".
    /// </summary>
    internal static class ConnectionWindow
    {
        // ------------------------------------------------------------------ settings

        /// <summary>
        /// How long Play Vanilla lasts. False (now): the randomizer comes back when Connect is
        /// pressed. True: Vanilla lasts until the game is restarted and Connect refuses. This
        /// one switch is the whole difference.
        /// </summary>
        internal const bool VanillaUntilRestart = false;

        private const float ConnectedShownSeconds = 6f;

        /// <summary>The left menu panel's share of the screen width; the window centres in the rest.</summary>
        private const float MenuPanelFraction = 0.37f;

        /// <summary>Where the HIGHSCORE / LEADERBOARD column starts, as a share of the screen width.</summary>
        private const float StatsColumnFraction = 0.84f;

        /// <summary>Draws a grid of tint and layer swatches instead of the window (colour calibration, a development aid).</summary>
        internal static bool Calibrating;

        // Texture-less colour: the box skin draws as roughly 1.28 x tint at about 0.48 alpha per
        // layer, so a colour is reached by tinting with colour / 1.28 and layering to get opaque.
        private const float SkinGain = 1.28f;

        // ------------------------------------------------------------------ state

        internal static string Host = "", Port = "", Slot = "", Password = "";

        /// <summary>A problem with what was typed (not a server answer), shown as the status line.</summary>
        internal static string InputError { get; private set; }

        /// <summary>The status line as last drawn.</summary>
        internal static string StatusLine { get; private set; } = "";

        /// <summary>The name of the field with keyboard focus (host, port, slot, password), or "".</summary>
        internal static string FocusedField { get; private set; } = "";

        /// <summary>The game's input actions are switched off right now.</summary>
        internal static bool GuardActive => _held.Count > 0;

        /// <summary>How many of the game's input actions the guard is holding off.</summary>
        internal static int GuardHeld => _held.Count;

        /// <summary>Test switch: false leaves the game's actions alone (the control in the typing check).</summary>
        internal static bool GuardEnabled = true;

        internal static bool Drawing { get; private set; }
        internal static bool MenuUp { get; private set; }
        internal static bool MouseInside { get; private set; }

        /// <summary>The typed settings were written to the config file after a connection worked.</summary>
        internal static bool SavedToConfig { get; private set; }

        /// <summary>Connect has been pressed this session (nothing connects before this).</summary>
        internal static bool ConnectRequested { get; private set; }

        internal static int ConnectPresses { get; private set; }
        internal static int VanillaPresses { get; private set; }

        private static GameObject _host;
        private static bool _forced;          // opened by hand with the corner button
        private static bool _dismissed;       // closed by hand while it would otherwise show
        private static bool _pressed;
        private static bool _savePending;     // typed values not in the file yet
        private static bool _fieldsFresh;
        private static bool _wasConnected;
        private static bool _everVisible;
        private static float _connectedUntil;
        private static readonly Queue<char> TypeQueue = new Queue<char>();
        private static readonly List<InputAction> _held = new List<InputAction>();

        private static readonly PropertyInfo ActiveScreenProp = AccessTools.Property(typeof(MainMenuUi), "ActiveScreen");

        // ------------------------------------------------------------------ visibility

        /// <summary>Whether the window is on screen right now.</summary>
        internal static bool Visible
        {
            get
            {
                if (!MenuUp) return false;
                if (_forced) return true;
                if (!ApMode.On) return false;
                if (ApClient.IsConnected) return Time.unscaledTime < _connectedUntil;
                if (_dismissed) return false;
                if (ApClient.HadConnection) return false;   // retrying after a drop: the strip says so
                return true;
            }
        }

        /// <summary>What the Connect button says right now, from the client's real state.</summary>
        internal static string ConnectLabel =>
            ApMode.On && ApClient.IsConnected ? "Connected" : ApClient.IsConnecting ? "Connecting..." : "Connect";

        private static bool HasTarget()
        {
            return !string.IsNullOrEmpty(Plugin.ApHost.Value) && !string.IsNullOrEmpty(Plugin.ApSlot.Value);
        }

        // ------------------------------------------------------------------ control (buttons and automated tests)

        private static void LoadFields()
        {
            Host = Plugin.ApHost.Value ?? "";
            Port = Plugin.ApPort.Value.ToString();
            Slot = Plugin.ApSlot.Value ?? "";
            Password = Plugin.ApPassword.Value ?? "";
            InputError = null;
            _fieldsFresh = true;
        }

        /// <summary>Opens the window by hand (the corner button).</summary>
        internal static void Show()
        {
            if (!_fieldsFresh) LoadFields();
            _forced = true;
            _dismissed = false;
        }

        /// <summary>Closes it by hand: the corner button, or Escape in a field.</summary>
        internal static void Dismiss()
        {
            _forced = false;
            _dismissed = true;
            _connectedUntil = 0f;
            FocusedField = "";
        }

        internal static void Corner()
        {
            if (Visible) Dismiss(); else Show();
        }

        /// <summary>Sets one field's text (host, port, slot, password).</summary>
        internal static bool SetField(string name, string value)
        {
            if (!_fieldsFresh) LoadFields();
            value = value ?? "";
            switch ((name ?? "").ToLowerInvariant())
            {
                case "host": Host = value; return true;
                case "port": Port = value; return true;
                case "slot": Slot = value; return true;
                case "password": Password = value; return true;
                default: return false;
            }
        }

        /// <summary>The fields take typing: not while connected (they are greyed out then).</summary>
        internal static bool FieldsEditable => !(ApMode.On && ApClient.IsConnected);

        /// <summary>A click on a field: focuses it, unless the fields are greyed out.</summary>
        internal static void ClickField(string name)
        {
            if (FieldsEditable) FocusedField = name ?? "";
        }

        /// <summary>Gives keyboard focus to a field (host, port, slot, password), or takes it away with "".</summary>
        internal static void FocusField(string name)
        {
            FocusedField = name ?? "";
        }

        /// <summary>Types characters into the focused field through the window's own key handling.</summary>
        internal static void QueueChars(string text)
        {
            foreach (var c in text ?? "") TypeQueue.Enqueue(c);
        }

        internal static int PendingChars => TypeQueue.Count;

        /// <summary>The same as pressing a button: connect, vanilla, corner (the corner button), open or hide.</summary>
        internal static bool Click(string button)
        {
            var b = (button ?? "").ToLowerInvariant();
            if (b.StartsWith("field:")) { ClickField(b.Substring(6)); return true; }
            switch (b)
            {
                case "connect": Connect(); return true;
                case "vanilla": Vanilla(); return true;
                case "corner": Corner(); return true;
                case "open": Show(); return true;
                case "hide": Dismiss(); return true;
                default: return false;
            }
        }

        // ------------------------------------------------------------------ actions

        private static void Connect()
        {
            if (!_fieldsFresh) LoadFields();
            ConnectPresses++;

            if (ApClient.IsConnecting)
            {
                InputError = "Still connecting - wait for the result";
                return;
            }

            var host = (Host ?? "").Trim();
            var slot = (Slot ?? "").Trim();

            // Accept "archipelago.gg:38281" pasted into the host box.
            var colon = host.LastIndexOf(':');
            if (colon > 0 && colon == host.IndexOf(':') && int.TryParse(host.Substring(colon + 1), out var pasted))
            {
                host = host.Substring(0, colon);
                Host = host;
                Port = pasted.ToString();
            }

            if (host.Length == 0) { InputError = "Enter the server address"; return; }
            if (!int.TryParse((Port ?? "").Trim(), out var port) || port < 1 || port > 65535)
            {
                InputError = "The port must be a number from 1 to 65535";
                return;
            }
            if (slot.Length == 0) { InputError = "Enter your slot name"; return; }

            if (!ApMode.On && VanillaUntilRestart)
            {
                InputError = "Vanilla lasts until you restart the game";
                return;
            }

            // Switching the randomizer back on in the middle of a run would put the rest of
            // that run's saves in the wrong place.
            if (!ApMode.On && RunInProgress())
            {
                InputError = RunInProgressText;
                return;
            }
            InputError = null;

            // Applied now, written to the file only once a connection has worked.
            Plugin.ApHost.Value = host;
            Plugin.ApPort.Value = port;
            Plugin.ApSlot.Value = slot;
            Plugin.ApPassword.Value = Password ?? "";

            _pressed = true;
            _dismissed = false;
            _savePending = true;
            SavedToConfig = false;
            ConnectRequested = true;

            // Drop any old session, forget the old failure, and let the pump connect on its
            // next frame.
            if (ApClient.IsConnected) ApClient.Disconnect();
            ApClient.ForgetFailure();
            ApRuntime.ResetForNewSession();
            SetMode(true);
            Plugin.Log.LogInfo($"[Window] Connect pressed: {host}:{port} as '{slot}'.");
            Ap.ApLog.Info("config", $"Connect pressed: server {host}:{port}, slot {slot}");
        }

        private static void Vanilla()
        {
            VanillaPresses++;

            // The same rule as switching back on: not part-way through a run, whose saves
            // would end up in the wrong folder.
            if (ApMode.On && RunInProgress())
            {
                InputError = RunInProgressText;
                return;
            }
            InputError = null;

            _savePending = false;
            SetMode(false);
            Dismiss();
            Plugin.Log.LogInfo("[Window] Vanilla chosen for this session.");
            Ap.ApLog.Info("state", "Vanilla chosen: the randomizer is off for this session");
        }

        private const string RunInProgressText = "Return to the main menu to connect";

        /// <summary>True when the live run has tiles placed and is not over.</summary>
        internal static bool RunInProgress()
        {
            try
            {
                foreach (var r in Resources.FindObjectsOfTypeAll<RewardSystem>())
                    if (r != null && r.PlacedTileCount > 0 && !r.IsGameOver) return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Window] Could not tell whether a run is under way: {e.Message}");
            }
            return false;
        }

        /// <summary>
        /// Turns the randomizer on or off on the main menu, and brings the save list and the
        /// menu backdrop in line. Safe to call with the mode it is already in.
        /// </summary>
        internal static void SetMode(bool on)
        {
            if (ApMode.On == on) return;
            ApMode.On = on;
            Plugin.Log.LogWarning(on
                ? "[Window] Randomizer ON."
                : "[Window] Randomizer OFF for this session (vanilla play and saves).");

            try
            {
                if (!on)
                {
                    ApClient.Disconnect();
                    SaveIsolation.ClearSeed();

                    // Vanilla play must not keep the multiworld's reward unlocks, or the
                    // next vanilla reward save writes them into the real profile.
                    ApRewards.RestoreAll();
                }
                else
                {
                    // The backdrop behind the menu was dealt without the multiworld; keep
                    // Resume off it until a new game is started.
                    ApDeck.CurrentRunIsOffline = true;
                }

                ProfileReload.Sync(on ? "randomizer on" : "vanilla");
                SaveIsolation.RefreshSaveList();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Window] Mode switch threw: {e}");
            }
        }

        // ------------------------------------------------------------------ per frame

        /// <summary>Per-frame housekeeping from the runtime pump (runs in both modes).</summary>
        internal static void Tick()
        {
            try
            {
                MenuUp = IsMenuUp();

                if (_host == null)
                {
                    _host = new GameObject("DorfromantikAP.ConnectionWindow");
                    _host.hideFlags = HideFlags.HideAndDontSave;
                    UnityEngine.Object.DontDestroyOnLoad(_host);
                    _behaviour = _host.AddComponent<WindowBehaviour>();
                }

                // A connect that worked: write what was typed, show "Connected" for a moment.
                var connected = ApClient.IsConnected;
                if (connected && !_wasConnected)
                {
                    if (_savePending)
                    {
                        _savePending = false;
                        try
                        {
                            Plugin.SaveConfig();
                            SavedToConfig = true;
                            Plugin.Log.LogInfo("[Window] Connected; the connection settings are saved to the config file.");
                        }
                        catch (Exception e)
                        {
                            Plugin.Log.LogWarning($"[Window] Could not save the config file: {e.Message}");
                        }
                    }
                    if (_pressed || _everVisible)
                    {
                        _connectedUntil = Time.unscaledTime + ConnectedShownSeconds;
                        _forced = false;
                    }
                }
                _wasConnected = connected;

                // A connect that was already under way when Vanilla was chosen.
                if (!ApMode.On && ApClient.IsConnected) ApClient.Disconnect();

                var visible = Visible;
                if (visible)
                {
                    _everVisible = true;
                    if (!_fieldsFresh) LoadFields();
                }
                else
                {
                    _fieldsFresh = false;
                    FocusedField = "";
                    MouseInside = false;
                }

                string tone;
                StatusLine = BuildStatus(out tone);
                SetGuard(GuardEnabled && visible && (MouseInside || FocusedField.Length > 0));
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Window] Tick threw: {e}");
            }
        }

        internal static bool IsMenuUp()
        {
            var menu = Singleton<MainMenuUi>.Instance;
            if (menu == null || ActiveScreenProp == null) return false;
            try { return (MainMenuScreenType)ActiveScreenProp.GetValue(menu, null) != MainMenuScreenType.None; }
            catch { return false; }
        }

        private static string BuildStatus(out string tone)
        {
            if (!ApMode.On && InputError == null) { tone = "plain"; return "Vanilla is on. Press Connect to switch back"; }
            if (InputError != null) { tone = "bad"; return InputError; }
            var text = ApClient.StatusWords(out var t);

            // The window's own, fuller wording (the bottom-left strip keeps the short words).
            if (ApClient.IsConnected)
            {
                text = $"Connected to {Plugin.ApHost.Value}:{Plugin.ApPort.Value} as {Plugin.ApSlot.Value}";
            }
            else if (ApClient.HadConnection && (ApClient.FailureShort == null || ApClient.FailureUnreachable))
            {
                text = "Connection lost. Reconnecting...";
                t = ApClient.Tone.Busy;
            }
            else if (ApClient.FailureShort == null && !ApClient.HadConnection && HasTarget()
                     && ConnectRequested)
            {
                // Connecting is about to start or under way: say so until the first attempt fails.
                text = "Connecting...";
                t = ApClient.Tone.Busy;
            }
            tone = t == ApClient.Tone.Good ? "good" : t == ApClient.Tone.Bad ? "bad" : t == ApClient.Tone.Busy ? "busy" : "plain";
            return text;
        }

        // ------------------------------------------------------------------ input guard

        /// <summary>
        /// Switches the game's enabled input actions off, or back on. IMGUI reads its own
        /// events from the window system, so the window keeps working while they are off.
        /// Only the actions switched off here are switched on again. While on, anything the
        /// game enables in the meantime is switched off too (and remembered the same way).
        /// </summary>
        private static void SetGuard(bool on)
        {
            try
            {
                if (on)
                {
                    foreach (var asset in Assets())
                    {
                        foreach (var action in asset)
                        {
                            if (action == null || !action.enabled || _held.Contains(action)) continue;
                            action.Disable();
                            _held.Add(action);
                        }
                    }
                }
                else if (_held.Count > 0)
                {
                    foreach (var action in _held)
                    {
                        if (action != null) action.Enable();
                    }
                    _held.Clear();
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Window] Input guard threw: {e}");
                // Never leave the menu dead: put back whatever was taken, then forget it.
                foreach (var action in _held)
                {
                    try { if (action != null) action.Enable(); } catch { }
                }
                _held.Clear();
            }
        }

        /// <summary>How many of the game's input actions are enabled (for automated tests: equal before and after typing).</summary>
        internal static int EnabledActionCount()
        {
            var n = 0;
            foreach (var asset in Assets())
                foreach (var action in asset)
                    if (action != null && action.enabled) n++;
            return n;
        }

        private static readonly List<InputActionAsset> _assets = new List<InputActionAsset>();
        private static int _assetsFrame = -1000;

        /// <summary>The input action sets the game and its menu use; looked up now and then, not every frame.</summary>
        private static List<InputActionAsset> Assets()
        {
            if (Time.frameCount - _assetsFrame < 60 && _assets.Count > 0) return _assets;
            _assetsFrame = Time.frameCount;
            _assets.Clear();

            foreach (var p in Resources.FindObjectsOfTypeAll<PlayerInput>())
                if (p != null && p.actions != null && !_assets.Contains(p.actions)) _assets.Add(p.actions);

            foreach (var m in Resources.FindObjectsOfTypeAll<UnityEngine.InputSystem.UI.InputSystemUIInputModule>())
                if (m != null && m.actionsAsset != null && !_assets.Contains(m.actionsAsset)) _assets.Add(m.actionsAsset);

            return _assets;
        }

        // ------------------------------------------------------------------ drawing

        private static string Get(string name)
        {
            switch (name)
            {
                case "host": return Host ?? "";
                case "port": return Port ?? "";
                case "slot": return Slot ?? "";
                case "password": return Password ?? "";
                default: return "";
            }
        }

        private static readonly string[] FieldOrder = { "host", "port", "slot", "password" };

        /// <summary>Applies one key event to the focused field.</summary>
        private static void HandleKey(Event e)
        {
            var name = FocusedField;
            if (name.Length == 0) return;

            var text = Get(name);
            var ch = e.character;

            // One key press reaches IMGUI as two events: the key itself (keyCode set) and then its
            // character. Special keys act on the key event only; the character events for them
            // (tab, backspace, return) are ignored, or Tab would move two fields at a time.
            if (ch != '\0' && ch < ' ' && e.keyCode == KeyCode.None)
            {
                e.Use();
                return;
            }

            if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
            {
                e.Use();
                Connect();
                return;
            }
            if (e.keyCode == KeyCode.Escape)
            {
                e.Use();
                Dismiss();
                return;
            }
            if (e.keyCode == KeyCode.Tab)
            {
                e.Use();
                var i = Array.IndexOf(FieldOrder, name);
                var step = e.shift ? FieldOrder.Length - 1 : 1;
                FocusedField = FieldOrder[(i + step) % FieldOrder.Length];
                return;
            }
            if (e.keyCode == KeyCode.Backspace)
            {
                e.Use();
                if (text.Length > 0) SetField(name, text.Substring(0, text.Length - 1));
                return;
            }
            if ((e.control || e.command) && e.keyCode == KeyCode.V)
            {
                e.Use();
                var paste = GUIUtility.systemCopyBuffer ?? "";
                paste = paste.Replace("\r", "").Replace("\n", "").Trim();
                if (paste.Length > 0) SetField(name, text + paste);
                return;
            }

            if (ch >= ' ' && ch != (char)127 && e.keyCode == KeyCode.None)
            {
                e.Use();
                if (name == "port" && (ch < '0' || ch > '9')) return;
                if (text.Length < 200) SetField(name, text + ch);
            }
        }

        private static WindowBehaviour _behaviour;

        /// <summary>
        /// An exact-colour rectangle for other overlays (the pop-ups). False until the glyph
        /// block has been measured, so the caller falls back to its own fill.
        /// </summary>
        internal static bool TryFlat(Rect r, Color color)
        {
            return _behaviour != null && _behaviour.TryFlatShared(r, color);
        }

        private sealed class WindowBehaviour : MonoBehaviour
        {
            internal bool TryFlatShared(Rect r, Color color)
            {
                if (!_gbOk || _glyph == null) return false;
                Flat(r, color);
                return true;
            }

            private GUIStyle _label, _title, _field, _button, _status, _box, _glyph;

            // ---- exact colour fills
            // The game's Unity build has no way to draw a flat colour (the skin's box only darkens
            // what is behind it). A text block glyph (U+2588) does come out in its exact colour, so
            // fills are that glyph, stretched to the rectangle with the GUI matrix. How big the glyph
            // really is depends on the font, so it is measured once from a test block read back from
            // the screen. If that fails, the darkening box is used instead.
            private const int GlyphFont = 120;
            private bool _gbPending, _gbDone, _gbOk;
            private float _gbW, _gbH, _gbCx, _gbCy;   // block size and centre offset from the label rect centre, per 1 px of font size

            private void OnDestroy()
            {
                SetGuard(false);
            }

            private void OnGUI()
            {
                try
                {
                    var e = Event.current;
                    if (e == null) return;

                    // Typed characters from automated tests go in as a key event during a
                    // Layout pass, which nothing else draws on, and are handled exactly as
                    // a keystroke from the keyboard would be.
                    var injected = false;
                    if (e.type == EventType.Layout && TypeQueue.Count > 0 && Visible)
                    {
                        e.type = EventType.KeyDown;
                        e.keyCode = KeyCode.None;
                        e.character = TypeQueue.Dequeue();
                        injected = true;
                    }

                    Setup();
                    if (MenuUp && !_gbDone && !_gbPending && e.type == EventType.Repaint) StartGlyphMeasure();
                    Draw();

                    if (injected) e.type = EventType.Layout;
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogError($"[Window] Draw threw: {ex}");
                }
            }

            // ------------------------------------------------------------ glyph measuring

            private float _testX, _testY;

            private void StartGlyphMeasure()
            {
                _gbPending = true;
                _testX = Screen.width * 0.82f;
                _testY = Screen.height * 0.55f;
                var old = GUI.matrix;
                GUI.matrix = Matrix4x4.identity;
                _glyph.fontSize = GlyphFont;
                _glyph.normal.textColor = new Color(1f, 0f, 1f, 1f);
                GUI.Label(new Rect(_testX - 200f, _testY - 200f, 400f, 400f), new GUIContent("█"), _glyph);
                GUI.matrix = old;
                StartCoroutine(MeasureGlyph());
            }

            private System.Collections.IEnumerator MeasureGlyph()
            {
                yield return new WaitForEndOfFrame();
                try
                {
                    var rw = 260;
                    var rh = 520;
                    var x0 = Mathf.Clamp((int)_testX - rw / 2, 0, Mathf.Max(0, Screen.width - rw));
                    var ytopStart = Mathf.Clamp((int)_testY - rh / 2, 0, Mathf.Max(0, Screen.height - rh));
                    var y0 = Screen.height - ytopStart - rh;           // ReadPixels counts from the bottom
                    var tex = new Texture2D(rw, rh, TextureFormat.RGB24, false);
                    tex.ReadPixels(new Rect(x0, y0, rw, rh), 0, 0);
                    var px = tex.GetPixels32();
                    UnityEngine.Object.Destroy(tex);

                    Func<int, int, Color32> at = (x, y) => px[y * rw + x];   // y from the bottom of the region
                    int minx = int.MaxValue, maxx = -1, miny = int.MaxValue, maxy = -1;
                    for (var y = 0; y < rh; y++)
                    {
                        for (var x = 0; x < rw; x++)
                        {
                            var p = at(x, y);
                            if (p.r > 245 && p.g < 12 && p.b > 245)
                            {
                                if (x < minx) minx = x;
                                if (x > maxx) maxx = x;
                                if (y < miny) miny = y;
                                if (y > maxy) maxy = y;
                            }
                        }
                    }

                    if (maxx < 0 || minx < 4 || maxx > rw - 5 || miny < 4 || maxy > rh - 5)
                    {
                        Plugin.Log.LogWarning("[Window] Glyph block not found on screen; using the darkened box for fills.");
                        _gbDone = true;
                        yield break;
                    }

                    // Partly covered edge pixels, measured against the pixel just outside them.
                    var cy = (miny + maxy) / 2;
                    var cx = (minx + maxx) / 2;
                    Func<Color32, Color32, float> cover = (edge, outside) =>
                        outside.g <= 0 ? 0f : Mathf.Clamp01(1f - edge.g / (float)outside.g);
                    var covL = cover(at(minx - 1, cy), at(minx - 3, cy));
                    var covR = cover(at(maxx + 1, cy), at(maxx + 3, cy));
                    var covB = cover(at(cx, miny - 1), at(cx, miny - 3));
                    var covT = cover(at(cx, maxy + 1), at(cx, maxy + 3));

                    var left = minx - covL;
                    var right = maxx + 1 + covR;
                    var bottom = miny - covB;
                    var top = maxy + 1 + covT;

                    // Back to screen pixels, y down.
                    var sx0 = x0 + left;
                    var sx1 = x0 + right;
                    var sy0 = ytopStart + (rh - top);
                    var sy1 = ytopStart + (rh - bottom);

                    _gbW = (sx1 - sx0) / GlyphFont;
                    _gbH = (sy1 - sy0) / GlyphFont;
                    _gbCx = ((sx0 + sx1) / 2f - _testX) / GlyphFont;
                    _gbCy = ((sy0 + sy1) / 2f - _testY) / GlyphFont;
                    _gbOk = _gbW > 0.1f && _gbH > 0.1f;
                    Plugin.Log.LogInfo($"[Window] Glyph block measured: {(sx1 - sx0):0.0} x {(sy1 - sy0):0.0} px at font {GlyphFont}, " +
                                       $"centre offset ({_gbCx * GlyphFont:0.0}, {_gbCy * GlyphFont:0.0}).");
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"[Window] Measuring the glyph block threw: {e.Message}");
                }
                _gbDone = true;
            }

            /// <summary>A flat, exactly coloured rectangle.</summary>
            private void Flat(Rect r, Color color)
            {
                if (r.width <= 0f || r.height <= 0f) return;

                if (!_gbOk)
                {
                    // Fallback: the skin's box only darkens, so the colour is only approximate.
                    var layers = color.r + color.g + color.b < 0.45f ? 4 : 3;
                    for (var i = 0; i < layers; i++) GUI.Box(r, GUIContent.none, _box);
                    return;
                }

                var sx = r.width / (_gbW * GlyphFont);
                var sy = r.height / (_gbH * GlyphFont);
                var old = GUI.matrix;
                GUI.matrix = old * Matrix4x4.TRS(new Vector3(r.center.x, r.center.y, 0f), Quaternion.identity, new Vector3(sx, sy, 1f));
                _glyph.fontSize = GlyphFont;
                _glyph.normal.textColor = color;
                var cx = -_gbCx * GlyphFont;
                var cy = -_gbCy * GlyphFont;
                GUI.Label(new Rect(cx - 200f, cy - 200f, 400f, 400f), new GUIContent("█"), _glyph);
                GUI.matrix = old;
            }

            // ------------------------------------------------------------ buttons

            private static readonly Color ButtonColor = new Color(0.29f, 0.31f, 0.33f);
            private static readonly Color ButtonHover = new Color(0.36f, 0.38f, 0.41f);
            private static readonly Color ButtonDown = new Color(0.2f, 0.21f, 0.23f);

            private string _downKey;
            private Vector2 _mp;

            /// <summary>
            /// A flat button with the usual semantics: press inside and release inside is a click;
            /// releasing outside cancels it.
            /// </summary>
            private bool Button(Rect r, string text, GUIStyle style, bool enabled = true)
            {
                var e = Event.current;
                if (!enabled)
                {
                    Flat(r, ButtonDown);
                    GUI.Label(r, new GUIContent(text), style);
                    return false;
                }
                var key = "b@" + (int)r.x + "," + (int)r.y;
                var inside = e.type != EventType.Layout && r.Contains(_mp);
                var held = inside && _downKey == key;
                Flat(r, held ? ButtonDown : inside ? ButtonHover : ButtonColor);
                GUI.Label(r, new GUIContent(text), style);

                if (e.type == EventType.MouseDown && e.button == 0 && inside)
                {
                    _downKey = key;
                    e.Use();
                }
                else if (e.type == EventType.MouseUp && e.button == 0 && _downKey == key)
                {
                    _downKey = null;
                    e.Use();
                    return inside;
                }
                return false;
            }

            private void Draw()
            {
                var e = Event.current;
                var s = Mathf.Max(1f, Screen.height / 720f);
                ApplyScale(s);
                Drawing = true;

                // Every hit test below uses the mouse position as it was when this event arrived,
                // not re-read after the fills have changed the GUI matrix.
                _mp = e.mousePosition;

                if (!MenuUp)
                {
                    MouseInside = false;
                    return;
                }

                if (Calibrating) { DrawSwatches(s); return; }

                // The button that opens and closes the window: top middle of the screen, clear of
                // the menu panel and logo on the left and the Classic Mode label on the right.
                var corner = new Rect((Screen.width - 150f * s) / 2f, 10f * s, 150f * s, 26f * s);
                var label = ApMode.On ? "Archipelago" : "Archipelago (off)";
                if (Button(corner, label, _cornerText)) Corner();

                if (!Visible)
                {
                    if (e.type != EventType.Layout) MouseInside = corner.Contains(_mp);
                    return;
                }

                // Centred in the band between the menu panel on the left and the HIGHSCORE column on the right.
                var width = Mathf.Min(Screen.width - 40f, 470f * s);
                var centre = Screen.width * (MenuPanelFraction + StatsColumnFraction) / 2f;
                var win = new Rect(Mathf.Clamp(centre - width / 2f, 8f, Screen.width - width - 8f), 110f * s, width, 290f * s);
                var down = e.type == EventType.MouseDown;
                if (e.type != EventType.Layout) MouseInside = win.Contains(_mp) || corner.Contains(_mp);

                Flat(win, new Color(0.08f, 0.09f, 0.12f, 0.96f));

                var pad = 16f * s;
                var ax = win.x + pad;
                var aw = win.width - 2f * pad;
                var y = win.y + 12f * s;

                GUI.Label(new Rect(ax, y, aw, 30f * s), new GUIContent("Archipelago connection"), _title);
                y += 36f * s;

                var rowH = 28f * s;
                var labelW = 110f * s;
                var clickedField = false;
                var editable = !(ApMode.On && ApClient.IsConnected);
                if (!editable) FocusedField = "";
                var names = new[] { "host", "port", "slot", "password" };
                var labels = new[] { "Host", "Port", "Slot name", "Password" };
                for (var i = 0; i < names.Length; i++)
                {
                    var name = names[i];
                    GUI.Label(new Rect(ax, y, labelW, rowH), new GUIContent(labels[i]), _label);
                    var rect = new Rect(ax + labelW + 4f, y, aw - labelW - 4f, rowH);
                    Flat(rect, editable ? new Color(0.18f, 0.2f, 0.26f) : new Color(0.12f, 0.13f, 0.17f));

                    var shown = Get(name);
                    if (name == "password") shown = new string('*', shown.Length);
                    if (FocusedField == name && (int)(Time.unscaledTime * 2f) % 2 == 0) shown += "|";
                    GUI.Label(rect, new GUIContent(shown), editable ? _field : _fieldDim);

                    var row = new Rect(ax, y, aw, rowH);
                    if (down && row.Contains(_mp))
                    {
                        ClickField(name);
                        clickedField = true;
                        e.Use();
                    }
                    y += rowH + 4f;
                }
                y += 8f * s;

                var bh = rowH + 4f * s;
                var bw = (aw - 8f * s) / 2f;
                var connectLabel = ConnectLabel;
                var canConnect = connectLabel == "Connect";
                if (Button(new Rect(ax, y, bw, bh), connectLabel, canConnect ? _button : _buttonDim, canConnect)) Connect();
                if (Button(new Rect(ax + bw + 8f * s, y, bw, bh), "Play Vanilla", _button)) Vanilla();
                y += bh + 8f * s;

                string tone;
                var status = BuildStatus(out tone);
                StatusLine = status;
                switch (tone)
                {
                    case "good": _status.normal.textColor = new Color(0.55f, 0.95f, 0.55f); break;
                    case "bad": _status.normal.textColor = new Color(1f, 0.6f, 0.55f); break;
                    case "busy": _status.normal.textColor = new Color(1f, 0.85f, 0.4f); break;
                    default: _status.normal.textColor = Color.white; break;
                }
                GUI.Label(new Rect(ax, y, aw, 30f * s), new GUIContent(status), _status);

                // A click anywhere that is not a field gives the keyboard back to the game.
                if (down && !clickedField && e.type == EventType.MouseDown) FocusedField = "";

                if (e.type == EventType.KeyDown && FocusedField.Length > 0) HandleKey(e);
            }

            private static readonly float[] SwatchTints = { 0.1f, 0.2f, 0.3f, 0.4f, 0.55f, 0.7f, 0.85f, 1f };
            private static readonly int[] SwatchLayers = { 1, 2, 4, 8 };

            private void DrawSwatches(float s)
            {
                var x0 = Screen.width * 0.42f;
                for (var r = 0; r < SwatchLayers.Length; r++)
                {
                    for (var c = 0; c < SwatchTints.Length; c++)
                    {
                        var t = SwatchTints[c];
                        var rect = new Rect(x0 + c * 70f * s, 60f * s + r * 60f * s, 50f * s, 40f * s);
                        var old = GUI.backgroundColor;
                        GUI.backgroundColor = new Color(t, t, t, 1f);
                        for (var i = 0; i < SwatchLayers[r]; i++) GUI.Box(rect, GUIContent.none, _box);
                        GUI.backgroundColor = old;
                    }
                }

                // Flat fills at the window's own colours, for comparing against a reference screenshot.
                Flat(new Rect(x0, 320f * s, 150f * s, 60f * s), new Color(0.08f, 0.09f, 0.12f, 0.96f));
                Flat(new Rect(x0 + 160f * s, 320f * s, 150f * s, 60f * s), new Color(0.18f, 0.2f, 0.26f));
                Flat(new Rect(x0 + 320f * s, 320f * s, 150f * s, 60f * s), ButtonColor);
            }

            private void ApplyScale(float s)
            {
                _title.fontSize = Mathf.RoundToInt(20 * s);
                _label.fontSize = Mathf.RoundToInt(16 * s);
                _field.fontSize = Mathf.RoundToInt(16 * s);
                _button.fontSize = Mathf.RoundToInt(17 * s);
                _cornerText.fontSize = Mathf.RoundToInt(14 * s);
                _status.fontSize = Mathf.RoundToInt(15 * s);
                _field.padding.left = Mathf.RoundToInt(6 * s);
                _field.padding.right = Mathf.RoundToInt(6 * s);
                _fieldDim.fontSize = Mathf.RoundToInt(16 * s);
                _fieldDim.padding.left = Mathf.RoundToInt(6 * s);
                _fieldDim.padding.right = Mathf.RoundToInt(6 * s);
                _buttonDim.fontSize = Mathf.RoundToInt(17 * s);
            }

            private GUIStyle _cornerText, _fieldDim, _buttonDim;

            private void Setup()
            {
                if (_label != null) return;

                _box = new GUIStyle(GUI.skin.box);

                _label = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft };
                _label.normal.textColor = Color.white;

                _title = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, wordWrap = true };
                _title.normal.textColor = Color.white;

                _field = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip };
                _field.normal.textColor = Color.white;

                _button = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter };
                _button.normal.textColor = new Color(0.92f, 0.93f, 0.95f);
                _cornerText = new GUIStyle(_button);
                _fieldDim = new GUIStyle(_field);
                _fieldDim.normal.textColor = new Color(0.55f, 0.57f, 0.62f);
                _buttonDim = new GUIStyle(_button);
                _buttonDim.normal.textColor = new Color(0.55f, 0.57f, 0.62f);

                _status = new GUIStyle(GUI.skin.label) { wordWrap = true };

                _glyph = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    clipping = TextClipping.Overflow,
                    wordWrap = false,
                };
                _glyph.padding.left = 0; _glyph.padding.right = 0; _glyph.padding.top = 0; _glyph.padding.bottom = 0;
            }
        }
    }
}
