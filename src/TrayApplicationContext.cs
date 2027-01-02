using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AIOverseer
{
    public class TrayApplicationContext : ApplicationContext
    {
        private AppConfig _config;
        private readonly CoreAudioService _audio;
        private readonly CallFocusService _callFocus;
        private readonly AgentActivityService _activity;
        private readonly BurnRateTracker _burnRate;
        private readonly QuotaService _quotaService;
        private readonly UpdateService _updateService;
        private readonly HotkeyManager _hotkeys;
        private readonly FlyoutForm _flyout;
        private readonly TaskbarStripForm _taskbarStrip;
        private readonly DarkMenuRenderer _menuRenderer;
        private readonly Font _boldMenuFont;

        private readonly NotifyIcon _mainTrayIcon;
        private readonly ContextMenuStrip _mainMenu;
        private readonly ContextMenuModalGuard _mainMenuGuard;
        private readonly Dictionary<string, NotifyIcon> _perAppIcons = new Dictionary<string, NotifyIcon>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ContextMenuStrip> _perAppMenus = new Dictionary<string, ContextMenuStrip>(StringComparer.OrdinalIgnoreCase);

        private readonly System.Windows.Forms.Timer _uiAudioTimer;
        private readonly System.Windows.Forms.Timer _quotaTimer;
        private readonly System.Windows.Forms.Timer _wasapiDebounceTimer;
        private readonly System.Windows.Forms.Timer _syncTimer;

        private readonly PowerWhenDoneController _power;

        private readonly EventWaitHandle _wakeEvent;
        private RegisteredWaitHandle _wakeRegistration;

        private Dictionary<string, AppAudioState> _audioStates = new Dictionary<string, AppAudioState>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, ProviderQuota> _quotas = new Dictionary<string, ProviderQuota>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, AgentActivityInfo> _activities = new Dictionary<string, AgentActivityInfo>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, BurnRateMetrics> _burnMetrics = new Dictionary<string, BurnRateMetrics>(StringComparer.OrdinalIgnoreCase);
        private CallFocusSnapshot _callSnapshot = new CallFocusSnapshot();
        private SmartRecommendation _recommendation;
        private UpdateCheckResult _updateResult;
        private SyncCapsule _latestIncomingSync;
        private int _incomingSyncCount;
        private int _syncPollInFlight;
        private string _lastAnnouncedSyncId = "";
        private List<FlyoutForm.OtherAudioAppRow> _otherApps = new List<FlyoutForm.OtherAudioAppRow>();

        private readonly HashSet<string> _callAutoMutedAppIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _wasInCall;
        private int _lastActivityPollTick;
        private bool _claudeWatchInitialized;
        private DateTime _lastClaudeBridgeWriteUtc = DateTime.MinValue;
        private DateTime _lastClaudeCredWriteUtc = DateTime.MinValue;
        private DateTime _lastClaudeDesktopUsageWriteUtc = DateTime.MinValue;

        private int _audioRefreshInFlight;
        private int _wasapiBurstPending;
        private long _audioMutationGeneration;
        private bool _isRefreshingQuota;
        private bool _pendingForcedQuotaRefresh;
        private DateTime _lastQuotaRefreshLocal = DateTime.MinValue;
        private bool _hotkeyConflict;
        private bool _settingsOpen;
        private bool _onboardingOpen;
        private bool _handoffOpen;
        private volatile bool _exiting;

        private string _lastMainIconKey = "";
        private string _lastMainTooltip = "";
        private readonly Dictionary<string, string> _lastPerAppIconKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _lastPerAppTooltips = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public TrayApplicationContext(bool startedMinimized, EventWaitHandle wakeEvent)
        {
            _config = ConfigManager.Load();
            L.SetLanguage(_config.Language);
            if (_config.StartWithWindows)
            {
                ConfigManager.SetStartupEnabled(true, Application.ExecutablePath);
            }
            Task.Run(delegate { QuotaService.MigrateClaudeStatuslineHookIfNeeded(Application.ExecutablePath); });
            _audio = new CoreAudioService();
            _callFocus = new CallFocusService();
            _activity = new AgentActivityService();
            _burnRate = new BurnRateTracker();
            _quotaService = new QuotaService();
            _updateService = new UpdateService();
            _hotkeys = new HotkeyManager();
            _flyout = new FlyoutForm(this);
            _taskbarStrip = new TaskbarStripForm(this);
            _menuRenderer = new DarkMenuRenderer();
            _boldMenuFont = new Font("Segoe UI Semibold", 9.0f, FontStyle.Regular);
            _wakeEvent = wakeEvent;

            _activity.AgentFinishedInBackground += OnAgentFinishedInBackground;

            // Load disk-cached quotas immediately for instant startup rendering
            foreach (var app in _config.Apps)
            {
                var cached = _quotaService.GetCached(app.Id);
                if (cached != null)
                {
                    _quotas[app.Id] = cached;
                }
            }
            RecomputeBurnAndRecommendations();

            _audio.UpdateStickyProfiles(_config.Apps, _config.StickyMuteGlobal);
            _audio.SessionsChanged += OnAudioSessionsChangedFromBackground;

            _mainMenu = new ContextMenuStrip();
            _mainMenu.Renderer = _menuRenderer;
            _mainMenu.Opening += OnMainContextMenuOpening;
            _mainMenuGuard = ContextMenuModalGuard.Attach(_mainMenu);
            _taskbarStrip.SetStripContextMenu(_mainMenu);
            _taskbarStrip.ExplorerRestarted += OnExplorerRestarted;

            _mainTrayIcon = new NotifyIcon();
            _mainTrayIcon.Icon = IconRenderer.CreateMainTrayIcon(0, _config.Apps.Count, false);
            _mainTrayIcon.Text = "AIOverseer";
            _mainTrayIcon.ContextMenuStrip = _mainMenu;
            _mainTrayIcon.MouseClick += OnMainTrayClick;
            _mainTrayIcon.Visible = true;

            _hotkeys.MuteAllTriggered += OnGlobalHotkeyMuteAll;
            ApplyHotkeyFromConfig();

            // Coalesce bursty WASAPI hot-plug notifications into a single background refresh
            _wasapiDebounceTimer = new System.Windows.Forms.Timer();
            _wasapiDebounceTimer.Interval = 180;
            _wasapiDebounceTimer.Tick += delegate
            {
                _wasapiDebounceTimer.Stop();
                Interlocked.Exchange(ref _wasapiBurstPending, 0);
                TriggerBackgroundAudioRefresh();
            };

            // Adaptive non-blocking background poll: 220ms when flyout open, 2000ms when hidden (~0% UI load)
            _uiAudioTimer = new System.Windows.Forms.Timer();
            _uiAudioTimer.Interval = 2000;
            _uiAudioTimer.Tick += delegate { TriggerBackgroundAudioRefresh(); };
            _uiAudioTimer.Start();

            _flyout.VisibleChanged += delegate
            {
                _uiAudioTimer.Interval = _flyout.Visible ? 220 : 2000;
                if (_flyout.Visible)
                {
                    TriggerBackgroundAudioRefresh();
                }
            };

            _quotaTimer = new System.Windows.Forms.Timer();
            _quotaTimer.Interval = ComputeQuotaTimerIntervalMs(_config.QuotaRefreshMinutes);
            _quotaTimer.Tick += delegate { TriggerQuotaRefresh(false); };
            _quotaTimer.Start();

            _syncTimer = new System.Windows.Forms.Timer();
            _syncTimer.Interval = ComputeSyncTimerIntervalMs(_config.SyncPollMinutes);
            _syncTimer.Tick += delegate { TriggerBackgroundSyncPoll(true); };
            _syncTimer.Start();

            var turnScanner = new AgentTurnScanner();
            _power = new PowerWhenDoneController(BeginOnUi,
                delegate { return turnScanner.Scan(DateTime.UtcNow); },
                _activity.AgentCommandsBusy, IsAppWithoutTurnLogWorking, PowerActions.Run, PowerWhenDoneController.SystemClock);
            _power.Changed += OnPowerWhenDoneChanged;
            _power.Failed += delegate(string title, string reason) { _mainTrayIcon.ShowBalloonTip(8000, title, reason, ToolTipIcon.Warning); };

            // Single-instance wake signal: second launch opens Flyout immediately!
            if (_wakeEvent != null)
            {
                _wakeRegistration = ThreadPool.RegisterWaitForSingleObject(
                    _wakeEvent,
                    delegate(object state, bool timedOut)
                    {
                        if (_exiting || timedOut) return;
                        BeginOnUi(delegate
                        {
                            PushUiUpdate();
                            _flyout.ShowNearTaskbar();
                        });
                    },
                    null,
                    -1,
                    false);
            }

            SystemEvents.SessionEnding += OnWindowsSessionEnding;
            Application.ApplicationExit += OnApplicationExit;

            SyncPerAppTrayIcons();
            PushUiUpdate();
            _taskbarStrip.SetEnabled(_config.ShowTaskbarStrip);

            TriggerBackgroundAudioRefresh();
            TriggerQuotaRefresh(false);
            TriggerBackgroundUpdateCheck(false);
            TriggerBackgroundSyncPoll(true);

            // First-run 10-second guided Provider Check (run diagnostics off UI thread so WSL2 never freezes startup!)
            if (!_config.FirstRunCompleted && !startedMinimized)
            {
                _config.FirstRunCompleted = true;
                ConfigManager.Save(_config);
                Task.Run(delegate
                {
                    try
                    {
                        var initDiag = QuotaService.CollectDiagnostics(_audio);
                        if (!OnboardingForm.AreAllBuiltInProvidersReady(initDiag))
                        {
                            BeginOnUi(delegate { OpenOnboardingDialog(); });
                        }
                    }
                    catch
                    {
                    }
                });
            }

            // When the compact Taskbar Strip is enabled, keep startup ultra-clean (no big popup!)
            if (!startedMinimized && !_config.ShowTaskbarStrip)
            {
                PushUiUpdate();
                _flyout.ShowNearTaskbar();
            }
        }

        private void OnExplorerRestarted()
        {
            if (_exiting) return;
            Task.Delay(1200).ContinueWith(delegate
            {
                BeginOnUi(delegate
                {
                    if (_exiting) return;
                    try
                    {
                        _mainTrayIcon.Visible = false;
                        _mainTrayIcon.Visible = true;
                        foreach (var kv in _perAppIcons)
                        {
                            kv.Value.Visible = false;
                            kv.Value.Visible = true;
                        }
                        if (_config.ShowTaskbarStrip)
                        {
                            _taskbarStrip.SyncWithTaskbar(true);
                        }
                    }
                    catch
                    {
                    }
                });
            });
        }

        private void PushUiUpdate()
        {
            if (_exiting) return;
            _taskbarStrip.UpdateData(_config, _audioStates, _quotas, _activities, _burnMetrics, _callSnapshot, _recommendation);
            if (_flyout.Visible && !_settingsOpen)
            {
                _flyout.UpdateData(_config, _audioStates, _quotas, _otherApps, _isRefreshingQuota, _lastQuotaRefreshLocal, _hotkeyConflict,
                    _activities, _burnMetrics, _callSnapshot, _recommendation, _updateResult, _latestIncomingSync, _incomingSyncCount);
            }
        }

        public void OpenUpdateReleasePage()
        {
            UpdateService.OpenReleasePage(_updateResult);
        }

        private async void TriggerBackgroundUpdateCheck(bool force)
        {
            if (_exiting || _config == null) return;
            if (string.IsNullOrWhiteSpace(_config.UpdateManifestUrl) && string.IsNullOrWhiteSpace(_config.UpdateRepoSlug)) return;
            try
            {
                var res = await _updateService.CheckForUpdatesAsync(_config.UpdateManifestUrl, _config.UpdateRepoSlug, force);
                if (_exiting || res == null) return;
                BeginOnUi(delegate
                {
                    if (_exiting) return;
                    _updateResult = res;
                    PushUiUpdate();
                });
            }
            catch
            {
            }
        }

        public void OpenOnboardingDialog()
        {
            if (_onboardingOpen || _settingsOpen || _exiting) return;
            _onboardingOpen = true;
            _flyout.SuppressDeactivate = true;
            _taskbarStrip.HideHoverPopup();

            try
            {
                using (var wiz = new OnboardingForm(_config.StartWithWindows, _config.LiveQuotaFetchEnabled, _config.Language, _audio))
                {
                    if (wiz.ShowDialog() == DialogResult.OK && !_exiting)
                    {
                        if (_config.StartWithWindows != wiz.StartWithWindowsSelected)
                        {
                            _config.StartWithWindows = wiz.StartWithWindowsSelected;
                            ConfigManager.SetStartupEnabled(_config.StartWithWindows, Application.ExecutablePath);
                        }
                        _config.LiveQuotaFetchEnabled = wiz.LiveQuotaEnabledSelected;
                        _config.Language = wiz.SelectedLanguage;
                        L.SetLanguage(_config.Language);
                        _config.FirstRunCompleted = true;
                        ConfigManager.Save(_config);
                        TriggerQuotaRefresh(true);
                    }
                    else if (!_exiting)
                    {
                        // Still apply any language change user toggled inside Onboarding
                        if (!string.Equals(_config.Language, wiz.SelectedLanguage, StringComparison.OrdinalIgnoreCase))
                        {
                            _config.Language = wiz.SelectedLanguage;
                            L.SetLanguage(_config.Language);
                            ConfigManager.Save(_config);
                        }
                    }
                }
            }
            finally
            {
                _onboardingOpen = false;
                _flyout.SuppressDeactivate = false;
                PushUiUpdate();
            }
        }

        private void RecomputeBurnAndRecommendations()
        {
            var metrics = new Dictionary<string, BurnRateMetrics>(StringComparer.OrdinalIgnoreCase);
            foreach (var app in _config.Apps)
            {
                ProviderQuota q;
                _quotas.TryGetValue(app.Id, out q);
                metrics[app.Id] = _burnRate.ComputeMetrics(app.Id, q);
            }
            _burnMetrics = metrics;
            _recommendation = _burnRate.ComputeRecommendation(_config.Apps, _quotas);
        }

        private void OnAgentFinishedInBackground(string appId)
        {
            if (_exiting) return;
            BeginOnUi(delegate
            {
                if (_exiting || !_config.DoneChimeEnabled || !_config.AgentStatusEnabled) return;
                if (_config.CallAutoMuteEnabled && _callSnapshot != null && _callSnapshot.IsInCall) return;

                AppAudioState st;
                bool isMuted = _audioStates.TryGetValue(appId, out st) && st.IsMuted;
                if (!isMuted)
                {
                    AgentActivityService.PlaySubtleDoneChime();
                }
            });
        }

        private static int ComputeQuotaTimerIntervalMs(int minutes)
        {
            int clamped = Math.Max(2, Math.Min(1440, minutes));
            return clamped * 60 * 1000;
        }

        private static int ComputeSyncTimerIntervalMs(int minutes)
        {
            int clamped = Math.Max(1, Math.Min(120, minutes));
            return clamped * 60 * 1000;
        }

        private void TriggerBackgroundSyncPoll(bool fetchRemote)
        {
            if (_exiting || _config == null) return;
            if (string.Equals(_config.SyncMode, "off", StringComparison.OrdinalIgnoreCase))
            {
                if (_latestIncomingSync != null || _incomingSyncCount != 0)
                {
                    _latestIncomingSync = null;
                    _incomingSyncCount = 0;
                    PushUiUpdate();
                }
                return;
            }
            if (Interlocked.CompareExchange(ref _syncPollInFlight, 1, 0) != 0) return;

            var cfgCopy = _config.DeepClone();
            Task.Run(delegate
            {
                try
                {
                    string pass = SyncCapsuleService.LoadSavedPassphrase();
                    var list = SyncCapsuleService.PullInboxCapsulesAsync(cfgCopy, pass, fetchRemote, null).GetAwaiter().GetResult();
                    var localState = SyncCapsuleService.LoadLocalState();
                    var incoming = (list ?? new List<SyncCapsule>()).Where(delegate(SyncCapsule c)
                    {
                        return c != null && !c.IsFromCurrentMachine && !SyncCapsuleService.IsCapsuleDismissed(localState, c.CapsuleId);
                    }).ToList();

                    SyncCapsule newest = incoming.Count > 0 ? incoming[0] : null;
                    int count = incoming.Count;

                    BeginOnUi(delegate
                    {
                        if (_exiting) return;
                        _latestIncomingSync = newest;
                        _incomingSyncCount = count;
                        PushUiUpdate();

                        if (newest != null && !string.Equals(_lastAnnouncedSyncId, newest.CapsuleId, StringComparison.OrdinalIgnoreCase))
                        {
                            _lastAnnouncedSyncId = newest.CapsuleId;
                            if (fetchRemote)
                            {
                                try
                                {
                                    _mainTrayIcon.ShowBalloonTip(
                                        3600,
                                        L.F("Project Sync ready: {0}", "Project-Sync bereit: {0}", newest.ProjectName ?? "Project"),
                                        L.F("Synced from {0} ({1}) — open AIOverseer Inbox to resume.", "Von {0} ({1}) — öffne die AIOverseer-Inbox zum Fortsetzen.",
                                            newest.SourceMachine ?? "PC", newest.SourceDisplayName ?? "AI"),
                                        ToolTipIcon.Info);
                                }
                                catch { }
                            }
                        }
                    });
                }
                catch { }
                finally
                {
                    Interlocked.Exchange(ref _syncPollInFlight, 0);
                }
            });
        }

        private void BeginOnUi(Action action)
        {
            if (_exiting || action == null) return;
            try
            {
                if (_flyout != null && !_flyout.IsDisposed)
                {
                    if (!_flyout.IsHandleCreated)
                    {
                        var _ = _flyout.Handle;
                    }
                    _flyout.BeginInvoke(action);
                }
            }
            catch
            {
            }
        }

        private void OnAudioSessionsChangedFromBackground()
        {
            if (_exiting) return;
            if (Interlocked.Exchange(ref _wasapiBurstPending, 1) == 0)
            {
                BeginOnUi(delegate
                {
                    if (!_exiting && !_wasapiDebounceTimer.Enabled)
                    {
                        _wasapiDebounceTimer.Start();
                    }
                });
            }
        }

        private void TriggerBackgroundAudioRefresh()
        {
            if (_exiting) return;
            if (Interlocked.CompareExchange(ref _audioRefreshInFlight, 1, 0) != 0) return;

            long startGen = Interlocked.Read(ref _audioMutationGeneration);
            var appsSnapshot = _config.Apps.Select(delegate(TrackedAppProfile a) { return a.DeepClone(); }).ToList();
            bool stickyGlobal = _config.StickyMuteGlobal;
            bool callEnabled = _config.CallAutoMuteEnabled;
            bool callAnyMic = _config.CallMuteAnyMicApp;
            bool statusEnabled = _config.AgentStatusEnabled || _power.IsArmed;
            int nowTick = Environment.TickCount;
            bool shouldPollActivity = statusEnabled && unchecked(nowTick - _lastActivityPollTick) >= 950;
            if (shouldPollActivity) _lastActivityPollTick = nowTick;

            Task.Run(delegate
            {
                bool needsFollowUp = false;
                try
                {
                    List<AudioSessionInfo> sessions;
                    Dictionary<string, AppAudioState> states;
                    _audio.CaptureUnifiedSnapshot(appsSnapshot, stickyGlobal, out sessions, out states);

                    var otherRows = BuildOtherAppsList(appsSnapshot, sessions);
                    CallFocusSnapshot callSnap = callEnabled ? _callFocus.PollCallState(callAnyMic) : new CallFocusSnapshot();
                    Dictionary<string, AgentActivityInfo> actSnap = shouldPollActivity ? _activity.PollActivity(appsSnapshot, states) : null;

                    if (Interlocked.Read(ref _audioMutationGeneration) != startGen)
                    {
                        // User clicked Mute/Volume while this snapshot was in flight -> don't overwrite optimistic state with stale WASAPI values!
                        needsFollowUp = true;
                        return;
                    }

                    // Instantly react when Claude Code writes a Statusline update, the user signs in again (login file timestamp),
                    // or Claude Desktop updates plan-usage-history.json (including first-time file creation!)
                    bool claudeFilesUpdated = false;
                    bool claudeRefreshNow = false;
                    try
                    {
                        string bridgePath = QuotaService.GetClaudeStatuslineBridgePath();
                        DateTime bw = System.IO.File.Exists(bridgePath) ? System.IO.File.GetLastWriteTimeUtc(bridgePath) : DateTime.MinValue;

                        string credPath = QuotaService.GetClaudeCredentialsPath();
                        DateTime cw = System.IO.File.Exists(credPath) ? System.IO.File.GetLastWriteTimeUtc(credPath) : DateTime.MinValue;

                        string desktopUsagePath = QuotaService.FindClaudeDesktopPlanUsagePath();
                        DateTime dw = (!string.IsNullOrEmpty(desktopUsagePath) && System.IO.File.Exists(desktopUsagePath))
                            ? System.IO.File.GetLastWriteTimeUtc(desktopUsagePath)
                            : DateTime.MinValue;

                        if (!_claudeWatchInitialized)
                        {
                            _lastClaudeBridgeWriteUtc = bw;
                            _lastClaudeCredWriteUtc = cw;
                            _lastClaudeDesktopUsageWriteUtc = dw;
                            _claudeWatchInitialized = true;
                        }
                        else
                        {
                            if (bw > _lastClaudeBridgeWriteUtc)
                            {
                                _lastClaudeBridgeWriteUtc = bw;
                                claudeFilesUpdated = true;
                                claudeRefreshNow = true;
                            }
                            if (cw > _lastClaudeCredWriteUtc)
                            {
                                _lastClaudeCredWriteUtc = cw;
                                claudeFilesUpdated = true;
                                claudeRefreshNow = true;
                            }
                            if (dw > _lastClaudeDesktopUsageWriteUtc)
                            {
                                _lastClaudeDesktopUsageWriteUtc = dw;
                                claudeFilesUpdated = true;
                            }
                        }
                    }
                    catch { }

                    BeginOnUi(delegate
                    {
                        if (_exiting) return;
                        if (Interlocked.Read(ref _audioMutationGeneration) != startGen) return;
                        _audioStates = states;
                        _otherApps = otherRows;
                        _callSnapshot = callSnap;
                        if (actSnap != null) _activities = actSnap;

                        HandleCallAutoMuteTransition(callSnap);
                        UpdateTrayIcons();
                        PushUiUpdate();
                        if (claudeFilesUpdated) TriggerQuotaRefresh(claudeRefreshNow);
                    });
                }
                catch
                {
                }
                finally
                {
                    Interlocked.Exchange(ref _audioRefreshInFlight, 0);
                    if (needsFollowUp && !_exiting)
                    {
                        BeginOnUi(TriggerBackgroundAudioRefresh);
                    }
                }
            });
        }

        // ====================================================================
        // SLEEP / SHUT DOWN WHEN AGENTS ARE DONE
        // ====================================================================

        public void SetPowerWhenDone(PowerWhenDoneAction action)
        {
            _power.Set(action);
        }

        private void OnPowerWhenDoneChanged()
        {
            if (_exiting) return;
            _flyout.SetPowerBanner(_power.BannerText());
            UpdateTrayIcons();
            PushUiUpdate();
        }

        /// <summary>Apps whose log AgentTurnScanner cannot read, judged by the activity dot instead.</summary>
        private bool IsAppWithoutTurnLogWorking()
        {
            return _config.Apps.Any(delegate(TrackedAppProfile a)
            {
                string provider = (a.QuotaProvider ?? "").Trim().ToLowerInvariant();
                if (a.Id == "claude" || a.Id == "codex" || a.Id == "antigravity" ||
                    provider == "claude" || provider == "codex" || provider == "antigravity") return false;
                AgentActivityInfo act;
                return _activities.TryGetValue(a.Id, out act) && act != null && act.State == AgentActivityState.Working;
            });
        }

        private void HandleCallAutoMuteTransition(CallFocusSnapshot callSnap)
        {
            bool inCall = _config.CallAutoMuteEnabled && callSnap != null && callSnap.IsInCall;
            if (inCall && !_wasInCall)
            {
                _wasInCall = true;
                _callAutoMutedAppIds.Clear();
                var toMute = new List<TrackedAppProfile>();
                foreach (var app in _config.Apps)
                {
                    AppAudioState st;
                    bool alreadyMuted = _audioStates.TryGetValue(app.Id, out st) ? st.IsMuted : app.DesiredMuted;
                    if (!alreadyMuted)
                    {
                        _callAutoMutedAppIds.Add(app.Id);
                        if (st != null) st.IsMuted = true;
                        toMute.Add(app.DeepClone());
                    }
                }
                if (toMute.Count > 0)
                {
                    UpdateEffectiveStickyProfiles();
                    Task.Run(delegate
                    {
                        foreach (var a in toMute) _audio.SetMuteForProfile(a, true);
                    });
                }
            }
            else if (!inCall && _wasInCall)
            {
                _wasInCall = false;
                if (_callAutoMutedAppIds.Count > 0)
                {
                    var toRestore = new List<TrackedAppProfile>();
                    foreach (var app in _config.Apps)
                    {
                        if (_callAutoMutedAppIds.Contains(app.Id) && !app.DesiredMuted)
                        {
                            AppAudioState st;
                            if (_audioStates.TryGetValue(app.Id, out st)) st.IsMuted = false;
                            toRestore.Add(app.DeepClone());
                        }
                    }
                    _callAutoMutedAppIds.Clear();
                    UpdateEffectiveStickyProfiles();
                    if (toRestore.Count > 0)
                    {
                        Task.Run(delegate
                        {
                            foreach (var a in toRestore) _audio.SetMuteForProfile(a, false);
                        });
                    }
                }
            }
        }

        private void UpdateEffectiveStickyProfiles()
        {
            var effective = new List<TrackedAppProfile>();
            foreach (var app in _config.Apps)
            {
                var clone = app.DeepClone();
                if (_wasInCall && _callAutoMutedAppIds.Contains(app.Id))
                {
                    clone.DesiredMuted = true;
                    clone.StickyMute = true;
                }
                effective.Add(clone);
            }
            _audio.UpdateStickyProfiles(effective, _config.StickyMuteGlobal || _wasInCall);
        }

        private static List<FlyoutForm.OtherAudioAppRow> BuildOtherAppsList(List<TrackedAppProfile> apps, List<AudioSessionInfo> sessions)
        {
            var otherMap = new Dictionary<string, FlyoutForm.OtherAudioAppRow>(StringComparer.OrdinalIgnoreCase);
            if (sessions != null)
            {
                foreach (var s in sessions)
                {
                    if (s.IsSystemSounds || string.IsNullOrWhiteSpace(s.ProcessName)) continue;

                    bool matchedTracked = false;
                    foreach (var p in apps)
                    {
                        if (CoreAudioService.MatchesProfile(p, s))
                        {
                            matchedTracked = true;
                            break;
                        }
                    }
                    if (matchedTracked) continue;

                    FlyoutForm.OtherAudioAppRow existing;
                    if (!otherMap.TryGetValue(s.ProcessName, out existing))
                    {
                        existing = new FlyoutForm.OtherAudioAppRow
                        {
                            ProcessName = s.ProcessName,
                            DisplayName = BeautifyProcessName(s.ProcessName),
                            IsMuted = s.IsMuted,
                            Volume = s.Volume,
                            PeakLevel = s.PeakLevel,
                            IsActive = s.IsActive
                        };
                        otherMap[s.ProcessName] = existing;
                    }
                    else
                    {
                        existing.IsMuted = existing.IsMuted && s.IsMuted;
                        if (s.PeakLevel > existing.PeakLevel) existing.PeakLevel = s.PeakLevel;
                        if (s.IsActive) existing.IsActive = true;
                    }
                }
            }

            return otherMap.Values
                .OrderByDescending(delegate(FlyoutForm.OtherAudioAppRow r) { return r.IsActive; })
                .ThenBy(delegate(FlyoutForm.OtherAudioAppRow r) { return r.DisplayName; })
                .ToList();
        }

        // ====================================================================
        // TRAY ICONS & TOOLTIPS
        // ====================================================================

        private void UpdateTrayIcons()
        {
            if (_exiting) return;
            int mutedCount = 0;
            int totalCount = _config.Apps.Count;
            bool anyPlaying = false;

            bool[] barMuted = new bool[3];
            Color[] barColors = new Color[]
            {
                Color.FromArgb(224, 122, 95),
                Color.FromArgb(91, 141, 239),
                Color.FromArgb(16, 163, 127)
            };

            for (int i = 0; i < _config.Apps.Count; i++)
            {
                var app = _config.Apps[i];
                AppAudioState st;
                bool hasSt = _audioStates.TryGetValue(app.Id, out st);
                bool muted = hasSt ? st.IsMuted : (app.DesiredMuted && _config.StickyMuteGlobal && app.StickyMute);
                bool playing = hasSt && !muted && st.PeakLevel > 0.015f;
                if (muted) mutedCount++;
                if (playing) anyPlaying = true;
                if (i < 3)
                {
                    barMuted[i] = muted;
                    barColors[i] = IconRenderer.ParseHexColor(app.AccentHex, barColors[i]);
                }
            }

            string mainKey = string.Format("{0}|{1}|{2}|{3}{4}{5}|{6:X}{7:X}{8:X}",
                mutedCount, totalCount, anyPlaying ? 1 : 0,
                barMuted[0] ? 1 : 0, barMuted[1] ? 1 : 0, barMuted[2] ? 1 : 0,
                barColors[0].ToArgb(), barColors[1].ToArgb(), barColors[2].ToArgb());
            if (mainKey != _lastMainIconKey)
            {
                _lastMainIconKey = mainKey;
                var old = _mainTrayIcon.Icon;
                _mainTrayIcon.Icon = IconRenderer.CreateMainTrayIcon(mutedCount, totalCount, anyPlaying, barMuted, barColors);
                if (old != null) old.Dispose();
            }

            // Only push NotifyIcon.Text IPC when text actually changed
            string mainTip = TruncateNotifyText(BuildMainTrayTooltip());
            if (mainTip != _lastMainTooltip)
            {
                _lastMainTooltip = mainTip;
                _mainTrayIcon.Text = mainTip;
            }

            // Update per-app 1-click taskbar icons
            foreach (var app in _config.Apps)
            {
                NotifyIcon ni;
                if (!_perAppIcons.TryGetValue(app.Id, out ni)) continue;

                AppAudioState st;
                bool hasSt = _audioStates.TryGetValue(app.Id, out st);
                bool muted = hasSt ? st.IsMuted : (app.DesiredMuted && _config.StickyMuteGlobal && app.StickyMute);
                bool playing = hasSt && !muted && st.PeakLevel > 0.015f;

                string key = string.Format("{0}|{1}|{2}|{3}", app.ShortBadge, app.AccentHex, muted ? 1 : 0, playing ? 1 : 0);
                string prevKey;
                if (!_lastPerAppIconKeys.TryGetValue(app.Id, out prevKey) || prevKey != key)
                {
                    _lastPerAppIconKeys[app.Id] = key;
                    var old = ni.Icon;
                    ni.Icon = IconRenderer.CreatePerAppTrayIcon(app.ShortBadge, app.AccentHex, muted, playing);
                    if (old != null) old.Dispose();
                }

                string tip = TruncateNotifyText(BuildPerAppTooltip(app, muted));
                string prevTip;
                if (!_lastPerAppTooltips.TryGetValue(app.Id, out prevTip) || prevTip != tip)
                {
                    _lastPerAppTooltips[app.Id] = tip;
                    ni.Text = tip;
                }
            }
        }

        private string BuildMainTrayTooltip()
        {
            if (_power.IsArmed)
            {
                return "AIOverseer · " + _power.TrayText();
            }
            var parts = new List<string>();
            foreach (var app in _config.Apps.Take(3))
            {
                AppAudioState st;
                bool m = _audioStates.TryGetValue(app.Id, out st) ? st.IsMuted : (app.DesiredMuted && _config.StickyMuteGlobal && app.StickyMute);
                ProviderQuota q;
                string qStr = "";
                if (_quotas.TryGetValue(app.Id, out q) && q != null && q.Primary != null)
                {
                    qStr = string.Format(" {0:0}%", q.Primary.RemainingPercent);
                }
                parts.Add(string.Format("{0}:{1}{2}", app.ShortBadge, m ? "X" : "ON", qStr));
            }
            string suffix = _config.Apps.Count > 3 ? string.Format(" (+{0})", _config.Apps.Count - 3) : "";
            return "AIOverseer · " + string.Join(" | ", parts) + suffix;
        }

        private string BuildPerAppTooltip(TrackedAppProfile app, bool muted)
        {
            string baseLine = string.Format("{0}: {1}", app.DisplayName, muted ? L.MutedUpper : L.OnShort.ToUpperInvariant());
            ProviderQuota q;
            if (_quotas.TryGetValue(app.Id, out q) && q != null && q.Primary != null)
            {
                string qPart = string.Format(" · {0} {1:0}%", q.Primary.Label, q.Primary.RemainingPercent);
                if (q.Secondary != null)
                {
                    qPart += string.Format(" | {0} {1:0}%", q.Secondary.Label, q.Secondary.RemainingPercent);
                }
                return baseLine + qPart;
            }
            return baseLine + L.T(" (Click: Toggle)", " (Klick: Toggle)");
        }

        private static string TruncateNotifyText(string text)
        {
            return TextHelpers.TruncateSafe(string.IsNullOrEmpty(text) ? "AIOverseer" : text, 63, "…");
        }

        private void SyncPerAppTrayIcons()
        {
            var wantedIds = new HashSet<string>(
                _config.Apps.Where(delegate(TrackedAppProfile a) { return a.ShowOwnTrayIcon; }).Select(delegate(TrackedAppProfile a) { return a.Id; }),
                StringComparer.OrdinalIgnoreCase);

            var toRemove = _perAppIcons.Keys.Where(delegate(string id) { return !wantedIds.Contains(id); }).ToList();
            foreach (var id in toRemove)
            {
                RemovePerAppIcon(id);
            }

            foreach (var app in _config.Apps)
            {
                if (!app.ShowOwnTrayIcon || _perAppIcons.ContainsKey(app.Id)) continue;

                var capturedId = app.Id;
                var menu = new ContextMenuStrip();
                menu.Renderer = _menuRenderer;
                menu.Opening += delegate { PopulatePerAppContextMenu(menu, capturedId); };
                ContextMenuModalGuard.Attach(menu);

                var ni = new NotifyIcon();
                ni.Icon = IconRenderer.CreatePerAppTrayIcon(app.ShortBadge, app.AccentHex, app.DesiredMuted, false);
                ni.Text = TruncateNotifyText(BuildPerAppTooltip(app, app.DesiredMuted));
                ni.ContextMenuStrip = menu;
                ni.MouseClick += delegate(object s, MouseEventArgs e)
                {
                    if (e.Button == MouseButtons.Left) ToggleAppMute(capturedId);
                    else if (e.Button == MouseButtons.Middle) ToggleMuteAll();
                };
                // Handle rapid double-click so 2nd quick click is never swallowed!
                ni.MouseDoubleClick += delegate(object s, MouseEventArgs e)
                {
                    if (e.Button == MouseButtons.Left) ToggleAppMute(capturedId);
                };
                ni.Visible = true;

                _perAppIcons[app.Id] = ni;
                _perAppMenus[app.Id] = menu;
            }

            UpdateTrayIcons();
        }

        private void RemovePerAppIcon(string id)
        {
            NotifyIcon ni;
            if (_perAppIcons.TryGetValue(id, out ni))
            {
                _perAppIcons.Remove(id);
                _lastPerAppIconKeys.Remove(id);
                _lastPerAppTooltips.Remove(id);
                ni.Visible = false;
                if (ni.Icon != null) ni.Icon.Dispose();
                ni.Dispose();
            }
            ContextMenuStrip menu;
            if (_perAppMenus.TryGetValue(id, out menu))
            {
                _perAppMenus.Remove(id);
                ClearAndDisposeMenuItems(menu);
                menu.Dispose();
            }
        }

        private void PopulatePerAppContextMenu(ContextMenuStrip menu, string appId)
        {
            ClearAndDisposeMenuItems(menu);
            var app = FindApp(appId);
            if (app == null) return;

            AppAudioState st;
            bool muted = _audioStates.TryGetValue(app.Id, out st) ? st.IsMuted : app.DesiredMuted;

            var toggleItem = new ToolStripMenuItem(muted
                ? L.F("Unmute {0}", "{0} entmuten", app.DisplayName)
                : L.F("Mute {0}", "{0} stummschalten", app.DisplayName));
            toggleItem.Font = _boldMenuFont;
            toggleItem.Click += delegate { ToggleAppMute(appId); };
            menu.Items.Add(toggleItem);

            var openFlyoutItem = new ToolStripMenuItem(L.T("Open Flyout", "Flyout öffnen"));
            openFlyoutItem.Click += delegate { ShowFlyoutDirect(); };
            menu.Items.Add(openFlyoutItem);

            var freshChatItem = new ToolStripMenuItem(L.F("↻ Fresh Chat in {0} (Cold Reset)...", "↻ Neuer Chat in {0} (Cold Reset)...", app.DisplayName));
            freshChatItem.Click += delegate { OpenHandoffDialog(appId, appId); };
            menu.Items.Add(freshChatItem);

            var handoffAppItem = new ToolStripMenuItem(L.F("⇄ Handoff {0} to another AI...", "⇄ {0} an andere AI übergeben...", app.DisplayName));
            handoffAppItem.Click += delegate { OpenHandoffDialog(appId, null); };
            menu.Items.Add(handoffAppItem);

            if (!string.IsNullOrWhiteSpace(app.DashboardUrl))
            {
                var dashItem = new ToolStripMenuItem(L.T("Open Usage Dashboard", "Usage-Dashboard öffnen"));
                dashItem.Click += delegate { OpenAppDashboard(appId); };
                menu.Items.Add(dashItem);
            }

            menu.Items.Add(new ToolStripSeparator());
            var unpinItem = new ToolStripMenuItem(L.T("Remove tray icon", "Aus Taskleiste entfernen"));
            unpinItem.Click += delegate { TogglePerAppTrayIcon(appId); };
            menu.Items.Add(unpinItem);
        }

        private void OnMainTrayClick(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                // Guard against Deactivate->Hide firing ~10ms before MouseClick when clicking tray icon to close flyout!
                if (!_flyout.Visible && unchecked(Environment.TickCount - _flyout.LastDeactivateHideTick) < 350)
                {
                    return;
                }
                ToggleFlyout();
            }
            else if (e.Button == MouseButtons.Middle)
            {
                ToggleMuteAll();
            }
        }

        private void ToggleFlyout()
        {
            if (_flyout.Visible)
            {
                _flyout.Hide();
            }
            else
            {
                ShowFlyoutDirect();
            }
        }

        public void ToggleFlyoutFromStrip()
        {
            if (!_flyout.Visible && unchecked(Environment.TickCount - _flyout.LastDeactivateHideTick) < 350)
            {
                return;
            }
            ToggleFlyout();
        }

        public void SaveStripOffset()
        {
            ConfigManager.Save(_config);
        }

        private void ShowFlyoutDirect()
        {
            _taskbarStrip.HideHoverPopup();
            TriggerBackgroundAudioRefresh();
            _flyout.UpdateData(_config, _audioStates, _quotas, _otherApps, _isRefreshingQuota, _lastQuotaRefreshLocal, _hotkeyConflict,
                _activities, _burnMetrics, _callSnapshot, _recommendation, _updateResult, _latestIncomingSync, _incomingSyncCount);
            _flyout.ShowNearTaskbar();
        }

        private void OnMainContextMenuOpening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            ClearAndDisposeMenuItems(_mainMenu);

            var openItem = new ToolStripMenuItem(L.T("Open Mixer Flyout", "Flyout öffnen"));
            openItem.Font = _boldMenuFont;
            openItem.Click += delegate { ShowFlyoutDirect(); };
            _mainMenu.Items.Add(openItem);

            string hoMenuText = _incomingSyncCount > 0
                ? L.F("↓ Sync Inbox ({0} new) & AI Handoff...", "↓ Sync-Inbox ({0} neu) & AI-Handoff...", _incomingSyncCount)
                : L.T("⇄ AI Handoff & Project Sync...", "⇄ AI-Handoff & Project-Sync...");
            var handoffItem = new ToolStripMenuItem(hoMenuText);
            handoffItem.Click += delegate
            {
                OpenHandoffDialog(null, null, _incomingSyncCount > 0 ? 1 : 0, _latestIncomingSync != null ? _latestIncomingSync.CapsuleId : null);
            };
            _mainMenu.Items.Add(handoffItem);

            string freshDefaultId = PickMostActiveTrackedAppId();
            var freshMenu = new ToolStripMenuItem(L.T("↻ Fresh Chat (Cold Reset)...", "↻ Neuer Chat (Cold Reset)..."));
            freshMenu.Click += delegate
            {
                OpenHandoffDialog(freshDefaultId, freshDefaultId, 0, null);
            };
            _mainMenu.Items.Add(freshMenu);
            _mainMenu.Items.Add(new ToolStripSeparator());

            foreach (var app in _config.Apps)
            {
                var captured = app;
                AppAudioState st;
                bool muted = _audioStates.TryGetValue(app.Id, out st) ? st.IsMuted : (app.DesiredMuted && _config.StickyMuteGlobal && app.StickyMute);
                string label = string.Format("{0}  —  {1}", app.DisplayName, muted ? L.MutedUpper : L.SoundOnUpper);
                var item = new ToolStripMenuItem(label);
                item.Checked = muted;
                item.Tag = muted ? "muted" : null;
                item.Click += delegate { ToggleAppMute(captured.Id); };
                _mainMenu.Items.Add(item);
            }

            _mainMenu.Items.Add(new ToolStripSeparator());

            bool allMuted = AreAllTrackedAppsMuted();
            var muteAllItem = new ToolStripMenuItem(allMuted ? L.T("Unmute all", "Alle entmuten") : L.T("Mute all", "Alle stummschalten"));
            if (_config.GlobalHotkeyEnabled && !string.IsNullOrWhiteSpace(_config.GlobalHotkeySpec) && !_hotkeyConflict)
            {
                muteAllItem.ShortcutKeyDisplayString = _config.GlobalHotkeySpec;
            }
            muteAllItem.Click += delegate { ToggleMuteAll(); };
            _mainMenu.Items.Add(muteAllItem);

            var stripItem = new ToolStripMenuItem(L.T("Show permanent taskbar strip", "In Taskleiste anzeigen (permanent)"));
            stripItem.Checked = _config.ShowTaskbarStrip;
            stripItem.Click += delegate
            {
                _config.ShowTaskbarStrip = !_config.ShowTaskbarStrip;
                ConfigManager.Save(_config);
                _taskbarStrip.SetEnabled(_config.ShowTaskbarStrip);
            };
            _mainMenu.Items.Add(stripItem);

            if (_config.ShowTaskbarStrip && _config.TaskbarStripOffsetX != 0)
            {
                var resetPosItem = new ToolStripMenuItem(L.T("Reset taskbar strip position", "Taskleisten-Position zurücksetzen"));
                resetPosItem.Click += delegate
                {
                    _config.TaskbarStripOffsetX = 0;
                    ConfigManager.Save(_config);
                    _taskbarStrip.SyncWithTaskbar(true);
                };
                _mainMenu.Items.Add(resetPosItem);
            }

            var callMuteItem = new ToolStripMenuItem(L.T("Call Auto-Mute (Discord / Teams / Zoom)", "Call-Auto-Mute (Discord / Teams / Zoom)"));
            callMuteItem.Checked = _config.CallAutoMuteEnabled;
            callMuteItem.Click += delegate
            {
                _config.CallAutoMuteEnabled = !_config.CallAutoMuteEnabled;
                if (!_config.CallAutoMuteEnabled)
                {
                    _callFocus.ResetHysteresis();
                    HandleCallAutoMuteTransition(new CallFocusSnapshot());
                }
                ConfigManager.Save(_config);
                PushUiUpdate();
            };
            _mainMenu.Items.Add(callMuteItem);

            _mainMenu.Items.Add(new ToolStripSeparator());
            _power.AddMenuItems(_mainMenu.Items);
            _mainMenu.Items.Add(new ToolStripSeparator());

            var autostartItem = new ToolStripMenuItem(L.T("Start with Windows (Autostart)", "Mit Windows starten (Autostart)"));
            autostartItem.Checked = _config.StartWithWindows;
            autostartItem.Click += delegate
            {
                _config.StartWithWindows = !_config.StartWithWindows;
                ConfigManager.SetStartupEnabled(_config.StartWithWindows, Application.ExecutablePath);
                ConfigManager.Save(_config);
            };
            _mainMenu.Items.Add(autostartItem);

            var refreshItem = new ToolStripMenuItem(L.T("Refresh quota now", "Quota jetzt aktualisieren"));
            refreshItem.Click += delegate { TriggerQuotaRefresh(true); };
            _mainMenu.Items.Add(refreshItem);

            var wizardItem = new ToolStripMenuItem(L.T("Setup & Provider Check...", "Setup & Provider-Check..."));
            wizardItem.Click += delegate { OpenOnboardingDialog(); };
            _mainMenu.Items.Add(wizardItem);

            var settingsItem = new ToolStripMenuItem(L.T("Settings...", "Einstellungen..."));
            settingsItem.Click += delegate { OpenSettingsDialog(); };
            _mainMenu.Items.Add(settingsItem);

            if (_updateResult != null && _updateResult.UpdateAvailable && !string.IsNullOrEmpty(_updateResult.LatestVersion))
            {
                var updItem = new ToolStripMenuItem(L.F("↑ Update available (v{0})", "↑ Update verfügbar (v{0})", _updateResult.LatestVersion));
                updItem.Font = _boldMenuFont;
                updItem.Click += delegate { OpenUpdateReleasePage(); };
                _mainMenu.Items.Add(updItem);
            }

            _mainMenu.Items.Add(new ToolStripSeparator());
            var exitItem = new ToolStripMenuItem(L.Quit);
            exitItem.Click += delegate { ExitApplication(); };
            _mainMenu.Items.Add(exitItem);
        }

        private static void ClearAndDisposeMenuItems(ContextMenuStrip menu)
        {
            if (menu == null) return;
            while (menu.Items.Count > 0)
            {
                var it = menu.Items[0];
                menu.Items.RemoveAt(0);
                it.Dispose();
            }
        }

        // ====================================================================
        // ACTIONS CALLED BY FLYOUT / TRAY / HOTKEYS
        // ====================================================================

        public bool FocusAppWindow(string appId)
        {
            var app = FindApp(appId);
            if (app == null) return false;
            bool ok = _activity.FocusAppWindow(app);
            AgentActivityInfo act;
            if (_activities.TryGetValue(app.Id, out act) && act != null && act.State == AgentActivityState.DoneWaiting)
            {
                act.State = AgentActivityState.Idle;
                act.StatusLabel = L.Ready;
            }
            PushUiUpdate();
            return ok;
        }

        public void OpenHandoffDialog(string sourceAppId, string preferredTargetAppId)
        {
            OpenHandoffDialog(sourceAppId, preferredTargetAppId, 0, null);
        }

        private string PickMostActiveTrackedAppId()
        {
            if (_config == null || _config.Apps == null || _config.Apps.Count == 0) return null;
            foreach (var app in _config.Apps)
            {
                AgentActivityInfo act;
                if (_activities.TryGetValue(app.Id, out act) && act != null &&
                    (act.State == AgentActivityState.Working || act.State == AgentActivityState.DoneWaiting))
                {
                    return app.Id;
                }
            }
            return _config.Apps[0].Id;
        }

        public void OpenHandoffDialog(string sourceAppId, string preferredTargetAppId, int initialTabIndex, string preselectCapsuleId)
        {
            if (_handoffOpen || _settingsOpen || _onboardingOpen || _exiting) return;
            _handoffOpen = true;
            _flyout.SuppressDeactivate = true;
            _taskbarStrip.HideHoverPopup();

            string copiedSrc = null;
            string copiedDst = null;
            bool isFreshReset = false;
            bool handedOff = false;

            try
            {
                using (var dlg = new HandoffForm(
                    _config,
                    _quotas,
                    sourceAppId,
                    preferredTargetAppId,
                    initialTabIndex,
                    preselectCapsuleId,
                    FocusOrLaunchTargetApp,
                    delegate(AppConfig updated)
                    {
                        ConfigManager.Save(_config);
                        _syncTimer.Interval = ComputeSyncTimerIntervalMs(_config.SyncPollMinutes);
                    },
                    delegate
                    {
                        TriggerBackgroundSyncPoll(false);
                    }))
                {
                    if (dlg.ShowDialog() == DialogResult.OK && !_exiting)
                    {
                        handedOff = true;
                        copiedSrc = dlg.SelectedSourceName;
                        copiedDst = dlg.SelectedTargetName;
                        isFreshReset = dlg.IsFreshChatReset;
                    }
                }
            }
            finally
            {
                _handoffOpen = false;
                _flyout.SuppressDeactivate = false;
                PushUiUpdate();
            }

            if (handedOff && !_exiting)
            {
                if (_flyout.Visible) _flyout.Hide();
                try
                {
                    string toastTitle = isFreshReset
                        ? L.F("Fresh Chat ready ({0})", "Neuer Chat bereit ({0})", copiedDst ?? "AI")
                        : L.F("Handoff ready ({0} → {1})", "Handoff bereit ({0} → {1})", copiedSrc ?? "Source", copiedDst ?? "Target");
                    string toastBody = isFreshReset
                        ? L.T("Compact Cold-Reset prompt copied — open a new chat & press Ctrl+V.", "Kompakter Cold-Reset-Prompt kopiert — neuen Chat öffnen & Strg+V drücken.")
                        : L.T("Handoff prompt copied to clipboard — press Ctrl+V in a new chat.", "Handoff-Prompt kopiert — einfach Strg+V im neuen Chat drücken.");
                    _mainTrayIcon.ShowBalloonTip(3200, toastTitle, toastBody, ToolTipIcon.Info);
                }
                catch { }
            }
        }

        public void FocusOrLaunchTargetApp(string appId, string workspacePath, bool openFolderInIde)
        {
            var app = FindApp(appId);
            if (app == null) return;

            // For IDE targets (Antigravity / Cursor / VS Code / Windsurf), optionally open the project folder directly
            if (openFolderInIde && HandoffForm.IsIdeTarget(app) &&
                !string.IsNullOrWhiteSpace(workspacePath) && System.IO.Directory.Exists(workspacePath))
            {
                string ideExe = BrandIcons.FindInstalledExeForProfile(app);
                if (!string.IsNullOrEmpty(ideExe) &&
                    ideExe.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo(ideExe, "\"" + workspacePath.Trim().Trim('"') + "\"")
                        {
                            UseShellExecute = true
                        });
                        return;
                    }
                    catch { }
                }
            }

            // 1. Focus existing running window first (instant!)
            if (FocusAppWindow(appId)) return;

            // 2. Launch desktop exe if installed outside MSIX WindowsApps
            string exe = BrandIcons.FindInstalledExeForProfile(app);
            if (!string.IsNullOrEmpty(exe) &&
                exe.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) < 0)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
                    return;
                }
                catch { }
            }

            // 3. Launch MSIX Store/Desktop app cleanly via shell:AppsFolder\<AUMID>
            string aumid = BrandIcons.FindMsixAppUserModelId(app);
            if (!string.IsNullOrEmpty(aumid))
            {
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + aumid)
                    {
                        UseShellExecute = true
                    });
                }
                catch { }
            }
        }

        public void ToggleAppMute(string appId)
        {
            var app = FindApp(appId);
            if (app == null) return;

            AppAudioState st;
            bool currentMuted = _audioStates.TryGetValue(app.Id, out st) ? st.IsMuted : app.DesiredMuted;
            bool targetMuted = !currentMuted;

            // If user manually toggles during a call, respect their override instead of fighting it
            _callAutoMutedAppIds.Remove(app.Id);

            app.DesiredMuted = targetMuted;
            if (st != null)
            {
                st.IsMuted = targetMuted;
                st.StickyArmed = targetMuted && _config.StickyMuteGlobal && app.StickyMute;
            }

            Interlocked.Increment(ref _audioMutationGeneration);
            UpdateEffectiveStickyProfiles();
            var appCopy = app.DeepClone();
            Task.Run(delegate
            {
                _audio.SetMuteForProfile(appCopy, targetMuted);
                BeginOnUi(TriggerBackgroundAudioRefresh);
            });

            ConfigManager.Save(_config);
            UpdateTrayIcons();
            PushUiUpdate();
        }

        public void ToggleMuteAll()
        {
            bool targetMute = !AreAllTrackedAppsMuted();
            var clones = new List<TrackedAppProfile>();
            foreach (var app in _config.Apps)
            {
                app.DesiredMuted = targetMute;
                clones.Add(app.DeepClone());
                AppAudioState st;
                if (_audioStates.TryGetValue(app.Id, out st))
                {
                    st.IsMuted = targetMute;
                    st.StickyArmed = targetMute && _config.StickyMuteGlobal && app.StickyMute;
                }
            }
            Interlocked.Increment(ref _audioMutationGeneration);
            _callAutoMutedAppIds.Clear();
            UpdateEffectiveStickyProfiles();
            Task.Run(delegate
            {
                foreach (var c in clones) _audio.SetMuteForProfile(c, targetMute);
                BeginOnUi(TriggerBackgroundAudioRefresh);
            });

            ConfigManager.Save(_config);
            UpdateTrayIcons();
            PushUiUpdate();
        }

        private void OnGlobalHotkeyMuteAll()
        {
            ToggleMuteAll();
        }

        private bool AreAllTrackedAppsMuted()
        {
            if (_config.Apps == null || _config.Apps.Count == 0) return false;
            foreach (var app in _config.Apps)
            {
                AppAudioState st;
                bool m = _audioStates.TryGetValue(app.Id, out st) ? st.IsMuted : (app.DesiredMuted && _config.StickyMuteGlobal && app.StickyMute);
                if (!m) return false;
            }
            return true;
        }

        public void SetAppVolume(string appId, float volume, bool saveOrUnmuteCommit)
        {
            var app = FindApp(appId);
            if (app == null) return;

            bool autoUnmute = false;
            AppAudioState st;
            if (_audioStates.TryGetValue(app.Id, out st))
            {
                st.Volume = volume;
                if (st.IsMuted && volume > 0.01f)
                {
                    st.IsMuted = false;
                    st.StickyArmed = false;
                    app.DesiredMuted = false;
                    autoUnmute = true;
                }
            }

            Interlocked.Increment(ref _audioMutationGeneration);
            var appCopy = app.DeepClone();
            Task.Run(delegate
            {
                _audio.SetVolumeForProfile(appCopy, volume);
                if (autoUnmute) _audio.SetMuteForProfile(appCopy, false);
            });

            if (autoUnmute)
            {
                _callAutoMutedAppIds.Remove(app.Id);
                UpdateEffectiveStickyProfiles();
                ConfigManager.Save(_config);
                UpdateTrayIcons();
            }

            PushUiUpdate();
        }

        public void TogglePerAppTrayIcon(string appId)
        {
            var app = FindApp(appId);
            if (app == null) return;

            app.ShowOwnTrayIcon = !app.ShowOwnTrayIcon;
            if (app.ShowOwnTrayIcon && !_config.PinTipShown)
            {
                _config.PinTipShown = true;
                _mainTrayIcon.ShowBalloonTip(
                    3500,
                    L.F("{0} tray icon pinned", "{0} Sound-Icon angeheftet", app.DisplayName),
                    L.F("1 click on the {0} tray icon toggles Mute/On instantly.", "1 Klick auf das {0}-Icon schaltet sofort Stumm/An. Falls es im '^'-Menü liegt, einfach auf die Taskleiste ziehen.", app.DisplayName),
                    ToolTipIcon.Info);
            }

            ConfigManager.Save(_config);
            SyncPerAppTrayIcons();
            PushUiUpdate();
        }

        public void ToggleOtherProcessMute(string processName)
        {
            var row = _otherApps.FirstOrDefault(delegate(FlyoutForm.OtherAudioAppRow r)
            {
                return string.Equals(r.ProcessName, processName, StringComparison.OrdinalIgnoreCase);
            });
            bool targetMute = row == null ? true : !row.IsMuted;
            if (row != null) row.IsMuted = targetMute;

            Interlocked.Increment(ref _audioMutationGeneration);
            Task.Run(delegate
            {
                _audio.SetMuteForProcessName(processName, targetMute);
                BeginOnUi(TriggerBackgroundAudioRefresh);
            });
            PushUiUpdate();
        }

        public void PinOtherProcessAsTrackedApp(string processName)
        {
            if (string.IsNullOrWhiteSpace(processName)) return;
            string norm = CoreAudioService.NormalizeProcessName(processName);
            if (string.IsNullOrEmpty(norm)) return;

            // Avoid duplicate tracked card for the same process
            bool alreadyExists = _config.Apps.Any(delegate(TrackedAppProfile a)
            {
                return a.ProcessNames != null && a.ProcessNames.Any(delegate(string p)
                {
                    return string.Equals(CoreAudioService.NormalizeProcessName(p), norm, StringComparison.OrdinalIgnoreCase);
                });
            });
            if (alreadyExists) return;

            string nice = BeautifyProcessName(norm);
            string[] palette = new string[] { "#38BDF8", "#A855F7", "#F59E0B", "#EC4899", "#14B8A6" };
            string color = palette[_config.Apps.Count % palette.Length];

            var profile = new TrackedAppProfile
            {
                Id = "app_" + Guid.NewGuid().ToString("N").Substring(0, 6),
                DisplayName = nice,
                ShortBadge = TextHelpers.FirstGrapheme(nice, "?").ToUpperInvariant(),
                AccentHex = color,
                ProcessNames = new List<string> { norm },
                DesiredMuted = false,
                StickyMute = true,
                ShowOwnTrayIcon = false,
                QuotaProvider = "none",
                IsBuiltIn = false
            };

            _config.Apps.Add(profile);
            _audio.UpdateStickyProfiles(_config.Apps, _config.StickyMuteGlobal);
            ConfigManager.Save(_config);
            TriggerBackgroundAudioRefresh();
        }

        public void AssignProcessToTrackedApp(string appId, string processName)
        {
            var app = FindApp(appId);
            if (app == null || string.IsNullOrWhiteSpace(processName)) return;
            string norm = CoreAudioService.NormalizeProcessName(processName);
            if (string.IsNullOrEmpty(norm)) return;

            if (!app.ProcessNames.Any(delegate(string p) { return string.Equals(CoreAudioService.NormalizeProcessName(p), norm, StringComparison.OrdinalIgnoreCase); }))
            {
                app.ProcessNames.Add(norm);
                _audio.UpdateStickyProfiles(_config.Apps, _config.StickyMuteGlobal);
                ConfigManager.Save(_config);
                if (app.DesiredMuted)
                {
                    var clone = app.DeepClone();
                    Task.Run(delegate { _audio.SetMuteForProfile(clone, true); });
                }
                TriggerBackgroundAudioRefresh();
            }
        }

        public void OpenAppDashboard(string appId)
        {
            var app = FindApp(appId);
            if (app == null || string.IsNullOrWhiteSpace(app.DashboardUrl)) return;
            Uri uri;
            if (!Uri.TryCreate(app.DashboardUrl.Trim(), UriKind.Absolute, out uri)) return;
            if (uri.Scheme != Uri.UriSchemeHttps) return;
            try
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch
            {
            }
        }

        public void LaunchClaudeReAuth()
        {
            if (QuotaService.LaunchClaudeAuthLogin())
            {
                if (_flyout.Visible && !IsPinnedHint()) _flyout.Hide();
                try
                {
                    _mainTrayIcon.ShowBalloonTip(
                        3500,
                        L.T("Claude login opened", "Claude-Login geöffnet"),
                        L.T("Approve the login in your browser. Live % returns automatically a few seconds later.", "Kurz im Browser bestätigen. Deine Live-% kommen danach in ein paar Sekunden von selbst zurück."),
                        ToolTipIcon.Info);
                }
                catch { }
            }
            else
            {
                OpenAppDashboard("claude");
            }
        }

        private bool IsPinnedHint()
        {
            return false;
        }

        public async void TriggerQuotaRefresh(bool force)
        {
            if (_exiting) return;
            if (_isRefreshingQuota)
            {
                if (force) _pendingForcedQuotaRefresh = true;
                return;
            }

            _isRefreshingQuota = true;
            _pendingForcedQuotaRefresh = false;
            PushUiUpdate();

            bool anyFresh = false;
            try
            {
                var appsCopy = _config.Apps.Select(delegate(TrackedAppProfile a) { return a.DeepClone(); }).ToList();
                var updated = await _quotaService.RefreshAllProgressiveAsync(
                    appsCopy,
                    _config.LiveQuotaFetchEnabled,
                    _config.AllowCustomQuotaCommands,
                    force,
                    delegate(string appId, ProviderQuota quota)
                    {
                        BeginOnUi(delegate
                        {
                            if (_exiting) return;
                            _quotas[appId] = quota;
                            _burnRate.RecordSnapshot(appId, quota);
                            RecomputeBurnAndRecommendations();
                            if (quota.Status == QuotaStatus.Live || quota.Status == QuotaStatus.Local)
                            {
                                anyFresh = true;
                                _lastQuotaRefreshLocal = DateTime.Now;
                            }
                            UpdateTrayIcons();
                            PushUiUpdate();
                        });
                    });

                foreach (var kv in updated)
                {
                    _quotas[kv.Key] = kv.Value;
                    if (kv.Value != null && (kv.Value.Status == QuotaStatus.Live || kv.Value.Status == QuotaStatus.Local))
                    {
                        anyFresh = true;
                    }
                }
                if (anyFresh)
                {
                    _lastQuotaRefreshLocal = DateTime.Now;
                }
            }
            catch
            {
            }
            finally
            {
                _isRefreshingQuota = false;
                if (!_exiting)
                {
                    RecomputeBurnAndRecommendations();
                    UpdateTrayIcons();
                    PushUiUpdate();
                    if (_pendingForcedQuotaRefresh)
                    {
                        _pendingForcedQuotaRefresh = false;
                        TriggerQuotaRefresh(true);
                    }
                }
            }
        }

        public void OpenSettingsDialog()
        {
            if (_settingsOpen || _exiting) return;
            _settingsOpen = true;
            _flyout.SuppressDeactivate = true;

            try
            {
                bool prevLive = _config.LiveQuotaFetchEnabled;
                int prevAppCount = _config.Apps.Count;
                string prevRepo = _config.UpdateRepoSlug ?? "";

                using (var dlg = new SettingsForm(_config, _audio, _callFocus, _activity, _updateService, null))
                {
                    if (dlg.ShowDialog() == DialogResult.OK && !_exiting)
                    {
                        _config = dlg.EditedConfig;
                        L.SetLanguage(_config.Language);
                        ConfigManager.SetStartupEnabled(_config.StartWithWindows, Application.ExecutablePath);
                        ConfigManager.Save(_config);
                        if (!_config.CallAutoMuteEnabled)
                        {
                            _callFocus.ResetHysteresis();
                            HandleCallAutoMuteTransition(new CallFocusSnapshot());
                        }
                        UpdateEffectiveStickyProfiles();
                        _quotaTimer.Interval = ComputeQuotaTimerIntervalMs(_config.QuotaRefreshMinutes);
                        ApplyHotkeyFromConfig();
                        SyncPerAppTrayIcons();
                        RecomputeBurnAndRecommendations();
                        PushUiUpdate();
                        _taskbarStrip.SetEnabled(_config.ShowTaskbarStrip);
                        TriggerBackgroundAudioRefresh();

                        if (!string.Equals(prevRepo, _config.UpdateRepoSlug ?? "", StringComparison.OrdinalIgnoreCase))
                        {
                            TriggerBackgroundUpdateCheck(true);
                        }

                        // Only force quota refresh if Live toggle or app list changed (protects Claude 429 cooldown)
                        bool quotaConfigChanged = (prevLive != _config.LiveQuotaFetchEnabled) || (prevAppCount != _config.Apps.Count);
                        if (quotaConfigChanged)
                        {
                            TriggerQuotaRefresh(true);
                        }
                    }
                }
            }
            finally
            {
                _settingsOpen = false;
                _flyout.SuppressDeactivate = false;
                PushUiUpdate();
            }
        }

        private void ApplyHotkeyFromConfig()
        {
            if (_config.GlobalHotkeyEnabled && !string.IsNullOrWhiteSpace(_config.GlobalHotkeySpec))
            {
                _hotkeyConflict = !_hotkeys.Register(_config.GlobalHotkeySpec);
            }
            else
            {
                _hotkeys.Unregister();
                _hotkeyConflict = false;
            }
        }

        private TrackedAppProfile FindApp(string appId)
        {
            return _config.Apps.FirstOrDefault(delegate(TrackedAppProfile a)
            {
                return string.Equals(a.Id, appId, StringComparison.OrdinalIgnoreCase);
            });
        }

        private static string BeautifyProcessName(string proc)
        {
            if (string.IsNullOrWhiteSpace(proc)) return "App";
            string clean = CoreAudioService.NormalizeProcessName(proc);
            if (clean.Length <= 1) return clean.ToUpperInvariant();
            return char.ToUpperInvariant(clean[0]) + clean.Substring(1);
        }

        private void OnWindowsSessionEnding(object sender, SessionEndingEventArgs e)
        {
            CleanupResources();
        }

        private void OnApplicationExit(object sender, EventArgs e)
        {
            CleanupResources();
        }

        public void ExitApplication()
        {
            if (_exiting) return;
            CleanupResources();
            ExitThread();
        }

        private void CleanupResources()
        {
            if (_exiting) return;
            _exiting = true;

            SystemEvents.SessionEnding -= OnWindowsSessionEnding;
            Application.ApplicationExit -= OnApplicationExit;

            try
            {
                if (_wakeRegistration != null)
                {
                    _wakeRegistration.Unregister(null);
                    _wakeRegistration = null;
                }
            }
            catch
            {
            }

            _uiAudioTimer.Stop();
            _uiAudioTimer.Dispose();
            _quotaTimer.Stop();
            _quotaTimer.Dispose();
            _wasapiDebounceTimer.Stop();
            _wasapiDebounceTimer.Dispose();
            _syncTimer.Stop();
            _syncTimer.Dispose();
            _power.Dispose();

            _hotkeys.Dispose();
            _callFocus.Dispose();
            _audio.Dispose();

            _mainTrayIcon.Visible = false;
            if (_mainTrayIcon.Icon != null) _mainTrayIcon.Icon.Dispose();
            _mainTrayIcon.Dispose();

            if (_mainMenuGuard != null) _mainMenuGuard.Dispose();
            ClearAndDisposeMenuItems(_mainMenu);
            _mainMenu.Dispose();

            foreach (var id in _perAppIcons.Keys.ToList())
            {
                RemovePerAppIcon(id);
            }

            _boldMenuFont.Dispose();

            try
            {
                if (!_taskbarStrip.IsDisposed)
                {
                    _taskbarStrip.Close();
                    _taskbarStrip.Dispose();
                }
            }
            catch
            {
            }

            try
            {
                if (!_flyout.IsDisposed)
                {
                    _flyout.Close();
                    _flyout.Dispose();
                }
            }
            catch
            {
            }
        }
    }
}
