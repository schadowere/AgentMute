using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AIOverseer
{
    public class CallFocusService : IDisposable
    {
        private const uint DEVICE_STATE_ACTIVE = 0x00000001;
        private const uint CLSCTX_ALL = 23;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const int MaxWindowTitleChars = 1024;

        private static readonly Guid IID_IAudioSessionManager2 = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
        private static readonly TimeSpan ReleaseHysteresis = TimeSpan.FromSeconds(2.5);

        private static readonly Dictionary<string, string> KnownCallApps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "discord", "Discord" },
            { "discordptb", "Discord PTB" },
            { "discordcanary", "Discord Canary" },
            { "teams", "Teams" },
            { "ms-teams", "Teams" },
            { "msteams", "Teams" },
            { "zoom", "Zoom" },
            { "zoomwebviewhost", "Zoom" },
            { "obs64", "OBS" },
            { "obs32", "OBS" },
            { "slack", "Slack" },
            { "webex", "Webex" },
            { "ciscowebexstart", "Webex" },
            { "ciscocollabhost", "Webex" },
            { "whatsapp", "WhatsApp" },
            { "telegram", "Telegram" },
            { "skype", "Skype" },
            { "lync", "Lync" },
            { "gotomeeting", "GoToMeeting" },
            { "loom", "Loom" },
            { "nvidia broadcast", "NVIDIA Broadcast" },
            { "streamlabs obs", "Streamlabs OBS" },
            { "krisp", "Krisp" },
            { "mumble", "Mumble" },
            { "ts3client_win64", "TeamSpeak" },
            { "ts5client_win64", "TeamSpeak" }
        };

        private static readonly Dictionary<string, string> KnownBrowsers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "chrome", "Chrome" },
            { "msedge", "Edge" },
            { "firefox", "Firefox" },
            { "brave", "Brave" },
            { "arc", "Arc" },
            { "opera", "Opera" },
            { "vivaldi", "Vivaldi" }
        };

        private readonly object _comLock = new object();
        private readonly object _stateLock = new object();
        private IMMDeviceEnumerator _enumerator;
        private DateTime _lastActiveCallUtc = DateTime.MinValue;
        private List<string> _lastActiveApps = new List<string>();
        private volatile bool _disposed;

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        public CallFocusService()
        {
            InitializeCom();
        }

        ~CallFocusService()
        {
            DisposeInternal();
        }

        private void InitializeCom()
        {
            try
            {
                _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            }
            catch
            {
                // Environments without an audio service will gracefully return empty snapshots
            }
        }

        public CallFocusSnapshot PollCallState(bool muteOnAnyMicApp)
        {
            if (_disposed)
            {
                return new CallFocusSnapshot();
            }

            List<string> activeMicProcesses = EnumerateActiveCaptureProcesses();
            Dictionary<string, List<string>> browserWindowTitles = null;

            HashSet<string> activeBrowsers = null;
            for (int i = 0; i < activeMicProcesses.Count; i++)
            {
                string norm = activeMicProcesses[i];
                if (KnownBrowsers.ContainsKey(norm))
                {
                    if (activeBrowsers == null)
                    {
                        activeBrowsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    }
                    activeBrowsers.Add(norm);
                }
            }

            if (activeBrowsers != null && activeBrowsers.Count > 0)
            {
                browserWindowTitles = CaptureBrowserWindowTitles(activeBrowsers);
            }

            return EvaluateSnapshot(activeMicProcesses, browserWindowTitles, muteOnAnyMicApp, DateTime.UtcNow);
        }

        public void ResetHysteresis()
        {
            lock (_stateLock)
            {
                _lastActiveCallUtc = DateTime.MinValue;
                _lastActiveApps.Clear();
            }
        }

        private CallFocusSnapshot EvaluateSnapshot(
            List<string> rawActiveMicProcesses,
            Dictionary<string, List<string>> browserWindowTitles,
            bool muteOnAnyMicApp,
            DateTime nowUtc)
        {
            var uniqueMic = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (rawActiveMicProcesses != null)
            {
                for (int i = 0; i < rawActiveMicProcesses.Count; i++)
                {
                    string norm = NormalizeProcessName(rawActiveMicProcesses[i]);
                    if (!string.IsNullOrEmpty(norm))
                    {
                        uniqueMic.Add(norm);
                    }
                }
            }

            var allMic = new List<string>(uniqueMic);
            allMic.Sort(StringComparer.OrdinalIgnoreCase);

            var matchedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < allMic.Count; i++)
            {
                string procName = allMic[i];
                List<string> titles = null;
                if (browserWindowTitles != null)
                {
                    browserWindowTitles.TryGetValue(procName, out titles);
                }

                string displayName = ClassifyProcess(procName, titles, muteOnAnyMicApp);
                if (!string.IsNullOrEmpty(displayName))
                {
                    matchedSet.Add(displayName);
                }
            }

            var matchedApps = new List<string>(matchedSet);
            matchedApps.Sort(StringComparer.OrdinalIgnoreCase);

            bool isInCall;
            List<string> resultApps;

            lock (_stateLock)
            {
                if (matchedApps.Count > 0)
                {
                    _lastActiveCallUtc = nowUtc;
                    _lastActiveApps = new List<string>(matchedApps);
                    isInCall = true;
                    resultApps = matchedApps;
                }
                else if (_lastActiveCallUtc != DateTime.MinValue)
                {
                    TimeSpan elapsed = nowUtc - _lastActiveCallUtc;
                    if (elapsed >= TimeSpan.Zero && elapsed < ReleaseHysteresis)
                    {
                        isInCall = true;
                        resultApps = new List<string>(_lastActiveApps);
                    }
                    else
                    {
                        _lastActiveCallUtc = DateTime.MinValue;
                        _lastActiveApps.Clear();
                        isInCall = false;
                        resultApps = new List<string>();
                    }
                }
                else
                {
                    isInCall = false;
                    resultApps = new List<string>();
                }
            }

            return new CallFocusSnapshot
            {
                IsInCall = isInCall,
                ActiveCallApps = resultApps,
                AllActiveMicProcesses = allMic
            };
        }

        private static string ClassifyProcess(string rawProcessName, List<string> windowTitles, bool muteOnAnyMicApp)
        {
            string norm = NormalizeProcessName(rawProcessName);
            if (string.IsNullOrEmpty(norm))
            {
                return null;
            }

            string callDisplayName;
            if (KnownCallApps.TryGetValue(norm, out callDisplayName))
            {
                return callDisplayName;
            }

            string browserDisplayName;
            if (KnownBrowsers.TryGetValue(norm, out browserDisplayName))
            {
                string meetingTag = DetectBrowserCallTag(windowTitles);
                if (!string.IsNullOrEmpty(meetingTag))
                {
                    return string.Format("{0} ({1})", browserDisplayName, meetingTag);
                }

                return muteOnAnyMicApp ? browserDisplayName : null;
            }

            if (muteOnAnyMicApp)
            {
                return BeautifyUnknownProcessName(norm);
            }

            return null;
        }

        private static string DetectBrowserCallTag(List<string> windowTitles)
        {
            if (windowTitles == null)
            {
                return null;
            }

            for (int i = 0; i < windowTitles.Count; i++)
            {
                string title = windowTitles[i];
                if (string.IsNullOrWhiteSpace(title))
                {
                    continue;
                }

                if (title.IndexOf("google meet", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    title.IndexOf("meet.google.com", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    IsGoogleMeetTabTitle(title))
                {
                    return "Meet";
                }
                if (ContainsWordIgnoreCase(title, "zoom"))
                {
                    return "Zoom";
                }
                if (ContainsWordIgnoreCase(title, "teams"))
                {
                    return "Teams";
                }
                if (ContainsWordIgnoreCase(title, "huddle"))
                {
                    return "Huddle";
                }
                if (ContainsWordIgnoreCase(title, "discord"))
                {
                    return "Discord";
                }
            }

            return null;
        }

        private static bool IsGoogleMeetTabTitle(string title)
        {
            string trimmed = title.TrimStart();
            return trimmed.StartsWith("meet - ", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("meet \u2013 ", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("meet \u2014 ", StringComparison.OrdinalIgnoreCase);
        }

        private static bool ContainsWordIgnoreCase(string text, string word)
        {
            int startIndex = 0;
            while (startIndex <= text.Length - word.Length)
            {
                int idx = text.IndexOf(word, startIndex, StringComparison.OrdinalIgnoreCase);
                if (idx < 0)
                {
                    return false;
                }

                bool leftOk = (idx == 0) || !char.IsLetterOrDigit(text[idx - 1]);
                int endIdx = idx + word.Length;
                bool rightOk = (endIdx >= text.Length) || !char.IsLetterOrDigit(text[endIdx]);

                if (leftOk && rightOk)
                {
                    return true;
                }

                startIndex = idx + 1;
            }

            return false;
        }

        private static string BeautifyUnknownProcessName(string normalized)
        {
            if (string.IsNullOrEmpty(normalized))
            {
                return "";
            }
            if (normalized.Length == 1)
            {
                return normalized.ToUpperInvariant();
            }
            return char.ToUpperInvariant(normalized[0]) + normalized.Substring(1);
        }

        private List<string> EnumerateActiveCaptureProcesses()
        {
            var results = new List<string>();
            if (_disposed)
            {
                return results;
            }

            lock (_comLock)
            {
                if (_disposed || _enumerator == null)
                {
                    return results;
                }

                var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var pidNameCache = new Dictionary<int, string>();
                IMMDeviceCollection collection = null;

                try
                {
                    if (_enumerator.EnumAudioEndpoints(EDataFlow.eCapture, DEVICE_STATE_ACTIVE, out collection) != 0 || collection == null)
                    {
                        return results;
                    }

                    uint devCount;
                    if (collection.GetCount(out devCount) != 0)
                    {
                        return results;
                    }

                    for (uint d = 0; d < devCount; d++)
                    {
                        if (_disposed)
                        {
                            break;
                        }

                        IMMDevice device = null;
                        object mgrObj = null;
                        IAudioSessionManager2 mgr = null;
                        IAudioSessionEnumerator sessionEnum = null;

                        try
                        {
                            if (collection.Item(d, out device) != 0 || device == null)
                            {
                                continue;
                            }

                            Guid iid = IID_IAudioSessionManager2;
                            if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out mgrObj) != 0 || mgrObj == null)
                            {
                                continue;
                            }

                            mgr = mgrObj as IAudioSessionManager2;
                            if (mgr == null)
                            {
                                continue;
                            }

                            if (mgr.GetSessionEnumerator(out sessionEnum) != 0 || sessionEnum == null)
                            {
                                continue;
                            }

                            int sessionCount;
                            if (sessionEnum.GetCount(out sessionCount) != 0)
                            {
                                continue;
                            }

                            for (int s = 0; s < sessionCount; s++)
                            {
                                IAudioSessionControl ctrl = null;
                                try
                                {
                                    if (sessionEnum.GetSession(s, out ctrl) != 0 || ctrl == null)
                                    {
                                        continue;
                                    }

                                    AudioSessionState state;
                                    if (ctrl.GetState(out state) != 0 || state != AudioSessionState.Active)
                                    {
                                        continue;
                                    }

                                    var ctrl2 = ctrl as IAudioSessionControl2;
                                    if (ctrl2 == null)
                                    {
                                        continue;
                                    }

                                    if (ctrl2.IsSystemSoundsSession() == 0)
                                    {
                                        continue;
                                    }

                                    uint pid;
                                    if (ctrl2.GetProcessId(out pid) != 0 || pid == 0)
                                    {
                                        continue;
                                    }

                                    int intPid = unchecked((int)pid);
                                    if (intPid <= 0)
                                    {
                                        continue;
                                    }

                                    string procName;
                                    if (!pidNameCache.TryGetValue(intPid, out procName))
                                    {
                                        procName = ResolveProcessName(intPid);
                                        pidNameCache[intPid] = procName;
                                    }

                                    if (!string.IsNullOrEmpty(procName) && seenNames.Add(procName))
                                    {
                                        results.Add(procName);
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
                            if (mgr != null)
                            {
                                ReleaseCom(mgr);
                            }
                            else if (mgrObj != null)
                            {
                                ReleaseCom(mgrObj);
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
            }

            results.Sort(StringComparer.OrdinalIgnoreCase);
            return results;
        }

        private int GetActiveCaptureDeviceCount()
        {
            if (_disposed)
            {
                return 0;
            }

            lock (_comLock)
            {
                if (_disposed || _enumerator == null)
                {
                    return 0;
                }

                IMMDeviceCollection collection = null;
                try
                {
                    if (_enumerator.EnumAudioEndpoints(EDataFlow.eCapture, DEVICE_STATE_ACTIVE, out collection) == 0 && collection != null)
                    {
                        uint count;
                        if (collection.GetCount(out count) == 0)
                        {
                            return (int)count;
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

            return 0;
        }

        private static Dictionary<string, List<string>> CaptureBrowserWindowTitles(HashSet<string> activeBrowsers)
        {
            var titlesByBrowser = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var pidNameCache = new Dictionary<int, string>();

            try
            {
                EnumWindowsProc callback = delegate(IntPtr hWnd, IntPtr lParam)
                {
                    try
                    {
                        if (!IsWindowVisible(hWnd))
                        {
                            return true;
                        }

                        int titleLen = GetWindowTextLength(hWnd);
                        if (titleLen <= 0)
                        {
                            return true;
                        }

                        uint winPid;
                        GetWindowThreadProcessId(hWnd, out winPid);
                        if (winPid == 0)
                        {
                            return true;
                        }

                        int pid = unchecked((int)winPid);
                        if (pid <= 0)
                        {
                            return true;
                        }

                        string procName;
                        if (!pidNameCache.TryGetValue(pid, out procName))
                        {
                            procName = ResolveProcessName(pid);
                            pidNameCache[pid] = procName;
                        }

                        if (string.IsNullOrEmpty(procName) || !activeBrowsers.Contains(procName))
                        {
                            return true;
                        }

                        int capacity = Math.Min(titleLen, MaxWindowTitleChars) + 1;
                        var sb = new StringBuilder(capacity);
                        int copied = GetWindowText(hWnd, sb, sb.Capacity);
                        if (copied > 0)
                        {
                            string title = sb.ToString(0, copied).Trim();
                            if (!string.IsNullOrEmpty(title))
                            {
                                List<string> list;
                                if (!titlesByBrowser.TryGetValue(procName, out list))
                                {
                                    list = new List<string>();
                                    titlesByBrowser[procName] = list;
                                }
                                list.Add(title);
                            }
                        }
                    }
                    catch
                    {
                    }

                    return true;
                };

                EnumWindows(callback, IntPtr.Zero);
                GC.KeepAlive(callback);
            }
            catch
            {
            }

            return titlesByBrowser;
        }

        private static string ResolveProcessName(int pid)
        {
            if (pid <= 0)
            {
                return "";
            }

            IntPtr hProc = IntPtr.Zero;
            try
            {
                hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (hProc != IntPtr.Zero)
                {
                    var sb = new StringBuilder(1024);
                    int size = sb.Capacity;
                    if (QueryFullProcessImageName(hProc, 0, sb, ref size) && size > 0)
                    {
                        string path = sb.ToString(0, size);
                        string normalized = NormalizeProcessName(path);
                        if (!string.IsNullOrEmpty(normalized))
                        {
                            return normalized;
                        }
                    }
                }
            }
            catch
            {
            }
            finally
            {
                if (hProc != IntPtr.Zero)
                {
                    CloseHandle(hProc);
                }
            }

            try
            {
                using (var proc = Process.GetProcessById(pid))
                {
                    return NormalizeProcessName(proc.ProcessName);
                }
            }
            catch
            {
                return "";
            }
        }

        private static string NormalizeProcessName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return "";
            }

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

            return s.Trim().ToLowerInvariant();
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

        public static string RunSelfTest()
        {
            var failures = new List<string>();
            int passed = 0;

            CheckEqual("norm discord path", "discord", NormalizeProcessName(@"C:\Users\Test\Discord\Discord.exe"), failures, ref passed);
            CheckEqual("norm obs uppercase", "obs64", NormalizeProcessName("OBS64.EXE"), failures, ref passed);
            CheckEqual("norm nvidia broadcast", "nvidia broadcast", NormalizeProcessName("NVIDIA Broadcast.exe"), failures, ref passed);
            CheckEqual("norm streamlabs obs", "streamlabs obs", NormalizeProcessName("Streamlabs OBS.exe"), failures, ref passed);

            CheckEqual("discord classify", "Discord", ClassifyProcess("discord.exe", null, false), failures, ref passed);
            CheckEqual("obs classify", "OBS", ClassifyProcess("obs64.exe", null, false), failures, ref passed);
            CheckEqual("teams classify", "Teams", ClassifyProcess("ms-teams", null, false), failures, ref passed);
            CheckEqual("teamspeak classify", "TeamSpeak", ClassifyProcess("ts3client_win64.exe", null, false), failures, ref passed);
            CheckEqual("nvidia broadcast classify", "NVIDIA Broadcast", ClassifyProcess("NVIDIA Broadcast.exe", null, false), failures, ref passed);

            var meetTitle = new List<string> { "Google Meet - Daily Standup - Google Chrome" };
            var meetTabTitle = new List<string> { "Meet - abc-defg-hij - Google Chrome" };
            var idleBrowserTitle = new List<string> { "YouTube - Google Chrome" };
            var teamsTitle = new List<string> { "Microsoft Teams - Microsoft Edge" };
            var huddleTitle = new List<string> { "Slack Huddle - #eng" };
            var zoomTitle = new List<string> { "Zoom Meeting - Brave" };
            var discordWebTitle = new List<string> { "Discord | #voice" };

            CheckEqual("chrome+meet full title", "Chrome (Meet)", ClassifyProcess("chrome", meetTitle, false), failures, ref passed);
            CheckEqual("chrome+meet tab title", "Chrome (Meet)", ClassifyProcess("chrome", meetTabTitle, false), failures, ref passed);
            CheckEqual("chrome unrelated any=false", null, ClassifyProcess("chrome", idleBrowserTitle, false), failures, ref passed);
            CheckEqual("chrome unrelated any=true", "Chrome", ClassifyProcess("chrome", idleBrowserTitle, true), failures, ref passed);
            CheckEqual("edge+teams", "Edge (Teams)", ClassifyProcess("msedge", teamsTitle, false), failures, ref passed);
            CheckEqual("firefox+huddle", "Firefox (Huddle)", ClassifyProcess("firefox", huddleTitle, false), failures, ref passed);
            CheckEqual("brave+zoom", "Brave (Zoom)", ClassifyProcess("brave", zoomTitle, false), failures, ref passed);
            CheckEqual("arc+discord", "Arc (Discord)", ClassifyProcess("arc", discordWebTitle, false), failures, ref passed);

            CheckEqual("unknown any=false", null, ClassifyProcess("audacity.exe", null, false), failures, ref passed);
            CheckEqual("unknown any=true", "Audacity", ClassifyProcess("audacity.exe", null, true), failures, ref passed);

            using (var svc = new CallFocusService())
            {
                DateTime t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
                var chromeMeetMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                chromeMeetMap["chrome"] = meetTitle;

                // Chrome idle (not in active mic list) even though a Meet window exists
                CallFocusSnapshot sIdle = svc.EvaluateSnapshot(new List<string>(), chromeMeetMap, false, t0);
                CheckBool("chrome idle IsInCall=false", false, sIdle.IsInCall, failures, ref passed);
                CheckEqual("chrome idle app count", "0", sIdle.ActiveCallApps.Count.ToString(), failures, ref passed);

                // Active Discord + OBS + duplicate obs32
                CallFocusSnapshot sEnter = svc.EvaluateSnapshot(new List<string> { "OBS64.EXE", "discord", "obs32" }, null, false, t0);
                CheckBool("enter IsInCall=true", true, sEnter.IsInCall, failures, ref passed);
                CheckEqual("enter ActiveCallApps", "Discord,OBS", string.Join(",", sEnter.ActiveCallApps.ToArray()), failures, ref passed);
                CheckEqual("enter AllActiveMicProcesses", "discord,obs32,obs64", string.Join(",", sEnter.AllActiveMicProcesses.ToArray()), failures, ref passed);

                // Hysteresis hold at +1.0s
                CallFocusSnapshot sHold1 = svc.EvaluateSnapshot(new List<string>(), null, false, t0.AddSeconds(1.0));
                CheckBool("hold 1.0s IsInCall=true", true, sHold1.IsInCall, failures, ref passed);
                CheckEqual("hold 1.0s cached apps", "Discord,OBS", string.Join(",", sHold1.ActiveCallApps.ToArray()), failures, ref passed);
                CheckEqual("hold 1.0s active mic empty", "0", sHold1.AllActiveMicProcesses.Count.ToString(), failures, ref passed);

                // Hysteresis hold at +2.4s
                CallFocusSnapshot sHold24 = svc.EvaluateSnapshot(new List<string>(), null, false, t0.AddSeconds(2.4));
                CheckBool("hold 2.4s IsInCall=true", true, sHold24.IsInCall, failures, ref passed);
                CheckEqual("hold 2.4s cached apps", "Discord,OBS", string.Join(",", sHold24.ActiveCallApps.ToArray()), failures, ref passed);

                // Hysteresis release at +2.5s
                CallFocusSnapshot sRelease = svc.EvaluateSnapshot(new List<string>(), null, false, t0.AddSeconds(2.5));
                CheckBool("release 2.5s IsInCall=false", false, sRelease.IsInCall, failures, ref passed);
                CheckEqual("release 2.5s apps cleared", "0", sRelease.ActiveCallApps.Count.ToString(), failures, ref passed);

                // ResetHysteresis clears active grace hold immediately
                CallFocusSnapshot sReenter = svc.EvaluateSnapshot(new List<string> { "chrome" }, chromeMeetMap, false, t0.AddSeconds(3.0));
                CheckBool("reenter chrome+meet IsInCall=true", true, sReenter.IsInCall, failures, ref passed);
                CheckEqual("reenter chrome+meet app", "Chrome (Meet)", string.Join(",", sReenter.ActiveCallApps.ToArray()), failures, ref passed);
                svc.ResetHysteresis();
                CallFocusSnapshot sAfterReset = svc.EvaluateSnapshot(new List<string>(), null, false, t0.AddSeconds(3.2));
                CheckBool("after reset IsInCall=false", false, sAfterReset.IsInCall, failures, ref passed);

                // Clock rollback must not stick forever
                svc.EvaluateSnapshot(new List<string> { "discord" }, null, false, t0.AddSeconds(10.0));
                CallFocusSnapshot sRollback = svc.EvaluateSnapshot(new List<string>(), null, false, t0.AddSeconds(5.0));
                CheckBool("clock rollback IsInCall=false", false, sRollback.IsInCall, failures, ref passed);
                svc.ResetHysteresis();

                // Live WASAPI capture enumeration
                int captureDeviceCount = svc.GetActiveCaptureDeviceCount();
                CallFocusSnapshot liveCall = svc.PollCallState(false);
                CallFocusSnapshot liveAny = svc.PollCallState(true);
                svc.ResetHysteresis();

                // Dispose then poll must not throw
                svc.Dispose();
                CallFocusSnapshot postDispose = svc.PollCallState(false);
                CheckBool("post-dispose IsInCall=false", false, postDispose.IsInCall, failures, ref passed);

                var summary = new StringBuilder();
                if (failures.Count == 0)
                {
                    summary.AppendFormat("PASS ({0} checks, 0 failed)", passed);
                }
                else
                {
                    summary.AppendFormat("FAIL ({0} passed, {1} failed): {2}", passed, failures.Count, string.Join("; ", failures.ToArray()));
                }

                summary.AppendFormat(
                    " | WASAPI captureDevices={0} liveMicProcs=[{1}] liveCallApps=[{2}] liveAnyApps=[{3}] liveInCall={4}",
                    captureDeviceCount,
                    string.Join(", ", liveCall.AllActiveMicProcesses.ToArray()),
                    string.Join(", ", liveCall.ActiveCallApps.ToArray()),
                    string.Join(", ", liveAny.ActiveCallApps.ToArray()),
                    liveCall.IsInCall);

                return summary.ToString();
            }
        }

        private static void CheckEqual(string name, string expected, string actual, List<string> failures, ref int passed)
        {
            if (string.Equals(expected, actual, StringComparison.Ordinal))
            {
                passed++;
            }
            else
            {
                failures.Add(string.Format("{0}: expected '{1}' got '{2}'", name, expected ?? "<null>", actual ?? "<null>"));
            }
        }

        private static void CheckBool(string name, bool expected, bool actual, List<string> failures, ref int passed)
        {
            if (expected == actual)
            {
                passed++;
            }
            else
            {
                failures.Add(string.Format("{0}: expected {1} got {2}", name, expected, actual));
            }
        }

        public void Dispose()
        {
            DisposeInternal();
            GC.SuppressFinalize(this);
        }

        private void DisposeInternal()
        {
            if (_disposed)
            {
                return;
            }

            IMMDeviceEnumerator toRelease = null;
            lock (_comLock)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                toRelease = _enumerator;
                _enumerator = null;
            }

            ReleaseCom(toRelease);
        }

        // ---- Native Win32 P/Invoke ----

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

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
            [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr pClient);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr pClient);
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
            [PreserveSig] int OpenPropertyStore(uint stgmAccess, out IntPtr ppProperties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
            [PreserveSig] int GetState(out uint pdwState);
        }

        [ComImport]
        [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            [PreserveSig] int GetAudioSessionControl(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr SessionControl);
            [PreserveSig] int GetSimpleAudioVolume(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr AudioVolume);
            [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
            [PreserveSig] int RegisterSessionNotification(IntPtr SessionNotification);
            [PreserveSig] int UnregisterSessionNotification(IntPtr SessionNotification);
            [PreserveSig] int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionID, IntPtr duckNotification);
            [PreserveSig] int UnregisterDuckNotification(IntPtr duckNotification);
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
    }
}
