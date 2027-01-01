using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace AIOverseer
{
    public static class IconRenderer
    {
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private static readonly Color DefaultBar0 = Color.FromArgb(242, 116, 75);  // Claude Fresh Coral-Terracotta (#F2744B)
        private static readonly Color DefaultBar1 = Color.FromArgb(77, 143, 255);  // Antigravity Fresh Sapphire (#4D8FFF)
        private static readonly Color DefaultBar2 = Color.FromArgb(16, 210, 152);  // Codex Fresh Mint-Emerald (#10D298)
        private static readonly Color ObsidianFill = Color.FromArgb(250, 12, 12, 15);
        private static readonly Color CoralMuted = Color.FromArgb(244, 63, 94);

        public static Color ParseHexColor(string hex, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(hex)) return fallback;
            try
            {
                string trimmed = hex.Trim();
                if (!trimmed.StartsWith("#")) return fallback;
                if (trimmed.Length != 7 && trimmed.Length != 4) return fallback;
                return ColorTranslator.FromHtml(trimmed);
            }
            catch
            {
                return fallback;
            }
        }

        public static double GetRelativeLuminance(Color c)
        {
            double r = c.R / 255.0;
            double g = c.G / 255.0;
            double b = c.B / 255.0;
            return 0.2126 * r + 0.7152 * g + 0.0722 * b;
        }

        public static Color GetContrastTextColor(Color bg)
        {
            return GetRelativeLuminance(bg) > 0.62 ? Color.FromArgb(15, 23, 42) : Color.White;
        }

        /// <summary>
        /// Draws the AIOverseer "Watchtower Arc" brand mark in Pure Platinum on deep Carbon Obsidian:
        /// arched horizon dome + inner titanium telemetry arc + focal beacon core + minimal horizon baseline.
        /// Subtle coral dot on partial mute; crisp diagonal coral slash on All Muted.
        /// </summary>
        public static void DrawWatchtowerArcBadge(
            Graphics g,
            RectangleF bounds,
            bool anyPartialMuted,
            bool allMuted,
            bool anyPlaying)
        {
            float size = Math.Min(bounds.Width, bounds.Height);
            if (size <= 2f) return;
            float ox = bounds.X + (bounds.Width - size) / 2f;
            float oy = bounds.Y + (bounds.Height - size) / 2f;
            float u = size / 64f;

            // Deep Carbon Obsidian squircle (#141418 -> #09090B)
            var sqRect = new RectangleF(ox + 2.0f * u, oy + 2.0f * u, 60.0f * u, 60.0f * u);
            using (var bgPath = CreateRoundedRect(sqRect, 15.0f * u))
            using (var bgBrush = new LinearGradientBrush(sqRect, Color.FromArgb(255, 20, 20, 24), Color.FromArgb(255, 9, 9, 11), 45f))
            {
                g.FillPath(bgBrush, bgPath);
            }

            // Specular hairline rim
            var rimRect = new RectangleF(ox + 2.75f * u, oy + 2.75f * u, 58.5f * u, 58.5f * u);
            Color rimColor = allMuted
                ? Color.FromArgb(115, 244, 63, 94)
                : (anyPlaying ? Color.FromArgb(88, 34, 197, 94) : Color.FromArgb(44, 255, 255, 255));
            using (var rimPath = CreateRoundedRect(rimRect, 14.25f * u))
            using (var rimPen = new Pen(rimColor, Math.Max(1.0f, 1.5f * u)))
            {
                g.DrawPath(rimPen, rimPath);
            }

            int mainAlpha = allMuted ? 90 : 255;
            int secAlpha = allMuted ? 68 : 225;
            int baseAlpha = allMuted ? 55 : 165;

            Color platinum = Color.FromArgb(mainAlpha, 250, 250, 250);
            Color titanium = Color.FromArgb(secAlpha, 142, 142, 152);
            Color baseLine = Color.FromArgb(baseAlpha, 142, 142, 152);

            // Outer Watchtower dome arc (180 deg top semicircle centered at 32, 34.5, r=19.5)
            float rOuter = 19.5f * u;
            float cx = ox + 32.0f * u;
            float cy = oy + 34.5f * u;
            using (var outerPen = new Pen(platinum, Math.Max(1.4f, 3.5f * u)))
            {
                outerPen.StartCap = LineCap.Round;
                outerPen.EndCap = LineCap.Round;
                g.DrawArc(outerPen, cx - rOuter, cy - rOuter, rOuter * 2f, rOuter * 2f, 180f, 180f);
            }

            // Inner secondary telemetry arc (centered at 32, 35.0, r=12.5)
            float rInner = 12.5f * u;
            float cyIn = oy + 35.0f * u;
            using (var innerPen = new Pen(titanium, Math.Max(1.1f, 2.3f * u)))
            {
                innerPen.StartCap = LineCap.Round;
                innerPen.EndCap = LineCap.Round;
                g.DrawArc(innerPen, cx - rInner, cyIn - rInner, rInner * 2f, rInner * 2f, 180f, 180f);
            }

            // Floating Pure Platinum focal beacon core
            float coreR = 4.6f * u;
            using (var coreBr = new SolidBrush(platinum))
            {
                g.FillEllipse(coreBr, cx - coreR, cyIn - coreR, coreR * 2f, coreR * 2f);
            }

            // Minimal horizon baseline
            using (var basePen = new Pen(baseLine, Math.Max(1.1f, 2.4f * u)))
            {
                basePen.StartCap = LineCap.Round;
                basePen.EndCap = LineCap.Round;
                g.DrawLine(basePen, ox + 16.0f * u, oy + 45.5f * u, ox + 48.0f * u, oy + 45.5f * u);
            }

            // Subtle top-right coral indicator dot on partial mute
            if (!allMuted && anyPartialMuted)
            {
                float dotR = 4.8f * u;
                float dx = ox + 49.0f * u;
                float dy = oy + 15.0f * u;
                using (var haloBr = new SolidBrush(Color.FromArgb(255, 10, 10, 13)))
                using (var dotBr = new SolidBrush(CoralMuted))
                {
                    float haloR = dotR + 2.4f * u;
                    g.FillEllipse(haloBr, dx - haloR, dy - haloR, haloR * 2f, haloR * 2f);
                    g.FillEllipse(dotBr, dx - dotR, dy - dotR, dotR * 2f, dotR * 2f);
                }
            }

            // Razor-sharp diagonal coral slash when ALL agents are muted
            if (allMuted)
            {
                using (var haloPen = new Pen(Color.FromArgb(255, 10, 10, 13), Math.Max(2.2f, 8.6f * u)))
                using (var slashPen = new Pen(CoralMuted, Math.Max(1.6f, 4.6f * u)))
                {
                    haloPen.StartCap = LineCap.Round;
                    haloPen.EndCap = LineCap.Round;
                    slashPen.StartCap = LineCap.Round;
                    slashPen.EndCap = LineCap.Round;
                    g.DrawLine(haloPen, ox + 15.0f * u, oy + 49.0f * u, ox + 49.0f * u, oy + 15.0f * u);
                    g.DrawLine(slashPen, ox + 15.0f * u, oy + 49.0f * u, ox + 49.0f * u, oy + 15.0f * u);
                }
            }
        }

        /// <summary>
        /// Backwards-compatible wrapper that renders the AIOverseer Pure Platinum Watchtower Arc mark.
        /// </summary>
        public static void DrawObsidianEqualizerBadge(
            Graphics g,
            RectangleF bounds,
            bool[] barMuted,
            Color[] barColors,
            bool allMuted,
            bool anyPlaying)
        {
            bool anyPartial = false;
            if (barMuted != null)
            {
                for (int i = 0; i < barMuted.Length; i++)
                {
                    if (barMuted[i]) { anyPartial = true; break; }
                }
            }
            DrawWatchtowerArcBadge(g, bounds, anyPartial, allMuted, anyPlaying);
        }

        public static Icon CreateMainTrayIcon(int mutedCount, int totalCount, bool anyAudioPlaying)
        {
            bool allMuted = (totalCount > 0 && mutedCount >= totalCount);
            bool[] barMuted = new bool[3];
            for (int i = 0; i < 3; i++)
            {
                barMuted[i] = allMuted || (i < mutedCount);
            }
            return CreateMainTrayIcon(mutedCount, totalCount, anyAudioPlaying, barMuted, null);
        }

        public static Icon CreateMainTrayIcon(int mutedCount, int totalCount, bool anyAudioPlaying, bool[] barMuted, Color[] barColors)
        {
            const int size = 32;
            using (var bmp = new Bitmap(size, size))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                bool allMuted = (totalCount > 0 && mutedCount >= totalCount);
                DrawObsidianEqualizerBadge(g, new RectangleF(0, 0, size, size), barMuted, barColors, allMuted, anyAudioPlaying);
                return BitmapToManagedIcon(bmp);
            }
        }

        public static Icon CreatePerAppTrayIcon(string shortBadge, string accentHex, bool isMuted, bool isPlaying)
        {
            const int size = 32;
            Color accent = ParseHexColor(accentHex, DefaultBar1);
            string badge = FormatIconBadge(shortBadge);

            using (var bmp = new Bitmap(size, size))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                // Clean Obsidian Fintech tile with crisp accent bar & glyph
                using (var tilePath = CreateRoundedRect(new RectangleF(1.2f, 1.2f, 29.6f, 29.6f), 7.8f))
                using (var bg = new SolidBrush(ObsidianFill))
                using (var border = new Pen(isMuted ? Color.FromArgb(140, 244, 63, 94) : (isPlaying ? Color.FromArgb(220, 16, 185, 129) : Color.FromArgb(65, 255, 255, 255)), 1.5f))
                {
                    g.FillPath(bg, tilePath);
                    g.DrawPath(border, tilePath);
                }

                // Subtle bottom brand accent bar inside tile
                using (var accPath = CreateRoundedRect(new RectangleF(6.5f, 25.0f, 19.0f, 2.8f), 1.4f))
                using (var accBr = new SolidBrush(isMuted ? Color.FromArgb(90, accent.R, accent.G, accent.B) : accent))
                {
                    g.FillPath(accBr, accPath);
                }

                float fontSize = badge.Length > 1 ? 11.5f : 14.5f;
                Color glyphColor = isMuted ? Color.FromArgb(150, 148, 163, 184) : Color.FromArgb(248, 250, 252);
                using (var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var txtBrush = new SolidBrush(glyphColor))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString(badge, font, txtBrush, new RectangleF(1.0f, 1.0f, 26.0f, 23.0f), sf);
                }

                // Crisp top-right micro status dot (zero overlap with glyph)
                if (isMuted)
                {
                    var dotRect = new RectangleF(20.5f, 3.0f, 8.5f, 8.5f);
                    using (var cutout = new SolidBrush(ObsidianFill))
                    using (var badgeBg = new SolidBrush(CoralMuted))
                    {
                        g.FillEllipse(cutout, RectangleF.Inflate(dotRect, 1.5f, 1.5f));
                        g.FillEllipse(badgeBg, dotRect);
                    }
                }
                else if (isPlaying)
                {
                    var dotRect = new RectangleF(21.0f, 3.5f, 7.5f, 7.5f);
                    using (var cutout = new SolidBrush(ObsidianFill))
                    using (var badgeBg = new SolidBrush(Color.FromArgb(16, 185, 129)))
                    {
                        g.FillEllipse(cutout, RectangleF.Inflate(dotRect, 1.5f, 1.5f));
                        g.FillEllipse(badgeBg, dotRect);
                    }
                }

                return BitmapToManagedIcon(bmp);
            }
        }

        private static string FormatIconBadge(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "?";
            string trimmed = raw.Trim().ToUpperInvariant();
            string first = TextHelpers.FirstGrapheme(trimmed, "?");
            if (trimmed.Length == 2 && !char.IsSurrogate(trimmed[0]) && !char.IsSurrogate(trimmed[1]))
            {
                return trimmed;
            }
            return first;
        }

        public static GraphicsPath CreateRoundedRect(RectangleF bounds, float radius)
        {
            var path = new GraphicsPath();
            float maxRad = Math.Min(bounds.Width, bounds.Height) / 2f;
            float r = Math.Max(0f, Math.Min(radius, maxRad));
            float d = r * 2f;
            if (r <= 0.1f)
            {
                path.AddRectangle(bounds);
                return path;
            }
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static Color Darken(Color c, float amount)
        {
            float f = Math.Max(0f, 1f - amount);
            return Color.FromArgb(c.A, (int)(c.R * f), (int)(c.G * f), (int)(c.B * f));
        }

        public static Color Lighten(Color c, float amount)
        {
            int r = Math.Min(255, c.R + (int)((255 - c.R) * amount));
            int g = Math.Min(255, c.G + (int)((255 - c.G) * amount));
            int b = Math.Min(255, c.B + (int)((255 - c.B) * amount));
            return Color.FromArgb(c.A, r, g, b);
        }

        /// <summary>
        /// Lifts luminance for crisp dark-UI text legibility while preserving clean jewel saturation
        /// (avoids the chalky/washed-out look of naive white-blending).
        /// </summary>
        public static Color VividTint(Color c, float lift)
        {
            float r = c.R / 255f;
            float g = c.G / 255f;
            float b = c.B / 255f;
            float max = Math.Max(r, Math.Max(g, b));
            float min = Math.Min(r, Math.Min(g, b));
            float delta = max - min;

            // Boost chroma gently before lifting so tinted labels stay fresh and luminous
            float avg = (r + g + b) / 3f;
            float satBoost = delta > 0.05f ? 1.18f : 1.0f;
            r = Math.Max(0f, Math.Min(1f, avg + (r - avg) * satBoost));
            g = Math.Max(0f, Math.Min(1f, avg + (g - avg) * satBoost));
            b = Math.Max(0f, Math.Min(1f, avg + (b - avg) * satBoost));

            float t = Math.Max(0f, Math.Min(0.5f, lift));
            int rr = Math.Min(255, (int)Math.Round((r + (1f - r) * t) * 255f));
            int gg = Math.Min(255, (int)Math.Round((g + (1f - g) * t) * 255f));
            int bb = Math.Min(255, (int)Math.Round((b + (1f - b) * t) * 255f));
            return Color.FromArgb(c.A, rr, gg, bb);
        }

        private static Icon BitmapToManagedIcon(Bitmap bmp)
        {
            IntPtr hIcon = bmp.GetHicon();
            try
            {
                using (var temp = Icon.FromHandle(hIcon))
                {
                    return (Icon)temp.Clone();
                }
            }
            finally
            {
                DestroyIcon(hIcon);
            }
        }
    }
}
