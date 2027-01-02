using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace AIOverseer
{
    public class AgentActivityService
    {
        private const int JsonlWorkingWindowSeconds = 14;
        private const double JsonlScanCacheSeconds = 2.0;
        private const double MissingDirScanCacheSeconds = 5.0;
        private const double CpuWorkingThresholdPercent = 6.0;
        private const double CpuStartSustainSeconds = 1.0;
        private const double CpuMinWorkingForDoneSeconds = 3.0;
        private const double CpuQuietDebounceSeconds = 2.0;
        private const double MinCpuSampleElapsedSeconds = 0.25;
        private const int ChimeCooldownMs = 400;
        private const int ChimeSampleRate = 44100;
        private const int ChimeDurationMs = 160;
        private const double ChimeAmplitude = 0.22;

        private const uint TH32CS_SNAPPROCESS = 0x00000002;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_APPWINDOW = 0x00040000;
        private const uint GW_OWNER = 4;
        private const uint GA_ROOTOWNER = 3;
        private const int SW_RESTORE = 9;
        private const int DWMWA_CLOAKED = 14;

        private static readonly Regex LeadingBadgeRegex = new Regex(@"^\(\s*([1-9]\d{0,2}\+?)\s*\)(?:\s|$)", RegexOptions.Compiled);
        private static readonly Regex TrailingBadgeRegex = new Regex(@"\s\(([1-9]\d{0,1}\+?)\)$", RegexOptions.Compiled);

        private static readonly object ChimeLock = new object();
        private static byte[] _cachedChimeWav;
        private static long _lastChimeSwTicks;

        private readonly object _syncLock = new object();
        private readonly int _currentPid;
        private readonly Dictionary<string, AppTrackerState> _trackers = new Dictionary<string, AppTrackerState>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DirScanCacheEntry> _dirScanCache = new Dictionary<string, DirScanCacheEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, PidMetaCacheEntry> _pidMetaCache = new Dictionary<int, PidMetaCacheEntry>();
        private List<WindowInfo> _lastWindows = new List<WindowInfo>();

        public event Action<string> AgentFinishedInBackground;

        public AgentActivityService()
        {
            _currentPid = GetCurrentProcessIdSafe();
        }

        private static int GetCurrentProcessIdSafe()
        {
            try
            {
                return (int)GetCurrentProcessId();
            }
            catch
            {
                return -1;
            }
        }

        private class DirScanCacheEntry
        {
            public DateTime ScannedAtUtc;
            public bool DirExists;
            public string NewestPath = "";
            public DateTime NewestWriteUtc = DateTime.MinValue;
        }

        private class PidMetaCacheEntry
        {
            public string ProcessName = "";
            public string ExePath = "";
            public long CreationTicks;
            public DateTime CachedAtUtc;
        }

        private class PidCpuSample
        {
            public long CreationTicks;
            public long TotalCpuTicks;
        }

        private class ProcessSnapshot
        {
            public Dictionary<int, int> ParentByPid = new Dictionary<int, int>();
            public Dictionary<int, string> NameByPid = new Dictionary<int, string>();
        }

        private class WindowInfo
        {
            public IntPtr Hwnd;
            public int Pid;
            public string Title = "";
            public string ProcessName = "";
            public string ExePath = "";
            public List<string> AncestorProcessNames = new List<string>();
            public List<string> AncestorExePaths = new List<string>();
            public bool IsVisible;
            public bool IsCloaked;
            public bool IsIconic;
            public bool IsToolWindow;
            public bool IsOwned;
            public long Area;
        }

        private class AppTrackerState
        {
            public string AppId = "";
            public bool Initialized;
            public bool HasSeenInitialFile;
            public DateTime LastSeenFileWriteUtc = DateTime.MinValue;
            public bool WasWorkingByJsonl;
            public bool WasWorkingByCpuAudio;
            public bool IsWorking;
            public DateTime? HighCpuSinceUtc;
            public DateTime? WorkingSinceUtc;
            public DateTime? QuietSinceUtc;
            public long LastCpuSampleSwTicks;
            public double LastCpuPercent;
            public Dictionary<int, PidCpuSample> CpuSamples = new Dictionary<int, PidCpuSample>();
            public bool DoneWaiting;
            public AgentActivityState LastState = AgentActivityState.Offline;
            public DateTime LastActivityUtc = DateTime.MinValue;
            public string LastObservedBadge = "";
            public string AcknowledgedBadge = "";
            public bool HasWindow;
            public bool IsForeground;
            public string BestWindowTitle = "";
            public IntPtr BestHwnd = IntPtr.Zero;
            public bool BestWindowCloaked;
            public int BestWindowPid;
            public string LastJsonlDir = "";
            public bool LastJsonlDirExists;
            public string LastJsonlPath = "";
            public DateTime LastJsonlWriteUtc = DateTime.MinValue;
        }

        private struct TransitionInput
        {
            public string AppId;
            public DateTime NowUtc;
            public bool HasWindow;
            public bool IsRunning;
            public bool IsForeground;
            public bool UsesJsonl;
            public bool HasJsonlFile;
            public DateTime JsonlWriteUtc;
            public bool CpuOrAudioActive;
            public bool AudioActiveNow;
            public string UnreadBadge;
            public bool IsTrailingBadgeOnly;
        }

        public Dictionary<string, AgentActivityInfo> PollActivity(
            List<TrackedAppProfile> profiles,
            Dictionary<string, AppAudioState> audioStates)
        {
            var results = new Dictionary<string, AgentActivityInfo>(StringComparer.OrdinalIgnoreCase);
            if (profiles == null || profiles.Count == 0)
            {
                return results;
            }

            DateTime nowUtc = DateTime.UtcNow;
            long nowSwTicks = Stopwatch.GetTimestamp();
            var procSnap = CaptureProcessSnapshot();
            var windows = EnumerateVisibleWindowsInternal(procSnap, nowUtc);
            IntPtr fgHwnd = GetForegroundWindow();
            IntPtr fgRootHwnd = fgHwnd != IntPtr.Zero ? GetAncestor(fgHwnd, GA_ROOTOWNER) : IntPtr.Zero;
            int fgPid = GetWindowPid(fgHwnd);

            // Track alive PIDs for cache pruning
            var activePids = new HashSet<int>(procSnap.NameByPid.Keys);

            var eventsToFire = new List<string>();
            var activeProfileIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            lock (_syncLock)
            {
                _lastWindows = windows;

                foreach (var profile in profiles)
                {
                    if (profile == null || string.IsNullOrWhiteSpace(profile.Id)) continue;
                    string appId = profile.Id;
                    activeProfileIds.Add(appId);

                    AppTrackerState st;
                    if (!_trackers.TryGetValue(appId, out st))
                    {
                        st = new AppTrackerState { AppId = appId };
                        _trackers[appId] = st;
                    }

                    AppAudioState audioState = null;
                    if (audioStates != null)
                    {
                        audioStates.TryGetValue(appId, out audioState);
                    }

                    bool hasWindow = false;
                    bool isForeground = false;
                    string unreadBadge = "";
                    bool isTrailingBadgeOnly = false;
                    WindowInfo bestWin = null;
                    int bestWinScore = int.MinValue;
                    long bestWinArea = -1;
                    var matchedPids = new HashSet<int>();

                    foreach (var w in windows)
                    {
                        if (w.Pid == _currentPid) continue;
                        var wInfo = BuildAudioSessionInfoFromWindow(w);
                        if (!CoreAudioService.MatchesProfile(profile, wInfo)) continue;

                        if (w.Pid > 0) matchedPids.Add(w.Pid);

                        bool countsAsAppWindow = !w.IsToolWindow && !string.IsNullOrWhiteSpace(w.Title) && !w.IsCloaked;
                        if (countsAsAppWindow)
                        {
                            hasWindow = true;
                            int score = ScoreWindowForProfile(profile, w, wInfo);
                            if (score > bestWinScore || (score == bestWinScore && w.Area > bestWinArea))
                            {
                                bestWinScore = score;
                                bestWinArea = w.Area;
                                bestWin = w;
                            }
                        }

                        if (!isForeground)
                        {
                            if (w.Hwnd == fgHwnd || w.Hwnd == fgRootHwnd || (fgPid > 0 && fgPid == w.Pid && fgPid != _currentPid))
                            {
                                isForeground = true;
                            }
                        }

                        if (string.IsNullOrEmpty(unreadBadge) && !string.IsNullOrWhiteSpace(w.Title))
                        {
                            bool trailingOnly;
                            string b = ExtractUnreadBadge(w.Title, out trailingOnly);
                            if (!string.IsNullOrEmpty(b))
                            {
                                unreadBadge = b;
                                isTrailingBadgeOnly = trailingOnly;
                            }
                        }
                    }

                    // Also check if the foreground window itself matches this profile (e.g. owned modal dialog or cloaked desktop window)
                    if (!isForeground && fgHwnd != IntPtr.Zero && fgPid > 0 && fgPid != _currentPid)
                    {
                        var fgInfo = BuildForegroundMatchInfo(fgHwnd, fgPid, procSnap, nowUtc);
                        if (fgInfo != null && CoreAudioService.MatchesProfile(profile, fgInfo))
                        {
                            isForeground = true;
                            matchedPids.Add(fgPid);
                        }
                    }

                    // Collect all matching PIDs for CPU usage measurement (child workers, renderers, CLI processes)
                    CollectMatchingPids(profile, procSnap, windows, matchedPids, nowUtc);

                    bool isAudioRunning = audioState != null && (audioState.IsProcessRunning || audioState.HasAudioSession);
                    bool isRunning = isAudioRunning || matchedPids.Count > 0 || hasWindow;
                    bool isAudioActive = audioState != null && audioState.IsAnySessionActive && audioState.PeakLevel > 0.005f;

                    // Compute real single-core CPU usage delta across all matching PIDs
                    double cpuPercent = ComputeCpuPercentForPids(st, matchedPids, nowSwTicks);
                    bool cpuOrAudioActive = isAudioActive || cpuPercent > CpuWorkingThresholdPercent;

                    string jsonlDir = GetProviderJsonlDir(profile);
                    bool usesJsonl = !string.IsNullOrEmpty(jsonlDir);
                    bool hasJsonlFile = false;
                    DateTime jsonlWriteUtc = DateTime.MinValue;

                    if (usesJsonl)
                    {
                        var scan = GetCachedNewestJsonl(jsonlDir, nowUtc);
                        st.LastJsonlDir = jsonlDir;
                        st.LastJsonlDirExists = scan.DirExists;
                        st.LastJsonlPath = scan.NewestPath;
                        st.LastJsonlWriteUtc = scan.NewestWriteUtc;
                        if (!string.IsNullOrEmpty(scan.NewestPath) && scan.NewestWriteUtc > DateTime.MinValue)
                        {
                            hasJsonlFile = true;
                            jsonlWriteUtc = scan.NewestWriteUtc;
                        }
                    }
                    else
                    {
                        st.LastJsonlDir = "";
                        st.LastJsonlDirExists = false;
                        st.LastJsonlPath = "";
                        st.LastJsonlWriteUtc = DateTime.MinValue;
                    }

                    st.HasWindow = hasWindow;
                    st.IsForeground = isForeground;
                    st.BestWindowTitle = bestWin != null ? bestWin.Title : "";
                    st.BestHwnd = bestWin != null ? bestWin.Hwnd : IntPtr.Zero;
                    st.BestWindowCloaked = bestWin != null && bestWin.IsCloaked;
                    st.BestWindowPid = bestWin != null ? bestWin.Pid : 0;

                    var input = new TransitionInput
                    {
                        AppId = appId,
                        NowUtc = nowUtc,
                        HasWindow = hasWindow,
                        IsRunning = isRunning,
                        IsForeground = isForeground,
                        UsesJsonl = usesJsonl,
                        HasJsonlFile = hasJsonlFile,
                        JsonlWriteUtc = jsonlWriteUtc,
                        CpuOrAudioActive = cpuOrAudioActive,
                        AudioActiveNow = isAudioActive,
                        UnreadBadge = unreadBadge,
                        IsTrailingBadgeOnly = isTrailingBadgeOnly
                    };

                    bool firedDone;
                    var info = EvaluateStateTransition(st, input, out firedDone);
                    results[appId] = info;
                    if (firedDone)
                    {
                        eventsToFire.Add(appId);
                    }
                }

                // Prune dead PID metadata cache entries
                PrunePidMetaCache(activePids);

                // Prune trackers for removed profiles
                var staleTrackerIds = new List<string>();
                foreach (var k in _trackers.Keys)
                {
                    if (!activeProfileIds.Contains(k)) staleTrackerIds.Add(k);
                }
                foreach (var k in staleTrackerIds)
                {
                    _trackers.Remove(k);
                }
            }

            if (eventsToFire.Count > 0)
            {
                var handler = AgentFinishedInBackground;
                if (handler != null)
                {
                    foreach (var id in eventsToFire)
                    {
                        try { handler(id); } catch { }
                    }
                }
            }

            return results;
        }

        private static AgentActivityInfo EvaluateStateTransition(
            AppTrackerState st,
            TransitionInput input,
            out bool shouldFireDoneEvent)
        {
            shouldFireDoneEvent = false;
            bool wasDoneWaiting = st.DoneWaiting;
            bool wasInitialized = st.Initialized;
            st.Initialized = true;

            if (!input.HasWindow && !input.IsRunning)
            {
                st.IsWorking = false;
                st.WasWorkingByJsonl = false;
                st.WasWorkingByCpuAudio = false;
                st.HighCpuSinceUtc = null;
                st.WorkingSinceUtc = null;
                st.QuietSinceUtc = null;
                st.DoneWaiting = false;
                st.LastObservedBadge = "";
                st.AcknowledgedBadge = "";
                st.LastState = AgentActivityState.Offline;
                if (input.HasJsonlFile && !st.HasSeenInitialFile)
                {
                    st.HasSeenInitialFile = true;
                    st.LastSeenFileWriteUtc = input.JsonlWriteUtc;
                }
                return new AgentActivityInfo
                {
                    AppId = input.AppId,
                    State = AgentActivityState.Offline,
                    IsForeground = false,
                    HasWindow = false,
                    StatusLabel = "Offline",
                    LastActivityUtc = st.LastActivityUtc
                };
            }

            // Unread badge tracking
            bool newBadgeAppeared = false;
            if (string.IsNullOrEmpty(input.UnreadBadge))
            {
                st.LastObservedBadge = "";
                st.AcknowledgedBadge = "";
            }
            else
            {
                bool changed = !string.Equals(input.UnreadBadge, st.LastObservedBadge, StringComparison.Ordinal);
                st.LastObservedBadge = input.UnreadBadge;
                if (input.IsForeground)
                {
                    st.AcknowledgedBadge = input.UnreadBadge;
                }
                else if (wasInitialized && !string.Equals(input.UnreadBadge, st.AcknowledgedBadge, StringComparison.Ordinal))
                {
                    if (!input.IsTrailingBadgeOnly || changed)
                    {
                        newBadgeAppeared = true;
                    }
                }
                else if (!wasInitialized && !input.IsTrailingBadgeOnly)
                {
                    // Leading unread badge (e.g. "(1)" or "•") visible at startup in background:
                    // mark DoneWaiting without firing an unexpected startup chime.
                    st.DoneWaiting = true;
                }
            }

            // Foreground always acknowledges DoneWaiting
            if (input.IsForeground)
            {
                st.DoneWaiting = false;
                if (!string.IsNullOrEmpty(input.UnreadBadge))
                {
                    st.AcknowledgedBadge = input.UnreadBadge;
                }
            }

            // JSONL activity (Claude / Codex)
            bool jsonlWorking = false;
            bool jsonlUpdatedSinceLastSeen = false;
            bool jsonlTransitionedToQuiet = false;

            if (input.UsesJsonl && input.HasJsonlFile)
            {
                double ageSec = (input.NowUtc - input.JsonlWriteUtc).TotalSeconds;
                if (ageSec < 0) ageSec = 0;
                jsonlWorking = ageSec <= JsonlWorkingWindowSeconds;

                if (!st.HasSeenInitialFile)
                {
                    st.HasSeenInitialFile = true;
                    st.LastSeenFileWriteUtc = input.JsonlWriteUtc;
                }
                else if (input.JsonlWriteUtc > st.LastSeenFileWriteUtc)
                {
                    st.LastSeenFileWriteUtc = input.JsonlWriteUtc;
                    if (!jsonlWorking)
                    {
                        jsonlUpdatedSinceLastSeen = true;
                    }
                }

                if (st.WasWorkingByJsonl && !jsonlWorking)
                {
                    jsonlTransitionedToQuiet = true;
                }
                st.WasWorkingByJsonl = jsonlWorking;

                if (input.JsonlWriteUtc > st.LastActivityUtc)
                {
                    st.LastActivityUtc = input.JsonlWriteUtc;
                }
            }
            else
            {
                st.WasWorkingByJsonl = false;
            }

            // CPU / Audio activity (Antigravity, generic apps, and desktop apps without JSONL logs)
            bool cpuAudioWorking = false;
            bool cpuAudioTransitionedToQuiet = false;

            if (input.AudioActiveNow)
            {
                cpuAudioWorking = true;
                st.QuietSinceUtc = null;
                if (!st.HighCpuSinceUtc.HasValue) st.HighCpuSinceUtc = input.NowUtc;
                if (!st.WorkingSinceUtc.HasValue) st.WorkingSinceUtc = input.NowUtc;
                st.LastActivityUtc = input.NowUtc;
            }
            else if (input.CpuOrAudioActive)
            {
                st.QuietSinceUtc = null;
                if (!st.HighCpuSinceUtc.HasValue)
                {
                    st.HighCpuSinceUtc = input.NowUtc;
                }
                double sustainedSec = (input.NowUtc - st.HighCpuSinceUtc.Value).TotalSeconds;
                if (sustainedSec >= CpuStartSustainSeconds)
                {
                    cpuAudioWorking = true;
                    if (!st.WorkingSinceUtc.HasValue)
                    {
                        st.WorkingSinceUtc = st.HighCpuSinceUtc.Value;
                    }
                    st.LastActivityUtc = input.NowUtc;
                }
            }
            else
            {
                st.HighCpuSinceUtc = null;
                if (st.WasWorkingByCpuAudio)
                {
                    if (!st.QuietSinceUtc.HasValue)
                    {
                        st.QuietSinceUtc = input.NowUtc;
                    }
                    double quietSec = (input.NowUtc - st.QuietSinceUtc.Value).TotalSeconds;
                    if (quietSec >= CpuQuietDebounceSeconds)
                    {
                        double workedSec = st.WorkingSinceUtc.HasValue
                            ? (st.QuietSinceUtc.Value - st.WorkingSinceUtc.Value).TotalSeconds
                            : 0.0;
                        if (workedSec >= CpuMinWorkingForDoneSeconds)
                        {
                            cpuAudioTransitionedToQuiet = true;
                        }
                        st.WorkingSinceUtc = null;
                        st.QuietSinceUtc = null;
                    }
                    else
                    {
                        // Hold Working briefly during short pauses between tool calls
                        cpuAudioWorking = true;
                    }
                }
                else
                {
                    st.WorkingSinceUtc = null;
                    st.QuietSinceUtc = null;
                }
            }
            st.WasWorkingByCpuAudio = cpuAudioWorking;

            bool isWorkingNow = jsonlWorking || cpuAudioWorking;
            if (isWorkingNow)
            {
                st.IsWorking = true;
                st.DoneWaiting = false;
                st.LastState = AgentActivityState.Working;
                if (input.NowUtc > st.LastActivityUtc)
                {
                    st.LastActivityUtc = input.NowUtc;
                }
                return new AgentActivityInfo
                {
                    AppId = input.AppId,
                    State = AgentActivityState.Working,
                    IsForeground = input.IsForeground,
                    HasWindow = input.HasWindow,
                    StatusLabel = L.Working,
                    LastActivityUtc = st.LastActivityUtc
                };
            }

            st.IsWorking = false;

            if (!input.IsForeground && (jsonlTransitionedToQuiet || jsonlUpdatedSinceLastSeen || cpuAudioTransitionedToQuiet || newBadgeAppeared))
            {
                st.DoneWaiting = true;
                if (input.NowUtc > st.LastActivityUtc && (cpuAudioTransitionedToQuiet || newBadgeAppeared))
                {
                    st.LastActivityUtc = input.NowUtc;
                }
            }

            if (st.DoneWaiting)
            {
                st.LastState = AgentActivityState.DoneWaiting;
                if (!wasDoneWaiting && wasInitialized)
                {
                    shouldFireDoneEvent = true;
                }
                return new AgentActivityInfo
                {
                    AppId = input.AppId,
                    State = AgentActivityState.DoneWaiting,
                    IsForeground = input.IsForeground,
                    HasWindow = input.HasWindow,
                    StatusLabel = L.DoneWaiting,
                    LastActivityUtc = st.LastActivityUtc
                };
            }

            st.LastState = AgentActivityState.Idle;
            return new AgentActivityInfo
            {
                AppId = input.AppId,
                State = AgentActivityState.Idle,
                IsForeground = input.IsForeground,
                HasWindow = input.HasWindow,
                StatusLabel = L.Ready,
                LastActivityUtc = st.LastActivityUtc
            };
        }

        private static string GetProviderJsonlDir(TrackedAppProfile profile)
        {
            if (profile == null) return null;
            string prov = (profile.QuotaProvider ?? "").Trim().ToLowerInvariant();
            string id = (profile.Id ?? "").Trim().ToLowerInvariant();
            if (prov == "claude" || id == "claude")
            {
                return QuotaService.GetClaudeProjectsDir();
            }
            if (prov == "codex" || id == "codex")
            {
                return QuotaService.GetCodexSessionsDir();
            }
            return null;
        }

        private DirScanCacheEntry GetCachedNewestJsonl(string dirPath, DateTime nowUtc)
        {
            DirScanCacheEntry cached;
            if (_dirScanCache.TryGetValue(dirPath, out cached))
            {
                double maxAge = cached.DirExists ? JsonlScanCacheSeconds : MissingDirScanCacheSeconds;
                if ((nowUtc - cached.ScannedAtUtc).TotalSeconds < maxAge)
                {
                    return cached;
                }
            }

            var fresh = new DirScanCacheEntry { ScannedAtUtc = nowUtc };
            try
            {
                if (Directory.Exists(dirPath))
                {
                    fresh.DirExists = true;
                    string newestPath = "";
                    DateTime newestUtc = DateTime.MinValue;
                    var stack = new Stack<string>();
                    stack.Push(dirPath);

                    while (stack.Count > 0)
                    {
                        string current = stack.Pop();
                        try
                        {
                            string[] files = Directory.GetFiles(current, "*.jsonl");
                            for (int i = 0; i < files.Length; i++)
                            {
                                string f = files[i];
                                try
                                {
                                    DateTime wt = File.GetLastWriteTimeUtc(f);
                                    if (wt > newestUtc)
                                    {
                                        newestUtc = wt;
                                        newestPath = f;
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

                        try
                        {
                            string[] subDirs = Directory.GetDirectories(current);
                            for (int i = 0; i < subDirs.Length; i++)
                            {
                                string sub = subDirs[i];
                                try
                                {
                                    FileAttributes attrs = File.GetAttributes(sub);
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

                    fresh.NewestPath = newestPath;
                    fresh.NewestWriteUtc = newestUtc;
                }
            }
            catch
            {
            }

            _dirScanCache[dirPath] = fresh;
            return fresh;
        }

        private double ComputeCpuPercentForPids(AppTrackerState st, HashSet<int> matchedPids, long nowSwTicks)
        {
            if (matchedPids == null || matchedPids.Count == 0)
            {
                st.CpuSamples.Clear();
                st.LastCpuSampleSwTicks = nowSwTicks;
                st.LastCpuPercent = 0.0;
                return 0.0;
            }

            double elapsedSec = 0.0;
            if (st.LastCpuSampleSwTicks > 0 && Stopwatch.Frequency > 0)
            {
                elapsedSec = (double)(nowSwTicks - st.LastCpuSampleSwTicks) / (double)Stopwatch.Frequency;
                if (elapsedSec < MinCpuSampleElapsedSeconds)
                {
                    return st.LastCpuPercent;
                }
            }

            var nextSamples = new Dictionary<int, PidCpuSample>(matchedPids.Count);
            long deltaCpuTicks = 0;

            foreach (int pid in matchedPids)
            {
                if (pid <= 4 || pid == _currentPid) continue;
                long creation, kernel, user;
                if (!QueryProcessTimesRaw(pid, out creation, out kernel, out user)) continue;
                long total = kernel + user;
                nextSamples[pid] = new PidCpuSample { CreationTicks = creation, TotalCpuTicks = total };

                if (st.LastCpuSampleSwTicks > 0)
                {
                    PidCpuSample prev;
                    if (st.CpuSamples.TryGetValue(pid, out prev) &&
                        prev.CreationTicks == creation &&
                        total >= prev.TotalCpuTicks)
                    {
                        deltaCpuTicks += (total - prev.TotalCpuTicks);
                    }
                }
            }

            st.CpuSamples = nextSamples;
            st.LastCpuSampleSwTicks = nowSwTicks;

            if (elapsedSec <= 0.0)
            {
                st.LastCpuPercent = 0.0;
                return 0.0;
            }

            double pct = ((double)deltaCpuTicks / (elapsedSec * 10000000.0)) * 100.0;
            if (double.IsNaN(pct) || double.IsInfinity(pct) || pct < 0.0) pct = 0.0;
            st.LastCpuPercent = pct;
            return pct;
        }

        private void CollectMatchingPids(
            TrackedAppProfile profile,
            ProcessSnapshot procSnap,
            List<WindowInfo> windows,
            HashSet<int> matchedPids,
            DateTime nowUtc)
        {
            var windowTitleByPid = new Dictionary<int, string>();
            foreach (var w in windows)
            {
                if (w.Pid > 0 && !string.IsNullOrEmpty(w.Title) && !windowTitleByPid.ContainsKey(w.Pid))
                {
                    windowTitleByPid[w.Pid] = w.Title;
                }
            }

            bool hasPathKeywords = profile.PathKeywords != null && profile.PathKeywords.Count > 0;

            foreach (var kv in procSnap.NameByPid)
            {
                int pid = kv.Key;
                if (pid <= 4 || pid == _currentPid || matchedPids.Contains(pid)) continue;
                string procName = kv.Value ?? "";

                string winTitle;
                windowTitleByPid.TryGetValue(pid, out winTitle);

                var info = new AudioSessionInfo
                {
                    ProcessId = pid,
                    ProcessName = procName,
                    WindowTitle = winTitle ?? ""
                };

                FillAncestorNamesOnly(pid, procSnap, info);

                if (CoreAudioService.MatchesProfile(profile, info))
                {
                    matchedPids.Add(pid);
                    continue;
                }

                if (hasPathKeywords)
                {
                    bool worthPathCheck = _pidMetaCache.ContainsKey(pid) ||
                                          windowTitleByPid.ContainsKey(pid) ||
                                          procName.IndexOf("electron", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                          procName.IndexOf("node", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                          procName.IndexOf("code", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                          procName.IndexOf("app", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (worthPathCheck)
                    {
                        var meta = GetOrQueryPidMeta(pid, procSnap, nowUtc);
                        info.ExePath = meta.ExePath;
                        FillAncestorPathsFromCache(pid, procSnap, info, nowUtc);
                        if (CoreAudioService.MatchesProfile(profile, info))
                        {
                            matchedPids.Add(pid);
                        }
                    }
                }
            }
        }

        private AudioSessionInfo BuildForegroundMatchInfo(IntPtr fgHwnd, int fgPid, ProcessSnapshot procSnap, DateTime nowUtc)
        {
            if (fgHwnd == IntPtr.Zero || fgPid <= 4) return null;
            var meta = GetOrQueryPidMeta(fgPid, procSnap, nowUtc);
            var info = new AudioSessionInfo
            {
                ProcessId = fgPid,
                ProcessName = meta.ProcessName,
                ExePath = meta.ExePath,
                WindowTitle = ReadWindowTitle(fgHwnd)
            };
            FillAncestors(fgPid, procSnap, info, nowUtc);
            return info;
        }

        private static AudioSessionInfo BuildAudioSessionInfoFromWindow(WindowInfo w)
        {
            return new AudioSessionInfo
            {
                ProcessId = w.Pid,
                ProcessName = w.ProcessName,
                ExePath = w.ExePath,
                WindowTitle = w.Title,
                AncestorProcessNames = w.AncestorProcessNames,
                AncestorExePaths = w.AncestorExePaths
            };
        }

        private static int ScoreWindowForProfile(TrackedAppProfile profile, WindowInfo w, AudioSessionInfo wInfo)
        {
            int score = 0;
            if (!w.IsCloaked) score += 1000;
            if (!w.IsToolWindow) score += 500;
            if (!string.IsNullOrWhiteSpace(w.Title)) score += 250;
            if (!w.IsOwned) score += 120;

            string procNorm = CoreAudioService.NormalizeProcessName(w.ProcessName);
            bool directMatch = false;
            if (profile.ProcessNames != null)
            {
                foreach (var p in profile.ProcessNames)
                {
                    if (!string.IsNullOrWhiteSpace(p) &&
                        string.Equals(procNorm, CoreAudioService.NormalizeProcessName(p), StringComparison.OrdinalIgnoreCase))
                    {
                        directMatch = true;
                        break;
                    }
                }
            }
            if (!directMatch && !string.IsNullOrEmpty(w.ExePath) && profile.PathKeywords != null)
            {
                foreach (var kw in profile.PathKeywords)
                {
                    if (!string.IsNullOrWhiteSpace(kw) &&
                        w.ExePath.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        directMatch = true;
                        break;
                    }
                }
            }
            if (directMatch) score += 400;
            return score;
        }

        public bool FocusAppWindow(TrackedAppProfile profile)
        {
            if (profile == null) return false;

            var procSnap = CaptureProcessSnapshot();
            List<WindowInfo> windows;
            lock (_syncLock)
            {
                windows = EnumerateVisibleWindowsInternal(procSnap, DateTime.UtcNow);
                _lastWindows = windows;
            }

            WindowInfo best = null;
            int bestScore = int.MinValue;
            long bestArea = -1;

            foreach (var w in windows)
            {
                if (w.Pid == _currentPid || w.Hwnd == IntPtr.Zero) continue;
                if (!IsWindow(w.Hwnd) || !IsWindowVisible(w.Hwnd)) continue;

                var wInfo = BuildAudioSessionInfoFromWindow(w);
                if (!CoreAudioService.MatchesProfile(profile, wInfo)) continue;

                int score = ScoreWindowForProfile(profile, w, wInfo);
                if (score > bestScore || (score == bestScore && w.Area > bestArea))
                {
                    bestScore = score;
                    bestArea = w.Area;
                    best = w;
                }
            }

            if (best == null || best.Hwnd == IntPtr.Zero)
            {
                return false;
            }

            IntPtr hwnd = best.Hwnd;
            if (IsIconic(hwnd))
            {
                ShowWindow(hwnd, SW_RESTORE);
            }

            bool focused = false;
            uint ignoredPid1;
            uint ignoredPid2;
            IntPtr fgHwnd = GetForegroundWindow();
            uint fgThread = fgHwnd != IntPtr.Zero ? GetWindowThreadProcessId(fgHwnd, out ignoredPid1) : 0;
            uint targetThread = GetWindowThreadProcessId(hwnd, out ignoredPid2);
            uint currentThread = GetCurrentThreadId();
            bool attachedFg = false;
            bool attachedTarget = false;

            try
            {
                if (fgThread != 0 && fgThread != currentThread)
                {
                    attachedFg = AttachThreadInput(currentThread, fgThread, true);
                }
                if (targetThread != 0 && targetThread != currentThread && targetThread != fgThread)
                {
                    attachedTarget = AttachThreadInput(currentThread, targetThread, true);
                }

                BringWindowToTop(hwnd);
                focused = SetForegroundWindow(hwnd);
                if (!focused && GetForegroundWindow() == hwnd)
                {
                    focused = true;
                }
            }
            catch
            {
                focused = false;
            }
            finally
            {
                if (attachedTarget)
                {
                    try { AttachThreadInput(currentThread, targetThread, false); } catch { }
                }
                if (attachedFg)
                {
                    try { AttachThreadInput(currentThread, fgThread, false); } catch { }
                }
            }

            AcknowledgeAttention(profile.Id);
            return focused;
        }

        public void AcknowledgeAttention(string appId)
        {
            if (string.IsNullOrWhiteSpace(appId)) return;
            lock (_syncLock)
            {
                AppTrackerState st;
                if (_trackers.TryGetValue(appId, out st))
                {
                    st.DoneWaiting = false;
                    if (!string.IsNullOrEmpty(st.LastObservedBadge))
                    {
                        st.AcknowledgedBadge = st.LastObservedBadge;
                    }
                    if (st.LastState == AgentActivityState.DoneWaiting)
                    {
                        st.LastState = AgentActivityState.Idle;
                    }
                }
            }
        }

        public string FormatDiagnostics(List<TrackedAppProfile> profiles)
        {
            var sb = new StringBuilder();
            lock (_syncLock)
            {
                sb.AppendLine(string.Format("Erkannte sichtbare Fenster: {0}", _lastWindows.Count));
                if (profiles == null || profiles.Count == 0)
                {
                    sb.AppendLine("Keine überwachten App-Profile konfiguriert.");
                    return sb.ToString();
                }

                DateTime nowUtc = DateTime.UtcNow;
                foreach (var p in profiles)
                {
                    if (p == null || string.IsNullOrWhiteSpace(p.Id)) continue;
                    AppTrackerState st;
                    if (!_trackers.TryGetValue(p.Id, out st))
                    {
                        sb.AppendLine(string.Format("- {0} ({1}): noch nicht abgefragt", p.DisplayName, p.Id));
                        continue;
                    }

                    string winPart = st.HasWindow
                        ? string.Format("HWND=0x{0:X} PID={1}{2} Titel=\"{3}\"",
                            st.BestHwnd.ToInt64(),
                            st.BestWindowPid,
                            st.BestWindowCloaked ? " [cloaked]" : "",
                            TextHelpers.TruncateSafe(st.BestWindowTitle, 48, "..."))
                        : "kein Fenster";

                    string actAge = st.LastActivityUtc > DateTime.MinValue
                        ? string.Format("vor {0:0}s", Math.Max(0, (nowUtc - st.LastActivityUtc).TotalSeconds))
                        : "nie";

                    sb.AppendLine(string.Format("- {0}: {1} | FG={2} | CPU={3:0.0}% | Aktiv={4} | {5}",
                        p.DisplayName,
                        st.LastState,
                        st.IsForeground ? "ja" : "nein",
                        st.LastCpuPercent,
                        actAge,
                        winPart));

                    if (!string.IsNullOrEmpty(st.LastJsonlDir))
                    {
                        if (!st.LastJsonlDirExists)
                        {
                            sb.AppendLine("  JSONL: Ordner fehlt (" + st.LastJsonlDir + ")");
                        }
                        else if (string.IsNullOrEmpty(st.LastJsonlPath))
                        {
                            sb.AppendLine("  JSONL: keine .jsonl-Dateien (" + st.LastJsonlDir + ")");
                        }
                        else
                        {
                            double jAge = Math.Max(0, (nowUtc - st.LastJsonlWriteUtc).TotalSeconds);
                            sb.AppendLine(string.Format("  JSONL: {0} (vor {1:0.0}s)", Path.GetFileName(st.LastJsonlPath), jAge));
                        }
                    }
                }
            }
            return sb.ToString();
        }

        // ====================================================================
        // IN-MEMORY SUBTLE CHIME
        // ====================================================================

        public static void PlaySubtleDoneChime()
        {
            long nowSw = Stopwatch.GetTimestamp();
            lock (ChimeLock)
            {
                if (_lastChimeSwTicks > 0 && Stopwatch.Frequency > 0)
                {
                    double elapsedMs = ((double)(nowSw - _lastChimeSwTicks) * 1000.0) / (double)Stopwatch.Frequency;
                    if (elapsedMs >= 0.0 && elapsedMs < ChimeCooldownMs)
                    {
                        return;
                    }
                }
                _lastChimeSwTicks = nowSw;
            }

            byte[] wav = GetOrBuildDoneChimeWav();
            if (wav == null || wav.Length == 0) return;

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    using (var ms = new MemoryStream(wav, false))
                    using (var player = new SoundPlayer(ms))
                    {
                        player.PlaySync();
                    }
                }
                catch
                {
                    // Headless environments or disabled audio devices gracefully skip chime
                }
            });
        }

        private static byte[] GetOrBuildDoneChimeWav()
        {
            lock (ChimeLock)
            {
                if (_cachedChimeWav != null) return _cachedChimeWav;
                _cachedChimeWav = BuildDoneChimeWavBytes();
                return _cachedChimeWav;
            }
        }

        private static byte[] BuildDoneChimeWavBytes()
        {
            int totalSamples = (ChimeSampleRate * ChimeDurationMs) / 1000; // 7056 samples @ 44.1kHz
            int halfSamples = totalSamples / 2;
            int dataBytes = totalSamples * 2;
            int wavLength = 44 + dataBytes;

            byte[] buffer = new byte[wavLength];
            using (var ms = new MemoryStream(buffer, true))
            using (var bw = new BinaryWriter(ms, Encoding.ASCII))
            {
                // RIFF header
                bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                bw.Write(36 + dataBytes);
                bw.Write(Encoding.ASCII.GetBytes("WAVE"));

                // fmt chunk
                bw.Write(Encoding.ASCII.GetBytes("fmt "));
                bw.Write(16); // PCM chunk size
                bw.Write((short)1); // AudioFormat = PCM
                bw.Write((short)1); // NumChannels = Mono
                bw.Write(ChimeSampleRate); // SampleRate
                bw.Write(ChimeSampleRate * 2); // ByteRate
                bw.Write((short)2); // BlockAlign
                bw.Write((short)16); // BitsPerSample

                // data chunk
                bw.Write(Encoding.ASCII.GetBytes("data"));
                bw.Write(dataBytes);

                const double freqC6 = 1046.50;
                const double freqE6 = 1318.51;

                for (int i = 0; i < totalSamples; i++)
                {
                    double sampleVal = 0.0;

                    // First note: C6 (0..80ms) with gentle tail overlapping softly
                    if (i < halfSamples + (ChimeSampleRate * 15) / 1000)
                    {
                        double t = (double)i / ChimeSampleRate;
                        double noteLen = (double)(halfSamples + (ChimeSampleRate * 15) / 1000) / ChimeSampleRate;
                        double env = ComputeBellEnvelope(t, noteLen, 0.004, 18.0);
                        sampleVal += Math.Sin(2.0 * Math.PI * freqC6 * t) * env * 0.85;
                    }

                    // Second note: E6 (80..160ms)
                    if (i >= halfSamples)
                    {
                        double t = (double)(i - halfSamples) / ChimeSampleRate;
                        double noteLen = (double)(totalSamples - halfSamples) / ChimeSampleRate;
                        double env = ComputeBellEnvelope(t, noteLen, 0.004, 22.0);
                        sampleVal += Math.Sin(2.0 * Math.PI * freqE6 * t) * env;
                    }

                    double scaled = sampleVal * ChimeAmplitude * 32767.0;
                    if (scaled > 32767.0) scaled = 32767.0;
                    if (scaled < -32768.0) scaled = -32768.0;
                    bw.Write((short)Math.Round(scaled));
                }
            }
            return buffer;
        }

        private static double ComputeBellEnvelope(double t, double duration, double attackSec, double decayRate)
        {
            if (t <= 0.0 || t >= duration) return 0.0;
            double attack = t < attackSec ? (t / attackSec) : 1.0;
            double hannTail = 0.5 * (1.0 + Math.Cos(Math.PI * (t / duration)));
            double expDecay = Math.Exp(-decayRate * t);
            return attack * hannTail * expDecay;
        }

        // ====================================================================
        // SELF-TEST
        // ====================================================================

        public static string RunSelfTest()
        {
            var failures = new List<string>();

            // 1. Validate synthesized WAV buffer
            byte[] wav = BuildDoneChimeWavBytes();
            int expectedSamples = (ChimeSampleRate * ChimeDurationMs) / 1000;
            int expectedLen = 44 + expectedSamples * 2;
            if (wav == null || wav.Length != expectedLen)
            {
                failures.Add(string.Format("WAV length mismatch: got {0}, expected {1}", wav == null ? 0 : wav.Length, expectedLen));
            }
            else
            {
                string riff = Encoding.ASCII.GetString(wav, 0, 4);
                string wave = Encoding.ASCII.GetString(wav, 8, 4);
                string fmt = Encoding.ASCII.GetString(wav, 12, 4);
                string data = Encoding.ASCII.GetString(wav, 36, 4);
                int riffSize = BitConverter.ToInt32(wav, 4);
                short audioFmt = BitConverter.ToInt16(wav, 20);
                short channels = BitConverter.ToInt16(wav, 22);
                int sampleRate = BitConverter.ToInt32(wav, 24);
                short bitsPerSample = BitConverter.ToInt16(wav, 34);
                int dataSize = BitConverter.ToInt32(wav, 40);

                if (riff != "RIFF" || wave != "WAVE" || fmt != "fmt " || data != "data")
                    failures.Add("WAV magic headers invalid");
                if (riffSize != wav.Length - 8)
                    failures.Add("WAV RIFF size header mismatch");
                if (audioFmt != 1 || channels != 1 || sampleRate != ChimeSampleRate || bitsPerSample != 16)
                    failures.Add("WAV PCM format parameters mismatch");
                if (dataSize != expectedSamples * 2)
                    failures.Add("WAV data chunk size mismatch");

                int maxAbs = 0;
                for (int i = 44; i + 1 < wav.Length; i += 2)
                {
                    int abs = Math.Abs((int)BitConverter.ToInt16(wav, i));
                    if (abs > maxAbs) maxAbs = abs;
                }
                if (maxAbs < 1500 || maxAbs > 12000)
                {
                    failures.Add(string.Format("WAV peak amplitude out of gentle range: {0}", maxAbs));
                }
            }

            // 2. Validate Win32 window enumeration runs cleanly without crashing
            int winCount = 0;
            try
            {
                var svc = new AgentActivityService();
                var snap = CaptureProcessSnapshot();
                var wins = svc.EnumerateVisibleWindowsInternal(snap, DateTime.UtcNow);
                winCount = wins != null ? wins.Count : 0;
                if (wins == null) failures.Add("EnumerateVisibleWindows returned null");
            }
            catch (Exception ex)
            {
                failures.Add("Window enumeration threw: " + ex.Message);
            }

            // 3. Validate JSONL transition: Working -> DoneWaiting -> Acknowledge -> Idle
            DateTime t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            var st = new AppTrackerState { AppId = "claude" };
            bool fired;

            // Baseline old file -> Idle (no chime)
            var r0 = EvaluateStateTransition(st, new TransitionInput
            {
                AppId = "claude",
                NowUtc = t0,
                HasWindow = true,
                IsRunning = true,
                IsForeground = false,
                UsesJsonl = true,
                HasJsonlFile = true,
                JsonlWriteUtc = t0.AddMinutes(-30)
            }, out fired);
            if (r0.State != AgentActivityState.Idle || fired)
                failures.Add("Expected baseline Idle without event");

            // Active write (3s ago <= 14s) -> Working
            var r1 = EvaluateStateTransition(st, new TransitionInput
            {
                AppId = "claude",
                NowUtc = t0.AddSeconds(10),
                HasWindow = true,
                IsRunning = true,
                IsForeground = false,
                UsesJsonl = true,
                HasJsonlFile = true,
                JsonlWriteUtc = t0.AddSeconds(7)
            }, out fired);
            if (r1.State != AgentActivityState.Working || fired)
                failures.Add("Expected Working when JSONL mtime <= 14s");

            // Quiet (> 14s) in background -> DoneWaiting + fired ONCE
            var r2 = EvaluateStateTransition(st, new TransitionInput
            {
                AppId = "claude",
                NowUtc = t0.AddSeconds(25),
                HasWindow = true,
                IsRunning = true,
                IsForeground = false,
                UsesJsonl = true,
                HasJsonlFile = true,
                JsonlWriteUtc = t0.AddSeconds(7)
            }, out fired);
            if (r2.State != AgentActivityState.DoneWaiting || !fired)
                failures.Add("Expected DoneWaiting + single fire on Working -> quiet transition");

            // Subsequent quiet poll -> stays DoneWaiting, MUST NOT fire again
            var r3 = EvaluateStateTransition(st, new TransitionInput
            {
                AppId = "claude",
                NowUtc = t0.AddSeconds(30),
                HasWindow = true,
                IsRunning = true,
                IsForeground = false,
                UsesJsonl = true,
                HasJsonlFile = true,
                JsonlWriteUtc = t0.AddSeconds(7)
            }, out fired);
            if (r3.State != AgentActivityState.DoneWaiting || fired)
                failures.Add("Expected DoneWaiting without duplicate event");

            // Acknowledge -> Idle
            var ackSvc = new AgentActivityService();
            ackSvc._trackers["claude"] = st;
            ackSvc.AcknowledgeAttention("claude");
            var r4 = EvaluateStateTransition(st, new TransitionInput
            {
                AppId = "claude",
                NowUtc = t0.AddSeconds(32),
                HasWindow = true,
                IsRunning = true,
                IsForeground = false,
                UsesJsonl = true,
                HasJsonlFile = true,
                JsonlWriteUtc = t0.AddSeconds(7)
            }, out fired);
            if (r4.State != AgentActivityState.Idle || fired)
                failures.Add("Expected Idle after AcknowledgeAttention");

            // Missed quick update (new timestamp already > 14s old in background) -> DoneWaiting + fire
            var r5 = EvaluateStateTransition(st, new TransitionInput
            {
                AppId = "claude",
                NowUtc = t0.AddSeconds(60),
                HasWindow = true,
                IsRunning = true,
                IsForeground = false,
                UsesJsonl = true,
                HasJsonlFile = true,
                JsonlWriteUtc = t0.AddSeconds(40)
            }, out fired);
            if (r5.State != AgentActivityState.DoneWaiting || !fired)
                failures.Add("Expected DoneWaiting on newer quiet JSONL timestamp");

            // Foreground clears DoneWaiting automatically
            var r6 = EvaluateStateTransition(st, new TransitionInput
            {
                AppId = "claude",
                NowUtc = t0.AddSeconds(62),
                HasWindow = true,
                IsRunning = true,
                IsForeground = true,
                UsesJsonl = true,
                HasJsonlFile = true,
                JsonlWriteUtc = t0.AddSeconds(40)
            }, out fired);
            if (r6.State != AgentActivityState.Idle || fired)
                failures.Add("Expected Foreground to clear DoneWaiting -> Idle");

            // 4. Validate CPU sustained Working (>= 3s) -> DoneWaiting
            var stCpu = new AppTrackerState { AppId = "antigravity" };
            EvaluateStateTransition(stCpu, new TransitionInput
            {
                AppId = "antigravity", NowUtc = t0, HasWindow = true, IsRunning = true, IsForeground = false, CpuOrAudioActive = false
            }, out fired);
            EvaluateStateTransition(stCpu, new TransitionInput
            {
                AppId = "antigravity", NowUtc = t0.AddSeconds(1), HasWindow = true, IsRunning = true, IsForeground = false, CpuOrAudioActive = true
            }, out fired);
            var cWork = EvaluateStateTransition(stCpu, new TransitionInput
            {
                AppId = "antigravity", NowUtc = t0.AddSeconds(2.5), HasWindow = true, IsRunning = true, IsForeground = false, CpuOrAudioActive = true
            }, out fired);
            if (cWork.State != AgentActivityState.Working)
                failures.Add("Expected CPU Working after sustained > 6%");
            EvaluateStateTransition(stCpu, new TransitionInput
            {
                AppId = "antigravity", NowUtc = t0.AddSeconds(5), HasWindow = true, IsRunning = true, IsForeground = false, CpuOrAudioActive = false
            }, out fired);
            var cDone = EvaluateStateTransition(stCpu, new TransitionInput
            {
                AppId = "antigravity", NowUtc = t0.AddSeconds(7.5), HasWindow = true, IsRunning = true, IsForeground = false, CpuOrAudioActive = false
            }, out fired);
            if (cDone.State != AgentActivityState.DoneWaiting || !fired)
                failures.Add("Expected CPU DoneWaiting after >= 3s sustained work -> quiet");

            // 5. Validate unread badge regex
            bool tOnly;
            if (ExtractUnreadBadge("(1) Claude", out tOnly) != "(1)" || tOnly)
                failures.Add("Badge parse failed for '(1) Claude'");
            if (ExtractUnreadBadge("\u2022 Antigravity", out tOnly) != "\u2022" || tOnly)
                failures.Add("Badge parse failed for bullet prefix");
            if (!string.IsNullOrEmpty(ExtractUnreadBadge("(2026) Notes", out tOnly)))
                failures.Add("Badge parse false-positive on '(2026) Notes'");

            if (failures.Count > 0)
            {
                return "FAIL: " + string.Join(" | ", failures.ToArray());
            }
            return string.Format("PASS: WAV={0}B (RIFF/WAVE 44.1kHz 16-bit mono OK), Windows={1}, Transitions=OK, Badges=OK",
                wav.Length, winCount);
        }

        // ====================================================================
        // WINDOW & PROCESS HELPERS
        // ====================================================================

        private static string ExtractUnreadBadge(string title, out bool isTrailingOnly)
        {
            isTrailingOnly = false;
            if (string.IsNullOrWhiteSpace(title)) return "";
            string trimmed = title.Trim();
            if (trimmed[0] == '\u2022' || trimmed[0] == '\u25CF')
            {
                return trimmed[0].ToString();
            }

            Match lead = LeadingBadgeRegex.Match(trimmed);
            if (lead.Success)
            {
                return "(" + lead.Groups[1].Value + ")";
            }

            Match trail = TrailingBadgeRegex.Match(trimmed);
            if (trail.Success)
            {
                isTrailingOnly = true;
                return "(" + trail.Groups[1].Value + ")";
            }

            return "";
        }

        private List<WindowInfo> EnumerateVisibleWindowsInternal(ProcessSnapshot procSnap, DateTime nowUtc)
        {
            var list = new List<WindowInfo>();
            EnumWindowsProc callback = delegate(IntPtr hwnd, IntPtr lParam)
            {
                try
                {
                    if (!IsWindowVisible(hwnd)) return true;

                    int pid = GetWindowPid(hwnd);
                    if (pid <= 0 || pid == _currentPid) return true;

                    string title = ReadWindowTitle(hwnd);
                    int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
                    bool isTool = (exStyle & WS_EX_TOOLWINDOW) != 0 && (exStyle & WS_EX_APPWINDOW) == 0;
                    bool isOwned = GetWindow(hwnd, GW_OWNER) != IntPtr.Zero;
                    bool isCloaked = IsWindowCloaked(hwnd);
                    bool isIconic = IsIconic(hwnd);
                    long area = GetWindowArea(hwnd, isIconic);

                    // Skip zero-sized invisible helper windows unless minimized
                    if (!isIconic && area <= 0) return true;
                    // Skip empty-title toolwindows immediately
                    if (isTool && string.IsNullOrWhiteSpace(title)) return true;

                    var meta = GetOrQueryPidMeta(pid, procSnap, nowUtc);
                    var wi = new WindowInfo
                    {
                        Hwnd = hwnd,
                        Pid = pid,
                        Title = title,
                        ProcessName = meta.ProcessName,
                        ExePath = meta.ExePath,
                        IsVisible = true,
                        IsCloaked = isCloaked,
                        IsIconic = isIconic,
                        IsToolWindow = isTool,
                        IsOwned = isOwned,
                        Area = area
                    };

                    var tmpInfo = new AudioSessionInfo
                    {
                        AncestorProcessNames = wi.AncestorProcessNames,
                        AncestorExePaths = wi.AncestorExePaths
                    };
                    FillAncestors(pid, procSnap, tmpInfo, nowUtc);
                    list.Add(wi);
                }
                catch
                {
                }
                return true;
            };

            try
            {
                EnumWindows(callback, IntPtr.Zero);
            }
            catch
            {
            }
            finally
            {
                GC.KeepAlive(callback);
            }
            return list;
        }

        private void FillAncestorNamesOnly(int pid, ProcessSnapshot procSnap, AudioSessionInfo info)
        {
            int current = pid;
            var visited = new HashSet<int>();
            visited.Add(pid);
            for (int depth = 0; depth < 8; depth++)
            {
                int parent;
                if (!procSnap.ParentByPid.TryGetValue(current, out parent) || parent <= 4 || visited.Contains(parent))
                {
                    break;
                }
                visited.Add(parent);
                string pName;
                if (!procSnap.NameByPid.TryGetValue(parent, out pName) || string.IsNullOrEmpty(pName))
                {
                    break;
                }
                if (IsAncestorStopProcess(pName)) break;
                info.AncestorProcessNames.Add(pName);
                current = parent;
            }
        }

        private void FillAncestorPathsFromCache(int pid, ProcessSnapshot procSnap, AudioSessionInfo info, DateTime nowUtc)
        {
            int current = pid;
            var visited = new HashSet<int>();
            visited.Add(pid);
            for (int depth = 0; depth < 8; depth++)
            {
                int parent;
                if (!procSnap.ParentByPid.TryGetValue(current, out parent) || parent <= 4 || visited.Contains(parent))
                {
                    break;
                }
                visited.Add(parent);
                string pName;
                if (!procSnap.NameByPid.TryGetValue(parent, out pName) || string.IsNullOrEmpty(pName))
                {
                    break;
                }
                if (IsAncestorStopProcess(pName)) break;
                var meta = GetOrQueryPidMeta(parent, procSnap, nowUtc);
                if (!string.IsNullOrEmpty(meta.ExePath))
                {
                    info.AncestorExePaths.Add(meta.ExePath);
                }
                current = parent;
            }
        }

        private void FillAncestors(int pid, ProcessSnapshot procSnap, AudioSessionInfo info, DateTime nowUtc)
        {
            int current = pid;
            long currentStart = GetOrQueryPidMeta(pid, procSnap, nowUtc).CreationTicks;
            var visited = new HashSet<int>();
            visited.Add(pid);
            for (int depth = 0; depth < 8; depth++)
            {
                int parent;
                if (!procSnap.ParentByPid.TryGetValue(current, out parent) || parent <= 4 || visited.Contains(parent))
                {
                    break;
                }
                visited.Add(parent);
                string pName;
                if (!procSnap.NameByPid.TryGetValue(parent, out pName) || string.IsNullOrEmpty(pName))
                {
                    break;
                }
                if (IsAncestorStopProcess(pName)) break;

                var meta = GetOrQueryPidMeta(parent, procSnap, nowUtc);
                if (currentStart > 0 && meta.CreationTicks > 0 && meta.CreationTicks > currentStart)
                {
                    break;
                }
                info.AncestorProcessNames.Add(pName);
                if (!string.IsNullOrEmpty(meta.ExePath))
                {
                    info.AncestorExePaths.Add(meta.ExePath);
                }
                current = parent;
                if (meta.CreationTicks > 0) currentStart = meta.CreationTicks;
            }
        }

        private static bool IsAncestorStopProcess(string pName)
        {
            if (string.IsNullOrEmpty(pName)) return true;
            return string.Equals(pName, "explorer", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(pName, "services", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(pName, "svchost", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(pName, "cmd", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(pName, "powershell", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(pName, "pwsh", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(pName, "windowsterminal", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(pName, "conhost", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(pName, "bash", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(pName, "wsl", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(pName, "wslhost", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(pName, "runtimebroker", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(pName, "sihost", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(pName, "taskhostw", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(pName, "wininit", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(pName, "lsass", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(pName, "csrss", StringComparison.OrdinalIgnoreCase);
        }

        private PidMetaCacheEntry GetOrQueryPidMeta(int pid, ProcessSnapshot procSnap, DateTime nowUtc)
        {
            PidMetaCacheEntry cached;
            if (_pidMetaCache.TryGetValue(pid, out cached))
            {
                if ((nowUtc - cached.CachedAtUtc).TotalSeconds < 15.0)
                {
                    if (string.IsNullOrEmpty(cached.ProcessName))
                    {
                        string snapName;
                        if (procSnap.NameByPid.TryGetValue(pid, out snapName)) cached.ProcessName = snapName;
                    }
                    return cached;
                }
            }

            string name = "";
            procSnap.NameByPid.TryGetValue(pid, out name);
            string exePath = "";
            long creationTicks = 0;

            IntPtr hProc = IntPtr.Zero;
            try
            {
                hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (hProc != IntPtr.Zero)
                {
                    var sb = new StringBuilder(1024);
                    int size = sb.Capacity;
                    if (QueryFullProcessImageName(hProc, 0, sb, ref size))
                    {
                        exePath = sb.ToString(0, size);
                    }
                    long exit, kernel, user;
                    GetProcessTimes(hProc, out creationTicks, out exit, out kernel, out user);
                }
            }
            catch
            {
            }
            finally
            {
                if (hProc != IntPtr.Zero) CloseHandle(hProc);
            }

            if (string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(exePath))
            {
                name = CoreAudioService.NormalizeProcessName(exePath);
            }

            var entry = new PidMetaCacheEntry
            {
                ProcessName = name ?? "",
                ExePath = exePath ?? "",
                CreationTicks = creationTicks,
                CachedAtUtc = nowUtc
            };
            _pidMetaCache[pid] = entry;
            return entry;
        }

        private void PrunePidMetaCache(HashSet<int> activePids)
        {
            if (_pidMetaCache.Count == 0) return;
            var dead = new List<int>();
            foreach (int pid in _pidMetaCache.Keys)
            {
                if (!activePids.Contains(pid)) dead.Add(pid);
            }
            foreach (int pid in dead)
            {
                _pidMetaCache.Remove(pid);
            }
        }

        private static ProcessSnapshot CaptureProcessSnapshot()
        {
            var snap = new ProcessSnapshot();
            IntPtr hSnap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (hSnap != IntPtr.Zero && hSnap != new IntPtr(-1))
            {
                try
                {
                    var entry = new PROCESSENTRY32();
                    entry.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32));
                    if (Process32First(hSnap, ref entry))
                    {
                        do
                        {
                            int pid = (int)entry.th32ProcessID;
                            int ppid = (int)entry.th32ParentProcessID;
                            snap.ParentByPid[pid] = ppid;
                            snap.NameByPid[pid] = CoreAudioService.NormalizeProcessName(entry.szExeFile);
                        } while (Process32Next(hSnap, ref entry));
                    }
                }
                finally
                {
                    CloseHandle(hSnap);
                }
            }
            return snap;
        }

        // ---- Commands started by the agents (builds, trainings, ...) that still use the CPU ----

        private const double CommandBusyPercent = 10.0; // of one core. Idle helpers such as MCP servers stay below 1 %
        private const double CommandBusyWindowSeconds = 60.0;

        private class CommandCpuSlice
        {
            public long EndTicks;
            public double WallSeconds;
            public double CpuSeconds;
        }

        private readonly List<CommandCpuSlice> _commandCpu = new List<CommandCpuSlice>();
        private Dictionary<int, PidCpuSample> _commandSamples = new Dictionary<int, PidCpuSample>();
        private long _commandSampleSwTicks;
        private long _commandSampleFileTime;

        /// <summary>Average over the last minute. Not thread-safe: call it from one task at a time.</summary>
        public bool AgentCommandsBusy()
        {
            long nowSw = Stopwatch.GetTimestamp();
            long nowFileTime = DateTime.UtcNow.ToFileTimeUtc();
            double wall = _commandSampleSwTicks == 0 ? 0 : (double)(nowSw - _commandSampleSwTicks) / Stopwatch.Frequency;
            if (wall > CommandBusyWindowSeconds)
            {
                // Not asked for a while: old samples say nothing about the last minute
                _commandCpu.Clear();
                _commandSamples.Clear();
                wall = 0;
            }

            var snap = CaptureProcessSnapshot();
            var next = new Dictionary<int, PidCpuSample>();
            long usedTicks = 0;
            foreach (var kv in snap.NameByPid)
            {
                if (kv.Key == _currentPid || !IsAgentCommand(kv.Key, snap)) continue;
                long creation, kernel, user;
                if (!QueryProcessTimesRaw(kv.Key, out creation, out kernel, out user)) continue;
                long total = kernel + user;
                next[kv.Key] = new PidCpuSample { CreationTicks = creation, TotalCpuTicks = total };

                PidCpuSample before;
                if (_commandSamples.TryGetValue(kv.Key, out before) && before.CreationTicks == creation)
                {
                    usedTicks += Math.Max(0, total - before.TotalCpuTicks);
                }
                else if (wall > 0 && creation >= _commandSampleFileTime)
                {
                    usedTicks += total; // started since the last look
                }
            }
            _commandSamples = next;
            _commandSampleSwTicks = nowSw;
            _commandSampleFileTime = nowFileTime;

            if (wall > 0)
            {
                _commandCpu.Add(new CommandCpuSlice { EndTicks = nowSw, WallSeconds = wall, CpuSeconds = usedTicks / 10000000.0 });
            }
            _commandCpu.RemoveAll(delegate(CommandCpuSlice s)
            {
                return (double)(nowSw - s.EndTicks) / Stopwatch.Frequency >= CommandBusyWindowSeconds;
            });

            double wallSum = 0, cpuSum = 0;
            foreach (var s in _commandCpu)
            {
                wallSum += s.WallSeconds;
                cpuSum += s.CpuSeconds;
            }
            return wallSum > 0 && cpuSum / wallSum * 100.0 >= CommandBusyPercent;
        }

        private static bool IsAgentProcessName(string name)
        {
            return string.Equals(name, "claude", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "codex", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "antigravity", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsAgentCommand(int pid, ProcessSnapshot snap)
        {
            string name;
            if (!snap.NameByPid.TryGetValue(pid, out name) || IsAgentProcessName(name)) return false;
            // Antigravity's own engine, busy with indexing at times
            if (name.StartsWith("language_server", StringComparison.OrdinalIgnoreCase)) return false;

            int current = pid;
            for (int depth = 0; depth < 16; depth++)
            {
                int parent;
                if (!snap.ParentByPid.TryGetValue(current, out parent) || parent <= 4 || parent == current) return false;
                if (!snap.NameByPid.TryGetValue(parent, out name)) return false;
                if (IsAgentProcessName(name)) return true;
                current = parent;
            }
            return false;
        }

        private static bool QueryProcessTimesRaw(int pid, out long creationTicks, out long kernelTicks, out long userTicks)
        {
            creationTicks = 0;
            kernelTicks = 0;
            userTicks = 0;
            IntPtr hProc = IntPtr.Zero;
            try
            {
                hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (hProc == IntPtr.Zero) return false;
                long exitTicks;
                return GetProcessTimes(hProc, out creationTicks, out exitTicks, out kernelTicks, out userTicks);
            }
            catch
            {
                return false;
            }
            finally
            {
                if (hProc != IntPtr.Zero) CloseHandle(hProc);
            }
        }

        private static int GetWindowPid(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return 0;
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            return (int)pid;
        }

        private static string ReadWindowTitle(IntPtr hwnd)
        {
            try
            {
                int len = GetWindowTextLength(hwnd);
                if (len <= 0) return "";
                if (len > 512) len = 512;
                var sb = new StringBuilder(len + 1);
                int copied = GetWindowText(hwnd, sb, sb.Capacity);
                if (copied > 0) return sb.ToString(0, copied);
            }
            catch
            {
            }
            return "";
        }

        private static long GetWindowArea(IntPtr hwnd, bool isIconic)
        {
            try
            {
                RECT r;
                if (isIconic)
                {
                    var wp = new WINDOWPLACEMENT();
                    wp.length = Marshal.SizeOf(typeof(WINDOWPLACEMENT));
                    if (GetWindowPlacement(hwnd, ref wp))
                    {
                        r = wp.rcNormalPosition;
                        long w = Math.Max(0, r.Right - r.Left);
                        long h = Math.Max(0, r.Bottom - r.Top);
                        return w * h;
                    }
                }
                if (GetWindowRect(hwnd, out r))
                {
                    long w = Math.Max(0, r.Right - r.Left);
                    long h = Math.Max(0, r.Bottom - r.Top);
                    return w * h;
                }
            }
            catch
            {
            }
            return 0;
        }

        private static bool IsWindowCloaked(IntPtr hwnd)
        {
            try
            {
                int cloaked = 0;
                int hr = DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out cloaked, sizeof(int));
                return hr == 0 && cloaked != 0;
            }
            catch
            {
                return false;
            }
        }

        // ====================================================================
        // WIN32 P/INVOKE
        // ====================================================================

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPLACEMENT
        {
            public int length;
            public int flags;
            public int showCmd;
            public POINT ptMinPosition;
            public POINT ptMaxPosition;
            public RECT rcNormalPosition;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, [MarshalAs(UnmanagedType.Bool)] bool fAttach);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessId();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetProcessTimes(IntPtr hProcess, out long lpCreationTime, out long lpExitTime, out long lpKernelTime, out long lpUserTime);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);
    }
}
