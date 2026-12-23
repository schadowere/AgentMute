using System;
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

        public static Icon CreateMainTrayIcon(int mutedCount, int totalCount, bool anyAudioPlaying)
        {
            const int size = 32;
            using (var bmp = new Bitmap(size, size))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                bool allMuted = (totalCount > 0 && mutedCount >= totalCount);
                bool someMuted = (mutedCount > 0 && !allMuted);

                // Dark high-contrast squircle so icon pops cleanly on both dark & light Windows taskbars
                Color bgCol = allMuted ? Color.FromArgb(245, 52, 18, 22) : Color.FromArgb(245, 22, 26, 36);
                Color borderCol = allMuted
                    ? Color.FromArgb(248, 113, 113)
                    : (someMuted ? Color.FromArgb(251, 191, 36) : (anyAudioPlaying ? Color.FromArgb(52, 211, 153) : Color.FromArgb(129, 140, 248)));

                using (var bgPath = CreateRoundedRect(new RectangleF(1.2f, 1.2f, 29.6f, 29.6f), 8f))
                using (var bgBrush = new SolidBrush(bgCol))
                using (var borderPen = new Pen(borderCol, 1.8f))
                {
                    g.FillPath(bgBrush, bgPath);
                    g.DrawPath(borderPen, bgPath);
                }

                // Crisp high-contrast speaker silhouette
                Color spkColor = allMuted ? Color.White : (someMuted ? Color.FromArgb(253, 224, 71) : Color.White);
                PointF[] speaker = new PointF[]
                {
                    new PointF(5.5f, 12.2f),
                    new PointF(9.6f, 12.2f),
                    new PointF(15.2f, 7.2f),
                    new PointF(15.2f, 24.8f),
                    new PointF(9.6f, 19.8f),
                    new PointF(5.5f, 19.8f)
                };
                using (var spkBrush = new SolidBrush(spkColor))
                {
                    g.FillPolygon(spkBrush, speaker);
                }

                if (allMuted)
                {
                    // Bold vibrant crimson mute X
                    using (var xPen = new Pen(Color.FromArgb(248, 113, 113), 3.0f))
                    {
                        xPen.StartCap = LineCap.Round;
                        xPen.EndCap = LineCap.Round;
                        g.DrawLine(xPen, 18.8f, 11.2f, 25.8f, 20.8f);
                        g.DrawLine(xPen, 25.8f, 11.2f, 18.8f, 20.8f);
                    }
                }
                else
                {
                    // Sound wave arcs (shortened when bottom-right badge is present so zero overlap!)
                    Color waveColor = anyAudioPlaying ? Color.FromArgb(52, 211, 153) : Color.FromArgb(186, 210, 255);
                    using (var wavePen = new Pen(waveColor, 2.2f))
                    {
                        wavePen.StartCap = LineCap.Round;
                        wavePen.EndCap = LineCap.Round;
                        if (someMuted || anyAudioPlaying)
                        {
                            // Upper arc sweep leaves bottom-right quadrant clean for badge/dot
                            g.DrawArc(wavePen, 14.5f, 10.5f, 6.5f, 10.5f, -60, 78);
                            g.DrawArc(wavePen, 15.8f, 7.0f, 10.0f, 17.0f, -62, 68);
                        }
                        else
                        {
                            g.DrawArc(wavePen, 14.8f, 10.8f, 6.2f, 10.4f, -55, 110);
                            g.DrawArc(wavePen, 16.0f, 7.2f, 9.8f, 17.6f, -55, 110);
                        }
                    }

                    // Bottom-right status indicator with dark cutout ring so it stays sharp at 16x16
                    if (someMuted)
                    {
                        var badgeRect = new RectangleF(16.2f, 16.2f, 14.6f, 14.6f);
                        using (var cutout = new SolidBrush(Color.FromArgb(255, 18, 21, 28)))
                        using (var badgeBrush = new SolidBrush(Color.FromArgb(239, 68, 68)))
                        using (var textBrush = new SolidBrush(Color.White))
                        using (var font = new Font("Segoe UI", 10.0f, FontStyle.Bold, GraphicsUnit.Pixel))
                        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        {
                            g.FillEllipse(cutout, RectangleF.Inflate(badgeRect, 1.5f, 1.5f));
                            g.FillEllipse(badgeBrush, badgeRect);
                            string label = mutedCount > 9 ? "+" : mutedCount.ToString();
                            g.DrawString(label, font, textBrush, new RectangleF(badgeRect.X, badgeRect.Y - 0.5f, badgeRect.Width, badgeRect.Height), sf);
                        }
                    }
                    else if (anyAudioPlaying)
                    {
                        var dotRect = new RectangleF(19.5f, 19.5f, 9.8f, 9.8f);
                        using (var cutout = new SolidBrush(Color.FromArgb(255, 18, 21, 28)))
                        using (var dotBrush = new SolidBrush(Color.FromArgb(52, 211, 153)))
                        {
                            g.FillEllipse(cutout, RectangleF.Inflate(dotRect, 1.8f, 1.8f));
                            g.FillEllipse(dotBrush, dotRect);
                        }
                    }
                }

                return BitmapToManagedIcon(bmp);
            }
        }

        public static Icon CreatePerAppTrayIcon(string shortBadge, string accentHex, bool isMuted, bool isPlaying)
        {
            const int size = 32;
            Color accent = ParseHexColor(accentHex, Color.FromArgb(99, 102, 241));
            string badge = FormatIconBadge(shortBadge);

            using (var bmp = new Bitmap(size, size))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                // Rounded app tile
                using (var tilePath = CreateRoundedRect(new RectangleF(1.5f, 1.5f, 29f, 29f), 8f))
                {
                    if (isMuted)
                    {
                        using (var bg = new SolidBrush(Color.FromArgb(245, 24, 27, 36)))
                        using (var border = new Pen(Color.FromArgb(220, accent.R, accent.G, accent.B), 2.0f))
                        {
                            g.FillPath(bg, tilePath);
                            g.DrawPath(border, tilePath);
                        }
                    }
                    else
                    {
                        using (var bg = new LinearGradientBrush(new RectangleF(1, 1, 30, 30), accent, Darken(accent, 0.24f), 45f))
                        {
                            g.FillPath(bg, tilePath);
                        }
                        if (isPlaying)
                        {
                            // Crisp high-contrast white inner glow ring works even on green Codex or cyan tiles
                            using (var ring = new Pen(Color.FromArgb(240, 255, 255, 255), 2.2f))
                            {
                                g.DrawPath(ring, tilePath);
                            }
                        }
                    }
                }

                // Slightly top-left shifted glyph so bottom-right badge NEVER bites into 'A' or 'X'
                float fontSize = badge.Length > 1 ? 11.5f : 15.0f;
                Color glyphColor = isMuted ? Color.FromArgb(205, 226, 232, 240) : GetContrastTextColor(accent);
                using (var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var txtBrush = new SolidBrush(glyphColor))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString(badge, font, txtBrush, new RectangleF(0.5f, 0.0f, 24.5f, 25.5f), sf);
                }

                // Bottom-right audio state badge with clean dark cutout ring
                if (isMuted)
                {
                    var badgeRect = new RectangleF(17.5f, 17.5f, 13.5f, 13.5f);
                    using (var cutout = new SolidBrush(Color.FromArgb(255, 18, 21, 28)))
                    using (var badgeBg = new SolidBrush(Color.FromArgb(239, 68, 68)))
                    using (var xPen = new Pen(Color.White, 2.0f))
                    {
                        xPen.StartCap = LineCap.Round;
                        xPen.EndCap = LineCap.Round;
                        g.FillEllipse(cutout, RectangleF.Inflate(badgeRect, 1.5f, 1.5f));
                        g.FillEllipse(badgeBg, badgeRect);
                        g.DrawLine(xPen, 21.5f, 21.5f, 27.0f, 27.0f);
                        g.DrawLine(xPen, 27.0f, 21.5f, 21.5f, 27.0f);
                    }
                }
                else
                {
                    // Distinct high-contrast active badge (white ring + vibrant green/white dot)
                    var dotRect = new RectangleF(19.5f, 19.5f, 10.5f, 10.5f);
                    Color dotColor = isPlaying ? Color.White : Color.FromArgb(52, 211, 153);
                    using (var cutout = new SolidBrush(Color.FromArgb(255, 18, 21, 28)))
                    using (var badgeBg = new SolidBrush(dotColor))
                    {
                        g.FillEllipse(cutout, RectangleF.Inflate(dotRect, 1.8f, 1.8f));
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
