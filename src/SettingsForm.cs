using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AgentMute
{
    public class ModernToggleSwitch : Control
    {
        private bool _checked;
        private bool _hovered;
        private float _scale = 1.0f;
        private Color _onColor = Color.FromArgb(99, 102, 241);
        private Color _offTrackColor = Color.FromArgb(34, 40, 56);
        private Color _offBorderColor = Color.FromArgb(66, 76, 98);
        private Color _disabledTextColor = Color.FromArgb(92, 104, 124);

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
            ForeColor = Color.FromArgb(241, 245, 249);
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
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float s = _scale;
            float trackW = 34f * s;
            float trackH = 18f * s;
            float trackX = 1f * s;
            float trackY = (Height - trackH) / 2f;
            var trackRect = new RectangleF(trackX, trackY, trackW, trackH);

            Color trackFill;
            Color trackBorder;
            Color knobColor;

            if (!Enabled)
            {
                trackFill = _checked ? Color.FromArgb(52, 56, 98) : Color.FromArgb(24, 28, 38);
                trackBorder = Color.FromArgb(46, 52, 68);
                knobColor = Color.FromArgb(100, 112, 132);
            }
            else if (_checked)
            {
                trackFill = _hovered ? ControlPaint.Light(_onColor, 0.12f) : _onColor;
                trackBorder = trackFill;
                knobColor = Color.White;
            }
            else
            {
                trackFill = _hovered ? Color.FromArgb(44, 52, 72) : _offTrackColor;
                trackBorder = _hovered ? Color.FromArgb(88, 102, 130) : _offBorderColor;
                knobColor = _hovered ? Color.FromArgb(210, 222, 238) : Color.FromArgb(164, 178, 198);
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
                using (var focusPen = new Pen(Color.FromArgb(140, _onColor), 1.2f * s))
                {
                    g.DrawPath(focusPen, focusPath);
                }
            }

            float knobPad = 3f * s;
            float knobDia = trackH - knobPad * 2f;
            float knobX = _checked ? (trackRect.Right - knobPad - knobDia) : (trackRect.X + knobPad);
            float knobY = trackRect.Y + knobPad;
            using (var knobBr = new SolidBrush(knobColor))
            {
                g.FillEllipse(knobBr, knobX, knobY, knobDia, knobDia);
            }

            if (!string.IsNullOrEmpty(Text))
            {
                float textX = trackRect.Right + 10f * s;
                var textRect = new RectangleF(textX, 0f, Math.Max(10f, Width - textX), Height);
                using (var txtBr = new SolidBrush(Enabled ? ForeColor : _disabledTextColor))
                using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                {
                    g.DrawString(Text, Font, txtBr, textRect, sf);
                }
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

        private static readonly Color BgDark = Color.FromArgb(18, 21, 28);
        private static readonly Color BgPanel = Color.FromArgb(25, 29, 40);
        private static readonly Color BgInput = Color.FromArgb(14, 17, 24);
        private static readonly Color BgHover = Color.FromArgb(38, 44, 60);
        private static readonly Color BorderSubtle = Color.FromArgb(46, 54, 72);
        private static readonly Color TextLight = Color.FromArgb(241, 245, 249);
        private static readonly Color TextSub = Color.FromArgb(148, 163, 184);
        private static readonly Color TextDim = Color.FromArgb(100, 116, 139);
        private static readonly Color Accent = Color.FromArgb(99, 102, 241);
        private static readonly Color AccentSel = Color.FromArgb(45, 49, 86);
        private static readonly Color GreenOk = Color.FromArgb(16, 185, 129);
        private static readonly Color DangerRed = Color.FromArgb(185, 48, 56);
        private static readonly Color DisabledBg = Color.FromArgb(34, 38, 50);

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

        private readonly List<Button> _tabButtons = new List<Button>();
        private readonly List<Panel> _tabPages = new List<Panel>();
        private int _activeTabIndex;

        // General controls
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
        private ComboBox _cmbLanguage;
        private ComboBox _cmbRefreshMins;
        private ComboBox _cmbHotkey;
        private Button _btnCheckUpdate;
        private Label _lblUpdateStatus;
        private Button _btnResetStripPos;

        // Apps tab controls
        private ListBox _lstApps;
        private TextBox _txtName;
        private TextBox _txtBadge;
        private TextBox _txtColor;
        private Panel _pnlColorSwatch;
        private ComboBox _cmbIconStyle;
        private TextBox _txtProcesses;
        private TextBox _txtPaths;
        private TextBox _txtDashboard;
        private ComboBox _cmbProvider;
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

            Text = L.T("AgentMute — Settings", "AgentMute — Einstellungen");
            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            int targetW = Math.Min(Si(680), Math.Max(Si(540), wa.Width - Si(24)));
            int targetH = Math.Min(Si(616), Math.Max(Si(440), wa.Height - Si(44)));
            ClientSize = new Size(targetW, targetH);
            MinimumSize = new Size(targetW, targetH);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = BgDark;
            ForeColor = TextLight;
            Font = new Font("Segoe UI", 9.0f, FontStyle.Regular);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;

            BuildUi();
            LoadValues();
            SwitchTab(0);
        }

        private int Si(float px) { return (int)Math.Round(px * _scale); }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int dark = 1;
                DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
                int round = DWMWCP_ROUND;
                DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
            }
            catch { }
            ApplyDarkSubControlThemes();
        }

        private void ApplyDarkSubControlThemes()
        {
            TrySetDarkTheme(_lstApps, "DarkMode_Explorer");
            TrySetDarkTheme(_txtDiag, "DarkMode_Explorer");
            TrySetDarkTheme(_cmbLanguage, "DarkMode_CFD");
            TrySetDarkTheme(_cmbRefreshMins, "DarkMode_CFD");
            TrySetDarkTheme(_cmbHotkey, "DarkMode_CFD");
            TrySetDarkTheme(_cmbProvider, "DarkMode_CFD");
            TrySetDarkTheme(_cmbIconStyle, "DarkMode_CFD");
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
            var tabBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = Si(44),
                BackColor = BgPanel,
                Padding = new Padding(Si(14), Si(8), Si(14), 0)
            };
            tabBar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var pen = new Pen(BorderSubtle, 1f))
                {
                    e.Graphics.DrawLine(pen, 0, tabBar.Height - 1, tabBar.Width, tabBar.Height - 1);
                }
            };

            string[] tabTitles = new string[]
            {
                L.T("General", "Allgemein"),
                L.T("Apps & Matching", "Apps & Matching"),
                L.T("Diagnostics & Audio", "Diagnose & Audio")
            };
            int tx = Si(14);
            for (int i = 0; i < tabTitles.Length; i++)
            {
                int capturedIdx = i;
                int btnW = i == 0 ? Si(108) : (i == 1 ? Si(148) : Si(166));
                var tBtn = new FlatDarkButton
                {
                    Text = tabTitles[i],
                    UseMnemonic = false,
                    Location = new Point(tx, Si(6)),
                    Size = new Size(btnW, Si(36)),
                    FlatStyle = FlatStyle.Flat,
                    BackColor = BgPanel,
                    ForeColor = TextSub,
                    Cursor = Cursors.Hand,
                    Font = new Font("Segoe UI Semibold", 9.0f, FontStyle.Regular)
                };
                tBtn.FlatAppearance.BorderSize = 0;
                tBtn.FlatAppearance.MouseOverBackColor = BgHover;
                tBtn.Paint += delegate(object s, PaintEventArgs pe)
                {
                    if (_activeTabIndex == capturedIdx)
                    {
                        using (var br = new SolidBrush(Accent))
                        {
                            pe.Graphics.FillRectangle(br, Si(6), tBtn.Height - Si(3), tBtn.Width - Si(12), Si(3));
                        }
                    }
                };
                tBtn.Click += delegate { SwitchTab(capturedIdx); };
                tabBar.Controls.Add(tBtn);
                _tabButtons.Add(tBtn);
                tx += btnW + Si(4);
            }

            var lblVer = new Label
            {
                Text = "v" + UpdateService.CurrentAppVersion,
                UseMnemonic = false,
                ForeColor = TextDim,
                AutoSize = false,
                Size = new Size(Si(64), Si(24)),
                Location = new Point(Si(604), Si(10)),
                TextAlign = ContentAlignment.MiddleRight,
                Font = new Font("Segoe UI Semibold", 8.2f, FontStyle.Regular)
            };
            tabBar.Controls.Add(lblVer);

            var bottomBar = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = Si(54),
                BackColor = BgPanel,
                Padding = new Padding(Si(14), Si(10), Si(14), Si(10))
            };
            bottomBar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var pen = new Pen(BorderSubtle, 1f))
                {
                    e.Graphics.DrawLine(pen, 0, 0, bottomBar.Width, 0);
                }
            };

            var btnSave = CreateStyledButton(L.Save, Accent, Color.White, Si(106), Si(32));
            btnSave.Dock = DockStyle.Right;
            btnSave.Click += OnSaveClick;

            var spacer = new Panel { Dock = DockStyle.Right, Width = Si(8) };

            var btnCancel = CreateStyledButton(L.Cancel, Color.FromArgb(44, 51, 68), TextLight, Si(96), Si(32));
            btnCancel.Dock = DockStyle.Right;
            btnCancel.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };

            var spacer2 = new Panel { Dock = DockStyle.Right, Width = Si(8) };

            var btnSupport = CreateStyledButton(L.T("♥ Ko-fi", "♥ Ko-fi"), Color.FromArgb(36, 40, 54), Color.FromArgb(244, 114, 182), Si(78), Si(32));
            btnSupport.Dock = DockStyle.Right;
            btnSupport.Font = new Font("Segoe UI Semibold", 8.2f);
            _toolTip.SetToolTip(btnSupport, L.T("Support AgentMute development on Ko-fi", "AgentMute auf Ko-fi unterstützen"));
            btnSupport.Click += delegate
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(UpdateService.SupportUrl) { UseShellExecute = true });
                }
                catch { }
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
                Font = new Font("Segoe UI", 7.9f)
            };

            bottomBar.Controls.Add(lblHint);
            bottomBar.Controls.Add(btnSupport);
            bottomBar.Controls.Add(spacer2);
            bottomBar.Controls.Add(btnCancel);
            bottomBar.Controls.Add(spacer);
            bottomBar.Controls.Add(btnSave);

            AcceptButton = btnSave;
            CancelButton = btnCancel;

            var contentHost = new Panel { Dock = DockStyle.Fill, BackColor = BgDark };
            var pageGeneral = new Panel { Dock = DockStyle.Fill, BackColor = BgDark, AutoScroll = true };
            var pageApps = new Panel { Dock = DockStyle.Fill, BackColor = BgDark, AutoScroll = true };
            var pageDiag = new Panel { Dock = DockStyle.Fill, BackColor = BgDark };

            BuildGeneralTab(pageGeneral);
            BuildAppsTab(pageApps);
            BuildDiagTab(pageDiag);

            _tabPages.Add(pageGeneral);
            _tabPages.Add(pageApps);
            _tabPages.Add(pageDiag);

            contentHost.Controls.Add(pageGeneral);
            contentHost.Controls.Add(pageApps);
            contentHost.Controls.Add(pageDiag);

            Controls.Add(contentHost);
            Controls.Add(tabBar);
            Controls.Add(bottomBar);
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
                _tabButtons[i].ForeColor = (i == index) ? TextLight : TextSub;
                _tabButtons[i].BackColor = (i == index) ? Color.FromArgb(30, 35, 48) : BgPanel;
                _tabButtons[i].Invalidate();
            }

            if (index == 2)
            {
                RefreshDiagnostics();
            }
        }

        private void BuildGeneralTab(Panel page)
        {
            int x = Si(20);
            int y = Si(12);
            int fullW = Si(634);

            // Section 1: Taskbar & Startup
            AddSectionHeader(page, L.T("TASKBAR & AUTOSTART", "TASKLEISTE & AUTOSTART"), x, y, fullW); y += Si(20);
            _chkStartup = AddToggle(page, L.T("Autostart: Launch AgentMute with Windows (minimized in tray)", "Autostart: AgentMute automatisch mit Windows starten (im Hintergrund)"), x, y, fullW, TextLight); y += Si(26);
            _chkTaskbarStrip = AddToggle(page, L.T("Show permanent transparent control strip in Windows 11 taskbar", "Transparente AI-Leiste permanent in der Windows-11-Taskleiste anzeigen"), x, y, fullW, TextLight); y += Si(30);

            // Section 2: Call Auto-Mute & Live Agent Status
            AddSectionHeader(page, L.T("CALL AUTO-MUTE & AGENT ACTIVITY", "CALL-AUTO-MUTE & AGENT-STATUS"), x, y, fullW); y += Si(20);
            _chkCallAutoMute = AddToggle(page, L.T("Call Auto-Mute: Silence AI apps during Discord / Teams / Zoom / OBS / Meet calls", "Call-Auto-Mute: AI-Apps bei Discord / Teams / Zoom / OBS / Meet automatisch stumm"), x, y, fullW, TextLight); y += Si(24);
            _chkCallAnyMic = AddToggle(page, L.T("Auto-mute whenever ANY app uses the microphone", "Bei JEDER aktiven Mikrofon-App automatisch muten"), x + Si(26), y, fullW - Si(26), TextSub);
            _chkCallAutoMute.CheckedChanged += delegate { _chkCallAnyMic.Enabled = _chkCallAutoMute.Checked; };
            y += Si(26);

            _chkAgentStatus = AddToggle(page, L.T("Live agent activity dot (working / done) + 1-click focus jump on bars", "Live Agent-Statuspunkt (arbeitet / fertig) + 1-Klick Fenster-Sprung auf Balken"), x, y, fullW, TextLight); y += Si(24);
            _chkDoneChime = AddToggle(page, L.T("Play subtle chime when a background agent finishes", "Dezenten Fertig-Ton abspielen, wenn ein Hintergrund-Agent fertig ist"), x + Si(26), y, fullW - Si(26), TextSub);
            _chkAgentStatus.CheckedChanged += delegate { _chkDoneChime.Enabled = _chkAgentStatus.Checked; };
            y += Si(30);

            // Section 3: Audio & Quota Sync
            AddSectionHeader(page, L.T("AUDIO & OPTIONAL LIVE QUOTA SYNC", "AUDIO & OPTIONALE LIVE-QUOTA"), x, y, fullW); y += Si(20);
            _chkStickyMute = AddToggle(page, L.T("Sticky Mute: Keep muted apps silenced across restarts & new sessions", "Auto-Stumm (Sticky Mute): Gemutete Apps nach Neustart sofort stumm halten"), x, y, fullW, TextLight); y += Si(26);
            _chkLiveQuota = AddToggle(page, L.T("Enable optional cloud quota sync (best-effort · Claude / Codex / Antigravity)", "Optionale Live-Quota-Abfrage aktivieren (best-effort · Claude / Codex / Antigravity)"), x, y, fullW, TextLight); y += Si(26);
            _chkOtherApps = AddToggle(page, L.T("Show 'Other Windows Audio Apps' section in flyout mixer", "Bereich 'Weitere Windows Audio-Apps' im Flyout anzeigen"), x, y, fullW, TextLight); y += Si(26);
            _chkAllowCustomCmd = AddToggle(page, L.T("Allow custom shell commands for user-defined quota providers (advanced)", "Eigene Shell-Befehle für Custom-Quota-Quellen erlauben (erweitert)"), x, y, fullW, TextSub); y += Si(32);

            // Section 4: Language, Hotkey & Refresh
            AddSectionHeader(page, L.T("LANGUAGE, HOTKEY & TOOLS", "SPRACHE, HOTKEY & WERKZEUGE"), x, y, fullW); y += Si(22);

            AddLabel(page, L.T("Language:", "Sprache:"), x, y + Si(4), Si(70));
            _cmbLanguage = CreateDarkCombo(x + Si(72), y, Si(132), new string[] { L.T("Auto (System)", "Auto (System)"), "English", "Deutsch" });
            page.Controls.Add(_cmbLanguage);

            AddLabel(page, L.T("Refresh:", "Intervall:"), x + Si(214), y + Si(4), Si(62));
            _cmbRefreshMins = CreateDarkCombo(x + Si(278), y, Si(112), new string[]
            {
                L.T("3 min", "3 Min."), L.T("5 min", "5 Min."), L.T("10 min", "10 Min."), L.T("15 min", "15 Min."), L.T("30 min", "30 Min.")
            });
            page.Controls.Add(_cmbRefreshMins);

            AddLabel(page, L.T("Hotkey:", "Hotkey:"), x + Si(400), y + Si(4), Si(56));
            _cmbHotkey = CreateDarkCombo(x + Si(458), y, Si(176), new string[] { "Ctrl+Alt+M", "Ctrl+Shift+M", "Alt+Shift+M", "Ctrl+Alt+F9", L.OffWord });
            page.Controls.Add(_cmbHotkey);
            y += Si(36);

            // Action Buttons Row 1: Strip Reset, Setup Wizard, Export/Import
            _btnResetStripPos = CreateStyledButton(L.T("Reset Strip Position", "Position zurücksetzen"), Color.FromArgb(36, 42, 56), TextLight, Si(154), Si(28));
            _btnResetStripPos.Location = new Point(x, y);
            _btnResetStripPos.Font = new Font("Segoe UI", 8.2f);
            _btnResetStripPos.Click += delegate
            {
                _workingConfig.TaskbarStripOffsetX = 0;
                _btnResetStripPos.Text = L.T("Position Reset ✓", "Zurückgesetzt ✓");
                _btnResetStripPos.ForeColor = GreenOk;
            };
            page.Controls.Add(_btnResetStripPos);

            var btnWizard = CreateStyledButton(L.T("Setup & Providers", "Setup & Provider"), Color.FromArgb(36, 42, 56), TextLight, Si(140), Si(28));
            btnWizard.Location = new Point(x + Si(162), y);
            btnWizard.Font = new Font("Segoe UI", 8.2f);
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
            page.Controls.Add(btnWizard);

            var btnExport = CreateStyledButton(L.T("Export Config", "Exportieren"), Color.FromArgb(36, 42, 56), TextLight, Si(102), Si(28));
            btnExport.Location = new Point(x + Si(310), y);
            btnExport.Font = new Font("Segoe UI", 8.2f);
            btnExport.Click += OnExportConfigClick;
            page.Controls.Add(btnExport);

            var btnImport = CreateStyledButton(L.T("Import Config", "Importieren"), Color.FromArgb(36, 42, 56), TextLight, Si(102), Si(28));
            btnImport.Location = new Point(x + Si(420), y);
            btnImport.Font = new Font("Segoe UI", 8.2f);
            btnImport.Click += OnImportConfigClick;
            page.Controls.Add(btnImport);

            _btnCheckUpdate = CreateStyledButton(L.T("Check Updates", "Updates"), Color.FromArgb(44, 51, 68), TextLight, Si(104), Si(28));
            _btnCheckUpdate.Location = new Point(x + Si(530), y);
            _btnCheckUpdate.Font = new Font("Segoe UI", 8.2f);
            _btnCheckUpdate.Click += OnCheckUpdatesClick;
            page.Controls.Add(_btnCheckUpdate);
            y += Si(34);

            // Compact Update Status & Quick Tips Strip
            _lblUpdateStatus = new Label
            {
                Location = new Point(x, y),
                Size = new Size(fullW, Si(36)),
                BackColor = BgPanel,
                ForeColor = TextSub,
                Padding = new Padding(Si(10), Si(4), Si(10), Si(4)),
                UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 8.0f),
                Text = L.T(
                    "Strip controls: Left (Icon+Speaker) = Mute/Unmute · Right (5H/7D Bars) = Focus window · Alt+Drag = Move horizontally.",
                    "Taskleiste: Links (Icon+Speaker) = Stumm/An · Rechts (5H/7D Balken) = Fenster öffnen · Alt+Ziehen = Horizontal verschieben.")
            };
            _lblUpdateStatus.Paint += delegate(object s, PaintEventArgs pe)
            {
                using (var pen = new Pen(BorderSubtle, 1f))
                {
                    pe.Graphics.DrawRectangle(pen, 0, 0, _lblUpdateStatus.Width - 1, _lblUpdateStatus.Height - 1);
                }
            };
            page.Controls.Add(_lblUpdateStatus);
            y += Si(48);
        }

        private void OnExportConfigClick(object sender, EventArgs e)
        {
            ApplyCurrentAppEdits();
            SaveGeneralValues();
            using (var sfd = new SaveFileDialog
            {
                Filter = "JSON (*.json)|*.json",
                FileName = "agentmute-config.json",
                Title = L.T("Export AgentMute Configuration", "AgentMute-Konfiguration exportieren")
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
                Title = L.T("Import AgentMute Configuration", "AgentMute-Konfiguration importieren")
            })
            {
                if (ofd.ShowDialog(this) == DialogResult.OK)
                {
                    var imported = ConfigManager.ImportFromFile(ofd.FileName);
                    if (imported == null)
                    {
                        MessageBox.Show(this,
                            L.T("Could not parse the selected configuration file.", "Die ausgewählte Konfigurationsdatei konnte nicht gelesen werden."),
                            "AgentMute", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    _workingConfig = imported;
                    _selectedAppIndex = -1;
                    LoadValues();
                    _lblUpdateStatus.ForeColor = GreenOk;
                    _lblUpdateStatus.Text = L.T("Configuration imported — click Save to apply.", "Konfiguration importiert — zum Übernehmen auf Speichern klicken.");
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
                    _lblUpdateStatus.Text = L.F("AgentMute v{0} installed — no remote release feed reachable right now.", "AgentMute v{0} installiert — aktuell kein Update-Feed erreichbar.", UpdateService.CurrentAppVersion);
                }
                else if (res.UpdateAvailable)
                {
                    _lblUpdateStatus.ForeColor = GreenOk;
                    _lblUpdateStatus.Text = L.F("Update v{0} available!", "Update v{0} verfügbar!", res.LatestVersion);
                    if (!string.IsNullOrEmpty(res.ReleaseUrl))
                    {
                        var ask = MessageBox.Show(this,
                            L.F("AgentMute v{0} is available.\n\nOpen the download page in your browser?", "AgentMute v{0} ist verfügbar.\n\nDownload-Seite jetzt im Browser öffnen?", res.LatestVersion),
                            "AgentMute Update", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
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
                    _lblUpdateStatus.ForeColor = Color.FromArgb(248, 113, 113);
                    _lblUpdateStatus.Text = L.T("Update check failed (offline).", "Update-Prüfung fehlgeschlagen (offline).");
                }
            }
            finally
            {
                if (!IsDisposed) _btnCheckUpdate.Enabled = true;
            }
        }

        private void BuildAppsTab(Panel page)
        {
            int leftX = Si(16);
            int topY = Si(14);
            int listW = Si(186);
            int listH = Si(340);

            _lstApps = new ListBox
            {
                Location = new Point(leftX, topY),
                Size = new Size(listW, listH),
                BackColor = BgInput,
                ForeColor = TextLight,
                BorderStyle = BorderStyle.FixedSingle,
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = Si(32)
            };
            _lstApps.DrawItem += OnDrawAppListItem;
            _lstApps.SelectedIndexChanged += OnAppSelectionChanged;
            page.Controls.Add(_lstApps);

            int btnY = topY + listH + Si(8);
            _btnAddPreset = CreateStyledButton(L.T("+ Preset ▾", "+ Preset ▾"), Color.FromArgb(16, 138, 98), Color.White, Si(94), Si(28));
            _btnAddPreset.Location = new Point(leftX, btnY);
            _btnAddPreset.Click += OnAddPresetDropdownClick;
            page.Controls.Add(_btnAddPreset);

            _btnRemoveApp = CreateStyledButton(L.T("Remove", "Entfernen"), DangerRed, Color.White, Si(86), Si(28));
            _btnRemoveApp.Location = new Point(leftX + Si(100), btnY);
            AttachDarkDisabledPaint(_btnRemoveApp);
            _btnRemoveApp.Click += OnRemoveSelectedApp;
            page.Controls.Add(_btnRemoveApp);

            _btnMoveUp = CreateStyledButton(L.T("↑ Up", "↑ Hoch"), Color.FromArgb(36, 42, 56), TextLight, Si(90), Si(26));
            _btnMoveUp.Location = new Point(leftX, btnY + Si(34));
            _btnMoveUp.Font = new Font("Segoe UI", 8.2f);
            AttachDarkDisabledPaint(_btnMoveUp);
            _btnMoveUp.Click += delegate { MoveSelectedApp(-1); };
            page.Controls.Add(_btnMoveUp);

            _btnMoveDown = CreateStyledButton(L.T("↓ Down", "↓ Runter"), Color.FromArgb(36, 42, 56), TextLight, Si(90), Si(26));
            _btnMoveDown.Location = new Point(leftX + Si(96), btnY + Si(34));
            _btnMoveDown.Font = new Font("Segoe UI", 8.2f);
            AttachDarkDisabledPaint(_btnMoveDown);
            _btnMoveDown.Click += delegate { MoveSelectedApp(1); };
            page.Controls.Add(_btnMoveDown);

            var btnReset = CreateStyledButton(L.T("Reset to Defaults", "Defaults laden"), Color.FromArgb(36, 42, 56), TextSub, listW, Si(26));
            btnReset.Location = new Point(leftX, btnY + Si(66));
            btnReset.Font = new Font("Segoe UI", 8.2f);
            btnReset.Click += OnResetDefaultsClick;
            page.Controls.Add(btnReset);

            int rx = leftX + listW + Si(18);
            int lblW = Si(126);
            int fieldX = rx + lblW;
            int fullFieldW = Si(664) - fieldX;
            int y = topY;

            // Row 1: Name + Short Badge
            int badgeW = Si(48);
            int badgeLblW = Si(50);
            int nameW = fullFieldW - badgeW - badgeLblW - Si(14);
            AddLabel(page, L.T("Display Name:", "Anzeigename:"), rx, y + Si(4), lblW);
            _txtName = CreateTextBox(fieldX, y, nameW);
            _txtName.TextChanged += OnLiveAppFieldChanged;
            page.Controls.Add(_txtName);

            AddLabel(page, L.T("Badge:", "Kürzel:"), fieldX + nameW + Si(10), y + Si(4), badgeLblW);
            _txtBadge = CreateTextBox(fieldX + fullFieldW - badgeW, y, badgeW);
            _txtBadge.MaxLength = 2;
            _txtBadge.TextChanged += OnLiveAppFieldChanged;
            page.Controls.Add(_txtBadge);
            y += Si(34);

            // Row 2: Accent Color + Clickable Color Picker Swatch + Icon Style
            int styleW = Si(116);
            int styleLblW = Si(44);
            int swatchW = Si(24);
            int colorW = fullFieldW - styleW - styleLblW - swatchW - Si(20);
            AddLabel(page, L.T("Accent Color:", "Akzentfarbe:"), rx, y + Si(4), lblW);
            _txtColor = CreateTextBox(fieldX, y, colorW);
            _txtColor.TextChanged += delegate
            {
                UpdateColorSwatch();
                OnLiveAppFieldChanged(null, EventArgs.Empty);
            };
            page.Controls.Add(_txtColor);

            _pnlColorSwatch = new Panel
            {
                Location = new Point(fieldX + colorW + Si(6), y + Si(1)),
                Size = new Size(swatchW, Si(23)),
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
            page.Controls.Add(_pnlColorSwatch);

            AddLabel(page, L.T("Style:", "Icon:"), fieldX + fullFieldW - styleW - styleLblW - Si(4), y + Si(4), styleLblW);
            _cmbIconStyle = CreateDarkCombo(fieldX + fullFieldW - styleW, y, styleW, new string[]
            {
                L.T("App Icon (Auto)", "App-Icon (Auto)"),
                L.T("Monogram", "Monogramm"),
                L.T("Terminal >_", "Terminal >_")
            });
            _cmbIconStyle.SelectedIndexChanged += OnLiveAppFieldChanged;
            page.Controls.Add(_cmbIconStyle);
            y += Si(34);

            // Row 3: Quota Provider
            AddLabel(page, L.T("Quota Source:", "Quota-Quelle:"), rx, y + Si(4), lblW);
            _cmbProvider = CreateDarkCombo(fieldX, y, fullFieldW, new string[] { "claude", "antigravity", "codex", "custom", "none" });
            _cmbProvider.SelectedIndexChanged += delegate { UpdateCustomCmdEnabled(); };
            page.Controls.Add(_cmbProvider);
            y += Si(34);

            // Row 4: Process Names
            AddLabel(page, L.T("Processes (,):", "Prozessnamen (,):"), rx, y + Si(4), lblW);
            _txtProcesses = CreateTextBox(fieldX, y, fullFieldW);
            page.Controls.Add(_txtProcesses);
            y += Si(34);

            // Row 5: Path Filters
            AddLabel(page, L.T("Path Filter (,):", "Pfad-Filter (,):"), rx, y + Si(4), lblW);
            _txtPaths = CreateTextBox(fieldX, y, fullFieldW);
            page.Controls.Add(_txtPaths);
            y += Si(34);

            // Row 6: Dashboard URL
            AddLabel(page, L.T("Usage URL:", "Usage-URL:"), rx, y + Si(4), lblW);
            _txtDashboard = CreateTextBox(fieldX, y, fullFieldW);
            page.Controls.Add(_txtDashboard);
            y += Si(34);

            // Row 7: Custom Quota Command
            AddLabel(page, L.T("Custom Quota Cmd:", "Custom Quota Cmd:"), rx, y + Si(4), lblW);
            _txtCustomCmd = CreateTextBox(fieldX, y, fullFieldW);
            _toolTip.SetToolTip(_txtCustomCmd, L.T(
                "Outputs JSON: {\"used_percent\":42,\"secondary\":15,\"label\":\"5h\"}\nRequires 'Allow custom shell commands' enabled on General tab.",
                "Ausgabe als JSON: {\"used_percent\":42,\"secondary\":15,\"label\":\"5h\"}\nBenötigt 'Eigene Shell-Befehle erlauben' im Tab Allgemein."));
            page.Controls.Add(_txtCustomCmd);
            y += Si(38);

            _chkOwnTray = AddToggle(page, L.T("Show separate 1-click mute icon in system tray", "Eigenes 1-Klick Sound-Icon im System-Tray anzeigen"), rx, y, fullFieldW + lblW, TextLight);
            _chkOwnTray.CheckedChanged += OnLiveAppFieldChanged;
            y += Si(30);

            _chkAppSticky = AddToggle(page, L.T("Sticky Mute enabled for this app", "Auto-Stumm (Sticky Mute) für diese App aktiv"), rx, y, fullFieldW + lblW, TextLight);
            y += Si(32);

            _lblValidation = new Label
            {
                Location = new Point(rx, y),
                Size = new Size(fullFieldW + lblW, Si(20)),
                ForeColor = Color.FromArgb(248, 113, 113),
                Font = new Font("Segoe UI Semibold", 8.2f, FontStyle.Regular),
                Text = ""
            };
            page.Controls.Add(_lblValidation);
            y += Si(22);

            var lblTip = new Label
            {
                Location = new Point(rx, y),
                Size = new Size(fullFieldW + lblW, Si(64)),
                ForeColor = TextSub,
                UseMnemonic = false,
                Font = new Font("Segoe UI", 8.0f),
                Text = L.T(
                    "List order on the left controls the taskbar strip order (up to 5 apps shown). Enter process names without .exe (e.g. claude, cursor, codex).",
                    "Die Reihenfolge links bestimmt die Reihenfolge in der Taskleiste (max. 5 Apps sichtbar). Prozessnamen ohne .exe angeben (z.B. claude, cursor, codex).")
            };
            page.Controls.Add(lblTip);
        }

        private void BuildDiagTab(Panel page)
        {
            int pad = Si(16);
            var btnRefreshDiag = CreateStyledButton(L.T("Rescan", "Neu scannen"), Accent, Color.White, Si(110), Si(30));
            btnRefreshDiag.Location = new Point(pad, Si(14));
            btnRefreshDiag.Click += delegate { RefreshDiagnostics(); };
            page.Controls.Add(btnRefreshDiag);

            var btnCopyDiag = CreateStyledButton(L.T("Copy Diagnostics", "Diagnose kopieren"), Color.FromArgb(44, 51, 68), TextLight, Si(144), Si(30));
            btnCopyDiag.Location = new Point(pad + Si(118), Si(14));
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

            var btnOpenData = CreateStyledButton(L.T("Open Data Folder", "Datenordner öffnen"), Color.FromArgb(44, 51, 68), TextLight, Si(146), Si(30));
            btnOpenData.Location = new Point(pad + Si(270), Si(14));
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

            var btnCopyStatusline = CreateStyledButton(L.T("Connect Claude Statusline", "Claude Statusline verbinden"), Color.FromArgb(42, 54, 82), TextLight, Si(206), Si(30));
            btnCopyStatusline.Location = new Point(pad + Si(424), Si(14));
            btnCopyStatusline.Font = new Font("Segoe UI", 8.1f);
            btnCopyStatusline.Click += delegate
            {
                try
                {
                    var ask = MessageBox.Show(this,
                        L.T("Add AgentMute's statusLine hook to ~/.claude/settings.json?\n\nClaude Code (Desktop & CLI) will then push live 5h/7d % automatically on every turn — zero token expiry and zero rate limits.",
                            "AgentMute-Statusline in ~/.claude/settings.json eintragen?\n\nClaude Code (Desktop & CLI) sendet dann ab jedem Turn automatisch echte Live-5h/7d-% — ohne Token-Ablauf und ohne Rate-Limits."),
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
                    MessageBox.Show(this, msg, "AgentMute", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                }
                catch { }
            };
            page.Controls.Add(btnCopyStatusline);

            _txtDiag = new TextBox
            {
                Location = new Point(pad, Si(54)),
                Size = new Size(Si(648), Si(442)),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                BackColor = BgInput,
                ForeColor = Color.FromArgb(203, 213, 225),
                Font = new Font("Consolas", 8.5f),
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
            _cmbLanguage.SelectedIndex = langIdx >= 0 ? langIdx : 0;

            int refIdx = Array.IndexOf(RefreshMinuteValues, _workingConfig.QuotaRefreshMinutes);
            _cmbRefreshMins.SelectedIndex = refIdx >= 0 ? refIdx : 1;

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

            int langIdx = _cmbLanguage.SelectedIndex;
            _workingConfig.Language = (langIdx >= 0 && langIdx < LanguageValues.Length) ? LanguageValues[langIdx] : "auto";

            int rIdx = _cmbRefreshMins.SelectedIndex;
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
            Color bg = selected ? AccentSel : BgInput;
            Color accent = IconRenderer.ParseHexColor(app.AccentHex, Accent);

            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bgBr = new SolidBrush(bg))
            {
                e.Graphics.FillRectangle(bgBr, e.Bounds);
            }
            if (selected)
            {
                using (var strip = new SolidBrush(Accent))
                {
                    e.Graphics.FillRectangle(strip, e.Bounds.X, e.Bounds.Y + Si(4), Si(3), e.Bounds.Height - Si(8));
                }
            }

            // Sleek trademark-safe monogram squircle badge
            int iconSize = Si(18);
            var iconRect = new RectangleF(e.Bounds.X + Si(8), e.Bounds.Y + (e.Bounds.Height - iconSize) / 2f, iconSize, iconSize);
            BrandIcons.DrawAppAvatar(e.Graphics, app, iconRect, accent, false, Si(5));

            int rightMargin = e.Bounds.Right - Si(6);
            if (app.ShowOwnTrayIcon)
            {
                int pillW = Si(38);
                int pillH = Si(16);
                var pillRect = new RectangleF(rightMargin - pillW, e.Bounds.Y + (e.Bounds.Height - pillH) / 2f, pillW, pillH);
                using (var pp = IconRenderer.CreateRoundedRect(pillRect, Si(4)))
                using (var pbg = new SolidBrush(Color.FromArgb(65, accent.R, accent.G, accent.B)))
                using (var pfg = new SolidBrush(TextLight))
                using (var fMicro = new Font("Segoe UI", 7.2f))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    e.Graphics.FillPath(pbg, pp);
                    e.Graphics.DrawString("Tray", fMicro, pfg, pillRect, sf);
                }
                rightMargin -= pillW + Si(4);
            }

            var nameRect = new RectangleF(e.Bounds.X + Si(32), e.Bounds.Y, Math.Max(Si(30), rightMargin - (e.Bounds.X + Si(32))), e.Bounds.Height);
            using (var txtBr = new SolidBrush(TextLight))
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
            _txtCustomCmd.BackColor = isCustom ? BgInput : Color.FromArgb(22, 25, 34);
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
                _lblValidation.Text = L.T("Invalid hex color (e.g. #6366F1).", "Ungültige Hex-Farbe (z.B. #6366F1).");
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
            lines.Add("=== AGENTMUTE v" + UpdateService.CurrentAppVersion + " DIAGNOSTICS ===");
            lines.Add("Language:                " + L.CurrentCode + " (setting: " + (_workingConfig.Language ?? "auto") + ")");
            lines.Add("Antigravity CLI (agy):   " + d.AgyCliPath);
            lines.Add("Claude CLI:              " + (string.IsNullOrEmpty(d.ClaudeCliPath) ? L.NotFound : d.ClaudeCliPath));
            lines.Add("Claude OAuth Creds:      " + (d.HasClaudeCredentials ? "Found" : "Not found") + " (" + (d.ClaudeCredentialsSource ?? QuotaService.GetClaudeCredentialsPath()) + ")");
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

        private void AddSectionHeader(Control parent, string text, int x, int y, int width)
        {
            var lbl = new Label
            {
                Text = text,
                UseMnemonic = false,
                Location = new Point(x, y),
                Size = new Size(width, Si(16)),
                ForeColor = Color.FromArgb(129, 140, 248),
                Font = new Font("Segoe UI Semibold", 7.5f, FontStyle.Regular)
            };
            parent.Controls.Add(lbl);
        }

        private ModernToggleSwitch AddToggle(Control parent, string text, int x, int y, int width, Color textColor)
        {
            var sw = new ModernToggleSwitch
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(width, Si(24)),
                ForeColor = textColor,
                OnColor = Accent,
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
                Size = new Size(width, Si(22)),
                ForeColor = TextSub
            });
        }

        private TextBox CreateTextBox(int x, int y, int w)
        {
            return new TextBox
            {
                Location = new Point(x, y),
                Size = new Size(w, Si(24)),
                BackColor = BgInput,
                ForeColor = TextLight,
                BorderStyle = BorderStyle.FixedSingle
            };
        }

        private ComboBox CreateDarkCombo(int x, int y, int w, string[] items)
        {
            var cb = new DarkComboBox
            {
                Location = new Point(x, y),
                Size = new Size(w, Si(26)),
                DropDownStyle = ComboBoxStyle.DropDownList,
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = Si(20),
                BackColor = BgInput,
                ForeColor = TextLight,
                FlatStyle = FlatStyle.Flat
            };
            cb.Items.AddRange(items);
            cb.DrawItem += delegate(object s, DrawItemEventArgs e)
            {
                if (e.Index < 0) return;
                bool sel = (e.State & DrawItemState.Selected) == DrawItemState.Selected &&
                           (e.State & DrawItemState.ComboBoxEdit) == 0;
                Color bg = sel ? AccentSel : BgInput;
                using (var br = new SolidBrush(bg))
                {
                    e.Graphics.FillRectangle(br, e.Bounds);
                }
                string txt = cb.Items[e.Index].ToString();
                var textBounds = new Rectangle(e.Bounds.X + Si(4), e.Bounds.Y, Math.Max(10, e.Bounds.Width - Si(6)), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, txt, cb.Font, textBounds, TextLight, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            };
            return cb;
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
                        using (var bg = new SolidBrush(Color.FromArgb(26, 31, 44)))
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
                            chevPen.Width = 1.5f * sc;
                            chevPen.StartCap = LineCap.Round;
                            chevPen.EndCap = LineCap.Round;
                            g.DrawLine(chevPen, cx - 3.5f * sc, cy - 1.5f * sc, cx, cy + 2.0f * sc);
                            g.DrawLine(chevPen, cx, cy + 2.0f * sc, cx + 3.5f * sc, cy - 1.5f * sc);
                        }
                    }
                }
            }
        }

        private void AttachDarkDisabledPaint(Button btn)
        {
            btn.Paint += delegate(object s, PaintEventArgs pe)
            {
                if (!btn.Enabled)
                {
                    using (var bg = new SolidBrush(DisabledBg))
                    using (var br = new SolidBrush(TextDim))
                    using (var pen = new Pen(BorderSubtle, 1f))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    {
                        pe.Graphics.FillRectangle(bg, btn.ClientRectangle);
                        pe.Graphics.DrawRectangle(pen, 0, 0, btn.Width - 1, btn.Height - 1);
                        pe.Graphics.DrawString(btn.Text, btn.Font, br, btn.ClientRectangle, sf);
                    }
                }
            };
        }

        private class FlatDarkButton : Button
        {
            public override void NotifyDefault(bool value)
            {
                base.NotifyDefault(false);
            }
        }

        private Button CreateStyledButton(string text, Color bg, Color fg, int w, int h)
        {
            var btn = new FlatDarkButton
            {
                Text = text,
                UseMnemonic = false,
                Size = new Size(w, h),
                BackColor = bg,
                ForeColor = fg,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderSize = 0;
            return btn;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _toolTip != null) _toolTip.Dispose();
            base.Dispose(disposing);
        }
    }
}
