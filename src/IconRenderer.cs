using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace AgentMute
{
    public static class IconRenderer
    {
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private static readonly Color DefaultBar0 = Color.FromArgb(224, 122, 95);  // Claude Terracotta
        private static readonly Color DefaultBar1 = Color.FromArgb(91, 141, 239);  // Antigravity Cobalt
        private static readonly Color DefaultBar2 = Color.FromArgb(16, 163, 127);  // Codex Emerald
        private static readonly Color ObsidianFill = Color.FromArgb(250, 13, 16, 23);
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
        /// Draws the Fintech "Obsidian Equalizer" brand mark (deep obsidian squircle, specular hairline rim,
        /// and 3 AI-colored vertical equalizer bars with crisp muted dim/micro-dot/slash states).
        /// </summary>
        public static void DrawObsidianEqualizerBadge(
            Graphics g,
            RectangleF bounds,
            bool[] barMuted,
            Color[] barColors,
            bool allMuted,
            bool anyPlaying)
        {
            float size = Math.Min(bounds.Width, bounds.Height);
            if (size <= 2f) return;
            float ox = bounds.X + (bounds.Width - size) / 2f;
            float oy = bounds.Y + (bounds.Height - size) / 2f;
            float u = size / 64f;

            // Obsidian squircle (#0D1017) + hairline specular rim
            var sqRect = new RectangleF(ox + 2.0f * u, oy + 2.0f * u, 60.0f * u, 60.0f * u);
            using (var bgPath = CreateRoundedRect(sqRect, 15.0f * u))
            using (var bgBrush = new SolidBrush(ObsidianFill))
            {
                g.FillPath(bgBrush, bgPath);
            }

            var rimRect = new RectangleF(ox + 2.75f * u, oy + 2.75f * u, 58.5f * u, 58.5f * u);
            Color rimColor = anyPlaying && !allMuted
                ? Color.FromArgb(90, 16, 185, 129)
                : Color.FromArgb(46, 255, 255, 255);
            using (var rimPath = CreateRoundedRect(rimRect, 14.25f * u))
            using (var rimPen = new Pen(rimColor, Math.Max(1.0f, 1.5f * u)))
            {
                g.DrawPath(rimPen, rimPath);
            }

            // 3 vertical rounded equalizer bars
            float[] xs = new float[] { 14.0f, 27.5f, 41.0f };
            float[] ys = new float[] { 23.0f, 15.0f, 27.0f };
            float[] hs = new float[] { 25.0f, 33.0f, 21.0f };
            float barW = 9.0f;

            Color[] colors = new Color[]
            {
                (barColors != null && barColors.Length > 0) ? barColors[0] : DefaultBar0,
                (barColors != null && barColors.Length > 1) ? barColors[1] : DefaultBar1,
                (barColors != null && barColors.Length > 2) ? barColors[2] : DefaultBar2
            };

            for (int i = 0; i < 3; i++)
            {
                bool muted = allMuted || (barMuted != null && i < barMuted.Length && barMuted[i]);
                int alpha = muted ? 72 : 255;
                Color c = Color.FromArgb(alpha, colors[i].R, colors[i].G, colors[i].B);
                var barRect = new RectangleF(ox + xs[i] * u, oy + ys[i] * u, barW * u, hs[i] * u);

                using (var bp = CreateRoundedRect(barRect, (barW * 0.5f) * u))
                using (var bBr = new SolidBrush(c))
                {
                    g.FillPath(bBr, bp);
                }

                // Crisp micro-dot at the base of individually muted bar (only in partial-mute mode)
                if (!allMuted && muted)
                {
                    float dotR = 5.4f * u;
                    float cx = ox + (xs[i] + barW / 2f) * u;
                    float cy = oy + 48.0f * u;
                    using (var haloBr = new SolidBrush(ObsidianFill))
                    using (var dotBr = new SolidBrush(CoralMuted))
                    {
                        float haloR = dotR + 2.0f * u;
                        g.FillEllipse(haloBr, cx - haloR, cy - haloR, haloR * 2f, haloR * 2f);
                        g.FillEllipse(dotBr, cx - dotR, cy - dotR, dotR * 2f, dotR * 2f);
                    }
                }
            }

            // Razor-sharp diagonal coral slash when ALL agents are muted
            if (allMuted)
            {
                using (var haloPen = new Pen(ObsidianFill, Math.Max(2.2f, 8.8f * u)))
                using (var slashPen = new Pen(CoralMuted, Math.Max(1.6f, 5.2f * u)))
                {
                    haloPen.StartCap = LineCap.Round;
                    haloPen.EndCap = LineCap.Round;
                    slashPen.StartCap = LineCap.Round;
                    slashPen.EndCap = LineCap.Round;
                    g.DrawLine(haloPen, ox + 14.0f * u, oy + 50.0f * u, ox + 50.0f * u, oy + 14.0f * u);
                    g.DrawLine(slashPen, ox + 14.0f * u, oy + 50.0f * u, ox + 50.0f * u, oy + 14.0f * u);
                }
            }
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
