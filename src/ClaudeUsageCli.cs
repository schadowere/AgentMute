using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AIOverseer
{
    public enum ClaudeUsageState
    {
        NotChecked,
        Ok,
        Stale,
        CliMissing,
        NotSignedIn,
        NoPlanLimits,
        CliTooOld,
        Timeout,
        Unavailable,
        FormatUnknown
    }

    public class ClaudeUsageResult
    {
        public ClaudeUsageState State { get; set; }
        /// <summary>Last good values. LastUpdatedUtc is the time Anthropic delivered them, not the time of this check.</summary>
        public ProviderQuota Quota { get; set; }

        public bool NeedsSignIn
        {
            get { return State == ClaudeUsageState.NotSignedIn || State == ClaudeUsageState.NoPlanLimits; }
        }

        public string Problem
        {
            get { return ClaudeUsageCli.DescribeProblem(State); }
        }
    }

    public class ClaudeLoginStatus
    {
        public bool Known { get; set; }
        public bool LoggedIn { get; set; }
        public string Method { get; set; }
        public DateTime? ExpiresUtc { get; set; }

        public bool HasPlanLogin
        {
            get { return LoggedIn && string.Equals(Method, "claude.ai", StringComparison.OrdinalIgnoreCase); }
        }
    }

    /// <summary>
    /// Reads the Claude 5h/7d limits by running the user's own, unmodified Claude Code with its built-in /usage command.
    /// Claude Code keeps and renews its login itself. AIOverseer never opens the login file and never handles a token.
    /// </summary>
    public static class ClaudeUsageCli
    {
        // Generous on purpose: killing Claude Code while it renews its login could lose the renewed login.
        private const int UsageTimeoutMs = 60000;
        private const int LoginStatusTimeoutMs = 10000;

        private const double BackgroundIntervalSeconds = 14.5 * 60;
        private const double RetryIntervalSeconds = 4.5 * 60;
        private const double ManualIntervalSeconds = 60;
        // Claude Code silently answers from its last snapshot when Anthropic is unreachable.
        private const double SnapshotToleranceMinutes = 5;

        private const string UsageArguments =
            "-p \"/usage\" --output-format json --no-session-persistence --strict-mcp-config --setting-sources \"\" " +
            "--settings \"{\\\"disableAllHooks\\\":true,\\\"remoteControlAtStartup\\\":false}\" --tools \"\"";

        private static readonly Regex LimitLine = new Regex(
            @"^\s*Current (session|week)(?:\s*\(([^)]*)\))?\s*:\s*(\d{1,3}(?:\.\d+)?)\s*%\s*used\b(.*)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex ResetPart = new Regex(
            @"\bresets\s+(?:([A-Za-z]{3,9})\s+(\d{1,2})(?:,\s*(\d{4}))?(?:,|\s+at)?\s+)?(\d{1,2})(?::(\d{2}))?\s*(am|pm)?\s*\(([^)]+)\)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly string[] MonthPrefixes = new string[]
        {
            "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"
        };

        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        private static readonly object StateLock = new object();
        private static ClaudeUsageState _state = ClaudeUsageState.NotChecked;
        private static ProviderQuota _lastGood;
        private static DateTime _lastCheckUtc = DateTime.MinValue;
        private static double _lastDurationSeconds;
        private static string _unsupportedCliKey;

        private static ClaudeLoginStatus _loginStatus;
        private static DateTime _loginStatusUtc = DateTime.MinValue;

        // ====================================================================
        // CHECK
        // ====================================================================

        public static async Task<ClaudeUsageResult> GetAsync(bool force)
        {
            await Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                ClaudeUsageState state;
                DateTime lastCheck;
                lock (StateLock)
                {
                    state = _state;
                    lastCheck = _lastCheckUtc;
                }
                if (!IsCheckDue(state, lastCheck, GetLoginFileWriteUtc(), force, DateTime.UtcNow))
                {
                    return CurrentResult();
                }

                var sw = Stopwatch.StartNew();
                ProviderQuota quota = null;
                try
                {
                    var checkedNow = await CheckAsync().ConfigureAwait(false);
                    state = checkedNow.State;
                    quota = checkedNow.Quota;
                }
                catch
                {
                    state = ClaudeUsageState.Unavailable;
                }

                lock (StateLock)
                {
                    _state = state;
                    if (quota != null) _lastGood = quota;
                    _lastCheckUtc = DateTime.UtcNow;
                    _lastDurationSeconds = sw.Elapsed.TotalSeconds;
                }
                return CurrentResult();
            }
            finally
            {
                Gate.Release();
            }
        }

        private static ClaudeUsageResult CurrentResult()
        {
            lock (StateLock)
            {
                return new ClaudeUsageResult
                {
                    State = _state,
                    Quota = _lastGood != null ? _lastGood.DeepClone() : null
                };
            }
        }

        /// <summary>
        /// Background: every 15 minutes, after a failure every 5. Manual refresh: at most once a minute.
        /// A login file written after the last check means the user just signed in, so check right away.
        /// </summary>
        public static bool IsCheckDue(ClaudeUsageState state, DateTime lastCheckUtc, DateTime loginFileWriteUtc, bool force, DateTime nowUtc)
        {
            if (state == ClaudeUsageState.NotChecked || lastCheckUtc == DateTime.MinValue) return true;
            if (loginFileWriteUtc > lastCheckUtc) return true;
            double seconds = (nowUtc - lastCheckUtc).TotalSeconds;
            if (seconds < 0) return true;
            if (force) return seconds >= ManualIntervalSeconds;
            return seconds >= (state == ClaudeUsageState.Ok ? BackgroundIntervalSeconds : RetryIntervalSeconds);
        }

        private static async Task<ClaudeUsageResult> CheckAsync()
        {
            var result = new ClaudeUsageResult();
            string cli = QuotaService.FindClaudeCliPath();
            if (string.IsNullOrEmpty(cli))
            {
                result.State = ClaudeUsageState.CliMissing;
                return result;
            }

            string cliKey = BuildCliKey(cli);
            if (string.Equals(cliKey, _unsupportedCliKey, StringComparison.OrdinalIgnoreCase))
            {
                result.State = ClaudeUsageState.CliTooOld;
                return result;
            }

            DateTime startUtc = DateTime.UtcNow;
            var run = await QuotaService.RunHiddenProcessAsync(cli, UsageArguments, UsageTimeoutMs, BuildRunOptions()).ConfigureAwait(false);

            ProviderQuota quota;
            result.State = Classify(run.StdOut, run.StdErr, run.TimedOut, DateTime.UtcNow, out quota);
            if (result.State == ClaudeUsageState.CliTooOld)
            {
                // Never repeat a call that this version may have sent to the model as a normal prompt.
                _unsupportedCliKey = cliKey;
                return result;
            }

            if (quota != null)
            {
                DateTime? fetchedUtc = ReadSnapshotUtc();
                if (fetchedUtc.HasValue && fetchedUtc.Value < quota.LastUpdatedUtc) quota.LastUpdatedUtc = fetchedUtc.Value;
                if (quota.LastUpdatedUtc < startUtc.AddMinutes(-SnapshotToleranceMinutes)) result.State = ClaudeUsageState.Stale;
                quota.SourceDetail = L.F("Claude Code /usage · as of {0}", "Claude Code /usage · Stand {0}",
                    quota.LastUpdatedUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture));
                result.Quota = quota;
            }

            if (result.State == ClaudeUsageState.Unavailable || result.State == ClaudeUsageState.Stale)
            {
                var login = await QueryLoginStatusAsync(cli).ConfigureAwait(false);
                if (login.Known && !login.LoggedIn) result.State = ClaudeUsageState.NotSignedIn;
                else if (login.Known && !login.HasPlanLogin) result.State = ClaudeUsageState.NoPlanLimits;
            }
            return result;
        }

        private static string BuildCliKey(string cliPath)
        {
            try { return cliPath + "|" + File.GetLastWriteTimeUtc(cliPath).Ticks.ToString(CultureInfo.InvariantCulture); }
            catch { return cliPath; }
        }

        private static QuotaService.ProcessRunOptions BuildRunOptions()
        {
            var opt = new QuotaService.ProcessRunOptions();
            // Own empty folder, so no project settings, CLAUDE.md or MCP servers are picked up.
            string dir = Path.Combine(ConfigManager.AppDataDirectory, "claude-probe");
            try
            {
                Directory.CreateDirectory(dir);
                opt.WorkingDirectory = dir;
            }
            catch
            {
            }
            // Inherited session variables or API keys would switch Claude Code away from the user's plan login.
            // This also drops CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC, with which /usage only repeats old values.
            opt.RemoveEnvPrefixes = new string[] { "CLAUDE", "ANTHROPIC" };
            opt.KeepEnv = new string[] { "CLAUDE_CONFIG_DIR", "CLAUDE_CODE_GIT_BASH_PATH" };
            opt.SetEnv = new Dictionary<string, string>
            {
                { "TZ", "UTC" },
                { "DISABLE_AUTOUPDATER", "1" }
            };
            // If AIOverseer quits meanwhile, let Claude Code finish (it may be saving a renewed login).
            opt.SurviveParentExit = true;
            return opt;
        }

        private static DateTime GetLoginFileWriteUtc()
        {
            try
            {
                string path = QuotaService.GetClaudeCredentialsPath();
                return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            }
            catch
            {
                return DateTime.MinValue;
            }
        }

        /// <summary>When Claude Code last really received limits from Anthropic (only this timestamp is used).</summary>
        private static DateTime? ReadSnapshotUtc()
        {
            try
            {
                string custom = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
                string dir = !string.IsNullOrWhiteSpace(custom) && Directory.Exists(custom.Trim())
                    ? custom.Trim()
                    : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string path = Path.Combine(dir, ".claude.json");
                if (!File.Exists(path)) return null;
                return ParseSnapshotUtc(ConfigManager.ReadAllTextShared(path));
            }
            catch
            {
                return null;
            }
        }

        public static DateTime? ParseSnapshotUtc(string json)
        {
            var root = ParseObject(json);
            object raw;
            if (root == null || !root.TryGetValue("cachedUsageUtilization", out raw)) return null;
            double? ms = QuotaService.GetDouble(raw as Dictionary<string, object>, "fetchedAtMs");
            return ms.HasValue && ms.Value > 0 ? QuotaService.UnixTimeToUtc(ms.Value) : null;
        }

        // ====================================================================
        // PARSER
        // ====================================================================

        public static ClaudeUsageState Classify(string stdOut, string stdErr, bool timedOut, DateTime nowUtc, out ProviderQuota quota)
        {
            quota = null;
            if (timedOut) return ClaudeUsageState.Timeout;
            if ((stdErr ?? "").IndexOf("unknown option", StringComparison.OrdinalIgnoreCase) >= 0) return ClaudeUsageState.CliTooOld;

            var root = ParseObject(stdOut);
            object resultObj;
            if (root == null || !root.TryGetValue("result", out resultObj)) return ClaudeUsageState.Unavailable;

            if ((QuotaService.GetDouble(root, "total_cost_usd") ?? 0) > 0) return ClaudeUsageState.CliTooOld;

            string text = CutLimitsSection(resultObj as string);
            quota = ParseUsageText(text, nowUtc);
            if (quota != null) return ClaudeUsageState.Ok;
            if ((QuotaService.GetDouble(root, "num_turns") ?? 0) > 0) return ClaudeUsageState.CliTooOld;
            return text.IndexOf("% used", StringComparison.OrdinalIgnoreCase) >= 0
                ? ClaudeUsageState.FormatUnknown
                : ClaudeUsageState.Unavailable;
        }

        // Everything after this heading is a local usage breakdown with unrelated percentages.
        private static string CutLimitsSection(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int cut = text.IndexOf("What's contributing", StringComparison.OrdinalIgnoreCase);
            return cut >= 0 ? text.Substring(0, cut) : text;
        }

        /// <summary>Strict: returns null instead of guessing when neither the 5h nor the 7d line is recognised.</summary>
        public static ProviderQuota ParseUsageText(string text, DateTime nowUtc)
        {
            QuotaWindow five = null;
            QuotaWindow seven = null;
            var scoped = new List<QuotaWindow>();

            foreach (var line in CutLimitsSection(text).Split('\n'))
            {
                var m = LimitLine.Match(line.TrimEnd('\r'));
                if (!m.Success) continue;

                double used;
                if (!double.TryParse(m.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out used)) continue;
                used = Math.Max(0, Math.Min(100, used));
                var win = new QuotaWindow
                {
                    UsedPercent = used,
                    RemainingPercent = 100 - used,
                    ResetsAtUtc = ParseResetUtc(m.Groups[4].Value, nowUtc)
                };

                string scope = m.Groups[2].Value.Trim();
                if (string.Equals(m.Groups[1].Value, "session", StringComparison.OrdinalIgnoreCase))
                {
                    if (five != null) continue;
                    win.Label = "5h";
                    five = win;
                }
                else if (scope.Length == 0 || string.Equals(scope, "all models", StringComparison.OrdinalIgnoreCase))
                {
                    if (seven != null) continue;
                    win.Label = "7d";
                    seven = win;
                }
                else
                {
                    if (scope.EndsWith(" only", StringComparison.OrdinalIgnoreCase)) scope = scope.Substring(0, scope.Length - 5).Trim();
                    win.Label = TextHelpers.TruncateSafe(scope, 24, "…") + " 7d";
                    scoped.Add(win);
                }
            }

            if (five == null && seven == null) return null;

            var windows = new List<QuotaWindow>();
            if (five != null) windows.Add(five);
            if (seven != null) windows.Add(seven);
            windows.AddRange(scoped);

            return new ProviderQuota
            {
                ProviderId = "claude",
                Status = QuotaStatus.Live,
                SourceTag = L.LiveTag,
                Primary = five ?? seven,
                Secondary = five != null ? seven : null,
                AllWindows = windows,
                Headline = string.Format("{0:0}% frei", (five ?? seven).RemainingPercent),
                LastUpdatedUtc = nowUtc
            };
        }

        /// <summary>
        /// "resets Dec 29, 2:30pm (UTC)", "resets Jan 3, 2027, 10am (UTC)" or "resets 2:30pm (UTC)".
        /// Claude Code runs with TZ=UTC here. Any other zone yields null (no countdown) rather than a wrong time.
        /// </summary>
        public static DateTime? ParseResetUtc(string text, DateTime nowUtc)
        {
            var m = ResetPart.Match(text ?? "");
            if (!m.Success) return null;

            string zone = m.Groups[7].Value.Trim();
            if (!string.Equals(zone, "UTC", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(zone, "Etc/UTC", StringComparison.OrdinalIgnoreCase)) return null;

            int hour = int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
            int minute = m.Groups[5].Success ? int.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture) : 0;
            if (m.Groups[6].Success)
            {
                if (hour < 1 || hour > 12) return null;
                hour = hour % 12;
                if (string.Equals(m.Groups[6].Value, "pm", StringComparison.OrdinalIgnoreCase)) hour += 12;
            }
            if (hour > 23 || minute > 59) return null;

            if (!m.Groups[1].Success)
            {
                var today = new DateTime(nowUtc.Year, nowUtc.Month, nowUtc.Day, hour, minute, 0, DateTimeKind.Utc);
                return today < nowUtc ? today.AddDays(1) : today;
            }

            int month = Array.IndexOf(MonthPrefixes, m.Groups[1].Value.Substring(0, 3).ToLowerInvariant()) + 1;
            int day = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            if (month < 1) return null;
            if (m.Groups[3].Success)
            {
                return BuildUtc(int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), month, day, hour, minute);
            }

            // No year given: take the one closest to now (matters around New Year)
            DateTime? best = null;
            for (int year = nowUtc.Year - 1; year <= nowUtc.Year + 1; year++)
            {
                var candidate = BuildUtc(year, month, day, hour, minute);
                if (!candidate.HasValue) continue;
                if (!best.HasValue || (candidate.Value - nowUtc).Duration() < (best.Value - nowUtc).Duration()) best = candidate;
            }
            return best;
        }

        private static DateTime? BuildUtc(int year, int month, int day, int hour, int minute)
        {
            if (year < 2000 || year > 9998 || day < 1 || day > DateTime.DaysInMonth(year, month)) return null;
            return new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Utc);
        }

        // ====================================================================
        // LOGIN STATUS & DIAGNOSTICS
        // ====================================================================

        /// <summary>Asks Claude Code itself (`claude auth status`). Cached for a minute, or until the login file changes.</summary>
        public static ClaudeLoginStatus GetLoginStatus()
        {
            DateTime loginWrite = GetLoginFileWriteUtc();
            lock (StateLock)
            {
                double age = (DateTime.UtcNow - _loginStatusUtc).TotalSeconds;
                if (_loginStatus != null && age >= 0 && age < 60 && loginWrite <= _loginStatusUtc) return _loginStatus;
            }
            string cli = QuotaService.FindClaudeCliPath();
            if (string.IsNullOrEmpty(cli)) return new ClaudeLoginStatus();
            return QueryLoginStatusAsync(cli).GetAwaiter().GetResult();
        }

        private static async Task<ClaudeLoginStatus> QueryLoginStatusAsync(string cli)
        {
            var run = await QuotaService.RunHiddenProcessAsync(cli, "auth status --json", LoginStatusTimeoutMs, BuildRunOptions()).ConfigureAwait(false);
            var status = ParseLoginStatus(run.StdOut);
            lock (StateLock)
            {
                _loginStatus = status;
                _loginStatusUtc = DateTime.UtcNow;
            }
            return status;
        }

        public static ClaudeLoginStatus ParseLoginStatus(string json)
        {
            var status = new ClaudeLoginStatus();
            var root = ParseObject(json);
            object loggedIn;
            if (root == null || !root.TryGetValue("loggedIn", out loggedIn) || !(loggedIn is bool)) return status;

            status.Known = true;
            status.LoggedIn = (bool)loggedIn;
            object val;
            if (root.TryGetValue("authMethod", out val)) status.Method = val as string;
            DateTime expires;
            if (root.TryGetValue("loginExpiresAt", out val) && val is string &&
                DateTime.TryParse((string)val, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out expires))
            {
                status.ExpiresUtc = expires;
            }
            return status;
        }

        public static string DescribeLogin(ClaudeLoginStatus login)
        {
            if (login == null || !login.Known) return "Unknown";
            if (!login.LoggedIn) return "Signed out";
            string text = login.HasPlanLogin ? "Signed in" : "Signed in without a Claude plan (" + (login.Method ?? "?") + ")";
            if (login.ExpiresUtc.HasValue)
            {
                text += ", valid until " + login.ExpiresUtc.Value.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            return text;
        }

        public static string DescribeLastCheck()
        {
            lock (StateLock)
            {
                if (_state == ClaudeUsageState.NotChecked) return "Not checked yet";
                return string.Format(CultureInfo.InvariantCulture, "{0} (checked {1:HH:mm}, {2:0.0} s)",
                    _state == ClaudeUsageState.Ok ? "OK" : (_state + ": " + DescribeProblem(_state)),
                    _lastCheckUtc.ToLocalTime(), _lastDurationSeconds);
            }
        }

        public static string DescribeProblem(ClaudeUsageState state)
        {
            switch (state)
            {
                case ClaudeUsageState.Stale: return L.T("No new values from Anthropic", "Keine neuen Werte von Anthropic");
                case ClaudeUsageState.CliMissing: return L.T("Claude Code not installed", "Claude Code nicht gefunden");
                case ClaudeUsageState.NotSignedIn: return L.T("Claude is signed out", "Claude ist abgemeldet");
                case ClaudeUsageState.NoPlanLimits: return L.T("Login has no Claude plan", "Login ohne Claude-Abo");
                case ClaudeUsageState.CliTooOld: return L.T("Claude Code too old (claude update)", "Claude Code zu alt (claude update)");
                case ClaudeUsageState.Timeout: return L.T("Claude Code did not respond", "Claude Code antwortet nicht");
                case ClaudeUsageState.Unavailable: return L.T("Claude Code returned no limits", "Claude Code liefert keine Limits");
                case ClaudeUsageState.FormatUnknown: return L.T("Unknown Claude format, update AIOverseer", "Claude-Format unbekannt, AIOverseer updaten");
                default: return null;
            }
        }

        private static Dictionary<string, object> ParseObject(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var ser = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024, RecursionLimit = 256 };
                return ser.DeserializeObject(json.Trim()) as Dictionary<string, object>;
            }
            catch
            {
                return null;
            }
        }
    }
}
