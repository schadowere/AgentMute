using System;
using System.Collections.Generic;
using System.Globalization;

namespace AIOverseer
{
    public static class TextHelpers
    {
        public static string FirstGrapheme(string text, string fallback)
        {
            if (string.IsNullOrWhiteSpace(text)) return fallback;
            string trimmed = text.Trim();
            try
            {
                string elem = StringInfo.GetNextTextElement(trimmed, 0);
                return string.IsNullOrEmpty(elem) ? fallback : elem;
            }
            catch
            {
                return fallback;
            }
        }

        public static string TruncateSafe(string text, int maxChars, string suffix)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (text.Length <= maxChars) return text;
            string sfx = suffix ?? "";
            int target = Math.Max(0, maxChars - sfx.Length);
            if (target <= 0) return sfx.Length <= maxChars ? sfx : "";

            int cut = target;
            if (cut > 0 && cut < text.Length && char.IsHighSurrogate(text[cut - 1]))
            {
                cut--;
            }
            return text.Substring(0, cut) + sfx;
        }
    }

    public class TrackedAppProfile
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public string ShortBadge { get; set; }
        public string BrandIcon { get; set; } // "claude", "antigravity", "codex", "cursor", "windsurf", "vscode", "terminal", ""
        public string AccentHex { get; set; }
        public List<string> ProcessNames { get; set; }
        public List<string> PathKeywords { get; set; }
        public List<string> WindowKeywords { get; set; }
        public bool DesiredMuted { get; set; }
        public bool StickyMute { get; set; }
        public bool ShowOwnTrayIcon { get; set; }
        public string QuotaProvider { get; set; } // "claude", "antigravity", "codex", "custom", "none"
        public string DashboardUrl { get; set; }
        public string CustomQuotaCommand { get; set; }
        public bool IsBuiltIn { get; set; }

        public TrackedAppProfile()
        {
            ProcessNames = new List<string>();
            PathKeywords = new List<string>();
            WindowKeywords = new List<string>();
            StickyMute = true;
            QuotaProvider = "none";
        }

        public TrackedAppProfile DeepClone()
        {
            return new TrackedAppProfile
            {
                Id = Id,
                DisplayName = DisplayName,
                ShortBadge = ShortBadge,
                BrandIcon = BrandIcon,
                AccentHex = AccentHex,
                ProcessNames = ProcessNames != null ? new List<string>(ProcessNames) : new List<string>(),
                PathKeywords = PathKeywords != null ? new List<string>(PathKeywords) : new List<string>(),
                WindowKeywords = WindowKeywords != null ? new List<string>(WindowKeywords) : new List<string>(),
                DesiredMuted = DesiredMuted,
                StickyMute = StickyMute,
                ShowOwnTrayIcon = ShowOwnTrayIcon,
                QuotaProvider = QuotaProvider,
                DashboardUrl = DashboardUrl,
                CustomQuotaCommand = CustomQuotaCommand,
                IsBuiltIn = IsBuiltIn
            };
        }
    }

    public class AppConfig
    {
        public int Version { get; set; }
        public bool StartWithWindows { get; set; }
        public bool StickyMuteGlobal { get; set; }
        public bool LiveQuotaFetchEnabled { get; set; }
        public int QuotaRefreshMinutes { get; set; }
        public bool ShowOtherAudioApps { get; set; }
        public bool ShowTaskbarStrip { get; set; }
        public int TaskbarStripOffsetX { get; set; }
        public bool CallAutoMuteEnabled { get; set; }
        public bool CallMuteAnyMicApp { get; set; }
        public bool AgentStatusEnabled { get; set; }
        public bool DoneChimeEnabled { get; set; }
        public bool GlobalHotkeyEnabled { get; set; }
        public string GlobalHotkeySpec { get; set; } // e.g. "Ctrl+Alt+M"
        public bool PinTipShown { get; set; }
        public bool FirstRunCompleted { get; set; }
        public string Language { get; set; } // "auto", "en", "de"
        public bool AllowCustomQuotaCommands { get; set; }
        public string UpdateManifestUrl { get; set; } // static JSON manifest URL for commercial updates
        public string UpdateRepoSlug { get; set; } // optional self-hosted "owner/repo" for GitHub release update check
        public string SyncMode { get; set; } // "off", "git", "folder"
        public string SyncGitRepoUrl { get; set; }
        public string SyncFolderPath { get; set; }
        public bool SyncIncludeWipCode { get; set; }
        public bool SyncEncryptEnabled { get; set; }
        public int SyncRetentionCount { get; set; }
        public int SyncPollMinutes { get; set; }
        public List<TrackedAppProfile> Apps { get; set; }

        public AppConfig()
        {
            Version = 6;
            StartWithWindows = false;
            StickyMuteGlobal = true;
            LiveQuotaFetchEnabled = false; // Privacy-first opt-in for new installs (existing v1-v4 configs preserve user's setting)
            QuotaRefreshMinutes = 5;
            ShowOtherAudioApps = true;
            ShowTaskbarStrip = true;
            TaskbarStripOffsetX = 0;
            CallAutoMuteEnabled = true;
            CallMuteAnyMicApp = false;
            AgentStatusEnabled = true;
            DoneChimeEnabled = false;
            GlobalHotkeyEnabled = true;
            GlobalHotkeySpec = "Ctrl+Alt+M";
            PinTipShown = false;
            FirstRunCompleted = false;
            Language = "auto";
            AllowCustomQuotaCommands = false;
            UpdateManifestUrl = UpdateService.DefaultManifestUrl;
            UpdateRepoSlug = UpdateService.DefaultRepoSlug;
            SyncMode = "off";
            SyncGitRepoUrl = "";
            SyncFolderPath = "";
            SyncIncludeWipCode = true;
            SyncEncryptEnabled = false;
            SyncRetentionCount = 25;
            SyncPollMinutes = 3;
            Apps = new List<TrackedAppProfile>();
        }

        public AppConfig DeepClone()
        {
            var copy = new AppConfig
            {
                Version = Version,
                StartWithWindows = StartWithWindows,
                StickyMuteGlobal = StickyMuteGlobal,
                LiveQuotaFetchEnabled = LiveQuotaFetchEnabled,
                QuotaRefreshMinutes = QuotaRefreshMinutes,
                ShowOtherAudioApps = ShowOtherAudioApps,
                ShowTaskbarStrip = ShowTaskbarStrip,
                TaskbarStripOffsetX = TaskbarStripOffsetX,
                CallAutoMuteEnabled = CallAutoMuteEnabled,
                CallMuteAnyMicApp = CallMuteAnyMicApp,
                AgentStatusEnabled = AgentStatusEnabled,
                DoneChimeEnabled = DoneChimeEnabled,
                GlobalHotkeyEnabled = GlobalHotkeyEnabled,
                GlobalHotkeySpec = GlobalHotkeySpec,
                PinTipShown = PinTipShown,
                FirstRunCompleted = FirstRunCompleted,
                Language = Language,
                AllowCustomQuotaCommands = AllowCustomQuotaCommands,
                UpdateManifestUrl = UpdateManifestUrl,
                UpdateRepoSlug = UpdateRepoSlug,
                SyncMode = SyncMode,
                SyncGitRepoUrl = SyncGitRepoUrl,
                SyncFolderPath = SyncFolderPath,
                SyncIncludeWipCode = SyncIncludeWipCode,
                SyncEncryptEnabled = SyncEncryptEnabled,
                SyncRetentionCount = SyncRetentionCount,
                SyncPollMinutes = SyncPollMinutes,
                Apps = new List<TrackedAppProfile>()
            };
            if (Apps != null)
            {
                foreach (var a in Apps)
                {
                    if (a != null) copy.Apps.Add(a.DeepClone());
                }
            }
            return copy;
        }
    }

    public class AudioSessionInfo
    {
        public string DeviceId { get; set; }
        public string DeviceName { get; set; }
        public string SessionInstanceId { get; set; }
        public string SessionIdentifier { get; set; }
        public string DisplayName { get; set; }
        public int ProcessId { get; set; }
        public string ProcessName { get; set; }
        public string ExePath { get; set; }
        public string WindowTitle { get; set; }
        public List<string> AncestorProcessNames { get; set; }
        public List<string> AncestorExePaths { get; set; }
        public bool IsSystemSounds { get; set; }
        public bool IsActive { get; set; }
        public bool IsMuted { get; set; }
        public float Volume { get; set; }
        public float PeakLevel { get; set; }

        public AudioSessionInfo()
        {
            AncestorProcessNames = new List<string>();
            AncestorExePaths = new List<string>();
        }
    }

    public class AppAudioState
    {
        public string AppId { get; set; }
        public bool IsProcessRunning { get; set; }
        public bool HasAudioSession { get; set; }
        public bool IsAnySessionActive { get; set; }
        public bool IsMuted { get; set; }
        public bool StickyArmed { get; set; }
        public float Volume { get; set; }
        public float PeakLevel { get; set; }
        public int SessionCount { get; set; }
        public List<string> MatchedProcesses { get; set; }

        public AppAudioState()
        {
            Volume = 1.0f;
            MatchedProcesses = new List<string>();
        }
    }

    public enum QuotaStatus
    {
        Loading,
        Live,
        Local,
        Cached,
        RateLimited,
        NotConfigured,
        Error
    }

    public class QuotaWindow
    {
        public string Label { get; set; }
        public double UsedPercent { get; set; }
        public double RemainingPercent { get; set; }
        public DateTime? ResetsAtUtc { get; set; }
        public string Detail { get; set; }

        public QuotaWindow DeepClone()
        {
            return new QuotaWindow
            {
                Label = Label,
                UsedPercent = UsedPercent,
                RemainingPercent = RemainingPercent,
                ResetsAtUtc = ResetsAtUtc,
                Detail = Detail
            };
        }

        public string FormatResetCountdown()
        {
            if (!ResetsAtUtc.HasValue) return "";
            var dt = ResetsAtUtc.Value;
            if (dt.Kind == DateTimeKind.Local)
            {
                dt = dt.ToUniversalTime();
            }
            if (dt.Year < 2000) return L.T("unused", "unbenutzt");

            var diff = dt - DateTime.UtcNow;
            if (diff.TotalSeconds <= 0) return L.T("resetting now", "jetzt reset");

            int totalMins = Math.Max(1, (int)Math.Ceiling(diff.TotalMinutes));
            if (totalMins >= 36 * 60)
            {
                int days = totalMins / (24 * 60);
                int hours = (totalMins % (24 * 60)) / 60;
                return string.Format("Reset {0}d {1}h", days, hours);
            }
            if (totalMins >= 60)
            {
                int hours = totalMins / 60;
                int mins = totalMins % 60;
                return string.Format("Reset {0}h {1}m", hours, mins);
            }
            return string.Format("Reset {0}m", totalMins);
        }
    }

    public class ProviderQuota
    {
        public string ProviderId { get; set; }
        public QuotaStatus Status { get; set; }
        public string SourceTag { get; set; }
        public string PlanName { get; set; }
        public QuotaWindow Primary { get; set; }
        public QuotaWindow Secondary { get; set; }
        public List<QuotaWindow> AllWindows { get; set; }
        public string Headline { get; set; }
        public string Footnote { get; set; }
        public string StripTopText { get; set; }
        public string StripBottomText { get; set; }
        public string SourceDetail { get; set; }
        public DateTime LastUpdatedUtc { get; set; }
        public DateTime? NextRetryUtc { get; set; }
        /// <summary>True only when the provider confirmed that the user is signed out.</summary>
        public bool NeedsSignIn { get; set; }

        public ProviderQuota()
        {
            Status = QuotaStatus.Loading;
            AllWindows = new List<QuotaWindow>();
            LastUpdatedUtc = DateTime.MinValue;
        }

        public ProviderQuota DeepClone()
        {
            var copy = new ProviderQuota
            {
                ProviderId = ProviderId,
                Status = Status,
                SourceTag = SourceTag,
                PlanName = PlanName,
                Primary = Primary != null ? Primary.DeepClone() : null,
                Secondary = Secondary != null ? Secondary.DeepClone() : null,
                AllWindows = new List<QuotaWindow>(),
                Headline = Headline,
                Footnote = Footnote,
                StripTopText = StripTopText,
                StripBottomText = StripBottomText,
                SourceDetail = SourceDetail,
                LastUpdatedUtc = LastUpdatedUtc,
                NextRetryUtc = NextRetryUtc,
                NeedsSignIn = NeedsSignIn
            };
            if (AllWindows != null)
            {
                foreach (var w in AllWindows)
                {
                    if (w != null) copy.AllWindows.Add(w.DeepClone());
                }
            }
            return copy;
        }
    }

    public enum AgentActivityState
    {
        Offline,
        Idle,
        Working,
        DoneWaiting
    }

    public class AgentActivityInfo
    {
        public string AppId { get; set; }
        public AgentActivityState State { get; set; }
        public bool IsForeground { get; set; }
        public bool HasWindow { get; set; }
        public string StatusLabel { get; set; }
        public DateTime LastActivityUtc { get; set; }

        public AgentActivityInfo()
        {
            State = AgentActivityState.Offline;
            StatusLabel = "";
            LastActivityUtc = DateTime.MinValue;
        }
    }

    public class CallFocusSnapshot
    {
        public bool IsInCall { get; set; }
        public List<string> ActiveCallApps { get; set; }
        public List<string> AllActiveMicProcesses { get; set; }

        public CallFocusSnapshot()
        {
            ActiveCallApps = new List<string>();
            AllActiveMicProcesses = new List<string>();
        }
    }

    public class BurnRateMetrics
    {
        public string AppId { get; set; }
        public double BurnPercentPerHour { get; set; }
        public int? EstimatedMinutesToEmpty { get; set; }
        public bool WillHitLimitBeforeReset { get; set; }
        public string SummaryText { get; set; }
        public List<float> SparklinePoints { get; set; }

        public BurnRateMetrics()
        {
            SummaryText = "";
            SparklinePoints = new List<float>();
        }
    }

    public class SmartRecommendation
    {
        public string BestAppId { get; set; }
        public string BestAppName { get; set; }
        public string LowestAppId { get; set; }
        public double BestRemainingPercent { get; set; }
        public bool ShouldWarnSwitch { get; set; }
        public string BannerText { get; set; }
    }

    public class DiagnosticInfo
    {
        public bool AgyFound { get; set; }
        public string AgyCliPath { get; set; }
        public string ClaudeCliPath { get; set; }
        public string CodexCliPath { get; set; }
        public bool HasClaudeLogin { get; set; }
        public string ClaudeLoginInfo { get; set; }
        public string ClaudeUsageInfo { get; set; }
        public bool HasClaudeStatuslineBridge { get; set; }
        public bool HasClaudeDesktopUsage { get; set; }
        public string ClaudeDesktopUsageInfo { get; set; }
        public bool HasClaudeLogs { get; set; }
        public bool HasCodexAuth { get; set; }
        public bool HasCodexSessions { get; set; }
        public int ActiveDeviceCount { get; set; }
        public int ActiveSessionCount { get; set; }
        public List<string> DetectedAudioSessions { get; set; }

        public DiagnosticInfo()
        {
            DetectedAudioSessions = new List<string>();
        }
    }
}
