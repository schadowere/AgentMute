using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace AIOverseer
{
    public static class ConfigManager
    {
        private const string RunRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "AIOverseer";
        private const string LegacyRunValueName = "AgentMute";
        private static readonly object FileLock = new object();
        private static bool _legacyMigrationChecked;

        public static string AppDataDirectory
        {
            get
            {
                string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string newDir = Path.Combine(baseDir, "AIOverseer");
                if (!_legacyMigrationChecked)
                {
                    _legacyMigrationChecked = true;
                    TryMigrateLegacyAppData(Path.Combine(baseDir, "AgentMute"), newDir);
                }
                return newDir;
            }
        }

        private static void TryMigrateLegacyAppData(string oldDir, string newDir)
        {
            try
            {
                if (!Directory.Exists(oldDir)) return;
                if (File.Exists(Path.Combine(newDir, "config.json"))) return;
                if (!Directory.Exists(newDir)) Directory.CreateDirectory(newDir);
                foreach (var srcFile in Directory.GetFiles(oldDir))
                {
                    string dstFile = Path.Combine(newDir, Path.GetFileName(srcFile));
                    if (!File.Exists(dstFile))
                    {
                        try { File.Copy(srcFile, dstFile, false); } catch { }
                    }
                }
            }
            catch
            {
            }
        }

        public static string ConfigFilePath
        {
            get { return Path.Combine(AppDataDirectory, "config.json"); }
        }

        public static string QuotaCacheFilePath
        {
            get { return Path.Combine(AppDataDirectory, "quota-cache.json"); }
        }

        public static List<TrackedAppProfile> CreateDefaultApps()
        {
            return new List<TrackedAppProfile>
            {
                new TrackedAppProfile
                {
                    Id = "claude",
                    DisplayName = "Claude",
                    ShortBadge = "C",
                    BrandIcon = "appicon",
                    AccentHex = "#F2744B",
                    ProcessNames = new List<string> { "claude", "claude-desktop", "anthropicclaude" },
                    PathKeywords = new List<string> { @"\AnthropicClaude\", @"\Programs\Claude\", @"WindowsApps\Claude_" },
                    WindowKeywords = new List<string> { "Claude" },
                    DesiredMuted = false,
                    StickyMute = true,
                    ShowOwnTrayIcon = false,
                    QuotaProvider = "claude",
                    DashboardUrl = "https://claude.ai/settings/usage",
                    IsBuiltIn = true
                },
                new TrackedAppProfile
                {
                    Id = "antigravity",
                    DisplayName = "Antigravity",
                    ShortBadge = "A",
                    BrandIcon = "appicon",
                    AccentHex = "#4D8FFF",
                    ProcessNames = new List<string> { "antigravity", "agy", "antigravity-app", "antigravity-ide" },
                    PathKeywords = new List<string> { @"\Programs\Antigravity\", @"\Google\Antigravity\", @"\Local\Antigravity\" },
                    WindowKeywords = new List<string> { "Antigravity" },
                    DesiredMuted = false,
                    StickyMute = true,
                    ShowOwnTrayIcon = false,
                    QuotaProvider = "antigravity",
                    DashboardUrl = "https://antigravity.google/docs/plans",
                    IsBuiltIn = true
                },
                new TrackedAppProfile
                {
                    Id = "codex",
                    DisplayName = "Codex",
                    ShortBadge = "X",
                    BrandIcon = "appicon",
                    AccentHex = "#10D298",
                    ProcessNames = new List<string> { "codex", "codex-desktop", "openai-codex" },
                    PathKeywords = new List<string> { @"\OpenAI\Codex\", @"\Programs\Codex\", @"WindowsApps\OpenAI.Codex" },
                    WindowKeywords = new List<string> { "Codex" },
                    DesiredMuted = false,
                    StickyMute = true,
                    ShowOwnTrayIcon = false,
                    QuotaProvider = "codex",
                    DashboardUrl = "https://chatgpt.com/codex/settings/usage",
                    IsBuiltIn = true
                }
            };
        }

        public static List<TrackedAppProfile> CreateAppPresets()
        {
            return new List<TrackedAppProfile>
            {
                new TrackedAppProfile
                {
                    Id = "preset_cursor",
                    DisplayName = "Cursor",
                    ShortBadge = "CU",
                    BrandIcon = "cursor",
                    AccentHex = "#38BDF8",
                    ProcessNames = new List<string> { "cursor" },
                    PathKeywords = new List<string> { @"\Programs\cursor\", @"\Cursor\" },
                    WindowKeywords = new List<string> { "Cursor" },
                    StickyMute = true,
                    QuotaProvider = "none",
                    DashboardUrl = "https://www.cursor.com/settings"
                },
                new TrackedAppProfile
                {
                    Id = "preset_windsurf",
                    DisplayName = "Windsurf",
                    ShortBadge = "W",
                    BrandIcon = "windsurf",
                    AccentHex = "#06B6D4",
                    ProcessNames = new List<string> { "windsurf" },
                    PathKeywords = new List<string> { @"\Windsurf\" },
                    WindowKeywords = new List<string> { "Windsurf" },
                    StickyMute = true,
                    QuotaProvider = "none",
                    DashboardUrl = "https://codeium.com/profile"
                },
                new TrackedAppProfile
                {
                    Id = "preset_chatgpt",
                    DisplayName = "ChatGPT",
                    ShortBadge = "GP",
                    BrandIcon = "codex",
                    AccentHex = "#10D298",
                    ProcessNames = new List<string> { "chatgpt" },
                    PathKeywords = new List<string> { @"OpenAI.ChatGPT" },
                    WindowKeywords = new List<string> { "ChatGPT" },
                    StickyMute = true,
                    QuotaProvider = "codex",
                    DashboardUrl = "https://chatgpt.com/codex/settings/usage"
                },
                new TrackedAppProfile
                {
                    Id = "preset_vscode",
                    DisplayName = "VS Code",
                    ShortBadge = "VS",
                    BrandIcon = "vscode",
                    AccentHex = "#3B82F6",
                    ProcessNames = new List<string> { "code" },
                    PathKeywords = new List<string> { @"\Microsoft VS Code\" },
                    WindowKeywords = new List<string> { "Visual Studio Code" },
                    StickyMute = true,
                    QuotaProvider = "none",
                    DashboardUrl = ""
                },
                new TrackedAppProfile
                {
                    Id = "preset_terminal",
                    DisplayName = "Terminal",
                    ShortBadge = ">_",
                    BrandIcon = "terminal",
                    AccentHex = "#A855F7",
                    ProcessNames = new List<string> { "windowsterminal", "pwsh", "powershell" },
                    PathKeywords = new List<string> { @"WindowsTerminal" },
                    WindowKeywords = new List<string>(),
                    StickyMute = true,
                    QuotaProvider = "none",
                    DashboardUrl = ""
                },
                new TrackedAppProfile
                {
                    Id = "preset_perplexity",
                    DisplayName = "Perplexity",
                    ShortBadge = "P",
                    BrandIcon = "",
                    AccentHex = "#20B2AA",
                    ProcessNames = new List<string> { "perplexity" },
                    PathKeywords = new List<string> { @"\Perplexity\" },
                    WindowKeywords = new List<string> { "Perplexity" },
                    StickyMute = true,
                    QuotaProvider = "none",
                    DashboardUrl = "https://www.perplexity.ai/settings/account"
                }
            };
        }

        public static AppConfig Load()
        {
            var loaded = TryLoadFile(ConfigFilePath) ?? TryLoadFile(ConfigFilePath + ".bak");
            if (loaded != null)
            {
                NormalizeConfig(loaded);
                loaded.StartWithWindows = IsStartupEnabled();
                return loaded;
            }

            var defaults = new AppConfig();
            defaults.Apps = CreateDefaultApps();
            defaults.StartWithWindows = IsStartupEnabled();
            return defaults;
        }

        private static AppConfig TryLoadFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                string json = ReadAllTextShared(path);
                if (string.IsNullOrWhiteSpace(json)) return null;
                var serializer = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
                return serializer.Deserialize<AppConfig>(json);
            }
            catch
            {
                return null;
            }
        }

        public static void NormalizeConfig(AppConfig cfg)
        {
            if (cfg == null) return;
            if (cfg.Version < 2)
            {
                cfg.ShowTaskbarStrip = true;
                cfg.Version = 2;
                if (cfg.Apps != null)
                {
                    foreach (var a in cfg.Apps)
                    {
                        if (a == null) continue;
                        if (a.Id == "claude" && string.Equals(a.AccentHex, "#E07A5F", StringComparison.OrdinalIgnoreCase)) a.AccentHex = "#D97757";
                        if (a.Id == "antigravity" && string.Equals(a.AccentHex, "#6366F1", StringComparison.OrdinalIgnoreCase)) a.AccentHex = "#5B8DEF";
                        if (a.Id == "codex" && string.Equals(a.AccentHex, "#10B981", StringComparison.OrdinalIgnoreCase)) a.AccentHex = "#10A37F";
                    }
                }
            }
            if (cfg.Version < 3)
            {
                cfg.CallAutoMuteEnabled = true;
                cfg.AgentStatusEnabled = true;
                cfg.Version = 3;
            }
            if (cfg.Version < 4)
            {
                if (cfg.Apps != null)
                {
                    foreach (var a in cfg.Apps)
                    {
                        if (a == null) continue;
                        if (string.IsNullOrWhiteSpace(a.BrandIcon))
                        {
                            if (string.Equals(a.Id, "claude", StringComparison.OrdinalIgnoreCase)) a.BrandIcon = "claude";
                            else if (string.Equals(a.Id, "antigravity", StringComparison.OrdinalIgnoreCase)) a.BrandIcon = "antigravity";
                            else if (string.Equals(a.Id, "codex", StringComparison.OrdinalIgnoreCase)) a.BrandIcon = "codex";
                        }
                    }
                }
                cfg.Version = 4;
            }
            if (cfg.Version < 5)
            {
                if (string.IsNullOrWhiteSpace(cfg.Language)) cfg.Language = "auto";
                cfg.Version = 5;
            }
            if (cfg.Version < 6)
            {
                // Upgrade default profiles to real runtime-extracted Windows app icons (automatic monogram fallback)
                if (cfg.Apps != null)
                {
                    foreach (var a in cfg.Apps)
                    {
                        if (a == null) continue;
                        string bi = (a.BrandIcon ?? "").Trim().ToLowerInvariant();
                        if (bi != "terminal")
                        {
                            a.BrandIcon = "appicon";
                        }
                    }
                }
                cfg.Version = 6;
            }
            if (!string.IsNullOrWhiteSpace(cfg.UpdateManifestUrl) && !UpdateService.IsSafeTrustedHttpsUrl(cfg.UpdateManifestUrl))
            {
                cfg.UpdateManifestUrl = "";
            }
            if (string.Equals((cfg.UpdateRepoSlug ?? "").Trim().Trim('/'), UpdateService.LegacyRepoSlug, StringComparison.OrdinalIgnoreCase))
            {
                cfg.UpdateRepoSlug = UpdateService.DefaultRepoSlug;
            }
            if (string.IsNullOrWhiteSpace(cfg.UpdateManifestUrl) && string.IsNullOrWhiteSpace(cfg.UpdateRepoSlug))
            {
                cfg.UpdateRepoSlug = UpdateService.DefaultRepoSlug;
            }
            if (string.IsNullOrWhiteSpace(cfg.Language)) cfg.Language = "auto";
            if (cfg.QuotaRefreshMinutes < 2) cfg.QuotaRefreshMinutes = 5;
            if (cfg.QuotaRefreshMinutes > 1440) cfg.QuotaRefreshMinutes = 1440;
            string sm = (cfg.SyncMode ?? "off").Trim().ToLowerInvariant();
            if (sm != "git" && sm != "folder") sm = "off";
            cfg.SyncMode = sm;
            if (cfg.SyncGitRepoUrl == null) cfg.SyncGitRepoUrl = "";
            if (cfg.SyncFolderPath == null) cfg.SyncFolderPath = "";
            if (cfg.SyncRetentionCount < 5) cfg.SyncRetentionCount = 25;
            if (cfg.SyncRetentionCount > 100) cfg.SyncRetentionCount = 100;
            if (cfg.SyncPollMinutes < 1) cfg.SyncPollMinutes = 3;
            if (cfg.SyncPollMinutes > 120) cfg.SyncPollMinutes = 120;

            if (cfg.Apps == null)
            {
                cfg.Apps = CreateDefaultApps();
            }
            else
            {
                cfg.Apps.RemoveAll(delegate(TrackedAppProfile a) { return a == null; });
                if (cfg.Apps.Count == 0)
                {
                    cfg.Apps = CreateDefaultApps();
                }
            }

            NormalizeApps(cfg.Apps);
        }

        public static void NormalizeApps(List<TrackedAppProfile> apps)
        {
            if (apps == null) return;
            apps.RemoveAll(delegate(TrackedAppProfile a) { return a == null; });

            var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var app in apps)
            {
                if (string.IsNullOrWhiteSpace(app.DisplayName))
                {
                    app.DisplayName = "App";
                }
                else
                {
                    app.DisplayName = app.DisplayName.Trim();
                }

                if (string.IsNullOrWhiteSpace(app.Id) || !usedIds.Add(app.Id.Trim()))
                {
                    string gen;
                    do
                    {
                        gen = "app_" + Guid.NewGuid().ToString("N").Substring(0, 6);
                    } while (!usedIds.Add(gen));
                    app.Id = gen;
                }
                else
                {
                    app.Id = app.Id.Trim();
                }

                app.ProcessNames = CleanStringList(app.ProcessNames);
                app.PathKeywords = CleanStringList(app.PathKeywords);
                app.WindowKeywords = CleanStringList(app.WindowKeywords);

                if (string.IsNullOrWhiteSpace(app.ShortBadge))
                {
                    app.ShortBadge = TextHelpers.FirstGrapheme(app.DisplayName, "?").ToUpperInvariant();
                }
                else
                {
                    app.ShortBadge = app.ShortBadge.Trim().ToUpperInvariant();
                }

                if (string.IsNullOrWhiteSpace(app.AccentHex))
                {
                    app.AccentHex = "#38BDF8";
                }
                else if (string.Equals(app.AccentHex, "#D97757", StringComparison.OrdinalIgnoreCase))
                {
                    app.AccentHex = "#F2744B";
                }
                else if (string.Equals(app.AccentHex, "#5B8DEF", StringComparison.OrdinalIgnoreCase))
                {
                    app.AccentHex = "#4D8FFF";
                }
                else if (string.Equals(app.AccentHex, "#10A37F", StringComparison.OrdinalIgnoreCase))
                {
                    app.AccentHex = "#10D298";
                }
                if (string.IsNullOrWhiteSpace(app.QuotaProvider))
                {
                    app.QuotaProvider = "none";
                }
            }
        }

        private static List<string> CleanStringList(List<string> list)
        {
            var result = new List<string>();
            if (list == null) return result;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in list)
            {
                if (string.IsNullOrWhiteSpace(item)) continue;
                string trimmed = item.Trim();
                if (seen.Add(trimmed)) result.Add(trimmed);
            }
            return result;
        }

        public static void Save(AppConfig config)
        {
            if (config == null) return;
            var serializer = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
            string json = FormatJson(serializer.Serialize(config));
            WriteFileAtomic(ConfigFilePath, json);
        }

        public static bool ExportToFile(AppConfig config, string path)
        {
            if (config == null || string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
                string json = FormatJson(serializer.Serialize(config));
                WriteFileAtomic(path, json);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static AppConfig ImportFromFile(string path)
        {
            var loaded = TryLoadFile(path);
            if (loaded == null) return null;
            // Security: never enable arbitrary shell commands automatically from an imported config!
            loaded.AllowCustomQuotaCommands = false;
            NormalizeConfig(loaded);
            return loaded;
        }

        public static void WriteFileAtomic(string targetPath, string content)
        {
            lock (FileLock)
            {
                try
                {
                    string dir = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    string tmpPath = targetPath + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
                    string bakPath = targetPath + ".bak";
                    try
                    {
                        using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        using (var sw = new StreamWriter(fs, new UTF8Encoding(false)))
                        {
                            sw.Write(content);
                            sw.Flush();
                            fs.Flush(true);
                        }

                        if (File.Exists(targetPath))
                        {
                            try
                            {
                                File.Replace(tmpPath, targetPath, bakPath, true);
                            }
                            catch
                            {
                                File.Copy(tmpPath, targetPath, true);
                            }
                        }
                        else
                        {
                            try
                            {
                                File.Move(tmpPath, targetPath);
                            }
                            catch
                            {
                                File.Copy(tmpPath, targetPath, true);
                            }
                        }
                    }
                    finally
                    {
                        try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                    }
                }
                catch
                {
                    // Ignore IO write failures gracefully
                }
            }
        }

        public static string ReadAllTextShared(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8, true))
            {
                return sr.ReadToEnd();
            }
        }

        public static bool IsStartupEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunRegistryKey, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(RunValueName);
                    if (val == null) return false;
                    string s = val.ToString().Trim();
                    return !string.IsNullOrEmpty(s);
                }
            }
            catch
            {
                return false;
            }
        }

        public static void SetStartupEnabled(bool enable, string exePath)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunRegistryKey, true))
                {
                    if (key == null) return;
                    if (enable)
                    {
                        if (string.IsNullOrWhiteSpace(exePath)) return;
                        string cleanPath = exePath.Trim().Trim('"').TrimEnd('\\');
                        if (string.IsNullOrEmpty(cleanPath)) return;
                        key.SetValue(RunValueName, "\"" + cleanPath + "\" --autostart");
                        if (key.GetValue(LegacyRunValueName) != null)
                        {
                            key.DeleteValue(LegacyRunValueName, false);
                        }
                    }
                    else
                    {
                        if (key.GetValue(RunValueName) != null)
                        {
                            key.DeleteValue(RunValueName, false);
                        }
                        if (key.GetValue(LegacyRunValueName) != null)
                        {
                            key.DeleteValue(LegacyRunValueName, false);
                        }
                    }
                }
            }
            catch
            {
                // Ignore registry failures
            }
        }

        public static string FormatJson(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "{}";
            var sb = new StringBuilder(raw.Length * 2);
            int indent = 0;
            bool inString = false;
            bool escape = false;

            for (int i = 0; i < raw.Length; i++)
            {
                char ch = raw[i];
                if (inString)
                {
                    sb.Append(ch);
                    if (escape)
                    {
                        escape = false;
                    }
                    else if (ch == '\\')
                    {
                        escape = true;
                    }
                    else if (ch == '"')
                    {
                        inString = false;
                    }
                }
                else
                {
                    if (ch == '"')
                    {
                        inString = true;
                        sb.Append(ch);
                    }
                    else if (ch == '{' || ch == '[')
                    {
                        char closeChar = (ch == '{') ? '}' : ']';
                        // Compact empty {} or []
                        int nextNonWs = i + 1;
                        while (nextNonWs < raw.Length && char.IsWhiteSpace(raw[nextNonWs])) nextNonWs++;
                        if (nextNonWs < raw.Length && raw[nextNonWs] == closeChar)
                        {
                            sb.Append(ch);
                            sb.Append(closeChar);
                            i = nextNonWs;
                        }
                        else
                        {
                            sb.Append(ch);
                            sb.AppendLine();
                            indent++;
                            sb.Append(' ', indent * 2);
                        }
                    }
                    else if (ch == '}' || ch == ']')
                    {
                        sb.AppendLine();
                        indent = Math.Max(0, indent - 1);
                        sb.Append(' ', indent * 2);
                        sb.Append(ch);
                    }
                    else if (ch == ',')
                    {
                        sb.Append(ch);
                        sb.AppendLine();
                        sb.Append(' ', indent * 2);
                    }
                    else if (ch == ':')
                    {
                        sb.Append(": ");
                    }
                    else if (!char.IsWhiteSpace(ch))
                    {
                        sb.Append(ch);
                    }
                }
            }
            return sb.ToString();
        }
    }
}
