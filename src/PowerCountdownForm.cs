using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace AIOverseer
{
    /// <summary>Last chance to stop before the PC sleeps or shuts down. Stays on top but never takes the keyboard focus.</summary>
    public class PowerCountdownForm : Form
    {
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        private static readonly Color Bg = Color.FromArgb(16, 16, 19);
        private static readonly Color Border = Color.FromArgb(35, 35, 41);
        private static readonly Color TextPrimary = Color.FromArgb(250, 250, 250);
        private static readonly Color TextSecondary = Color.FromArgb(161, 161, 170);
        private static readonly Color Amber = Color.FromArgb(251, 191, 36);

        private readonly PowerWhenDoneAction _action;
        private readonly string _details;
        private readonly float _scale;
        private readonly Font _fontTitle;
        private readonly Font _fontBody;
        private readonly Font _fontSeconds;
        private readonly Font _fontButton;
        private readonly RectangleF _cancelRect;
        private readonly RectangleF _nowRect;
        private int _secondsLeft = (int)PowerWhenDoneEngine.CountdownSeconds;
        private int _hoveredButton; // 0 none, 1 cancel, 2 now

        public event EventHandler CancelClicked;
        public event EventHandler NowClicked;

        public PowerCountdownForm(PowerWhenDoneAction action, string details)
        {
            _action = action;
            _details = details ?? "";

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            using (var g = CreateGraphics()) _scale = Math.Max(1f, g.DpiX / 96f);

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Bg;
            Text = Title;
            ClientSize = new Size(Si(400), Si(188));

            _fontTitle = ObsidianChrome.CreateUiFont(12.5f, true);
            _fontBody = ObsidianChrome.CreateUiFont(9.4f, false);
            _fontSeconds = ObsidianChrome.CreateUiFont(26f, true);
            _fontButton = ObsidianChrome.CreateUiFont(9.4f, true);

            float gap = S(10);
            float buttonW = (ClientSize.Width - S(20) * 2 - gap) / 2f;
            _cancelRect = new RectangleF(S(20), ClientSize.Height - S(52), buttonW, S(34));
            _nowRect = new RectangleF(_cancelRect.Right + gap, _cancelRect.Y, buttonW, _cancelRect.Height);

            var area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
        }

        private string Title
        {
            get
            {
                return _action == PowerWhenDoneAction.Shutdown
                    ? L.T("Shutting down soon", "PC fährt gleich herunter")
                    : L.T("Going to sleep soon", "PC geht gleich schlafen");
            }
        }

        public void SetSecondsLeft(int seconds)
        {
            if (_secondsLeft == seconds) return;
            _secondsLeft = seconds;
            Invalidate();
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                // Not the TopMost property: with it WinForms ignores ShowWithoutActivation and takes the focus
                cp.ExStyle |= WS_EX_TOPMOST | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ObsidianChrome.ApplyWin11BorderlessChrome(this);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            SetHovered(HitTest(e.Location));
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            SetHovered(0);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            int hit = HitTest(e.Location);
            var handler = hit == 1 ? CancelClicked : (hit == 2 ? NowClicked : null);
            if (handler != null) handler(this, EventArgs.Empty);
        }

        private int HitTest(Point p)
        {
            if (_cancelRect.Contains(p)) return 1;
            return _nowRect.Contains(p) ? 2 : 0;
        }

        private void SetHovered(int button)
        {
            if (_hoveredButton == button) return;
            _hoveredButton = button;
            Cursor = button == 0 ? Cursors.Default : Cursors.Hand;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Bg);
            using (var pen = new Pen(Border, 1f)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);

            float left = S(20);
            float secondsW = S(84);
            float textW = ClientSize.Width - left * 2 - secondsW;
            var leftText = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis;

            ObsidianChrome.DrawCrispText(g, Title, _fontTitle, new RectangleF(left, S(20), textW, S(24)), TextPrimary, leftText | TextFormatFlags.SingleLine);
            ObsidianChrome.DrawCrispText(g, L.T("All agents are done.", "Alle Agenten sind fertig."), _fontBody,
                new RectangleF(left, S(50), textW, S(18)), TextSecondary, leftText | TextFormatFlags.SingleLine);
            ObsidianChrome.DrawCrispText(g, _details, _fontBody,
                new RectangleF(left, S(70), textW, S(38)), TextSecondary, leftText | TextFormatFlags.WordBreak);

            ObsidianChrome.DrawCrispText(g, _secondsLeft.ToString(), _fontSeconds,
                new RectangleF(ClientSize.Width - left - secondsW, S(18), secondsW, S(48)), Amber,
                TextFormatFlags.Right | TextFormatFlags.Top | TextFormatFlags.SingleLine);

            float barW = ClientSize.Width - left * 2;
            float part = Math.Max(0f, Math.Min(1f, _secondsLeft / (float)PowerWhenDoneEngine.CountdownSeconds));
            using (var track = new SolidBrush(Border)) g.FillRectangle(track, left, S(118), barW, S(2));
            using (var fill = new SolidBrush(Amber)) g.FillRectangle(fill, left, S(118), barW * part, S(2));

            DrawButton(g, _cancelRect, L.Cancel, TextPrimary, Color.FromArgb(9, 9, 11), _hoveredButton == 1);
            DrawButton(g, _nowRect,
                _action == PowerWhenDoneAction.Shutdown ? L.T("Shut down now", "Jetzt herunterfahren") : L.T("Sleep now", "Jetzt schlafen"),
                Color.FromArgb(24, 24, 29), TextSecondary, _hoveredButton == 2);
        }

        private void DrawButton(Graphics g, RectangleF r, string text, Color back, Color fore, bool hovered)
        {
            bool light = IconRenderer.GetRelativeLuminance(back) > 0.6;
            Color fill = !hovered ? back : (light ? Color.FromArgb(226, 232, 240) : IconRenderer.Lighten(back, 0.08f));
            using (var path = IconRenderer.CreateRoundedRect(r, S(7)))
            using (var brush = new SolidBrush(fill))
            {
                g.FillPath(brush, path);
                if (!light) using (var pen = new Pen(Color.FromArgb(38, 38, 46), 1f)) g.DrawPath(pen, path);
            }
            ObsidianChrome.DrawCrispText(g, text, _fontButton, r, fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }

        private float S(float v) { return v * _scale; }
        private int Si(float v) { return (int)Math.Round(v * _scale); }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _fontTitle.Dispose();
                _fontBody.Dispose();
                _fontSeconds.Dispose();
                _fontButton.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
