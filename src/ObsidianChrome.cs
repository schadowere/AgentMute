using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AIOverseer
{
    /// <summary>
    /// Shared borderless Windows 11 Obsidian Hairline chrome helpers, razor-sharp vector Close button,
    /// and custom dark dropdown control (zero blurry ClearType text 'x', zero ugly Win32 ComboBox borders).
    /// </summary>
    public static class ObsidianChrome
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWCP_ROUND = 2;
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HTCAPTION = 0x2;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

        private static bool _fontsProbed;
        private static string _uiRegularFamily = "Segoe UI";
        private static string _uiSemiboldFamily = "Segoe UI Semibold";
        private static string _monoFamily = "Consolas";

        private static void EnsureFontsProbed()
        {
            if (_fontsProbed) return;
            _fontsProbed = true;
            try
            {
                using (var fc = new InstalledFontCollection())
                {
                    bool hasVarText = false;
                    bool hasVarSemi = false;
                    bool hasCascadia = false;
                    foreach (var fam in fc.Families)
                    {
                        if (string.Equals(fam.Name, "Segoe UI Variable Text", StringComparison.OrdinalIgnoreCase)) hasVarText = true;
                        else if (string.Equals(fam.Name, "Segoe UI Variable Text Semibold", StringComparison.OrdinalIgnoreCase)) hasVarSemi = true;
                        else if (string.Equals(fam.Name, "Cascadia Mono", StringComparison.OrdinalIgnoreCase)) hasCascadia = true;
                    }
                    if (hasVarText) _uiRegularFamily = "Segoe UI Variable Text";
                    if (hasVarSemi) _uiSemiboldFamily = "Segoe UI Variable Text Semibold";
                    if (hasCascadia) _monoFamily = "Cascadia Mono";
                }
            }
            catch { }
        }

        public static Font CreateUiFont(float ptSize, bool semibold)
        {
            EnsureFontsProbed();
            return new Font(semibold ? _uiSemiboldFamily : _uiRegularFamily, ptSize, FontStyle.Regular);
        }

        public static Font CreateMonoFont(float ptSize)
        {
            EnsureFontsProbed();
            return new Font(_monoFamily, ptSize, FontStyle.Regular);
        }

        /// <summary>
        /// Draws razor-sharp native Win32 GDI text (pixel-snapped full stem weight on 96 DPI dark surfaces —
        /// eliminates GDI+ dark-mode thinning and washed-out blur completely).
        /// </summary>
        public static void DrawCrispText(Graphics g, string text, Font font, RectangleF bounds, Color color, TextFormatFlags flags)
        {
            if (string.IsNullOrEmpty(text) || font == null) return;
            var r = new Rectangle(
                (int)Math.Round(bounds.X),
                (int)Math.Round(bounds.Y),
                Math.Max(1, (int)Math.Round(bounds.Width)),
                Math.Max(1, (int)Math.Round(bounds.Height)));
            TextRenderer.DrawText(g, text, font, r, color,
                flags | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping);
        }

        public static Size MeasureCrispText(Graphics g, string text, Font font)
        {
            if (string.IsNullOrEmpty(text) || font == null) return Size.Empty;
            return TextRenderer.MeasureText(g, text, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }

        public static bool ApplyWin11BorderlessChrome(Form form)
        {
            if (form == null || !form.IsHandleCreated) return false;
            try
            {
                int dark = 1;
                DwmSetWindowAttribute(form.Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
                int round = DWMWCP_ROUND;
                int hr1 = DwmSetWindowAttribute(form.Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
                int borderRef = 0x00292323; // BGR for #232329 (Obsidian Hairline outer bevel)
                int hr2 = DwmSetWindowAttribute(form.Handle, DWMWA_BORDER_COLOR, ref borderRef, sizeof(int));
                return (hr1 == 0 && hr2 == 0);
            }
            catch
            {
                return false;
            }
        }

        public static void AttachWindowDrag(Control dragSurface, Form targetForm)
        {
            if (dragSurface == null || targetForm == null) return;
            dragSurface.MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    try
                    {
                        ReleaseCapture();
                        SendMessage(targetForm.Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0);
                    }
                    catch { }
                }
            };
        }
    }

    /// <summary>
    /// Precision vector-drawn close button (anti-aliased round-cap strokes, zero ClearType font fringing).
    /// </summary>
    public class ObsidianCloseButton : Control
    {
        private bool _hovered;
        private bool _pressed;
        private float _scale = 1.0f;

        public float DpiScale
        {
            get { return _scale; }
            set { _scale = Math.Max(1.0f, value); Invalidate(); }
        }

        public ObsidianCloseButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            TabStop = false;
            BackColor = Color.FromArgb(9, 9, 11);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; _pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Parent != null ? Parent.BackColor : Color.FromArgb(9, 9, 11));

            float s = _scale;
            var rect = new RectangleF(1f, 1f, Width - 2f, Height - 2f);

            if (_hovered || _pressed)
            {
                Color bg = _pressed ? Color.FromArgb(56, 22, 32) : Color.FromArgb(38, 18, 24);
                Color border = _pressed ? Color.FromArgb(140, 244, 63, 94) : Color.FromArgb(88, 244, 63, 94);
                using (var p = IconRenderer.CreateRoundedRect(rect, 7f * s))
                using (var br = new SolidBrush(bg))
                using (var pen = new Pen(border, 1f))
                {
                    g.FillPath(br, p);
                    g.DrawPath(pen, p);
                }
            }

            Color stroke = _hovered ? Color.FromArgb(251, 113, 133) : Color.FromArgb(148, 148, 158);
            float cx = Width / 2f;
            float cy = Height / 2f;
            float arm = 4.3f * s;

            using (var pen = new Pen(stroke, Math.Max(1.45f, 1.55f * s)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLine(pen, cx - arm, cy - arm, cx + arm, cy + arm);
                g.DrawLine(pen, cx + arm, cy - arm, cx - arm, cy + arm);
            }
        }
    }

    /// <summary>
    /// Sleek Obsidian Hairline dropdown picker replacing native white-bordered Win32 ComboBoxes.
    /// </summary>
    public class ObsidianDropdown : Control
    {
        private readonly List<string> _items = new List<string>();
        private int _selectedIndex = -1;
        private bool _hovered;
        private float _scale = 1.0f;

        public event EventHandler SelectedIndexChanged;

        public Color BackdropColor { get; set; }

        public float DpiScale
        {
            get { return _scale; }
            set { _scale = Math.Max(1.0f, value); Invalidate(); }
        }

        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set
            {
                int next = (_items.Count == 0) ? -1 : Math.Max(0, Math.Min(_items.Count - 1, value));
                if (_selectedIndex != next)
                {
                    _selectedIndex = next;
                    Invalidate();
                    var h = SelectedIndexChanged;
                    if (h != null) h(this, EventArgs.Empty);
                }
                else
                {
                    Invalidate();
                }
            }
        }

        public List<string> Items { get { return _items; } }

        public object SelectedItem
        {
            get { return (_selectedIndex >= 0 && _selectedIndex < _items.Count) ? _items[_selectedIndex] : null; }
        }

        public string SelectedText
        {
            get { return (_selectedIndex >= 0 && _selectedIndex < _items.Count) ? _items[_selectedIndex] : ""; }
            set
            {
                if (string.IsNullOrEmpty(value)) return;
                for (int i = 0; i < _items.Count; i++)
                {
                    if (string.Equals(_items[i], value, StringComparison.OrdinalIgnoreCase))
                    {
                        SelectedIndex = i;
                        return;
                    }
                }
            }
        }

        public ObsidianDropdown()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            BackdropColor = Color.FromArgb(16, 16, 19);
            Font = ObsidianChrome.CreateUiFont(9.2f, false);
        }

        public void SetItems(IEnumerable<string> items)
        {
            _items.Clear();
            if (items != null) _items.AddRange(items);
            if (_items.Count > 0 && (_selectedIndex < 0 || _selectedIndex >= _items.Count))
            {
                _selectedIndex = 0;
            }
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!Enabled || e.Button != MouseButtons.Left || _items.Count == 0) return;

            var menu = new ContextMenuStrip();
            menu.Renderer = new DarkMenuRenderer();
            menu.ShowImageMargin = false;
            menu.Font = Font;

            for (int i = 0; i < _items.Count; i++)
            {
                int capturedIdx = i;
                string txt = _items[i];
                var item = new ToolStripMenuItem((i == _selectedIndex ? "●  " : "    ") + txt);
                item.Click += delegate { SelectedIndex = capturedIdx; };
                menu.Items.Add(item);
            }

            menu.Closed += delegate
            {
                if (!IsDisposed && IsHandleCreated)
                {
                    try { BeginInvoke((Action)delegate { menu.Dispose(); }); } catch { }
                }
            };
            menu.Show(this, new Point(0, Height + 2));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(BackdropColor);

            float s = _scale;
            var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            Color fill = !Enabled ? Color.FromArgb(14, 14, 17) : (_hovered ? Color.FromArgb(20, 20, 25) : Color.FromArgb(11, 11, 14));
            Color border = !Enabled ? Color.FromArgb(28, 28, 34) : (_hovered ? Color.FromArgb(58, 58, 68) : Color.FromArgb(38, 38, 46));

            using (var p = IconRenderer.CreateRoundedRect(rect, 7f * s))
            using (var br = new SolidBrush(fill))
            using (var pen = new Pen(border, 1f))
            {
                g.FillPath(br, p);
                g.DrawPath(pen, p);
            }

            float chevZone = 24f * s;
            var textRect = new RectangleF(10f * s, 0f, Math.Max(10f, Width - chevZone - 10f * s), Height);
            ObsidianChrome.DrawCrispText(g, SelectedText, Font, textRect,
                Enabled ? Color.FromArgb(250, 250, 250) : Color.FromArgb(116, 116, 128),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);

            float cx = Width - chevZone / 2f;
            float cy = Height / 2f;
            using (var cPen = new Pen(Enabled ? Color.FromArgb(148, 148, 158) : Color.FromArgb(72, 72, 82), 1.4f * s))
            {
                cPen.StartCap = LineCap.Round;
                cPen.EndCap = LineCap.Round;
                g.DrawLine(cPen, cx - 3.2f * s, cy - 1.4f * s, cx, cy + 1.8f * s);
                g.DrawLine(cPen, cx, cy + 1.8f * s, cx + 3.2f * s, cy - 1.4f * s);
            }
        }
    }
}
