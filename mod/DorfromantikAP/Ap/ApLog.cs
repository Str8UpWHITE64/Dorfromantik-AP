using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx;
using BepInEx.Logging;

namespace DorfromantikAP.Ap
{
    /// <summary>
    /// A readable log of one game session, separate from the BepInEx log (which is
    /// overwritten on every launch and mixes in every other plugin).
    ///
    /// One file per launch, BepInEx\DorfromantikAP\logs\AP_yyyy-MM-dd_HH-mm-ss.log; the
    /// newest ten are kept. Each line is
    ///     HH:mm:ss.fff LEVEL [category] sentence
    /// and is flushed as soon as it is written, so a crash still leaves everything up to it.
    /// Items, locations and terrains are written by name, and the password is never logged.
    ///
    /// Archipelago callbacks arrive on the websocket thread, so every write takes a lock.
    /// </summary>
    internal static class ApLog
    {
        private const int KeepFiles = 10;
        private static readonly object Gate = new object();
        private static StreamWriter _writer;
        private static bool _opened;

        /// <summary>The log file's path relative to the game folder, for the start-up message.</summary>
        internal static string RelativePath { get; private set; } = "";

        internal static void Info(string category, string text) => Write("INFO", category, text);
        internal static void Warn(string category, string text) => Write("WARN", category, text);
        internal static void Error(string category, string text) => Write("ERROR", category, text);

        /// <summary>Written only when the DebugLog setting is on.</summary>
        internal static void Debug(string category, string text)
        {
            if (Plugin.DebugLog == null || !Plugin.DebugLog.Value) return;
            Write("DEBUG", category, text);
        }

        private static void Write(string level, string category, string text)
        {
            try
            {
                lock (Gate)
                {
                    Open();
                    if (_writer == null) return;

                    // One event per line. A multi-line message (an exception with its stack)
                    // keeps its extra lines, indented so they stay with the line above.
                    var lines = Scrub(text ?? "").Replace("\r", "").Split('\n');
                    var stamp = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
                    _writer.WriteLine($"{stamp} {level,-5} [{category}] {lines[0]}");
                    for (var i = 1; i < lines.Length; i++)
                    {
                        if (lines[i].Trim().Length == 0) continue;
                        _writer.WriteLine("    " + lines[i].Trim());
                    }
                }
            }
            catch
            {
                // Logging must never take the game down.
            }
        }

        /// <summary>
        /// Keeps personal paths out of the file: the user profile folder becomes
        /// %USERPROFILE% and the game folder is dropped, leaving paths relative to it.
        /// Both slash styles, any case.
        /// </summary>
        private static string Scrub(string text)
        {
            if (text.IndexOf(':') < 0) return text;

            var root = Paths.GameRootPath;
            if (!string.IsNullOrEmpty(root))
            {
                foreach (var form in Forms(root.TrimEnd('\\', '/')))
                    text = ReplaceIgnoreCase(text, form + "\\", "");
                foreach (var form in Forms(root.TrimEnd('\\', '/')))
                    text = ReplaceIgnoreCase(text, form + "/", "");
            }

            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(profile))
            {
                foreach (var form in Forms(profile.TrimEnd('\\', '/')))
                    text = ReplaceIgnoreCase(text, form, "%USERPROFILE%");
            }

            return text;
        }

        private static string[] Forms(string path)
        {
            return new[] { path, path.Replace('\\', '/') };
        }

        private static string ReplaceIgnoreCase(string text, string find, string with)
        {
            if (find.Length == 0) return text;
            var sb = new StringBuilder();
            var at = 0;
            while (true)
            {
                var i = text.IndexOf(find, at, StringComparison.OrdinalIgnoreCase);
                if (i < 0) break;
                sb.Append(text, at, i - at).Append(with);
                at = i + find.Length;
            }
            return sb.Append(text, at, text.Length - at).ToString();
        }

