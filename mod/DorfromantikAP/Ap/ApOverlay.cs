using System;
using System.Collections.Generic;
using Dorfromantik;
using UnityEngine;

namespace DorfromantikAP.Ap
{
    /// <summary>
    /// A small on-screen layer for Archipelago: a one-line status strip and short-lived
    /// pop-ups for items received and checks sent.
    ///
    /// Drawn with Unity's immediate-mode GUI so it needs no assets, no canvas and no
    /// scene objects of the game's - it cannot disturb the run screen or the menu's own UI.
    ///
    /// The plugin's MonoBehaviour never ticks in Dorfromantik, so this owns a tiny
    /// GameObject of its own (hidden, never saved) that exists only to receive OnGUI.
    /// <see cref="Tick"/> is called from ApRuntime's per-frame pump and re-creates that
    /// object if the game ever destroys it.
    ///
    /// State is exposed as plain static members (Visible, StatusText, Messages) for the
    /// automated tests to read.
    /// </summary>
    internal static class ApOverlay
    {
        private const float ToastSeconds = 6f;
        private const int MaxToasts = 4;
        private const int MaxHistory = 30;

        private sealed class Entry
        {
            internal string Kind;
            internal string Text;
            internal float Expires;
        }

        private static readonly List<Entry> Active = new List<Entry>();
        private static readonly List<string> History = new List<string>();

        private static GameObject _host;
        private static TileStack _stack;
        private static int _stackFrame = -100;

        /// <summary>Whether the overlay is on and drawing this frame.</summary>
        internal static bool Visible => Plugin.ShowOverlay != null && Plugin.ShowOverlay.Value
                                         && ApMode.On;

        /// <summary>The one-line status as last built.</summary>
        internal static string StatusText { get; private set; } = "";

        /// <summary>Every pop-up so far, oldest first (the last 30), as "kind: text".</summary>
        internal static IReadOnlyList<string> Messages => History;

        /// <summary>How many pop-ups are on screen right now.</summary>
        internal static int ToastCount => Active.Count;

        /// <summary>Total pop-ups ever pushed this session.</summary>
        internal static int TotalPushed { get; private set; }

        /// <summary>Whether the draw component is alive and has drawn at least once.</summary>
        internal static bool Drawing { get; private set; }

        /// <summary>The run stack if it ticked in the last few frames (a run is live), else null.</summary>
        internal static TileStack LiveStack =>
            _stack != null && Time.frameCount - _stackFrame <= 5 ? _stack : null;

        internal static void NoteStack(TileStack stack)
        {
            _stack = stack;
            _stackFrame = Time.frameCount;
        }

        /// <summary>Main thread only.</summary>
        internal static void Push(string kind, string text)
        {
            TotalPushed++;
            History.Add($"{kind}: {text}");
            if (History.Count > MaxHistory) History.RemoveAt(0);

            Active.Add(new Entry { Kind = kind, Text = text, Expires = Time.unscaledTime + ToastSeconds });
            while (Active.Count > MaxToasts) Active.RemoveAt(0);
        }

