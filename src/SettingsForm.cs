using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AIOverseer
{
    public class ModernToggleSwitch : Control
    {
        private bool _checked;
        private bool _hovered;
        private float _scale = 1.0f;
        private Color _onColor = Color.FromArgb(91, 150, 255);
        private Color _onKnobColor = Color.FromArgb(250, 250, 250);
        private Color _offTrackColor = Color.FromArgb(34, 34, 40);
        private Color _offBorderColor = Color.FromArgb(52, 52, 62);
        private Color _disabledTextColor = Color.FromArgb(88, 88, 98);
        private bool _switchOnRight;

        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked != value)
                {
                    _checked = value;
                    Invalidate();
                    var handler = CheckedChanged;
                    if (handler != null) handler(this, EventArgs.Empty);
                }
            }
        }

        public Color OnColor
        {
            get { return _onColor; }
            set { _onColor = value; Invalidate(); }
        }

        public Color OnKnobColor
        {
            get { return _onKnobColor; }
            set { _onKnobColor = value; Invalidate(); }
        }

        public bool SwitchOnRight
        {
            get { return _switchOnRight; }
            set { _switchOnRight = value; Invalidate(); }
        }

        public float DpiScale
        {
            get { return _scale; }
            set { _scale = Math.Max(1.0f, value); Invalidate(); }
        }

        public ModernToggleSwitch()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            BackColor = Color.Transparent;
            ForeColor = Color.FromArgb(248, 250, 252);
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (!Enabled) return;
            Focus();
            Checked = !Checked;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!Enabled) return;
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                Checked = !Checked;
                e.Handled = true;
            }
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            float s = _scale;
            float trackW = 32f * s;
            float trackH = 17.5f * s;
            float trackX = _switchOnRight ? (Width - trackW - 2f * s) : (1f * s);
            float trackY = (Height - trackH) / 2f;
            var trackRect = new RectangleF(trackX, trackY, trackW, trackH);

            Color trackFill;
            Color trackBorder;
            Color knobColor;

            if (!Enabled)
            {
                trackFill = _checked ? Color.FromArgb(54, 54, 62) : Color.FromArgb(24, 24, 29);
                trackBorder = Color.FromArgb(40, 40, 48);
                knobColor = Color.FromArgb(96, 96, 106);
            }
            else if (_checked)
            {
                trackFill = _hovered ? IconRenderer.Lighten(_onColor, 0.10f) : _onColor;
                trackBorder = trackFill;
                knobColor = _onKnobColor;
            }
            else
            {
                trackFill = _hovered ? Color.FromArgb(44, 44, 52) : _offTrackColor;
                trackBorder = _hovered ? Color.FromArgb(68, 68, 78) : _offBorderColor;
                knobColor = _hovered ? Color.FromArgb(212, 212, 220) : Color.FromArgb(148, 148, 158);
            }

            using (var trackPath = IconRenderer.CreateRoundedRect(trackRect, trackH / 2f))
            using (var fillBr = new SolidBrush(trackFill))
            using (var borderPen = new Pen(trackBorder, Math.Max(1f, 1f * s)))
            {
                g.FillPath(fillBr, trackPath);
                g.DrawPath(borderPen, trackPath);
            }

            if (Focused && Enabled)
            {
                using (var focusPath = IconRenderer.CreateRoundedRect(RectangleF.Inflate(trackRect, 1.5f * s, 1.5f * s), (trackH + 3f * s) / 2f))
                using (var focusPen = new Pen(Color.FromArgb(110, 248, 250, 252), 1.1f * s))
                {
                    g.DrawPath(focusPen, focusPath);
                }
            }

            float knobPad = 2.8f * s;
            float knobDia = trackH - knobPad * 2f;
            float knobX = _checked ? (trackRect.Right - knobPad - knobDia) : (trackRect.X + knobPad);
            float knobY = trackRect.Y + knobPad;
            using (var knobBr = new SolidBrush(knobColor))
            {
                g.FillEllipse(knobBr, knobX, knobY, knobDia, knobDia);
            }

            if (!string.IsNullOrEmpty(Text))
            {
                float textX = _switchOnRight ? 0f : (trackRect.Right + 10f * s);
                float textW = _switchOnRight ? Math.Max(10f, trackRect.X - 10f * s) : Math.Max(10f, Width - textX);
                var textRect = new RectangleF(textX, 0f, textW, Height);
                ObsidianChrome.DrawCrispText(g, Text, Font, textRect, Enabled ? ForeColor : _disabledTextColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            }
        }
    }

    /// <summary>
    /// Sleek custom-drawn Fintech segmented pill control (replaces clunky WinForms dropdowns for Language & Refresh).
    /// </summary>
    internal class FintechSegmentedControl : Control
    {
        private string[] _items = new string[0];
        private int _selectedIndex;
        private int _hoverIndex = -1;
        private float _scale = 1.0f;

        public event EventHandler SelectedIndexChanged;

        public string[] Items
        {
            get { return _items; }
            set { _items = value ?? new string[0]; Invalidate(); }
        }

        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set
            {
                int clamped = _items.Length > 0 ? Math.Max(0, Math.Min(_items.Length - 1, value)) : 0;
                if (_selectedIndex != clamped)
                {
                    _selectedIndex = clamped;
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

        public float DpiScale
        {
            get { return _scale; }
            set { _scale = Math.Max(1.0f, value); Invalidate(); }
        }

        public FintechSegmentedControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            Cursor = Cursors.Hand;
            BackColor = Color.Transparent;
        }

        private int HitIndex(int x)
        {
            if (_items == null || _items.Length == 0) return -1;
            float pad = 2.5f * _scale;
            float innerW = Math.Max(1f, Width - pad * 2f);
            int idx = (int)((x - pad) / (innerW / _items.Length));
            return Math.Max(0, Math.Min(_items.Length - 1, idx));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = HitIndex(e.X);
            if (idx != _hoverIndex) { _hoverIndex = idx; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverIndex != -1) { _hoverIndex = -1; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && _items.Length > 0)
            {
                SelectedIndex = HitIndex(e.X);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            float s = _scale;
            var outer = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            using (var op = IconRenderer.CreateRoundedRect(outer, 7.5f * s))
            using (var obg = new SolidBrush(Color.FromArgb(9, 9, 11)))
            using (var open = new Pen(Color.FromArgb(34, 34, 40), 1f))
            {
                g.FillPath(obg, op);
                g.DrawPath(open, op);
            }

            if (_items == null || _items.Length == 0) return;

            float pad = 2.5f * s;
            float segW = (Width - pad * 2f) / _items.Length;
            float segH = Height - pad * 2f;

            for (int i = 0; i < _items.Length; i++)
            {
                var r = new RectangleF(pad + i * segW, pad, segW, segH);
                bool sel = (i == _selectedIndex);
                bool hov = (i == _hoverIndex && !sel);

                if (sel || hov)
                {
                    using (var sp = IconRenderer.CreateRoundedRect(r, 5.5f * s))
                    using (var sbr = new SolidBrush(sel ? Color.FromArgb(34, 34, 41) : Color.FromArgb(22, 22, 27)))
                    {
                        g.FillPath(sbr, sp);
                    }
                }

                Color fg = sel ? Color.FromArgb(250, 250, 250) : (hov ? Color.FromArgb(218, 218, 226) : Color.FromArgb(164, 164, 174));
                ObsidianChrome.DrawCrispText(g, _items[i], Font, r, fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
        }
    }

    public class SettingsForm : Form
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hWnd, string pszSubAppName, string pszSubIdList);

        // Obsidian Hairline Palette (Pure Neutral Carbon — unified sheet, zero box-soup)
        private static readonly Color BgWindow = Color.FromArgb(9, 9, 11);
        private static readonly Color BgSidebar = Color.FromArgb(11, 11, 14);
        private static readonly Color BgDark = Color.FromArgb(16, 16, 19);
        private static readonly Color BgPanel = Color.FromArgb(16, 16, 19);
        private static readonly Color BgInput = Color.FromArgb(11, 11, 14);
        private static readonly Color BgHover = Color.FromArgb(26, 26, 32);
        private static readonly Color BorderSubtle = Color.FromArgb(35, 35, 41);
        private static readonly Color DividerHairline = Color.FromArgb(29, 29, 34);
        private static readonly Color TextLight = Color.FromArgb(250, 250, 250);
        private static readonly Color TextSub = Color.FromArgb(164, 164, 174);
        private static readonly Color TextDim = Color.FromArgb(116, 116, 128);
        private static readonly Color Accent = Color.FromArgb(77, 143, 255);
        private static readonly Color AccentSel = Color.FromArgb(26, 26, 32);
        private static readonly Color GreenOk = Color.FromArgb(16, 210, 152);
        private static readonly Color DangerRed = Color.FromArgb(215, 52, 74);
        private static readonly Color DisabledBg = Color.FromArgb(24, 24, 29);

        private static readonly string[] IconStyleValues = new string[] { "appicon", "monogram", "terminal" };
        private static readonly string[] LanguageValues = new string[] { "auto", "en", "de" };
        private static readonly int[] RefreshMinuteValues = new int[] { 3, 5, 10, 15, 30 };
        private static readonly string[] HotkeyValues = new string[] { "Ctrl+Alt+M", "Ctrl+Shift+M", "Alt+Shift+M", "Ctrl+Alt+F9", "" };

        private AppConfig _workingConfig;
        private readonly CoreAudioService _audio;
        private readonly CallFocusService _callFocus;
        private readonly AgentActivityService _activity;
        private readonly UpdateService _updateService;
        private readonly Action _openOnboardingCallback;
        private readonly ToolTip _toolTip;
        private float _scale = 1.0f;

        private readonly List<Panel> _navButtons = new List<Panel>();
        private readonly List<Panel> _tabPages = new List<Panel>();
        private int _activeTabIndex;
        private int _hoveredNavIndex = -1;

        // General & Calls/Audio controls
        private ModernToggleSwitch _chkStartup;
        private ModernToggleSwitch _chkTaskbarStrip;
        private ModernToggleSwitch _chkCallAutoMute;
        private ModernToggleSwitch _chkCallAnyMic;
        private ModernToggleSwitch _chkAgentStatus;
        private ModernToggleSwitch _chkDoneChime;
        private ModernToggleSwitch _chkStickyMute;
        private ModernToggleSwitch _chkLiveQuota;
        private ModernToggleSwitch _chkAllowCustomCmd;
        private ModernToggleSwitch _chkOtherApps;
        private FintechSegmentedControl _segLanguage;
        private FintechSegmentedControl _segRefreshMins;
        private ObsidianDropdown _cmbHotkey;
        private Button _btnCheckUpdate;
        private Label _lblUpdateStatus;
        private Button _btnResetStripPos;

        // Apps tab controls
        private ListBox _lstApps;
        private TextBox _txtName;
        private TextBox _txtBadge;
        private TextBox _txtColor;
        private Panel _pnlColorSwatch;
        private ObsidianDropdown _cmbIconStyle;
        private TextBox _txtProcesses;
        private TextBox _txtPaths;
        private TextBox _txtDashboard;
        private ObsidianDropdown _cmbProvider;
        private TextBox _txtCustomCmd;
        private ModernToggleSwitch _chkOwnTray;
        private ModernToggleSwitch _chkAppSticky;
        private Button _btnAddPreset;
        private Button _btnRemoveApp;
        private Button _btnMoveUp;
        private Button _btnMoveDown;
        private Label _lblValidation;
        private bool _loadingSelection;
        private int _selectedAppIndex = -1;

        // Diagnostics tab controls
        private TextBox _txtDiag;

        public AppConfig EditedConfig { get { return _workingConfig; } }

        public SettingsForm(AppConfig config, CoreAudioService audio)
            : this(config, audio, null, null, null, null)
        {
        }

        public SettingsForm(AppConfig config, CoreAudioService audio, CallFocusService callFocus, AgentActivityService activity)
            : this(config, audio, callFocus, activity, null, null)
        {
        }

        public SettingsForm(AppConfig config, CoreAudioService audio, CallFocusService callFocus, AgentActivityService activity, UpdateService updateService, Action openOnboardingCallback)
        {
            _workingConfig = config != null ? config.DeepClone() : new AppConfig();
            ConfigManager.NormalizeConfig(_workingConfig);
            _audio = audio;
            _callFocus = callFocus;
            _activity = activity;
            _updateService = updateService ?? new UpdateService();
            _openOnboardingCallback = openOnboardingCallback;

            _toolTip = new ToolTip { InitialDelay = 250, AutoPopDelay = 9000 };

            AutoScaleMode = AutoScaleMode.None;
            using (var g = CreateGraphics())
            {
                _scale = Math.Max(1.0f, g.DpiX / 96f);
            }

            Text = L.T("AIOverseer — Settings", "AIOverseer — Einstellungen");
            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            int targetW = Math.Min(Si(748), Math.Max(Si(600), wa.Width - Si(24)));
            int targetH = Math.Min(Si(616), Math.Max(Si(480), wa.Height - Si(44)));
            ClientSize = new Size(targetW, targetH);
            MinimumSize = new Size(targetW, targetH);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = BgWindow;
            ForeColor = TextLight;
            Font = ObsidianChrome.CreateUiFont(9.2f, false);
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = false;
            MinimizeBox = false;
            KeyPreview = true;
            try { Icon = IconRenderer.CreateMainTrayIcon(0, 3, false); } catch { }

            BuildUi();
            LoadValues();
            SwitchTab(0);
        }

        private int Si(float px) { return (int)Math.Round(px * _scale); }

        protected override CreateParams CreateParams
        {
            get
            {
                const int CS_DROPSHADOW = 0x00020000;
                var cp = base.CreateParams;
                cp.ClassStyle |= CS_DROPSHADOW;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ObsidianChrome.ApplyWin11BorderlessChrome(this);
            ApplyDarkSubControlThemes();
        }

        private void ApplyDarkSubControlThemes()
        {
            TrySetDarkTheme(_lstApps, "DarkMode_Explorer");
            TrySetDarkTheme(_txtDiag, "DarkMode_Explorer");
        }

        private static void TrySetDarkTheme(Control ctrl, string themeName)
        {
            if (ctrl == null) return;
            try
            {
                if (ctrl.IsHandleCreated) SetWindowTheme(ctrl.Handle, themeName, null);
                else ctrl.HandleCreated += delegate { try { SetWindowTheme(ctrl.Handle, themeName, null); } catch { } };
            }
            catch { }
        }

        public void SelectTabForPreview(int index)
        {
            SwitchTab(index);
        }

        private void BuildUi()
        {
            // Custom Borderless Draggable Obsidian Hairline Header (ZERO gray Windows titlebar!)
            var titleBar = new DoubleBufferedPanel
            {
                Dock = DockStyle.Top,
                Size = new Size(ClientSize.Width, Si(50)),
                BackColor = BgWindow
            };
            titleBar.Paint += delegate(object s, PaintEventArgs pe)
            {
                var g = pe.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (var topSheen = new Pen(Color.FromArgb(16, 255, 255, 255), 1f))
                using (var bDiv = new Pen(DividerHairline, 1f))
                {
                    g.DrawLine(topSheen, 0, 0, titleBar.Width, 0);
                    g.DrawLine(bDiv, 0, titleBar.Height - 1, titleBar.Width, titleBar.Height - 1);
                }

                IconRenderer.DrawWatchtowerArcBadge(g, new RectangleF(Si(16), (titleBar.Height - Si(22)) / 2f, Si(22), Si(22)), false, false, false);
                using (var fBrand = ObsidianChrome.CreateUiFont(10.4f, true))
                using (var fSub = ObsidianChrome.CreateUiFont(9.8f, false))
                {
                    float bx = Si(46);
                    float bw = ObsidianChrome.MeasureCrispText(g, "AIOverseer", fBrand).Width + Si(2);
                    ObsidianChrome.DrawCrispText(g, "AIOverseer", fBrand, new RectangleF(bx, 0, bw, titleBar.Height), TextLight, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                    ObsidianChrome.DrawCrispText(g, "·  " + L.T("Settings", "Einstellungen"), fSub, new RectangleF(bx + bw + Si(6), 0, Si(220), titleBar.Height), TextDim, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                }
            };
            ObsidianChrome.AttachWindowDrag(titleBar, this);

            var btnClose = new ObsidianCloseButton
            {
                Size = new Size(Si(28), Si(28)),
                Location = new Point(ClientSize.Width - Si(14) - Si(28), (Si(50) - Si(28)) / 2),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                DpiScale = _scale
            };
            _toolTip.SetToolTip(btnClose, L.T("Close (Esc)", "Schließen (Esc)"));
            btnClose.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            titleBar.Controls.Add(btnClose);

            // Sticky Bottom Bar (#09090B + hairline top divider)
            var bottomBar = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = Si(52),
                BackColor = BgWindow,
                Padding = new Padding(Si(18), Si(10), Si(18), Si(10))
            };
            bottomBar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var pen = new Pen(DividerHairline, 1f))
                {
                    e.Graphics.DrawLine(pen, 0, 0, bottomBar.Width, 0);
                }
            };

            // Refined Platinum Primary CTA ("Save changes")
            var btnSave = CreateRoundedButton(L.T("Save changes", "Speichern"), Color.FromArgb(250, 250, 250), Color.FromArgb(9, 9, 11), Color.Transparent, Si(112), Si(31), true);
            btnSave.Dock = DockStyle.Right;
            btnSave.Click += OnSaveClick;

            var spacer = new Panel { Dock = DockStyle.Right, Width = Si(8) };

            var btnCancel = CreateRoundedButton(L.Cancel, Color.FromArgb(24, 24, 29), TextSub, BorderSubtle, Si(88), Si(31), false);
            btnCancel.Dock = DockStyle.Right;
            btnCancel.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };

            var lblHint = new Label
            {
                Text = L.T("100% local · Zero telemetry · MIT Open Source",
                           "100% lokal · Null Telemetrie · MIT Open Source"),
                UseMnemonic = false,
                ForeColor = TextDim,
                AutoSize = false,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 8.0f)
            };

            bottomBar.Controls.Add(lblHint);
            bottomBar.Controls.Add(btnCancel);
            bottomBar.Controls.Add(spacer);
            bottomBar.Controls.Add(btnSave);

            AcceptButton = btnSave;
            CancelButton = btnCancel;

            // Left Obsidian Navigation Sidebar (clean directly under shared header)
            var sidebar = new Panel
            {
                Dock = DockStyle.Left,
                Width = Si(172),
                BackColor = BgSidebar
            };
            sidebar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var pen = new Pen(DividerHairline, 1f))
                {
                    e.Graphics.DrawLine(pen, sidebar.Width - 1, 0, sidebar.Width - 1, sidebar.Height);
                }
            };

            string[] navTitles = new string[]
            {
                L.T("General", "Allgemein"),
                L.T("AI Agents", "AI-Agenten"),
                L.T("Calls & Audio", "Calls & Audio"),
                L.T("Diagnostics", "Diagnose")
            };

            int ny = Si(14);
            for (int i = 0; i < navTitles.Length; i++)
            {
                int capturedIdx = i;
                string title = navTitles[i];
                var navItem = new DoubleBufferedPanel
                {
                    Location = new Point(Si(10), ny),
                    Size = new Size(Si(152), Si(34)),
                    BackColor = BgSidebar,
                    Cursor = Cursors.Hand
                };
                navItem.Paint += delegate(object s, PaintEventArgs pe)
                {
                    var g = pe.Graphics;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    bool active = (_activeTabIndex == capturedIdx);
                    bool hovered = (_hoveredNavIndex == capturedIdx && !active);

                    if (active || hovered)
                    {
                        using (var p = IconRenderer.CreateRoundedRect(new RectangleF(0.5f, 0.5f, navItem.Width - 1f, navItem.Height - 1f), Si(8)))
                        using (var br = new SolidBrush(active ? Color.FromArgb(24, 24, 30) : Color.FromArgb(18, 18, 22)))
                        {
                            g.FillPath(br, p);
                        }
                    }

                    Color fg = active ? TextLight : (hovered ? Color.FromArgb(212, 212, 220) : TextSub);
                    DrawSidebarNavGlyph(g, capturedIdx, new RectangleF(Si(10), Si(9), Si(15), Si(15)), fg);

                    using (var f = ObsidianChrome.CreateUiFont(9.2f, active))
                    {
                        ObsidianChrome.DrawCrispText(g, title, f, new RectangleF(Si(32), 0, Si(94), navItem.Height), fg,
                            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                    }

                    // 3 crisp AI brand color dots on the "AI Agents" nav item
                    if (capturedIdx == 1)
                    {
                        Color[] aiDots = new Color[]
                        {
                            Color.FromArgb(242, 116, 75),
                            Color.FromArgb(77, 143, 255),
                            Color.FromArgb(16, 210, 152)
                        };
                        float dotS = Si(5);
                        float dx = navItem.Width - Si(28);
                        float dy = (navItem.Height - dotS) / 2f;
                        for (int d = 0; d < 3; d++)
                        {
                            using (var dbr = new SolidBrush(aiDots[d]))
                            {
                                g.FillEllipse(dbr, dx + d * Si(7), dy, dotS, dotS);
                            }
                        }
                    }
                };
                navItem.MouseEnter += delegate { _hoveredNavIndex = capturedIdx; navItem.Invalidate(); };
                navItem.MouseLeave += delegate { if (_hoveredNavIndex == capturedIdx) _hoveredNavIndex = -1; navItem.Invalidate(); };
                navItem.Click += delegate { SwitchTab(capturedIdx); };
                sidebar.Controls.Add(navItem);
                _navButtons.Add(navItem);
                ny += Si(38);
            }

            // Bottom of Sidebar: calm version + refined monochrome Ko-fi link (ZERO noisy pink box!)
            var sideFooter = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = Si(58),
                BackColor = BgSidebar
            };
            sideFooter.Paint += delegate(object s, PaintEventArgs pe)
            {
                using (var pen = new Pen(DividerHairline, 1f))
                {
                    pe.Graphics.DrawLine(pen, Si(14), 0, sideFooter.Width - Si(14), 0);
                    pe.Graphics.DrawLine(pen, sideFooter.Width - 1, 0, sideFooter.Width - 1, sideFooter.Height);
                }
            };

            var lblVer = new Label
            {
                Text = "v" + UpdateService.CurrentAppVersion + " · MIT",
                UseMnemonic = false,
                ForeColor = TextDim,
                Location = new Point(Si(16), Si(10)),
                Size = new Size(Si(140), Si(16)),
                Font = new Font("Segoe UI", 8.0f)
            };
            sideFooter.Controls.Add(lblVer);

            var lblSupport = new Label
            {
                Text = L.T("Support on Ko-fi ↗", "Ko-fi unterstützen ↗"),
                UseMnemonic = false,
                ForeColor = TextSub,
                Location = new Point(Si(16), Si(29)),
                Size = new Size(Si(140), Si(20)),
                Font = new Font("Segoe UI", 8.2f),
                Cursor = Cursors.Hand
            };
            _toolTip.SetToolTip(lblSupport, L.T("Support AIOverseer development on Ko-fi", "AIOverseer auf Ko-fi unterstützen"));
            lblSupport.MouseEnter += delegate { lblSupport.ForeColor = TextLight; };
            lblSupport.MouseLeave += delegate { lblSupport.ForeColor = TextSub; };
            lblSupport.Click += delegate
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(UpdateService.SupportUrl) { UseShellExecute = true });
                }
                catch { }
            };
            sideFooter.Controls.Add(lblSupport);
            sidebar.Controls.Add(sideFooter);

            // Right Content Host (#101013 unified Obsidian Hairline sheet)
            var contentHost = new Panel { Dock = DockStyle.Fill, BackColor = BgDark };
            var pageGeneral = new Panel { Dock = DockStyle.Fill, BackColor = BgDark, AutoScroll = true };
            var pageApps = new Panel { Dock = DockStyle.Fill, BackColor = BgDark, AutoScroll = true };
            var pageCalls = new Panel { Dock = DockStyle.Fill, BackColor = BgDark, AutoScroll = true };
            var pageDiag = new Panel { Dock = DockStyle.Fill, BackColor = BgDark };

            BuildGeneralTab(pageGeneral);
            BuildAppsTab(pageApps);
            BuildCallsAudioTab(pageCalls);
            BuildDiagTab(pageDiag);

            _tabPages.Add(pageGeneral);
            _tabPages.Add(pageApps);
            _tabPages.Add(pageCalls);
            _tabPages.Add(pageDiag);

            contentHost.Controls.Add(pageGeneral);
            contentHost.Controls.Add(pageApps);
            contentHost.Controls.Add(pageCalls);
            contentHost.Controls.Add(pageDiag);

            Controls.Add(contentHost);
            Controls.Add(sidebar);
            Controls.Add(bottomBar);
            Controls.Add(titleBar);
        }

        private void DrawSidebarNavGlyph(Graphics g, int index, RectangleF r, Color color)
        {
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;
            using (var pen = new Pen(color, Math.Max(1.2f, 1.3f * _scale)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                if (index == 0)
                {
                    // Sliders glyph (General)
                    g.DrawLine(pen, r.X + Si(1), cy - Si(3.5f), r.Right - Si(1), cy - Si(3.5f));
                    g.DrawLine(pen, r.X + Si(1), cy + Si(3.5f), r.Right - Si(1), cy + Si(3.5f));
                    using (var br = new SolidBrush(color))
                    {
                        g.FillEllipse(br, r.X + Si(4), cy - Si(5.5f), Si(4), Si(4));
                        g.FillEllipse(br, r.Right - Si(8), cy + Si(1.5f), Si(4), Si(4));
                    }
                }
                else if (index == 1)
                {
                    // 4-square grid glyph (AI Agents)
                    float sq = Si(5);
                    g.DrawRectangle(pen, r.X + Si(1.5f), r.Y + Si(1.5f), sq, sq);
                    g.DrawRectangle(pen, r.Right - sq - Si(1.5f), r.Y + Si(1.5f), sq, sq);
                    g.DrawRectangle(pen, r.X + Si(1.5f), r.Bottom - sq - Si(1.5f), sq, sq);
                    g.DrawRectangle(pen, r.Right - sq - Si(1.5f), r.Bottom - sq - Si(1.5f), sq, sq);
                }
                else if (index == 2)
                {
                    // Mic / Audio glyph (Calls & Audio)
                    using (var cap = IconRenderer.CreateRoundedRect(new RectangleF(cx - Si(2.3f), r.Y + Si(1), Si(4.6f), Si(7)), Si(2.3f)))
                    {
                        g.DrawPath(pen, cap);
                    }
                    g.DrawArc(pen, cx - Si(4.4f), r.Y + Si(3.5f), Si(8.8f), Si(7.2f), 0, 180);
                    g.DrawLine(pen, cx, r.Bottom - Si(3.5f), cx, r.Bottom - Si(1));
                }
                else
                {
                    // Terminal / Pulse glyph (Diagnostics)
                    g.DrawLine(pen, r.X + Si(1), cy, r.X + Si(4.2f), cy);
                    g.DrawLine(pen, r.X + Si(4.2f), cy, r.X + Si(6.5f), r.Y + Si(2.5f));
                    g.DrawLine(pen, r.X + Si(6.5f), r.Y + Si(2.5f), r.X + Si(9.2f), r.Bottom - Si(2.5f));
                    g.DrawLine(pen, r.X + Si(9.2f), r.Bottom - Si(2.5f), r.X + Si(11.2f), cy);
                    g.DrawLine(pen, r.X + Si(11.2f), cy, r.Right - Si(1), cy);
                }
            }
        }

        private void SwitchTab(int index)
        {
            if (index < 0 || index >= _tabPages.Count) return;
            if (_activeTabIndex == 1 && index != 1)
            {
                ApplyCurrentAppEdits();
            }

            _activeTabIndex = index;
            for (int i = 0; i < _tabPages.Count; i++)
            {
                _tabPages[i].Visible = (i == index);
                _navButtons[i].Invalidate();
            }

            if (index == 3)
            {
                RefreshDiagnostics();
            }
        }

        // ====================================================================
        // PAGE 0: GENERAL (Grouped Hairline Cards + Segmented Controls)
        // ====================================================================

        private void BuildGeneralTab(Panel page)
        {
            int x = Si(22);
            int y = Si(18);
            int w = Si(522);

            AddPageHeader(page, L.T("General", "Allgemein"),
                L.T("Taskbar dock, startup behavior & live quota preferences",
                    "Taskleisten-Dock, Autostart & Live-Quota-Einstellungen"), x, y, w);
            y += Si(48);

            // Grouped Obsidian Card: Core toggles (4 clean rows with Title + Subtitle + Monochrome Switch)
            int rowH = Si(50);
            var coreCard = CreateFintechCard(x, y, w, rowH * 4, 4);
            _chkStartup = AddCardToggleRow(coreCard, 0, rowH,
                L.T("Launch with Windows", "Mit Windows starten"),
                L.T("Start silently docked in your Windows 11 taskbar", "Startet unauffällig direkt in der Windows-11-Taskleiste"));
            _chkTaskbarStrip = AddCardToggleRow(coreCard, 1, rowH,
                L.T("Taskbar Control Strip", "Taskleisten-Kontrollleiste"),
                L.T("Keep the permanent borderless AI strip docked beside your tray", "Rahmenlose AI-Leiste permanent neben dem System-Tray anzeigen"));
            _chkLiveQuota = AddCardToggleRow(coreCard, 2, rowH,
                L.T("Live Cloud Quota Sync", "Live-Quota-Abfrage aktivieren"),
                L.T("Local-first OAuth & CLI sync for Claude, Antigravity & Codex (zero telemetry)", "Lokale OAuth- & CLI-Abfrage für Claude, Antigravity & Codex (null Telemetrie)"));
            _chkAllowCustomCmd = AddCardToggleRow(coreCard, 3, rowH,
                L.T("Allow Custom Shell Commands", "Eigene Shell-Befehle erlauben"),
                L.T("Enable user-defined shell commands for custom quota sources (advanced)", "Eigene Shell-Befehle für Custom-Quota-Provider freischalten (erweitert)"));
            page.Controls.Add(coreCard);
            y += coreCard.Height + Si(14);

            // 2-Column Segmented Control Cards: Language & Refresh Rate
            int halfGap = Si(12);
            int halfW = (w - halfGap) / 2;
            int segCardH = Si(68);

            var langCard = CreateFintechCard(x, y, halfW, segCardH, 1);
            AddCardMicroLabel(langCard, L.T("LANGUAGE", "SPRACHE"), Si(12), Si(9), halfW - Si(24));
            _segLanguage = new FintechSegmentedControl
            {
                Location = new Point(Si(12), Si(28)),
                Size = new Size(halfW - Si(24), Si(28)),
                DpiScale = _scale,
                Font = new Font("Segoe UI Semibold", 8.0f, FontStyle.Regular),
                Items = new string[] { L.T("Auto", "Auto"), "EN", "DE" }
            };
            langCard.Controls.Add(_segLanguage);
            page.Controls.Add(langCard);

            var refCard = CreateFintechCard(x + halfW + halfGap, y, halfW, segCardH, 1);
            AddCardMicroLabel(refCard, L.T("QUOTA REFRESH RATE", "QUOTA-INTERVALL"), Si(12), Si(9), halfW - Si(24));
            _segRefreshMins = new FintechSegmentedControl
            {
                Location = new Point(Si(12), Si(28)),
                Size = new Size(halfW - Si(24), Si(28)),
                DpiScale = _scale,
                Font = new Font("Segoe UI Semibold", 7.8f, FontStyle.Regular),
                Items = new string[] { "3m", "5m", "10m", "15m", "30m" }
            };
            refCard.Controls.Add(_segRefreshMins);
            page.Controls.Add(refCard);
            y += segCardH + Si(14);

            // Hotkey & Quick Utility Pills Card
            var toolsCard = CreateFintechCard(x, y, w, Si(90), 1);
            AddLabel(toolsCard, L.T("Global Hotkey:", "Globaler Hotkey:"), Si(14), Si(15), Si(106));
            _cmbHotkey = CreateDarkCombo(Si(122), Si(12), Si(142), new string[] { "Ctrl+Alt+M", "Ctrl+Shift+M", "Alt+Shift+M", "Ctrl+Alt+F9", L.OffWord });
            toolsCard.Controls.Add(_cmbHotkey);

            _btnResetStripPos = CreateRoundedButton(L.T("Reset Strip Position", "Position zurücksetzen"), Color.FromArgb(24, 24, 29), TextLight, BorderSubtle, Si(144), Si(26), false);
            ((RoundedFintechButton)_btnResetStripPos).CornerBackdrop = BgPanel;
            _btnResetStripPos.Location = new Point(Si(276), Si(12));
            _btnResetStripPos.Font = new Font("Segoe UI", 8.0f);
            _btnResetStripPos.Click += delegate
            {
                _workingConfig.TaskbarStripOffsetX = 0;
                _btnResetStripPos.Text = L.T("Position Reset ✓", "Zurückgesetzt ✓");
                _btnResetStripPos.ForeColor = GreenOk;
            };
            toolsCard.Controls.Add(_btnResetStripPos);

            var btnWizard = CreateRoundedButton(L.T("Setup", "Setup"), Color.FromArgb(24, 24, 29), TextSub, BorderSubtle, Si(80), Si(26), false);
            ((RoundedFintechButton)btnWizard).CornerBackdrop = BgPanel;
            btnWizard.Location = new Point(Si(428), Si(12));
            btnWizard.Font = new Font("Segoe UI", 8.0f);
            btnWizard.Click += delegate
            {
                if (_openOnboardingCallback != null)
                {
                    _openOnboardingCallback();
                }
                else
                {
                    using (var wiz = new OnboardingForm(_workingConfig.StartWithWindows, _workingConfig.LiveQuotaFetchEnabled, _workingConfig.Language, _audio))
                    {
                        if (wiz.ShowDialog(this) == DialogResult.OK)
                        {
                            _chkStartup.Checked = wiz.StartWithWindowsSelected;
                            _chkLiveQuota.Checked = wiz.LiveQuotaEnabledSelected;
                        }
                    }
                }
            };
            toolsCard.Controls.Add(btnWizard);

            // Second utility row inside toolsCard
            var btnExport = CreateRoundedButton(L.T("Export JSON", "Exportieren"), Color.FromArgb(24, 24, 29), TextSub, BorderSubtle, Si(112), Si(27), false);
            ((RoundedFintechButton)btnExport).CornerBackdrop = BgPanel;
            btnExport.Location = new Point(Si(14), Si(50));
            btnExport.Font = new Font("Segoe UI", 8.0f);
            btnExport.Click += OnExportConfigClick;
            toolsCard.Controls.Add(btnExport);

            var btnImport = CreateRoundedButton(L.T("Import JSON", "Importieren"), Color.FromArgb(24, 24, 29), TextSub, BorderSubtle, Si(112), Si(27), false);
            ((RoundedFintechButton)btnImport).CornerBackdrop = BgPanel;
            btnImport.Location = new Point(Si(134), Si(50));
            btnImport.Font = new Font("Segoe UI", 8.0f);
            btnImport.Click += OnImportConfigClick;
            toolsCard.Controls.Add(btnImport);

            _btnCheckUpdate = CreateRoundedButton(L.T("Check Updates", "Nach Updates suchen"), Color.FromArgb(26, 26, 32), TextLight, BorderSubtle, Si(142), Si(27), false);
            ((RoundedFintechButton)_btnCheckUpdate).CornerBackdrop = BgPanel;
            _btnCheckUpdate.Location = new Point(Si(254), Si(50));
            _btnCheckUpdate.Font = new Font("Segoe UI", 8.0f);
            _btnCheckUpdate.Click += OnCheckUpdatesClick;
            toolsCard.Controls.Add(_btnCheckUpdate);

            page.Controls.Add(toolsCard);
            y += toolsCard.Height + Si(12);

            _lblUpdateStatus = new Label
            {
                Location = new Point(x, y),
                Size = new Size(w, Si(28)),
                BackColor = BgDark,
                ForeColor = TextDim,
                UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 7.8f),
                Text = L.T(
                    "Tip: Left-click Icon+Speaker = Mute/Unmute · Blocks = Focus window · Alt+Drag = Move strip",
                    "Tipp: Links (Icon+Speaker) = Stumm/An · Blöcke = Fenster öffnen · Alt+Ziehen = Verschieben")
            };
            page.Controls.Add(_lblUpdateStatus);
        }

        // ====================================================================
        // PAGE 2: CALLS & AUDIO (Dedicated clean Fintech Cards)
        // ====================================================================

        private void BuildCallsAudioTab(Panel page)
        {
            int x = Si(22);
            int y = Si(18);
            int w = Si(522);

            AddPageHeader(page, L.T("Calls & Audio", "Calls & Audio"),
                L.T("Automatic microphone call silencing, WASAPI sticky mute & activity alerts",
                    "Automatische Call-Stummschaltung, WASAPI Auto-Stumm & Agent-Benachrichtigungen"), x, y, w);
            y += Si(48);

            // Card 1: Call Auto-Mute
            AddSectionHeader(page, L.T("CALL AUTO-MUTE", "CALL-AUTO-MUTE"), x + Si(2), y, w);
            y += Si(20);
            int rowH = Si(52);
            var callCard = CreateFintechCard(x, y, w, rowH * 2, 2);
            _chkCallAutoMute = AddCardToggleRow(callCard, 0, rowH,
                L.T("Silence AI apps during active calls", "AI-Apps bei aktiven Calls stummschalten"),
                L.T("Detects Discord, Teams, Zoom, OBS, Slack, Webex, WhatsApp & browser Meet", "Erkennt Discord, Teams, Zoom, OBS, Slack, Webex, WhatsApp & Browser-Meet"));
            _chkCallAnyMic = AddCardToggleRow(callCard, 1, rowH,
                L.T("Trigger on ANY microphone app", "Bei JEDER Mikrofon-App auslösen"),
                L.T("Auto-mute AI agents whenever any Windows app captures your mic", "AI-Agenten stumm schalten, sobald irgendeine App dein Mikrofon nutzt"));
            _chkCallAutoMute.CheckedChanged += delegate { _chkCallAnyMic.Enabled = _chkCallAutoMute.Checked; };
            page.Controls.Add(callCard);
            y += callCard.Height + Si(18);

            // Card 2: Audio & Agent Activity
            AddSectionHeader(page, L.T("AUDIO & AGENT ACTIVITY", "AUDIO & AGENT-AKTIVITÄT"), x + Si(2), y, w);
            y += Si(20);
            var audioCard = CreateFintechCard(x, y, w, rowH * 4, 4);
            _chkStickyMute = AddCardToggleRow(audioCard, 0, rowH,
                L.T("Sticky Mute across restarts", "Auto-Stumm (Sticky Mute)"),
                L.T("Automatically re-mute silenced apps when they open new WASAPI sessions", "Gemutete Apps nach Neustart & bei neuen Audio-Sessions sofort stumm halten"));
            _chkAgentStatus = AddCardToggleRow(audioCard, 1, rowH,
                L.T("Live activity dot & 1-click focus jump", "Live-Statuspunkt & 1-Klick Fenster-Sprung"),
                L.T("Pulse green while working, amber when waiting + click bars to jump to window", "Pulsiert grün beim Arbeiten, gelb wenn fertig + Klick auf Balken öffnet Fenster"));
            _chkDoneChime = AddCardToggleRow(audioCard, 2, rowH,
                L.T("Subtle completion chime", "Dezenter Fertig-Ton"),
                L.T("Play a gentle synthesized ping when a background agent finishes", "Spielt einen leisen Hinweis-Ton, wenn ein Hintergrund-Agent fertig wird"));
            _chkAgentStatus.CheckedChanged += delegate { _chkDoneChime.Enabled = _chkAgentStatus.Checked; };
            _chkOtherApps = AddCardToggleRow(audioCard, 3, rowH,
                L.T("Show 'Other Windows Audio Apps' in flyout", "'Weitere Windows Audio-Apps' im Flyout anzeigen"),
                L.T("Include collapsible system mixer row for Spotify, Discord, Chrome, etc.", "Aufklappbare System-Mixer-Zeile für Spotify, Discord, Chrome usw. einblenden"));
            page.Controls.Add(audioCard);
        }

        private void OnExportConfigClick(object sender, EventArgs e)
        {
            ApplyCurrentAppEdits();
            SaveGeneralValues();
            using (var sfd = new SaveFileDialog
            {
                Filter = "JSON (*.json)|*.json",
                FileName = "aioverseer-config.json",
                Title = L.T("Export AIOverseer Configuration", "AIOverseer-Konfiguration exportieren")
            })
            {
                if (sfd.ShowDialog(this) == DialogResult.OK)
                {
                    if (ConfigManager.ExportToFile(_workingConfig, sfd.FileName))
                    {
                        _lblUpdateStatus.ForeColor = GreenOk;
                        _lblUpdateStatus.Text = L.T("Configuration exported successfully ✓", "Konfiguration erfolgreich exportiert ✓");
                    }
                }
            }
        }

        private void OnImportConfigClick(object sender, EventArgs e)
        {
            using (var ofd = new OpenFileDialog
            {
                Filter = "JSON (*.json)|*.json",
                Title = L.T("Import AIOverseer Configuration", "AIOverseer-Konfiguration importieren")
            })
            {
                if (ofd.ShowDialog(this) == DialogResult.OK)
                {
                    var imported = ConfigManager.ImportFromFile(ofd.FileName);
                    if (imported == null)
                    {
                        MessageBox.Show(this,
                            L.T("Could not parse the selected configuration file.", "Die ausgewählte Konfigurationsdatei konnte nicht gelesen werden."),
                            "AIOverseer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    _workingConfig = imported;
                    _selectedAppIndex = -1;
                    LoadValues();
                    _lblUpdateStatus.ForeColor = GreenOk;
                    _lblUpdateStatus.Text = L.T("Configuration imported — click Save changes to apply.", "Konfiguration importiert — zum Übernehmen auf Speichern klicken.");
                }
            }
        }

        private async void OnCheckUpdatesClick(object sender, EventArgs e)
        {
            _btnCheckUpdate.Enabled = false;
            _lblUpdateStatus.ForeColor = TextSub;
            _lblUpdateStatus.Text = L.T("Checking for updates...", "Suche nach Updates...");
            try
            {
                var res = await _updateService.CheckForUpdatesAsync(_workingConfig.UpdateManifestUrl, _workingConfig.UpdateRepoSlug, true);
                if (IsDisposed) return;
                if (res == null)
                {
                    _lblUpdateStatus.ForeColor = TextSub;
                    _lblUpdateStatus.Text = L.F("AIOverseer v{0} installed — no remote release feed reachable right now.", "AIOverseer v{0} installiert — aktuell kein Update-Feed erreichbar.", UpdateService.CurrentAppVersion);
                }
                else if (res.UpdateAvailable)
                {
                    _lblUpdateStatus.ForeColor = GreenOk;
                    _lblUpdateStatus.Text = L.F("Update v{0} available!", "Update v{0} verfügbar!", res.LatestVersion);
                    if (!string.IsNullOrEmpty(res.ReleaseUrl))
                    {
                        var ask = MessageBox.Show(this,
                            L.F("AIOverseer v{0} is available.\n\nOpen the download page in your browser?", "AIOverseer v{0} ist verfügbar.\n\nDownload-Seite jetzt im Browser öffnen?", res.LatestVersion),
                            "AIOverseer Update", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                        if (ask == DialogResult.Yes) UpdateService.OpenReleasePage(res);
                    }
                }
                else
                {
                    _lblUpdateStatus.ForeColor = GreenOk;
                    _lblUpdateStatus.Text = L.F("You are up to date (v{0}) ✓", "Du nutzt die aktuellste Version (v{0}) ✓", UpdateService.CurrentAppVersion);
                }
            }
            catch
            {
                if (!IsDisposed)
                {
                    _lblUpdateStatus.ForeColor = Color.FromArgb(244, 63, 94);
                    _lblUpdateStatus.Text = L.T("Update check failed (offline).", "Update-Prüfung fehlgeschlagen (offline).");
                }
            }
            finally
            {
                if (!IsDisposed) _btnCheckUpdate.Enabled = true;
            }
        }

        // ====================================================================
        // PAGE 1: AI AGENTS (Apps & Matching in Obsidian Fintech style)
        // ====================================================================

        private void BuildAppsTab(Panel page)
        {
            int leftX = Si(22);
            int topY = Si(18);
            int fullW = Si(522);

            AddPageHeader(page, L.T("AI Agents & Matching", "AI-Agenten & Matching"),
                L.T("List order sets your taskbar strip order (max. 5 shown) · Real Windows app icons",
                    "Reihenfolge bestimmt deine Taskleiste (max. 5 sichtbar) · Echte App-Icons"), leftX, topY, fullW);

            int bodyY = topY + Si(48);
            int listW = Si(164);
            int listH = Si(290);

            _lstApps = new ListBox
            {
                Location = new Point(leftX, bodyY),
                Size = new Size(listW, listH),
                BackColor = BgPanel,
                ForeColor = TextLight,
                BorderStyle = BorderStyle.FixedSingle,
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = Si(34)
            };
            _lstApps.DrawItem += OnDrawAppListItem;
            _lstApps.SelectedIndexChanged += OnAppSelectionChanged;
            page.Controls.Add(_lstApps);

            int btnY = bodyY + listH + Si(8);
            _btnAddPreset = CreateRoundedButton("+ Preset ▾", GreenOk, Color.White, Color.Transparent, Si(84), Si(28), true);
            _btnAddPreset.Location = new Point(leftX, btnY);
            _btnAddPreset.Font = new Font("Segoe UI Semibold", 8.0f, FontStyle.Regular);
            _btnAddPreset.Click += OnAddPresetDropdownClick;
            page.Controls.Add(_btnAddPreset);

            _btnRemoveApp = CreateRoundedButton(L.T("Remove", "Entfernen"), DangerRed, Color.White, Color.Transparent, Si(74), Si(28), false);
            _btnRemoveApp.Location = new Point(leftX + Si(90), btnY);
            _btnRemoveApp.Font = new Font("Segoe UI", 8.0f);
            _btnRemoveApp.Click += OnRemoveSelectedApp;
            page.Controls.Add(_btnRemoveApp);

            _btnMoveUp = CreateRoundedButton(L.T("↑ Up", "↑ Hoch"), Color.FromArgb(24, 24, 29), TextLight, BorderSubtle, Si(79), Si(26), false);
            _btnMoveUp.Location = new Point(leftX, btnY + Si(34));
            _btnMoveUp.Font = new Font("Segoe UI", 7.9f);
            _btnMoveUp.Click += delegate { MoveSelectedApp(-1); };
            page.Controls.Add(_btnMoveUp);

            _btnMoveDown = CreateRoundedButton(L.T("↓ Down", "↓ Runter"), Color.FromArgb(24, 24, 29), TextLight, BorderSubtle, Si(79), Si(26), false);
            _btnMoveDown.Location = new Point(leftX + Si(85), btnY + Si(34));
            _btnMoveDown.Font = new Font("Segoe UI", 7.9f);
            _btnMoveDown.Click += delegate { MoveSelectedApp(1); };
            page.Controls.Add(_btnMoveDown);

            var btnReset = CreateRoundedButton(L.T("Reset to Defaults", "Defaults laden"), Color.FromArgb(24, 24, 29), TextSub, BorderSubtle, listW, Si(26), false);
            btnReset.Location = new Point(leftX, btnY + Si(66));
            btnReset.Font = new Font("Segoe UI", 7.9f);
            btnReset.Click += OnResetDefaultsClick;
            page.Controls.Add(btnReset);

            // Right Editor Card
            int cardX = leftX + listW + Si(14);
            int cardW = fullW - listW - Si(14);
            var editorCard = CreateFintechCard(cardX, bodyY, cardW, Si(390), 1);

            int rx = Si(14);
            int lblW = Si(106);
            int fieldX = rx + lblW;
            int fullFieldW = cardW - fieldX - Si(14);
            int y = Si(14);

            // Row 1: Name + Short Badge
            int badgeW = Si(40);
            int badgeLblW = Si(42);
            int nameW = fullFieldW - badgeW - badgeLblW - Si(10);
            AddLabel(editorCard, L.T("Display Name:", "Name:"), rx, y + Si(3), lblW);
            _txtName = CreateTextBox(fieldX, y, nameW);
            _txtName.TextChanged += OnLiveAppFieldChanged;
            editorCard.Controls.Add(_txtName);

            AddLabel(editorCard, L.T("Tag:", "Tag:"), fieldX + nameW + Si(8), y + Si(3), badgeLblW);
            _txtBadge = CreateTextBox(fieldX + fullFieldW - badgeW, y, badgeW);
            _txtBadge.MaxLength = 2;
            _txtBadge.TextChanged += OnLiveAppFieldChanged;
            editorCard.Controls.Add(_txtBadge);
            y += Si(32);

            // Row 2: Accent Color + Color Swatch + Icon Style
            int styleW = Si(104);
            int swatchW = Si(22);
            int colorW = fullFieldW - styleW - swatchW - Si(12);
            AddLabel(editorCard, L.T("Brand Color:", "Farbe:"), rx, y + Si(3), lblW);
            _txtColor = CreateTextBox(fieldX, y, colorW);
            _txtColor.TextChanged += delegate
            {
                UpdateColorSwatch();
                OnLiveAppFieldChanged(null, EventArgs.Empty);
            };
            editorCard.Controls.Add(_txtColor);

            _pnlColorSwatch = new Panel
            {
                Location = new Point(fieldX + colorW + Si(5), y + Si(1)),
                Size = new Size(swatchW, Si(22)),
                BackColor = Accent,
                BorderStyle = BorderStyle.FixedSingle,
                Cursor = Cursors.Hand
            };
            _toolTip.SetToolTip(_pnlColorSwatch, L.T("Click to pick a color", "Klick für Farbauswahl"));
            _pnlColorSwatch.Click += delegate
            {
                using (var cd = new ColorDialog { Color = _pnlColorSwatch.BackColor, FullOpen = true })
                {
                    if (cd.ShowDialog(this) == DialogResult.OK)
                    {
                        _txtColor.Text = string.Format("#{0:X2}{1:X2}{2:X2}", cd.Color.R, cd.Color.G, cd.Color.B);
                    }
                }
            };
            editorCard.Controls.Add(_pnlColorSwatch);

            _cmbIconStyle = CreateDarkCombo(fieldX + fullFieldW - styleW, y, styleW, new string[]
            {
                L.T("App Icon", "App-Icon"),
                L.T("Monogram", "Monogramm"),
                L.T("Terminal", "Terminal")
            });
            _cmbIconStyle.SelectedIndexChanged += OnLiveAppFieldChanged;
            editorCard.Controls.Add(_cmbIconStyle);
            y += Si(34);

            // Row 3: Quota Provider
            AddLabel(editorCard, L.T("Quota Source:", "Quota-Quelle:"), rx, y + Si(3), lblW);
            _cmbProvider = CreateDarkCombo(fieldX, y, fullFieldW, new string[] { "claude", "antigravity", "codex", "custom", "none" });
            _cmbProvider.SelectedIndexChanged += delegate { UpdateCustomCmdEnabled(); };
            editorCard.Controls.Add(_cmbProvider);
            y += Si(34);

            // Row 4: Process Names
            AddLabel(editorCard, L.T("Processes (,):", "Prozesse (,):"), rx, y + Si(3), lblW);
            _txtProcesses = CreateTextBox(fieldX, y, fullFieldW);
            editorCard.Controls.Add(_txtProcesses);
            y += Si(32);

            // Row 5: Path Filters
            AddLabel(editorCard, L.T("Path Filter (,):", "Pfad-Filter (,):"), rx, y + Si(3), lblW);
            _txtPaths = CreateTextBox(fieldX, y, fullFieldW);
            editorCard.Controls.Add(_txtPaths);
            y += Si(32);

            // Row 6: Dashboard URL
            AddLabel(editorCard, L.T("Usage URL:", "Usage-URL:"), rx, y + Si(3), lblW);
            _txtDashboard = CreateTextBox(fieldX, y, fullFieldW);
            editorCard.Controls.Add(_txtDashboard);
            y += Si(32);

            // Row 7: Custom Quota Command
            AddLabel(editorCard, L.T("Custom Cmd:", "Custom Cmd:"), rx, y + Si(3), lblW);
            _txtCustomCmd = CreateTextBox(fieldX, y, fullFieldW);
            _toolTip.SetToolTip(_txtCustomCmd, L.T(
                "Outputs JSON: {\"used_percent\":42,\"secondary\":15,\"label\":\"5h\"}\nRequires 'Allow Custom Shell Commands' on General tab.",
                "Ausgabe als JSON: {\"used_percent\":42,\"secondary\":15,\"label\":\"5h\"}\nBenötigt 'Eigene Shell-Befehle erlauben' unter Allgemein."));
            editorCard.Controls.Add(_txtCustomCmd);
            y += Si(36);

            _chkOwnTray = AddToggle(editorCard, L.T("Separate 1-click mute icon in system tray", "Eigenes 1-Klick Sound-Icon im System-Tray"), rx, y, cardW - Si(28), TextLight);
            _chkOwnTray.CheckedChanged += OnLiveAppFieldChanged;
            y += Si(28);

            _chkAppSticky = AddToggle(editorCard, L.T("Sticky Mute enabled for this app", "Auto-Stumm (Sticky Mute) für diese App"), rx, y, cardW - Si(28), TextLight);
            y += Si(30);

            _lblValidation = new Label
            {
                Location = new Point(rx, y),
                Size = new Size(cardW - Si(28), Si(20)),
                ForeColor = Color.FromArgb(244, 63, 94),
                Font = new Font("Segoe UI Semibold", 8.0f, FontStyle.Regular),
                Text = ""
            };
            editorCard.Controls.Add(_lblValidation);

            page.Controls.Add(editorCard);
        }

        // ====================================================================
        // PAGE 3: DIAGNOSTICS & AUDIO
        // ====================================================================

        private void BuildDiagTab(Panel page)
        {
            int pad = Si(22);
            int w = Si(522);

            AddPageHeader(page, L.T("Diagnostics & Audio", "Diagnose & Audio"),
                L.T("Detected local CLI providers, WASAPI sessions & Claude Statusline hook",
                    "Erkannte lokale CLI-Provider, WASAPI-Sessions & Claude-Statusline-Hook"), pad, Si(18), w);

            int toolY = Si(66);
            var btnRefreshDiag = CreateRoundedButton(L.T("Rescan", "Scannen"), Color.FromArgb(248, 250, 252), Color.FromArgb(9, 9, 11), Color.Transparent, Si(84), Si(28), true);
            btnRefreshDiag.Location = new Point(pad, toolY);
            btnRefreshDiag.Font = new Font("Segoe UI Semibold", 8.0f, FontStyle.Regular);
            btnRefreshDiag.Click += delegate { RefreshDiagnostics(); };
            page.Controls.Add(btnRefreshDiag);

            var btnCopyDiag = CreateRoundedButton(L.T("Copy Report", "Kopieren"), Color.FromArgb(24, 24, 29), TextLight, BorderSubtle, Si(96), Si(28), false);
            btnCopyDiag.Location = new Point(pad + Si(92), toolY);
            btnCopyDiag.Font = new Font("Segoe UI", 8.0f);
            btnCopyDiag.Click += delegate
            {
                try
                {
                    if (!string.IsNullOrEmpty(_txtDiag.Text))
                    {
                        Clipboard.SetText(_txtDiag.Text);
                        btnCopyDiag.Text = L.T("Copied ✓", "Kopiert ✓");
                    }
                }
                catch { }
            };
            page.Controls.Add(btnCopyDiag);

            var btnOpenData = CreateRoundedButton(L.T("Data Folder", "Datenordner"), Color.FromArgb(24, 24, 29), TextLight, BorderSubtle, Si(98), Si(28), false);
            btnOpenData.Location = new Point(pad + Si(196), toolY);
            btnOpenData.Font = new Font("Segoe UI", 8.0f);
            btnOpenData.Click += delegate
            {
                try
                {
                    Directory.CreateDirectory(ConfigManager.AppDataDirectory);
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                        Arguments = "\"" + ConfigManager.AppDataDirectory + "\"",
                        UseShellExecute = true
                    });
                }
                catch { }
            };
            page.Controls.Add(btnOpenData);

            var btnCopyStatusline = CreateRoundedButton(L.T("Connect Claude Statusline", "Claude Statusline verbinden"), Color.FromArgb(32, 22, 20), Color.FromArgb(253, 186, 154), Color.FromArgb(90, 52, 42), Si(220), Si(28), false);
            btnCopyStatusline.Location = new Point(pad + Si(302), toolY);
            btnCopyStatusline.Font = new Font("Segoe UI Semibold", 7.9f, FontStyle.Regular);
            btnCopyStatusline.Click += delegate
            {
                try
                {
                    var ask = MessageBox.Show(this,
                        L.T("Add AIOverseer's statusLine hook to ~/.claude/settings.json?\n\nClaude Code in the terminal will then push live 5h/7d % on every turn. Not needed for live values, but faster while you work in the terminal.",
                            "AIOverseer-Statusline in ~/.claude/settings.json eintragen?\n\nClaude Code im Terminal sendet dann bei jedem Turn die Live-5h/7d-%. Für Live-Werte nicht nötig, aber schneller, während du im Terminal arbeitest."),
                        L.T("Connect Claude Statusline", "Claude Statusline verbinden"),
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question);
                    if (ask != DialogResult.Yes) return;

                    string msg;
                    bool ok = QuotaService.TryInstallClaudeStatuslineHook(Application.ExecutablePath, out msg);
                    if (ok)
                    {
                        btnCopyStatusline.Text = L.T("Statusline Connected ✓", "Statusline verbunden ✓");
                        btnCopyStatusline.ForeColor = GreenOk;
                        RefreshDiagnostics();
                    }
                    else
                    {
                        string exeEsc = Application.ExecutablePath.Replace("\\", "\\\\");
                        string snippet = "{\n  \"statusLine\": {\n    \"type\": \"command\",\n    \"command\": \"\\\"" + exeEsc + "\\\" --ingest-claude-statusline\"\n  }\n}";
                        try { Clipboard.SetText(snippet); } catch { }
                    }
                    MessageBox.Show(this, msg, "AIOverseer", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                }
                catch { }
            };
            page.Controls.Add(btnCopyStatusline);

            _txtDiag = new TextBox
            {
                Location = new Point(pad, toolY + Si(38)),
                Size = new Size(w, Si(404)),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                BackColor = BgInput,
                ForeColor = Color.FromArgb(203, 213, 225),
                Font = new Font("Consolas", 8.4f),
                BorderStyle = BorderStyle.FixedSingle
            };
            page.Controls.Add(_txtDiag);
        }

        private void LoadValues()
        {
            _chkStartup.Checked = ConfigManager.IsStartupEnabled() || _workingConfig.StartWithWindows;
            _chkTaskbarStrip.Checked = _workingConfig.ShowTaskbarStrip;
            _chkCallAutoMute.Checked = _workingConfig.CallAutoMuteEnabled;
            _chkCallAnyMic.Checked = _workingConfig.CallMuteAnyMicApp;
            _chkCallAnyMic.Enabled = _chkCallAutoMute.Checked;
            _chkAgentStatus.Checked = _workingConfig.AgentStatusEnabled;
            _chkDoneChime.Checked = _workingConfig.DoneChimeEnabled;
            _chkDoneChime.Enabled = _chkAgentStatus.Checked;
            _chkStickyMute.Checked = _workingConfig.StickyMuteGlobal;
            _chkLiveQuota.Checked = _workingConfig.LiveQuotaFetchEnabled;
            _chkAllowCustomCmd.Checked = _workingConfig.AllowCustomQuotaCommands;
            _chkOtherApps.Checked = _workingConfig.ShowOtherAudioApps;

            int langIdx = Array.IndexOf(LanguageValues, (_workingConfig.Language ?? "auto").Trim().ToLowerInvariant());
            _segLanguage.SelectedIndex = langIdx >= 0 ? langIdx : 0;

            int refIdx = Array.IndexOf(RefreshMinuteValues, _workingConfig.QuotaRefreshMinutes);
            _segRefreshMins.SelectedIndex = refIdx >= 0 ? refIdx : 1;

            if (!_workingConfig.GlobalHotkeyEnabled || string.IsNullOrWhiteSpace(_workingConfig.GlobalHotkeySpec))
            {
                _cmbHotkey.SelectedIndex = HotkeyValues.Length - 1;
            }
            else
            {
                int hkIdx = Array.IndexOf(HotkeyValues, _workingConfig.GlobalHotkeySpec);
                if (hkIdx < 0)
                {
                    _cmbHotkey.Items.Insert(0, _workingConfig.GlobalHotkeySpec);
                    _cmbHotkey.SelectedIndex = 0;
                }
                else
                {
                    _cmbHotkey.SelectedIndex = hkIdx;
                }
            }

            RefreshAppsList(0);
        }

        private void OnSaveClick(object sender, EventArgs e)
        {
            if (!ValidateAndApplyCurrentAppEdits())
            {
                SwitchTab(1);
                return;
            }
            SaveGeneralValues();
            ConfigManager.NormalizeConfig(_workingConfig);
            DialogResult = DialogResult.OK;
            Close();
        }

        private void SaveGeneralValues()
        {
            _workingConfig.StartWithWindows = _chkStartup.Checked;
            _workingConfig.ShowTaskbarStrip = _chkTaskbarStrip.Checked;
            _workingConfig.CallAutoMuteEnabled = _chkCallAutoMute.Checked;
            _workingConfig.CallMuteAnyMicApp = _chkCallAnyMic.Checked;
            _workingConfig.AgentStatusEnabled = _chkAgentStatus.Checked;
            _workingConfig.DoneChimeEnabled = _chkDoneChime.Checked;
            _workingConfig.StickyMuteGlobal = _chkStickyMute.Checked;
            _workingConfig.LiveQuotaFetchEnabled = _chkLiveQuota.Checked;
            _workingConfig.AllowCustomQuotaCommands = _chkAllowCustomCmd.Checked;
            _workingConfig.ShowOtherAudioApps = _chkOtherApps.Checked;

            int langIdx = _segLanguage.SelectedIndex;
            _workingConfig.Language = (langIdx >= 0 && langIdx < LanguageValues.Length) ? LanguageValues[langIdx] : "auto";

            int rIdx = _segRefreshMins.SelectedIndex;
            if (rIdx >= 0 && rIdx < RefreshMinuteValues.Length)
            {
                _workingConfig.QuotaRefreshMinutes = RefreshMinuteValues[rIdx];
            }

            int hkIdx = _cmbHotkey.SelectedIndex;
            string hkSel = (_cmbHotkey.SelectedItem ?? "").ToString();
            if (hkIdx == _cmbHotkey.Items.Count - 1 || string.Equals(hkSel, L.OffWord, StringComparison.OrdinalIgnoreCase))
            {
                _workingConfig.GlobalHotkeyEnabled = false;
                _workingConfig.GlobalHotkeySpec = "";
            }
            else
            {
                _workingConfig.GlobalHotkeyEnabled = true;
                _workingConfig.GlobalHotkeySpec = hkSel;
            }
        }

        private void RefreshAppsList(int selectIndex)
        {
            _loadingSelection = true;
            _lstApps.Items.Clear();
            foreach (var app in _workingConfig.Apps)
            {
                _lstApps.Items.Add(app);
            }
            _loadingSelection = false;

            if (_workingConfig.Apps.Count > 0)
            {
                int idx = Math.Max(0, Math.Min(selectIndex, _workingConfig.Apps.Count - 1));
                _selectedAppIndex = -1;
                _lstApps.SelectedIndex = idx;
            }
            UpdateReorderButtons();
        }

        private void UpdateReorderButtons()
        {
            if (_btnMoveUp == null || _btnMoveDown == null) return;
            int idx = _lstApps.SelectedIndex;
            _btnMoveUp.Enabled = idx > 0;
            _btnMoveDown.Enabled = idx >= 0 && idx < _workingConfig.Apps.Count - 1;
            _btnMoveUp.ForeColor = _btnMoveUp.Enabled ? TextLight : TextDim;
            _btnMoveDown.ForeColor = _btnMoveDown.Enabled ? TextLight : TextDim;
        }

        private void MoveSelectedApp(int delta)
        {
            int idx = _lstApps.SelectedIndex;
            int target = idx + delta;
            if (idx < 0 || target < 0 || target >= _workingConfig.Apps.Count) return;

            ApplyCurrentAppEdits();
            var item = _workingConfig.Apps[idx];
            _workingConfig.Apps.RemoveAt(idx);
            _workingConfig.Apps.Insert(target, item);
            _selectedAppIndex = -1;
            RefreshAppsList(target);
        }

        private void OnDrawAppListItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _lstApps.Items.Count) return;
            var app = _lstApps.Items[e.Index] as TrackedAppProfile;
            if (app == null) return;

            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            Color bg = selected ? AccentSel : BgPanel;
            Color accent = IconRenderer.ParseHexColor(app.AccentHex, Accent);

            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bgBr = new SolidBrush(bg))
            {
                e.Graphics.FillRectangle(bgBr, e.Bounds);
            }
            if (selected)
            {
                using (var strip = new SolidBrush(accent))
                {
                    e.Graphics.FillRectangle(strip, e.Bounds.X, e.Bounds.Y + Si(6), Si(2.5f), e.Bounds.Height - Si(12));
                }
            }

            // Real installed app icon (with clean fallback)
            int iconSize = Si(18);
            var iconRect = new RectangleF(e.Bounds.X + Si(9), e.Bounds.Y + (e.Bounds.Height - iconSize) / 2f, iconSize, iconSize);
            if (!BrandIcons.DrawBrandGlyph(e.Graphics, app, iconRect, accent, false))
            {
                BrandIcons.DrawAppAvatar(e.Graphics, app, iconRect, accent, false, Si(5));
            }

            int rightMargin = e.Bounds.Right - Si(6);
            if (app.ShowOwnTrayIcon)
            {
                int pillW = Si(34);
                int pillH = Si(15);
                var pillRect = new RectangleF(rightMargin - pillW, e.Bounds.Y + (e.Bounds.Height - pillH) / 2f, pillW, pillH);
                using (var pp = IconRenderer.CreateRoundedRect(pillRect, Si(4)))
                using (var pbg = new SolidBrush(Color.FromArgb(48, accent.R, accent.G, accent.B)))
                using (var pfg = new SolidBrush(TextLight))
                using (var fMicro = new Font("Segoe UI", 7.0f))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    e.Graphics.FillPath(pbg, pp);
                    e.Graphics.DrawString("Tray", fMicro, pfg, pillRect, sf);
                }
                rightMargin -= pillW + Si(4);
            }

            var nameRect = new RectangleF(e.Bounds.X + Si(33), e.Bounds.Y, Math.Max(Si(30), rightMargin - (e.Bounds.X + Si(33))), e.Bounds.Height);
            using (var txtBr = new SolidBrush(selected ? TextLight : Color.FromArgb(203, 213, 225)))
            using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            {
                e.Graphics.DrawString(app.DisplayName ?? "App", Font, txtBr, nameRect, sf);
            }
        }

        private void OnAppSelectionChanged(object sender, EventArgs e)
        {
            if (_loadingSelection) return;
            if (_selectedAppIndex >= 0 && _selectedAppIndex < _workingConfig.Apps.Count)
            {
                ApplyCurrentAppEdits();
            }

            int idx = _lstApps.SelectedIndex;
            if (idx < 0 || idx >= _workingConfig.Apps.Count) return;
            _selectedAppIndex = idx;

            var app = _workingConfig.Apps[idx];
            _loadingSelection = true;
            _txtName.Text = app.DisplayName ?? "";
            _txtBadge.Text = app.ShortBadge ?? "";
            _txtColor.Text = app.AccentHex ?? "#38BDF8";
            _txtProcesses.Text = string.Join(", ", app.ProcessNames ?? new List<string>());
            _txtPaths.Text = string.Join(", ", app.PathKeywords ?? new List<string>());
            _txtDashboard.Text = app.DashboardUrl ?? "";
            _txtCustomCmd.Text = app.CustomQuotaCommand ?? "";

            string styleKey = BrandIcons.ResolveKey(app);
            int sIdx = Array.IndexOf(IconStyleValues, styleKey);
            _cmbIconStyle.SelectedIndex = sIdx >= 0 ? sIdx : 0;

            int pIdx = _cmbProvider.Items.IndexOf(app.QuotaProvider ?? "none");
            _cmbProvider.SelectedIndex = pIdx >= 0 ? pIdx : 4;
            _chkOwnTray.Checked = app.ShowOwnTrayIcon;
            _chkAppSticky.Checked = app.StickyMute;
            _lblValidation.Text = "";

            bool canRemove = _workingConfig.Apps.Count > 1;
            _btnRemoveApp.Enabled = canRemove;
            _btnRemoveApp.BackColor = canRemove ? DangerRed : DisabledBg;
            _btnRemoveApp.ForeColor = canRemove ? Color.White : TextDim;

            UpdateColorSwatch();
            UpdateCustomCmdEnabled();
            UpdateReorderButtons();
            _loadingSelection = false;
        }

        private void OnLiveAppFieldChanged(object sender, EventArgs e)
        {
            if (_loadingSelection || _selectedAppIndex < 0 || _selectedAppIndex >= _workingConfig.Apps.Count) return;
            var app = _workingConfig.Apps[_selectedAppIndex];
            string nm = _txtName.Text.Trim();
            if (!string.IsNullOrEmpty(nm)) app.DisplayName = nm;
            string bg = _txtBadge.Text.Trim();
            if (!string.IsNullOrEmpty(bg)) app.ShortBadge = bg.ToUpperInvariant();
            string hex = _txtColor.Text.Trim();
            if (IconRenderer.ParseHexColor(hex, Color.Transparent) != Color.Transparent) app.AccentHex = hex;
            int sIdx = _cmbIconStyle.SelectedIndex;
            app.BrandIcon = (sIdx >= 0 && sIdx < IconStyleValues.Length) ? IconStyleValues[sIdx] : "appicon";
            app.ShowOwnTrayIcon = _chkOwnTray.Checked;
            _lstApps.Invalidate();
        }

        private void UpdateColorSwatch()
        {
            if (_pnlColorSwatch == null) return;
            Color parsed = IconRenderer.ParseHexColor(_txtColor.Text, Color.Transparent);
            _pnlColorSwatch.BackColor = (parsed == Color.Transparent) ? Color.FromArgb(60, 20, 20) : parsed;
        }

        private void UpdateCustomCmdEnabled()
        {
            if (_txtCustomCmd == null || _cmbProvider == null) return;
            bool isCustom = string.Equals((_cmbProvider.SelectedItem ?? "").ToString(), "custom", StringComparison.OrdinalIgnoreCase);
            _txtCustomCmd.Enabled = isCustom;
            _txtCustomCmd.BackColor = isCustom ? BgInput : Color.FromArgb(18, 18, 22);
            _txtCustomCmd.ForeColor = isCustom ? TextLight : TextDim;
        }

        private void ApplyCurrentAppEdits()
        {
            if (_selectedAppIndex < 0 || _selectedAppIndex >= _workingConfig.Apps.Count) return;
            var app = _workingConfig.Apps[_selectedAppIndex];

            string newName = _txtName.Text.Trim();
            if (!string.IsNullOrEmpty(newName)) app.DisplayName = newName;
            string safeName = string.IsNullOrWhiteSpace(app.DisplayName) ? "App" : app.DisplayName;
            app.DisplayName = safeName;

            string badge = _txtBadge.Text.Trim();
            app.ShortBadge = string.IsNullOrEmpty(badge)
                ? TextHelpers.FirstGrapheme(safeName, "?").ToUpperInvariant()
                : badge.ToUpperInvariant();

            string hex = _txtColor.Text.Trim();
            app.AccentHex = (IconRenderer.ParseHexColor(hex, Color.Transparent) != Color.Transparent) ? hex : "#38BDF8";
            int sIdx = _cmbIconStyle.SelectedIndex;
            app.BrandIcon = (sIdx >= 0 && sIdx < IconStyleValues.Length) ? IconStyleValues[sIdx] : "appicon";
            app.ProcessNames = SplitCsv(_txtProcesses.Text);
            app.PathKeywords = SplitCsv(_txtPaths.Text);
            app.DashboardUrl = _txtDashboard.Text.Trim();
            app.CustomQuotaCommand = _txtCustomCmd.Text.Trim();
            app.QuotaProvider = (_cmbProvider.SelectedItem ?? "none").ToString();
            app.ShowOwnTrayIcon = _chkOwnTray.Checked;
            app.StickyMute = _chkAppSticky.Checked;
            _lstApps.Invalidate();
        }

        private bool ValidateAndApplyCurrentAppEdits()
        {
            if (_selectedAppIndex < 0 || _selectedAppIndex >= _workingConfig.Apps.Count) return true;

            if (string.IsNullOrWhiteSpace(_txtName.Text))
            {
                _lblValidation.Text = L.T("Please enter a display name.", "Bitte einen Anzeigenamen eingeben.");
                _txtName.Focus();
                return false;
            }
            if (IconRenderer.ParseHexColor(_txtColor.Text.Trim(), Color.Transparent) == Color.Transparent)
            {
                _lblValidation.Text = L.T("Invalid hex color (e.g. #5B8DEF).", "Ungültige Hex-Farbe (z.B. #5B8DEF).");
                _txtColor.Focus();
                return false;
            }
            string url = (_txtDashboard.Text ?? "").Trim();
            if (!string.IsNullOrEmpty(url))
            {
                Uri u;
                if (!Uri.TryCreate(url, UriKind.Absolute, out u) || u.Scheme != Uri.UriSchemeHttps)
                {
                    _lblValidation.Text = L.T("Usage URL must start with https://", "Usage-URL muss mit https:// beginnen.");
                    _txtDashboard.Focus();
                    return false;
                }
            }
            if (SplitCsv(_txtProcesses.Text).Count == 0 && SplitCsv(_txtPaths.Text).Count == 0)
            {
                _lblValidation.Text = L.T("At least one process name or path filter is required.", "Mindestens ein Prozessname oder Pfad-Filter erforderlich.");
                _txtProcesses.Focus();
                return false;
            }

            _lblValidation.Text = "";
            ApplyCurrentAppEdits();
            return true;
        }

        private void OnAddPresetDropdownClick(object sender, EventArgs e)
        {
            ApplyCurrentAppEdits();
            var menu = new ContextMenuStrip();
            menu.Renderer = new DarkMenuRenderer();

            foreach (var preset in ConfigManager.CreateAppPresets())
            {
                var captured = preset;
                var item = new ToolStripMenuItem(preset.DisplayName + "  (" + string.Join(", ", preset.ProcessNames) + ")");
                item.Click += delegate { AddPresetProfile(captured); };
                menu.Items.Add(item);
            }

            menu.Items.Add(new ToolStripSeparator());
            var customItem = new ToolStripMenuItem(L.T("Create custom app...", "Eigene App erstellen..."));
            customItem.Click += delegate { AddBlankCustomApp(); };
            menu.Items.Add(customItem);

            menu.Closed += delegate
            {
                if (!IsDisposed && IsHandleCreated)
                {
                    try { BeginInvoke((Action)delegate { menu.Dispose(); }); } catch { }
                }
                else
                {
                    try { menu.Dispose(); } catch { }
                }
            };
            menu.Show(_btnAddPreset, new Point(0, _btnAddPreset.Height));
        }

        private void AddPresetProfile(TrackedAppProfile preset)
        {
            var copy = preset.DeepClone();
            copy.IsBuiltIn = false;
            bool exists = _workingConfig.Apps.Any(delegate(TrackedAppProfile a)
            {
                return string.Equals(a.Id, copy.Id, StringComparison.OrdinalIgnoreCase);
            });
            if (exists)
            {
                copy.Id = copy.Id + "_" + Guid.NewGuid().ToString("N").Substring(0, 4);
            }
            _workingConfig.Apps.Add(copy);
            RefreshAppsList(_workingConfig.Apps.Count - 1);
        }

        private void AddBlankCustomApp()
        {
            var created = new TrackedAppProfile
            {
                Id = "custom_" + Guid.NewGuid().ToString("N").Substring(0, 6),
                DisplayName = L.T("New App", "Neue App"),
                ShortBadge = "N",
                BrandIcon = "appicon",
                AccentHex = "#38BDF8",
                ProcessNames = new List<string> { "appname" },
                StickyMute = true,
                QuotaProvider = "none",
                IsBuiltIn = false
            };
            _workingConfig.Apps.Add(created);
            RefreshAppsList(_workingConfig.Apps.Count - 1);
            _txtName.Focus();
            _txtName.SelectAll();
        }

        private void OnRemoveSelectedApp(object sender, EventArgs e)
        {
            if (_selectedAppIndex < 0 || _selectedAppIndex >= _workingConfig.Apps.Count) return;
            if (_workingConfig.Apps.Count <= 1) return;
            _workingConfig.Apps.RemoveAt(_selectedAppIndex);
            _selectedAppIndex = -1;
            RefreshAppsList(0);
        }

        private void OnResetDefaultsClick(object sender, EventArgs e)
        {
            var res = MessageBox.Show(this,
                L.T("Reset all custom apps & changes back to the 3 default profiles (Claude, Antigravity, Codex)?",
                    "Alle eigenen Apps & Änderungen auf die 3 Standard-Profile (Claude, Antigravity, Codex) zurücksetzen?"),
                L.T("Reset Defaults", "Defaults laden"),
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (res != DialogResult.Yes) return;

            _workingConfig.Apps = ConfigManager.CreateDefaultApps();
            _selectedAppIndex = -1;
            RefreshAppsList(0);
        }

        private void RefreshDiagnostics()
        {
            if (_txtDiag == null || IsDisposed) return;
            _txtDiag.Text = L.T("Scanning audio sessions & local providers...", "Scanne Audio-Sessions & Provider...");
            var appsCopy = _workingConfig.Apps.Select(delegate(TrackedAppProfile a) { return a.DeepClone(); }).ToList();
            bool anyMic = _workingConfig.CallMuteAnyMicApp;

            System.Threading.Tasks.Task.Run(delegate
            {
                string report = BuildDiagnosticsReport(appsCopy, anyMic);
                if (IsDisposed || !IsHandleCreated) return;
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        if (!IsDisposed && _txtDiag != null) _txtDiag.Text = report;
                    });
                }
                catch { }
            });
        }

        private string BuildDiagnosticsReport(List<TrackedAppProfile> appsCopy, bool anyMic)
        {
            var d = QuotaService.CollectDiagnostics(_audio);
            var lines = new List<string>();
            lines.Add("=== AIOVERSEER v" + UpdateService.CurrentAppVersion + " DIAGNOSTICS ===");
            lines.Add("Language:                " + L.CurrentCode + " (setting: " + (_workingConfig.Language ?? "auto") + ")");
            lines.Add("Antigravity CLI (agy):   " + d.AgyCliPath);
            lines.Add("Claude CLI:              " + (string.IsNullOrEmpty(d.ClaudeCliPath) ? L.NotFound : d.ClaudeCliPath));
            lines.Add("Claude Login:            " + (d.ClaudeLoginInfo ?? "Unknown"));
            lines.Add("Claude Code /usage:      " + (d.ClaudeUsageInfo ?? "Not checked yet"));
            lines.Add("Claude Desktop Usage:    " + (d.ClaudeDesktopUsageInfo ?? "Not found"));
            lines.Add("Claude Statusline:       " + (d.HasClaudeStatuslineBridge ? "Active" : "Inactive"));
            lines.Add("Claude Local Logs:       " + (d.HasClaudeLogs ? "Found" : "Not found"));
            lines.Add("Codex Auth JSON:         " + (d.HasCodexAuth ? "Found" : "Not found") + " (" + QuotaService.GetCodexAuthPath() + ")");
            lines.Add("Codex Session Logs:      " + (d.HasCodexSessions ? "Found" : "Not found") + " (" + QuotaService.GetCodexSessionsDir() + ")");
            lines.Add("");
            lines.Add(string.Format("=== WINDOWS AUDIO ({0} devices, {1} sessions) ===", d.ActiveDeviceCount, d.ActiveSessionCount));
            if (d.DetectedAudioSessions.Count == 0) lines.Add("(No active audio sessions detected)");
            else lines.AddRange(d.DetectedAudioSessions);

            if (_callFocus != null)
            {
                var snap = _callFocus.PollCallState(anyMic);
                lines.Add("");
                lines.Add("=== CALL AUTO-MUTE (MICROPHONE) ===");
                lines.Add("Status: " + (snap.IsInCall ? ("IN CALL (" + string.Join(", ", snap.ActiveCallApps) + ")") : "No active call"));
                lines.Add("Active Mic Processes: " + (snap.AllActiveMicProcesses.Count > 0 ? string.Join(", ", snap.AllActiveMicProcesses) : "(none)"));
            }

            if (_activity != null)
            {
                lines.Add("");
                lines.Add("=== AGENT STATUS & WINDOWS ===");
                lines.Add(_activity.FormatDiagnostics(appsCopy));
            }

            return string.Join(Environment.NewLine, lines);
        }

        private static List<string> SplitCsv(string raw)
        {
            return (raw ?? "")
                .Split(new char[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(delegate(string s) { return s.Trim(); })
                .Where(delegate(string s) { return !string.IsNullOrEmpty(s); })
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        // ====================================================================
        // FINTECH CARD & CONTROL BUILDERS
        // ====================================================================

        private void AddPageHeader(Control parent, string title, string subtitle, int x, int y, int width)
        {
            parent.Controls.Add(new Label
            {
                Text = title,
                UseMnemonic = false,
                Location = new Point(x, y),
                Size = new Size(width, Si(22)),
                ForeColor = TextLight,
                Font = new Font("Segoe UI Semibold", 11.2f, FontStyle.Regular)
            });
            parent.Controls.Add(new Label
            {
                Text = subtitle,
                UseMnemonic = false,
                Location = new Point(x, y + Si(23)),
                Size = new Size(width, Si(18)),
                ForeColor = TextDim,
                Font = new Font("Segoe UI", 8.1f, FontStyle.Regular)
            });
        }

        private Panel CreateFintechCard(int x, int y, int w, int h, int dividedRows)
        {
            var card = new DoubleBufferedPanel
            {
                Location = new Point(x, y),
                Size = new Size(w, h),
                BackColor = BgDark
            };
            card.Paint += delegate(object s, PaintEventArgs pe)
            {
                var g = pe.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var br = new SolidBrush(BgPanel))
                {
                    g.FillRectangle(br, 0, 0, card.Width, card.Height);
                }
                using (var topPen = new Pen(DividerHairline, 1f))
                {
                    g.DrawLine(topPen, 0, 0, card.Width, 0);
                    g.DrawLine(topPen, 0, card.Height - 1, card.Width, card.Height - 1);
                }
                if (dividedRows > 1)
                {
                    float rowStep = (float)card.Height / dividedRows;
                    using (var dPen = new Pen(DividerHairline, 1f))
                    {
                        for (int r = 1; r < dividedRows; r++)
                        {
                            float dy = (float)Math.Round(rowStep * r);
                            g.DrawLine(dPen, 0, dy, card.Width, dy);
                        }
                    }
                }
            };
            return card;
        }

        private ModernToggleSwitch AddCardToggleRow(Panel card, int rowIndex, int rowHeight, string title, string subtitle)
        {
            int y = rowIndex * rowHeight;
            int padX = Si(4);
            int swW = Si(38);
            int textW = card.Width - padX * 2 - swW - Si(8);

            var lblTitle = new Label
            {
                Text = title,
                UseMnemonic = false,
                Location = new Point(padX, y + Si(6)),
                Size = new Size(textW, Si(20)),
                BackColor = BgPanel,
                ForeColor = TextLight,
                Font = ObsidianChrome.CreateUiFont(9.4f, true),
                Cursor = Cursors.Hand
            };
            var lblSub = new Label
            {
                Text = subtitle,
                UseMnemonic = false,
                Location = new Point(padX, y + Si(26)),
                Size = new Size(textW, Si(18)),
                BackColor = BgPanel,
                ForeColor = TextDim,
                Font = ObsidianChrome.CreateUiFont(8.5f, false),
                Cursor = Cursors.Hand
            };

            var sw = new ModernToggleSwitch
            {
                Text = "",
                Location = new Point(card.Width - padX - swW, y + (rowHeight - Si(24)) / 2),
                Size = new Size(swW, Si(24)),
                BackColor = BgPanel,
                ForeColor = TextLight,
                OnColor = Accent,
                OnKnobColor = Color.FromArgb(250, 250, 250),
                SwitchOnRight = true,
                DpiScale = _scale,
                Font = Font
            };

            EventHandler clickRow = delegate
            {
                if (sw.Enabled) sw.Checked = !sw.Checked;
            };
            lblTitle.Click += clickRow;
            lblSub.Click += clickRow;

            sw.EnabledChanged += delegate
            {
                lblTitle.ForeColor = sw.Enabled ? TextLight : Color.FromArgb(84, 96, 118);
                lblSub.ForeColor = sw.Enabled ? TextDim : Color.FromArgb(62, 72, 90);
                lblTitle.Cursor = sw.Enabled ? Cursors.Hand : Cursors.Default;
                lblSub.Cursor = sw.Enabled ? Cursors.Hand : Cursors.Default;
            };

            card.Controls.Add(lblTitle);
            card.Controls.Add(lblSub);
            card.Controls.Add(sw);
            return sw;
        }

        private void AddCardMicroLabel(Control parent, string text, int x, int y, int width)
        {
            parent.Controls.Add(new Label
            {
                Text = text,
                UseMnemonic = false,
                Location = new Point(x, y),
                Size = new Size(width, Si(14)),
                BackColor = BgPanel,
                ForeColor = TextDim,
                Font = ObsidianChrome.CreateUiFont(8.1f, true)
            });
        }

        private void AddSectionHeader(Control parent, string text, int x, int y, int width)
        {
            parent.Controls.Add(new Label
            {
                Text = text,
                UseMnemonic = false,
                Location = new Point(x, y),
                Size = new Size(width, Si(16)),
                ForeColor = TextDim,
                Font = ObsidianChrome.CreateUiFont(8.2f, true)
            });
        }

        private ModernToggleSwitch AddToggle(Control parent, string text, int x, int y, int width, Color textColor)
        {
            var sw = new ModernToggleSwitch
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(width, Si(24)),
                BackColor = parent.BackColor == BgDark ? BgPanel : parent.BackColor,
                ForeColor = textColor,
                OnColor = Accent,
                OnKnobColor = Color.FromArgb(250, 250, 250),
                DpiScale = _scale,
                Font = Font
            };
            parent.Controls.Add(sw);
            return sw;
        }

        private void AddLabel(Control parent, string text, int x, int y, int width)
        {
            parent.Controls.Add(new Label
            {
                Text = text,
                UseMnemonic = false,
                Location = new Point(x, y),
                Size = new Size(width, Si(20)),
                BackColor = BgPanel,
                ForeColor = TextSub
            });
        }

        private TextBox CreateTextBox(int x, int y, int w)
        {
            return new TextBox
            {
                Location = new Point(x, y),
                Size = new Size(w, Si(23)),
                BackColor = BgInput,
                ForeColor = TextLight,
                BorderStyle = BorderStyle.FixedSingle
            };
        }

        private ObsidianDropdown CreateDarkCombo(int x, int y, int w, string[] items)
        {
            var dd = new ObsidianDropdown
            {
                Location = new Point(x, y),
                Size = new Size(w, Si(27)),
                BackdropColor = BgPanel,
                DpiScale = _scale,
                Font = new Font("Segoe UI", 8.5f)
            };
            dd.SetItems(items);
            return dd;
        }

        private class DarkComboBox : ComboBox
        {
            private const int WM_PAINT = 0x000F;

            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (m.Msg == WM_PAINT)
                {
                    using (var g = Graphics.FromHwnd(Handle))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        int btnW = SystemInformation.VerticalScrollBarWidth + 2;
                        var arrowRect = new Rectangle(Width - btnW - 1, 1, btnW, Height - 2);
                        using (var bg = new SolidBrush(Color.FromArgb(20, 20, 24)))
                        using (var sep = new Pen(BorderSubtle, 1f))
                        using (var border = new Pen(BorderSubtle, 1f))
                        using (var chevPen = new Pen(TextSub, 1.5f))
                        {
                            g.FillRectangle(bg, arrowRect);
                            g.DrawLine(sep, arrowRect.X, 1, arrowRect.X, Height - 2);
                            g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);

                            float cx = arrowRect.X + arrowRect.Width / 2f;
                            float cy = Height / 2f;
                            float sc = Math.Max(1.0f, g.DpiX / 96f);
                            chevPen.Width = 1.4f * sc;
                            chevPen.StartCap = LineCap.Round;
                            chevPen.EndCap = LineCap.Round;
                            g.DrawLine(chevPen, cx - 3.2f * sc, cy - 1.4f * sc, cx, cy + 1.8f * sc);
                            g.DrawLine(chevPen, cx, cy + 1.8f * sc, cx + 3.2f * sc, cy - 1.4f * sc);
                        }
                    }
                }
            }
        }

        private class DoubleBufferedPanel : Panel
        {
            public DoubleBufferedPanel()
            {
                DoubleBuffered = true;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            }
        }

        private class RoundedFintechButton : Button
        {
            private bool _hovered;
            public Color BorderColor = Color.Transparent;
            public Color CornerBackdrop = Color.Transparent;
            public float CornerRadius = 7f;

            public RoundedFintechButton()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                Cursor = Cursors.Hand;
                UseMnemonic = false;
            }

            public override void NotifyDefault(bool value) { base.NotifyDefault(false); }
            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; Invalidate(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                Color parentBg = CornerBackdrop.A > 0 ? CornerBackdrop : (Parent != null ? Parent.BackColor : BgDark);
                g.Clear(parentBg);

                Color fill = BackColor;
                if (!Enabled)
                {
                    fill = DisabledBg;
                }
                else if (_hovered)
                {
                    bool lightBtn = IconRenderer.GetRelativeLuminance(BackColor) > 0.6;
                    fill = lightBtn ? Color.FromArgb(226, 232, 240) : IconRenderer.Lighten(BackColor, 0.08f);
                }

                var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
                using (var p = IconRenderer.CreateRoundedRect(rect, CornerRadius))
                using (var br = new SolidBrush(fill))
                {
                    g.FillPath(br, p);
                    Color bCol = Enabled ? BorderColor : BorderSubtle;
                    if (bCol.A > 0)
                    {
                        using (var pen = new Pen(bCol, 1f))
                        {
                            g.DrawPath(pen, p);
                        }
                    }
                }
                ObsidianChrome.DrawCrispText(g, Text, Font, rect, Enabled ? ForeColor : TextDim,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            }
        }

        private Button CreateRoundedButton(string text, Color bg, Color fg, Color border, int w, int h, bool semibold)
        {
            return new RoundedFintechButton
            {
                Text = text,
                Size = new Size(w, h),
                BackColor = bg,
                ForeColor = fg,
                BorderColor = border,
                CornerRadius = Si(7),
                Font = ObsidianChrome.CreateUiFont(9.0f, semibold)
            };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _toolTip != null) _toolTip.Dispose();
            base.Dispose(disposing);
        }
    }
}
