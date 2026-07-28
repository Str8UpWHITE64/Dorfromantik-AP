using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace DorfromantikAP
{
    /// <summary>
    /// Extracts the reward and challenge tables and writes them to JSON.
    ///
    /// This deliberately does NOT depend on Harmony. It locates the ScriptableObject
    /// assets directly via <see cref="Resources.FindObjectsOfTypeAll{T}"/>, so it works
    /// regardless of whether patches bind, and regardless of when Setup() is called.
    /// The resulting JSON is the shared source of truth for the apworld.
    /// </summary>
    internal static class ProgressionDumper
    {
        internal static bool HasDumped { get; private set; }

        private static int _attempts;

        /// <summary>
        /// Attempts a dump. Returns false if the assets are not loaded yet, so the
        /// caller can keep polling until the main menu has initialised them.
        /// </summary>
        internal static bool TryDump()
        {
            if (HasDumped) return true;

            _attempts++;

            var libraries = Resources.FindObjectsOfTypeAll<RewardLibrary>() ?? new RewardLibrary[0];
            var managers = Resources.FindObjectsOfTypeAll<SessionQuestManager>() ?? new SessionQuestManager[0];

            // There may be more than one loaded instance (templates, unpopulated copies).
            // Pick the first one that actually carries data rather than assuming index 0.
            RewardLibrary library = null;
            foreach (var candidate in libraries)
            {
                if (candidate?.allRewards == null || candidate.allRewards.Count == 0) continue;
                library = candidate;
                break;
            }

            SessionQuestManager manager = null;
            foreach (var candidate in managers)
            {
                if (candidate?.sessionQuests == null || candidate.sessionQuests.Count == 0) continue;
                manager = candidate;
                break;
            }

            if (library == null || manager == null)
            {
                // Report the first few misses so a permanent stall is visible rather than silent.
                if (_attempts <= 3 || _attempts % 15 == 0)
                {
                    Plugin.Log.LogInfo(
                        $"Dump attempt {_attempts}: waiting for populated assets " +
                        $"(RewardLibrary instances={libraries.Length}, populated={library != null}; " +
                        $"SessionQuestManager instances={managers.Length}, populated={manager != null}).");
                }
                return false;
            }

            try
            {
                var json = BuildJson(library, manager);
                var path = Path.Combine(Paths_PluginDir(), "progression_dump.json");
                File.WriteAllText(path, json, new UTF8Encoding(false));

                Plugin.Log.LogInfo(
                    $"Dumped {library.allRewards.Count} reward(s) and {manager.sessionQuests.Count} " +
                    $"challenge(s) to: {path}");
                HasDumped = true;
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Progression dump failed: {e}");
                HasDumped = true; // don't spin forever on a persistent failure
                return true;
            }
        }

        private static string Paths_PluginDir()
        {
            var dir = Path.GetDirectoryName(typeof(ProgressionDumper).Assembly.Location);
            return string.IsNullOrEmpty(dir) ? BepInEx.Paths.PluginPath : dir;
        }

        private static string BuildJson(RewardLibrary library, SessionQuestManager manager)
        {
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"gameVersion\": ").Append(Quote(Application.version)).Append(",\n");
            sb.Append("  \"rewardCount\": ").Append(library.allRewards.Count).Append(",\n");
            sb.Append("  \"challengeCount\": ").Append(manager.sessionQuests.Count).Append(",\n");

            sb.Append("  \"rewards\": [\n");
            WriteRewards(sb, library.allRewards);
            sb.Append("  ],\n");

            sb.Append("  \"challenges\": [\n");
            WriteChallenges(sb, manager.sessionQuests);
            sb.Append("  ]\n");

            sb.Append("}\n");
            return sb.ToString();
        }

        private static void WriteRewards(StringBuilder sb, List<SessionQuestReward> rewards)
        {
            for (var i = 0; i < rewards.Count; i++)
            {
                var r = rewards[i];
                sb.Append("    {");
                if (r == null)
                {
                    sb.Append("\"error\": \"null reward entry\"}");
                }
                else
                {
                    sb.Append("\"id\": ").Append(Quote(r.id));
                    sb.Append(", \"unlockType\": ").Append(Quote(r.unlockType.ToString()));
                    sb.Append(", \"unlockObjectKey\": ").Append(Quote(r.unlockObjectKey));
                    sb.Append(", \"state\": ").Append(Quote(r.state.ToString()));
                    sb.Append(", \"sourceChallenge\": ")
                      .Append(r.sessionQuest != null ? Quote(r.sessionQuest.id.ToString()) : "null");
                    sb.Append(", \"sourceLevel\": ").Append(r.rewardLevel);
                    sb.Append(", \"compositeChallenge\": ")
                      .Append(r.compositeSessionQuest != null ? Quote(r.compositeSessionQuest.id.ToString()) : "null");
                    sb.Append(", \"compositeLevel\": ").Append(r.compositeLevel);
                    sb.Append("}");
                }
                sb.Append(i < rewards.Count - 1 ? ",\n" : "\n");
            }
        }

        private static void WriteChallenges(StringBuilder sb, List<SessionQuest> quests)
        {
            for (var i = 0; i < quests.Count; i++)
            {
                var q = quests[i];
                sb.Append("    {");
                if (q == null)
                {
                    sb.Append("\"error\": \"null challenge entry\"}");
                }
                else
                {
                    sb.Append("\"id\": ").Append(Quote(q.id.ToString()));
                    sb.Append(", \"stringId\": ").Append(Quote(q.stringId));
                    sb.Append(", \"type\": ").Append(Quote(q.GetType().Name));
                    sb.Append(", \"state\": ").Append(Quote(q.CurrentState.ToString()));
                    sb.Append(", \"currentLevelIndex\": ").Append(q.CurrentLevelIndex);
                    sb.Append(", \"passive\": ").Append(q.Passive ? "true" : "false");
                    sb.Append(", \"selectableInClassic\": ").Append(q.SelectableInClassicMode ? "true" : "false");
                    sb.Append(", \"unlocksQuestTile\": ").Append(q.unlocksQuestTile ? "true" : "false");
                    sb.Append(", \"compositeParent\": ")
                      .Append(q.compositeParentQuest != null ? Quote(q.compositeParentQuest.id.ToString()) : "null");

                    sb.Append(", \"levels\": [");
                    var levels = q.AllLevels;
                    if (levels != null)
                    {
                        for (var j = 0; j < levels.Count; j++)
                        {
                            var lvl = levels[j];
                            sb.Append("{\"index\": ").Append(j);
                            sb.Append(", \"target\": ").Append(lvl != null ? lvl.count : -1);
                            sb.Append(", \"reward\": ")
                              .Append(lvl?.reward != null ? Quote(lvl.reward.id) : "null");
                            sb.Append("}");
                            if (j < levels.Count - 1) sb.Append(", ");
                        }
                    }
                    sb.Append("]}");
                }
                sb.Append(i < quests.Count - 1 ? ",\n" : "\n");
            }
        }

        private static string Quote(string value)
        {
            if (value == null) return "null";
            var sb = new StringBuilder(value.Length + 2);
            sb.Append('"');
            foreach (var c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
