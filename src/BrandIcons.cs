using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace AIOverseer
{
    /// <summary>
    /// Trademark-safe runtime app icon & original monogram renderer for AIOverseer.
    /// Ships ZERO third-party logo assets in the binary: dynamically extracts the real Windows
    /// application icon directly from the user's own locally installed desktop or MSIX app
    /// (Claude, Antigravity, Codex, Cursor, VS Code, Windsurf, or any custom app), with automatic
    /// disk caching and crisp monogram fallback when an app is not installed yet.
    /// </summary>
    public static class BrandIcons
    {
        private const uint TH32CS_SNAPPROCESS = 0x00000002;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32W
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

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint PrivateExtractIconsW(
            string szFileName, int nIconIndex, int cxIcon, int cyIcon,
            IntPtr[] phicon, uint[] piconid, uint nIcons, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        private class CachedIconEntry
        {
            public Bitmap Bitmap;
            public int LastCheckedTick;
        }

        private static readonly object CacheLock = new object();
        private static readonly Dictionary<string, CachedIconEntry> LocalExeIconCache = new Dictionary<string, CachedIconEntry>(StringComparer.OrdinalIgnoreCase);

        public static string ResolveKey(TrackedAppProfile app)
        {
            if (app == null) return "appicon";
            if (!string.IsNullOrWhiteSpace(app.BrandIcon))
            {
                string k = app.BrandIcon.Trim().ToLowerInvariant();
                if (k == "monogram" || k == "terminal" || k == "appicon")
                {
                    return k;
                }
            }
            // Default to extracting the user's real installed Windows app icon (with automatic monogram fallback)
            return "appicon";
        }

        public static bool HasVectorGlyph(TrackedAppProfile app)
        {
            return app != null;
        }

        /// <summary>
        /// Draws the real installed Windows app icon (default) or user-selected monogram/terminal glyph inside `bounds`.
        /// Used in the Windows 11 taskbar strip (15x15px) and previews.
        /// </summary>
        public static bool DrawBrandGlyph(Graphics g, TrackedAppProfile app, RectangleF bounds, Color color)
        {
            return DrawBrandGlyph(g, app, bounds, color, false);
        }

        public static bool DrawBrandGlyph(Graphics g, TrackedAppProfile app, RectangleF bounds, Color color, bool lightBackground)
        {
            if (app == null || bounds.Width < 4f || bounds.Height < 4f) return false;

            string key = ResolveKey(app);
            if (key == "appicon")
            {
                Bitmap localBmp = TryGetLocalAppIconBitmap(app, lightBackground);
                if (localBmp != null)
                {
                    DrawCrispBitmap(g, localBmp, bounds, 1.0f);
                    return true;
                }
            }

            if (key == "terminal")
            {
                DrawGenericTerminalPrompt(g, bounds, color);
                return true;
            }

            string badge = string.IsNullOrWhiteSpace(app.ShortBadge)
                ? TextHelpers.FirstGrapheme(app.DisplayName ?? "?", "?").ToUpperInvariant()
                : app.ShortBadge.Trim().ToUpperInvariant();
            if (badge.Length > 2) badge = badge.Substring(0, 2);

            DrawCrispMonogram(g, badge, bounds, color);
            return true;
        }

        /// <summary>
        /// Draws the app avatar used in Flyout cards, Hover Card headers, and Settings list:
        /// uses the user's real installed Windows app icon when available (dimmed slightly when muted),
        /// seamlessly falling back to the gradient monogram squircle if not installed.
        /// </summary>
        public static void DrawAppAvatar(Graphics g, TrackedAppProfile app, RectangleF rect, Color accent, bool muted, float cornerRadius)
        {
            if (app != null && ResolveKey(app) == "appicon")
            {
                Bitmap localBmp = TryGetLocalAppIconBitmap(app, false);
                if (localBmp != null)
                {
                    var oldSmooth = g.SmoothingMode;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    try
                    {
                        // Subtle dark rounded container behind transparent icons (e.g. Antigravity / Codex)
                        Color bg = muted ? Color.FromArgb(40, 28, 32, 42) : Color.FromArgb(145, 24, 27, 36);
                        Color rim = muted ? Color.FromArgb(35, 255, 255, 255) : Color.FromArgb(45, accent.R, accent.G, accent.B);
                        using (var path = IconRenderer.CreateRoundedRect(rect, cornerRadius))
                        using (var br = new SolidBrush(bg))
                        using (var pen = new Pen(rim, 1f))
                        {
                            g.FillPath(br, path);
                            g.DrawPath(pen, path);
                        }

                        float pad = Math.Max(1.5f, rect.Width * 0.12f);
                        var iconRect = RectangleF.Inflate(rect, -pad, -pad);
                        DrawCrispBitmap(g, localBmp, iconRect, muted ? 0.45f : 1.0f);
                        return;
                    }
                    finally
                    {
                        g.SmoothingMode = oldSmooth;
                    }
                }
            }

            string badge = (app != null && !string.IsNullOrWhiteSpace(app.ShortBadge)) ? app.ShortBadge : "?";
            DrawMonogramSquircle(g, badge, rect, accent, muted, cornerRadius);
        }

        /// <summary>
        /// Draws a rounded colored monogram badge (fallback when app isn't installed or when user chooses Monogram style).
        /// </summary>
        public static void DrawMonogramSquircle(Graphics g, string shortBadge, RectangleF rect, Color accent, bool muted, float cornerRadius)
        {
            var oldSmooth = g.SmoothingMode;
            var oldText = g.TextRenderingHint;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            try
            {
                Color bgTop = muted ? Color.FromArgb(52, accent.R, accent.G, accent.B) : Color.FromArgb(240, accent.R, accent.G, accent.B);
                Color bgBot = muted ? Color.FromArgb(36, accent.R, accent.G, accent.B) : Darken(accent, 0.16f);
                Color fg = muted ? Color.FromArgb(190, 225, 235, 245) : IconRenderer.GetContrastTextColor(accent);

                using (var path = IconRenderer.CreateRoundedRect(rect, cornerRadius))
                using (var brush = new LinearGradientBrush(rect, bgTop, bgBot, LinearGradientMode.Vertical))
                {
                    g.FillPath(brush, path);
                    if (!muted)
                    {
                        using (var rim = new Pen(Color.FromArgb(55, 255, 255, 255), 1f))
                        {
                            g.DrawPath(rim, path);
                        }
                    }
                }

                string txt = string.IsNullOrWhiteSpace(shortBadge) ? "?" : shortBadge.Trim().ToUpperInvariant();
                if (txt.Length > 2) txt = txt.Substring(0, 2);
                if (txt == ">_")
                {
                    DrawGenericTerminalPrompt(g, RectangleF.Inflate(rect, -rect.Width * 0.22f, -rect.Height * 0.22f), fg);
                }
                else
                {
                    DrawCrispMonogram(g, txt, RectangleF.Inflate(rect, -rect.Width * 0.08f, -rect.Height * 0.08f), fg);
                }
            }
            finally
            {
                g.SmoothingMode = oldSmooth;
                g.TextRenderingHint = oldText;
            }
        }

        public static bool DrawBrandGlyphByKey(Graphics g, string keyOrBadge, RectangleF bounds, Color color)
        {
            if (string.IsNullOrWhiteSpace(keyOrBadge) || bounds.Width < 4f) return false;
            string k = keyOrBadge.Trim().ToLowerInvariant();
            if (k == "terminal" || k == ">_")
            {
                DrawGenericTerminalPrompt(g, bounds, color);
                return true;
            }
            string badge = MapKeyToShortMonogram(k);
            DrawCrispMonogram(g, badge, bounds, color);
            return true;
        }

        private static void DrawCrispBitmap(Graphics g, Bitmap bmp, RectangleF bounds, float opacity)
        {
            var oldInterp = g.InterpolationMode;
            var oldPixel = g.PixelOffsetMode;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            try
            {
                if (opacity >= 0.99f)
                {
                    g.DrawImage(bmp, bounds);
                }
                else
                {
                    using (var ia = new ImageAttributes())
                    {
                        var cm = new ColorMatrix { Matrix33 = opacity };
                        ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                        var dest = new PointF[]
                        {
                            new PointF(bounds.Left, bounds.Top),
                            new PointF(bounds.Right, bounds.Top),
                            new PointF(bounds.Left, bounds.Bottom)
                        };
                        g.DrawImage(bmp, dest, new RectangleF(0, 0, bmp.Width, bmp.Height), GraphicsUnit.Pixel, ia);
                    }
                }
            }
            finally
            {
                g.InterpolationMode = oldInterp;
                g.PixelOffsetMode = oldPixel;
            }
        }

        private static string MapKeyToShortMonogram(string k)
        {
            if (k == "claude") return "C";
            if (k == "antigravity") return "A";
            if (k == "codex") return "X";
            if (k == "cursor") return "CU";
            if (k == "windsurf") return "W";
            if (k == "vscode") return "VS";
            if (k.Length <= 2) return k.ToUpperInvariant();
            return TextHelpers.FirstGrapheme(k, "?").ToUpperInvariant();
        }

        private static void DrawCrispMonogram(Graphics g, string text, RectangleF bounds, Color color)
        {
            float basePx = Math.Min(bounds.Width, bounds.Height);
            float fontPx = text.Length > 1 ? Math.Max(7.0f, basePx * 0.56f) : Math.Max(8.0f, basePx * 0.74f);
            using (var font = new Font("Segoe UI", fontPx, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var br = new SolidBrush(color))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                var shifted = new RectangleF(bounds.X, bounds.Y + basePx * 0.03f, bounds.Width, bounds.Height);
                g.DrawString(text, font, br, shifted, sf);
            }
        }

        // Generic universal shell prompt `>_` (non-trademark symbol)
        private static void DrawGenericTerminalPrompt(Graphics g, RectangleF bounds, Color color)
        {
            float cx = bounds.X + bounds.Width / 2f;
            float cy = bounds.Y + bounds.Height / 2f;
            float r = Math.Min(bounds.Width, bounds.Height) * 0.42f;
            if (r < 2f) return;

            var oldSmooth = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            try
            {
                float stroke = Math.Max(1.4f, r * 0.28f);
                using (var pen = new Pen(color, stroke))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    g.DrawLines(pen, new PointF[]
                    {
                        new PointF(cx - r * 0.80f, cy - r * 0.55f),
                        new PointF(cx - r * 0.12f, cy),
                        new PointF(cx - r * 0.80f, cy + r * 0.55f)
                    });
                    g.DrawLine(pen, cx + r * 0.08f, cy + r * 0.55f, cx + r * 0.82f, cy + r * 0.55f);
                }
            }
            finally
            {
                g.SmoothingMode = oldSmooth;
            }
        }

        // ====================================================================
        // RUNTIME REAL WINDOWS APP ICON EXTRACTOR (Desktop EXE + MSIX Packages)
        // ====================================================================

        private static string GetDiskIconCachePath(string appId, bool lightBackground)
        {
            string safe = RegexSanitizeId(appId) + (lightBackground ? "_light" : "_dark");
            return Path.Combine(Path.Combine(ConfigManager.AppDataDirectory, "icon-cache"), safe + ".png");
        }

        private static string RegexSanitizeId(string id)
        {
            var sb = new StringBuilder();
            foreach (char ch in (id ?? "app"))
            {
                if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-') sb.Append(char.ToLowerInvariant(ch));
            }
            return sb.Length > 0 ? sb.ToString() : "app";
        }

        private static Bitmap TryGetLocalAppIconBitmap(TrackedAppProfile app, bool lightBackground)
        {
            if (app == null || string.IsNullOrEmpty(app.Id)) return null;
            int now = Environment.TickCount;
            string cacheKey = app.Id + (lightBackground ? "|L" : "|D");

            lock (CacheLock)
            {
                CachedIconEntry entry;
                if (LocalExeIconCache.TryGetValue(cacheKey, out entry))
                {
                    if (entry.Bitmap != null) return entry.Bitmap;
                    // Re-probe at most once every 30s if app was not installed/running earlier
                    if (unchecked(now - entry.LastCheckedTick) < 30000) return null;
                }

                Bitmap extracted = null;
                string exePath = FindInstalledExeForProfile(app);
                if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                {
                    // Prefer native Windows 11 MSIX theme-adaptive unplated PNG when present
                    // (e.g. crisp white Codex rosette on dark taskbar, crisp black rosette on light taskbar!)
                    extracted = TryExtractMsixThemedAsset(exePath, lightBackground) ?? ExtractHighResExeIcon(exePath);
                    if (extracted != null)
                    {
                        SaveIconToDiskCache(app.Id, lightBackground, extracted);
                    }
                }

                // Fallback to persisted disk icon cache (instant icons even before apps launch after reboot)
                if (extracted == null)
                {
                    extracted = LoadIconFromDiskCache(app.Id, lightBackground);
                }

                LocalExeIconCache[cacheKey] = new CachedIconEntry { Bitmap = extracted, LastCheckedTick = now };
                return extracted;
            }
        }

        private static Bitmap TryExtractMsixThemedAsset(string exePath, bool lightBackground)
        {
            try
            {
                // Detect MSIX WindowsApps root (e.g. C:\Program Files\WindowsApps\<Package>\app\App.exe)
                if (exePath.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) < 0) return null;
                string dir = Path.GetDirectoryName(exePath);
                string parent = !string.IsNullOrEmpty(dir) ? Path.GetDirectoryName(dir) : null;
                string[] roots = new string[] { parent, dir };

                string suffix = lightBackground ? "altform-lightunplated.png" : "altform-unplated.png";
                string[] fileNames = new string[]
                {
                    "Square44x44Logo.targetsize-64_" + suffix,
                    "Square44x44Logo.targetsize-48_" + suffix,
                    "Square44x44Logo.targetsize-96_" + suffix,
                    "Square44x44Logo.targetsize-32_" + suffix
                };

                foreach (var r in roots)
                {
                    if (string.IsNullOrEmpty(r)) continue;
                    string assetsDir = Path.Combine(r, "assets");
                    if (!Directory.Exists(assetsDir)) continue;
                    // Only prefer unplated pair if BOTH light & dark unplated variants exist (i.e. monochrome theme-adaptive app like Codex!)
                    bool hasPair = File.Exists(Path.Combine(assetsDir, "Square44x44Logo.targetsize-48_altform-lightunplated.png")) ||
                                   File.Exists(Path.Combine(assetsDir, "Square44x44Logo.targetsize-64_altform-lightunplated.png"));
                    if (!hasPair) continue;

                    foreach (var fn in fileNames)
                    {
                        string cand = Path.Combine(assetsDir, fn);
                        if (File.Exists(cand))
                        {
                            byte[] bytes = File.ReadAllBytes(cand);
                            using (var ms = new MemoryStream(bytes))
                            using (var tmp = new Bitmap(ms))
                            {
                                return new Bitmap(tmp);
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private static Bitmap ExtractHighResExeIcon(string exePath)
        {
            try
            {
                IntPtr[] icons = new IntPtr[1];
                uint[] ids = new uint[1];
                uint count = PrivateExtractIconsW(exePath, 0, 64, 64, icons, ids, 1, 0);
                if (count > 0 && icons[0] != IntPtr.Zero)
                {
                    try
                    {
                        using (var ico = Icon.FromHandle(icons[0]))
                        {
                            return new Bitmap(ico.ToBitmap());
                        }
                    }
                    finally
                    {
                        DestroyIcon(icons[0]);
                    }
                }
            }
            catch
            {
            }

            try
            {
                using (var ico = Icon.ExtractAssociatedIcon(exePath))
                {
                    if (ico != null) return new Bitmap(ico.ToBitmap());
                }
            }
            catch
            {
            }
            return null;
        }

        private static void SaveIconToDiskCache(string appId, bool lightBackground, Bitmap bmp)
        {
            try
            {
                string path = GetDiskIconCachePath(appId, lightBackground);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                bmp.Save(path, ImageFormat.Png);
            }
            catch
            {
            }
        }

        private static Bitmap LoadIconFromDiskCache(string appId, bool lightBackground)
        {
            try
            {
                string path = GetDiskIconCachePath(appId, lightBackground);
                if (!File.Exists(path)) return null;
                byte[] bytes = File.ReadAllBytes(path);
                using (var ms = new MemoryStream(bytes))
                using (var tmp = new Bitmap(ms))
                {
                    return new Bitmap(tmp);
                }
            }
            catch
            {
                return null;
            }
        }

        private static bool IsCliSubBinaryPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return true;
            string p = path.ToLowerInvariant();
            return p.Contains(@"\.local\bin\") ||
                   p.Contains(@"\agy\bin\") ||
                   p.Contains(@"\claude-code\") ||
                   p.Contains(@"\resources\codex.exe") ||
                   p.Contains(@"\npm\");
        }

        public static string FindInstalledExeForProfile(TrackedAppProfile app)
        {
            if (app == null) return null;
            string id = (app.Id ?? "").Trim().ToLowerInvariant();
            string prov = (app.QuotaProvider ?? "").Trim().ToLowerInvariant();

            // 1. Live running processes (finds Desktop & MSIX WindowsApps executables instantly!)
            string running = FindFromRunningProcesses(app, id, prov);
            if (!string.IsNullOrEmpty(running)) return running;

            // 2. Installed MSIX / WindowsApps packages (works even when Claude / Codex Desktop is closed!)
            string msix = FindFromMsixRegistry(id, prov);
            if (!string.IsNullOrEmpty(msix)) return msix;

            // 3. Standard Windows desktop installation directories
            string known = FindFromKnownInstallDirs(id, prov, app.ProcessNames);
            if (!string.IsNullOrEmpty(known)) return known;

            // 4. Generic PATH lookup (preferring GUI binaries over CLI shims)
            if (app.ProcessNames != null)
            {
                foreach (var p in app.ProcessNames)
                {
                    if (string.IsNullOrWhiteSpace(p)) continue;
                    string found = QuotaService.FindInPath(p.Trim() + ".exe");
                    if (!string.IsNullOrEmpty(found) && !IsCliSubBinaryPath(found)) return found;
                }
            }

            return null;
        }

        public static string FindMsixAppUserModelId(TrackedAppProfile app)
        {
            if (app == null) return null;
            string id = (app.Id ?? "").Trim().ToLowerInvariant();
            string prov = (app.QuotaProvider ?? "").Trim().ToLowerInvariant();

            string[] prefixes = null;
            if (id == "claude" || prov == "claude") prefixes = new string[] { "Claude_" };
            else if (id == "codex" || prov == "codex") prefixes = new string[] { "OpenAI.Codex_", "OpenAI.ChatGPT-Desktop_" };
            else if (id == "chatgpt") prefixes = new string[] { "OpenAI.ChatGPT-Desktop_" };
            if (prefixes == null) return null;

            try
            {
                using (var root = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages", false))
                {
                    if (root == null) return null;
                    string[] pkgNames = root.GetSubKeyNames();
                    foreach (var prefix in prefixes)
                    {
                        foreach (var pkgName in pkgNames)
                        {
                            if (!pkgName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                            using (var pkgKey = root.OpenSubKey(pkgName, false))
                            {
                                string folder = pkgKey != null ? (pkgKey.GetValue("PackageRootFolder") as string) : null;
                                if (string.IsNullOrWhiteSpace(folder)) continue;
                                // Derive PackageFamilyName (<Name>_<PublisherId>) from PackageFullName (<Name>_<Ver>_<Arch>_<Res>_<PubId>)
                                string[] parts = pkgName.Split('_');
                                if (parts.Length < 2) continue;
                                string pfn = parts[0] + "_" + parts[parts.Length - 1];
                                string appId = TryReadAppxApplicationId(Path.Combine(folder, "AppxManifest.xml")) ?? "App";
                                return pfn + "!" + appId;
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private static string TryReadAppxApplicationId(string manifestPath)
        {
            try
            {
                if (!File.Exists(manifestPath)) return null;
                string xml = File.ReadAllText(manifestPath, Encoding.UTF8);
                int idx = xml.IndexOf("<Application", StringComparison.OrdinalIgnoreCase);
                if (idx < 0) return null;
                int idPos = xml.IndexOf("Id=\"", idx, StringComparison.OrdinalIgnoreCase);
                if (idPos < 0 || idPos > idx + 240) return null;
                int start = idPos + 4;
                int end = xml.IndexOf('"', start);
                if (end > start) return xml.Substring(start, end - start);
            }
            catch
            {
            }
            return null;
        }

        private static string FindFromRunningProcesses(TrackedAppProfile app, string id, string prov)
        {
            IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snap == IntPtr.Zero || snap == INVALID_HANDLE_VALUE) return null;

            var wantedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (app.ProcessNames != null)
            {
                foreach (var pn in app.ProcessNames)
                {
                    if (!string.IsNullOrWhiteSpace(pn)) wantedNames.Add(CoreAudioService.NormalizeProcessName(pn));
                }
            }
            bool isCodex = (id == "codex" || prov == "codex");
            if (isCodex) wantedNames.Add("chatgpt");

            string best = null;
            try
            {
                var pe = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W)) };
                if (Process32FirstW(snap, ref pe))
                {
                    do
                    {
                        string norm = CoreAudioService.NormalizeProcessName(pe.szExeFile);
                        if (!wantedNames.Contains(norm)) continue;

                        string fullPath = QueryExePathFast(pe.th32ProcessID);
                        if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath)) continue;

                        // For Codex, only accept ChatGPT.exe if it belongs to the OpenAI.Codex package (not generic ChatGPT if separate)
                        if (isCodex && string.Equals(norm, "chatgpt", StringComparison.OrdinalIgnoreCase))
                        {
                            if (fullPath.IndexOf("Codex", StringComparison.OrdinalIgnoreCase) < 0 && best != null) continue;
                        }

                        if (!IsCliSubBinaryPath(fullPath))
                        {
                            return fullPath;
                        }
                        if (best == null) best = fullPath;
                    }
                    while (Process32NextW(snap, ref pe));
                }
            }
            catch
            {
            }
            finally
            {
                CloseHandle(snap);
            }
            return best;
        }

        private static string QueryExePathFast(uint pid)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(512);
                uint len = (uint)sb.Capacity;
                if (QueryFullProcessImageNameW(h, 0, sb, ref len))
                {
                    return sb.ToString();
                }
            }
            catch { }
            finally { CloseHandle(h); }
            return null;
        }

        private static string FindFromMsixRegistry(string id, string prov)
        {
            string[] prefixes = null;
            string[] relExes = null;

            if (id == "claude" || prov == "claude")
            {
                prefixes = new string[] { "Claude_" };
                relExes = new string[] { @"app\Claude.exe", @"Claude.exe" };
            }
            else if (id == "codex" || prov == "codex")
            {
                prefixes = new string[] { "OpenAI.Codex_", "OpenAI.ChatGPT-Desktop_" };
                relExes = new string[] { @"app\Codex.exe", @"app\ChatGPT.exe", @"Codex.exe", @"ChatGPT.exe" };
            }
            else if (id == "chatgpt")
            {
                prefixes = new string[] { "OpenAI.ChatGPT-Desktop_" };
                relExes = new string[] { @"app\ChatGPT.exe", @"ChatGPT.exe" };
            }

            if (prefixes == null) return null;

            try
            {
                using (var root = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages", false))
                {
                    if (root == null) return null;
                    string[] names = root.GetSubKeyNames();
                    foreach (var prefix in prefixes)
                    {
                        foreach (var pkgName in names)
                        {
                            if (!pkgName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                            using (var pkgKey = root.OpenSubKey(pkgName, false))
                            {
                                string folder = pkgKey != null ? (pkgKey.GetValue("PackageRootFolder") as string) : null;
                                if (string.IsNullOrWhiteSpace(folder)) continue;
                                foreach (var rel in relExes)
                                {
                                    string cand = Path.Combine(folder, rel);
                                    if (File.Exists(cand)) return cand;
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private static string FindFromKnownInstallDirs(string id, string prov, List<string> processNames)
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var cands = new List<string>();

            if (id == "antigravity" || prov == "antigravity")
            {
                cands.Add(Path.Combine(local, @"Programs\Antigravity\Antigravity.exe"));
                cands.Add(Path.Combine(local, @"Programs\Google\Antigravity\Antigravity.exe"));
                cands.Add(Path.Combine(pf, @"Antigravity\Antigravity.exe"));
            }
            else if (id == "claude" || prov == "claude")
            {
                cands.Add(Path.Combine(local, @"AnthropicClaude\claude.exe"));
                cands.Add(Path.Combine(local, @"Programs\claude\Claude.exe"));
            }
            else if (id == "codex" || prov == "codex")
            {
                cands.Add(Path.Combine(local, @"Programs\Codex\Codex.exe"));
                cands.Add(Path.Combine(local, @"Programs\OpenAI Codex\Codex.exe"));
            }
            else if (id == "cursor")
            {
                cands.Add(Path.Combine(local, @"Programs\cursor\Cursor.exe"));
            }
            else if (id == "windsurf")
            {
                cands.Add(Path.Combine(local, @"Programs\windsurf\Windsurf.exe"));
            }
            else if (id == "vscode")
            {
                cands.Add(Path.Combine(local, @"Programs\Microsoft VS Code\Code.exe"));
                cands.Add(Path.Combine(pf, @"Microsoft VS Code\Code.exe"));
            }

            if (processNames != null)
            {
                foreach (var p in processNames)
                {
                    if (string.IsNullOrWhiteSpace(p)) continue;
                    string clean = CoreAudioService.NormalizeProcessName(p);
                    if (clean.Length < 2) continue;
                    cands.Add(Path.Combine(local, @"Programs\" + clean + @"\" + clean + ".exe"));
                }
            }

            foreach (var c in cands)
            {
                try { if (!string.IsNullOrEmpty(c) && File.Exists(c)) return c; } catch { }
            }
            return null;
        }

        private static Color Darken(Color c, float amount)
        {
            int r = Math.Max(0, (int)(c.R * (1f - amount)));
            int g = Math.Max(0, (int)(c.G * (1f - amount)));
            int b = Math.Max(0, (int)(c.B * (1f - amount)));
            return Color.FromArgb(c.A, r, g, b);
        }
    }
}