        /// <summary>Creates the folder, prunes old files and opens this session's file. Under the lock.</summary>
        private static void Open()
        {
            if (_opened) return;
            _opened = true;

            try
            {
                var folder = Path.Combine(Path.Combine(Paths.BepInExRootPath, "DorfromantikAP"), "logs");
                Directory.CreateDirectory(folder);

                // File names sort by time, so the oldest are first. Keep room for this one.
                var old = Directory.GetFiles(folder, "AP_*.log").OrderBy(f => f, StringComparer.Ordinal).ToList();
                for (var i = 0; i < old.Count - (KeepFiles - 1); i++)
                {
                    try { File.Delete(old[i]); } catch { /* in use or locked; leave it */ }
                }

                var name = "AP_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture) + ".log";
                var path = Path.Combine(folder, name);
                var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };

                var root = Paths.GameRootPath ?? "";
                RelativePath = root.Length > 0 && path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                    ? path.Substring(root.Length).TrimStart('\\', '/')
                    : Path.Combine("BepInEx", "DorfromantikAP", "logs", name);
            }
            catch
            {
                _writer = null;
            }
        }

        // ------------------------------------------------------------------ snapshots

        /// <summary>
        /// One line holding what would otherwise have to be pieced together from the rest of
        /// the log. Main thread only. <paramref name="phase"/> is menu, in_game, run_start or
        /// run_over; stack and score are given where the game's own objects are not yet (or
        /// no longer) readable.
        /// </summary>
        internal static void Snapshot(string phase, int? stack = null, int? score = null)
        {
            try
            {
                if (stack == null)
                {
                    try { stack = ApOverlay.LiveStack?.Height; } catch { /* torn down mid-frame */ }
                }

                if (score == null && phase == "in_game")
                {
                    try { score = ApCheckPatches.Current != null ? ApCheckPatches.Current.Score : (int?)null; }
                    catch { /* run object already gone */ }
                }

                string goal;
                if (!ApInventory.Ready) goal = "unknown";
                else if (ApSlotConfig.GoalIsScore) goal = $"score {ApSlotConfig.ScoreGoal} ({ApProgress.BestScore})";
                else goal = $"flags {ApSlotConfig.FlagGoal} ({ApProgress.BestRunFlags})";
                if (ApProgress.GoalComplete) goal += " reached";

                var checks = ApInventory.Ready
                    ? $"{ApProgress.SentCount}/{ApSlotConfig.TotalChecks}"
                    : "-";

                Info("state",
                    $"STATE phase={phase} score={score ?? 0} stack={stack ?? 0} flags={ApProgress.TotalFlags} " +
                    $"received={ApClient.ItemIndex} checks={checks} goal={goal}");
            }
            catch (Exception e)
            {
                Error("error", $"Could not build the state snapshot: {e}");
            }
        }

        // ---------------------------------------------------------- BepInEx mirroring

        /// <summary>
        /// Copies this plugin's own warnings and errors from the BepInEx log into the AP
        /// log, so every caught error (with its stack) lands here without each call site
        /// having to write twice.
        /// </summary>
        internal sealed class ErrorMirror : ILogListener
        {
            public void LogEvent(object sender, LogEventArgs eventArgs)
            {
                try
                {
                    if (!ReferenceEquals(eventArgs.Source, Plugin.Log)) return;

                    if (eventArgs.Level == LogLevel.Error || eventArgs.Level == LogLevel.Fatal)
                        Error("error", Convert.ToString(eventArgs.Data));
                    else if (eventArgs.Level == LogLevel.Warning)
                    {
                        var text = Convert.ToString(eventArgs.Data) ?? "";
                        var category = WarningCategory(text);
                        if (category != null) Warn(category, text);
                    }
                }
                catch
                {
                    // never throw back into the logger
                }
            }

            /// <summary>
            /// Which category a BepInEx warning belongs in, by its prefix; null drops it.
            /// Warnings are not errors, so none go under [error].
            /// </summary>
            private static string WarningCategory(string text)
            {
                if (text.StartsWith("OnDestroy()", StringComparison.Ordinal)) return null;
                // Already written, in its own words, where the check happens.
                if (text.StartsWith("[AP] Version mismatch", StringComparison.Ordinal)) return null;

                if (text.StartsWith("[AP] Item", StringComparison.Ordinal)
                    || text.StartsWith("[AP] Unrecognised item", StringComparison.Ordinal)
                    || text.StartsWith("[Trap]", StringComparison.Ordinal)) return "items";
                if (text.StartsWith("[AP] No location", StringComparison.Ordinal)) return "checks";
                if (text.StartsWith("[AP]", StringComparison.Ordinal)) return "conn";
                return "state";
            }

            public void Dispose() { }
        }
    }
}
