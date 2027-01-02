using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace AIOverseer
{
    internal static class Program
    {
        private const string MutexName = "Local\\AIOverseer_SingleInstance_Mutex_v1";
        private const string WakeEventName = "Local\\AIOverseer_ShowFlyout_Event_v1";
        private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);

        [STAThread]
        private static int Main(string[] args)
        {
            // Agent logs can sit in paths over 260 characters. Old .NET refuses those unless told otherwise, before the first file access.
            AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
            AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);

            EnableDpiAwareness();
            // Enable TLS 1.2 + TLS 1.3 (12288) on Windows 11 while staying compatible with .NET 4.8
            try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; }
            catch { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; }

            InstallGlobalCrashHandlers();

            bool autostart = false;
            if (args != null && args.Length > 0)
            {
                if (string.Equals(args[0], "--self-test", StringComparison.OrdinalIgnoreCase))
                {
                    if (!Console.IsOutputRedirected) AttachConsole(-1);
                    return RunSelfTest();
                }
                if (string.Equals(args[0], "--ingest-claude-statusline", StringComparison.OrdinalIgnoreCase))
                {
                    return QuotaService.IngestClaudeStatuslineFromStdIn() ? 0 : 1;
                }
                if (string.Equals(args[0], "--render-preview", StringComparison.OrdinalIgnoreCase) && args.Length >= 2)
                {
                    return RenderPreview(args[1]);
                }
                if (string.Equals(args[0], "--render-handoff-preview", StringComparison.OrdinalIgnoreCase) && args.Length >= 2)
                {
                    int tabIdx = 0;
                    if (args.Length >= 3) int.TryParse(args[2], out tabIdx);
                    return RenderHandoffPreview(args[1], tabIdx);
                }
                if (string.Equals(args[0], "--agent-turns", StringComparison.OrdinalIgnoreCase))
                {
                    return PrintAgentTurns();
                }
                if (string.Equals(args[0], "--render-suite", StringComparison.OrdinalIgnoreCase) && args.Length >= 2)
                {
                    return RenderVisualSuite(args[1]);
                }
                autostart = args.Any(delegate(string a)
                {
                    return string.Equals(a, "--autostart", StringComparison.OrdinalIgnoreCase);
                });
            }

            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            using (var wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName))
            {
                if (!createdNew)
                {
                    // Signal existing instance to pop open its Flyout immediately!
                    try { wakeEvent.Set(); } catch { }
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayApplicationContext(autostart, wakeEvent));
                return 0;
            }
        }

        private static void InstallGlobalCrashHandlers()
        {
            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e)
                {
                    LogCrash("UIThread", e.Exception);
                };
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
                {
                    LogCrash("AppDomain", e.ExceptionObject as Exception);
                };
                System.Threading.Tasks.TaskScheduler.UnobservedTaskException += delegate(object s, System.Threading.Tasks.UnobservedTaskExceptionEventArgs e)
                {
                    LogCrash("TaskScheduler", e.Exception);
                    e.SetObserved();
                };
            }
            catch
            {
            }
        }

        private static void LogCrash(string source, Exception ex)
        {
            try
            {
                string dir = ConfigManager.AppDataDirectory;
                if (!System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);
                string logPath = System.IO.Path.Combine(dir, "crash.log");
                string entry = string.Format("[{0:u}] [{1}] {2}{3}{3}",
                    DateTime.UtcNow, source, ex != null ? ex.ToString() : "(null exception)", Environment.NewLine);
                System.IO.File.AppendAllText(logPath, entry);
            }
            catch
            {
            }
        }

        private static void EnableDpiAwareness()
        {
            try
            {
                SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
            }
            catch
            {
                try { SetProcessDPIAware(); } catch { }
            }
        }

        private static int RunSelfTest()
        {
            int failures = 0;
            Console.WriteLine("=== AIOverseer Automated Regression & Self-Test ===");

            // 1. Antigravity JSON parser (including CLI prefix brace, ANSI, unused 1970 bucket sorting)
            string mockAgy = "Notice {v2} checking...\n" + @"{
              ""command"": {
                ""status"": ""SUCCESS"",
                ""data"": {
                  ""groups"": [
                    {
                      ""id"": ""unused-pool"",
                      ""description"": ""Unused Pool"",
                      ""buckets"": [
                        { ""id"": ""5h_window"", ""remaining_fraction"": 1.0, ""reset_time"": ""1970-01-01T00:00:00Z"" }
                      ]
                    },
                    {
                      ""name"": ""\u001b[32mGemini Models\u001b[0m"",
                      ""buckets"": [
                        { ""id"": ""gemini-weekly"", ""window"": ""weekly"", ""remaining_fraction"": 0.92, ""reset_time"": ""2026-12-26T00:00:00Z"" },
                        { ""id"": ""gemini-5h"", ""window"": ""5h"", ""remaining_fraction"": 0.72, ""reset_time"": ""2026-12-20T14:30:00Z"" }
                      ]
                    },
                    {
                      ""id"": ""3p-pool"",
                      ""description"": ""Claude / 3P Models"",
                      ""buckets"": [
                        { ""id"": ""5h_window"", ""remaining_fraction"": 0.12, ""reset_time"": ""2026-12-20T15:00:00Z"" }
                      ]
                    }
                  ]
                }
              }
            }" + "\nDone }";
            var agyQ = QuotaService.ParseAntigravityUsageJson(mockAgy);
            if (agyQ == null || agyQ.Primary == null || Math.Abs(agyQ.Primary.RemainingPercent - 72.0) > 0.1 ||
                agyQ.Secondary == null || Math.Abs(agyQ.Secondary.RemainingPercent - 12.0) > 0.1 ||
                agyQ.AllWindows.Count != 4)
            {
                Console.WriteLine("FAIL: Antigravity JSON parser (brace prefix / 1970 sort / critical secondary)");
                failures++;
            }
            else
            {
                Console.WriteLine("PASS: Antigravity JSON parser -> Primary=" + agyQ.Primary.Label + " " + agyQ.Primary.RemainingPercent + "%, Critical Secondary=" + agyQ.Secondary.Label + " " + agyQ.Secondary.RemainingPercent + "%");
            }

            // 2. Antigravity Text parser (ANSI + used/remaining + comma decimal + error rejection)
            var agyTxt = QuotaService.ParseAntigravityUsageText("\x1b[32mGemini\x1b[0m: 15% used (85,5% remaining)\nError 500: downloading 0% complete");
            if (agyTxt == null || agyTxt.Primary == null || Math.Abs(agyTxt.Primary.RemainingPercent - 85.5) > 0.1 || agyTxt.AllWindows.Count != 1)
            {
                Console.WriteLine("FAIL: Antigravity Text parser");
                failures++;
            }
            else
            {
                Console.WriteLine("PASS: Antigravity Text parser -> " + agyTxt.Primary.Label + " " + agyTxt.Primary.RemainingPercent + "% frei");
            }

            // 3. Codex JSONL + Unix ms + zero window_minutes fallback
            string mockCodexLine = @"{""type"":""event_msg"",""payload"":{""type"":""token_count"",""rate_limits"":{""plan_type"":""plus"",""primary"":{""used_percent"":42.0,""window_minutes"":0,""limit_window_seconds"":18000,""resets_at"":1999999999000},""secondary"":{""used_percent"":17.0,""window_minutes"":10080,""resets_at"":""2028-01-01T00:00:00Z""}}}}";
            var codexLocalQ = QuotaService.ParseCodexSessionLine(mockCodexLine, DateTime.UtcNow);
            if (codexLocalQ == null || codexLocalQ.Primary == null || codexLocalQ.Primary.Label != "5h" || Math.Abs(codexLocalQ.Primary.UsedPercent - 42.0) > 0.1 || !codexLocalQ.Primary.ResetsAtUtc.HasValue)
            {
                Console.WriteLine("FAIL: Codex session JSONL parser (ms timestamp / 0 window fallback / ISO)");
                failures++;
            }
            else
            {
                Console.WriteLine("PASS: Codex session JSONL parser -> 5h: " + codexLocalQ.Primary.RemainingPercent + "% frei, 7d: " + codexLocalQ.Secondary.RemainingPercent + "% frei");
            }

            // 4. Claude statusline JSON + empty rate_limits fallback + expired bridge rollover + Desktop plan-usage-history
            string mockClaude = @"{""rate_limits"":{}, ""five_hour"":{""utilization"":37.0,""resets_at"":""2020-01-01T00:00:00Z""},""seven_day"":{""utilization"":26.0,""resets_at"":""2028-01-01T00:00:00Z""}}";
            var claudeQ = QuotaService.ParseClaudeOAuthUsageJson(mockClaude, "Statusline", true);
            string mockDesktopHistory = @"{""version"":2,""samples"":[{""t"":1798214747544,""org"":""org1"",""u"":{""fh"":31,""sd"":68}},{""t"":1798215647567,""org"":""org1"",""u"":{""fh"":33,""sd"":68}},{""t"":1798216000000,""org"":""org1"",""u"":{}}]}";
            DateTime desktopTs;
            var claudeDeskQ = QuotaService.ParseClaudeDesktopPlanUsageJson(mockDesktopHistory, out desktopTs);
            if (claudeQ == null || claudeQ.Primary == null || Math.Abs(claudeQ.Primary.UsedPercent - 0.0) > 0.1 || claudeQ.Secondary == null || Math.Abs(claudeQ.Secondary.UsedPercent - 26.0) > 0.1 ||
                claudeDeskQ == null || claudeDeskQ.Primary == null || Math.Abs(claudeDeskQ.Primary.RemainingPercent - 67.0) > 0.1 || claudeDeskQ.Secondary == null || Math.Abs(claudeDeskQ.Secondary.RemainingPercent - 32.0) > 0.1 || desktopTs.Year < 2025)
            {
                Console.WriteLine("FAIL: Claude parser (statusline rollover / Desktop plan-usage-history)");
                failures++;
            }
            else
            {
                Console.WriteLine("PASS: Claude parser -> 5h rolled over to " + claudeQ.Primary.RemainingPercent + "% frei, 7d: " + claudeQ.Secondary.RemainingPercent + "% frei | Desktop history: 5h=" + claudeDeskQ.Primary.RemainingPercent + "%, 7d=" + claudeDeskQ.Secondary.RemainingPercent + "%");
            }

            // 5. Countdown formatting (no "Reset 60m", Local->UTC normalization)
            var w59m50s = new QuotaWindow { ResetsAtUtc = DateTime.UtcNow.AddMinutes(59).AddSeconds(50) };
            var wLocal2h = new QuotaWindow { ResetsAtUtc = DateTime.Now.AddHours(2).AddMinutes(10) };
            string c1 = w59m50s.FormatResetCountdown();
            string c2 = wLocal2h.FormatResetCountdown();
            if (c1 == "Reset 60m" || !c1.StartsWith("Reset 1h") || !c2.StartsWith("Reset 2h"))
            {
                Console.WriteLine("FAIL: Countdown formatting -> c1=" + c1 + ", c2=" + c2);
                failures++;
            }
            else
            {
                Console.WriteLine("PASS: Countdown formatting -> c1=" + c1 + ", c2=" + c2);
            }

            // 6. Process & Ancestor Matching (WebView2 child yes, Chrome spawned by Claude NO, project folder \Claude\ NO)
            var defaults = ConfigManager.CreateDefaultApps();
            var claudeProfile = defaults[0];
            var codexProfile = defaults[2];
            var mockWebviewChild = new AudioSessionInfo
            {
                ProcessName = "msedgewebview2",
                ExePath = @"C:\Program Files (x86)\Microsoft\EdgeWebView\msedgewebview2.exe",
                AncestorProcessNames = new List<string> { "Codex" }
            };
            var mockChromeSpawnedByClaude = new AudioSessionInfo
            {
                ProcessName = "chrome",
                WindowTitle = "Claude - Google Chrome",
                AncestorProcessNames = new List<string> { "claude" }
            };
            var mockProjectVlc = new AudioSessionInfo
            {
                ProcessName = "vlc",
                ExePath = @"C:\Users\dev\Projects\claude\vlc.exe"
            };
            if (!CoreAudioService.MatchesProfile(codexProfile, mockWebviewChild) ||
                CoreAudioService.MatchesProfile(claudeProfile, mockChromeSpawnedByClaude) ||
                CoreAudioService.MatchesProfile(claudeProfile, mockProjectVlc))
            {
                Console.WriteLine("FAIL: Hardened process/ancestor/path matching rules");
                failures++;
            }
            else
            {
                Console.WriteLine("PASS: Hardened process, browser, WebView2 & path matching rules");
            }

            // 7. Hotkey parser & post-Dispose safety
            uint mods;
            Keys key;
            bool hkValid = HotkeyManager.TryParseSpec("Ctrl+Alt+M", out mods, out key) && key == Keys.M;
            bool hkDigit = HotkeyManager.TryParseSpec("Ctrl+1", out mods, out key) && key == Keys.D1;
            bool hkRejectBad = !HotkeyManager.TryParseSpec("Ctrl+12345", out mods, out key) &&
                               !HotkeyManager.TryParseSpec("Ctrl+A+B", out mods, out key) &&
                               !HotkeyManager.TryParseSpec("Ctrl+LButton", out mods, out key);
            bool hkPostDispose = false;
            using (var hm = new HotkeyManager())
            {
                hm.Dispose();
                hkPostDispose = !hm.Register("Ctrl+Alt+Shift+F11");
            }
            if (!hkValid || !hkDigit || !hkRejectBad || !hkPostDispose)
            {
                Console.WriteLine("FAIL: HotkeyManager hardened validation / post-dispose guard");
                failures++;
            }
            else
            {
                Console.WriteLine("PASS: HotkeyManager hardened validation & post-dispose guard");
            }

            // 8. Config DeepClone + NormalizeApps null safety + Emoji grapheme badge
            var cfg = new AppConfig();
            cfg.QuotaRefreshMinutes = 999999;
            cfg.UpdateRepoSlug = UpdateService.LegacyRepoSlug;
            cfg.Apps = new List<TrackedAppProfile>
            {
                null,
                new TrackedAppProfile { DisplayName = "🎯 Agent", AccentHex = "#FACC15" }
            };
            ConfigManager.NormalizeConfig(cfg);
            if (cfg.QuotaRefreshMinutes != 1440 || cfg.UpdateRepoSlug != UpdateService.DefaultRepoSlug || cfg.Apps.Count != 1 || string.IsNullOrEmpty(cfg.Apps[0].Id) || char.IsHighSurrogate(cfg.Apps[0].ShortBadge[0]) && cfg.Apps[0].ShortBadge.Length == 1)
            {
                Console.WriteLine("FAIL: ConfigManager normalization / emoji surrogate safety");
                failures++;
            }
            else
            {
                Console.WriteLine("PASS: ConfigManager normalization, clamping & emoji grapheme safety");
            }

            // 9. Icon Renderer + contrast check
            try
            {
                using (var i1 = IconRenderer.CreateMainTrayIcon(0, 3, false))
                using (var i2 = IconRenderer.CreateMainTrayIcon(1, 3, true))
                using (var i3 = IconRenderer.CreateMainTrayIcon(3, 3, false))
                using (var a1 = IconRenderer.CreatePerAppTrayIcon("CL", "#FACC15", false, true))
                using (var a2 = IconRenderer.CreatePerAppTrayIcon("A", "#6366F1", true, false))
                {
                    if (i1.Width != 32 || a1.Width != 32) throw new Exception("Unexpected icon size");
                    if (IconRenderer.GetContrastTextColor(Color.FromArgb(250, 204, 21)).R > 40) throw new Exception("Light yellow should use dark text");
                }
                Console.WriteLine("PASS: Procedural GDI+ tray icon renderer & luminance contrast");
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: Icon renderer -> " + ex.Message);
                failures++;
            }

            // 10. Unified Single-Pass WASAPI CoreAudio COM live benchmark & check
            try
            {
                using (var audio = new CoreAudioService())
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    List<AudioSessionInfo> sessions;
                    Dictionary<string, AppAudioState> states;
                    audio.CaptureUnifiedSnapshot(defaults, true, out sessions, out states);
                    sw.Stop();
                    Console.WriteLine(string.Format("PASS: Unified WASAPI single-pass check ({0} sessions, {1} profiles, {2} ms)", sessions.Count, states.Count, sw.ElapsedMilliseconds));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: WASAPI CoreAudio COM -> " + ex);
                failures++;
            }

            // 11. CallFocusService (WASAPI Capture + Hysteresis + Classification)
            string cfRes = CallFocusService.RunSelfTest();
            if (string.IsNullOrEmpty(cfRes) || !cfRes.StartsWith("PASS"))
            {
                Console.WriteLine("FAIL: CallFocusService -> " + cfRes);
                failures++;
            }
            else
            {
                Console.WriteLine("PASS: CallFocusService -> " + cfRes);
            }

            // 12. AgentActivityService (WAV chime + Window Enum + Transitions + Badges)
            string actRes = AgentActivityService.RunSelfTest();
            if (string.IsNullOrEmpty(actRes) || !actRes.StartsWith("PASS"))
            {
                Console.WriteLine("FAIL: AgentActivityService -> " + actRes);
                failures++;
            }
            else
            {
                Console.WriteLine("PASS: AgentActivityService -> " + actRes);
            }

            // 13. BurnRateTracker (Burn Math + Reset Jump + Sparkline + Recommender)
            string brRes = BurnRateTracker.RunSelfTest();
            if (string.IsNullOrEmpty(brRes) || !brRes.StartsWith("PASS"))
            {
                Console.WriteLine("FAIL: BurnRateTracker -> " + brRes);
                failures++;
            }
            else
            {
                Console.WriteLine("PASS: BurnRateTracker -> " + brRes);
            }

            // 14. UpdateService (SemVer + GitHub Release JSON + HTTPS-only URL guard)
            string updRes = UpdateService.RunSelfTest();
            if (string.IsNullOrEmpty(updRes) || !updRes.StartsWith("PASS"))
            {
                Console.WriteLine("FAIL: UpdateService -> " + updRes);
                failures++;
            }
            else
            {
                Console.WriteLine("PASS: UpdateService -> " + updRes);
            }

            // 15. BrandIcons Monograms + TaskbarStripForm Per-Pixel Alpha & 500x GDI Zero-Leak Stress Test
            try
            {
                string[] keys = new string[] { "claude", "antigravity", "codex", "cursor", "windsurf", "vscode", "terminal" };
                using (var testBmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(testBmp))
                {
                    foreach (var k in keys)
                    {
                        if (!BrandIcons.DrawBrandGlyphByKey(g, k, new RectangleF(2, 2, 28, 28), Color.White))
                        {
                            throw new Exception("BrandIcons failed to draw key: " + k);
                        }
                    }
                    BrandIcons.DrawMonogramSquircle(g, "C", new RectangleF(2, 2, 28, 28), Color.Coral, false, 6f);
                }

                var stripCfg = new AppConfig { Apps = ConfigManager.CreateDefaultApps(), ShowTaskbarStrip = true };
                var stripStates = new Dictionary<string, AppAudioState>(StringComparer.OrdinalIgnoreCase);
                var stripQuotas = new Dictionary<string, ProviderQuota>(StringComparer.OrdinalIgnoreCase);
                stripQuotas["claude"] = new ProviderQuota
                {
                    Primary = new QuotaWindow { Label = "5h", UsedPercent = 32, RemainingPercent = 68 },
                    Secondary = new QuotaWindow { Label = "7d", UsedPercent = 18, RemainingPercent = 82 }
                };

                using (var strip = new TaskbarStripForm(null))
                {
                    strip.UpdateData(stripCfg, stripStates, stripQuotas);
                    strip.Location = new Point(-32000, -32000);
                    strip.Show();

                    // Verify corner pixel is pure Alpha == 0 (seamless per-pixel transparency) & module center has Alpha >= 1 (clickable!)
                    using (var snap = strip.RenderStripBitmap())
                    {
                        Color corner = snap.GetPixel(0, 0);
                        Color insideMod = snap.GetPixel(Math.Min(snap.Width - 1, 14), Math.Min(snap.Height - 1, snap.Height / 2));
                        if (corner.A != 0) throw new Exception("Expected transparent corner alpha=0, got A=" + corner.A);
                        if (insideMod.A == 0) throw new Exception("Expected clickable alpha>=1 inside module");
                    }

                    // Warm up 10 frames then measure 500 consecutive UpdateLayeredWindow frames for zero GDI handle leaks!
                    for (int i = 0; i < 10; i++) strip.RedrawLayered();
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    IntPtr hProc = GetCurrentProcess();
                    uint gdiBefore = GetGuiResources(hProc, 0);
                    for (int i = 0; i < 500; i++)
                    {
                        strip.RedrawLayered();
                    }
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    uint gdiAfter = GetGuiResources(hProc, 0);
                    int gdiDelta = (int)gdiAfter - (int)gdiBefore;
                    if (gdiDelta > 2)
                    {
                        throw new Exception("GDI handle leak detected during 500x UpdateLayeredWindow: delta=+" + gdiDelta);
                    }
                    Console.WriteLine(string.Format("PASS: BrandIcons (7 glyphs) + Per-Pixel Alpha (corner A=0) + 500x UpdateLayeredWindow GDI delta={0:+0;-0;0} ({1}->{2})", gdiDelta, gdiBefore, gdiAfter));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: BrandIcons / Layered Strip GDI -> " + ex.ToString());
                failures++;
            }

            // 16. PE Assembly Version Metadata + Flyout Alt+F4 Non-Dispose Close Guard
            try
            {
                var asmVer = typeof(Program).Assembly.GetName().Version;
                if (asmVer == null || (asmVer.Major == 0 && asmVer.Minor == 0))
                {
                    throw new Exception("Assembly version is 0.0.0.0 — AssemblyInfo missing!");
                }
                using (var f = new FlyoutForm(null))
                {
                    f.Location = new Point(-32000, -32000);
                    f.Show();
                    f.Close(); // simulates Alt+F4 (UserClosing) — must hide, NOT dispose!
                    if (f.IsDisposed || f.Visible)
                    {
                        throw new Exception("FlyoutForm was disposed or stayed visible on UserClosing!");
                    }
                }
                Console.WriteLine("PASS: PE AssemblyInfo v" + asmVer + " + Flyout Alt+F4 Hide-Instead-Of-Dispose guard OK");
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: AssemblyInfo / Flyout Close guard -> " + ex.Message);
                failures++;
            }

            // 17. EN/DE Localization Engine + Language-Independent DarkMenuRenderer Tag Check
            try
            {
                string prevLang = L.Setting;
                L.SetLanguage("en");
                if (L.IsGerman || L.MutedUpper != "MUTED" || L.Save != "Save") throw new Exception("EN localization failed");
                L.SetLanguage("de");
                if (!L.IsGerman || L.MutedUpper != "STUMM" || L.Save != "Speichern") throw new Exception("DE localization failed");
                L.SetLanguage(prevLang);
                Console.WriteLine("PASS: EN/DE Localization engine roundtrip OK");
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: Localization -> " + ex.Message);
                failures++;
            }

            // 18. Security Opt-In Guard: Imported Config Must Disable Arbitrary Custom Commands
            try
            {
                var tmpCfg = new AppConfig { AllowCustomQuotaCommands = true, Apps = ConfigManager.CreateDefaultApps() };
                string tmpFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aioverseer_sec_test_" + Guid.NewGuid().ToString("N") + ".json");
                try
                {
                    if (!ConfigManager.ExportToFile(tmpCfg, tmpFile)) throw new Exception("ExportToFile failed");
                    var imported = ConfigManager.ImportFromFile(tmpFile);
                    if (imported == null || imported.AllowCustomQuotaCommands)
                    {
                        throw new Exception("ImportFromFile did not force AllowCustomQuotaCommands=false!");
                    }
                }
                finally
                {
                    try { if (System.IO.File.Exists(tmpFile)) System.IO.File.Delete(tmpFile); } catch { }
                }
                Console.WriteLine("PASS: Config Export/Import + CustomQuotaCommand security opt-in guard OK");
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: Config Export/Import security -> " + ex.Message);
                failures++;
            }

            // 19. Native Win32 silent subprocess launcher (CREATE_NO_WINDOW + SW_HIDE + NUL stdin + JobObject)
            try
            {
                string hpRes = QuotaService.RunHiddenProcessSelfTest();
                Console.WriteLine(hpRes);
                if (!hpRes.StartsWith("PASS")) failures++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: Native hidden process self-test -> " + ex.Message);
                failures++;
            }

            // 20. 1-Click Local AI Handoff Engine (Claude / Codex / Antigravity JSONL + Git root inference + Secret Redaction)
            try
            {
                string hoRes = HandoffService.RunSelfTest();
                Console.WriteLine(hoRes);
                if (!hoRes.StartsWith("PASS")) failures++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: HandoffService self-test -> " + ex.Message);
                failures++;
            }

            // 21. Project Sync Capsule Crypto (AES-256-CBC + HMAC-SHA256 + Tamper Reject + .env/Traversal/Cred-Strip)
            try
            {
                string cryRes = SyncCapsuleService.RunCryptoAndHygieneSelfTest();
                Console.WriteLine(cryRes);
                if (!cryRes.StartsWith("PASS")) failures++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: SyncCapsule crypto self-test -> " + ex.Message);
                failures++;
            }

            // 22. Full Cross-PC Git Sync E2E (PC WIP diff+new file -> AES-256 Git Push -> Laptop Pull -> Auto-Stash -> Safe Apply)
            try
            {
                string e2eRes = SyncCapsuleService.RunGitEndToEndSelfTest();
                Console.WriteLine(e2eRes);
                if (!e2eRes.StartsWith("PASS")) failures++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: SyncCapsule Git E2E self-test -> " + ex.Message);
                failures++;
            }

            // 23. Claude Code /usage: output parser, sign-in detection, check interval and choice of source
            try
            {
                string cuRes = ClaudeUsageCliTests.Run();
                Console.WriteLine(cuRes);
                if (!cuRes.StartsWith("PASS", StringComparison.Ordinal)) failures++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: Claude Code /usage self-test -> " + ex.Message);
                failures++;
            }

            // 24. Sleep / shut down when agents are done: log endings and rules, without touching the real power state
            try
            {
                string pwRes = PowerWhenDoneTests.Run();
                Console.WriteLine(pwRes);
                if (!pwRes.StartsWith("PASS", StringComparison.Ordinal)) failures++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: Sleep / shut down when done self-test -> " + ex.Message);
                failures++;
            }

            Console.WriteLine(failures == 0 ? "=== ALL 24 REGRESSION SELF-TESTS PASSED ===" : ("=== FAILED: " + failures + " ==="));
            return failures == 0 ? 0 : 1;
        }

        private static int RenderPreview(string outputPath)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var cfg = new AppConfig();
            cfg.Apps = ConfigManager.CreateDefaultApps();
            cfg.Apps[0].DesiredMuted = true;
            cfg.Apps[0].ShowOwnTrayIcon = true;
            cfg.Apps[1].ShowOwnTrayIcon = true;

            var states = new Dictionary<string, AppAudioState>(StringComparer.OrdinalIgnoreCase);
            states["claude"] = new AppAudioState { AppId = "claude", IsProcessRunning = true, HasAudioSession = true, IsMuted = true, StickyArmed = true, Volume = 0.85f, PeakLevel = 0f };
            states["antigravity"] = new AppAudioState { AppId = "antigravity", IsProcessRunning = true, HasAudioSession = true, IsAnySessionActive = true, IsMuted = false, Volume = 0.72f, PeakLevel = 0.65f };
            states["codex"] = new AppAudioState { AppId = "codex", IsProcessRunning = true, HasAudioSession = true, IsAnySessionActive = true, IsMuted = false, Volume = 0.90f, PeakLevel = 0.78f };

            var quotas = new Dictionary<string, ProviderQuota>(StringComparer.OrdinalIgnoreCase);
            quotas["claude"] = new ProviderQuota
            {
                ProviderId = "claude",
                Status = QuotaStatus.Live,
                SourceTag = "Live",
                Primary = new QuotaWindow { Label = "5h", UsedPercent = 68, RemainingPercent = 32, ResetsAtUtc = DateTime.UtcNow.AddHours(2).AddMinutes(14) },
                Secondary = new QuotaWindow { Label = "7d", UsedPercent = 26, RemainingPercent = 74, ResetsAtUtc = DateTime.UtcNow.AddDays(4).AddHours(5) }
            };
            quotas["antigravity"] = new ProviderQuota
            {
                ProviderId = "antigravity",
                Status = QuotaStatus.Live,
                SourceTag = "agy CLI",
                Primary = new QuotaWindow { Label = "Gemini 5h", UsedPercent = 22, RemainingPercent = 78, ResetsAtUtc = DateTime.UtcNow.AddHours(3).AddMinutes(40) },
                Secondary = new QuotaWindow { Label = "3P / Claude 5h", UsedPercent = 88, RemainingPercent = 12, ResetsAtUtc = DateTime.UtcNow.AddHours(1).AddMinutes(5) }
            };
            quotas["codex"] = new ProviderQuota
            {
                ProviderId = "codex",
                Status = QuotaStatus.Local,
                SourceTag = "Lokal · Plus",
                Primary = new QuotaWindow { Label = "5h", UsedPercent = 42, RemainingPercent = 58, ResetsAtUtc = DateTime.UtcNow.AddHours(1).AddMinutes(52) },
                Secondary = new QuotaWindow { Label = "7d", UsedPercent = 17, RemainingPercent = 83, ResetsAtUtc = DateTime.UtcNow.AddDays(5) }
            };

            var others = new List<FlyoutForm.OtherAudioAppRow>
            {
                new FlyoutForm.OtherAudioAppRow { ProcessName = "Spotify", DisplayName = "Spotify", IsMuted = false, Volume = 0.6f, PeakLevel = 0.4f, IsActive = true },
                new FlyoutForm.OtherAudioAppRow { ProcessName = "Discord", DisplayName = "Discord", IsMuted = true, Volume = 1.0f, PeakLevel = 0f, IsActive = false }
            };

            using (var f = new FlyoutForm(null))
            {
                var mockSync = new SyncCapsule
                {
                    CapsuleId = "preview01",
                    ProjectName = "acme-saas",
                    SourceMachine = "WORKSTATION-PC",
                    SourceDisplayName = "Claude",
                    CreatedAtUtc = DateTime.UtcNow.AddMinutes(-2).ToString("yyyy-MM-ddTHH:mm:ssZ")
                };
                f.UpdateData(cfg, states, quotas, others, false, DateTime.Now, false, null, null, null, null, null, mockSync, 1);
                var unused = f.Handle;
                using (var bmp = new Bitmap(f.Width, f.Height))
                {
                    f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                    bmp.Save(outputPath, System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            return 0;
        }

        private static int RenderHandoffPreview(string outputPath, int tabIndex)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var cfg = new AppConfig { Apps = ConfigManager.CreateDefaultApps(), SyncMode = "git", SyncGitRepoUrl = "https://github.com/example/aioverseer-sync.git", SyncEncryptEnabled = true };
            var quotas = new Dictionary<string, ProviderQuota>(StringComparer.OrdinalIgnoreCase);
            quotas["claude"] = new ProviderQuota { ProviderId = "claude", Status = QuotaStatus.Live, Primary = new QuotaWindow { Label = "5h", UsedPercent = 84, RemainingPercent = 16 } };
            quotas["antigravity"] = new ProviderQuota { ProviderId = "antigravity", Status = QuotaStatus.Live, Primary = new QuotaWindow { Label = "5h", UsedPercent = 6, RemainingPercent = 94 } };
            quotas["codex"] = new ProviderQuota { ProviderId = "codex", Status = QuotaStatus.Local, Primary = new QuotaWindow { Label = "5h", UsedPercent = 22, RemainingPercent = 78 } };

            using (var dlg = new HandoffForm(cfg, quotas, "antigravity", "claude", tabIndex, null, null, null, null))
            {
                dlg.StartPosition = FormStartPosition.Manual;
                dlg.Location = new Point(-32000, -32000);
                dlg.Show();
                // Pump message loop briefly so async session & git loading settles before snapshotting
                var deadline = DateTime.UtcNow.AddMilliseconds(1800);
                while (DateTime.UtcNow < deadline)
                {
                    Application.DoEvents();
                    Thread.Sleep(25);
                }
                using (var bmp = new Bitmap(dlg.Width, dlg.Height))
                {
                    dlg.DrawToBitmap(bmp, new Rectangle(0, 0, dlg.Width, dlg.Height));
                    bmp.Save(outputPath, System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            return 0;
        }

        /// <summary>Diagnosis for "sleep / shut down when agents are done": what it sees right now. Prints no paths and no content.</summary>
        private static int PrintAgentTurns()
        {
            var scanner = new AgentTurnScanner();
            var activity = new AgentActivityService();
            activity.AgentCommandsBusy();
            for (int i = 0; i < 3; i++)
            {
                if (i > 0) Thread.Sleep(5000);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var scan = scanner.Scan(DateTime.UtcNow);
                long scanMs = sw.ElapsedMilliseconds;
                bool busy = activity.AgentCommandsBusy();
                Console.WriteLine("scan ok={0}{5} {1} ms | working={2} | commands busy={3} ({4} ms)", scan.Ok, scanMs, scan.WorkingCount, busy, sw.ElapsedMilliseconds - scanMs,
                    scan.Error.Length > 0 ? " (" + scan.Error + ")" : "");
                if (i < 2) continue;
                foreach (var s in scan.Sessions)
                {
                    Console.WriteLine("  {0}{1}: {2}, last write {3:0.0} min ago", s.ProviderId, s.IsSubagent ? " subagent" : "", s.State, (DateTime.UtcNow - s.LastWriteUtc).TotalMinutes);
                }
            }
            Console.WriteLine("sleep support: " + PowerActions.DescribeSleepSupport());
            return 0;
        }

        private static int RenderVisualSuite(string outDir)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (!System.IO.Directory.Exists(outDir)) System.IO.Directory.CreateDirectory(outDir);

            L.SetLanguage("en");
            var cfg = new AppConfig();
            cfg.Apps = ConfigManager.CreateDefaultApps();
            cfg.SyncMode = "git";
            cfg.SyncGitRepoUrl = "https://github.com/example/aioverseer-sync.git";
            cfg.SyncEncryptEnabled = true;

            var states = new Dictionary<string, AppAudioState>(StringComparer.OrdinalIgnoreCase);
            states["claude"] = new AppAudioState { AppId = "claude", IsProcessRunning = true, HasAudioSession = true, IsAnySessionActive = true, IsMuted = true, StickyArmed = true, Volume = 0.85f, PeakLevel = 0.0f };
            states["antigravity"] = new AppAudioState { AppId = "antigravity", IsProcessRunning = true, HasAudioSession = true, IsAnySessionActive = true, IsMuted = false, Volume = 1.0f, PeakLevel = 0.45f };
            states["codex"] = new AppAudioState { AppId = "codex", IsProcessRunning = true, HasAudioSession = true, IsAnySessionActive = true, IsMuted = false, Volume = 0.90f, PeakLevel = 0.0f };

            var quotas = new Dictionary<string, ProviderQuota>(StringComparer.OrdinalIgnoreCase);
            quotas["claude"] = new ProviderQuota
            {
                ProviderId = "claude",
                Status = QuotaStatus.Live,
                SourceTag = "Live",
                SourceDetail = "Claude Code /usage",
                Primary = new QuotaWindow { Label = "5h", UsedPercent = 24, RemainingPercent = 76, ResetsAtUtc = DateTime.UtcNow.AddHours(2).AddMinutes(42) },
                Secondary = new QuotaWindow { Label = "7d", UsedPercent = 48, RemainingPercent = 52, ResetsAtUtc = DateTime.UtcNow.AddDays(3).AddHours(14) }
            };
            quotas["antigravity"] = new ProviderQuota
            {
                ProviderId = "antigravity",
                Status = QuotaStatus.Live,
                SourceTag = "agy CLI",
                SourceDetail = "agy CLI (Antigravity)",
                Primary = new QuotaWindow { Label = "5h", UsedPercent = 6, RemainingPercent = 94, ResetsAtUtc = DateTime.UtcNow.AddHours(3).AddMinutes(45) },
                Secondary = new QuotaWindow { Label = "7d", UsedPercent = 12, RemainingPercent = 88, ResetsAtUtc = DateTime.UtcNow.AddDays(2).AddHours(11) }
            };
            quotas["codex"] = new ProviderQuota
            {
                ProviderId = "codex",
                Status = QuotaStatus.Live,
                SourceTag = "Live · Prolite",
                SourceDetail = "~/.codex/sessions",
                Primary = new QuotaWindow { Label = "7d", UsedPercent = 14, RemainingPercent = 86, ResetsAtUtc = DateTime.UtcNow.AddDays(5).AddHours(9) }
            };

            var activities = new Dictionary<string, AgentActivityInfo>(StringComparer.OrdinalIgnoreCase);
            activities["claude"] = new AgentActivityInfo { AppId = "claude", State = AgentActivityState.Working, StatusLabel = "Working..." };
            activities["antigravity"] = new AgentActivityInfo { AppId = "antigravity", State = AgentActivityState.Working, StatusLabel = "Working..." };
            activities["codex"] = new AgentActivityInfo { AppId = "codex", State = AgentActivityState.Idle, StatusLabel = "Ready" };

            var burns = new Dictionary<string, BurnRateMetrics>(StringComparer.OrdinalIgnoreCase);
            burns["claude"] = new BurnRateMetrics
            {
                SummaryText = "▲ Empty in ~1h 55m (before reset · ~18%/h)",
                WillHitLimitBeforeReset = true,
                SparklinePoints = new List<float> { 0.96f, 0.92f, 0.89f, 0.85f, 0.82f, 0.79f, 0.76f }
            };
            burns["codex"] = new BurnRateMetrics
            {
                SummaryText = "Usage steady",
                WillHitLimitBeforeReset = false,
                SparklinePoints = new List<float> { 0.92f, 0.90f, 0.89f, 0.88f, 0.87f, 0.86f }
            };

            var callSnap = new CallFocusSnapshot { IsInCall = true, ActiveCallApps = new List<string> { "Discord" } };
            var rec = new SmartRecommendation
            {
                BestAppId = "antigravity",
                BestAppName = "Antigravity",
                BestRemainingPercent = 94,
                ShouldWarnSwitch = true,
                BannerText = "Tip: Antigravity still has 94% free"
            };

            var others = new List<FlyoutForm.OtherAudioAppRow>
            {
                new FlyoutForm.OtherAudioAppRow { ProcessName = "Spotify", DisplayName = "Spotify", IsMuted = false, Volume = 0.6f, PeakLevel = 0.4f, IsActive = true },
                new FlyoutForm.OtherAudioAppRow { ProcessName = "Discord", DisplayName = "Discord", IsMuted = true, Volume = 1.0f, PeakLevel = 0f, IsActive = false },
                new FlyoutForm.OtherAudioAppRow { ProcessName = "Chrome", DisplayName = "Chrome", IsMuted = false, Volume = 0.8f, PeakLevel = 0f, IsActive = false }
            };

            // 1. Flyout Mixer (Obsidian Hairline)
            using (var f = new FlyoutForm(null))
            {
                f.UpdateData(cfg, states, quotas, others, false, DateTime.Now, false, activities, burns, null, null, null, null, 0);
                var unused = f.Handle;
                using (var bmp = new Bitmap(f.Width, f.Height))
                {
                    f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                    bmp.Save(System.IO.Path.Combine(outDir, "flyout-mixer.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            }

            // Countdown of "sleep / shut down when agents are done" and its line in the flyout
            using (var f = new FlyoutForm(null))
            {
                f.SetPowerBanner("Shutdown · Claude, Codex working");
                f.UpdateData(cfg, states, quotas, others, false, DateTime.Now, false, activities, burns, null, null, null, null, 0);
                var unused = f.Handle;
                using (var bmp = new Bitmap(f.Width, f.Height))
                {
                    f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                    bmp.Save(System.IO.Path.Combine(outDir, "flyout-power.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            using (var c = new PowerCountdownForm(PowerWhenDoneAction.Shutdown, "Claude: done · Codex: limit reached"))
            {
                var unused = c.Handle;
                c.SetSecondsLeft(42);
                using (var bmp = new Bitmap(c.Width, c.Height))
                {
                    c.DrawToBitmap(bmp, new Rectangle(0, 0, c.Width, c.Height));
                    bmp.Save(System.IO.Path.Combine(outDir, "power-countdown.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            }

            // 2. Hero Taskbar Strip across Windows 11 Dark, Accent/Mica, and Light themes + 3. Hover Telemetry Card
            using (var strip = new TaskbarStripForm(null))
            {
                strip.SetPreviewTheme(false);
                strip.UpdateData(cfg, states, quotas, activities, burns, null, null);
                using (var rawDark = strip.RenderStripBitmap())
                {
                    strip.SetPreviewTheme(true);
                    strip.UpdateData(cfg, states, quotas, activities, burns, null, null);
                    using (var rawLight = strip.RenderStripBitmap())
                    {
                        int canvasW = 840;
                        int barH = 48;
                        int padX = 20;
                        int padY = 18;
                        int gapY = 18;
                        int canvasH = padY * 2 + barH * 3 + gapY * 2;
                        using (var hero = new Bitmap(canvasW, canvasH))
                        using (var g = Graphics.FromImage(hero))
                        {
                            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                            g.TextContrast = 0;
                            g.Clear(Color.FromArgb(9, 9, 11));

                            string[] titles = new string[] { "Windows 11 Dark Taskbar", "Windows 11 Accent / Mica Taskbar", "Windows 11 Light Taskbar" };
                            Color[] barBgs = new Color[] { Color.FromArgb(20, 20, 23), Color.FromArgb(30, 24, 46), Color.FromArgb(241, 244, 249) };
                            Color[] barTops = new Color[] { Color.FromArgb(44, 44, 52), Color.FromArgb(62, 50, 92), Color.FromArgb(212, 218, 228) };
                            Color[] lblCols = new Color[] { Color.FromArgb(124, 124, 136), Color.FromArgb(148, 138, 178), Color.FromArgb(100, 110, 128) };
                            Color[] clkCols = new Color[] { Color.FromArgb(236, 236, 242), Color.FromArgb(240, 238, 248), Color.FromArgb(24, 24, 30) };

                            using (var fLbl = ObsidianChrome.CreateUiFont(10.0f, false))
                            using (var fClk = ObsidianChrome.CreateUiFont(8.8f, false))
                            using (var sfL = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
                            using (var sfR = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
                            {
                                for (int i = 0; i < 3; i++)
                                {
                                    int by = padY + i * (barH + gapY);
                                    int barW = canvasW - padX * 2;
                                    using (var bg = new SolidBrush(barBgs[i]))
                                    using (var topPen = new Pen(barTops[i], 1f))
                                    {
                                        g.FillRectangle(bg, padX, by, barW, barH);
                                        g.DrawLine(topPen, padX, by, padX + barW, by);
                                    }
                                    using (var lBr = new SolidBrush(lblCols[i]))
                                    {
                                        g.DrawString(titles[i], fLbl, lBr, new RectangleF(padX + 20, by, 280, barH), sfL);
                                    }
                                    Bitmap stripBmp = (i == 2) ? rawLight : rawDark;
                                    int stripX = padX + barW - 96 - stripBmp.Width;
                                    int stripY = by + (barH - stripBmp.Height) / 2;
                                    g.DrawImage(stripBmp, stripX, stripY);
                                    using (var cBr = new SolidBrush(clkCols[i]))
                                    {
                                        g.DrawString("14:30\n26.12.2026", fClk, cBr, new RectangleF(padX + barW - 92, by, 76, barH), sfR);
                                    }
                                }
                            }
                            hero.Save(System.IO.Path.Combine(outDir, "hero-taskbar.png"), System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }
                }

                using (var hoverCard = strip.RenderHoverCardPreview(cfg.Apps[0], states["claude"], quotas["claude"], activities["claude"], burns["claude"], callSnap, rec))
                {
                    hoverCard.Save(System.IO.Path.Combine(outDir, "hover-card.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            }

            // 4. Handoff, Fresh Chat Cold Reset & Sync Dialog (100% synthetic privacy-safe demo!)
            using (var dlg = new HandoffForm(cfg, quotas, "antigravity", "claude", 0, null, null, null, null))
            {
                dlg.StartPosition = FormStartPosition.Manual;
                dlg.Location = new Point(-32000, -32000);
                dlg.Show();
                Application.DoEvents();
                var demoSession = new HandoffSessionSummary
                {
                    ProviderId = "antigravity",
                    SessionId = "demo-session-01",
                    Title = "Refactor Stripe webhook retry queue",
                    WorkspacePath = @"C:\Projects\acme-saas",
                    ProjectName = "acme-saas",
                    LastModel = "gemini-pro",
                    LastModifiedUtc = DateTime.UtcNow.AddMinutes(-1),
                    TotalUserTurns = 6,
                    RecentTurns = new List<HandoffTurn>
                    {
                        new HandoffTurn { Role = "user", Text = "Add exponential backoff with idempotency keys for failed Stripe invoice webhooks." },
                        new HandoffTurn { Role = "assistant", Text = "Implemented WebhookRetryQueue with jittered backoff and idempotency key deduplication; unit tests pass. Remaining: wire dead-letter alerting." }
                    }
                };
                var demoGit = new HandoffGitSnapshot
                {
                    IsGitRepo = true,
                    RootPath = @"C:\Projects\acme-saas",
                    Branch = "feat/billing-v2",
                    TotalChangedCount = 4,
                    ChangedFiles = new List<string>
                    {
                        "M src/billing/webhookHandler.ts",
                        "M src/billing/retryQueue.ts",
                        "M tests/billing/webhook.spec.ts",
                        "?? src/billing/deadLetterAlert.ts"
                    },
                    RecentCommits = new List<string>
                    {
                        "8f2c1a4 Add idempotent Stripe retry queue",
                        "3b91d0e Upgrade billing schema to v2"
                    }
                };
                dlg.LoadDemoPreviewState(demoSession, demoGit);
                Application.DoEvents();
                Thread.Sleep(80);
                Application.DoEvents();
                using (var bmp = new Bitmap(dlg.Width, dlg.Height))
                {
                    dlg.DrawToBitmap(bmp, new Rectangle(0, 0, dlg.Width, dlg.Height));
                    bmp.Save(System.IO.Path.Combine(outDir, "handoff-sync.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            }

            // 5. Settings Dialog (Borderless Obsidian Hairline)
            using (var setDlg = new SettingsForm(cfg, null))
            {
                setDlg.StartPosition = FormStartPosition.Manual;
                setDlg.Location = new Point(-32000, -32000);
                setDlg.Show();
                Application.DoEvents();
                Thread.Sleep(80);
                Application.DoEvents();
                using (var bmp = new Bitmap(setDlg.Width, setDlg.Height))
                {
                    setDlg.DrawToBitmap(bmp, new Rectangle(0, 0, setDlg.Width, setDlg.Height));
                    bmp.Save(System.IO.Path.Combine(outDir, "settings.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            }

            return 0;
        }
    }
}
