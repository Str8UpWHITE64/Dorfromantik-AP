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
            internal string Item;        // the item-name span inside Text, or null
            internal int ItemAt;
            internal string Class = "";  // progression / useful / trap / filler, or "" when no item
            internal Color ItemColor;
            internal bool Coloured;
        }

        // Archipelago's own item colours (the standard Archipelago client colours); filler stays plain.
        internal const string ProgressionHex = "#AF99EF";
        internal const string UsefulHex = "#6D8BE8";
        internal const string TrapHex = "#FA8072";

        internal static string ClassOf(Archipelago.MultiClient.Net.Enums.ItemFlags flags)
        {
            if ((flags & Archipelago.MultiClient.Net.Enums.ItemFlags.Advancement) != 0) return "progression";
            if ((flags & Archipelago.MultiClient.Net.Enums.ItemFlags.Trap) != 0) return "trap";
            if ((flags & Archipelago.MultiClient.Net.Enums.ItemFlags.NeverExclude) != 0) return "useful";
            return "filler";
        }

        private static Color FromHex(string hex)
        {
            var v = Convert.ToInt32(hex.Substring(1), 16);
            return new Color(((v >> 16) & 255) / 255f, ((v >> 8) & 255) / 255f, (v & 255) / 255f, 1f);
        }

        private static string HexOf(string cls)
        {
            return cls == "progression" ? ProgressionHex
                 : cls == "useful" ? UsefulHex
                 : cls == "trap" ? TrapHex : "";
        }

        private static readonly List<Entry> Active = new List<Entry>();
        private static readonly List<string> History = new List<string>();
        private static readonly List<string> ItemHistory = new List<string>();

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

        /// <summary>For each entry of <see cref="Messages"/>: "class|#hex|item" (empty parts for plain lines).</summary>
        internal static IReadOnlyList<string> MessageItems => ItemHistory;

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
        internal static void Push(string kind, string text, string item = null, string itemClass = null)
        {
            TotalPushed++;
            History.Add($"{kind}: {text}");
            if (History.Count > MaxHistory) History.RemoveAt(0);

            // Every trap line names its trap; colour that name even where the caller gave none.
            if (kind == "trap" && string.IsNullOrEmpty(item))
            {
                foreach (var t in new[] { "Tile Drain", "Terrain Lock", "Flag Fog" })
                {
                    if (text.IndexOf(t, StringComparison.Ordinal) >= 0) { item = t; break; }
                }
                itemClass = "trap";
            }

            var entry = new Entry { Kind = kind, Text = text, Expires = Time.unscaledTime + ToastSeconds };
            var at = string.IsNullOrEmpty(item) ? -1 : text.IndexOf(item, StringComparison.Ordinal);
            if (at >= 0)
            {
                entry.Item = item;
                entry.ItemAt = at;
                entry.Class = itemClass ?? "filler";
                var hex = HexOf(entry.Class);
                if (hex != "")
                {
                    entry.ItemColor = FromHex(hex);
                    entry.Coloured = true;
                }
            }
            ItemHistory.Add(entry.Item == null ? "||" : entry.Class + "|" + HexOf(entry.Class) + "|" + entry.Item);
            if (ItemHistory.Count > MaxHistory) ItemHistory.RemoveAt(0);

            Active.Add(entry);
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
            private GUIStyle _status, _toast, _box, _seg;
            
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
                        var lines = Layout(entry, maxW - 12f - 8f);
                        var lh = _seg.lineHeight + 2f;
                        var ht = lines.Count * lh + 8f;
                        var rect = new Rect(w * 0.5f - maxW / 2f, y, maxW, ht);
                        y += ht + 4f;

                        var fade = Mathf.Clamp01((entry.Expires - Time.unscaledTime) / 0.6f);
                        var accent = entry.Kind == "trap" ? new Color(0.7f, 0.4f, 0.1f)
                            : entry.Kind == "sent" ? new Color(0.15f, 0.35f, 0.55f)
                            : entry.Kind == "error" ? new Color(0.6f, 0.2f, 0.15f)
                            : new Color(0.2f, 0.45f, 0.2f);

                        // The connection window's dark panel, with a bar in the kind's colour.
                        Fill(rect, new Color(0.08f, 0.09f, 0.12f, 0.96f * fade));
                        Fill(new Rect(rect.x, rect.y, 4f, rect.height), new Color(accent.r, accent.g, accent.b, fade));

                        for (var li = 0; li < lines.Count; li++)
                        {
                            var x = rect.x + 12f;
                            foreach (var seg in lines[li])
                            {
                                var col = seg.Coloured ? seg.Color : Color.white;
                                _seg.normal.textColor = new Color(col.r, col.g, col.b, fade);
                                GUI.Label(new Rect(x, rect.y + 4f + li * lh, seg.Width + 6f, lh), new GUIContent(seg.Text), _seg);
                                x += seg.Width;
                            }
                        }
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

                // One word at a time, so only the item name takes a colour even without
                // rich text. No padding and no wrap, so widths add up exactly.
                _seg = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 14,
                    wordWrap = false,
                    alignment = TextAnchor.UpperLeft,
                    clipping = TextClipping.Overflow,
                };
                _seg.padding.left = 0; _seg.padding.right = 0; _seg.padding.top = 0; _seg.padding.bottom = 0;
                _seg.margin.left = 0; _seg.margin.right = 0; _seg.margin.top = 0; _seg.margin.bottom = 0;
            }

            private struct Seg
            {
                internal string Text;
                internal float Width;
                internal bool Coloured;
                internal Color Color;
            }

            /// <summary>Word-wraps a pop-up into lines of segments; the item name's words carry its colour.</summary>
            private List<List<Seg>> Layout(Entry e, float width)
            {
                var lines = new List<List<Seg>> { new List<Seg>() };
                var x = 0f;
                var parts = new List<KeyValuePair<string, bool>>();
                if (e.Item == null) parts.Add(new KeyValuePair<string, bool>(e.Text, false));
                else
                {
                    parts.Add(new KeyValuePair<string, bool>(e.Text.Substring(0, e.ItemAt), false));
                    parts.Add(new KeyValuePair<string, bool>(e.Item, e.Coloured));
                    parts.Add(new KeyValuePair<string, bool>(e.Text.Substring(e.ItemAt + e.Item.Length), false));
                }

                foreach (var part in parts)
                {
                    var text = part.Key;
                    var i = 0;
                    while (i < text.Length)
                    {
                        // A word with the spaces in front of it.
                        var start = i;
                        while (i < text.Length && text[i] == ' ') i++;
                        while (i < text.Length && text[i] != ' ') i++;
                        var piece = text.Substring(start, i - start);
                        var wpx = _seg.CalcSize(new GUIContent(piece)).x;
                        // Text glued to the item name (no space between) stays on its line.
                        var glued = start == 0 && lines[lines.Count - 1].Count > 0 && piece.Length > 0 && piece[0] != ' ';
                        if (x + wpx > width && x > 0f && !glued)
                        {
                            lines.Add(new List<Seg>());
                            x = 0f;
                            piece = piece.TrimStart(' ');
                            wpx = _seg.CalcSize(new GUIContent(piece)).x;
                        }
                        lines[lines.Count - 1].Add(new Seg { Text = piece, Width = wpx, Coloured = part.Value, Color = e.ItemColor });
                        x += wpx;
                    }
                }
                return lines;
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
                // The connection window's exact-colour fill once it has measured one;
                // before that, the game's darkening box as it was.
                if (ConnectionWindow.TryFlat(rect, color)) return;
                var old = GUI.backgroundColor;
                GUI.backgroundColor = color;
                GUI.Box(rect, GUIContent.none, _box);
                GUI.backgroundColor = old;
            }
        }
    }
}
