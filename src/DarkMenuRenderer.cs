using System;
using System.Drawing;
using System.Windows.Forms;

namespace AgentMute
{
    public class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        private static readonly Color BgMenu = Color.FromArgb(24, 28, 38);
        private static readonly Color BgHover = Color.FromArgb(44, 52, 72);
        private static readonly Color BorderCol = Color.FromArgb(52, 60, 80);
        private static readonly Color TextLight = Color.FromArgb(241, 245, 249);
        private static readonly Color TextDim = Color.FromArgb(148, 163, 184);
        private static readonly Color AccentCheck = Color.FromArgb(239, 68, 68);

        public DarkMenuRenderer() : base(new DarkColorTable())
        {
            RoundedEdges = true;
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using (var br = new SolidBrush(BgMenu))
            {
                e.Graphics.FillRectangle(br, e.AffectedBounds);
            }
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using (var pen = new Pen(BorderCol, 1f))
            {
                e.Graphics.DrawRectangle(pen, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
            }
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var rect = new Rectangle(3, 1, e.Item.Width - 6, e.Item.Height - 2);
            if (e.Item.Selected && e.Item.Enabled)
            {
                using (var path = IconRenderer.CreateRoundedRect(rect, 5f))
                using (var br = new SolidBrush(BgHover))
                {
                    e.Graphics.FillPath(br, path);
                }
            }
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? TextLight : TextDim;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (var pen = new Pen(BorderCol, 1f))
            {
                e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
            }
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            bool isMuteItem = e.Item != null && string.Equals(e.Item.Tag as string, "muted", StringComparison.OrdinalIgnoreCase);
            if (isMuteItem)
            {
                var dot = new RectangleF(r.X + 4, r.Y + 4, Math.Max(8, r.Width - 8), Math.Max(8, r.Height - 8));
                using (var br = new SolidBrush(AccentCheck))
                {
                    e.Graphics.FillEllipse(br, dot);
                }
            }
            else
            {
                using (var pen = new Pen(Color.FromArgb(52, 211, 153), 2.0f))
                {
                    pen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                    pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                    float cx = r.X + r.Width / 2f;
                    float cy = r.Y + r.Height / 2f;
                    e.Graphics.DrawLine(pen, cx - 4.0f, cy + 0.5f, cx - 1.2f, cy + 3.5f);
                    e.Graphics.DrawLine(pen, cx - 1.2f, cy + 3.5f, cx + 4.5f, cy - 3.5f);
                }
            }
        }

        private class DarkColorTable : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return BgMenu; } }
            public override Color ImageMarginGradientBegin { get { return BgMenu; } }
            public override Color ImageMarginGradientMiddle { get { return BgMenu; } }
            public override Color ImageMarginGradientEnd { get { return BgMenu; } }
            public override Color MenuBorder { get { return BorderCol; } }
            public override Color MenuItemBorder { get { return Color.Transparent; } }
            public override Color MenuItemSelected { get { return BgHover; } }
            public override Color SeparatorDark { get { return BorderCol; } }
            public override Color SeparatorLight { get { return BorderCol; } }
        }
    }
}
