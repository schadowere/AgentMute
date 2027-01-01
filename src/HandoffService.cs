using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AIOverseer
{
    public class HandoffTurn
    {
        public string Role { get; set; } // "user" or "assistant"
        public string Text { get; set; }
        public DateTime? TimestampUtc { get; set; }
    }

    public class HandoffSessionSummary
    {
        public string ProviderId { get; set; }
        public string SessionId { get; set; }
        public string FilePath { get; set; }
        public string Title { get; set; }
        public string WorkspacePath { get; set; }
        public string ProjectName { get; set; }
        public string LastModel { get; set; }
        public DateTime LastModifiedUtc { get; set; }
        public int TotalUserTurns { get; set; }
        public List<HandoffTurn> RecentTurns { get; set; }

        public HandoffSessionSummary()
        {
            RecentTurns = new List<HandoffTurn>();
            LastModifiedUtc = DateTime.MinValue;
        }

        public string BuildDropdownLabel()
        {
            string proj = string.IsNullOrWhiteSpace(ProjectName) ? L.T("General", "Allgemein") : ProjectName.Trim();
            string title = string.IsNullOrWhiteSpace(Title) ? L.T("Untitled session", "Unbenannte Session") : Title.Trim();
            string age = HandoffService.FormatRelativeAge(LastModifiedUtc);
            string left = string.Equals(proj, title, StringComparison.OrdinalIgnoreCase)
                ? proj
                : (proj + "  ·  " + title);
            return TextHelpers.TruncateSafe(left, 68, "…") + "  (" + age + ")";
        }
    }

    public class HandoffGitSnapshot
    {
        public bool IsGitRepo { get; set; }
        public string RootPath { get; set; }
        public string Branch { get; set; }
        public List<string> ChangedFiles { get; set; }
        public List<string> RecentCommits { get; set; }
        public int TotalChangedCount { get; set; }

        public HandoffGitSnapshot()
        {
            ChangedFiles = new List<string>();
            RecentCommits = new List<string>();
        }
    }

    public class HandoffBuildOptions
    {
        public bool IncludeGitContext { get; set; }
        public bool IncludeRecentTurns { get; set; }
        public bool IncludeWorkspacePath { get; set; }
        public bool IsFreshChatReset { get; set; }
        public int MaxRecentTurns { get; set; }
        public string CustomNote { get; set; }
        public string OverrideWorkspacePath { get; set; }

        public HandoffBuildOptions()
        {
            IncludeGitContext = true;
            IncludeRecentTurns = true;
            IncludeWorkspacePath = true;
            IsFreshChatReset = false;
            MaxRecentTurns = 6;
        }
    }

    public class HandoffPackage
    {
        public string Markdown { get; set; }
        public string EffectiveWorkspacePath { get; set; }
        public HandoffGitSnapshot Git { get; set; }
        public int RedactedSecretCount { get; set; }
        public int EstimatedTokens { get; set; }
    }

    /// <summary>
    /// 100% local, zero-dependency cross-AI session discovery, Git snapshot collector,
    /// automatic secret redactor, and Markdown handoff generator for Claude, Antigravity & Codex.
    /// </summary>
    public static class HandoffService
    {
        private const int HeadReadBytes = 72 * 1024;
        private const int TailReadBytes = 320 * 1024;
        private const int MaxCandidateFilesToInspect = 28;
        private const int MaxTurnCharsUser = 460;
        private const int MaxTurnCharsAssistant = 540;

        private static readonly Regex UserRequestTagRegex = new Regex(
            @"<USER_REQUEST>\s*([\s\S]*?)\s*</USER_REQUEST>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex StripXmlBlockRegex = new Regex(
            @"<(system-reminder|command-name|command-message|command-args|local-command-stdout|local-command-caveat|environment_context|permissions instructions|INSTRUCTIONS|AGENTS\.md|ADDITIONAL_METADATA|USER_SETTINGS_CHANGE|CONTEXT_SUMMARY|turn_aborted)[^>]*>[\s\S]*?</\1>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex WindowsPathRegex = new Regex(
            @"(?:file:///)?([A-Za-z]:[/\\][^""'\r\n\t<>|*?\]]{2,220})",
            RegexOptions.Compiled);

        private static readonly Regex MultiWhitespaceRegex = new Regex(@"[ \t]{2,}", RegexOptions.Compiled);
        private static readonly Regex MultiBlankLinesRegex = new Regex(@"(\r?\n){3,}", RegexOptions.Compiled);

        // Secret redaction patterns (zero-false-positive focus on real token prefixes & credentials)
        private static readonly Regex[] SecretDirectPatterns = new Regex[]
        {
            new Regex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z0-9 ]*PRIVATE KEY-----", RegexOptions.Compiled),
            new Regex(@"\bsk-ant-[A-Za-z0-9_\-]{12,}\b", RegexOptions.Compiled),
            new Regex(@"\bsk-(?:proj|svcacct|live|test)-[A-Za-z0-9_\-]{16,}\b", RegexOptions.Compiled),
            new Regex(@"\bsk-[A-Za-z0-9]{24,}\b", RegexOptions.Compiled),
            new Regex(@"\b(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{20,}\b", RegexOptions.Compiled),
            new Regex(@"\bgithub_pat_[A-Za-z0-9_]{22,}\b", RegexOptions.Compiled),
            new Regex(@"\bAIza[0-9A-Za-z_\-]{30,}\b", RegexOptions.Compiled),
            new Regex(@"\bxox[baprs]-[0-9A-Za-z\-]{10,}\b", RegexOptions.Compiled),
            new Regex(@"\bAKIA[0-9A-Z]{16}\b", RegexOptions.Compiled),
            new Regex(@"\beyJ[A-Za-z0-9_\-]{12,}\.eyJ[A-Za-z0-9_\-]{12,}\.[A-Za-z0-9_\-]{12,}\b", RegexOptions.Compiled)
        };

        private static readonly Regex BearerSecretRegex = new Regex(
            @"(?i)(\bBearer\s+)([A-Za-z0-9\-._~+/]{16,}=*)",
            RegexOptions.Compiled);

        private static readonly Regex KeyValueSecretRegex = new Regex(
            @"(?i)(\b(?:API_KEY|OPENAI_API_KEY|ANTHROPIC_API_KEY|GEMINI_API_KEY|SECRET_KEY|ACCESS_TOKEN|REFRESH_TOKEN|CLIENT_SECRET|PRIVATE_KEY|AUTH_TOKEN)\s*[:=]\s*[""']?)([^\s""'`,;}{]{12,})([""']?)",
            RegexOptions.Compiled);

        private static JavaScriptSerializer CreateSerializer()
        {
            return new JavaScriptSerializer
            {
                MaxJsonLength = 8 * 1024 * 1024,
                RecursionLimit = 128
            };
        }

        public static string GetAntigravityBrainDir()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, @".gemini\antigravity\brain");
        }

        public static string NormalizeProviderKey(string providerOrAppId)
        {
            string k = (providerOrAppId ?? "").Trim().ToLowerInvariant();
            if (k == "claude" || k.Contains("claude")) return "claude";
            if (k == "codex" || k.Contains("codex") || k.Contains("chatgpt")) return "codex";
            if (k == "antigravity" || k.Contains("antigravity") || k == "agy") return "antigravity";
            return k;
        }

        public static bool SupportsSessionDiscovery(string providerOrAppId)
        {
            string k = NormalizeProviderKey(providerOrAppId);
            return k == "claude" || k == "codex" || k == "antigravity";
        }

        public static List<HandoffSessionSummary> DiscoverRecentSessions(string providerId, int maxSessions)
        {
            string norm = NormalizeProviderKey(providerId);
            if (norm == "claude")
            {
                return DiscoverClaudeSessions(QuotaService.GetClaudeProjectsDir(), maxSessions);
            }
            if (norm == "codex")
            {
                return DiscoverCodexSessions(QuotaService.GetCodexSessionsDir(), maxSessions);
            }
            if (norm == "antigravity")
            {
                return DiscoverAntigravitySessions(GetAntigravityBrainDir(), maxSessions);
            }
            return new List<HandoffSessionSummary>();
        }

        // ====================================================================
        // CLAUDE SESSION PARSER (~/.claude/projects/<encoded>/*.jsonl)
        // ====================================================================

        public static List<HandoffSessionSummary> DiscoverClaudeSessions(string projectsRoot, int maxSessions)
        {
            var results = new List<HandoffSessionSummary>();
            if (string.IsNullOrWhiteSpace(projectsRoot) || !Directory.Exists(projectsRoot)) return results;

            var files = CollectNewestFiles(projectsRoot, "*.jsonl", MaxCandidateFilesToInspect, true);
            foreach (var fi in files)
            {
                if (results.Count >= maxSessions) break;
                var session = ParseClaudeSessionFile(fi.FullName, fi.LastWriteTimeUtc);
                if (session != null) results.Add(session);
            }
            return results;
        }

        public static HandoffSessionSummary ParseClaudeSessionFile(string filePath, DateTime lastWriteUtc)
        {
            try
            {
                var lines = ReadHeadAndTailLines(filePath, HeadReadBytes, TailReadBytes);
                if (lines.Count == 0) return null;

                var serializer = CreateSerializer();
                string customTitle = null;
                string lastPrompt = null;
                string cwd = null;
                string sessionId = Path.GetFileNameWithoutExtension(filePath);
                string lastModel = null;
                var turns = new List<HandoffTurn>();
                int userCount = 0;

                foreach (var line in lines)
                {
                    if (string.IsNullOrWhiteSpace(line) || line[0] != '{') continue;
                    Dictionary<string, object> obj = null;
                    try { obj = serializer.DeserializeObject(line) as Dictionary<string, object>; }
                    catch { continue; }
                    if (obj == null) continue;

                    // Skip subagent sidechain events so only the primary conversation is handed off
                    if (GetBool(obj, "isSidechain")) continue;

                    string lineCwd = GetString(obj, "relocatedCwd") ?? GetString(obj, "cwd");
                    if (!string.IsNullOrWhiteSpace(lineCwd))
                    {
                        cwd = lineCwd.Trim();
                    }

                    string sid = GetString(obj, "sessionId");
                    if (!string.IsNullOrWhiteSpace(sid)) sessionId = sid.Trim();

                    string type = (GetString(obj, "type") ?? "").Trim().ToLowerInvariant();
                    if (type == "custom-title")
                    {
                        string ct = GetString(obj, "customTitle");
                        if (!string.IsNullOrWhiteSpace(ct)) customTitle = ct.Trim();
                        continue;
                    }
                    if (type == "last-prompt")
                    {
                        string lp = GetString(obj, "lastPrompt");
                        if (!string.IsNullOrWhiteSpace(lp)) lastPrompt = CleanTextBlock(lp);
                        continue;
                    }

                    if (type == "user")
                    {
                        if (GetBool(obj, "isMeta")) continue;
                        var msg = GetDict(obj, "message");
                        if (msg == null) continue;

                        string text = ExtractClaudeMessageText(msg, true);
                        text = CleanTextBlock(text);
                        if (string.IsNullOrWhiteSpace(text)) continue;

                        userCount++;
                        AppendTurnDedup(turns, "user", text, ParseIsoTimestamp(GetString(obj, "timestamp")));
                    }
                    else if (type == "assistant")
                    {
                        var msg = GetDict(obj, "message");
                        if (msg == null) continue;

                        string model = GetString(msg, "model");
                        if (!string.IsNullOrWhiteSpace(model) && !model.StartsWith("<", StringComparison.Ordinal))
                        {
                            lastModel = model.Trim();
                        }

                        string text = ExtractClaudeMessageText(msg, false);
                        text = CleanTextBlock(text);
                        if (string.IsNullOrWhiteSpace(text)) continue;

                        AppendTurnDedup(turns, "assistant", text, ParseIsoTimestamp(GetString(obj, "timestamp")));
                    }
                }

                if (turns.Count == 0 && string.IsNullOrWhiteSpace(lastPrompt) && string.IsNullOrWhiteSpace(customTitle))
                {
                    return null;
                }

                if (turns.Count == 0 && !string.IsNullOrWhiteSpace(lastPrompt))
                {
                    turns.Add(new HandoffTurn { Role = "user", Text = lastPrompt });
                    userCount = 1;
                }

                string title = customTitle;
                if (string.IsNullOrWhiteSpace(title))
                {
                    title = PickBestSessionTitle(turns, lastPrompt);
                }

                string normalizedWorkspace = NormalizeExistingDirOrKeep(cwd);
                string projName = ExtractProjectName(normalizedWorkspace, Path.GetFileName(Path.GetDirectoryName(filePath)));

                return new HandoffSessionSummary
                {
                    ProviderId = "claude",
                    SessionId = sessionId,
                    FilePath = filePath,
                    Title = TextHelpers.TruncateSafe(title, 64, "…"),
                    WorkspacePath = normalizedWorkspace,
                    ProjectName = projName,
                    LastModel = lastModel ?? "",
                    LastModifiedUtc = lastWriteUtc,
                    TotalUserTurns = Math.Max(userCount, CountRole(turns, "user")),
                    RecentTurns = TrimRecentTurns(turns, 10)
                };
            }
            catch
            {
                return null;
            }
        }

        private static string ExtractClaudeMessageText(Dictionary<string, object> msg, bool isUser)
        {
            object rawContent;
            if (!msg.TryGetValue("content", out rawContent) || rawContent == null) return "";

            string direct = rawContent as string;
            if (direct != null) return direct;

            var seq = rawContent as IEnumerable;
            if (seq == null) return "";

            var parts = new List<string>();
            foreach (var item in seq)
            {
                var block = item as Dictionary<string, object>;
                if (block == null) continue;
                string btype = (GetString(block, "type") ?? "").Trim().ToLowerInvariant();
                if (btype == "text")
                {
                    string t = GetString(block, "text");
                    if (!string.IsNullOrWhiteSpace(t)) parts.Add(t.Trim());
                }
                else if (isUser && string.IsNullOrEmpty(btype))
                {
                    string t = GetString(block, "text");
                    if (!string.IsNullOrWhiteSpace(t)) parts.Add(t.Trim());
                }
            }
            return string.Join("\n", parts);
        }

        // ====================================================================
        // CODEX SESSION PARSER (~/.codex/sessions/YYYY/MM/DD/rollout-*.jsonl)
        // ====================================================================

        public static List<HandoffSessionSummary> DiscoverCodexSessions(string sessionsRoot, int maxSessions)
        {
            var results = new List<HandoffSessionSummary>();
            if (string.IsNullOrWhiteSpace(sessionsRoot) || !Directory.Exists(sessionsRoot)) return results;

            var files = CollectNewestFiles(sessionsRoot, "*.jsonl", MaxCandidateFilesToInspect, false);
            foreach (var fi in files)
            {
                if (results.Count >= maxSessions) break;
                var session = ParseCodexSessionFile(fi.FullName, fi.LastWriteTimeUtc);
                if (session != null) results.Add(session);
            }
            return results;
        }

        public static HandoffSessionSummary ParseCodexSessionFile(string filePath, DateTime lastWriteUtc)
        {
            try
            {
                var lines = ReadHeadAndTailLines(filePath, HeadReadBytes, TailReadBytes);
                if (lines.Count == 0) return null;

                var serializer = CreateSerializer();
                string cwd = null;
                string sessionId = Path.GetFileNameWithoutExtension(filePath);
                string lastModel = null;
                var turns = new List<HandoffTurn>();
                int userCount = 0;

                foreach (var line in lines)
                {
                    if (string.IsNullOrWhiteSpace(line) || line[0] != '{') continue;
                    Dictionary<string, object> obj = null;
                    try { obj = serializer.DeserializeObject(line) as Dictionary<string, object>; }
                    catch { continue; }
                    if (obj == null) continue;

                    string type = (GetString(obj, "type") ?? "").Trim().ToLowerInvariant();
                    var payload = GetDict(obj, "payload");
                    if (payload == null) continue;

                    if (type == "session_meta" || type == "turn_context")
                    {
                        string pCwd = GetString(payload, "cwd");
                        if (!string.IsNullOrWhiteSpace(pCwd)) cwd = pCwd.Trim();
                        string sid = GetString(payload, "id") ?? GetString(payload, "session_id");
                        if (!string.IsNullOrWhiteSpace(sid)) sessionId = sid.Trim();
                        string model = GetString(payload, "model");
                        if (!string.IsNullOrWhiteSpace(model)) lastModel = model.Trim();
                        // Skip internal background auto-review subagent rollouts
                        if (string.Equals(lastModel, "codex-auto-review", StringComparison.OrdinalIgnoreCase))
                        {
                            return null;
                        }
                        continue;
                    }

                    if (type == "response_item")
                    {
                        string pType = (GetString(payload, "type") ?? "").Trim().ToLowerInvariant();
                        if (pType != "message") continue;

                        string role = (GetString(payload, "role") ?? "").Trim().ToLowerInvariant();
                        // Strictly skip developer/system instruction messages!
                        if (role != "user" && role != "assistant") continue;

                        string text = ExtractCodexContentText(payload);
                        text = CleanCodexMessageText(text, role == "user");
                        if (string.IsNullOrWhiteSpace(text)) continue;

                        if (role == "user") userCount++;
                        AppendTurnDedup(turns, role, text, ParseIsoTimestamp(GetString(obj, "timestamp")));
                    }
                    else if (type == "event_msg")
                    {
                        string pType = (GetString(payload, "type") ?? "").Trim().ToLowerInvariant();
                        if (pType == "user_message")
                        {
                            string msg = CleanCodexMessageText(GetString(payload, "message"), true);
                            if (!string.IsNullOrWhiteSpace(msg))
                            {
                                userCount++;
                                AppendTurnDedup(turns, "user", msg, ParseIsoTimestamp(GetString(obj, "timestamp")));
                            }
                        }
                    }
                }

                if (turns.Count == 0) return null;

                string title = PickBestSessionTitle(turns, null);
                string normalizedWorkspace = NormalizeExistingDirOrKeep(cwd);
                string projName = ExtractProjectName(normalizedWorkspace, "");

                return new HandoffSessionSummary
                {
                    ProviderId = "codex",
                    SessionId = sessionId,
                    FilePath = filePath,
                    Title = TextHelpers.TruncateSafe(title, 64, "…"),
                    WorkspacePath = normalizedWorkspace,
                    ProjectName = projName,
                    LastModel = lastModel ?? "",
                    LastModifiedUtc = lastWriteUtc,
                    TotalUserTurns = Math.Max(userCount, CountRole(turns, "user")),
                    RecentTurns = TrimRecentTurns(turns, 10)
                };
            }
            catch
            {
                return null;
            }
        }

        private static string ExtractCodexContentText(Dictionary<string, object> payload)
        {
            object rawContent;
            if (!payload.TryGetValue("content", out rawContent) || rawContent == null) return "";

            string direct = rawContent as string;
            if (direct != null) return direct;

            var seq = rawContent as IEnumerable;
            if (seq == null) return "";

            var parts = new List<string>();
            foreach (var item in seq)
            {
                var block = item as Dictionary<string, object>;
                if (block == null) continue;
                string btype = (GetString(block, "type") ?? "").Trim().ToLowerInvariant();
                if (btype == "input_text" || btype == "output_text" || btype == "text")
                {
                    string t = GetString(block, "text");
                    if (!string.IsNullOrWhiteSpace(t)) parts.Add(t.Trim());
                }
            }
            return string.Join("\n", parts);
        }

        private static string CleanCodexMessageText(string raw, bool isUser)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string cleaned = CleanTextBlock(raw);
            if (string.IsNullOrWhiteSpace(cleaned)) return "";

            if (isUser)
            {
                string trimmed = cleaned.TrimStart();
                if (trimmed.StartsWith("# AGENTS.md instructions", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("<environment_context>", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("<permissions instructions>", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("<INSTRUCTIONS>", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("The following is the Codex agent history added since your last", StringComparison.OrdinalIgnoreCase))
                {
                    return "";
                }
            }
            return cleaned;
        }

        // ====================================================================
        // ANTIGRAVITY SESSION PARSER (~/.gemini/antigravity/brain/<id>/.system_generated/logs/transcript.jsonl)
        // ====================================================================

        public static List<HandoffSessionSummary> DiscoverAntigravitySessions(string brainRoot, int maxSessions)
        {
            var results = new List<HandoffSessionSummary>();
            if (string.IsNullOrWhiteSpace(brainRoot) || !Directory.Exists(brainRoot)) return results;

            var candidates = new List<FileInfo>();
            try
            {
                foreach (var dir in Directory.GetDirectories(brainRoot))
                {
                    try
                    {
                        string transcript = Path.Combine(dir, @".system_generated\logs\transcript.jsonl");
                        if (File.Exists(transcript))
                        {
                            candidates.Add(new FileInfo(transcript));
                        }
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }

            candidates.Sort(delegate(FileInfo a, FileInfo b)
            {
                return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc);
            });

            int inspected = 0;
            foreach (var fi in candidates)
            {
                if (results.Count >= maxSessions || inspected >= MaxCandidateFilesToInspect) break;
                inspected++;
                var session = ParseAntigravityTranscriptFile(fi.FullName, fi.LastWriteTimeUtc);
                if (session != null) results.Add(session);
            }
            return results;
        }

        public static HandoffSessionSummary ParseAntigravityTranscriptFile(string filePath, DateTime lastWriteUtc)
        {
            try
            {
                var lines = ReadHeadAndTailLines(filePath, HeadReadBytes, TailReadBytes);
                if (lines.Count == 0) return null;

                var serializer = CreateSerializer();
                var turns = new List<HandoffTurn>();
                var candidatePaths = new List<string>();
                string lastModel = null;
                int userCount = 0;
                bool sawExplicitUser = false;

                foreach (var line in lines)
                {
                    if (string.IsNullOrWhiteSpace(line) || line[0] != '{') continue;
                    Dictionary<string, object> obj = null;
                    try { obj = serializer.DeserializeObject(line) as Dictionary<string, object>; }
                    catch { continue; }
                    if (obj == null) continue;

                    string type = (GetString(obj, "type") ?? "").Trim().ToUpperInvariant();
                    string source = (GetString(obj, "source") ?? "").Trim().ToUpperInvariant();

                    if (type == "USER_INPUT")
                    {
                        // Skip internal subagent/system-injected inputs when explicit user tags exist
                        if (source == "SYSTEM" || source == "SUBAGENT") continue;
                        string raw = GetString(obj, "content");
                        if (string.IsNullOrWhiteSpace(raw)) continue;

                        if (source == "USER_EXPLICIT") sawExplicitUser = true;
                        string extracted = ExtractAntigravityUserText(raw);
                        if (string.IsNullOrWhiteSpace(extracted)) continue;

                        // Skip pure subagent delegation briefs if not USER_EXPLICIT
                        if (!sawExplicitUser &&
                            (extracted.StartsWith("You are ", StringComparison.OrdinalIgnoreCase) ||
                             extracted.StartsWith("Role:", StringComparison.OrdinalIgnoreCase)))
                        {
                            continue;
                        }

                        userCount++;
                        AppendTurnDedup(turns, "user", extracted, ParseIsoTimestamp(GetString(obj, "created_at")));
                        CollectWindowsPaths(raw, candidatePaths);
                    }
                    else if (type == "PLANNER_RESPONSE")
                    {
                        string model = GetString(obj, "model");
                        if (!string.IsNullOrWhiteSpace(model)) lastModel = model.Trim();

                        // Visible assistant response (ignoring private "thinking")
                        string content = GetString(obj, "content");
                        if (!string.IsNullOrWhiteSpace(content))
                        {
                            string cleaned = CleanTextBlock(content);
                            if (!string.IsNullOrWhiteSpace(cleaned))
                            {
                                AppendTurnDedup(turns, "assistant", cleaned, ParseIsoTimestamp(GetString(obj, "created_at")));
                            }
                            CollectWindowsPaths(content, candidatePaths);
                        }

                        // Scan tool_calls arguments for workspace file paths
                        object tcObj;
                        if (obj.TryGetValue("tool_calls", out tcObj) && tcObj != null)
                        {
                            CollectPathsFromToolCalls(tcObj, candidatePaths);
                        }
                    }
                }

                if (turns.Count == 0 || userCount == 0) return null;

                string convId = "";
                try
                {
                    // <brain>/<conv-id>/.system_generated/logs/transcript.jsonl
                    string logsDir = Path.GetDirectoryName(filePath);
                    string sysDir = !string.IsNullOrEmpty(logsDir) ? Path.GetDirectoryName(logsDir) : null;
                    string brainDir = !string.IsNullOrEmpty(sysDir) ? Path.GetDirectoryName(sysDir) : null;
                    convId = !string.IsNullOrEmpty(brainDir) ? Path.GetFileName(brainDir) : Path.GetFileNameWithoutExtension(filePath);
                }
                catch { }

                string workspace = InferWorkspaceFromPaths(candidatePaths);
                string title = PickBestSessionTitle(turns, null);
                string projName = ExtractProjectName(workspace, "");

                return new HandoffSessionSummary
                {
                    ProviderId = "antigravity",
                    SessionId = convId,
                    FilePath = filePath,
                    Title = TextHelpers.TruncateSafe(title, 64, "…"),
                    WorkspacePath = workspace,
                    ProjectName = projName,
                    LastModel = lastModel ?? "",
                    LastModifiedUtc = lastWriteUtc,
                    TotalUserTurns = Math.Max(userCount, CountRole(turns, "user")),
                    RecentTurns = TrimRecentTurns(turns, 10)
                };
            }
            catch
            {
                return null;
            }
        }

        private static string ExtractAntigravityUserText(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";

            var m = UserRequestTagRegex.Match(raw);
            if (m.Success)
            {
                return CleanTextBlock(m.Groups[1].Value);
            }

            // Fallback: strip metadata/context summary wrappers if present
            return CleanTextBlock(raw);
        }

        private static void CollectPathsFromToolCalls(object tcObj, List<string> target)
        {
            var seq = tcObj as IEnumerable;
            if (seq == null || tcObj is string) return;
            foreach (var item in seq)
            {
                var call = item as Dictionary<string, object>;
                if (call == null) continue;
                var args = GetDict(call, "args");
                if (args == null) continue;
                foreach (var kv in args)
                {
                    string s = kv.Value as string;
                    if (!string.IsNullOrWhiteSpace(s))
                    {
                        CollectWindowsPaths(s, target);
                    }
                }
            }
        }

        private static void CollectWindowsPaths(string text, List<string> target)
        {
            if (string.IsNullOrEmpty(text) || target.Count >= 120) return;
            string unescaped = text.Replace("\\\\", "\\").Replace("%3A", ":").Replace("%3a", ":");
            foreach (Match m in WindowsPathRegex.Matches(unescaped))
            {
                if (!m.Success) continue;
                string cand = m.Groups[1].Value.Trim().TrimEnd('\\', '/', '.', ',', ';', ')', ']', '`');
                if (cand.Length < 4) continue;
                cand = cand.Replace('/', '\\');
                if (IsHardExcludedPath(cand)) continue;
                target.Add(cand);
                if (target.Count >= 120) break;
            }
        }

        private static bool IsHardExcludedPath(string path)
        {
            string low = path.ToLowerInvariant();
            return low.Contains(@"\.gemini\") ||
                   low.Contains(@"\.claude\") ||
                   low.Contains(@"\.codex\") ||
                   low.Contains(@"\windows\") ||
                   low.Contains(@"\program files") ||
                   low.Contains(@"\programdata\") ||
                   low.Contains(@"\node_modules\");
        }

        private static bool IsExcludedSystemPath(string path)
        {
            if (IsHardExcludedPath(path)) return true;
            string low = path.ToLowerInvariant();
            if (low.Contains(@"\appdata\") || low.Contains(@"\temp\"))
            {
                // Still allow explicit git repos inside temp/custom dirs (e.g. automated tests or scratch repos)
                try
                {
                    if (Directory.Exists(Path.Combine(path, ".git")) || File.Exists(Path.Combine(path, ".git")))
                    {
                        return false;
                    }
                }
                catch { }
                return true;
            }
            return false;
        }

        public static string InferWorkspaceFromPaths(List<string> paths)
        {
            if (paths == null || paths.Count == 0) return "";

            var gitRootVotes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var folderVotes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var raw in paths)
            {
                try
                {
                    string dir = raw;
                    if (File.Exists(raw))
                    {
                        dir = Path.GetDirectoryName(raw);
                    }
                    else if (!Directory.Exists(raw))
                    {
                        // Walk up until an existing parent folder is found (handles deleted/renamed files)
                        string probe = Path.GetDirectoryName(raw);
                        int hops = 0;
                        while (!string.IsNullOrEmpty(probe) && !Directory.Exists(probe) && hops < 4)
                        {
                            probe = Path.GetDirectoryName(probe);
                            hops++;
                        }
                        dir = (!string.IsNullOrEmpty(probe) && Directory.Exists(probe)) ? probe : "";
                    }

                    if (string.IsNullOrEmpty(dir)) continue;

                    // Prefer nearest .git root above this path (check before generic AppData/Temp exclusion!)
                    string gitRoot = FindNearestGitRoot(dir);
                    if (!string.IsNullOrEmpty(gitRoot) && !IsExcludedSystemPath(gitRoot))
                    {
                        int c;
                        gitRootVotes.TryGetValue(gitRoot, out c);
                        gitRootVotes[gitRoot] = c + 1;
                    }
                    else if (!IsExcludedSystemPath(dir))
                    {
                        int c;
                        folderVotes.TryGetValue(dir, out c);
                        folderVotes[dir] = c + 1;
                    }
                }
                catch
                {
                }
            }

            if (gitRootVotes.Count > 0)
            {
                return gitRootVotes.OrderByDescending(delegate(KeyValuePair<string, int> kv) { return kv.Value; }).First().Key;
            }
            if (folderVotes.Count > 0)
            {
                return folderVotes.OrderByDescending(delegate(KeyValuePair<string, int> kv) { return kv.Value; }).First().Key;
            }
            return "";
        }

        private static string FindNearestGitRoot(string startDir)
        {
            try
            {
                string cur = startDir;
                int depth = 0;
                while (!string.IsNullOrEmpty(cur) && depth < 12)
                {
                    string dotGit = Path.Combine(cur, ".git");
                    if (Directory.Exists(dotGit) || File.Exists(dotGit))
                    {
                        return cur;
                    }
                    string parent = Path.GetDirectoryName(cur);
                    if (string.IsNullOrEmpty(parent) || string.Equals(parent, cur, StringComparison.OrdinalIgnoreCase)) break;
                    cur = parent;
                    depth++;
                }
            }
            catch
            {
            }
            return "";
        }

        // ====================================================================
        // SILENT GIT CONTEXT COLLECTOR (0 CONSOLE FLASHES!)
        // ====================================================================

        public static async Task<HandoffGitSnapshot> CollectGitSnapshotAsync(string workspacePath)
        {
            var snap = new HandoffGitSnapshot();
            if (string.IsNullOrWhiteSpace(workspacePath) || !Directory.Exists(workspacePath)) return snap;

            string gitExe = QuotaService.FindInPath("git.exe");
            if (string.IsNullOrWhiteSpace(gitExe)) return snap;

            string quoted = "\"" + workspacePath.Trim().Trim('"') + "\"";

            // Run rev-parse first to verify it is a real Git repo
            string topOut = await QuotaService.RunHiddenProcessStdoutAsync(
                gitExe, "-C " + quoted + " rev-parse --show-toplevel", 1500).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(topOut)) return snap;

            snap.IsGitRepo = true;
            snap.RootPath = topOut.Trim().Replace('/', '\\');

            // Fetch branch, status, and recent commits in parallel (each silent via native Win32 JobObject!)
            var tBranch = QuotaService.RunHiddenProcessStdoutAsync(gitExe, "-C " + quoted + " branch --show-current", 1500);
            var tStatus = QuotaService.RunHiddenProcessStdoutAsync(gitExe, "-C " + quoted + " status --short", 1500);
            var tLog = QuotaService.RunHiddenProcessStdoutAsync(gitExe, "-C " + quoted + " log -n 5 --oneline", 1500);

            await Task.WhenAll(tBranch, tStatus, tLog).ConfigureAwait(false);

            snap.Branch = (tBranch.Result ?? "").Trim();
            if (string.IsNullOrEmpty(snap.Branch)) snap.Branch = "detached HEAD";

            string statusRaw = tStatus.Result ?? "";
            if (!string.IsNullOrWhiteSpace(statusRaw))
            {
                var lines = statusRaw.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                snap.TotalChangedCount = lines.Length;
                for (int i = 0; i < lines.Length && snap.ChangedFiles.Count < 18; i++)
                {
                    string ln = lines[i].TrimEnd();
                    if (!string.IsNullOrWhiteSpace(ln)) snap.ChangedFiles.Add(ln);
                }
            }

            string logRaw = tLog.Result ?? "";
            if (!string.IsNullOrWhiteSpace(logRaw))
            {
                var lines = logRaw.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < lines.Length && snap.RecentCommits.Count < 5; i++)
                {
                    string ln = lines[i].Trim();
                    if (!string.IsNullOrWhiteSpace(ln)) snap.RecentCommits.Add(ln);
                }
            }

            return snap;
        }

        // ====================================================================
        // AUTOMATIC SECRET REDACTION & MARKDOWN HANDOFF GENERATOR
        // ====================================================================

        public static string RedactSecrets(string input, out int redactedCount)
        {
            redactedCount = 0;
            if (string.IsNullOrEmpty(input)) return "";

            int count = 0;
            string current = input;

            foreach (var rx in SecretDirectPatterns)
            {
                current = rx.Replace(current, delegate(Match m)
                {
                    count++;
                    return "[REDACTED]";
                });
            }

            current = BearerSecretRegex.Replace(current, delegate(Match m)
            {
                count++;
                return m.Groups[1].Value + "[REDACTED]";
            });

            current = KeyValueSecretRegex.Replace(current, delegate(Match m)
            {
                if (m.Groups[2].Value.IndexOf("[REDACTED]", StringComparison.Ordinal) >= 0) return m.Value;
                count++;
                return m.Groups[1].Value + "[REDACTED]" + m.Groups[3].Value;
            });

            redactedCount = count;
            return current;
        }

        public static HandoffPackage BuildHandoffPackage(
            HandoffSessionSummary session,
            string sourceDisplayName,
            string targetDisplayName,
            HandoffGitSnapshot git,
            HandoffBuildOptions options)
        {
            var opts = options ?? new HandoffBuildOptions();
            string srcName = string.IsNullOrWhiteSpace(sourceDisplayName) ? "Source AI" : sourceDisplayName.Trim();
            string dstName = string.IsNullOrWhiteSpace(targetDisplayName) ? "Target AI" : targetDisplayName.Trim();
            bool isFreshReset = opts.IsFreshChatReset || string.Equals(srcName, dstName, StringComparison.OrdinalIgnoreCase);

            string workspace = !string.IsNullOrWhiteSpace(opts.OverrideWorkspacePath)
                ? opts.OverrideWorkspacePath.Trim()
                : (session != null ? (session.WorkspacePath ?? "") : "");

            string projName = ExtractProjectName(workspace, session != null ? session.ProjectName : "");
            if (string.IsNullOrWhiteSpace(projName)) projName = "Current Project";

            var sb = new StringBuilder(2048);
            if (isFreshReset)
            {
                sb.AppendFormat("# Fresh Chat · Cold Reset ({0})\r\n\r\n", dstName);
                sb.AppendFormat(
                    "Starting a **fresh, clean {0} chat** to drop accumulated context bloat. Treat the current workspace files and Git state below as ground truth — do not rely on assumptions from earlier turns without verifying.\r\n\r\n",
                    dstName);
            }
            else
            {
                sb.AppendFormat("# Project Handoff ({0} → {1})\r\n\r\n", srcName, dstName);
                sb.AppendFormat("You are continuing an active development session handed off from **{0}** to **{1}**.\r\n\r\n", srcName, dstName);
            }

            sb.Append("## Workspace & Git Context\r\n");
            sb.AppendFormat("- **Project:** `{0}`\r\n", projName);
            if (opts.IncludeWorkspacePath && !string.IsNullOrWhiteSpace(workspace))
            {
                sb.AppendFormat("- **Directory:** `{0}`\r\n", workspace);
            }
            if (session != null && !string.IsNullOrWhiteSpace(session.Title))
            {
                sb.AppendFormat("- **Session Focus:** {0}\r\n", session.Title);
            }
            if (session != null && !string.IsNullOrWhiteSpace(session.LastModel))
            {
                sb.AppendFormat("- **Previous Model:** `{0}`\r\n", session.LastModel);
            }

            if (opts.IncludeGitContext && git != null && git.IsGitRepo)
            {
                sb.AppendFormat("- **Git Branch:** `{0}` ({1})\r\n",
                    git.Branch,
                    git.TotalChangedCount == 0
                        ? "clean working tree"
                        : string.Format("{0} uncommitted change{1}", git.TotalChangedCount, git.TotalChangedCount == 1 ? "" : "s"));

                if (git.ChangedFiles.Count > 0)
                {
                    sb.Append("- **Modified / Untracked Files:**\r\n");
                    foreach (var f in git.ChangedFiles)
                    {
                        sb.AppendFormat("  - `{0}`\r\n", f);
                    }
                    if (git.TotalChangedCount > git.ChangedFiles.Count)
                    {
                        sb.AppendFormat("  - *(+{0} more files)*\r\n", git.TotalChangedCount - git.ChangedFiles.Count);
                    }
                }

                if (git.RecentCommits.Count > 0)
                {
                    sb.Append("- **Recent Commits:**\r\n");
                    foreach (var c in git.RecentCommits)
                    {
                        sb.AppendFormat("  - `{0}`\r\n", c);
                    }
                }
            }
            sb.Append("\r\n");

            if (opts.IncludeRecentTurns && session != null && session.RecentTurns != null && session.RecentTurns.Count > 0)
            {
                int defaultMax = isFreshReset ? Math.Min(4, opts.MaxRecentTurns) : opts.MaxRecentTurns;
                int maxTurns = Math.Max(2, Math.Min(10, defaultMax));
                var slice = session.RecentTurns.Skip(Math.Max(0, session.RecentTurns.Count - maxTurns)).ToList();

                sb.Append(isFreshReset ? "## Latest Context Snapshot (Compact)\r\n" : "## Recent Conversation Context\r\n");
                foreach (var turn in slice)
                {
                    bool isUser = string.Equals(turn.Role, "user", StringComparison.OrdinalIgnoreCase);
                    int cap = isFreshReset
                        ? (isUser ? 280 : 320)
                        : (isUser ? MaxTurnCharsUser : MaxTurnCharsAssistant);
                    string snippet = CondenseForPrompt(turn.Text, cap);
                    if (string.IsNullOrWhiteSpace(snippet)) continue;
                    sb.AppendFormat("- **{0}:** {1}\r\n", isUser ? "User" : srcName, snippet);
                }
                sb.Append("\r\n");
            }

            if (!string.IsNullOrWhiteSpace(opts.CustomNote))
            {
                sb.Append("## Specific Instructions for Next Step\r\n");
                sb.Append(opts.CustomNote.Trim()).Append("\r\n\r\n");
            }

            if (isFreshReset)
            {
                sb.Append("## Cold-Reset Directive\r\n");
                sb.Append("Verify the current files and Git diff directly as the source of truth, ignore any dead ends from the previous thread, and continue cleanly from the latest request above without repeating completed work.");
            }
            else
            {
                sb.Append("## Continuation Directive\r\n");
                sb.AppendFormat(
                    "Please inspect the current workspace state and modified files above, verify what is already implemented, and seamlessly continue from where **{0}** left off without repeating completed work.",
                    srcName);
            }

            int redactedCount;
            string safeMarkdown = RedactSecrets(sb.ToString(), out redactedCount);

            return new HandoffPackage
            {
                Markdown = safeMarkdown,
                EffectiveWorkspacePath = workspace,
                Git = git,
                RedactedSecretCount = redactedCount,
                EstimatedTokens = Math.Max(1, (int)Math.Ceiling(safeMarkdown.Length / 4.0))
            };
        }

        // ====================================================================
        // HELPERS & BOUNDED STREAMING IO
        // ====================================================================

        private static List<FileInfo> CollectNewestFiles(string rootDir, string pattern, int limit, bool skipSubagentsFolder)
        {
            var found = new List<FileInfo>();
            var stack = new Stack<string>();
            stack.Push(rootDir);

            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                try
                {
                    foreach (var f in Directory.GetFiles(dir, pattern))
                    {
                        try
                        {
                            var fi = new FileInfo(f);
                            if (fi.Length > 20) found.Add(fi);
                        }
                        catch { }
                    }
                }
                catch { }

                try
                {
                    foreach (var sub in Directory.GetDirectories(dir))
                    {
                        try
                        {
                            if (skipSubagentsFolder)
                            {
                                string name = Path.GetFileName(sub);
                                if (string.Equals(name, "subagents", StringComparison.OrdinalIgnoreCase)) continue;
                            }
                            var attrs = File.GetAttributes(sub);
                            if ((attrs & FileAttributes.ReparsePoint) != 0) continue;
                            stack.Push(sub);
                        }
                        catch { }
                    }
                }
                catch { }
            }

            found.Sort(delegate(FileInfo a, FileInfo b)
            {
                return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc);
            });

            if (found.Count > limit) found.RemoveRange(limit, found.Count - limit);
            return found;
        }

        public static List<string> ReadHeadAndTailLines(string path, int headBytes, int tailBytes)
        {
            var lines = new List<string>();
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long len = fs.Length;
                    if (len <= 0) return lines;

                    if (len <= (long)headBytes + tailBytes)
                    {
                        using (var sr = new StreamReader(fs, Encoding.UTF8, true))
                        {
                            string ln;
                            while ((ln = sr.ReadLine()) != null)
                            {
                                if (!string.IsNullOrWhiteSpace(ln)) lines.Add(ln);
                            }
                        }
                        return lines;
                    }

                    // 1. Read head slice (captures session_meta / cwd / custom-title / original user request)
                    byte[] headBuf = new byte[headBytes];
                    int readHead = fs.Read(headBuf, 0, headBuf.Length);
                    if (readHead > 0)
                    {
                        string headText = Encoding.UTF8.GetString(headBuf, 0, readHead);
                        int lastNl = headText.LastIndexOf('\n');
                        if (lastNl > 0) headText = headText.Substring(0, lastNl);
                        foreach (var ln in headText.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            if (!string.IsNullOrWhiteSpace(ln)) lines.Add(ln);
                        }
                    }

                    // 2. Read tail slice (captures newest turns, latest cwd, latest custom-title)
                    long tailStart = Math.Max(0, len - tailBytes);
                    fs.Seek(tailStart, SeekOrigin.Begin);
                    using (var sr = new StreamReader(fs, Encoding.UTF8, true))
                    {
                        if (tailStart > 0) sr.ReadLine(); // drop partial first line
                        string ln;
                        while ((ln = sr.ReadLine()) != null)
                        {
                            if (!string.IsNullOrWhiteSpace(ln)) lines.Add(ln);
                        }
                    }
                }
            }
            catch
            {
            }
            return lines;
        }

        private static string CleanTextBlock(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = StripXmlBlockRegex.Replace(raw, " ");
            s = s.Replace("\r\n", "\n").Replace('\r', '\n');
            s = MultiBlankLinesRegex.Replace(s, "\n\n");
            return s.Trim();
        }

        private static string CondenseForPrompt(string text, int maxChars)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            // Collapse noisy newlines into readable single-paragraph summary per bullet
            string flat = text.Replace("\r\n", "\n").Replace('\r', '\n');
            var lines = flat.Split('\n');
            var kept = new List<string>();
            foreach (var l in lines)
            {
                string t = MultiWhitespaceRegex.Replace(l.Trim(), " ");
                if (!string.IsNullOrEmpty(t)) kept.Add(t);
            }
            string joined = string.Join(" ", kept);
            return TextHelpers.TruncateSafe(joined, maxChars, "…");
        }

        private static void AppendTurnDedup(List<HandoffTurn> turns, string role, string text, DateTime? ts)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (turns.Count > 0)
            {
                var prev = turns[turns.Count - 1];
                if (string.Equals(prev.Role, role, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(prev.Text, text, StringComparison.Ordinal))
                {
                    return;
                }
            }
            turns.Add(new HandoffTurn { Role = role, Text = text, TimestampUtc = ts });
        }

        private static List<HandoffTurn> TrimRecentTurns(List<HandoffTurn> turns, int maxCount)
        {
            if (turns == null || turns.Count <= maxCount) return turns ?? new List<HandoffTurn>();
            return turns.Skip(turns.Count - maxCount).ToList();
        }

        private static int CountRole(List<HandoffTurn> turns, string role)
        {
            int c = 0;
            if (turns == null) return 0;
            foreach (var t in turns)
            {
                if (string.Equals(t.Role, role, StringComparison.OrdinalIgnoreCase)) c++;
            }
            return c;
        }

        private static string PickBestSessionTitle(List<HandoffTurn> turns, string fallback)
        {
            // Prefer the most recent substantive user message (> 8 chars) so short replies like "A" or "ja" don't become the title!
            if (turns != null)
            {
                for (int i = turns.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(turns[i].Role, "user", StringComparison.OrdinalIgnoreCase))
                    {
                        string t = FirstMeaningfulLine(turns[i].Text);
                        if (t.Length >= 10) return t;
                    }
                }
                for (int i = 0; i < turns.Count; i++)
                {
                    if (string.Equals(turns[i].Role, "user", StringComparison.OrdinalIgnoreCase))
                    {
                        string t = FirstMeaningfulLine(turns[i].Text);
                        if (!string.IsNullOrEmpty(t)) return t;
                    }
                }
                for (int i = turns.Count - 1; i >= 0; i--)
                {
                    string t = FirstMeaningfulLine(turns[i].Text);
                    if (t.Length >= 8) return t;
                }
            }
            if (!string.IsNullOrWhiteSpace(fallback)) return FirstMeaningfulLine(fallback);
            return L.T("Active session", "Aktive Session");
        }

        private static string FirstMeaningfulLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            var lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var raw in lines)
            {
                string t = raw.Replace("**", "").Replace("__", "").Trim().TrimStart('#', '-', '*', '>', ' ');
                if (t.Length > 0) return t;
            }
            return "";
        }

        private static string NormalizeExistingDirOrKeep(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            string clean = path.Trim().Trim('"').Replace('/', '\\').TrimEnd('\\');
            if (clean.Length == 2 && clean[1] == ':') clean += "\\";
            return clean;
        }

        public static string ExtractProjectName(string workspacePath, string fallback)
        {
            if (!string.IsNullOrWhiteSpace(workspacePath))
            {
                try
                {
                    string clean = workspacePath.Trim().TrimEnd('\\', '/');
                    string leaf = Path.GetFileName(clean);
                    if (!string.IsNullOrWhiteSpace(leaf)) return leaf;
                }
                catch { }
            }
            return string.IsNullOrWhiteSpace(fallback) ? "" : fallback.Trim();
        }

        public static string FormatRelativeAge(DateTime utc)
        {
            if (utc == DateTime.MinValue) return "";
            var span = DateTime.UtcNow - utc;
            if (span.TotalMinutes < 2) return L.T("just now", "gerade eben");
            if (span.TotalHours < 1) return L.F("{0}m ago", "vor {0}m", (int)span.TotalMinutes);
            if (span.TotalDays < 1) return L.F("{0}h ago", "vor {0}h", (int)span.TotalHours);
            return L.F("{0}d ago", "vor {0}d", (int)span.TotalDays);
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object val;
            return d.TryGetValue(key, out val) ? (val as Dictionary<string, object>) : null;
        }

        private static string GetString(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object val;
            if (d.TryGetValue(key, out val) && val != null) return val.ToString();
            return null;
        }

        private static bool GetBool(Dictionary<string, object> d, string key)
        {
            if (d == null) return false;
            object val;
            if (!d.TryGetValue(key, out val) || val == null) return false;
            if (val is bool) return (bool)val;
            bool parsed;
            return bool.TryParse(val.ToString(), out parsed) && parsed;
        }

        private static DateTime? ParseIsoTimestamp(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            DateTime dt;
            if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt))
            {
                return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
            }
            return null;
        }

        // ====================================================================
        // AUTOMATED SELF-TEST (#20)
        // ====================================================================

        public static string RunSelfTest()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "aioverseer_handoff_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempRoot);

                // 1. Claude JSONL test (sidechain skip, isMeta skip, custom-title, cwd, thinking skip)
                string claudeDir = Path.Combine(tempRoot, "claude_proj");
                Directory.CreateDirectory(claudeDir);
                string claudeFile = Path.Combine(claudeDir, "sess1.jsonl");
                File.WriteAllLines(claudeFile, new string[]
                {
                    @"{""type"":""custom-title"",""customTitle"":""Refactor Billing API"",""cwd"":""C:\\Work\\BillingApp""}",
                    @"{""type"":""user"",""isSidechain"":true,""message"":{""role"":""user"",""content"":""Sidechain noise""}}",
                    @"{""type"":""user"",""isMeta"":true,""message"":{""role"":""user"",""content"":""Meta prompt""}}",
                    @"{""type"":""user"",""cwd"":""C:\\Work\\BillingApp"",""message"":{""role"":""user"",""content"":""Add Stripe webhook signature verification""}}",
                    @"{""type"":""assistant"",""message"":{""model"":""claude-sonnet-4"",""role"":""assistant"",""content"":[{""type"":""thinking"",""thinking"":""secret thought""},{""type"":""text"",""text"":""Implemented HMAC check with key " + "sk-" + "ant-api03-ABCDEF1234567890XYZ." + @"""}]}}"
                }, Encoding.UTF8);

                var cSessions = DiscoverClaudeSessions(tempRoot, 5);
                if (cSessions.Count != 1 || cSessions[0].Title != "Refactor Billing API" ||
                    cSessions[0].ProjectName != "BillingApp" || cSessions[0].RecentTurns.Count != 2 ||
                    cSessions[0].RecentTurns[1].Text.IndexOf("secret thought", StringComparison.Ordinal) >= 0)
                {
                    return "FAIL: Claude JSONL discovery/parsing failed";
                }

                // 2. Codex JSONL test (developer role skip, environment_context skip, session_meta cwd)
                string codexDir = Path.Combine(tempRoot, "codex_sess");
                Directory.CreateDirectory(codexDir);
                string codexFile = Path.Combine(codexDir, "rollout-2026-test.jsonl");
                File.WriteAllLines(codexFile, new string[]
                {
                    @"{""type"":""session_meta"",""payload"":{""id"":""cdx-1"",""cwd"":""C:\\Work\\GameEngine""}}",
                    @"{""type"":""turn_context"",""payload"":{""model"":""gpt-5.3-codex""}}",
                    @"{""type"":""response_item"",""payload"":{""type"":""message"",""role"":""developer"",""content"":[{""type"":""input_text"",""text"":""Hidden system prompt""}]}}",
                    @"{""type"":""response_item"",""payload"":{""type"":""message"",""role"":""user"",""content"":[{""type"":""input_text"",""text"":""<environment_context>win</environment_context>""}]}}",
                    @"{""type"":""response_item"",""payload"":{""type"":""message"",""role"":""user"",""content"":[{""type"":""input_text"",""text"":""Optimize voxel mesher allocation loop""}]}}",
                    @"{""type"":""response_item"",""payload"":{""type"":""message"",""role"":""assistant"",""content"":[{""type"":""output_text"",""text"":""Pooled vertex buffers; reduced GC spikes by 80%.""}]}}"
                }, Encoding.UTF8);

                var xSessions = DiscoverCodexSessions(codexDir, 5);
                if (xSessions.Count != 1 || xSessions[0].ProjectName != "GameEngine" ||
                    xSessions[0].RecentTurns.Count != 2 || xSessions[0].LastModel != "gpt-5.3-codex" ||
                    xSessions[0].RecentTurns[0].Text.IndexOf("Hidden system", StringComparison.Ordinal) >= 0)
                {
                    return "FAIL: Codex JSONL discovery/parsing failed";
                }

                // 3. Antigravity transcript.jsonl test (<USER_REQUEST> extraction + workspace inference)
                string agyBrainRoot = Path.Combine(tempRoot, "agy_brain");
                string agyConvLogDir = Path.Combine(agyBrainRoot, @"conv-abc\.system_generated\logs");
                string fakeProjectDir = Path.Combine(tempRoot, "MyRepo");
                Directory.CreateDirectory(agyConvLogDir);
                Directory.CreateDirectory(Path.Combine(fakeProjectDir, ".git"));
                string fakeSrcFile = Path.Combine(fakeProjectDir, "main.cs");
                File.WriteAllText(fakeSrcFile, "// test");

                string agyFile = Path.Combine(agyConvLogDir, "transcript.jsonl");
                string escapedSrc = fakeSrcFile.Replace("\\", "\\\\");
                File.WriteAllLines(agyFile, new string[]
                {
                    @"{""step_index"":0,""source"":""USER_EXPLICIT"",""type"":""USER_INPUT"",""content"":""<USER_REQUEST>\nBuild 1-click AI handoff modal\n</USER_REQUEST>\n<ADDITIONAL_METADATA>ignore</ADDITIONAL_METADATA>""}",
                    @"{""step_index"":1,""source"":""MODEL"",""type"":""PLANNER_RESPONSE"",""model"":""gemini-4-neon-xhigh"",""thinking"":""internal"",""tool_calls"":[{""name"":""read_file"",""args"":{""Path"":""\""" + escapedSrc + @"\""""}}]}",
                    @"{""step_index"":2,""source"":""MODEL"",""type"":""PLANNER_RESPONSE"",""model"":""gemini-4-neon-xhigh"",""content"":""Drafted HandoffService and verified token " + "ghp" + "_1234567890ABCDEFGHIJKLMN" + @"""}"
                }, Encoding.UTF8);

                var aSessions = DiscoverAntigravitySessions(agyBrainRoot, 5);
                if (aSessions.Count != 1 || aSessions[0].ProjectName != "MyRepo" ||
                    aSessions[0].RecentTurns.Count != 2 ||
                    aSessions[0].RecentTurns[0].Text != "Build 1-click AI handoff modal")
                {
                    return "FAIL: Antigravity transcript parsing / workspace inference failed";
                }

                // 4. Secret Redaction + Handoff Markdown generation
                var gitSnap = new HandoffGitSnapshot
                {
                    IsGitRepo = true,
                    RootPath = fakeProjectDir,
                    Branch = "feat/handoff",
                    TotalChangedCount = 1,
                    ChangedFiles = new List<string> { "M src/HandoffService.cs" },
                    RecentCommits = new List<string> { "abc1234 Release v1.1.0" }
                };
                var opts = new HandoffBuildOptions
                {
                    CustomNote = "Check Bearer supersecrettoken123456789 and " + "AIza" + "SyA123456789012345678901234567890"
                };
                var pkg = BuildHandoffPackage(cSessions[0], "Claude", "Antigravity", gitSnap, opts);
                if (pkg == null || string.IsNullOrEmpty(pkg.Markdown) ||
                    pkg.RedactedSecretCount < 3 ||
                    pkg.Markdown.IndexOf("sk-" + "ant-", StringComparison.Ordinal) >= 0 ||
                    pkg.Markdown.IndexOf("supersecrettoken", StringComparison.Ordinal) >= 0 ||
                    pkg.Markdown.IndexOf("AIza" + "SyA", StringComparison.Ordinal) >= 0 ||
                    pkg.Markdown.IndexOf("[REDACTED]", StringComparison.Ordinal) < 0 ||
                    pkg.Markdown.IndexOf("feat/handoff", StringComparison.Ordinal) < 0)
                {
                    return "FAIL: Secret redaction or Markdown handoff generation failed (redacted=" + (pkg != null ? pkg.RedactedSecretCount : -1) + ")";
                }

                var freshPkg = BuildHandoffPackage(cSessions[0], "Claude", "Claude", gitSnap, new HandoffBuildOptions { IsFreshChatReset = true });
                if (freshPkg == null || string.IsNullOrEmpty(freshPkg.Markdown) ||
                    freshPkg.Markdown.IndexOf("Fresh Chat", StringComparison.Ordinal) < 0 ||
                    freshPkg.Markdown.IndexOf("Cold-Reset Directive", StringComparison.Ordinal) < 0 ||
                    freshPkg.Markdown.IndexOf("sk-" + "ant-", StringComparison.Ordinal) >= 0)
                {
                    return "FAIL: Same-AI Fresh Chat Cold-Reset handoff generation failed";
                }

                return "PASS: HandoffService (Claude/Codex/Antigravity JSONL + Git root + Fresh Chat Cold Reset + " + pkg.RedactedSecretCount + " secrets redacted)";
            }
            catch (Exception ex)
            {
                return "FAIL: HandoffService exception -> " + ex.Message;
            }
            finally
            {
                try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
            }
        }
    }
}