        /// <summary>Per-frame housekeeping from the runtime pump.</summary>
        internal static void Tick()
        {
            try
            {
                var now = Time.unscaledTime;
                Active.RemoveAll(e => e.Expires <= now);

                if (!Visible) return;

                StatusText = BuildStatus();

                if (_host == null)
                {
                    _host = new GameObject("DorfromantikAP.Overlay");
                    _host.hideFlags = HideFlags.HideAndDontSave;
                    UnityEngine.Object.DontDestroyOnLoad(_host);
                    _host.AddComponent<OverlayBehaviour>();
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[AP] Overlay tick threw: {e}");
            }
        }

        private static string BuildStatus()
        {
            var parts = new List<string>();

            parts.Add(ApClient.StatusWords(out _));

            if (ApClient.IsConnected && ApClient.VersionWarning != null)
                parts.Add(ApClient.VersionWarning);

            if (ApProgress.GoalComplete)
                parts.Add("Goal complete");

            // TileStack.Update stops while the main menu is up, so a stack that has not
            // ticked in the last few frames is the menu backdrop, not a run.
            if (_stack != null && Time.frameCount - _stackFrame <= 5)
            {
                try { parts.Add($"Tiles left {_stack.Height}"); }
                catch { /* stack torn down mid-frame */ }
            }

            if (ApClient.IsConnected && !ApProgress.GoalComplete)
                parts.Add("Next: " + ApProgress.DescribeNextChecks());

            return string.Join("  |  ", parts.ToArray());
        }

        // ------------------------------------------------------------------ drawing

        private sealed class OverlayBehaviour : MonoBehaviour
        {
            private GUIStyle _status, _toast, _box;
            
            private void OnGUI()
            {
                if (!Visible) return;
                if (Event.current.type != EventType.Repaint) return;

                try
                {
                    Setup();
                    Drawing = true;

                    // Lay out for a 720p-high screen and scale to whatever the window is,
                    // so the text keeps its proportions at any resolution.
                    var scale = Mathf.Max(0.75f, Screen.height / 720f);
                    var oldMatrix = GUI.matrix;
                    GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
                    var w = Screen.width / scale;
                    var h = Screen.height / scale;

                    // Status strip: bottom-left, small and translucent.
                    // The connection window says the same thing in its own status line.
                    if (!string.IsNullOrEmpty(StatusText) && !ConnectionWindow.Visible)
                    {
                        // Long messages (connection fixes) wrap instead of running off screen.
                        var content = new GUIContent(StatusText);
                        var size = _status.CalcSize(content);
                        var width = Mathf.Min(size.x, Mathf.Min(560f, w - 16f));
                        var height = Mathf.Max(size.y, _status.CalcHeight(content, width));
                        var rect = new Rect(8f, h - height - 8f, width, height);
                        Fill(rect, new Color(0f, 0f, 0f, 0.55f));
                        GUI.Label(rect, new GUIContent(StatusText), _status);
                    }

                    // Pop-ups: top centre, stacking down from just below the Archipelago button (which sits at the very top centre),
                    // newest at the bottom of the stack. The bottom-right holds the tile stack.
                    var maxW = Mathf.Min(380f, w * 0.4f);
                    var y = 44f;
                    for (var i = 0; i < Active.Count; i++)
                    {
                        var entry = Active[i];
                        var content = new GUIContent(entry.Text);
                        var ht = _toast.CalcHeight(content, maxW);
                        var rect = new Rect(w * 0.5f - maxW / 2f, y, maxW, ht);
                        y += ht + 4f;

                        var remaining = entry.Expires - Time.unscaledTime;
                        var alpha = Mathf.Clamp01(remaining / 0.6f) * 0.8f;
                        var tint = entry.Kind == "trap"
                            ? new Color(0.7f, 0.4f, 0.1f, alpha)
                            : entry.Kind == "sent"
                            ? new Color(0.15f, 0.35f, 0.55f, alpha)
                            : entry.Kind == "error"
                                ? new Color(0.6f, 0.2f, 0.15f, Mathf.Clamp01(remaining / 0.6f) * 0.9f)
                                : new Color(0.2f, 0.45f, 0.2f, alpha);
                        Fill(rect, tint);
                        GUI.Label(rect, content, _toast);
                    }

                    GUI.matrix = oldMatrix;
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"[AP] Overlay draw threw: {e}");
                }
            }

            private void Setup()
            {
                if (_status != null) return;

                _box = new GUIStyle(GUI.skin.box);

                _status = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 13,
                    wordWrap = true,
                    alignment = TextAnchor.MiddleLeft,
                };
                _status.normal.textColor = Color.white;
                Pad(_status, 6, 2);

                _toast = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 14,
                    wordWrap = true,
                    alignment = TextAnchor.MiddleLeft,
                                    };
                _toast.normal.textColor = Color.white;
                Pad(_toast, 8, 4);
            }

            private static void Pad(GUIStyle style, int x, int y)
            {
                style.padding.left = x;
                style.padding.right = x;
                style.padding.top = y;
                style.padding.bottom = y;
            }

            private void Fill(Rect rect, Color color)
            {
                var old = GUI.backgroundColor;
                GUI.backgroundColor = color;
                GUI.Box(rect, GUIContent.none, _box);
                GUI.backgroundColor = old;
            }
        }
    }
}
