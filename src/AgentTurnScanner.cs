using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace AIOverseer
{
    /// <summary>How the newest turn of one agent session stands, read from the end of its log.</summary>
    public enum AgentTurnState
    {
        Unknown,        // the log holds no turn
        Working,
        Finished,
        Interrupted,
        LimitReached,
        WaitingForUser  // the agent asked something and cannot go on alone
    }

    public class AgentSessionTurn
    {
        public string ProviderId = "";
        public string Path = "";
        public bool IsSubagent;
        public AgentTurnState State;
        public DateTime LastWriteUtc;
    }

    public class AgentTurnScan
    {
        public bool Ok;
        /// <summary>Type of the error only, so no path ends up in a report.</summary>
        public string Error = "";
        public List<AgentSessionTurn> Sessions = new List<AgentSessionTurn>();

        public int WorkingCount
        {
            get
            {
                int n = 0;
                foreach (var s in Sessions) if (s.State == AgentTurnState.Working) n++;
                return n;
            }
        }

        public List<string> WorkingProviders()
        {
            var ids = new List<string>();
            foreach (var s in Sessions)
            {
                if (s.State == AgentTurnState.Working && !ids.Contains(s.ProviderId)) ids.Add(s.ProviderId);
            }
            return ids;
        }

        /// <summary>State of the session that wrote last, subagents left out.</summary>
        public AgentTurnState NewestState(string providerId)
        {
            AgentSessionTurn best = null;
            foreach (var s in Sessions)
            {
                if (s.IsSubagent || s.ProviderId != providerId) continue;
                if (best == null || s.LastWriteUtc > best.LastWriteUtc) best = s;
            }
            return best == null ? AgentTurnState.Unknown : best.State;
        }
    }

    /// <summary>
    /// Tells whether Claude, Codex and Antigravity are in the middle of a turn. The activity dot only knows "wrote something
    /// in the last seconds", which looks finished during a long build. The logs record how each turn ended, so this reads that.
    /// Everything stays on this PC, and only the state is kept.
    /// </summary>
    public class AgentTurnScanner
    {
        // An open turn that has been silent for this long belongs to a closed or crashed agent.
        public const double OpenTurnMaxSilenceMinutes = 30;
        public const double SubagentMaxSilenceMinutes = 15;

        private static readonly int[] TailSizes = { 256 * 1024, 4 * 1024 * 1024, 24 * 1024 * 1024 };

        private readonly string _claudeDir;
        private readonly string _codexDir;
        private readonly string _antigravityDir;
        private Dictionary<string, CacheEntry> _cache = new Dictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);

        private class CacheEntry
        {
            public DateTime WriteUtc;
            public long Length;
            public AgentTurnState State;
        }

        public AgentTurnScanner()
            : this(QuotaService.GetClaudeProjectsDir(), QuotaService.GetCodexSessionsDir(), HandoffService.GetAntigravityBrainDir())
        {
        }

        public AgentTurnScanner(string claudeDir, string codexDir, string antigravityDir)
        {
            _claudeDir = LongPath(claudeDir);
            _codexDir = LongPath(codexDir);
            _antigravityDir = LongPath(antigravityDir);
        }

        /// <summary>Claude nests its folders deep enough to pass the 260 characters Windows allows without this prefix.</summary>
        public static string LongPath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
            string full = Path.GetFullPath(path);
            return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full.Substring(2) : @"\\?\" + full;
        }

        /// <summary>Not thread-safe: call it from one task at a time.</summary>
        public AgentTurnScan Scan(DateTime nowUtc)
        {
            var result = new AgentTurnScan();
            var nextCache = new Dictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var files = new List<string>();
                CollectJsonl(_claudeDir, files);
                foreach (string f in files) AddSession(result, nextCache, "claude", f, IsClaudeSubagentFile(f), nowUtc);

                files.Clear();
                CollectJsonl(_codexDir, files);
                foreach (string f in files) AddSession(result, nextCache, "codex", f, false, nowUtc);

                if (!string.IsNullOrEmpty(_antigravityDir) && Directory.Exists(_antigravityDir))
                {
                    foreach (string dir in Directory.GetDirectories(_antigravityDir))
                    {
                        AddSession(result, nextCache, "antigravity", Path.Combine(dir, @".system_generated\logs\transcript.jsonl"), false, nowUtc);
                    }
                }
                result.Ok = true;
            }
            catch (Exception ex)
            {
                result.Ok = false;
                result.Error = ex.GetType().Name;
            }
            _cache = nextCache;
            return result;
        }

        private void AddSession(AgentTurnScan result, Dictionary<string, CacheEntry> nextCache, string providerId, string path, bool isSubagent, DateTime nowUtc)
        {
            // By path and not from the folder listing: Windows updates the listing late while an agent keeps its log open.
            DateTime writeUtc = File.GetLastWriteTimeUtc(path);
            double silentMinutes = (nowUtc - writeUtc).TotalMinutes;
            if (silentMinutes > (isSubagent ? SubagentMaxSilenceMinutes : OpenTurnMaxSilenceMinutes)) return;

            long length = new FileInfo(path).Length;
            CacheEntry entry;
            if (!_cache.TryGetValue(path, out entry) || entry.WriteUtc != writeUtc || entry.Length != length)
            {
                entry = new CacheEntry { WriteUtc = writeUtc, Length = length, State = ReadState(providerId, path, isSubagent) };
            }
            nextCache[path] = entry;

            if (entry.State == AgentTurnState.Unknown) return;
            result.Sessions.Add(new AgentSessionTurn
            {
                ProviderId = providerId,
                Path = path,
                IsSubagent = isSubagent,
                State = entry.State,
                LastWriteUtc = writeUtc
            });
        }

        private static bool IsClaudeSubagentFile(string path)
        {
            return path.IndexOf(@"\subagents\", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void CollectJsonl(string root, List<string> files)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                try
                {
                    files.AddRange(Directory.GetFiles(dir, "*.jsonl"));
                    foreach (string sub in Directory.GetDirectories(dir))
                    {
                        if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) == 0) stack.Push(sub);
                    }
                }
                catch (DirectoryNotFoundException)
                {
                    // Removed while we were looking
                }
                catch (FileNotFoundException)
                {
                }
            }
        }

        // ====================================================================
        // END OF A LOG -> STATE
        // ====================================================================

        public static AgentTurnState ReadState(string providerId, string path, bool isSubagent)
        {
            for (int i = 0; i < TailSizes.Length; i++)
            {
                bool cut;
                List<string> lines;
                try
                {
                    lines = ReadTailLines(path, TailSizes[i], out cut);
                }
                catch (FileNotFoundException)
                {
                    return AgentTurnState.Unknown;
                }
                catch (DirectoryNotFoundException)
                {
                    return AgentTurnState.Unknown;
                }
                catch (IOException)
                {
                    // Locked by the agent, so it is writing right now
                    return AgentTurnState.Working;
                }

                AgentTurnState state = StateFromLines(providerId, lines, isSubagent);
                if (state != AgentTurnState.Unknown || !cut) return state;
            }
            // A single entry larger than the biggest tail: something is being written, so do not call it finished.
            return AgentTurnState.Working;
        }

        private static List<string> ReadTailLines(string path, int maxBytes, out bool cut)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long start = Math.Max(0, fs.Length - maxBytes);
                cut = start > 0;
                fs.Seek(start, SeekOrigin.Begin);
                var buffer = new byte[(int)Math.Min(maxBytes, fs.Length - start)];
                int read = 0;
                while (read < buffer.Length)
                {
                    int n = fs.Read(buffer, read, buffer.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                var lines = new List<string>(Encoding.UTF8.GetString(buffer, 0, read).Split('\n'));
                if (cut && lines.Count > 0) lines.RemoveAt(0);
                return lines;
            }
        }

        /// <summary>Lines in file order, newest last.</summary>
        public static AgentTurnState StateFromLines(string providerId, IList<string> lines, bool isSubagent)
        {
            if (providerId == "claude") return ClaudeState(lines, isSubagent);
            if (providerId == "codex") return CodexState(lines);
            if (providerId == "antigravity") return AntigravityState(lines);
            return AgentTurnState.Unknown;
        }

        private static AgentTurnState ClaudeState(IList<string> lines, bool isSubagent)
        {
            var json = NewSerializer();
            List<string> answeredToolIds = null;

            for (int i = lines.Count - 1; i >= 0; i--)
            {
                string line = lines[i];
                if (line.IndexOf("\"type\":\"assistant\"", StringComparison.Ordinal) < 0 &&
                    line.IndexOf("\"type\":\"user\"", StringComparison.Ordinal) < 0) continue;
                var entry = Parse(json, line);
                string type = Str(entry, "type");
                if (type != "assistant" && type != "user") continue;
                if (!isSubagent && Flag(entry, "isSidechain")) continue;

                var message = Obj(entry, "message");
                object content = Get(message, "content");
                var blocks = content as IList;

                if (type == "user")
                {
                    if (answeredToolIds != null) return AgentTurnState.Working;
                    string text = content as string ?? FirstText(blocks);
                    if (text.StartsWith("[Request interrupted by user", StringComparison.Ordinal)) return AgentTurnState.Interrupted;
                    if (text.StartsWith("<local-command-caveat>", StringComparison.Ordinal)) continue;
                    // Output of a command like /model: no turn follows it
                    if (text.StartsWith("<local-command-std", StringComparison.Ordinal) ||
                        text.StartsWith("<bash-std", StringComparison.Ordinal)) return AgentTurnState.Finished;

                    answeredToolIds = BlockValues(blocks, "tool_result", "tool_use_id");
                    if (answeredToolIds.Count == 0) return AgentTurnState.Working;
                    continue; // look at the tool call that was answered
                }

                if (Flag(entry, "isApiErrorMessage"))
                {
                    return Str(entry, "error") == "rate_limit" ? AgentTurnState.LimitReached : AgentTurnState.Interrupted;
                }

                List<string> toolNames = BlockValues(blocks, "tool_use", "name");
                if (answeredToolIds != null)
                {
                    // A subagent ends by handing its report back. Any other answered tool means the model goes on.
                    bool handedBack = toolNames.Contains("SubagentHandback") &&
                                      answeredToolIds.Contains(BlockValues(blocks, "tool_use", "id")[0]);
                    return handedBack ? AgentTurnState.Finished : AgentTurnState.Working;
                }
                if (toolNames.Contains("AskUserQuestion") || toolNames.Contains("ExitPlanMode")) return AgentTurnState.WaitingForUser;
                if (toolNames.Count > 0) return AgentTurnState.Working;

                string stop = Str(message, "stop_reason");
                return (stop.Length == 0 || stop == "tool_use" || stop == "pause_turn") ? AgentTurnState.Working : AgentTurnState.Finished;
            }
            return answeredToolIds != null ? AgentTurnState.Working : AgentTurnState.Unknown;
        }

        private static AgentTurnState CodexState(IList<string> lines)
        {
            var json = NewSerializer();
            bool sawWork = false;
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                string line = lines[i];
                bool isEvent = line.IndexOf("\"type\":\"event_msg\"", StringComparison.Ordinal) >= 0;
                bool isItem = !isEvent && line.IndexOf("\"type\":\"response_item\"", StringComparison.Ordinal) >= 0;
                if (!isEvent && !isItem) continue;

                var entry = Parse(json, line);
                var payload = Obj(entry, "payload");
                string kind = Str(payload, "type");
                if (Str(entry, "type") == "response_item")
                {
                    if (kind == "reasoning" || kind == "message" || kind.EndsWith("_call", StringComparison.Ordinal) ||
                        kind.EndsWith("_call_output", StringComparison.Ordinal)) sawWork = true;
                    continue;
                }
                if (kind == "task_started") return AgentTurnState.Working;
                if (kind == "task_complete") return AgentTurnState.Finished;
                if (kind == "turn_aborted") return AgentTurnState.Interrupted;
                if (kind == "error")
                {
                    if (sawWork) return AgentTurnState.Working;
                    return line.IndexOf("usage_limit", StringComparison.OrdinalIgnoreCase) >= 0 ? AgentTurnState.LimitReached : AgentTurnState.Interrupted;
                }
            }
            // A long turn whose start lies further up
            return sawWork ? AgentTurnState.Working : AgentTurnState.Unknown;
        }

        private static AgentTurnState AntigravityState(IList<string> lines)
        {
            var json = NewSerializer();
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                var entry = Parse(json, lines[i]);
                string type = Str(entry, "type");
                if (type.Length == 0 || type == "CHECKPOINT") continue;

                string status = Str(entry, "status");
                if (status.StartsWith("CANCEL", StringComparison.OrdinalIgnoreCase)) return AgentTurnState.Interrupted;
                if (type != "PLANNER_RESPONSE") return AgentTurnState.Working;
                if (status == "ERROR") return AgentTurnState.Interrupted;
                var calls = Get(entry, "tool_calls") as IList;
                return (status == "DONE" && (calls == null || calls.Count == 0)) ? AgentTurnState.Finished : AgentTurnState.Working;
            }
            return AgentTurnState.Unknown;
        }

        // ====================================================================
        // JSON HELPERS
        // ====================================================================

        private static JavaScriptSerializer NewSerializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 256 };
        }

        private static IDictionary<string, object> Parse(JavaScriptSerializer json, string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;
            try
            {
                return json.DeserializeObject(line) as IDictionary<string, object>;
            }
            catch (Exception)
            {
                return null; // half-written line
            }
        }

        private static object Get(IDictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v : null;
        }

        private static IDictionary<string, object> Obj(IDictionary<string, object> d, string key)
        {
            return Get(d, key) as IDictionary<string, object>;
        }

        private static string Str(IDictionary<string, object> d, string key)
        {
            return Get(d, key) as string ?? "";
        }

        private static bool Flag(IDictionary<string, object> d, string key)
        {
            object v = Get(d, key);
            return v is bool && (bool)v;
        }

        private static string FirstText(IList blocks)
        {
            List<string> texts = BlockValues(blocks, "text", "text");
            return texts.Count > 0 ? texts[0] : "";
        }

        private static List<string> BlockValues(IList blocks, string blockType, string key)
        {
            var values = new List<string>();
            if (blocks == null) return values;
            foreach (object o in blocks)
            {
                var b = o as IDictionary<string, object>;
                if (b != null && Str(b, "type") == blockType) values.Add(Str(b, key));
            }
            return values;
        }
    }
}
