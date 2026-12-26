using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace AgentMute
{
    public class QuotaService
    {
        private static readonly HttpClient Http = CreateHttpClient();
        private static readonly Regex AnsiRegex = new Regex(@"\x1B\[[0-?]*[ -/]*[@-~]", RegexOptions.Compiled);

        private readonly object _cacheLock = new object();
        private readonly Dictionary<string, ProviderQuota> _cache = new Dictionary<string, ProviderQuota>(StringComparer.OrdinalIgnoreCase);
        private volatile bool _agyPreferPlainUsage;

        private static HttpClient CreateHttpClient()
        {
            var handler = new HttpClientHandler { AllowAutoRedirect = false };
            var client = new HttpClient(handler);
            client.Timeout = TimeSpan.FromSeconds(10);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("AIOverseer/" + UpdateService.CurrentAppVersion);
            return client;
        }

        private static string GetSystemBinary(string exeName)
        {
            return Path.Combine(Environment.SystemDirectory, exeName);
        }

        private static JavaScriptSerializer CreateSerializer()
        {
            return new JavaScriptSerializer
            {
                MaxJsonLength = 16 * 1024 * 1024,
                RecursionLimit = 256
            };
        }

        public QuotaService()
        {
            LoadDiskCache();
        }

        public ProviderQuota GetCached(string appId)
        {
            if (string.IsNullOrEmpty(appId)) return null;
            lock (_cacheLock)
            {
                ProviderQuota q;
                if (_cache.TryGetValue(appId, out q) && q != null)
                {
                    return q.DeepClone();
                }
            }
            return null;
        }

        public Task<Dictionary<string, ProviderQuota>> RefreshAllAsync(
            List<TrackedAppProfile> apps,
            bool liveFetchEnabled,
            bool forceRefresh)
        {
            return RefreshAllProgressiveAsync(apps, liveFetchEnabled, false, forceRefresh, null);
        }

        public Task<Dictionary<string, ProviderQuota>> RefreshAllProgressiveAsync(
            List<TrackedAppProfile> apps,
            bool liveFetchEnabled,
            bool forceRefresh,
            Action<string, ProviderQuota> onAppCompleted)
        {
            return RefreshAllProgressiveAsync(apps, liveFetchEnabled, false, forceRefresh, onAppCompleted);
        }

        public async Task<Dictionary<string, ProviderQuota>> RefreshAllProgressiveAsync(
            List<TrackedAppProfile> apps,
            bool liveFetchEnabled,
            bool allowCustomCommands,
            bool forceRefresh,
            Action<string, ProviderQuota> onAppCompleted)
        {
            var results = new Dictionary<string, ProviderQuota>(StringComparer.OrdinalIgnoreCase);
            if (apps == null) return results;

            var tasks = new List<Task>();
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var resLock = new object();

            foreach (var app in apps)
            {
                if (app == null || string.IsNullOrWhiteSpace(app.Id) ||
                    string.IsNullOrWhiteSpace(app.QuotaProvider) ||
                    string.Equals(app.QuotaProvider, "none", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!seenKeys.Add(app.Id)) continue;

                var capturedApp = app.DeepClone();
                tasks.Add(Task.Run(async delegate
                {
                    var quota = await FetchForAppAsync(capturedApp, liveFetchEnabled, allowCustomCommands, forceRefresh).ConfigureAwait(false);
                    if (quota != null)
                    {
                        quota.ProviderId = capturedApp.Id;
                        var clonedForCache = quota.DeepClone();
                        var clonedForReturn = quota.DeepClone();
                        lock (_cacheLock)
                        {
                            _cache[capturedApp.Id] = clonedForCache;
                        }
                        lock (resLock)
                        {
                            results[capturedApp.Id] = clonedForReturn;
                        }
                        if (onAppCompleted != null)
                        {
                            try { onAppCompleted(capturedApp.Id, quota.DeepClone()); } catch { }
                        }
                    }
                }));
            }

            if (tasks.Count > 0)
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
                SaveDiskCache();
            }

            return results;
        }

        private async Task<ProviderQuota> FetchForAppAsync(TrackedAppProfile app, bool liveFetchEnabled, bool allowCustomCommands, bool forceRefresh)
        {
            string p = (app.QuotaProvider ?? "").ToLowerInvariant();
            if (p == "antigravity")
            {
                return await FetchAntigravityAsync(app.Id, liveFetchEnabled, forceRefresh).ConfigureAwait(false);
            }
            if (p == "codex")
            {
                return await FetchCodexAsync(app.Id, liveFetchEnabled, forceRefresh).ConfigureAwait(false);
            }
            if (p == "claude")
            {
                return await FetchClaudeAsync(app.Id, liveFetchEnabled, forceRefresh).ConfigureAwait(false);
            }
            if (p == "custom" && !string.IsNullOrWhiteSpace(app.CustomQuotaCommand))
            {
                if (!allowCustomCommands)
                {
                    return new ProviderQuota
                    {
                        ProviderId = app.Id,
                        Status = QuotaStatus.NotConfigured,
                        SourceTag = L.OffWord,
                        Headline = L.T("Custom command disabled", "Custom-Befehl deaktiviert"),
                        Footnote = L.T("Enable custom commands in Settings", "In den Einstellungen aktivieren"),
                        LastUpdatedUtc = DateTime.UtcNow
                    };
                }
                return await FetchCustomCommandAsync(app.Id, app.CustomQuotaCommand, forceRefresh).ConfigureAwait(false);
            }
            return new ProviderQuota
            {
                ProviderId = app.Id,
                Status = QuotaStatus.NotConfigured,
                SourceTag = L.OffWord,
                Headline = L.T("No quota source", "Keine Quota-Quelle"),
                LastUpdatedUtc = DateTime.UtcNow
            };
        }

        // ====================================================================
        // 1. ANTIGRAVITY (`agy usage --json`)
        // ====================================================================

        public static string FindAgyCliPath()
        {
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string roamingApp = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            // Check trusted fixed installation paths BEFORE generic PATH to avoid PATH-planting risks
            string[] candidates = new string[]
            {
                Path.Combine(localApp, @"agy\bin\agy.exe"),
                Path.Combine(localApp, @"agy\bin\agy.cmd"),
                Path.Combine(localApp, @"agy\agy.exe"),
                Path.Combine(userProfile, @".agy\bin\agy.exe"),
                Path.Combine(userProfile, @".antigravity\bin\agy.exe"),
                Path.Combine(userProfile, @".local\bin\agy.exe"),
                Path.Combine(userProfile, @".gemini\antigravity\bin\agy.exe"),
                Path.Combine(userProfile, @".gemini\antigravity-cli\bin\agy.exe"),
                Path.Combine(localApp, @"Programs\Antigravity\bin\agy.exe"),
                Path.Combine(localApp, @"Programs\Antigravity\bin\agy.cmd"),
                Path.Combine(localApp, @"Programs\Antigravity\resources\app\bin\agy.cmd"),
                Path.Combine(localApp, @"Programs\Antigravity\resources\app\bin\agy.exe"),
                Path.Combine(localApp, @"Programs\Antigravity\agy.exe"),
                Path.Combine(localApp, @"Programs\Google\Antigravity\bin\agy.exe"),
                Path.Combine(localApp, @"Antigravity\bin\agy.exe"),
                Path.Combine(localApp, @"Antigravity\bin\agy.cmd"),
                Path.Combine(roamingApp, @"npm\agy.cmd"),
                FindInPath("agy.exe"),
                FindInPath("agy.cmd"),
                FindInPath("agy")
            };

            foreach (var c in candidates)
            {
                if (!string.IsNullOrEmpty(c) && File.Exists(c)) return c;
            }
            return null;
        }

        private async Task<ProviderQuota> FetchAntigravityAsync(string appId, bool liveFetchEnabled, bool forceRefresh)
        {
            var cached = GetCached(appId);
            if (!liveFetchEnabled)
            {
                if (cached != null && cached.Primary != null)
                {
                    var copy = cached.DeepClone();
                    copy.ProviderId = appId;
                    copy.Status = QuotaStatus.Cached;
                    copy.SourceTag = L.CacheTag;
                    return copy;
                }
                return new ProviderQuota
                {
                    ProviderId = appId,
                    Status = QuotaStatus.NotConfigured,
                    SourceTag = L.OffWord,
                    Headline = L.T("Live quota sync off", "Live-Quota deaktiviert"),
                    Footnote = L.T("Enable in Settings for agy CLI quota", "In den Einstellungen für agy CLI aktivieren"),
                    LastUpdatedUtc = DateTime.UtcNow
                };
            }
            if (!forceRefresh && cached != null && cached.Status == QuotaStatus.Live &&
                (DateTime.UtcNow - cached.LastUpdatedUtc).TotalMinutes < 3)
            {
                return cached;
            }

            string agyPath = FindAgyCliPath();
            if (string.IsNullOrEmpty(agyPath))
            {
                return new ProviderQuota
                {
                    ProviderId = appId,
                    Status = QuotaStatus.NotConfigured,
                    SourceTag = "CLI",
                    Headline = L.T("agy CLI not installed", "agy CLI nicht gefunden"),
                    Footnote = L.T("Install Antigravity CLI (agy) for live quota", "Antigravity CLI (agy) installieren für Live-Quota"),
                    LastUpdatedUtc = DateTime.UtcNow
                };
            }

            ProcessResult procRes = null;
            if (!_agyPreferPlainUsage)
            {
                // Run embedded (`--no-server`) + kernel ActiveProcessLimit=1 so agy NEVER spawns detached servers,
                // MCP child processes (Node/Roblox), or Windows Terminal popups on Windows 11!
                procRes = await RunProcessDetailedAsync(agyPath, "--no-server usage --json", 8000, true).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(procRes.StdOut))
                {
                    var parsed = ParseAntigravityUsageJson(procRes.StdOut);
                    if (parsed != null)
                    {
                        parsed.ProviderId = appId;
                        parsed.SourceDetail = "agy CLI (" + Path.GetFileName(agyPath) + ")";
                        return parsed;
                    }
                }
                if (!procRes.TimedOut && !string.IsNullOrEmpty(procRes.StdErr) &&
                    (procRes.StdErr.IndexOf("not defined", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     procRes.StdErr.IndexOf("unknown flag", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    procRes = await RunProcessDetailedAsync(agyPath, "usage --json", 8000, true).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(procRes.StdOut))
                    {
                        var parsedLegacy = ParseAntigravityUsageJson(procRes.StdOut);
                        if (parsedLegacy != null)
                        {
                            parsedLegacy.ProviderId = appId;
                            parsedLegacy.SourceDetail = "agy CLI (" + Path.GetFileName(agyPath) + ")";
                            return parsedLegacy;
                        }
                    }
                }
            }

            // Do not waste another 8s if first call already timed out
            ProcessResult textRes = null;
            if (procRes == null || !procRes.TimedOut)
            {
                textRes = await RunProcessDetailedAsync(agyPath, "--no-server usage", 6000, true).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(textRes.StdOut))
                {
                    var textParsed = ParseAntigravityUsageText(textRes.StdOut);
                    if (textParsed != null)
                    {
                        if (procRes != null) _agyPreferPlainUsage = true;
                        textParsed.ProviderId = appId;
                        return textParsed;
                    }
                }
            }

            string errHint = (procRes != null && procRes.TimedOut) || (textRes != null && textRes.TimedOut)
                ? "agy Timeout"
                : (procRes != null && !string.IsNullOrWhiteSpace(procRes.StdErr) ? FirstLine(procRes.StdErr, 64)
                    : (textRes != null && !string.IsNullOrWhiteSpace(textRes.StdErr) ? FirstLine(textRes.StdErr, 64) : L.T("Sign in via agy CLI", "Bitte in agy anmelden")));

            if (cached != null && cached.Primary != null)
            {
                var copy = cached.DeepClone();
                copy.ProviderId = appId;
                copy.Status = QuotaStatus.Cached;
                copy.SourceTag = L.CacheTag;
                copy.Footnote = errHint;
                return copy;
            }

            return new ProviderQuota
            {
                ProviderId = appId,
                Status = QuotaStatus.Error,
                SourceTag = "agy CLI",
                Headline = L.T("Quota unavailable", "Quota nicht abrufbar"),
                Footnote = errHint,
                LastUpdatedUtc = DateTime.UtcNow
            };
        }

        public static ProviderQuota ParseAntigravityUsageJson(string rawJson)
        {
            if (string.IsNullOrWhiteSpace(rawJson)) return null;
            try
            {
                var candidates = ExtractJsonObjects(rawJson);
                if (candidates.Count == 0) return null;

                var serializer = CreateSerializer();
                for (int c = candidates.Count - 1; c >= 0; c--)
                {
                    Dictionary<string, object> root;
                    try
                    {
                        root = serializer.DeserializeObject(candidates[c]) as Dictionary<string, object>;
                    }
                    catch
                    {
                        continue;
                    }
                    if (root == null) continue;

                    var parsed = ParseAntigravityRootDict(root);
                    if (parsed != null) return parsed;
                }
                return null;
            }
            catch
            {
                return null;
            }
        }

        private static ProviderQuota ParseAntigravityRootDict(Dictionary<string, object> root)
        {
            object groupsObj = null;
            var cmd = GetDict(root, "command");
            if (cmd != null)
            {
                var data = GetDict(cmd, "data");
                if (data != null) groupsObj = GetObj(data, "groups");
            }
            if (groupsObj == null)
            {
                var data = GetDict(root, "data");
                if (data != null) groupsObj = GetObj(data, "groups");
            }
            if (groupsObj == null)
            {
                groupsObj = GetObj(root, "groups");
            }

            var groupItems = EnumerateObjectOrArray(groupsObj);
            if (groupItems.Count == 0) return null;

            var windows = new List<QuotaWindow>();
            var windowKinds = new List<string>(); // "5h" or "7d" or ""
            var windowGroups = new List<string>();

            foreach (var gPair in groupItems)
            {
                var g = gPair.Value as Dictionary<string, object>;
                if (g == null) continue;

                string gName = StripAnsi(GetString(g, "name") ?? "");
                string gId = StripAnsi(GetString(g, "id") ?? gPair.Key ?? "");
                string gDesc = StripAnsi(GetString(g, "description") ?? "");
                string shortGroup = ShortenAntigravityGroup(!string.IsNullOrEmpty(gName) ? gName : gDesc, gId);

                var bucketItems = EnumerateObjectOrArray(GetObj(g, "buckets"));
                if (bucketItems.Count == 0) continue;

                int bIdx = 0;
                foreach (var bPair in bucketItems)
                {
                    var b = bPair.Value as Dictionary<string, object>;
                    if (b == null) continue;

                    double? remFrac = GetDouble(b, "remaining_fraction");
                    double? usedPctDirect = GetDouble(b, "used_percent");
                    if (!remFrac.HasValue && !usedPctDirect.HasValue) continue;

                    double remPct = remFrac.HasValue ? Clamp100(remFrac.Value * 100.0) : Clamp100(100.0 - usedPctDirect.Value);
                    double usedPct = Clamp100(100.0 - remPct);

                    string bWin = StripAnsi(GetString(b, "window") ?? "");
                    string bId = StripAnsi(GetString(b, "id") ?? bPair.Key ?? "");
                    string bName = StripAnsi(GetString(b, "name") ?? "");
                    DateTime? resetUtc = ParseFlexibleResetUtc(b, "reset_time", "resets_at", "reset_at");

                    string bucketTag = GuessBucketWindowLabel(bWin + " " + bId + " " + bName, bIdx, resetUtc);
                    string fullLabel = string.IsNullOrEmpty(bucketTag) ? shortGroup : (shortGroup + " " + bucketTag);

                    windows.Add(new QuotaWindow
                    {
                        Label = fullLabel,
                        UsedPercent = usedPct,
                        RemainingPercent = remPct,
                        ResetsAtUtc = resetUtc,
                        Detail = !string.IsNullOrEmpty(gName) ? gName : gDesc
                    });
                    windowKinds.Add(bucketTag);
                    windowGroups.Add(shortGroup);
                    bIdx++;
                }
            }

            if (windows.Count == 0) return null;

            // Always put 5h FIRST (top bar) and 7d SECOND (bottom bar) for the primary active group
            // so Claude, Antigravity, and Codex align cleanly on the taskbar!
            var activeIndices = new List<int>();
            for (int i = 0; i < windows.Count; i++)
            {
                if (!windows[i].ResetsAtUtc.HasValue || windows[i].ResetsAtUtc.Value.Year > 2000)
                {
                    activeIndices.Add(i);
                }
            }
            if (activeIndices.Count == 0)
            {
                for (int i = 0; i < windows.Count; i++) activeIndices.Add(i);
            }

            // Pick primary group (prefer Gemini if present, else first active group with usage < 100%, else first active)
            string primaryGroup = windowGroups[activeIndices[0]];
            foreach (int idx in activeIndices)
            {
                if (string.Equals(windowGroups[idx], "Gemini", StringComparison.OrdinalIgnoreCase))
                {
                    primaryGroup = windowGroups[idx];
                    break;
                }
            }

            int idx5h = -1;
            int idx7d = -1;
            foreach (int idx in activeIndices)
            {
                if (!string.Equals(windowGroups[idx], primaryGroup, StringComparison.OrdinalIgnoreCase)) continue;
                if (windowKinds[idx] == "5h" && idx5h < 0) idx5h = idx;
                else if (windowKinds[idx] == "7d" && idx7d < 0) idx7d = idx;
            }

            QuotaWindow primary = idx5h >= 0 ? windows[idx5h] : windows[activeIndices[0]];
            QuotaWindow secondary = (idx7d >= 0 && windows[idx7d] != primary) ? windows[idx7d] : null;

            // Surface a critically low (< 40% remaining) other pool as secondary if weekly is healthy
            QuotaWindow criticalOther = null;
            foreach (int idx in activeIndices)
            {
                var w = windows[idx];
                if (w == primary) continue;
                if (w.RemainingPercent < 40.0 && (criticalOther == null || w.RemainingPercent < criticalOther.RemainingPercent))
                {
                    criticalOther = w;
                }
            }
            if (criticalOther != null && (secondary == null || criticalOther.RemainingPercent < secondary.RemainingPercent))
            {
                secondary = criticalOther;
            }
            if (secondary == null)
            {
                foreach (int idx in activeIndices)
                {
                    if (windows[idx] != primary) { secondary = windows[idx]; break; }
                }
            }

            // Reorder AllWindows cleanly: primary (5h), secondary (7d), then remaining pools (5h before 7d)
            var sortedWindows = new List<QuotaWindow>();
            sortedWindows.Add(primary);
            if (secondary != null) sortedWindows.Add(secondary);
            foreach (var w in windows)
            {
                if (!sortedWindows.Contains(w)) sortedWindows.Add(w);
            }

            return new ProviderQuota
            {
                ProviderId = "antigravity",
                Status = QuotaStatus.Live,
                SourceTag = "agy CLI",
                AllWindows = sortedWindows,
                Primary = primary,
                Secondary = secondary,
                Headline = string.Format("{0:0}% frei", primary.RemainingPercent),
                LastUpdatedUtc = DateTime.UtcNow
            };
        }

        public static ProviderQuota ParseAntigravityUsageText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string cleaned = StripAnsi(text);
            var windows = new List<QuotaWindow>();
            var lines = cleaned.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var pctRegex = new Regex(@"(?<![\d\-])(-?\d{1,3}(?:[.,]\d+)?)\s*%");

            foreach (var rawLine in lines)
            {
                string line = rawLine.Trim();
                if (line.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    line.IndexOf("failed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    line.IndexOf("download", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    line.IndexOf("updating", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    line.IndexOf("complete", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue;
                }

                var matches = pctRegex.Matches(line);
                if (matches.Count == 0) continue;

                // Prefer an explicit remaining/left/frei/available match if multiple % exist on the same line
                Match chosen = null;
                bool chosenIsRemaining = false;
                double chosenVal = 0;

                foreach (Match m in matches)
                {
                    string numRaw = m.Groups[1].Value.Replace(',', '.');
                    double val;
                    if (!double.TryParse(numRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out val)) continue;
                    if (val < 0 || val > 100.0) continue;

                    // Inspect strictly the local token window around THIS percentage (stop at delimiters so next % doesn't bleed in)
                    int afterStart = m.Index + m.Length;
                    int afterLimit = Math.Min(line.Length, afterStart + 20);
                    int sepIdx = line.IndexOfAny(new char[] { '(', '|', ';', '%' }, afterStart);
                    if (sepIdx >= afterStart && sepIdx < afterLimit) afterLimit = sepIdx;
                    string afterCtx = line.Substring(afterStart, afterLimit - afterStart);

                    int beforeLimit = Math.Max(0, m.Index - 14);
                    int prevSep = line.LastIndexOfAny(new char[] { ')', '|', ';', '%' }, Math.Max(0, m.Index - 1));
                    if (prevSep >= beforeLimit && prevSep < m.Index) beforeLimit = prevSep + 1;
                    string beforeCtx = line.Substring(beforeLimit, m.Index - beforeLimit);

                    bool afterRem = HasRemainingKeyword(afterCtx);
                    bool afterUsed = HasUsedKeyword(afterCtx);
                    bool beforeRem = HasRemainingKeyword(beforeCtx);
                    bool beforeUsed = HasUsedKeyword(beforeCtx);

                    bool isRem = afterRem || (!afterUsed && beforeRem);
                    bool isUsed = afterUsed || (!afterRem && beforeUsed);

                    if (chosen == null || (isRem && !chosenIsRemaining))
                    {
                        chosen = m;
                        chosenVal = val;
                        chosenIsRemaining = isRem && !afterUsed;
                        if (!isRem && !isUsed) chosenIsRemaining = false;
                    }
                }

                if (chosen == null) continue;

                double used = chosenIsRemaining ? Clamp100(100.0 - chosenVal) : Clamp100(chosenVal);
                double rem = Clamp100(100.0 - used);

                string label = line.Substring(0, matches[0].Index).Trim(' ', ':', '-', '|', '\t', '(');
                if (label.Length > 18) label = label.Substring(0, 18).Trim();
                if (string.IsNullOrEmpty(label)) label = "Pool " + (windows.Count + 1);

                windows.Add(new QuotaWindow
                {
                    Label = label,
                    UsedPercent = used,
                    RemainingPercent = rem
                });
                if (windows.Count >= 4) break;
            }

            if (windows.Count == 0) return null;
            return new ProviderQuota
            {
                ProviderId = "antigravity",
                Status = QuotaStatus.Live,
                SourceTag = "agy CLI",
                AllWindows = windows,
                Primary = windows[0],
                Secondary = windows.Count > 1 ? windows[1] : null,
                Headline = string.Format("{0:0}% frei", windows[0].RemainingPercent),
                LastUpdatedUtc = DateTime.UtcNow
            };
        }

        private static bool HasRemainingKeyword(string ctx)
        {
            if (string.IsNullOrEmpty(ctx)) return false;
            return ctx.IndexOf("remain", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   ctx.IndexOf("left", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   ctx.IndexOf("frei", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   ctx.IndexOf("avail", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   ctx.IndexOf("verfüg", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool HasUsedKeyword(string ctx)
        {
            if (string.IsNullOrEmpty(ctx)) return false;
            return ctx.IndexOf("used", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   ctx.IndexOf("genutzt", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   ctx.IndexOf("utiliz", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ====================================================================
        // 2. CODEX (Local ~/.codex/sessions JSONL + Optional Live wham/usage)
        // ====================================================================

        public static string GetCodexSessionsDir()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".codex\sessions");
        }

        public static string GetCodexAuthPath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".codex\auth.json");
        }

        private async Task<ProviderQuota> FetchCodexAsync(string appId, bool liveFetchEnabled, bool forceRefresh)
        {
            var cached = GetCached(appId);
            DateTime? preservedBackoff = (cached != null && cached.NextRetryUtc.HasValue && DateTime.UtcNow < cached.NextRetryUtc.Value)
                ? cached.NextRetryUtc
                : null;

            ProviderQuota liveResult = null;
            bool canTryLive = liveFetchEnabled && File.Exists(GetCodexAuthPath());
            if (canTryLive)
            {
                bool inCooldown = !forceRefresh && cached != null && cached.Status == QuotaStatus.Live &&
                                  (DateTime.UtcNow - cached.LastUpdatedUtc).TotalMinutes < 4;
                if (inCooldown)
                {
                    var fresherLocal = ReadCodexLocalSessionQuota(appId);
                    if (fresherLocal != null && fresherLocal.LastUpdatedUtc > cached.LastUpdatedUtc.AddSeconds(5))
                    {
                        return fresherLocal;
                    }
                    return cached;
                }

                if (!preservedBackoff.HasValue)
                {
                    liveResult = await TryFetchCodexWhamUsageAsync(appId).ConfigureAwait(false);
                    if (liveResult != null && liveResult.Status == QuotaStatus.Live)
                    {
                        return liveResult;
                    }
                    if (liveResult != null && liveResult.NextRetryUtc.HasValue)
                    {
                        preservedBackoff = liveResult.NextRetryUtc;
                    }
                }
            }

            // Local session rollout JSONL (zero network, instant, accurate rate_limits!)
            var localResult = ReadCodexLocalSessionQuota(appId);
            if (localResult != null)
            {
                // Preserve any active 429/401 backoff so next poll never hammers the API!
                if (preservedBackoff.HasValue)
                {
                    localResult.NextRetryUtc = preservedBackoff;
                }
                return localResult;
            }

            if (liveResult != null) return liveResult;

            if (cached != null && cached.Primary != null)
            {
                var copy = cached.DeepClone();
                copy.ProviderId = appId;
                copy.Status = QuotaStatus.Cached;
                copy.SourceTag = "Cache";
                if (preservedBackoff.HasValue) copy.NextRetryUtc = preservedBackoff;
                return copy;
            }

            return new ProviderQuota
            {
                ProviderId = appId,
                Status = QuotaStatus.NotConfigured,
                SourceTag = L.LocalTag,
                Headline = L.T("No Codex data yet", "Keine Codex-Daten"),
                Footnote = L.T("~/.codex/sessions or auth.json not found", "~/.codex/sessions oder auth.json nicht gefunden"),
                NextRetryUtc = preservedBackoff,
                LastUpdatedUtc = DateTime.UtcNow
            };
        }

        private async Task<ProviderQuota> TryFetchCodexWhamUsageAsync(string appId)
        {
            try
            {
                string authPath = GetCodexAuthPath();
                if (!File.Exists(authPath)) return null;

                string authJson = ConfigManager.ReadAllTextShared(authPath);
                var serializer = CreateSerializer();
                var root = serializer.DeserializeObject(authJson) as Dictionary<string, object>;
                if (root == null) return null;

                string accessToken = null;
                string accountId = null;

                var tokens = GetDict(root, "tokens");
                if (tokens != null)
                {
                    accessToken = GetString(tokens, "access_token");
                    accountId = GetString(tokens, "account_id");
                }
                if (string.IsNullOrEmpty(accessToken))
                {
                    accessToken = GetString(root, "access_token");
                }
                if (string.IsNullOrEmpty(accessToken)) return null;

                using (var req = new HttpRequestMessage(HttpMethod.Get, "https://chatgpt.com/backend-api/wham/usage"))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                    req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                    if (!string.IsNullOrEmpty(accountId))
                    {
                        req.Headers.TryAddWithoutValidation("ChatGPT-Account-Id", accountId);
                    }

                    using (var resp = await Http.SendAsync(req).ConfigureAwait(false))
                    {
                        int code = (int)resp.StatusCode;
                        if (code == 429)
                        {
                            int waitSec = ParseRetryAfterSeconds(resp.Headers.RetryAfter, 600, 86400);
                            return new ProviderQuota
                            {
                                ProviderId = appId,
                                Status = QuotaStatus.RateLimited,
                                SourceTag = "429",
                                Headline = L.T("Rate limit reached", "Rate-Limit erreicht"),
                                Footnote = L.F("Next live check in {0}m", "Nächster Live-Abruf in {0} Min", Math.Max(1, waitSec / 60)),
                                NextRetryUtc = DateTime.UtcNow.AddSeconds(waitSec),
                                LastUpdatedUtc = DateTime.UtcNow
                            };
                        }
                        if (code == 401 || code == 403)
                        {
                            return new ProviderQuota
                            {
                                ProviderId = appId,
                                Status = QuotaStatus.Error,
                                SourceTag = "Auth",
                                Headline = L.T("Codex session expired", "Codex-Login abgelaufen"),
                                Footnote = L.T("Sign in again in Codex CLI/App", "Bitte in Codex CLI/App neu anmelden"),
                                NextRetryUtc = DateTime.UtcNow.AddMinutes(15),
                                LastUpdatedUtc = DateTime.UtcNow
                            };
                        }
                        if (!resp.IsSuccessStatusCode) return null;

                        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var parsed = ParseCodexWhamUsageJson(body);
                        if (parsed != null)
                        {
                            parsed.ProviderId = appId;
                            parsed.SourceDetail = "~/.codex/auth.json";
                        }
                        return parsed;
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        public static ProviderQuota ParseCodexWhamUsageJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var serializer = CreateSerializer();
                var root = serializer.DeserializeObject(json) as Dictionary<string, object>;
                if (root == null) return null;

                string plan = GetString(root, "plan_type") ?? "";
                var rl = GetDict(root, "rate_limit");
                if (rl == null) return null;

                var primaryDict = GetDict(rl, "primary_window");
                var secondaryDict = GetDict(rl, "secondary_window");

                var windows = new List<QuotaWindow>();
                QuotaWindow pWin = BuildCodexWindow(primaryDict, "5h", DateTime.UtcNow);
                QuotaWindow sWin = BuildCodexWindow(secondaryDict, "7d", DateTime.UtcNow);
                if (pWin != null) windows.Add(pWin);
                if (sWin != null) windows.Add(sWin);

                if (windows.Count == 0) return null;

                return new ProviderQuota
                {
                    ProviderId = "codex",
                    Status = QuotaStatus.Live,
                    SourceTag = string.IsNullOrEmpty(plan) ? "Live" : ("Live · " + Capitalize(plan)),
                    PlanName = plan,
                    Primary = pWin ?? sWin,
                    Secondary = (pWin != null) ? sWin : null,
                    AllWindows = windows,
                    Headline = string.Format("{0:0}% frei", (pWin ?? sWin).RemainingPercent),
                    LastUpdatedUtc = DateTime.UtcNow
                };
            }
            catch
            {
                return null;
            }
        }

        private static ProviderQuota ReadCodexLocalSessionQuota(string appId)
        {
            try
            {
                string dir = GetCodexSessionsDir();
                if (!Directory.Exists(dir)) return null;

                var files = EnumerateFilesSafe(dir, "*.jsonl")
                    .Select(delegate(string f) { return new FileInfo(f); })
                    .OrderByDescending(delegate(FileInfo fi) { return fi.LastWriteTimeUtc; })
                    .Take(8)
                    .ToList();

                foreach (var fi in files)
                {
                    var lines = ReadTailLines(fi.FullName, 262144);
                    for (int i = lines.Count - 1; i >= 0; i--)
                    {
                        string line = lines[i];
                        if (line.IndexOf("rate_limits", StringComparison.Ordinal) < 0) continue;
                        var parsed = ParseCodexSessionLine(line, fi.LastWriteTimeUtc);
                        if (parsed != null)
                        {
                            parsed.ProviderId = appId;
                            parsed.SourceDetail = "~/.codex/sessions";
                            return parsed;
                        }
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        public static ProviderQuota ParseCodexSessionLine(string jsonLine, DateTime fileWriteUtc)
        {
            if (string.IsNullOrWhiteSpace(jsonLine)) return null;
            try
            {
                var serializer = CreateSerializer();
                var root = serializer.DeserializeObject(jsonLine) as Dictionary<string, object>;
                if (root == null) return null;

                var payload = GetDict(root, "payload") ?? root;
                var rl = GetDict(payload, "rate_limits");
                if (rl == null) return null;

                DateTime anchorUtc = ParseIsoDate(GetString(root, "timestamp")) ?? fileWriteUtc;
                string plan = GetString(rl, "plan_type") ?? "";
                var primaryDict = GetDict(rl, "primary");
                var secondaryDict = GetDict(rl, "secondary");

                var pWin = BuildCodexWindow(primaryDict, "5h", anchorUtc);
                var sWin = BuildCodexWindow(secondaryDict, "7d", anchorUtc);
                if (pWin == null && sWin == null) return null;

                var windows = new List<QuotaWindow>();
                if (pWin != null) windows.Add(pWin);
                if (sWin != null) windows.Add(sWin);

                return new ProviderQuota
                {
                    ProviderId = "codex",
                    Status = QuotaStatus.Local,
                    SourceTag = string.IsNullOrEmpty(plan) ? L.LocalTag : (L.LocalTag + " · " + Capitalize(plan)),
                    PlanName = plan,
                    Primary = pWin ?? sWin,
                    Secondary = (pWin != null) ? sWin : null,
                    AllWindows = windows,
                    Headline = string.Format("{0:0}% frei", (pWin ?? sWin).RemainingPercent),
                    Footnote = L.T("Updated: ", "Stand: ") + FormatAge(anchorUtc),
                    LastUpdatedUtc = anchorUtc
                };
            }
            catch
            {
                return null;
            }
        }

        private static QuotaWindow BuildCodexWindow(Dictionary<string, object> dict, string defaultLabel, DateTime anchorUtc)
        {
            if (dict == null) return null;
            double? used = GetDouble(dict, "used_percent");
            if (!used.HasValue) return null;

            string label = defaultLabel;
            double? winMins = GetDouble(dict, "window_minutes");
            double? winSecs = GetDouble(dict, "limit_window_seconds");
            double totalMins = (winMins.HasValue && winMins.Value > 0)
                ? winMins.Value
                : ((winSecs.HasValue && winSecs.Value > 0) ? winSecs.Value / 60.0 : 0);

            if (totalMins > 0)
            {
                int roundedMins = (int)Math.Round(totalMins);
                if (roundedMins >= 60 * 24)
                {
                    label = string.Format("{0}d", Math.Max(1, (int)Math.Round(roundedMins / (60.0 * 24.0))));
                }
                else if (roundedMins >= 60)
                {
                    label = string.Format("{0}h", Math.Max(1, (int)Math.Round(roundedMins / 60.0)));
                }
                else
                {
                    label = string.Format("{0}m", Math.Max(1, roundedMins));
                }
            }

            DateTime? resetUtc = ParseFlexibleResetUtc(dict, "resets_at", "reset_at", "reset_time");
            if (!resetUtc.HasValue)
            {
                double? resetAfterSec = GetDouble(dict, "reset_after_seconds");
                if (resetAfterSec.HasValue && resetAfterSec.Value >= 0 && resetAfterSec.Value <= 315360000.0) // <= 10 years
                {
                    resetUtc = anchorUtc.AddSeconds(resetAfterSec.Value);
                }
            }

            double finalUsed = Clamp100(used.Value);
            if (resetUtc.HasValue && resetUtc.Value <= DateTime.UtcNow)
            {
                finalUsed = 0;
            }

            return new QuotaWindow
            {
                Label = label,
                UsedPercent = finalUsed,
                RemainingPercent = Clamp100(100.0 - finalUsed),
                ResetsAtUtc = resetUtc
            };
        }

        // ====================================================================
        // 3. CLAUDE (Statusline bridge / OAuth usage with 429 guard / Local logs)
        // ====================================================================

        public static string GetClaudeConfigDir()
        {
            string envDir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            if (!string.IsNullOrWhiteSpace(envDir) && Directory.Exists(envDir.Trim()))
            {
                return envDir.Trim();
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        }

        public static string GetClaudeCredentialsPath()
        {
            string cfgDir = GetClaudeConfigDir();
            string p1 = Path.Combine(cfgDir, ".credentials.json");
            if (File.Exists(p1)) return p1;
            string p2 = Path.Combine(cfgDir, "credentials.json");
            if (File.Exists(p2)) return p2;
            return p1;
        }

        public static string GetClaudeProjectsDir()
        {
            return Path.Combine(GetClaudeConfigDir(), "projects");
        }

        public static string GetClaudeStatuslineBridgePath()
        {
            return Path.Combine(ConfigManager.AppDataDirectory, "claude-statusline-quota.json");
        }

        public static string FindClaudeDesktopPlanUsagePath()
        {
            string bestPath = null;
            DateTime bestWrite = DateTime.MinValue;

            try
            {
                string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string cdRoot = Path.Combine(localApp, "Claude-Data");
                if (Directory.Exists(cdRoot))
                {
                    foreach (var pkgDir in Directory.GetDirectories(cdRoot))
                    {
                        try
                        {
                            string cand = Path.Combine(pkgDir, "plan-usage-history.json");
                            if (File.Exists(cand))
                            {
                                DateTime wt = File.GetLastWriteTimeUtc(cand);
                                if (bestPath == null || wt > bestWrite)
                                {
                                    bestPath = cand;
                                    bestWrite = wt;
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }

            try
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string roamingCand = Path.Combine(appData, @"Claude\plan-usage-history.json");
                if (File.Exists(roamingCand))
                {
                    DateTime wt = File.GetLastWriteTimeUtc(roamingCand);
                    if (bestPath == null || wt > bestWrite)
                    {
                        bestPath = roamingCand;
                        bestWrite = wt;
                    }
                }
            }
            catch { }

            return bestPath;
        }

        public static ProviderQuota ParseClaudeDesktopPlanUsageJson(string json, out DateTime sampleUtc)
        {
            sampleUtc = DateTime.MinValue;
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var serializer = CreateSerializer();
                var root = serializer.DeserializeObject(json) as Dictionary<string, object>;
                if (root == null) return null;

                var samplesObj = GetObj(root, "samples") as IEnumerable;
                if (samplesObj == null || samplesObj is string) return null;

                var sampleList = new List<Dictionary<string, object>>();
                foreach (var item in samplesObj)
                {
                    var d = item as Dictionary<string, object>;
                    if (d != null) sampleList.Add(d);
                }
                if (sampleList.Count == 0) return null;

                for (int i = sampleList.Count - 1; i >= 0; i--)
                {
                    var s = sampleList[i];
                    var u = GetDict(s, "u");
                    if (u == null || u.Count == 0) continue;

                    double? fh = GetDouble(u, "fh") ?? GetDouble(u, "five_hour") ?? GetDouble(u, "fiveHour");
                    double? sd = GetDouble(u, "sd") ?? GetDouble(u, "seven_day") ?? GetDouble(u, "sevenDay");
                    if (!fh.HasValue && !sd.HasValue) continue;

                    double? tVal = GetDouble(s, "t") ?? GetDouble(s, "timestamp");
                    DateTime? tsUtc = (tVal.HasValue && tVal.Value > 1000000000) ? UnixTimeToUtc(tVal.Value) : ParseIsoDate(GetString(s, "t"));
                    if (!tsUtc.HasValue) continue;

                    sampleUtc = tsUtc.Value;

                    QuotaWindow five = null;
                    QuotaWindow seven = null;
                    var windows = new List<QuotaWindow>();
                    if (fh.HasValue)
                    {
                        double used5 = Clamp100(fh.Value);
                        five = new QuotaWindow
                        {
                            Label = "5h",
                            UsedPercent = used5,
                            RemainingPercent = Clamp100(100.0 - used5)
                        };
                        windows.Add(five);
                    }
                    if (sd.HasValue)
                    {
                        double used7 = Clamp100(sd.Value);
                        seven = new QuotaWindow
                        {
                            Label = "7d",
                            UsedPercent = used7,
                            RemainingPercent = Clamp100(100.0 - used7)
                        };
                        windows.Add(seven);
                    }
                    if (windows.Count == 0) continue;

                    var primary = five ?? seven;
                    var secondary = (five != null) ? seven : null;
                    return new ProviderQuota
                    {
                        ProviderId = "claude",
                        Status = QuotaStatus.Live,
                        SourceTag = "Desktop",
                        Primary = primary,
                        Secondary = secondary,
                        AllWindows = windows,
                        Headline = string.Format("{0:0}% frei", primary.RemainingPercent),
                        SourceDetail = "Claude Desktop (plan-usage-history.json)",
                        LastUpdatedUtc = sampleUtc
                    };
                }
                return null;
            }
            catch
            {
                return null;
            }
        }

        private static DateTime GetLatestClaudeLocalActivityUtc()
        {
            DateTime latest = DateTime.MinValue;
            try
            {
                string dir = GetClaudeProjectsDir();
                if (!Directory.Exists(dir)) return latest;
                foreach (var sub in Directory.GetDirectories(dir))
                {
                    try
                    {
                        foreach (var f in Directory.GetFiles(sub, "*.jsonl"))
                        {
                            try
                            {
                                DateTime wt = File.GetLastWriteTimeUtc(f);
                                if (wt > latest) latest = wt;
                            }
                            catch { }
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return latest;
        }

        private static ProviderQuota TryReadClaudeDesktopPlanUsage(string appId, int maxAgeMinutes, out DateTime sampleUtc, out bool hasPausedHistory)
        {
            sampleUtc = DateTime.MinValue;
            hasPausedHistory = false;
            try
            {
                string path = FindClaudeDesktopPlanUsagePath();
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;

                string json = ConfigManager.ReadAllTextShared(path);
                var parsed = ParseClaudeDesktopPlanUsageJson(json, out sampleUtc);
                if (parsed == null || sampleUtc == DateTime.MinValue) return null;

                double ageMinutes = (DateTime.UtcNow - sampleUtc).TotalMinutes;
                if (ageMinutes < 0) ageMinutes = 0;

                if (ageMinutes > maxAgeMinutes)
                {
                    hasPausedHistory = true;
                    return null;
                }

                // Claude Desktop polls plan-usage-history.json every 5-15m while active, but pauses after 24h without opening its tray.
                // Detect pause honestly so we NEVER present an hour-old 100% snapshot as live!
                DateTime latestLocalActUtc = GetLatestClaudeLocalActivityUtc();
                bool newerLocalActivity = latestLocalActUtc > sampleUtc.AddMinutes(5);
                bool isPaused = (ageMinutes > 25.0) || (ageMinutes > 10.0 && newerLocalActivity);

                parsed.ProviderId = appId;
                parsed.Status = isPaused ? QuotaStatus.Cached : QuotaStatus.Live;
                parsed.SourceTag = isPaused ? L.T("Paused", "Pausiert") : "Desktop";
                parsed.Footnote = isPaused
                    ? L.F("Paused ({0}) · click Claude tray or Sign in", "Pausiert ({0}) · Claude-Tray öffnen oder Anmelden", FormatAge(sampleUtc))
                    : null;
                parsed.LastUpdatedUtc = sampleUtc;
                return parsed;
            }
            catch
            {
                return null;
            }
        }

        public static string FindClaudeCliPath()
        {
            string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string[] candidates = new string[]
            {
                Path.Combine(user, @".local\bin\claude.exe"),
                Path.Combine(localApp, @"Programs\claude\claude.exe"),
                Path.Combine(localApp, @"Programs\ClaudeCode\claude.exe"),
                Path.Combine(appData, @"npm\claude.cmd"),
                FindInPath("claude.exe"),
                FindInPath("claude.cmd")
            };
            foreach (var c in candidates)
            {
                try { if (!string.IsNullOrEmpty(c) && File.Exists(c)) return c; } catch { }
            }
            // Also check Claude Desktop's bundled claude.exe under %LOCALAPPDATA%\Claude-Data\*\claude-code\
            try
            {
                string cdRoot = Path.Combine(localApp, "Claude-Data");
                if (Directory.Exists(cdRoot))
                {
                    foreach (var pkgDir in Directory.GetDirectories(cdRoot))
                    {
                        string ccDir = Path.Combine(pkgDir, "claude-code");
                        if (!Directory.Exists(ccDir)) continue;
                        var exes = EnumerateFilesSafe(ccDir, "claude.exe");
                        if (exes.Count > 0)
                        {
                            return exes.OrderByDescending(delegate(string p) { return File.GetLastWriteTimeUtc(p); }).First();
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        public static bool LaunchClaudeAuthLogin()
        {
            string cli = FindClaudeCliPath();
            if (string.IsNullOrEmpty(cli)) return false;
            try
            {
                Process.Start(new ProcessStartInfo(cli, "auth login --claudeai")
                {
                    UseShellExecute = true
                });
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static string FindCodexCliPath()
        {
            string found = FindInPath("codex.exe") ?? FindInPath("codex.cmd");
            if (!string.IsNullOrEmpty(found)) return found;

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string[] candidates = new string[]
            {
                Path.Combine(appData, @"npm\codex.cmd"),
                Path.Combine(localApp, @"Programs\Codex\codex.exe")
            };
            foreach (var c in candidates)
            {
                try { if (File.Exists(c)) return c; } catch { }
            }
            return null;
        }

        public static bool IngestClaudeStatuslineFromStdIn()
        {
            try
            {
                string raw;
                using (var inStream = Console.OpenStandardInput())
                using (var sr = new StreamReader(inStream, Encoding.UTF8, true, 4096))
                {
                    var buf = new char[524288];
                    int total = 0;
                    while (total < buf.Length)
                    {
                        int n = sr.Read(buf, total, buf.Length - total);
                        if (n <= 0) break;
                        total += n;
                    }
                    if (total <= 0) return false;
                    raw = new string(buf, 0, total);
                }
                if (string.IsNullOrWhiteSpace(raw)) return false;
                var parsed = ParseClaudeOAuthUsageJson(raw, "Statusline", true);
                if (parsed == null) return false;

                // Merge cleanly with any existing non-expired window so single-window statusLine payloads never erase 5h or 7d
                DateTime prevBridgeWriteUtc;
                var prevBridge = TryReadClaudeStatuslineBridge("claude", out prevBridgeWriteUtc);
                QuotaWindow fiveWin = null;
                QuotaWindow sevenWin = null;
                if (parsed.AllWindows != null)
                {
                    foreach (var w in parsed.AllWindows)
                    {
                        if (w == null) continue;
                        if (string.Equals(w.Label, "5h", StringComparison.OrdinalIgnoreCase)) fiveWin = w;
                        else if (string.Equals(w.Label, "7d", StringComparison.OrdinalIgnoreCase)) sevenWin = w;
                    }
                }
                if (prevBridge != null && prevBridge.AllWindows != null)
                {
                    foreach (var pw in prevBridge.AllWindows)
                    {
                        if (pw == null) continue;
                        if (fiveWin == null && string.Equals(pw.Label, "5h", StringComparison.OrdinalIgnoreCase))
                        {
                            fiveWin = RollWindowIfExpired(pw);
                        }
                        else if (sevenWin == null && string.Equals(pw.Label, "7d", StringComparison.OrdinalIgnoreCase))
                        {
                            sevenWin = RollWindowIfExpired(pw);
                        }
                    }
                }

                // Persist ONLY sanitized rate-limit metrics (never raw workspace paths/session IDs)
                var rateLimits = new Dictionary<string, object>();
                QuotaWindow primaryOut = fiveWin ?? parsed.Primary;
                QuotaWindow secondaryOut = sevenWin ?? parsed.Secondary;
                if (primaryOut != null)
                {
                    rateLimits["five_hour"] = new Dictionary<string, object>
                    {
                        { "used_percentage", primaryOut.UsedPercent },
                        { "resets_at", primaryOut.ResetsAtUtc.HasValue ? primaryOut.ResetsAtUtc.Value.ToString("o", CultureInfo.InvariantCulture) : "" }
                    };
                }
                if (secondaryOut != null)
                {
                    rateLimits["seven_day"] = new Dictionary<string, object>
                    {
                        { "used_percentage", secondaryOut.UsedPercent },
                        { "resets_at", secondaryOut.ResetsAtUtc.HasValue ? secondaryOut.ResetsAtUtc.Value.ToString("o", CultureInfo.InvariantCulture) : "" }
                    };
                }
                var sanitized = new Dictionary<string, object> { { "rate_limits", rateLimits } };
                ConfigManager.WriteFileAtomic(GetClaudeStatuslineBridgePath(), CreateSerializer().Serialize(sanitized));

                string summary = primaryOut != null
                    ? string.Format("Claude {0}: {1:0}% frei", primaryOut.Label, primaryOut.RemainingPercent)
                    : "Claude";
                if (secondaryOut != null)
                {
                    summary += string.Format(" | {0}: {1:0}%", secondaryOut.Label, secondaryOut.RemainingPercent);
                }
                Console.WriteLine(summary);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool HasUsableClaudeCredentials(string rawCreds)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(rawCreds)) return false;
                var root = CreateSerializer().DeserializeObject(rawCreds) as Dictionary<string, object>;
                if (root == null) return false;
                var oauth = GetDict(root, "claudeAiOauth") ?? GetDict(root, "oauth") ?? root;

                string access = GetString(oauth, "accessToken") ?? GetString(oauth, "access_token");
                string refresh = GetString(oauth, "refreshToken") ?? GetString(oauth, "refresh_token");
                double? exp = GetDouble(oauth, "expiresAt") ?? GetDouble(oauth, "expires_at");
                double? refExp = GetDouble(oauth, "refreshTokenExpiresAt") ?? GetDouble(oauth, "refresh_token_expires_at");

                bool hasUsableRefresh = !string.IsNullOrWhiteSpace(refresh);
                if (hasUsableRefresh && refExp.HasValue && refExp.Value > 1000000000)
                {
                    var refExpUtc = UnixTimeToUtc(refExp.Value);
                    if (refExpUtc.HasValue && refExpUtc.Value <= DateTime.UtcNow)
                    {
                        hasUsableRefresh = false;
                    }
                }

                if (!string.IsNullOrWhiteSpace(access))
                {
                    if (!exp.HasValue || exp.Value <= 1000000000) return true;
                    var expUtc = UnixTimeToUtc(exp.Value);
                    if (expUtc.HasValue && expUtc.Value > DateTime.UtcNow) return true;
                    return hasUsableRefresh;
                }

                return hasUsableRefresh;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryLoadClaudeCredentialsRaw(out string rawJson, out string sourceLabel)
        {
            rawJson = null;
            sourceLabel = null;

            // 0. Optional CLAUDE_CODE_OAUTH_TOKEN env override (e.g. from `claude setup-token`)
            string envTok = Environment.GetEnvironmentVariable("CLAUDE_CODE_OAUTH_TOKEN");
            if (!string.IsNullOrWhiteSpace(envTok))
            {
                string t = envTok.Trim();
                string envCandidate = t.StartsWith("{")
                    ? t
                    : ("{\"accessToken\":\"" + t.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"}");
                if (HasUsableClaudeCredentials(envCandidate))
                {
                    rawJson = envCandidate;
                    sourceLabel = "env:CLAUDE_CODE_OAUTH_TOKEN";
                    return true;
                }
            }

            // 1. Check .credentials.json in CLAUDE_CONFIG_DIR or ~/.claude (skip empty/logged-out placeholders!)
            string credPath = GetClaudeCredentialsPath();
            if (File.Exists(credPath))
            {
                try
                {
                    string fileCandidate = ConfigManager.ReadAllTextShared(credPath);
                    if (HasUsableClaudeCredentials(fileCandidate))
                    {
                        rawJson = fileCandidate;
                        sourceLabel = credPath;
                        return true;
                    }
                }
                catch
                {
                }
            }

            // 2. Check WSL distros (`\\wsl.localhost\<distro>\home\*\.claude\.credentials.json`)
            string wslRaw;
            string wslLabel;
            if (TryLoadWslClaudeCredentials(out wslRaw, out wslLabel) && HasUsableClaudeCredentials(wslRaw))
            {
                rawJson = wslRaw;
                sourceLabel = wslLabel;
                return true;
            }

            return false;
        }

        private static bool TryLoadWslClaudeCredentials(out string rawJson, out string sourceLabel)
        {
            rawJson = null;
            sourceLabel = null;
            try
            {
                using (var lxss = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss", false))
                {
                    if (lxss == null) return false;
                    foreach (var subName in lxss.GetSubKeyNames())
                    {
                        using (var sub = lxss.OpenSubKey(subName, false))
                        {
                            if (sub == null) continue;
                            string distro = sub.GetValue("DistributionName") as string;
                            if (string.IsNullOrWhiteSpace(distro)) continue;
                            if (distro.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase)) continue;

                            try
                            {
                                string homeRoot = @"\\wsl.localhost\" + distro + @"\home";
                                if (Directory.Exists(homeRoot))
                                {
                                    string[] userDirs = null;
                                    try { userDirs = Directory.GetDirectories(homeRoot); } catch { }
                                    if (userDirs != null)
                                    {
                                        foreach (var uDir in userDirs)
                                        {
                                            try
                                            {
                                                string cand = Path.Combine(uDir, @".claude\.credentials.json");
                                                if (File.Exists(cand))
                                                {
                                                    rawJson = ConfigManager.ReadAllTextShared(cand);
                                                    if (!string.IsNullOrWhiteSpace(rawJson))
                                                    {
                                                        sourceLabel = "wsl:~/.claude/.credentials.json";
                                                        return true;
                                                    }
                                                }
                                            }
                                            catch
                                            {
                                            }
                                        }
                                    }
                                }

                                string rootCand = @"\\wsl.localhost\" + distro + @"\root\.claude\.credentials.json";
                                if (File.Exists(rootCand))
                                {
                                    rawJson = ConfigManager.ReadAllTextShared(rootCand);
                                    if (!string.IsNullOrWhiteSpace(rawJson))
                                    {
                                        sourceLabel = "wsl:/root/.claude/.credentials.json";
                                        return true;
                                    }
                                }
                            }
                            catch
                            {
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        private static bool IsCachedQuotaFreshForFallback(ProviderQuota cached)
        {
            if (cached == null || cached.Primary == null) return false;
            if ((DateTime.UtcNow - cached.LastUpdatedUtc).TotalHours < 24.0) return true;
            if (cached.Secondary != null && cached.Secondary.ResetsAtUtc.HasValue && cached.Secondary.ResetsAtUtc.Value > DateTime.UtcNow) return true;
            return false;
        }

        private static QuotaWindow RollWindowIfExpired(QuotaWindow w)
        {
            if (w == null) return null;
            var copy = w.DeepClone();
            if (copy.ResetsAtUtc.HasValue && copy.ResetsAtUtc.Value <= DateTime.UtcNow)
            {
                copy.UsedPercent = 0;
                copy.RemainingPercent = 100;
            }
            return copy;
        }

        private static ProviderQuota CloneCachedQuotaWithRollover(ProviderQuota cached, string appId, string sourceTag, string footnote, DateTime? nextRetryUtc)
        {
            var copy = cached.DeepClone();
            copy.ProviderId = appId;
            copy.Status = QuotaStatus.Cached;
            copy.SourceTag = sourceTag;
            copy.Primary = RollWindowIfExpired(copy.Primary);
            copy.Secondary = RollWindowIfExpired(copy.Secondary);
            if (copy.AllWindows != null)
            {
                for (int i = 0; i < copy.AllWindows.Count; i++)
                {
                    copy.AllWindows[i] = RollWindowIfExpired(copy.AllWindows[i]);
                }
            }
            if (copy.Primary != null)
            {
                copy.Headline = string.Format("{0:0}% frei", copy.Primary.RemainingPercent);
            }
            copy.Footnote = footnote;
            copy.NextRetryUtc = nextRetryUtc;
            return copy;
        }

        private static bool HasUnexpiredClaudeAccessToken(string rawCreds)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(rawCreds)) return false;
                var root = CreateSerializer().DeserializeObject(rawCreds) as Dictionary<string, object>;
                if (root == null) return false;
                var oauth = GetDict(root, "claudeAiOauth") ?? GetDict(root, "oauth") ?? root;
                string tok = GetString(oauth, "accessToken") ?? GetString(oauth, "access_token");
                if (string.IsNullOrWhiteSpace(tok)) return false;
                double? exp = GetDouble(oauth, "expiresAt") ?? GetDouble(oauth, "expires_at");
                if (!exp.HasValue || exp.Value <= 1000000000) return true;
                var expUtc = UnixTimeToUtc(exp.Value);
                return expUtc.HasValue && expUtc.Value > DateTime.UtcNow.AddSeconds(30);
            }
            catch
            {
                return false;
            }
        }

        public static bool TryInstallClaudeStatuslineHook(string exePath, out string message)
        {
            message = "";
            try
            {
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    message = L.T("Executable path unavailable.", "Programmpfad nicht verfügbar.");
                    return false;
                }
                string claudeDir = GetClaudeConfigDir();
                Directory.CreateDirectory(claudeDir);
                string settingsPath = Path.Combine(claudeDir, "settings.json");

                var serializer = CreateSerializer();
                Dictionary<string, object> root = null;
                if (File.Exists(settingsPath))
                {
                    string existing = ConfigManager.ReadAllTextShared(settingsPath);
                    if (!string.IsNullOrWhiteSpace(existing))
                    {
                        root = serializer.DeserializeObject(existing) as Dictionary<string, object>;
                    }
                    try { File.Copy(settingsPath, settingsPath + ".aioverseer.bak", true); } catch { }
                }
                if (root == null) root = new Dictionary<string, object>();

                string cmd = "\"" + exePath.Trim().Trim('"') + "\" --ingest-claude-statusline";
                var existingSl = GetDict(root, "statusLine");
                if (existingSl != null)
                {
                    string existingCmd = GetString(existingSl, "command") ?? "";
                    if (!string.IsNullOrWhiteSpace(existingCmd) &&
                        existingCmd.IndexOf("--ingest-claude-statusline", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        message = L.T(
                            "A custom statusLine already exists in ~/.claude/settings.json. Snippet copied to clipboard instead.",
                            "In ~/.claude/settings.json existiert bereits eine eigene statusLine. JSON wurde stattdessen kopiert.");
                        return false;
                    }
                }

                root["statusLine"] = new Dictionary<string, object>
                {
                    { "type", "command" },
                    { "command", cmd }
                };

                string formatted = ConfigManager.FormatJson(serializer.Serialize(root));
                ConfigManager.WriteFileAtomic(settingsPath, formatted);
                message = L.T(
                    "Connected! Claude Code will now push live 5h/7d % automatically on every turn (zero token expiry).",
                    "Verbunden! Claude Code sendet ab dem nächsten Turn automatisch Live-5h/7d-% (ohne Token-Ablauf).");
                return true;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Automatically repairs an existing AIOverseer/AgentMute --ingest-claude-statusline entry in ~/.claude/settings.json
        /// when the user upgrades or moves AIOverseer.exe (never touches custom user statusLine commands).
        /// </summary>
        public static void MigrateClaudeStatuslineHookIfNeeded(string exePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(exePath)) return;
                string settingsPath = Path.Combine(GetClaudeConfigDir(), "settings.json");
                if (!File.Exists(settingsPath)) return;

                string existing = ConfigManager.ReadAllTextShared(settingsPath);
                if (string.IsNullOrWhiteSpace(existing) ||
                    existing.IndexOf("--ingest-claude-statusline", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    return;
                }

                var serializer = CreateSerializer();
                var root = serializer.DeserializeObject(existing) as Dictionary<string, object>;
                if (root == null) return;

                var existingSl = GetDict(root, "statusLine");
                if (existingSl == null) return;
                string existingCmd = GetString(existingSl, "command") ?? "";
                if (existingCmd.IndexOf("--ingest-claude-statusline", StringComparison.OrdinalIgnoreCase) < 0) return;

                string desiredCmd = "\"" + exePath.Trim().Trim('"') + "\" --ingest-claude-statusline";
                if (string.Equals(existingCmd.Trim(), desiredCmd, StringComparison.OrdinalIgnoreCase)) return;

                existingSl["type"] = "command";
                existingSl["command"] = desiredCmd;
                root["statusLine"] = existingSl;
                ConfigManager.WriteFileAtomic(settingsPath, ConfigManager.FormatJson(serializer.Serialize(root)));
            }
            catch
            {
            }
        }

        private async Task<ProviderQuota> FetchClaudeAsync(string appId, bool liveFetchEnabled, bool forceRefresh)
        {
            var cached = GetCached(appId);
            bool is429Backoff = cached != null &&
                (cached.Status == QuotaStatus.RateLimited ||
                 (!string.IsNullOrEmpty(cached.SourceTag) && cached.SourceTag.IndexOf("429", StringComparison.Ordinal) >= 0));
            DateTime? preservedBackoff = (cached != null && cached.NextRetryUtc.HasValue && DateTime.UtcNow < cached.NextRetryUtc.Value && (!forceRefresh || is429Backoff))
                ? cached.NextRetryUtc
                : null;
            bool freshCache = IsCachedQuotaFreshForFallback(cached);

            // 1. Local statusline bridge JSON (zero API calls, 0 rate limits, exact resets_at)
            DateTime bridgeWriteUtc;
            var bridgeQuota = TryReadClaudeStatuslineBridge(appId, out bridgeWriteUtc);
            if (bridgeQuota != null && (DateTime.UtcNow - bridgeWriteUtc).TotalMinutes <= 15.0)
            {
                if (preservedBackoff.HasValue) bridgeQuota.NextRetryUtc = preservedBackoff;
                return bridgeQuota;
            }

            // Also inspect Claude Desktop's plaintext plan-usage-history.json (zero credentials, zero decryption!)
            DateTime desktopSampleUtc;
            bool hasPausedDesktopHistory;
            var desktopQuota = TryReadClaudeDesktopPlanUsage(appId, 240, out desktopSampleUtc, out hasPausedDesktopHistory);

            // 2. OAuth usage API with strict 15-min cooldown + 429 Retry-After protection (never spams Anthropic!)
            string rawCreds;
            string credSource;
            if (liveFetchEnabled && TryLoadClaudeCredentialsRaw(out rawCreds, out credSource))
            {
                bool hasLiveToken = HasUnexpiredClaudeAccessToken(rawCreds);
                bool credFileNewer = false;
                try
                {
                    if (!string.IsNullOrEmpty(credSource) && File.Exists(credSource) && cached != null)
                    {
                        credFileNewer = File.GetLastWriteTimeUtc(credSource) > cached.LastUpdatedUtc.AddSeconds(-2);
                    }
                }
                catch { }
                if (preservedBackoff.HasValue && hasLiveToken && (!is429Backoff || credFileNewer || cached == null || cached.Primary == null))
                {
                    preservedBackoff = null;
                    _claudeRefreshBackoffUntilUtc = DateTime.MinValue;
                }

                // Anthropic throttles /api/oauth/usage when polled faster than every 15 minutes
                bool withinCooldown = !forceRefresh && freshCache && cached.Status == QuotaStatus.Live &&
                                      !string.Equals(cached.SourceTag, "Desktop", StringComparison.OrdinalIgnoreCase) &&
                                      (DateTime.UtcNow - cached.LastUpdatedUtc).TotalMinutes < 15;
                if (withinCooldown)
                {
                    return cached;
                }

                if (!preservedBackoff.HasValue)
                {
                    var live = await TryFetchClaudeOAuthUsageAsync(appId, rawCreds, credSource).ConfigureAwait(false);
                    if (live != null && live.Status == QuotaStatus.Live)
                    {
                        return live;
                    }
                    if (live != null && (live.Status == QuotaStatus.RateLimited || live.Status == QuotaStatus.Error))
                    {
                        preservedBackoff = live.NextRetryUtc;
                    }
                }
            }

            // 3. Real Anthropic 5h/7d % from Claude Desktop (plan-usage-history.json) or older Statusline bridge
            if (desktopQuota != null && bridgeQuota != null)
            {
                var chosen = (bridgeWriteUtc >= desktopSampleUtc.AddMinutes(-15)) ? bridgeQuota : desktopQuota;
                if (preservedBackoff.HasValue) chosen.NextRetryUtc = preservedBackoff;
                return chosen;
            }
            if (desktopQuota != null)
            {
                if (preservedBackoff.HasValue) desktopQuota.NextRetryUtc = preservedBackoff;
                return desktopQuota;
            }
            if (bridgeQuota != null)
            {
                if (preservedBackoff.HasValue) bridgeQuota.NextRetryUtc = preservedBackoff;
                return bridgeQuota;
            }

            // 4. Preserve real cached Anthropic % (up to 24h, rolling expired 5h window cleanly to 100%)
            if (freshCache && !string.Equals(cached.SourceTag, "Desktop", StringComparison.OrdinalIgnoreCase))
            {
                return CloneCachedQuotaWithRollover(
                    cached,
                    appId,
                    is429Backoff ? "Cache (429)" : "Cache",
                    cached.Footnote ?? L.T("Cached live quota", "Gecachte Live-Quota"),
                    preservedBackoff);
            }

            // 5. Honest local activity fallback (NEVER fabricate inaccurate % numbers!)
            var local = ReadClaudeLocalActivitySummary(appId, hasPausedDesktopHistory);
            if (local != null)
            {
                if (preservedBackoff.HasValue) local.NextRetryUtc = preservedBackoff;
                return local;
            }

            return new ProviderQuota
            {
                ProviderId = appId,
                Status = QuotaStatus.NotConfigured,
                SourceTag = "Web",
                Headline = "Claude Desktop / Web",
                Footnote = hasPausedDesktopHistory
                    ? L.T("Click Sign in (claude auth login) or open Claude Desktop tray for live 5h/7d %", "Anmelden (claude auth login) oder Claude-Tray öffnen für Live-5h/7d-%")
                    : L.T("Log in once via 'claude auth login' for exact live 5h/7d %", "Einmalig per 'claude auth login' anmelden für exakte Live-5h/7d-%"),
                StripTopText = "--%",
                StripBottomText = "--%",
                NextRetryUtc = preservedBackoff,
                LastUpdatedUtc = DateTime.UtcNow
            };
        }

        private static ProviderQuota TryReadClaudeStatuslineBridge(string appId, out DateTime fileWriteUtc)
        {
            fileWriteUtc = DateTime.MinValue;
            try
            {
                string path = GetClaudeStatuslineBridgePath();
                if (!File.Exists(path)) return null;
                var fi = new FileInfo(path);
                fileWriteUtc = fi.LastWriteTimeUtc;
                if ((DateTime.UtcNow - fi.LastWriteTimeUtc).TotalHours > 24) return null;

                string json = ConfigManager.ReadAllTextShared(path);
                var parsed = ParseClaudeOAuthUsageJson(json, "Statusline", true);
                if (parsed != null) parsed.ProviderId = appId;
                return parsed;
            }
            catch
            {
                return null;
            }
        }

        private const string ClaudeOAuthClientId = "9d1c250a-e61b-44d9-88ed-5944d1962f5e";
        private const string ClaudeCliUserAgent = "claude-code/2.1.353";
        private static readonly SemaphoreSlim ClaudeRefreshLock = new SemaphoreSlim(1, 1);
        private static DateTime _claudeRefreshBackoffUntilUtc = DateTime.MinValue;

        private class ClaudeTokenRefreshResult
        {
            public string AccessToken;
            public bool WasRateLimited;
            public int RetryAfterSeconds;
        }

        private static async Task<ClaudeTokenRefreshResult> TryRefreshClaudeOAuthTokenAsync(string credSource, bool forceEvenIfNotExpired)
        {
            var empty = new ClaudeTokenRefreshResult();
            if (string.IsNullOrWhiteSpace(credSource)) return empty;
            if (credSource.StartsWith("wsl:", StringComparison.OrdinalIgnoreCase) ||
                credSource.StartsWith("env:", StringComparison.OrdinalIgnoreCase))
            {
                return empty;
            }
            if (!File.Exists(credSource)) return empty;

            await ClaudeRefreshLock.WaitAsync().ConfigureAwait(false);
            Mutex crossProc = null;
            bool lockTaken = false;
            try
            {
                try
                {
                    crossProc = new Mutex(false, @"Local\AgentMute_ClaudeOAuthRefresh");
                    lockTaken = crossProc.WaitOne(4000);
                }
                catch (AbandonedMutexException)
                {
                    lockTaken = true;
                }
                catch
                {
                    lockTaken = false;
                }

                // Re-read fresh from disk inside lock in case Claude Code CLI just rotated the token!
                string latestRaw = ConfigManager.ReadAllTextShared(credSource);
                if (string.IsNullOrWhiteSpace(latestRaw)) return empty;

                var serializer = CreateSerializer();
                var root = serializer.DeserializeObject(latestRaw) as Dictionary<string, object>;
                if (root == null) return empty;

                var oauth = GetDict(root, "claudeAiOauth") ?? GetDict(root, "oauth");
                var target = oauth ?? root;

                string curAccess = GetString(target, "accessToken") ?? GetString(target, "access_token");
                string refreshTok = GetString(target, "refreshToken") ?? GetString(target, "refresh_token");
                double? expVal = GetDouble(target, "expiresAt") ?? GetDouble(target, "expires_at");
                double? refExpVal = GetDouble(target, "refreshTokenExpiresAt") ?? GetDouble(target, "refresh_token_expires_at");

                DateTime? expUtc = (expVal.HasValue && expVal.Value > 1000000000) ? UnixTimeToUtc(expVal.Value) : null;
                if (!forceEvenIfNotExpired && !string.IsNullOrWhiteSpace(curAccess) && expUtc.HasValue)
                {
                    // Already refreshed by Claude Code CLI in the meantime -> use it directly!
                    if (expUtc.Value > DateTime.UtcNow.AddSeconds(30))
                    {
                        _claudeRefreshBackoffUntilUtc = DateTime.MinValue;
                        return new ClaudeTokenRefreshResult { AccessToken = curAccess };
                    }
                }

                if (string.IsNullOrWhiteSpace(refreshTok)) return empty;
                if (refExpVal.HasValue && refExpVal.Value > 1000000000)
                {
                    var refExpUtc = UnixTimeToUtc(refExpVal.Value);
                    if (refExpUtc.HasValue && refExpUtc.Value <= DateTime.UtcNow) return empty;
                }

                if (DateTime.UtcNow < _claudeRefreshBackoffUntilUtc)
                {
                    int remSec = Math.Max(60, (int)(_claudeRefreshBackoffUntilUtc - DateTime.UtcNow).TotalSeconds);
                    return new ClaudeTokenRefreshResult { WasRateLimited = true, RetryAfterSeconds = remSec };
                }

                var payloadObj = new Dictionary<string, object>
                {
                    { "grant_type", "refresh_token" },
                    { "refresh_token", refreshTok },
                    { "client_id", ClaudeOAuthClientId }
                };

                // Include original scopes if stored in .credentials.json
                object scopesObj;
                if (target.TryGetValue("scopes", out scopesObj) && scopesObj is IEnumerable && !(scopesObj is string))
                {
                    var scList = new List<string>();
                    foreach (var s in (IEnumerable)scopesObj)
                    {
                        if (s != null && !string.IsNullOrWhiteSpace(s.ToString())) scList.Add(s.ToString().Trim());
                    }
                    if (scList.Count > 0) payloadObj["scope"] = string.Join(" ", scList);
                }

                string payloadJson = serializer.Serialize(payloadObj);

                // Single primary endpoint; STOP IMMEDIATELY on 429 so we NEVER amplify rate limits!
                string[] endpoints = new string[]
                {
                    "https://platform.claude.com/v1/oauth/token",
                    "https://console.anthropic.com/v1/oauth/token"
                };

                foreach (var url in endpoints)
                {
                    try
                    {
                        using (var req = new HttpRequestMessage(HttpMethod.Post, url))
                        {
                            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                            req.Headers.TryAddWithoutValidation("User-Agent", ClaudeCliUserAgent);
                            req.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");
                            using (var resp = await Http.SendAsync(req).ConfigureAwait(false))
                            {
                                if (resp.IsSuccessStatusCode)
                                {
                                    string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                                    var tokDict = serializer.DeserializeObject(body) as Dictionary<string, object>;
                                    string newAccess = tokDict != null ? (GetString(tokDict, "access_token") ?? GetString(tokDict, "accessToken")) : null;
                                    if (!string.IsNullOrWhiteSpace(newAccess))
                                    {
                                        string newRefresh = GetString(tokDict, "refresh_token") ?? GetString(tokDict, "refreshToken");
                                        double? expiresInSec = GetDouble(tokDict, "expires_in") ?? GetDouble(tokDict, "expiresIn");
                                        double sec = (expiresInSec.HasValue && expiresInSec.Value > 60) ? expiresInSec.Value : 28800.0;
                                        long newExpMs = (long)Math.Round((DateTime.UtcNow.AddSeconds(sec) - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds);

                                        target["accessToken"] = newAccess;
                                        target["expiresAt"] = newExpMs;
                                        if (!string.IsNullOrWhiteSpace(newRefresh))
                                        {
                                            target["refreshToken"] = newRefresh;
                                        }

                                        ConfigManager.WriteFileAtomic(credSource, serializer.Serialize(root));
                                        _claudeRefreshBackoffUntilUtc = DateTime.MinValue;
                                        return new ClaudeTokenRefreshResult { AccessToken = newAccess };
                                    }
                                }
                                int sc = (int)resp.StatusCode;
                                if (sc == 429)
                                {
                                    // Stop immediately on 429 and back off at least 20 minutes so Anthropic clears the throttle!
                                    int waitSec = ParseRetryAfterSeconds(resp.Headers.RetryAfter, 1200, 7200);
                                    _claudeRefreshBackoffUntilUtc = DateTime.UtcNow.AddSeconds(waitSec);
                                    return new ClaudeTokenRefreshResult { WasRateLimited = true, RetryAfterSeconds = waitSec };
                                }
                                if (sc == 400 || sc == 401 || sc == 403)
                                {
                                    _claudeRefreshBackoffUntilUtc = DateTime.UtcNow.AddMinutes(15);
                                    return empty;
                                }
                            }
                        }
                    }
                    catch
                    {
                    }
                }

                _claudeRefreshBackoffUntilUtc = DateTime.UtcNow.AddMinutes(15);
                return empty;
            }
            catch
            {
                _claudeRefreshBackoffUntilUtc = DateTime.UtcNow.AddMinutes(15);
                return empty;
            }
            finally
            {
                if (crossProc != null)
                {
                    if (lockTaken)
                    {
                        try { crossProc.ReleaseMutex(); } catch { }
                    }
                    crossProc.Dispose();
                }
                ClaudeRefreshLock.Release();
            }
        }

        private async Task<ProviderQuota> TryFetchClaudeOAuthUsageAsync(string appId, string raw, string credSource)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(raw)) return null;
                var serializer = CreateSerializer();
                var root = serializer.DeserializeObject(raw) as Dictionary<string, object>;
                if (root == null) return null;

                string token = null;
                string refreshTok = null;
                double? expiresAt = null;
                var oauth = GetDict(root, "claudeAiOauth") ?? GetDict(root, "oauth");
                if (oauth != null)
                {
                    token = GetString(oauth, "accessToken") ?? GetString(oauth, "access_token");
                    refreshTok = GetString(oauth, "refreshToken") ?? GetString(oauth, "refresh_token");
                    expiresAt = GetDouble(oauth, "expiresAt") ?? GetDouble(oauth, "expires_at");
                }
                if (string.IsNullOrEmpty(token))
                {
                    token = GetString(root, "accessToken") ?? GetString(root, "access_token");
                }
                if (string.IsNullOrEmpty(refreshTok))
                {
                    refreshTok = GetString(root, "refreshToken") ?? GetString(root, "refresh_token");
                }
                if (string.IsNullOrEmpty(token) && string.IsNullOrEmpty(refreshTok)) return null;

                // Automatically refresh missing or expired OAuth access token via standard OAuth 2.0 refresh_token grant
                // and persist the rotated token atomically back to ~/.claude/.credentials.json (zero re-login needed!).
                bool alreadyRefreshed = false;
                bool needsRefresh = string.IsNullOrEmpty(token);
                if (!needsRefresh && expiresAt.HasValue && expiresAt.Value > 1000000000)
                {
                    var expUtc = UnixTimeToUtc(expiresAt.Value);
                    if (expUtc.HasValue && expUtc.Value <= DateTime.UtcNow)
                    {
                        needsRefresh = true;
                    }
                }
                if (needsRefresh)
                {
                    var refRes = await TryRefreshClaudeOAuthTokenAsync(credSource, false).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(refRes.AccessToken))
                    {
                        token = refRes.AccessToken;
                        alreadyRefreshed = true;
                    }
                    else if (refRes.WasRateLimited)
                    {
                        int waitSec = Math.Max(1200, refRes.RetryAfterSeconds);
                        return new ProviderQuota
                        {
                            ProviderId = appId,
                            Status = QuotaStatus.RateLimited,
                            SourceTag = "429",
                            Headline = L.T("OAuth refresh cooldown", "OAuth-Pause aktiv"),
                            Footnote = L.F("Retry in {0}m · Tip: Statusline hook avoids 429s", "Retry in {0} Min · Tipp: Statusline-Hook umgeht 429s", Math.Max(1, waitSec / 60)),
                            NextRetryUtc = DateTime.UtcNow.AddSeconds(waitSec),
                            LastUpdatedUtc = DateTime.UtcNow
                        };
                    }
                    else
                    {
                        return new ProviderQuota
                        {
                            ProviderId = appId,
                            Status = QuotaStatus.Error,
                            SourceTag = "Auth",
                            Headline = L.T("Claude token expired", "Claude-Token abgelaufen"),
                            Footnote = L.T("Sign in via Claude CLI (claude auth login)", "Kurz via Claude CLI anmelden (claude auth login)"),
                            NextRetryUtc = DateTime.UtcNow.AddMinutes(15),
                            LastUpdatedUtc = DateTime.UtcNow
                        };
                    }
                }

                for (int attempt = 0; attempt < 2; attempt++)
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, "https://api.anthropic.com/api/oauth/usage"))
                    {
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                        req.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
                        req.Headers.TryAddWithoutValidation("User-Agent", ClaudeCliUserAgent);
                        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                        using (var resp = await Http.SendAsync(req).ConfigureAwait(false))
                        {
                            int code = (int)resp.StatusCode;
                            if (code == 429)
                            {
                                int waitSec = ParseRetryAfterSeconds(resp.Headers.RetryAfter, 600, 86400);
                                return new ProviderQuota
                                {
                                    ProviderId = appId,
                                    Status = QuotaStatus.RateLimited,
                                    SourceTag = "429",
                                    Headline = L.T("API cooldown active", "API-Pause aktiv"),
                                    Footnote = L.F("Next check in {0}m", "Nächster Abruf in {0} Min", Math.Max(1, waitSec / 60)),
                                    NextRetryUtc = DateTime.UtcNow.AddSeconds(waitSec),
                                    LastUpdatedUtc = DateTime.UtcNow
                                };
                            }
                            if ((code == 401 || code == 403) && attempt == 0 && !alreadyRefreshed)
                            {
                                var refRes = await TryRefreshClaudeOAuthTokenAsync(credSource, true).ConfigureAwait(false);
                                if (!string.IsNullOrEmpty(refRes.AccessToken))
                                {
                                    token = refRes.AccessToken;
                                    alreadyRefreshed = true;
                                    continue;
                                }
                                if (refRes.WasRateLimited)
                                {
                                    int waitSec = Math.Max(1200, refRes.RetryAfterSeconds);
                                    return new ProviderQuota
                                    {
                                        ProviderId = appId,
                                        Status = QuotaStatus.RateLimited,
                                        SourceTag = "429",
                                        Headline = L.T("OAuth refresh cooldown", "OAuth-Pause aktiv"),
                                        Footnote = L.F("Retry in {0}m", "Retry in {0} Min", Math.Max(1, waitSec / 60)),
                                        NextRetryUtc = DateTime.UtcNow.AddSeconds(waitSec),
                                        LastUpdatedUtc = DateTime.UtcNow
                                    };
                                }
                            }
                            if (code == 401 || code == 403)
                            {
                                return new ProviderQuota
                                {
                                    ProviderId = appId,
                                    Status = QuotaStatus.Error,
                                    SourceTag = "Auth",
                                    Headline = L.T("Claude auth expired", "Claude-Auth abgelaufen"),
                                    Footnote = L.T("Sign in again via Claude Code", "Bitte in Claude Code neu anmelden"),
                                    NextRetryUtc = DateTime.UtcNow.AddMinutes(15),
                                    LastUpdatedUtc = DateTime.UtcNow
                                };
                            }
                            if (!resp.IsSuccessStatusCode) return null;

                            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                            var parsed = ParseClaudeOAuthUsageJson(body, "Live", true);
                            if (parsed != null)
                            {
                                parsed.ProviderId = appId;
                                parsed.SourceDetail = credSource ?? "~/.claude/.credentials.json";
                            }
                            return parsed;
                        }
                    }
                }
                return null;
            }
            catch
            {
                return null;
            }
        }

        public static ProviderQuota ParseClaudeOAuthUsageJson(string json, string sourceTag)
        {
            return ParseClaudeOAuthUsageJson(json, sourceTag, false);
        }

        public static ProviderQuota ParseClaudeOAuthUsageJson(string json, string sourceTag, bool rollExpiredToZero)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var serializer = CreateSerializer();
                var root = serializer.DeserializeObject(json) as Dictionary<string, object>;
                if (root == null) return null;

                // Support both direct /api/oauth/usage and Claude Code statusline stdin (`rate_limits.*`)
                var rlDict = GetDict(root, "rate_limits");
                var container = (rlDict != null && rlDict.Count > 0) ? rlDict : root;

                var five = BuildClaudeWindow(GetDict(container, "five_hour"), "5h", rollExpiredToZero);
                var seven = BuildClaudeWindow(GetDict(container, "seven_day"), "7d", rollExpiredToZero);
                var sonnet = BuildClaudeWindow(GetDict(container, "seven_day_sonnet"), "Sonnet 7d", rollExpiredToZero);
                var opus = BuildClaudeWindow(GetDict(container, "seven_day_opus"), "Opus 7d", rollExpiredToZero);

                var windows = new List<QuotaWindow>();
                if (five != null) windows.Add(five);
                if (seven != null) windows.Add(seven);
                if (sonnet != null) windows.Add(sonnet);
                if (opus != null) windows.Add(opus);

                if (windows.Count == 0) return null;

                return new ProviderQuota
                {
                    ProviderId = "claude",
                    Status = QuotaStatus.Live,
                    SourceTag = sourceTag ?? "Live",
                    Primary = five ?? windows[0],
                    Secondary = (five != null && seven != null) ? seven : (windows.Count > 1 ? windows[1] : null),
                    AllWindows = windows,
                    Headline = string.Format("{0:0}% frei", (five ?? windows[0]).RemainingPercent),
                    LastUpdatedUtc = DateTime.UtcNow
                };
            }
            catch
            {
                return null;
            }
        }

        private static QuotaWindow BuildClaudeWindow(Dictionary<string, object> dict, string label, bool rollExpiredToZero)
        {
            if (dict == null) return null;
            double? util = GetDouble(dict, "utilization") ?? GetDouble(dict, "used_percentage") ?? GetDouble(dict, "used_percent");
            if (!util.HasValue) return null;

            DateTime? resetUtc = ParseFlexibleResetUtc(dict, "resets_at", "reset_at", "reset_time");

            double used = Clamp100(util.Value);
            if (rollExpiredToZero && resetUtc.HasValue && resetUtc.Value <= DateTime.UtcNow)
            {
                used = 0;
            }

            return new QuotaWindow
            {
                Label = label,
                UsedPercent = used,
                RemainingPercent = Clamp100(100.0 - used),
                ResetsAtUtc = resetUtc
            };
        }

        private class ClaudeLocalUsageStats
        {
            public int Msgs5h;
            public int Msgs7d;
            public long Tokens5h;
            public long Tokens7d;
        }

        private static ClaudeLocalUsageStats ScanClaudeLocalUsageStats()
        {
            string dir = GetClaudeProjectsDir();
            if (!Directory.Exists(dir)) return null;

            DateTime now = DateTime.UtcNow;
            DateTime cutoff7d = now.AddDays(-7);
            DateTime cutoff5h = now.AddHours(-5);

            var files = EnumerateFilesSafe(dir, "*.jsonl")
                .Select(delegate(string f) { return new FileInfo(f); })
                .Where(delegate(FileInfo fi) { return fi.LastWriteTimeUtc >= cutoff7d; })
                .OrderByDescending(delegate(FileInfo fi) { return fi.LastWriteTimeUtc; })
                .Take(45)
                .ToList();

            if (files.Count == 0) return null;

            var stats = new ClaudeLocalUsageStats();
            var seenMessageIds = new HashSet<string>(StringComparer.Ordinal);
            var serializer = CreateSerializer();

            foreach (var fi in files)
            {
                var lines = ReadTailLines(fi.FullName, 327680);
                foreach (var line in lines)
                {
                    if (line.IndexOf("\"usage\"", StringComparison.Ordinal) < 0) continue;
                    try
                    {
                        var obj = serializer.DeserializeObject(line) as Dictionary<string, object>;
                        if (obj == null) continue;
                        DateTime? ts = ParseIsoDate(GetString(obj, "timestamp"));
                        if (!ts.HasValue || ts.Value < cutoff7d) continue;

                        var msg = GetDict(obj, "message");
                        string msgId = msg != null ? GetString(msg, "id") : null;
                        if (!string.IsNullOrEmpty(msgId) && !seenMessageIds.Add(msgId)) continue;

                        var usage = (msg != null ? GetDict(msg, "usage") : null) ?? GetDict(obj, "usage");
                        if (usage == null) continue;

                        double tokD = Math.Max(0, GetDouble(usage, "input_tokens") ?? 0) +
                                      Math.Max(0, GetDouble(usage, "output_tokens") ?? 0) +
                                      Math.Max(0, GetDouble(usage, "cache_creation_input_tokens") ?? 0) +
                                      Math.Max(0, GetDouble(usage, "cache_read_input_tokens") ?? 0);
                        long tok = tokD >= long.MaxValue ? long.MaxValue / 4 : (long)tokD;

                        stats.Msgs7d++;
                        stats.Tokens7d += tok;
                        if (ts.Value >= cutoff5h)
                        {
                            stats.Msgs5h++;
                            stats.Tokens5h += tok;
                        }
                    }
                    catch
                    {
                    }
                }
            }

            return stats.Msgs7d > 0 ? stats : null;
        }

        private static ProviderQuota ReadClaudeLocalActivitySummary(string appId, bool hasPausedDesktopHistory)
        {
            try
            {
                var stats = ScanClaudeLocalUsageStats();
                if (stats == null) return null;

                string foot = hasPausedDesktopHistory
                    ? L.T("Click Sign in or open Claude Desktop tray for live 5h/7d %",
                        "Anmelden klicken oder Claude-Tray öffnen für Live-5h/7d-%")
                    : L.F("7d local: {0} turns · {1} · Click Sign in for exact 5h/7d %",
                        "7d lokal: {0} Turns · {1} · Anmelden für exakte 5h/7d-%",
                        stats.Msgs7d, FormatCompactTokens(stats.Tokens7d));

                return new ProviderQuota
                {
                    ProviderId = appId,
                    Status = QuotaStatus.Local,
                    SourceTag = L.LocalTag,
                    Headline = string.Format("5h: {0} Turns · {1}", stats.Msgs5h, FormatCompactTokens(stats.Tokens5h)),
                    Footnote = foot,
                    StripTopText = "--%",
                    StripBottomText = "--%",
                    SourceDetail = L.T("~/.claude/projects (local)", "~/.claude/projects (lokal)"),
                    LastUpdatedUtc = DateTime.UtcNow
                };
            }
            catch
            {
                return null;
            }
        }

        // ====================================================================
        // 4. CUSTOM SHELL COMMAND QUOTA PROVIDER
        // ====================================================================

        private async Task<ProviderQuota> FetchCustomCommandAsync(string appId, string command, bool forceRefresh)
        {
            var cached = GetCached(appId);
            if (!forceRefresh && cached != null && cached.Status == QuotaStatus.Live &&
                (DateTime.UtcNow - cached.LastUpdatedUtc).TotalMinutes < 3)
            {
                return cached;
            }

            var res = await RunProcessDetailedAsync(GetSystemBinary("cmd.exe"), "/d /c " + command, 8000).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(res.StdOut))
            {
                return new ProviderQuota
                {
                    ProviderId = appId,
                    Status = QuotaStatus.Error,
                    SourceTag = "Cmd",
                    Headline = res.TimedOut ? "Timeout" : "Keine Ausgabe",
                    Footnote = FirstLine(res.StdErr, 60),
                    LastUpdatedUtc = DateTime.UtcNow
                };
            }

            try
            {
                var objects = ExtractJsonObjects(res.StdOut);
                var ser = CreateSerializer();
                for (int i = objects.Count - 1; i >= 0; i--)
                {
                    Dictionary<string, object> d;
                    try { d = ser.DeserializeObject(objects[i]) as Dictionary<string, object>; }
                    catch { continue; }
                    if (d == null) continue;

                    double? p = GetDouble(d, "used_percent") ?? GetDouble(d, "primary");
                    double? s = GetDouble(d, "secondary");
                    string lbl = StripAnsi(GetString(d, "label") ?? "Quota");
                    if (p.HasValue)
                    {
                        var pw = new QuotaWindow { Label = lbl, UsedPercent = Clamp100(p.Value), RemainingPercent = Clamp100(100 - Clamp100(p.Value)) };
                        QuotaWindow sw = s.HasValue ? new QuotaWindow { Label = "7d", UsedPercent = Clamp100(s.Value), RemainingPercent = Clamp100(100 - Clamp100(s.Value)) } : null;
                        var wins = new List<QuotaWindow> { pw };
                        if (sw != null) wins.Add(sw);
                        return new ProviderQuota
                        {
                            ProviderId = appId,
                            Status = QuotaStatus.Live,
                            SourceTag = "Cmd",
                            Primary = pw,
                            Secondary = sw,
                            AllWindows = wins,
                            Headline = string.Format("{0:0}% frei", pw.RemainingPercent),
                            LastUpdatedUtc = DateTime.UtcNow
                        };
                    }
                }
            }
            catch
            {
            }

            return new ProviderQuota
            {
                ProviderId = appId,
                Status = QuotaStatus.Local,
                SourceTag = "Cmd",
                Headline = FirstLine(StripAnsi(res.StdOut), 40),
                LastUpdatedUtc = DateTime.UtcNow
            };
        }

        // ====================================================================
        // DIAGNOSTICS & DISK CACHE
        // ====================================================================

        public static DiagnosticInfo CollectDiagnostics(CoreAudioService audio)
        {
            var diag = new DiagnosticInfo();
            string agyFound = FindAgyCliPath();
            diag.AgyFound = !string.IsNullOrEmpty(agyFound);
            diag.AgyCliPath = agyFound ?? L.NotFound;
            diag.ClaudeCliPath = FindClaudeCliPath() ?? "";
            diag.CodexCliPath = FindCodexCliPath() ?? "";
            string dummyRaw;
            string claudeCredSrc;
            diag.HasClaudeCredentials = TryLoadClaudeCredentialsRaw(out dummyRaw, out claudeCredSrc);
            diag.HasClaudeStatuslineBridge = File.Exists(GetClaudeStatuslineBridgePath());
            DateTime desktopSampleUtc;
            bool desktopPaused;
            var desktopSnap = TryReadClaudeDesktopPlanUsage("claude", 180, out desktopSampleUtc, out desktopPaused);
            diag.HasClaudeDesktopUsage = desktopSnap != null;
            if (desktopSnap != null)
            {
                diag.ClaudeDesktopUsageInfo = "Active (" + FormatAge(desktopSampleUtc) + ")";
            }
            else if (desktopPaused && desktopSampleUtc > DateTime.MinValue)
            {
                diag.ClaudeDesktopUsageInfo = "Paused (last sample " + FormatAge(desktopSampleUtc) + " — open Claude Desktop tray)";
            }
            else
            {
                diag.ClaudeDesktopUsageInfo = "Not found";
            }
            diag.ClaudeCredentialsSource = claudeCredSrc ?? GetClaudeCredentialsPath();
            diag.HasClaudeLogs = Directory.Exists(GetClaudeProjectsDir());
            diag.HasCodexAuth = File.Exists(GetCodexAuthPath());
            diag.HasCodexSessions = Directory.Exists(GetCodexSessionsDir());

            if (audio != null)
            {
                diag.ActiveDeviceCount = audio.GetActiveRenderDeviceCount();
                var sessions = audio.GetAudioSessions();
                diag.ActiveSessionCount = sessions.Count;
                foreach (var s in sessions)
                {
                    string anc = (s.AncestorProcessNames != null && s.AncestorProcessNames.Count > 0)
                        ? (" <- " + string.Join(" <- ", s.AncestorProcessNames))
                        : "";
                    string line = string.Format("[{0}] PID {1}: {2}{3} | Mute={4} Vol={5:0}% | {6}",
                        s.IsActive ? "AKTIV" : "inaktiv",
                        s.ProcessId,
                        s.ProcessName,
                        anc,
                        s.IsMuted ? "JA" : "nein",
                        s.Volume * 100f,
                        string.IsNullOrEmpty(s.ExePath) ? s.DisplayName : s.ExePath);
                    diag.DetectedAudioSessions.Add(line);
                }
            }
            return diag;
        }

        private void LoadDiskCache()
        {
            try
            {
                string path = ConfigManager.QuotaCacheFilePath;
                if (!File.Exists(path)) return;
                string json = ConfigManager.ReadAllTextShared(path);
                var ser = CreateSerializer();
                var loaded = ser.Deserialize<Dictionary<string, ProviderQuota>>(json);
                if (loaded != null)
                {
                    lock (_cacheLock)
                    {
                        foreach (var kv in loaded)
                        {
                            if (kv.Value == null) continue;
                            var q = kv.Value;
                            // Discard ancient expired quota snapshots (e.g. a 0% 5h bar from days ago)
                            if (q.Primary != null &&
                                (DateTime.UtcNow - q.LastUpdatedUtc).TotalHours > 4.0 &&
                                q.Primary.ResetsAtUtc.HasValue && q.Primary.ResetsAtUtc.Value <= DateTime.UtcNow)
                            {
                                continue;
                            }
                            // Normalize stale disk cache entries so UI doesn't show "Live" for yesterday's data
                            if (q.Status == QuotaStatus.Live && (DateTime.UtcNow - q.LastUpdatedUtc).TotalMinutes > 10)
                            {
                                q.Status = QuotaStatus.Cached;
                                q.SourceTag = "Cache";
                            }
                            _cache[kv.Key] = q;
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private void SaveDiskCache()
        {
            try
            {
                Dictionary<string, ProviderQuota> snapshot;
                lock (_cacheLock)
                {
                    snapshot = new Dictionary<string, ProviderQuota>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in _cache)
                    {
                        if (kv.Value != null) snapshot[kv.Key] = kv.Value.DeepClone();
                    }
                }
                var ser = CreateSerializer();
                ConfigManager.WriteFileAtomic(ConfigManager.QuotaCacheFilePath, ser.Serialize(snapshot));
            }
            catch
            {
            }
        }

        // ====================================================================
        // HELPERS
        // ====================================================================

        public class ProcessResult
        {
            public int ExitCode;
            public bool TimedOut;
            public string StdOut = "";
            public string StdErr = "";
        }

        // Native Win32 silent subprocess execution:
        // - Sets BOTH CREATE_NO_WINDOW and STARTF_USESHOWWINDOW (SW_HIDE), which .NET Framework 4.8 omits
        // - Supplies a real inheritable NUL handle for hStdInput so CRTs/Bun/Node/Go never allocate a console
        // - Attaches a Win32 Job Object (KILL_ON_JOB_CLOSE) to terminate the whole tree cleanly without spawning taskkill.exe
        private const uint GENERIC_READ = 0x80000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;
        private const uint HANDLE_FLAG_INHERIT = 0x00000001;
        private const int STARTF_USESHOWWINDOW = 0x00000001;
        private const int STARTF_USESTDHANDLES = 0x00000100;
        private const short SW_HIDE = 0;
        private const uint CREATE_SUSPENDED = 0x00000004;
        private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
        private const uint CREATE_NO_WINDOW = 0x08000000;
        private const uint WAIT_OBJECT_0 = 0x00000000;
        private const uint WAIT_TIMEOUT = 0x00000102;
        private const uint JOB_OBJECT_LIMIT_ACTIVE_PROCESS = 0x00000008;
        private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;
        private const int JobObjectExtendedLimitInformation = 9;
        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        private struct SECURITY_ATTRIBUTES
        {
            public int nLength;
            public IntPtr lpSecurityDescriptor;
            [MarshalAs(UnmanagedType.Bool)]
            public bool bInheritHandle;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFOW
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public int dwProcessId;
            public int dwThreadId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreatePipe(out IntPtr hReadPipe, out IntPtr hWritePipe, ref SECURITY_ATTRIBUTES lpPipeAttributes, uint nSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetHandleInformation(IntPtr hObject, uint dwMask, uint dwFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            ref SECURITY_ATTRIBUTES lpSecurityAttributes, uint dwCreationDisposition,
            uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcessW(
            string lpApplicationName, StringBuilder lpCommandLine,
            IntPtr lpProcessAttributes, IntPtr lpThreadAttributes,
            [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
            uint dwCreationFlags, IntPtr lpEnvironment, string lpCurrentDirectory,
            ref STARTUPINFOW lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint ResumeThread(IntPtr hThread);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(IntPtr hJob, int JobObjectInfoClass, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TerminateJobObject(IntPtr hJob, uint uExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        private static void SafeCloseHandle(ref IntPtr h)
        {
            if (h != IntPtr.Zero && h != INVALID_HANDLE_VALUE)
            {
                try { CloseHandle(h); } catch { }
            }
            h = IntPtr.Zero;
        }

        private static IntPtr CreateKillOnCloseJob(bool blockChildProcesses)
        {
            IntPtr hJob = CreateJobObjectW(IntPtr.Zero, null);
            if (hJob == IntPtr.Zero) return IntPtr.Zero;

            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            if (blockChildProcesses)
            {
                info.BasicLimitInformation.LimitFlags |= JOB_OBJECT_LIMIT_ACTIVE_PROCESS;
                info.BasicLimitInformation.ActiveProcessLimit = 1;
            }
            int size = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                if (!SetInformationJobObject(hJob, JobObjectExtendedLimitInformation, ptr, (uint)size))
                {
                    SafeCloseHandle(ref hJob);
                    return IntPtr.Zero;
                }
                return hJob;
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        private static byte[] BuildSilentChildEnvironmentBlock()
        {
            var merged = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var env = Environment.GetEnvironmentVariables();
                if (env != null)
                {
                    foreach (DictionaryEntry de in env)
                    {
                        string k = de.Key as string;
                        string v = de.Value as string;
                        if (!string.IsNullOrEmpty(k) && v != null)
                        {
                            merged[k] = v;
                        }
                    }
                }
            }
            catch
            {
            }

            merged["NO_COLOR"] = "1";
            merged["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1";

            var sb = new StringBuilder(4096);
            foreach (var kv in merged)
            {
                sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
            }
            sb.Append('\0');
            return Encoding.Unicode.GetBytes(sb.ToString());
        }

        private static Task<string> ReadPipeToEndAsync(IntPtr pipeHandle)
        {
            return Task.Run(delegate
            {
                try
                {
                    using (var sfh = new SafeFileHandle(pipeHandle, true))
                    using (var fs = new FileStream(sfh, FileAccess.Read, 4096, false))
                    using (var sr = new StreamReader(fs, Encoding.UTF8, true))
                    {
                        return sr.ReadToEnd() ?? "";
                    }
                }
                catch
                {
                    return "";
                }
            });
        }

        private static Task<ProcessResult> RunProcessDetailedAsync(string exePath, string arguments, int timeoutMs)
        {
            return RunProcessDetailedAsync(exePath, arguments, timeoutMs, false);
        }

        private static Task<ProcessResult> RunProcessDetailedAsync(string exePath, string arguments, int timeoutMs, bool blockChildProcesses)
        {
            return Task.Run(delegate
            {
                var res = new ProcessResult { ExitCode = -1 };
                IntPtr hStdIn = IntPtr.Zero;
                IntPtr hOutRead = IntPtr.Zero;
                IntPtr hOutWrite = IntPtr.Zero;
                IntPtr hErrRead = IntPtr.Zero;
                IntPtr hErrWrite = IntPtr.Zero;
                IntPtr hJob = IntPtr.Zero;
                PROCESS_INFORMATION pi = new PROCESS_INFORMATION();
                GCHandle envPin = new GCHandle();
                bool envPinned = false;

                try
                {
                    bool isBatch = exePath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                                   exePath.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
                    string appName;
                    string argStr;
                    if (isBatch)
                    {
                        appName = GetSystemBinary("cmd.exe");
                        argStr = "/d /c \"\"" + exePath + "\" " + (arguments ?? "") + "\"";
                    }
                    else
                    {
                        appName = exePath;
                        argStr = arguments ?? "";
                    }

                    var sa = new SECURITY_ATTRIBUTES
                    {
                        nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES)),
                        lpSecurityDescriptor = IntPtr.Zero,
                        bInheritHandle = true
                    };

                    if (!CreatePipe(out hOutRead, out hOutWrite, ref sa, 0) ||
                        !CreatePipe(out hErrRead, out hErrWrite, ref sa, 0))
                    {
                        res.StdErr = "CreatePipe failed";
                        return res;
                    }

                    // Parent read ends MUST NOT be inherited by child processes!
                    SetHandleInformation(hOutRead, HANDLE_FLAG_INHERIT, 0);
                    SetHandleInformation(hErrRead, HANDLE_FLAG_INHERIT, 0);

                    // Real inheritable NUL stdin handle so headless children never allocate a console
                    hStdIn = CreateFileW("NUL", GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, ref sa, OPEN_EXISTING, 0, IntPtr.Zero);
                    if (hStdIn == INVALID_HANDLE_VALUE) hStdIn = IntPtr.Zero;

                    var si = new STARTUPINFOW();
                    si.cb = Marshal.SizeOf(typeof(STARTUPINFOW));
                    si.dwFlags = STARTF_USESTDHANDLES | STARTF_USESHOWWINDOW;
                    si.wShowWindow = SW_HIDE;
                    si.hStdInput = hStdIn;
                    si.hStdOutput = hOutWrite;
                    si.hStdError = hErrWrite;

                    var cmdLine = new StringBuilder(512);
                    cmdLine.Append('"').Append(appName).Append('"');
                    if (!string.IsNullOrEmpty(argStr))
                    {
                        cmdLine.Append(' ').Append(argStr);
                    }

                    byte[] envBytes = BuildSilentChildEnvironmentBlock();
                    envPin = GCHandle.Alloc(envBytes, GCHandleType.Pinned);
                    envPinned = true;

                    uint flags = CREATE_NO_WINDOW | CREATE_SUSPENDED | CREATE_UNICODE_ENVIRONMENT;
                    bool ok = CreateProcessW(
                        appName,
                        cmdLine,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        true,
                        flags,
                        envPin.AddrOfPinnedObject(),
                        null,
                        ref si,
                        out pi);

                    // Immediately close parent copies of child-side handles so EOF triggers cleanly on child exit
                    SafeCloseHandle(ref hStdIn);
                    SafeCloseHandle(ref hOutWrite);
                    SafeCloseHandle(ref hErrWrite);

                    if (!ok)
                    {
                        int err = Marshal.GetLastWin32Error();
                        res.StdErr = "CreateProcessW failed (" + err + ")";
                        return res;
                    }

                    hJob = CreateKillOnCloseJob(blockChildProcesses && !isBatch);
                    if (hJob != IntPtr.Zero)
                    {
                        AssignProcessToJobObject(hJob, pi.hProcess);
                    }

                    ResumeThread(pi.hThread);
                    SafeCloseHandle(ref pi.hThread);

                    // Transfer ownership of read pipe handles to dedicated reader tasks
                    IntPtr outH = hOutRead; hOutRead = IntPtr.Zero;
                    IntPtr errH = hErrRead; hErrRead = IntPtr.Zero;
                    var outTask = ReadPipeToEndAsync(outH);
                    var errTask = ReadPipeToEndAsync(errH);

                    var sw = Stopwatch.StartNew();
                    uint wait = WaitForSingleObject(pi.hProcess, (uint)Math.Max(100, timeoutMs));
                    if (wait == WAIT_TIMEOUT)
                    {
                        res.TimedOut = true;
                        res.StdErr = "Timeout";
                        if (hJob != IntPtr.Zero) TerminateJobObject(hJob, 1);
                        TerminateProcess(pi.hProcess, 1);
                        try { Task.WhenAll(outTask, errTask).Wait(500); } catch { }
                        return res;
                    }

                    uint exitCode;
                    if (GetExitCodeProcess(pi.hProcess, out exitCode))
                    {
                        res.ExitCode = unchecked((int)exitCode);
                    }

                    int remaining = Math.Max(300, timeoutMs - (int)sw.ElapsedMilliseconds);
                    if (Task.WhenAll(outTask, errTask).Wait(remaining))
                    {
                        res.StdOut = outTask.Result ?? "";
                        res.StdErr = errTask.Result ?? "";
                    }
                    else
                    {
                        res.TimedOut = true;
                        if (hJob != IntPtr.Zero) TerminateJobObject(hJob, 1);
                        res.StdOut = outTask.IsCompleted && !outTask.IsFaulted ? (outTask.Result ?? "") : "";
                        res.StdErr = "Timeout (child pipe held open)";
                    }
                }
                catch (Exception ex)
                {
                    res.StdErr = ex.Message;
                }
                finally
                {
                    if (envPinned) envPin.Free();
                    SafeCloseHandle(ref hStdIn);
                    SafeCloseHandle(ref hOutWrite);
                    SafeCloseHandle(ref hErrWrite);
                    SafeCloseHandle(ref hOutRead);
                    SafeCloseHandle(ref hErrRead);
                    SafeCloseHandle(ref pi.hThread);
                    SafeCloseHandle(ref pi.hProcess);
                    SafeCloseHandle(ref hJob);
                }
                return res;
            });
        }

        public static string RunHiddenProcessSelfTest()
        {
            var okRes = RunProcessDetailedAsync(GetSystemBinary("cmd.exe"), "/d /c echo HIDDEN_NATIVE_OK", 4000, true).GetAwaiter().GetResult();
            if (okRes == null || okRes.TimedOut || okRes.ExitCode != 0 || okRes.StdOut.IndexOf("HIDDEN_NATIVE_OK", StringComparison.Ordinal) < 0)
            {
                return "FAIL: Native CreateProcessW hidden run failed (exit=" + (okRes != null ? okRes.ExitCode.ToString() : "null") + ", err=" + (okRes != null ? okRes.StdErr : "") + ")";
            }
            // Verify ActiveProcessLimit=1 blocks spawning a nested child cmd.exe
            var blockRes = RunProcessDetailedAsync(GetSystemBinary("cmd.exe"), "/d /c \"" + GetSystemBinary("cmd.exe") + "\" /d /c echo CHILD_ESCAPED", 4000, true).GetAwaiter().GetResult();
            if (blockRes == null || blockRes.StdOut.IndexOf("CHILD_ESCAPED", StringComparison.Ordinal) >= 0)
            {
                return "FAIL: JobObject ActiveProcessLimit=1 did not block nested child process spawn";
            }
            var toRes = RunProcessDetailedAsync(GetSystemBinary("cmd.exe"), "/d /c \"for /L %i in (1,1,500000) do @cd .\"", 200, true).GetAwaiter().GetResult();
            if (toRes == null || !toRes.TimedOut)
            {
                return "FAIL: Native JobObject timeout termination did not trigger";
            }
            return "PASS: Native CreateProcessW (CREATE_NO_WINDOW + SW_HIDE + NUL stdin + ActiveProcessLimit=1 JobObject) verified";
        }

        public static async Task<string> RunHiddenProcessStdoutAsync(string exePath, string arguments, int timeoutMs)
        {
            if (string.IsNullOrWhiteSpace(exePath)) return "";
            var res = await RunProcessDetailedAsync(exePath, arguments, timeoutMs, false).ConfigureAwait(false);
            if (res == null || res.TimedOut || res.ExitCode != 0) return "";
            return res.StdOut ?? "";
        }

        public static Task<ProcessResult> RunHiddenProcessAsync(string exePath, string arguments, int timeoutMs)
        {
            if (string.IsNullOrWhiteSpace(exePath))
            {
                return Task.FromResult(new ProcessResult { ExitCode = -1, StdErr = "Executable not found" });
            }
            return RunProcessDetailedAsync(exePath, arguments, timeoutMs, false);
        }

        public static string FindInPath(string fileName)
        {
            // Check process PATH plus live User & Machine PATH so freshly installed CLIs (e.g. agy) are found immediately
            string combinedPath =
                (Environment.GetEnvironmentVariable("PATH") ?? "") + ";" +
                (Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? "") + ";" +
                (Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine) ?? "");

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawDir in combinedPath.Split(';'))
            {
                try
                {
                    string dir = (rawDir ?? "").Trim().Trim('"');
                    if (string.IsNullOrWhiteSpace(dir) || !seen.Add(dir)) continue;
                    string candidate = Path.Combine(dir, fileName);
                    if (File.Exists(candidate)) return candidate;
                }
                catch
                {
                    // Skip malformed PATH entries without aborting scan
                }
            }
            return null;
        }

        private static List<string> EnumerateFilesSafe(string rootDir, string pattern)
        {
            var result = new List<string>();
            var stack = new Stack<string>();
            stack.Push(rootDir);

            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                try
                {
                    result.AddRange(Directory.GetFiles(dir, pattern));
                }
                catch
                {
                }
                try
                {
                    foreach (var sub in Directory.GetDirectories(dir))
                    {
                        try
                        {
                            var attrs = File.GetAttributes(sub);
                            if ((attrs & FileAttributes.ReparsePoint) != 0) continue;
                            stack.Push(sub);
                        }
                        catch
                        {
                        }
                    }
                }
                catch
                {
                }
            }
            return result;
        }

        public static List<string> ReadTailLines(string path, int initialMaxBytes)
        {
            int window = Math.Max(4096, initialMaxBytes);
            const int hardCap = 4 * 1024 * 1024;

            while (true)
            {
                var lines = ReadTailLinesWindow(path, window);
                if (lines.Count > 0 || window >= hardCap) return lines;

                try
                {
                    var fi = new FileInfo(path);
                    if (!fi.Exists || fi.Length <= window) return lines;
                }
                catch
                {
                    return lines;
                }

                window = Math.Min(hardCap, window * 4);
            }
        }

        private static List<string> ReadTailLinesWindow(string path, int maxBytes)
        {
            var result = new List<string>();
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long len = fs.Length;
                    long start = Math.Max(0, len - maxBytes);
                    fs.Seek(start, SeekOrigin.Begin);
                    using (var sr = new StreamReader(fs, Encoding.UTF8, true))
                    {
                        if (start > 0) sr.ReadLine(); // drop partial first line
                        string line;
                        while ((line = sr.ReadLine()) != null)
                        {
                            if (!string.IsNullOrWhiteSpace(line)) result.Add(line);
                        }
                    }
                }
            }
            catch
            {
            }
            return result;
        }

        // String-aware balanced-brace extractor (resists CLI warning prefixes/suffixes containing '{' or '}')
        public static List<string> ExtractJsonObjects(string text)
        {
            var results = new List<string>();
            if (string.IsNullOrEmpty(text)) return results;

            int depth = 0;
            int start = -1;
            bool inString = false;
            bool escape = false;

            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (depth == 0)
                {
                    if (ch == '{')
                    {
                        start = i;
                        depth = 1;
                        inString = false;
                        escape = false;
                    }
                    continue;
                }

                if (inString)
                {
                    if (escape) escape = false;
                    else if (ch == '\\') escape = true;
                    else if (ch == '"') inString = false;
                }
                else
                {
                    if (ch == '"') inString = true;
                    else if (ch == '{') depth++;
                    else if (ch == '}')
                    {
                        depth--;
                        if (depth == 0 && start >= 0)
                        {
                            results.Add(text.Substring(start, i - start + 1));
                            start = -1;
                        }
                    }
                }
            }
            return results;
        }

        private static List<KeyValuePair<string, object>> EnumerateObjectOrArray(object obj)
        {
            var list = new List<KeyValuePair<string, object>>();
            if (obj == null) return list;

            var dict = obj as Dictionary<string, object>;
            if (dict != null)
            {
                foreach (var kv in dict)
                {
                    list.Add(kv);
                }
                return list;
            }

            var seq = obj as IEnumerable;
            if (seq != null && !(obj is string))
            {
                int idx = 0;
                foreach (var item in seq)
                {
                    list.Add(new KeyValuePair<string, object>(idx.ToString(CultureInfo.InvariantCulture), item));
                    idx++;
                }
            }
            return list;
        }

        private static int ParseRetryAfterSeconds(RetryConditionHeaderValue retryAfter, int minSeconds, int maxSeconds)
        {
            int sec = minSeconds;
            if (retryAfter != null)
            {
                if (retryAfter.Delta.HasValue)
                {
                    double s = retryAfter.Delta.Value.TotalSeconds;
                    if (!double.IsNaN(s) && !double.IsInfinity(s))
                    {
                        sec = (int)Math.Min(maxSeconds, Math.Max(minSeconds, s));
                    }
                }
                else if (retryAfter.Date.HasValue)
                {
                    double s = (retryAfter.Date.Value.ToUniversalTime() - DateTimeOffset.UtcNow).TotalSeconds;
                    if (!double.IsNaN(s) && !double.IsInfinity(s))
                    {
                        sec = (int)Math.Min(maxSeconds, Math.Max(minSeconds, s));
                    }
                }
            }
            return Math.Min(maxSeconds, Math.Max(minSeconds, sec));
        }

        private static DateTime? ParseFlexibleResetUtc(Dictionary<string, object> dict, string k1, string k2, string k3)
        {
            string[] keys = new string[] { k1, k2, k3 };
            foreach (var k in keys)
            {
                if (string.IsNullOrEmpty(k)) continue;
                object raw = GetObj(dict, k);
                if (raw == null) continue;

                string str = raw as string;
                if (!string.IsNullOrEmpty(str))
                {
                    var iso = ParseIsoDate(str);
                    if (iso.HasValue) return iso;
                }

                double? num = GetDouble(dict, k);
                if (num.HasValue && num.Value > 1000000000)
                {
                    var unix = UnixTimeToUtc(num.Value);
                    if (unix.HasValue) return unix;
                }
            }
            return null;
        }

        private static string StripAnsi(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return AnsiRegex.Replace(s, "");
        }

        private static string ShortenAntigravityGroup(string desc, string id)
        {
            string combined = (desc ?? "") + " " + (id ?? "");
            if (combined.IndexOf("gemini", StringComparison.OrdinalIgnoreCase) >= 0) return "Gemini";
            if (combined.IndexOf("claude", StringComparison.OrdinalIgnoreCase) >= 0 ||
                combined.IndexOf("3p", StringComparison.OrdinalIgnoreCase) >= 0 ||
                combined.IndexOf("third", StringComparison.OrdinalIgnoreCase) >= 0) return "3P / Claude";

            string s = !string.IsNullOrWhiteSpace(desc) ? desc.Trim() : (id ?? "Model").Trim();
            if (s.Length > 12) return s.Substring(0, 12).Trim();
            return s;
        }

        private static string GuessBucketWindowLabel(string bucketId, int index, DateTime? resetUtc)
        {
            string id = (bucketId ?? "").ToLowerInvariant();
            if (id.Contains("5h") || id.Contains("hour") || id.Contains("short")) return "5h";
            if (id.Contains("week") || id.Contains("7d") || id.Contains("long")) return "7d";
            if (id.Contains("day") || id.Contains("24h")) return "24h";
            if (resetUtc.HasValue && resetUtc.Value.Year > 2000)
            {
                double hours = (resetUtc.Value - DateTime.UtcNow).TotalHours;
                if (hours > 24) return "7d";
                if (hours > 0) return "5h";
            }
            return index == 0 ? "5h" : (index == 1 ? "7d" : "");
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object val;
            if (d.TryGetValue(key, out val)) return val as Dictionary<string, object>;
            return null;
        }

        private static object GetObj(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object val;
            return d.TryGetValue(key, out val) ? val : null;
        }

        private static string GetString(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object val;
            if (d.TryGetValue(key, out val) && val != null) return val.ToString();
            return null;
        }

        public static double? GetDouble(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object val;
            if (!d.TryGetValue(key, out val) || val == null) return null;

            double res;
            if (val is double) res = (double)val;
            else if (val is float) res = (double)(float)val;
            else if (val is int) res = (double)(int)val;
            else if (val is long) res = (double)(long)val;
            else if (val is decimal) res = (double)(decimal)val;
            else
            {
                if (!double.TryParse(val.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out res))
                {
                    return null;
                }
            }

            if (double.IsNaN(res) || double.IsInfinity(res)) return null;
            return res;
        }

        private static DateTime? ParseIsoDate(string iso)
        {
            if (string.IsNullOrWhiteSpace(iso)) return null;
            DateTime dt;
            if (DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt))
            {
                return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
            }
            return null;
        }

        public static DateTime? UnixTimeToUtc(double unixValue)
        {
            if (double.IsNaN(unixValue) || double.IsInfinity(unixValue)) return null;
            double secs = unixValue;
            // Heuristic: values > 1e11 are Unix milliseconds (valid dates after year 5138 in seconds)
            if (Math.Abs(secs) > 1e11)
            {
                secs = secs / 1000.0;
            }
            if (secs < -62135596800.0 || secs > 253402300799.0) return null;
            try
            {
                var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                return epoch.AddSeconds(secs);
            }
            catch
            {
                return null;
            }
        }

        private static double Clamp100(double v)
        {
            if (double.IsNaN(v) || v < 0) return 0;
            if (v > 100) return 100;
            return v;
        }

        private static string Capitalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.Length == 1) return s.ToUpperInvariant();
            return char.ToUpperInvariant(s[0]) + s.Substring(1).ToLowerInvariant();
        }

        public static string FormatCompactTokens(long tokens)
        {
            if (tokens < 0) tokens = 0;
            if (tokens >= 999950) return string.Format(CultureInfo.InvariantCulture, "{0:0.0}M", tokens / 1000000.0);
            if (tokens >= 1000) return string.Format(CultureInfo.InvariantCulture, "{0:0.0}k", tokens / 1000.0);
            return tokens.ToString(CultureInfo.InvariantCulture);
        }

        private static string FormatAge(DateTime utc)
        {
            var span = DateTime.UtcNow - utc;
            if (span.TotalMinutes < 2) return L.T("just now", "gerade eben");
            if (span.TotalHours < 1) return L.F("{0}m ago", "vor {0}m", (int)span.TotalMinutes);
            if (span.TotalDays < 1) return L.F("{0}h ago", "vor {0}h", (int)span.TotalHours);
            return L.F("{0}d ago", "vor {0}d", (int)span.TotalDays);
        }

        private static string FirstLine(string s, int maxLen)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            string first = s.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0].Trim();
            return TextHelpers.TruncateSafe(first, maxLen, "...");
        }
    }
}
