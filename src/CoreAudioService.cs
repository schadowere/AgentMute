using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AIOverseer
{
    public class CoreAudioService : IDisposable
    {
        private const uint DEVICE_STATE_ACTIVE = 0x00000001;
        private const uint CLSCTX_ALL = 23;
        private const uint STGM_READ = 0;
        private const uint TH32CS_SNAPPROCESS = 0x00000002;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const int MaxEnforcedIds = 2048;

        private static Guid EventContext = new Guid("9B4B6B71-2E68-4A0C-9F6A-3D4A1F7F1D01");
        private static readonly Guid IID_IAudioSessionManager2 = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

        private static readonly HashSet<string> GenericBrowsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "chrome", "msedge", "firefox", "brave", "brave-browser", "opera", "vivaldi",
            "arc", "waterfox", "zen", "iexplore", "chromium", "thorium", "librewolf",
            "floorp", "comet", "sidekick"
        };

        private static readonly HashSet<string> AncestorStopProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "services", "svchost", "cmd", "powershell", "pwsh",
            "windowsterminal", "conhost", "bash", "wsl", "wslhost",
            "runtimebroker", "sihost", "taskhostw", "wininit", "lsass", "csrss"
        };

        private readonly object _syncLock = new object();
        private IMMDeviceEnumerator _enumerator;
        private DeviceNotificationSink _deviceSink;
        private readonly List<RegisteredManager> _registeredManagers = new List<RegisteredManager>();
        private readonly HashSet<string> _enforcedInstanceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _deviceNameCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private List<TrackedAppProfile> _stickyProfilesSnapshot = new List<TrackedAppProfile>();
        private bool _stickyGlobalEnabled = true;
        private int _devicesDirty;
        private volatile bool _disposed;

        public event Action SessionsChanged;

        private class RegisteredManager
        {
            public IAudioSessionManager2 Manager;
            public SessionNotificationSink Sink;
        }

        private class ProcessSnapshot
        {
            public Dictionary<int, int> ParentByPid = new Dictionary<int, int>();
            public Dictionary<int, string> NameByPid = new Dictionary<int, string>();
            public Dictionary<int, string> ExePathCache = new Dictionary<int, string>();
            public Dictionary<int, long> StartTicksCache = new Dictionary<int, long>();
            public Dictionary<int, string> WindowTitleByPid = new Dictionary<int, string>();
        }

        public CoreAudioService()
        {
            InitializeCom();
        }

        ~CoreAudioService()
        {
            DisposeInternal();
        }

        private void InitializeCom()
        {
            try
            {
                _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                _deviceSink = new DeviceNotificationSink(this);
                _enumerator.RegisterEndpointNotificationCallback(_deviceSink);
                HookAllActiveDeviceNotifications();
            }
            catch
            {
                // Environments without an audio service will gracefully return empty snapshots
            }
        }

        public void UpdateStickyProfiles(List<TrackedAppProfile> profiles, bool stickyGlobal)
        {
            var copy = new List<TrackedAppProfile>();
            if (profiles != null)
            {
                foreach (var p in profiles)
                {
                    if (p != null) copy.Add(p.DeepClone());
                }
            }

            lock (_syncLock)
            {
                _stickyProfilesSnapshot = copy;
                _stickyGlobalEnabled = stickyGlobal;
            }
        }

        public void ClearEnforcedCache()
        {
            lock (_syncLock)
            {
                _enforcedInstanceIds.Clear();
            }
        }

        private void RefreshDeviceHooksIfDirty()
        {
            if (Interlocked.Exchange(ref _devicesDirty, 0) == 1)
            {
                lock (_syncLock)
                {
                    _deviceNameCache.Clear();
                }
                HookAllActiveDeviceNotifications();
            }
        }

        private void HookAllActiveDeviceNotifications()
        {
            if (_disposed) return;
            var enumerator = _enumerator;
            if (enumerator == null) return;

            // Swap out old managers under lock, then unregister & release OUTSIDE lock to prevent AB-BA deadlock
            List<RegisteredManager> oldManagers;
            lock (_syncLock)
            {
                if (_disposed) return;
                oldManagers = new List<RegisteredManager>(_registeredManagers);
                _registeredManagers.Clear();
            }
            ReleaseRegisteredManagers(oldManagers);

            var newManagers = new List<RegisteredManager>();
            IMMDeviceCollection collection = null;
            try
            {
                if (enumerator.EnumAudioEndpoints(EDataFlow.eRender, DEVICE_STATE_ACTIVE, out collection) != 0 || collection == null)
                {
                    return;
                }

                uint count;
                collection.GetCount(out count);
                for (uint i = 0; i < count; i++)
                {
                    if (_disposed) break;
                    IMMDevice device = null;
                    object mgrObj = null;
                    IAudioSessionManager2 mgr = null;
                    bool added = false;

                    try
                    {
                        if (collection.Item(i, out device) != 0 || device == null) continue;
                        Guid iid = IID_IAudioSessionManager2;
                        if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out mgrObj) != 0 || mgrObj == null) continue;

                        mgr = mgrObj as IAudioSessionManager2;
                        if (mgr == null) continue;

                        var sink = new SessionNotificationSink(this);
                        if (mgr.RegisterSessionNotification(sink) == 0)
                        {
                            // WASAPI requires enumerating once right after RegisterSessionNotification
                            // so OnSessionCreated events are actually delivered.
                            IAudioSessionEnumerator enumInit = null;
                            try
                            {
                                if (mgr.GetSessionEnumerator(out enumInit) == 0 && enumInit != null)
                                {
                                    int dummyCount;
                                    enumInit.GetCount(out dummyCount);
                                }
                            }
                            finally
                            {
                                ReleaseCom(enumInit);
                            }

                            newManagers.Add(new RegisteredManager { Manager = mgr, Sink = sink });
                            added = true;
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        if (!added)
                        {
                            if (mgr != null) ReleaseCom(mgr);
                            else if (mgrObj != null) ReleaseCom(mgrObj);
                        }
                        ReleaseCom(device);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                ReleaseCom(collection);
            }

            bool discardNew = false;
            lock (_syncLock)
            {
                if (_disposed)
                {
                    discardNew = true;
                }
                else
                {
                    _registeredManagers.AddRange(newManagers);
                }
            }

            if (discardNew)
            {
                ReleaseRegisteredManagers(newManagers);
            }
        }

        private static void ReleaseRegisteredManagers(List<RegisteredManager> list)
        {
            if (list == null) return;
            foreach (var reg in list)
            {
                try
                {
                    if (reg.Manager != null && reg.Sink != null)
                    {
                        reg.Manager.UnregisterSessionNotification(reg.Sink);
                    }
                }
                catch
                {
                }
                ReleaseCom(reg.Manager);
            }
        }

        // Keep WASAPI callback thread ultra-fast: NO CaptureProcessSnapshot, NO device enumeration, NO blocking locks.
        private void OnWasapiSessionCreated(IAudioSessionControl newSession)
        {
            if (_disposed || newSession == null) return;
            try
            {
                var ctrl2 = newSession as IAudioSessionControl2;
                if (ctrl2 != null)
                {
                    // Never auto-mute Windows System Sounds
                    if (ctrl2.IsSystemSoundsSession() == 0)
                    {
                        NotifySessionsChanged();
                        return;
                    }

                    uint pid;
                    ctrl2.GetProcessId(out pid);
                    if (pid > 0)
                    {
                        string instanceId = null;
                        ctrl2.GetSessionInstanceIdentifier(out instanceId);
                        string displayName = null;
                        ctrl2.GetDisplayName(out displayName);

                        // Fast single-PID lookup (~0.2ms, zero process snapshot overhead)
                        var info = new AudioSessionInfo
                        {
                            ProcessId = (int)pid,
                            ProcessName = TryGetProcessNameDirect((int)pid),
                            ExePath = QueryProcessExePath((int)pid),
                            DisplayName = displayName ?? "",
                            SessionInstanceId = instanceId ?? ""
                        };

                        List<TrackedAppProfile> profilesSnapshot;
                        bool stickyEnabled;
                        lock (_syncLock)
                        {
                            profilesSnapshot = _stickyProfilesSnapshot;
                            stickyEnabled = _stickyGlobalEnabled;
                        }

                        bool shouldMute = false;
                        if (stickyEnabled && profilesSnapshot != null)
                        {
                            foreach (var profile in profilesSnapshot)
                            {
                                if (profile.DesiredMuted && profile.StickyMute && MatchesProfile(profile, info))
                                {
                                    shouldMute = true;
                                    break;
                                }
                            }
                        }

                        if (shouldMute)
                        {
                            var vol = newSession as ISimpleAudioVolume;
                            if (vol != null)
                            {
                                Guid ctx = EventContext;
                                // Only cache instanceId AFTER SetMute succeeds (S_OK)
                                if (vol.SetMute(true, ref ctx) == 0 && !string.IsNullOrEmpty(instanceId))
                                {
                                    lock (_syncLock)
                                    {
                                        if (_enforcedInstanceIds.Count < MaxEnforcedIds)
                                        {
                                            _enforcedInstanceIds.Add(instanceId);
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
            }

            NotifySessionsChanged();
        }

        // Never call COM enumeration/activation inside IMMNotificationClient callbacks (MSDN requirement)
        private void OnDevicesChangedFromCallback()
        {
            if (_disposed) return;
            Interlocked.Exchange(ref _devicesDirty, 1);
            NotifySessionsChanged();
        }

        private void NotifySessionsChanged()
        {
            var handler = SessionsChanged;
            if (handler != null)
            {
                try { handler(); } catch { }
            }
        }

        public int GetActiveRenderDeviceCount()
        {
            var enumerator = _enumerator;
            if (_disposed || enumerator == null) return 0;
            IMMDeviceCollection collection = null;
            try
            {
                if (enumerator.EnumAudioEndpoints(EDataFlow.eRender, DEVICE_STATE_ACTIVE, out collection) == 0 && collection != null)
                {
                    uint count;
                    collection.GetCount(out count);
                    return (int)count;
                }
            }
            catch
            {
            }
            finally
            {
                ReleaseCom(collection);
            }
            return 0;
        }

        // Single-pass unified refresh: 1 process snapshot + 1 WASAPI walk + sticky enforcement + cache pruning.
        public void CaptureUnifiedSnapshot(
            List<TrackedAppProfile> profiles,
            bool stickyGlobal,
            out List<AudioSessionInfo> sessions,
            out Dictionary<string, AppAudioState> states)
        {
            RefreshDeviceHooksIfDirty();

            var procSnap = CaptureProcessSnapshot();
            sessions = EnumerateSessionsAndEnforceSticky(procSnap, profiles, stickyGlobal);
            states = ComputeTrackedAppStatesInternal(profiles, stickyGlobal, sessions, procSnap);
        }

        public List<AudioSessionInfo> GetAudioSessions()
        {
            RefreshDeviceHooksIfDirty();
            var procSnap = CaptureProcessSnapshot();
            return EnumerateSessionsAndEnforceSticky(procSnap, null, false);
        }

        public int EnforceStickyMutes(List<TrackedAppProfile> profiles, bool stickyGlobal)
        {
            if (!stickyGlobal || profiles == null || _disposed || _enumerator == null) return 0;
            RefreshDeviceHooksIfDirty();
            int newlyMuted = 0;
            var procSnap = CaptureProcessSnapshot();
            EnumerateSessionsAndEnforceSticky(procSnap, profiles, stickyGlobal, out newlyMuted);
            return newlyMuted;
        }

        private List<AudioSessionInfo> EnumerateSessionsAndEnforceSticky(
            ProcessSnapshot procSnap,
            List<TrackedAppProfile> stickyProfiles,
            bool stickyGlobal)
        {
            int ignored;
            return EnumerateSessionsAndEnforceSticky(procSnap, stickyProfiles, stickyGlobal, out ignored);
        }

        private List<AudioSessionInfo> EnumerateSessionsAndEnforceSticky(
            ProcessSnapshot procSnap,
            List<TrackedAppProfile> stickyProfiles,
            bool stickyGlobal,
            out int newlyMutedCount)
        {
            newlyMutedCount = 0;
            var results = new List<AudioSessionInfo>();
            var enumerator = _enumerator;
            if (_disposed || enumerator == null) return results;

            List<TrackedAppProfile> activeSticky = null;
            if (stickyGlobal && stickyProfiles != null)
            {
                activeSticky = new List<TrackedAppProfile>();
                foreach (var p in stickyProfiles)
                {
                    if (p != null && p.DesiredMuted && p.StickyMute)
                    {
                        activeSticky.Add(p);
                    }
                }
                if (activeSticky.Count == 0) activeSticky = null;
            }

            var liveInstanceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            IMMDeviceCollection collection = null;
            try
            {
                if (enumerator.EnumAudioEndpoints(EDataFlow.eRender, DEVICE_STATE_ACTIVE, out collection) != 0 || collection == null)
                {
                    return results;
                }

                uint devCount;
                collection.GetCount(out devCount);

                for (uint d = 0; d < devCount; d++)
                {
                    IMMDevice device = null;
                    object mgrObj = null;
                    IAudioSessionManager2 mgr = null;
                    IAudioSessionEnumerator sessionEnum = null;

                    try
                    {
                        if (collection.Item(d, out device) != 0 || device == null) continue;
                        string devId = "";
                        device.GetId(out devId);
                        string devName = GetCachedDeviceFriendlyName(devId, device);

                        Guid iid = IID_IAudioSessionManager2;
                        if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out mgrObj) != 0 || mgrObj == null) continue;
                        mgr = mgrObj as IAudioSessionManager2;
                        if (mgr == null) continue;

                        if (mgr.GetSessionEnumerator(out sessionEnum) != 0 || sessionEnum == null) continue;

                        int sessionCount;
                        sessionEnum.GetCount(out sessionCount);

                        for (int s = 0; s < sessionCount; s++)
                        {
                            IAudioSessionControl ctrl = null;
                            try
                            {
                                if (sessionEnum.GetSession(s, out ctrl) != 0 || ctrl == null) continue;

                                AudioSessionState state;
                                ctrl.GetState(out state);
                                if (state == AudioSessionState.Expired) continue;

                                var ctrl2 = ctrl as IAudioSessionControl2;
                                var vol = ctrl as ISimpleAudioVolume;
                                var meter = ctrl as IAudioMeterInformation;
                                if (ctrl2 == null || vol == null) continue;

                                bool isSysSounds = (ctrl2.IsSystemSoundsSession() == 0);
                                uint pid;
                                ctrl2.GetProcessId(out pid);

                                string displayName;
                                ctrl.GetDisplayName(out displayName);
                                string sessionId;
                                ctrl2.GetSessionIdentifier(out sessionId);
                                string instanceId;
                                ctrl2.GetSessionInstanceIdentifier(out instanceId);

                                if (!string.IsNullOrEmpty(instanceId))
                                {
                                    liveInstanceIds.Add(instanceId);
                                }

                                bool muted;
                                vol.GetMute(out muted);
                                float volume;
                                vol.GetMasterVolume(out volume);
                                float peak = 0f;
                                if (meter != null && state == AudioSessionState.Active)
                                {
                                    meter.GetPeakValue(out peak);
                                }

                                var info = BuildSessionProcessInfo((int)pid, displayName, instanceId, procSnap);
                                info.DeviceId = devId;
                                info.DeviceName = devName;
                                info.SessionIdentifier = sessionId;
                                info.IsSystemSounds = isSysSounds;
                                info.IsActive = (state == AudioSessionState.Active);
                                info.IsMuted = muted;
                                info.Volume = Clamp01(volume);
                                info.PeakLevel = Clamp01(peak);

                                if (isSysSounds && string.IsNullOrEmpty(info.ProcessName))
                                {
                                    info.ProcessName = "SystemSounds";
                                }

                                // Enforce sticky mute in the exact same WASAPI pass!
                                if (activeSticky != null && !isSysSounds)
                                {
                                    bool matchesSticky = false;
                                    foreach (var sp in activeSticky)
                                    {
                                        if (MatchesProfile(sp, info))
                                        {
                                            matchesSticky = true;
                                            break;
                                        }
                                    }

                                    if (matchesSticky)
                                    {
                                        bool alreadyEnforced;
                                        lock (_syncLock)
                                        {
                                            alreadyEnforced = !string.IsNullOrEmpty(instanceId) && _enforcedInstanceIds.Contains(instanceId);
                                        }

                                        if (!alreadyEnforced)
                                        {
                                            if (muted)
                                            {
                                                AddEnforcedId(instanceId);
                                            }
                                            else
                                            {
                                                Guid ctx = EventContext;
                                                if (vol.SetMute(true, ref ctx) == 0)
                                                {
                                                    info.IsMuted = true;
                                                    newlyMutedCount++;
                                                    AddEnforcedId(instanceId);
                                                }
                                            }
                                        }
                                    }
                                }

                                results.Add(info);
                            }
                            catch
                            {
                            }
                            finally
                            {
                                ReleaseCom(ctrl);
                            }
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        ReleaseCom(sessionEnum);
                        if (mgr != null) ReleaseCom(mgr);
                        else if (mgrObj != null) ReleaseCom(mgrObj);
                        ReleaseCom(device);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                ReleaseCom(collection);
            }

            // Prune expired/dead session IDs so _enforcedInstanceIds never leaks unbounded over weeks
            lock (_syncLock)
            {
                if (_enforcedInstanceIds.Count > 0)
                {
                    _enforcedInstanceIds.IntersectWith(liveInstanceIds);
                }
            }

            return results;
        }

        private void AddEnforcedId(string instanceId)
        {
            if (string.IsNullOrEmpty(instanceId)) return;
            lock (_syncLock)
            {
                if (_enforcedInstanceIds.Count < MaxEnforcedIds)
                {
                    _enforcedInstanceIds.Add(instanceId);
                }
            }
        }

        public int SetMuteForProfile(TrackedAppProfile profile, bool mute)
        {
            var enumerator = _enumerator;
            if (profile == null || _disposed || enumerator == null) return 0;
            int changed = 0;
            var procSnap = CaptureProcessSnapshot();

            ForEachMatchingSession(enumerator, procSnap,
                delegate(AudioSessionInfo info) { return !info.IsSystemSounds && MatchesProfile(profile, info); },
                delegate(AudioSessionInfo info, ISimpleAudioVolume vol)
                {
                    Guid ctx = EventContext;
                    if (vol.SetMute(mute, ref ctx) == 0)
                    {
                        changed++;
                        if (!string.IsNullOrEmpty(info.SessionInstanceId))
                        {
                            lock (_syncLock)
                            {
                                if (mute)
                                {
                                    if (_enforcedInstanceIds.Count < MaxEnforcedIds)
                                        _enforcedInstanceIds.Add(info.SessionInstanceId);
                                }
                                else
                                {
                                    _enforcedInstanceIds.Remove(info.SessionInstanceId);
                                }
                            }
                        }
                    }
                });

            return changed;
        }

        public int SetVolumeForProfile(TrackedAppProfile profile, float volume)
        {
            var enumerator = _enumerator;
            if (profile == null || _disposed || enumerator == null) return 0;
            float clamped = Clamp01(volume);
            int changed = 0;
            var procSnap = CaptureProcessSnapshot();

            ForEachMatchingSession(enumerator, procSnap,
                delegate(AudioSessionInfo info) { return !info.IsSystemSounds && MatchesProfile(profile, info); },
                delegate(AudioSessionInfo info, ISimpleAudioVolume vol)
                {
                    Guid ctx = EventContext;
                    if (vol.SetMasterVolume(clamped, ref ctx) == 0)
                    {
                        changed++;
                    }
                });

            return changed;
        }

        public int SetMuteForProcessName(string processName, bool mute)
        {
            var enumerator = _enumerator;
            if (string.IsNullOrWhiteSpace(processName) || _disposed || enumerator == null) return 0;
            string target = NormalizeProcessName(processName);
            int changed = 0;
            var procSnap = CaptureProcessSnapshot();

            ForEachMatchingSession(enumerator, procSnap,
                delegate(AudioSessionInfo info)
                {
                    return !info.IsSystemSounds && string.Equals(NormalizeProcessName(info.ProcessName), target, StringComparison.OrdinalIgnoreCase);
                },
                delegate(AudioSessionInfo info, ISimpleAudioVolume vol)
                {
                    Guid ctx = EventContext;
                    if (vol.SetMute(mute, ref ctx) == 0) changed++;
                });

            return changed;
        }

        public int SetVolumeForProcessName(string processName, float volume)
        {
            var enumerator = _enumerator;
            if (string.IsNullOrWhiteSpace(processName) || _disposed || enumerator == null) return 0;
            string target = NormalizeProcessName(processName);
            float clamped = Clamp01(volume);
            int changed = 0;
            var procSnap = CaptureProcessSnapshot();

            ForEachMatchingSession(enumerator, procSnap,
                delegate(AudioSessionInfo info)
                {
                    return !info.IsSystemSounds && string.Equals(NormalizeProcessName(info.ProcessName), target, StringComparison.OrdinalIgnoreCase);
                },
                delegate(AudioSessionInfo info, ISimpleAudioVolume vol)
                {
                    Guid ctx = EventContext;
                    if (vol.SetMasterVolume(clamped, ref ctx) == 0) changed++;
                });

            return changed;
        }

        public Dictionary<string, AppAudioState> ComputeTrackedAppStates(List<TrackedAppProfile> profiles, List<AudioSessionInfo> sessions)
        {
            var procSnap = CaptureProcessSnapshot();
            return ComputeTrackedAppStatesInternal(profiles, _stickyGlobalEnabled, sessions, procSnap);
        }

        private Dictionary<string, AppAudioState> ComputeTrackedAppStatesInternal(
            List<TrackedAppProfile> profiles,
            bool stickyGlobal,
            List<AudioSessionInfo> sessions,
            ProcessSnapshot procSnap)
        {
            var map = new Dictionary<string, AppAudioState>(StringComparer.OrdinalIgnoreCase);
            if (profiles == null) return map;

            var runningProcs = new List<AudioSessionInfo>(procSnap.NameByPid.Count);
            foreach (var kv in procSnap.NameByPid)
            {
                string title;
                procSnap.WindowTitleByPid.TryGetValue(kv.Key, out title);
                runningProcs.Add(new AudioSessionInfo
                {
                    ProcessId = kv.Key,
                    ProcessName = kv.Value,
                    ExePath = "",
                    WindowTitle = title ?? ""
                });
            }

            foreach (var profile in profiles)
            {
                if (profile == null) continue;
                var st = new AppAudioState { AppId = profile.Id, Volume = 1.0f };
                var matchedProcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var rp in runningProcs)
                {
                    if (MatchesProfile(profile, rp))
                    {
                        st.IsProcessRunning = true;
                        if (!string.IsNullOrEmpty(rp.ProcessName)) matchedProcs.Add(rp.ProcessName);
                    }
                    else if (profile.PathKeywords != null && profile.PathKeywords.Count > 0 && string.IsNullOrEmpty(rp.ExePath))
                    {
                        string pn = rp.ProcessName ?? "";
                        if (pn.IndexOf("electron", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            pn.IndexOf("node", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            pn.IndexOf("app", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            pn.IndexOf("code", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            rp.ExePath = GetCachedProcessExePath(rp.ProcessId, procSnap);
                            if (!string.IsNullOrEmpty(rp.ExePath) && MatchesProfile(profile, rp))
                            {
                                st.IsProcessRunning = true;
                                if (!string.IsNullOrEmpty(rp.ProcessName)) matchedProcs.Add(rp.ProcessName);
                            }
                        }
                    }
                }

                int sessionCount = 0;
                bool allMuted = true;
                float volSum = 0f;
                float maxPeak = 0f;

                if (sessions != null)
                {
                    foreach (var s in sessions)
                    {
                        if (s.IsSystemSounds) continue;
                        if (MatchesProfile(profile, s))
                        {
                            sessionCount++;
                            st.HasAudioSession = true;
                            st.IsProcessRunning = true;
                            if (s.IsActive) st.IsAnySessionActive = true;
                            if (!s.IsMuted) allMuted = false;
                            volSum += s.Volume;
                            if (s.PeakLevel > maxPeak) maxPeak = s.PeakLevel;
                            if (!string.IsNullOrEmpty(s.ProcessName)) matchedProcs.Add(s.ProcessName);
                        }
                    }
                }

                st.SessionCount = sessionCount;
                bool stickyActiveForApp = stickyGlobal && profile.StickyMute;
                st.StickyArmed = stickyActiveForApp && profile.DesiredMuted;

                if (sessionCount > 0)
                {
                    st.IsMuted = allMuted;
                    st.Volume = Clamp01(volSum / sessionCount);
                    st.PeakLevel = maxPeak;
                }
                else
                {
                    // Only show muted state offline when sticky mute will actually enforce it
                    st.IsMuted = st.StickyArmed;
                    st.Volume = 1.0f;
                    st.PeakLevel = 0f;
                }

                st.MatchedProcesses.AddRange(matchedProcs);
                map[profile.Id] = st;
            }

            return map;
        }

        public static bool MatchesProfile(TrackedAppProfile profile, AudioSessionInfo info)
        {
            if (profile == null || info == null) return false;

            string procNorm = NormalizeProcessName(info.ProcessName);
            string exePath = info.ExePath ?? "";

            // 1. Direct process name match (always wins, even if user explicitly pinned a browser)
            if (profile.ProcessNames != null)
            {
                foreach (var p in profile.ProcessNames)
                {
                    if (string.IsNullOrWhiteSpace(p)) continue;
                    string target = NormalizeProcessName(p);
                    if (string.Equals(procNorm, target, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            // 2. Direct executable path substring match
            if (!string.IsNullOrEmpty(exePath) && profile.PathKeywords != null)
            {
                foreach (var kw in profile.PathKeywords)
                {
                    if (string.IsNullOrWhiteSpace(kw)) continue;
                    if (exePath.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
            }

            // Generic browsers are NOT matched via ancestor chain or window title
            // (prevents muting all of Chrome/Edge just because Claude opened a link or tab).
            if (GenericBrowsers.Contains(procNorm))
            {
                return false;
            }

            // 3. Ancestor chain match (catches msedgewebview2 / Electron audio helper child processes)
            if (info.AncestorProcessNames != null && profile.ProcessNames != null)
            {
                foreach (var anc in info.AncestorProcessNames)
                {
                    string ancNorm = NormalizeProcessName(anc);
                    foreach (var p in profile.ProcessNames)
                    {
                        if (string.IsNullOrWhiteSpace(p)) continue;
                        if (string.Equals(ancNorm, NormalizeProcessName(p), StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
            }
            if (info.AncestorExePaths != null && profile.PathKeywords != null)
            {
                foreach (var ancPath in info.AncestorExePaths)
                {
                    if (string.IsNullOrEmpty(ancPath)) continue;
                    foreach (var kw in profile.PathKeywords)
                    {
                        if (string.IsNullOrWhiteSpace(kw)) continue;
                        if (ancPath.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            return true;
                        }
                    }
                }
            }

            // 4. Window title keyword match (only for non-browser processes)
            if (!string.IsNullOrEmpty(info.WindowTitle) && profile.WindowKeywords != null)
            {
                foreach (var wkw in profile.WindowKeywords)
                {
                    if (string.IsNullOrWhiteSpace(wkw)) continue;
                    if (info.WindowTitle.IndexOf(wkw, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private void ForEachMatchingSession(
            IMMDeviceEnumerator enumerator,
            ProcessSnapshot procSnap,
            Func<AudioSessionInfo, bool> matcher,
            Action<AudioSessionInfo, ISimpleAudioVolume> action)
        {
            IMMDeviceCollection collection = null;
            try
            {
                if (enumerator.EnumAudioEndpoints(EDataFlow.eRender, DEVICE_STATE_ACTIVE, out collection) != 0 || collection == null)
                {
                    return;
                }

                uint devCount;
                collection.GetCount(out devCount);
                for (uint d = 0; d < devCount; d++)
                {
                    IMMDevice device = null;
                    object mgrObj = null;
                    IAudioSessionManager2 mgr = null;
                    IAudioSessionEnumerator sessionEnum = null;
                    try
                    {
                        if (collection.Item(d, out device) != 0 || device == null) continue;
                        Guid iid = IID_IAudioSessionManager2;
                        if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out mgrObj) != 0 || mgrObj == null) continue;
                        mgr = mgrObj as IAudioSessionManager2;
                        if (mgr == null) continue;
                        if (mgr.GetSessionEnumerator(out sessionEnum) != 0 || sessionEnum == null) continue;

                        int count;
                        sessionEnum.GetCount(out count);
                        for (int s = 0; s < count; s++)
                        {
                            IAudioSessionControl ctrl = null;
                            try
                            {
                                if (sessionEnum.GetSession(s, out ctrl) != 0 || ctrl == null) continue;
                                AudioSessionState state;
                                ctrl.GetState(out state);
                                if (state == AudioSessionState.Expired) continue;

                                var ctrl2 = ctrl as IAudioSessionControl2;
                                var vol = ctrl as ISimpleAudioVolume;
                                if (ctrl2 == null || vol == null) continue;

                                uint pid;
                                ctrl2.GetProcessId(out pid);
                                string displayName;
                                ctrl.GetDisplayName(out displayName);
                                string instanceId;
                                ctrl2.GetSessionInstanceIdentifier(out instanceId);

                                var info = BuildSessionProcessInfo((int)pid, displayName, instanceId, procSnap);
                                info.IsSystemSounds = (ctrl2.IsSystemSoundsSession() == 0);

                                if (matcher(info))
                                {
                                    action(info, vol);
                                }
                            }
                            catch
                            {
                            }
                            finally
                            {
                                ReleaseCom(ctrl);
                            }
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        ReleaseCom(sessionEnum);
                        if (mgr != null) ReleaseCom(mgr);
                        else if (mgrObj != null) ReleaseCom(mgrObj);
                        ReleaseCom(device);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                ReleaseCom(collection);
            }
        }

        private ProcessSnapshot CaptureProcessSnapshot()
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
                            snap.NameByPid[pid] = NormalizeProcessName(entry.szExeFile);
                        } while (Process32Next(hSnap, ref entry));
                    }
                }
                finally
                {
                    CloseHandle(hSnap);
                }
            }

            try
            {
                var procs = Process.GetProcesses();
                foreach (var p in procs)
                {
                    try
                    {
                        int pid = p.Id;
                        if (!snap.NameByPid.ContainsKey(pid))
                        {
                            snap.NameByPid[pid] = NormalizeProcessName(p.ProcessName);
                        }
                        string title = p.MainWindowTitle;
                        if (!string.IsNullOrEmpty(title))
                        {
                            snap.WindowTitleByPid[pid] = title;
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        p.Dispose();
                    }
                }
            }
            catch
            {
            }

            return snap;
        }

        private AudioSessionInfo BuildSessionProcessInfo(int pid, string displayName, string instanceId, ProcessSnapshot snap)
        {
            var info = new AudioSessionInfo
            {
                ProcessId = pid,
                DisplayName = displayName ?? "",
                SessionInstanceId = instanceId ?? ""
            };

            if (pid > 0)
            {
                string name;
                if (snap.NameByPid.TryGetValue(pid, out name))
                {
                    info.ProcessName = name;
                }
                else
                {
                    info.ProcessName = TryGetProcessNameDirect(pid);
                }

                string title;
                if (snap.WindowTitleByPid.TryGetValue(pid, out title))
                {
                    info.WindowTitle = title;
                }

                info.ExePath = GetCachedProcessExePath(pid, snap);

                // Walk up to 8 ancestors, stopping at shell/OS boundaries and checking creation timestamps to avoid PID-reuse mismatches
                int current = pid;
                long currentStart = GetCachedProcessStartTicks(pid, snap);
                var visited = new HashSet<int>();
                visited.Add(pid);

                for (int depth = 0; depth < 8; depth++)
                {
                    int parent;
                    if (!snap.ParentByPid.TryGetValue(current, out parent) || parent <= 4 || visited.Contains(parent))
                    {
                        break;
                    }
                    visited.Add(parent);

                    string pName;
                    if (!snap.NameByPid.TryGetValue(parent, out pName) || string.IsNullOrEmpty(pName))
                    {
                        break;
                    }
                    if (AncestorStopProcesses.Contains(pName))
                    {
                        break;
                    }

                    long parentStart = GetCachedProcessStartTicks(parent, snap);
                    if (currentStart > 0 && parentStart > 0 && parentStart > currentStart)
                    {
                        // Parent PID was recycled after child started -> broken lineage
                        break;
                    }

                    info.AncestorProcessNames.Add(pName);
                    string ancPath = GetCachedProcessExePath(parent, snap);
                    if (!string.IsNullOrEmpty(ancPath))
                    {
                        info.AncestorExePaths.Add(ancPath);
                    }

                    current = parent;
                    if (parentStart > 0) currentStart = parentStart;
                }
            }

            return info;
        }

        private static string GetCachedProcessExePath(int pid, ProcessSnapshot snap)
        {
            string cached;
            if (snap.ExePathCache.TryGetValue(pid, out cached))
            {
                return cached;
            }
            string path = QueryProcessExePath(pid);
            snap.ExePathCache[pid] = path;
            return path;
        }

        private static long GetCachedProcessStartTicks(int pid, ProcessSnapshot snap)
        {
            long cached;
            if (snap.StartTicksCache.TryGetValue(pid, out cached))
            {
                return cached;
            }
            long ticks = QueryProcessStartTicks(pid);
            snap.StartTicksCache[pid] = ticks;
            return ticks;
        }

        private string GetCachedDeviceFriendlyName(string devId, IMMDevice device)
        {
            if (!string.IsNullOrEmpty(devId))
            {
                lock (_syncLock)
                {
                    string cached;
                    if (_deviceNameCache.TryGetValue(devId, out cached)) return cached;
                }
            }

            string name = GetDeviceFriendlyName(device);
            if (!string.IsNullOrEmpty(devId))
            {
                lock (_syncLock)
                {
                    _deviceNameCache[devId] = name;
                }
            }
            return name;
        }

        private static string TryGetProcessNameDirect(int pid)
        {
            try
            {
                using (var p = Process.GetProcessById(pid))
                {
                    return NormalizeProcessName(p.ProcessName);
                }
            }
            catch
            {
                return "";
            }
        }

        private static string QueryProcessExePath(int pid)
        {
            IntPtr hProc = IntPtr.Zero;
            try
            {
                hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (hProc == IntPtr.Zero) return "";
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (QueryFullProcessImageName(hProc, 0, sb, ref size))
                {
                    return sb.ToString(0, size);
                }
            }
            catch
            {
            }
            finally
            {
                if (hProc != IntPtr.Zero) CloseHandle(hProc);
            }
            return "";
        }

        private static long QueryProcessStartTicks(int pid)
        {
            IntPtr hProc = IntPtr.Zero;
            try
            {
                hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (hProc == IntPtr.Zero) return 0;
                long creation, exit, kernel, user;
                if (GetProcessTimes(hProc, out creation, out exit, out kernel, out user))
                {
                    return creation;
                }
            }
            catch
            {
            }
            finally
            {
                if (hProc != IntPtr.Zero) CloseHandle(hProc);
            }
            return 0;
        }

        private static string GetDeviceFriendlyName(IMMDevice device)
        {
            IPropertyStore store = null;
            try
            {
                if (device.OpenPropertyStore(STGM_READ, out store) == 0 && store != null)
                {
                    var pkey = new PropertyKey
                    {
                        fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
                        pid = 14u
                    };
                    PropVariant val;
                    if (store.GetValue(ref pkey, out val) == 0)
                    {
                        try
                        {
                            if (val.vt == 31 && val.data1 != IntPtr.Zero) // VT_LPWSTR
                            {
                                return Marshal.PtrToStringUni(val.data1) ?? "Audio Output";
                            }
                        }
                        finally
                        {
                            PropVariantClear(ref val);
                        }
                    }
                }
            }
            catch
            {
            }
            finally
            {
                ReleaseCom(store);
            }
            return "Audio Output";
        }

        public static string NormalizeProcessName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim().Trim('"');
            int slash = s.LastIndexOfAny(new char[] { '\\', '/' });
            if (slash >= 0 && slash < s.Length - 1)
            {
                s = s.Substring(slash + 1);
            }
            while (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(0, s.Length - 4);
            }
            return s.Trim();
        }

        private static float Clamp01(float v)
        {
            if (float.IsNaN(v) || v < 0f) return 0f;
            if (v > 1f) return 1f;
            return v;
        }

        private static void ReleaseCom(object obj)
        {
            if (obj != null)
            {
                try
                {
                    if (Marshal.IsComObject(obj))
                    {
                        Marshal.ReleaseComObject(obj);
                    }
                }
                catch
                {
                }
            }
        }

        public void Dispose()
        {
            DisposeInternal();
            GC.SuppressFinalize(this);
        }

        private void DisposeInternal()
        {
            if (_disposed) return;
            _disposed = true;

            List<RegisteredManager> toRelease;
            lock (_syncLock)
            {
                toRelease = new List<RegisteredManager>(_registeredManagers);
                _registeredManagers.Clear();
            }
            ReleaseRegisteredManagers(toRelease);

            var enumerator = _enumerator;
            var sink = _deviceSink;
            _enumerator = null;
            _deviceSink = null;

            try
            {
                if (enumerator != null && sink != null)
                {
                    enumerator.UnregisterEndpointNotificationCallback(sink);
                }
            }
            catch
            {
            }
            ReleaseCom(enumerator);
        }

        // ---- COM Callback Sinks ----

        private class SessionNotificationSink : IAudioSessionNotification
        {
            private readonly CoreAudioService _owner;
            public SessionNotificationSink(CoreAudioService owner) { _owner = owner; }

            public int OnSessionCreated(IAudioSessionControl newSession)
            {
                _owner.OnWasapiSessionCreated(newSession);
                return 0;
            }
        }

        private class DeviceNotificationSink : IMMNotificationClient
        {
            private readonly CoreAudioService _owner;
            public DeviceNotificationSink(CoreAudioService owner) { _owner = owner; }

            public int OnDeviceStateChanged(string deviceId, uint newState) { _owner.OnDevicesChangedFromCallback(); return 0; }
            public int OnDeviceAdded(string pwstrDeviceId) { _owner.OnDevicesChangedFromCallback(); return 0; }
            public int OnDeviceRemoved(string deviceId) { _owner.OnDevicesChangedFromCallback(); return 0; }
            public int OnDefaultDeviceChanged(EDataFlow flow, ERole role, string defaultDeviceId) { _owner.OnDevicesChangedFromCallback(); return 0; }
            public int OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { return 0; }
        }

        // ---- Native Win32 P/Invoke ----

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

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PropVariant pvar);

        // ---- WASAPI Core Audio COM Interfaces ----

        private enum EDataFlow
        {
            eRender = 0,
            eCapture = 1,
            eAll = 2
        }

        private enum ERole
        {
            eConsole = 0,
            eMultimedia = 1,
            eCommunications = 2
        }

        private enum AudioSessionState
        {
            Inactive = 0,
            Active = 1,
            Expired = 2
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey
        {
            public Guid fmtid;
            public uint pid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PropVariant
        {
            public ushort vt;
            public ushort wReserved1;
            public ushort wReserved2;
            public ushort wReserved3;
            public IntPtr data1;
            public IntPtr data2;
        }

        [ComImport]
        [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumerator
        {
        }

        [ComImport]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, uint dwStateMask, out IMMDeviceCollection ppDevices);
            [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice ppEndpoint);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
            [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient pClient);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient pClient);
        }

        [ComImport]
        [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint pcDevices);
            [PreserveSig] int Item(uint nDevice, out IMMDevice ppDevice);
        }

        [ComImport]
        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
            [PreserveSig] int OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
            [PreserveSig] int GetState(out uint pdwState);
        }

        [ComImport]
        [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint cProps);
            [PreserveSig] int GetAt(uint iProp, out PropertyKey pkey);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant pv);
            [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant propvar);
            [PreserveSig] int Commit();
        }

        [ComImport]
        [Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMNotificationClient
        {
            [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, uint newState);
            [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
            [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
            [PreserveSig] int OnDefaultDeviceChanged(EDataFlow flow, ERole role, [MarshalAs(UnmanagedType.LPWStr)] string defaultDeviceId);
            [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, PropertyKey key);
        }

        [ComImport]
        [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            [PreserveSig] int GetAudioSessionControl(IntPtr AudioSessionGuid, uint StreamFlags, out IAudioSessionControl SessionControl);
            [PreserveSig] int GetSimpleAudioVolume(IntPtr AudioSessionGuid, uint StreamFlags, out ISimpleAudioVolume AudioVolume);
            [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
            [PreserveSig] int RegisterSessionNotification(IAudioSessionNotification SessionNotification);
            [PreserveSig] int UnregisterSessionNotification(IAudioSessionNotification SessionNotification);
            [PreserveSig] int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionID, IntPtr duckNotification);
            [PreserveSig] int UnregisterDuckNotification(IntPtr duckNotification);
        }

        [ComImport]
        [Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionNotification
        {
            [PreserveSig] int OnSessionCreated(IAudioSessionControl newSession);
        }

        [ComImport]
        [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            [PreserveSig] int GetCount(out int SessionCount);
            [PreserveSig] int GetSession(int SessionCount, out IAudioSessionControl Session);
        }

        [ComImport]
        [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl
        {
            [PreserveSig] int GetState(out AudioSessionState pRetVal);
            [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            [PreserveSig] int GetGroupingParam(out Guid pRetVal);
            [PreserveSig] int SetGroupingParam(ref Guid Override, ref Guid EventContext);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr NewNotifications);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr NewNotifications);
        }

        [ComImport]
        [Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            [PreserveSig] int GetState(out AudioSessionState pRetVal);
            [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            [PreserveSig] int GetGroupingParam(out Guid pRetVal);
            [PreserveSig] int SetGroupingParam(ref Guid Override, ref Guid EventContext);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr NewNotifications);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr NewNotifications);
            [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int GetProcessId(out uint pRetVal);
            [PreserveSig] int IsSystemSoundsSession();
            [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
        }

        [ComImport]
        [Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISimpleAudioVolume
        {
            [PreserveSig] int SetMasterVolume(float fLevel, ref Guid EventContext);
            [PreserveSig] int GetMasterVolume(out float pfLevel);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid EventContext);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }

        [ComImport]
        [Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation
        {
            [PreserveSig] int GetPeakValue(out float pfPeak);
            [PreserveSig] int GetMeteringChannelCount(out uint pnChannelCount);
            [PreserveSig] int GetChannelsPeakValues(uint u32ChannelCount, IntPtr afPeakValues);
            [PreserveSig] int QueryHardwareSupport(out uint pdwHardwareSupportMask);
        }
    }
}
