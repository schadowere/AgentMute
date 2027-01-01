using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AIOverseer
{
    /// <summary>
    /// Obsidian Fintech AI Handoff & Cross-Device Project Sync Dialog:
    ///   - Tab 0 (Send): Instant local AI->AI handoff + 1-click Push to Sync + .amhandoff export
    ///   - Tab 1 (Inbox): Resume synced projects/chats from PC/Laptop in ANY AI + safe WIP code apply
    ///   - Tab 2 (Sync Setup): 1-click Private GitHub/Git Sync, OneDrive/Folder Sync & AES-256 encryption
    /// </summary>
    public class HandoffForm : Form
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hWnd, string pszSubAppName, string pszSubIdList);

        // Obsidian Hairline Palette (Pure Neutral Carbon — zero cold blue cast)
        private static readonly Color BgWindow = Color.FromArgb(9, 9, 11);
        private static readonly Color BgHeader = Color.FromArgb(9, 9, 11);
        private static readonly Color BgCard = Color.FromArgb(16, 16, 19);
        private static readonly Color BgInput = Color.FromArgb(12, 12, 15);
        private static readonly Color BgHover = Color.FromArgb(26, 26, 32);
        private static readonly Color BorderSubtle = Color.FromArgb(35, 35, 41);
        private static readonly Color DividerHairline = Color.FromArgb(29, 29, 34);
        private static readonly Color TextLight = Color.FromArgb(250, 250, 250);
        private static readonly Color TextSub = Color.FromArgb(164, 164, 174);
        private static readonly Color TextDim = Color.FromArgb(116, 116, 128);
        private static readonly Color GreenOk = Color.FromArgb(16, 210, 152);
        private static readonly Color AmberWarn = Color.FromArgb(242, 116, 75);
        private static readonly Color RedDanger = Color.FromArgb(244, 63, 94);
        private static readonly Color AccentBlue = Color.FromArgb(77, 143, 255);

        private readonly AppConfig _config;
        private readonly List<TrackedAppProfile> _apps;
        private readonly Dictionary<string, ProviderQuota> _quotas;
        private readonly Action<string, string, bool> _openTargetCallback;
        private readonly Action<AppConfig> _saveConfigCallback;
        private readonly Action _syncStateChangedCallback;
        private readonly ToolTip _toolTip;
        private float _scale = 1.0f;

        private int _activeMode; // 0 = Send, 1 = Inbox, 2 = Sync Setup
        private FintechSegmentedControl _modeTabs;
        private Panel _pageSend;
        private Panel _pageInbox;
        private Panel _pageSetup;

        // ---- SEND TAB STATE ----
        private string _sourceAppId;
        private string _targetAppId;
        private string _overrideWorkspacePath = "";
        private List<HandoffSessionSummary> _currentSessions = new List<HandoffSessionSummary>();
        private HandoffSessionSummary _selectedSession;
        private HandoffGitSnapshot _currentGit = new HandoffGitSnapshot();
        private int _loadGeneration;
        private bool _suppressPromptEvent;
        private bool _userEditedPrompt;

        private AgentPillStrip _sourceStrip;
        private AgentPillStrip _targetStrip;
        private FintechDropdownButton _sessionPicker;
        private HandoffButton _btnReload;
        private Label _lblPromptHeader;
        private Label _lblWorkspace;
        private Label _lblGitBadge;
        private Label _lblSecurityBadge;
        private HandoffButton _btnFolder;
        private ModernToggleSwitch _chkGit;
        private ModernToggleSwitch _chkTurns;
        private ModernToggleSwitch _chkOpenFolder;
        private Label _lblTokenCount;
        private TextBox _txtPrompt;

        // ---- INBOX TAB STATE ----
        private List<SyncCapsule> _inboxCapsules = new List<SyncCapsule>();
        private SyncCapsule _selectedCapsule;
        private string _inboxTargetAppId;
        private string _inboxLocalWorkspace = "";
        private string _inboxApplyNote = "";
        private string _preselectCapsuleId;
        private bool _inboxLoadedOnce;

        private ListBox _lstInbox;
        private Label _lblInboxEmpty;
        private HandoffButton _btnInboxSync;
        private HandoffButton _btnInboxImport;
        private HandoffButton _btnInboxDelete;
        private AgentPillStrip _inboxTargetStrip;
        private Label _lblInboxLocalPath;
        private Label _lblInboxRepoStatus;
        private HandoffButton _btnInboxPickFolder;
        private HandoffButton _btnInboxApplyCode;
        private ModernToggleSwitch _chkInboxSafeBranch;
        private ModernToggleSwitch _chkInboxOpenFolder;
        private Label _lblInboxTokenCount;
        private TextBox _txtInboxPrompt;

        // ---- SETUP TAB STATE ----
        private FintechSegmentedControl _segTransport;
        private Panel _pnlGitSetup;
        private Panel _pnlFolderSetup;
        private Panel _pnlOffHint;
        private HandoffButton _btnAutoGitHub;
        private TextBox _txtGitUrl;
        private HandoffButton _btnConnectGitUrl;
        private TextBox _txtSyncFolder;
        private HandoffButton _btnAutoFolder;
        private HandoffButton _btnBrowseFolder;
        private HandoffButton _btnApplyFolder;
        private Label _lblSetupStatus;
        private ModernToggleSwitch _chkSyncWipCode;
        private ModernToggleSwitch _chkSyncEncrypt;
        private TextBox _txtPassphrase;
        private HandoffButton _btnSavePassphrase;
        private Label _lblPassStatus;
        private bool _loadingSetupUi;

        // ---- SHARED FOOTER CONTROLS ----
        private Label _lblFooterStatus;
        private HandoffButton _btnFooterExport;
        private HandoffButton _btnFooterPushSync;
        private HandoffButton _btnFooterCopyOnly;
        private HandoffButton _btnFooterPrimary;
        private Timer _feedbackTimer;

        public string CopiedPrompt { get; private set; }
        public string SelectedSourceName { get; private set; }
        public string SelectedTargetName { get; private set; }
        public bool IsFreshChatReset { get { return _activeMode == 0 && string.Equals(_sourceAppId, _targetAppId, StringComparison.OrdinalIgnoreCase); } }

        public HandoffForm(
            AppConfig config,
            Dictionary<string, ProviderQuota> quotas,
            string initialSourceAppId,
            string initialTargetAppId,
            int initialTabIndex,
            string preselectCapsuleId,
            Action<string, string, bool> openTargetCallback,
            Action<AppConfig> saveConfigCallback,
            Action syncStateChangedCallback)
        {
            _config = config ?? new AppConfig { Apps = ConfigManager.CreateDefaultApps() };
            _apps = BuildSelectableApps(_config.Apps);
            _quotas = quotas ?? new Dictionary<string, ProviderQuota>(StringComparer.OrdinalIgnoreCase);
            _openTargetCallback = openTargetCallback;
            _saveConfigCallback = saveConfigCallback;
            _syncStateChangedCallback = syncStateChangedCallback;
            _preselectCapsuleId = preselectCapsuleId;
            _toolTip = new ToolTip { InitialDelay = 280, AutoPopDelay = 7000 };

            using (var g = CreateGraphics())
            {
                _scale = Math.Max(1.0f, g.DpiX / 96f);
            }

            ResolveInitialSourceAndTarget(initialSourceAppId, initialTargetAppId);
            _inboxTargetAppId = PickBestTargetApp().Id;

            Text = L.T("AIOverseer — AI Handoff & Project Sync", "AIOverseer — AI-Handoff & Project Sync");
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = false;
            BackColor = BgWindow;
            ForeColor = TextLight;
            Font = ObsidianChrome.CreateUiFont(9.2f, false);
            Size = new Size(Si(756), Si(716));
            KeyPreview = true;

            try { Icon = IconRenderer.CreateMainTrayIcon(0, Math.Max(1, _apps.Count), false); } catch { }

            BuildLayout();
            LoadSetupValues();
            UpdateSendFlowVisuals();
            UpdateOpenFolderToggleVisibility();

            int startTab = Math.Max(0, Math.Min(2, initialTabIndex));
            SwitchMode(startTab);

            KeyDown += OnDialogKeyDown;
            Shown += delegate
            {
                BeginLoadSessionsForSource(_sourceAppId);
                if (startTab == 1)
                {
                    RefreshInboxAsync(true);
                }
                else if (!string.Equals(_config.SyncMode, "off", StringComparison.OrdinalIgnoreCase))
                {
                    // Peek local inbox count quietly so the Inbox(N) tab badge is accurate right away
                    RefreshInboxAsync(false);
                }
            };
        }

        private int Si(float px) { return (int)Math.Round(px * _scale); }
        private float S(float px) { return px * _scale; }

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
        }

        private static List<TrackedAppProfile> BuildSelectableApps(List<TrackedAppProfile> input)
        {
            var list = new List<TrackedAppProfile>();
            if (input != null)
            {
                foreach (var a in input)
                {
                    if (a != null && !string.IsNullOrWhiteSpace(a.Id)) list.Add(a);
                }
            }
            if (list.Count == 0) list = ConfigManager.CreateDefaultApps();
            return list;
        }

        private void ResolveInitialSourceAndTarget(string initSource, string initTarget)
        {
            var src = FindApp(initSource);
            if (src == null)
            {
                src = _apps.FirstOrDefault(delegate(TrackedAppProfile a) { return HandoffService.SupportsSessionDiscovery(a.QuotaProvider ?? a.Id); })
                      ?? _apps[0];
            }
            _sourceAppId = src.Id;

            // Allow explicit same-AI target (initTarget == initSource) for 1-click Fresh Chat / Cold Reset!
            var dst = FindApp(initTarget);
            if (dst == null)
            {
                dst = PickBestTargetOtherThan(_sourceAppId);
            }
            _targetAppId = dst != null ? dst.Id : _sourceAppId;
        }

        private TrackedAppProfile PickBestTargetApp()
        {
            TrackedAppProfile best = null;
            double bestRem = double.MinValue;
            foreach (var app in _apps)
            {
                double rem = GetRemainingQuotaPercent(app.Id);
                if (best == null || rem > bestRem) { best = app; bestRem = rem; }
            }
            return best ?? _apps[0];
        }

        private TrackedAppProfile PickBestTargetOtherThan(string excludeId)
        {
            TrackedAppProfile best = null;
            double bestRem = double.MinValue;
            foreach (var app in _apps)
            {
                if (string.Equals(app.Id, excludeId, StringComparison.OrdinalIgnoreCase)) continue;
                double rem = GetRemainingQuotaPercent(app.Id);
                if (best == null || rem > bestRem) { best = app; bestRem = rem; }
            }
            return best ?? _apps[0];
        }

        private double GetRemainingQuotaPercent(string appId)
        {
            ProviderQuota q;
            if (_quotas != null && _quotas.TryGetValue(appId, out q) && q != null && q.Primary != null)
            {
                return q.Primary.RemainingPercent;
            }
            return -1.0;
        }

        private TrackedAppProfile FindApp(string appId)
        {
            if (string.IsNullOrWhiteSpace(appId)) return null;
            return _apps.FirstOrDefault(delegate(TrackedAppProfile a)
            {
                return string.Equals(a.Id, appId, StringComparison.OrdinalIgnoreCase);
            });
        }

        public static bool IsIdeTarget(TrackedAppProfile app)
        {
            if (app == null) return false;
            string id = (app.Id ?? "").Trim().ToLowerInvariant();
            string prov = (app.QuotaProvider ?? "").Trim().ToLowerInvariant();
            return id == "antigravity" || prov == "antigravity" || id == "cursor" || id == "vscode" || id == "windsurf";
        }

        // ====================================================================
        // MAIN SHELL LAYOUT (HEADER + 3 MODE PAGES + ADAPTIVE FOOTER)
        // ====================================================================

        private void BuildLayout()
        {
            int pad = Si(18);
            int headerH = Si(54);
            int footerH = Si(56);
            int contentH = ClientSize.Height - headerH - footerH;

            // 1. Custom Borderless Draggable Obsidian Hairline Header (Watchtower Arc + Title + Tabs + Vector Close)
            var header = new DoubleBufferedPanel
            {
                Location = new Point(0, 0),
                Size = new Size(ClientSize.Width, headerH),
                BackColor = BgHeader
            };
            header.Paint += delegate(object s, PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (var sheen = new Pen(Color.FromArgb(16, 255, 255, 255), 1f))
                using (var pen = new Pen(DividerHairline, 1f))
                {
                    g.DrawLine(sheen, 0, 0, header.Width, 0);
                    g.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);
                }

                IconRenderer.DrawWatchtowerArcBadge(g, new RectangleF(pad, (headerH - Si(22)) / 2f, Si(22), Si(22)), false, false, false);
                using (var fBrand = ObsidianChrome.CreateUiFont(10.4f, true))
                using (var fSub = ObsidianChrome.CreateUiFont(9.8f, false))
                {
                    float bx = pad + Si(30);
                    float bw = ObsidianChrome.MeasureCrispText(g, "AIOverseer", fBrand).Width + Si(2);
                    ObsidianChrome.DrawCrispText(g, "AIOverseer", fBrand, new RectangleF(bx, 0, bw, headerH), TextLight, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                    ObsidianChrome.DrawCrispText(g, "·  " + L.T("Handoff & Sync", "Handoff & Sync"), fSub, new RectangleF(bx + bw + Si(6), 0, Si(200), headerH), TextDim, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                }
            };
            ObsidianChrome.AttachWindowDrag(header, this);

            var btnClose = new ObsidianCloseButton
            {
                Size = new Size(Si(28), Si(28)),
                Location = new Point(ClientSize.Width - Si(14) - Si(28), (headerH - Si(28)) / 2),
                DpiScale = _scale
            };
            _toolTip.SetToolTip(btnClose, L.T("Close (Esc)", "Schließen (Esc)"));
            btnClose.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            header.Controls.Add(btnClose);

            int tabW = Si(286);
            _modeTabs = new FintechSegmentedControl
            {
                Location = new Point(btnClose.Left - tabW - Si(12), (headerH - Si(30)) / 2),
                Size = new Size(tabW, Si(30)),
                DpiScale = _scale,
                Font = ObsidianChrome.CreateUiFont(9.0f, true),
                Items = new string[] { L.T("Send", "Senden"), L.T("Inbox", "Inbox"), L.T("Sync Setup", "Sync-Setup") }
            };
            _modeTabs.SelectedIndexChanged += delegate { SwitchMode(_modeTabs.SelectedIndex); };
            header.Controls.Add(_modeTabs);
            Controls.Add(header);

            // 2. Mode Pages (Unified Obsidian Hairline #101013 canvas — zero outer gray gutter!)
            _pageSend = new Panel { Location = new Point(0, headerH), Size = new Size(ClientSize.Width, contentH), BackColor = BgCard };
            _pageInbox = new Panel { Location = new Point(0, headerH), Size = new Size(ClientSize.Width, contentH), BackColor = BgCard, Visible = false };
            _pageSetup = new Panel { Location = new Point(0, headerH), Size = new Size(ClientSize.Width, contentH), BackColor = BgCard, Visible = false };

            BuildSendPage(_pageSend);
            BuildInboxPage(_pageInbox);
            BuildSetupPage(_pageSetup);

            Controls.Add(_pageSend);
            Controls.Add(_pageInbox);
            Controls.Add(_pageSetup);

            // 3. Adaptive Bottom Footer
            var footer = new DoubleBufferedPanel
            {
                Location = new Point(0, ClientSize.Height - footerH),
                Size = new Size(ClientSize.Width, footerH),
                BackColor = BgHeader
            };
            footer.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var pen = new Pen(DividerHairline, 1f))
                {
                    e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
                }
            };

            int btnH = Si(34);
            int btnY = (footerH - btnH) / 2;

            _btnFooterExport = new HandoffButton
            {
                Text = L.T("Export…", "Export…"),
                Location = new Point(pad, btnY),
                Size = new Size(Si(80), btnH),
                BackColor = Color.FromArgb(22, 22, 27),
                ForeColor = TextSub,
                BorderColor = BorderSubtle,
                CornerBackdrop = BgHeader,
                CornerRadius = S(7.5f),
                Font = ObsidianChrome.CreateUiFont(9.0f, false)
            };
            _toolTip.SetToolTip(_btnFooterExport, L.T("Export portable .amhandoff capsule file", "Portable .amhandoff Capsule-Datei exportieren"));
            _btnFooterExport.Click += OnExportCapsuleClick;
            footer.Controls.Add(_btnFooterExport);

            int primaryW = Si(196);
            int copyOnlyW = Si(94);
            int pushW = Si(126);

            _btnFooterPrimary = new HandoffButton
            {
                Text = L.T("Copy & Open", "Kopieren & Öffnen"),
                Location = new Point(ClientSize.Width - pad - primaryW, btnY),
                Size = new Size(primaryW, btnH),
                BackColor = Color.FromArgb(250, 250, 250),
                ForeColor = Color.FromArgb(9, 9, 11),
                BorderColor = Color.Transparent,
                CornerBackdrop = BgHeader,
                CornerRadius = S(7.5f),
                Font = ObsidianChrome.CreateUiFont(9.2f, true)
            };
            _btnFooterPrimary.Click += OnPrimaryFooterClick;
            footer.Controls.Add(_btnFooterPrimary);

            _btnFooterCopyOnly = new HandoffButton
            {
                Text = L.T("Copy Only", "Kopieren"),
                Location = new Point(_btnFooterPrimary.Left - copyOnlyW - Si(8), btnY),
                Size = new Size(copyOnlyW, btnH),
                BackColor = Color.FromArgb(24, 24, 29),
                ForeColor = TextLight,
                BorderColor = BorderSubtle,
                CornerBackdrop = BgHeader,
                CornerRadius = S(7.5f),
                Font = ObsidianChrome.CreateUiFont(9.0f, false)
            };
            _btnFooterCopyOnly.Click += OnCopyOnlyFooterClick;
            footer.Controls.Add(_btnFooterCopyOnly);

            _btnFooterPushSync = new HandoffButton
            {
                Text = L.T("↑ Push to Sync", "↑ Sync senden"),
                Location = new Point(_btnFooterCopyOnly.Left - pushW - Si(8), btnY),
                Size = new Size(pushW, btnH),
                BackColor = Color.FromArgb(16, 38, 30),
                ForeColor = Color.FromArgb(62, 232, 176),
                BorderColor = Color.FromArgb(30, 108, 82),
                CornerBackdrop = BgHeader,
                CornerRadius = S(7.5f),
                Font = ObsidianChrome.CreateUiFont(9.0f, true)
            };
            _toolTip.SetToolTip(_btnFooterPushSync, L.T("Send chat + Git WIP code to your other PC / Laptop", "Chat + Git-WIP-Stand an anderen PC / Laptop senden"));
            _btnFooterPushSync.Click += OnPushToSyncClick;
            footer.Controls.Add(_btnFooterPushSync);

            // Dynamically bounded strictly left of _btnFooterPushSync (ZERO overlap possible!)
            int statusLeft = _btnFooterExport.Right + Si(10);
            int statusAvailW = Math.Max(Si(60), _btnFooterPushSync.Left - statusLeft - Si(10));
            _lblFooterStatus = new Label
            {
                Text = L.T("100% local · Ctrl+Enter", "100% lokal · Strg+Enter"),
                UseMnemonic = false,
                Location = new Point(statusLeft, Si(18)),
                Size = new Size(statusAvailW, Si(20)),
                BackColor = BgHeader,
                ForeColor = TextDim,
                AutoEllipsis = true,
                Font = ObsidianChrome.CreateUiFont(8.5f, false)
            };
            footer.Controls.Add(_lblFooterStatus);
            _btnFooterPushSync.BringToFront();

            Controls.Add(footer);

            _feedbackTimer = new Timer { Interval = 2600 };
            _feedbackTimer.Tick += delegate
            {
                _feedbackTimer.Stop();
                if (IsDisposed) return;
                _btnFooterCopyOnly.Text = L.T("Copy Only", "Kopieren");
                _btnFooterCopyOnly.ForeColor = TextLight;
                if (_activeMode == 0)
                {
                    _lblFooterStatus.ForeColor = TextDim;
                    _lblFooterStatus.Text = L.T("100% local · Ctrl+Enter to hand off", "100% lokal · Strg+Enter zum Übergeben");
                }
            };
        }

        private void SwitchMode(int mode)
        {
            _activeMode = Math.Max(0, Math.Min(2, mode));
            if (_modeTabs != null && _modeTabs.SelectedIndex != _activeMode)
            {
                _modeTabs.SelectedIndex = _activeMode;
            }
            _pageSend.Visible = (_activeMode == 0);
            _pageInbox.Visible = (_activeMode == 1);
            _pageSetup.Visible = (_activeMode == 2);

            if (_activeMode == 0)
            {
                _btnFooterExport.Visible = true;
                _btnFooterPushSync.Visible = true;
                _btnFooterCopyOnly.Visible = true;
                _btnFooterPrimary.Visible = true;
                int sLeft = _btnFooterExport.Right + Si(10);
                _lblFooterStatus.Location = new Point(sLeft, Si(18));
                _lblFooterStatus.Size = new Size(Math.Max(Si(60), _btnFooterPushSync.Left - sLeft - Si(10)), Si(20));
                _lblFooterStatus.ForeColor = TextDim;
                _lblFooterStatus.Text = L.T("100% local · Ctrl+Enter", "100% lokal · Strg+Enter");
                UpdateSendFlowVisuals();
            }
            else if (_activeMode == 1)
            {
                _btnFooterExport.Visible = false;
                _btnFooterPushSync.Visible = false;
                _btnFooterCopyOnly.Visible = true;
                _btnFooterPrimary.Visible = true;
                _lblFooterStatus.Location = new Point(Si(18), Si(18));
                _lblFooterStatus.Size = new Size(Si(360), Si(20));
                _lblFooterStatus.ForeColor = TextDim;
                _lblFooterStatus.Text = L.T("Auto-stash protects local code · Resume in any AI", "Auto-Stash schützt lokalen Code · In beliebiger AI fortsetzen");
                UpdateInboxPrimaryButton();
                if (!_inboxLoadedOnce)
                {
                    RefreshInboxAsync(true);
                }
            }
            else
            {
                _btnFooterExport.Visible = false;
                _btnFooterPushSync.Visible = false;
                _btnFooterCopyOnly.Visible = false;
                _btnFooterPrimary.Visible = true;
                _btnFooterPrimary.Text = L.T("Done", "Fertig");
                _btnFooterPrimary.BackColor = Color.FromArgb(250, 250, 250);
                _btnFooterPrimary.ForeColor = Color.FromArgb(9, 9, 11);
                _btnFooterPrimary.Invalidate();
                _lblFooterStatus.Location = new Point(Si(18), Si(18));
                _lblFooterStatus.Size = new Size(Si(440), Si(20));
                _lblFooterStatus.ForeColor = TextDim;
                _lblFooterStatus.Text = L.T("Zero servers · Your private Git repo or sync folder · Optional AES-256", "Ohne Server · Dein privates Git-Repo oder Sync-Ordner · Optional AES-256");
                LoadSetupValues();
            }
        }

        private void UpdateInboxTabBadge()
        {
            if (_modeTabs == null || IsDisposed) return;
            var localState = SyncCapsuleService.LoadLocalState();
            int remotePending = _inboxCapsules.Count(delegate(SyncCapsule c)
            {
                return c != null && !c.IsFromCurrentMachine && !SyncCapsuleService.IsCapsuleDismissed(localState, c.CapsuleId);
            });
            string inboxTitle = remotePending > 0
                ? string.Format("Inbox ({0})", remotePending)
                : (_inboxCapsules.Count > 0 ? string.Format("Inbox ({0})", _inboxCapsules.Count) : "Inbox");
            _modeTabs.Items = new string[] { L.T("Send", "Senden"), inboxTitle, L.T("Sync Setup", "Sync-Setup") };
        }

        // ====================================================================
        // TAB 0: SEND / LOCAL AI HANDOFF + PUSH TO SYNC
        // ====================================================================

        private void BuildSendPage(Panel page)
        {
            int pad = Si(18);
            int fullW = page.Width - pad * 2;
            int y = Si(14);

            // Route & Session Card
            int routeCardH = Si(148);
            var routeCard = CreateFintechCard(pad, y, fullW, routeCardH);
            int rowLblW = Si(62);
            int stripX = Si(14) + rowLblW;
            int stripW = fullW - stripX - Si(14);

            routeCard.Controls.Add(CreateRowLabel(L.T("FROM", "VON"), Si(14), Si(12), rowLblW, Si(32)));
            _sourceStrip = new AgentPillStrip(_apps, _quotas, _scale, true)
            {
                Location = new Point(stripX, Si(12)),
                Size = new Size(stripW, Si(32)),
                SelectedAppId = _sourceAppId
            };
            _sourceStrip.SelectionChanged += delegate
            {
                if (string.Equals(_sourceAppId, _sourceStrip.SelectedAppId, StringComparison.OrdinalIgnoreCase)) return;
                bool wasSameAi = string.Equals(_sourceAppId, _targetAppId, StringComparison.OrdinalIgnoreCase);
                _sourceAppId = _sourceStrip.SelectedAppId;
                if (wasSameAi)
                {
                    // Stay in Fresh Chat (Cold Reset) mode when switching source AI
                    _targetAppId = _sourceAppId;
                    _targetStrip.SelectedAppId = _targetAppId;
                }
                _overrideWorkspacePath = "";
                _userEditedPrompt = false;
                UpdateSendFlowVisuals();
                UpdateOpenFolderToggleVisibility();
                BeginLoadSessionsForSource(_sourceAppId);
            };
            routeCard.Controls.Add(_sourceStrip);

            routeCard.Controls.Add(CreateRowLabel(L.T("TO", "ZIEL"), Si(14), Si(52), rowLblW, Si(32)));
            _targetStrip = new AgentPillStrip(_apps, _quotas, _scale, false)
            {
                Location = new Point(stripX, Si(52)),
                Size = new Size(stripW, Si(32)),
                SelectedAppId = _targetAppId
            };
            _targetStrip.SelectionChanged += delegate
            {
                if (string.Equals(_targetAppId, _targetStrip.SelectedAppId, StringComparison.OrdinalIgnoreCase)) return;
                _targetAppId = _targetStrip.SelectedAppId;
                _userEditedPrompt = false;
                UpdateSendFlowVisuals();
                UpdateOpenFolderToggleVisibility();
                RebuildSendPromptPreview(true);
            };
            routeCard.Controls.Add(_targetStrip);

            routeCard.Controls.Add(new Panel { Location = new Point(Si(14), Si(95)), Size = new Size(fullW - Si(28), 1), BackColor = DividerHairline });

            routeCard.Controls.Add(CreateRowLabel(L.T("SESSION", "SESSION"), Si(14), Si(108), rowLblW, Si(24)));
            int reloadBtnW = Si(74);
            int comboW = fullW - stripX - reloadBtnW - Si(22);
            _sessionPicker = new FintechDropdownButton(_scale)
            {
                Location = new Point(stripX, Si(106)),
                Size = new Size(comboW, Si(29)),
                Font = ObsidianChrome.CreateUiFont(9.0f, false),
                DisplayText = L.T("Loading recent sessions...", "Lade letzte Sessions..."),
                HasItems = false
            };
            _sessionPicker.Click += OnSessionPickerClick;
            routeCard.Controls.Add(_sessionPicker);

            _btnReload = CreateCardGhostButton(L.T("Reload", "Neu laden"), fullW - Si(14) - reloadBtnW, Si(106), reloadBtnW, Si(29), BgCard);
            _btnReload.Click += delegate { _userEditedPrompt = false; BeginLoadSessionsForSource(_sourceAppId); };
            routeCard.Controls.Add(_btnReload);
            page.Controls.Add(routeCard);
            y += routeCardH + Si(10);

            // Workspace & Options Card
            int ctxCardH = Si(78);
            var ctxCard = CreateFintechCard(pad, y, fullW, ctxCardH);
            int folderBtnW = Si(80);
            int secBadgeW = Si(126);
            int gitBadgeW = Si(154);

            _lblWorkspace = new Label
            {
                Location = new Point(Si(14), Si(10)),
                Size = new Size(fullW - Si(28) - folderBtnW - secBadgeW - gitBadgeW - Si(18), Si(22)),
                BackColor = BgCard,
                ForeColor = TextLight,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                UseMnemonic = false,
                Font = ObsidianChrome.CreateUiFont(9.0f, true),
                Text = L.T("Scanning workspace...", "Suche Projektordner...")
            };
            ctxCard.Controls.Add(_lblWorkspace);

            _lblGitBadge = new Label
            {
                Location = new Point(_lblWorkspace.Right + Si(6), Si(10)),
                Size = new Size(gitBadgeW, Si(22)),
                BackColor = BgCard,
                ForeColor = GreenOk,
                TextAlign = ContentAlignment.MiddleRight,
                AutoEllipsis = true,
                UseMnemonic = false,
                Font = ObsidianChrome.CreateUiFont(8.6f, false)
            };
            ctxCard.Controls.Add(_lblGitBadge);

            _lblSecurityBadge = new Label
            {
                Location = new Point(_lblGitBadge.Right + Si(6), Si(10)),
                Size = new Size(secBadgeW, Si(22)),
                BackColor = BgCard,
                ForeColor = TextDim,
                TextAlign = ContentAlignment.MiddleRight,
                AutoEllipsis = true,
                UseMnemonic = false,
                Font = ObsidianChrome.CreateUiFont(8.6f, false),
                Text = L.T("Secrets shielded ✓", "Secrets geschützt ✓")
            };
            ctxCard.Controls.Add(_lblSecurityBadge);

            _btnFolder = CreateCardGhostButton(L.T("Folder…", "Ordner…"), fullW - Si(14) - folderBtnW, Si(9), folderBtnW, Si(24), BgCard);
            _btnFolder.Click += OnPickSendFolderClick;
            ctxCard.Controls.Add(_btnFolder);

            ctxCard.Controls.Add(new Panel { Location = new Point(Si(14), Si(40)), Size = new Size(fullW - Si(28), 1), BackColor = DividerHairline });

            int togY = Si(47);
            _chkGit = CreateInlineToggle(L.T("Include Git & WIP diff", "Git & WIP-Diff"), Si(14), togY, Si(178), true);
            _chkGit.CheckedChanged += delegate { _userEditedPrompt = false; RebuildSendPromptPreview(false); };
            ctxCard.Controls.Add(_chkGit);

            _chkTurns = CreateInlineToggle(L.T("Include chat context", "Chat-Verlauf"), Si(200), togY, Si(176), true);
            _chkTurns.CheckedChanged += delegate { _userEditedPrompt = false; RebuildSendPromptPreview(false); };
            ctxCard.Controls.Add(_chkTurns);

            _chkOpenFolder = CreateInlineToggle(L.T("Open folder in target", "Projektordner öffnen"), Si(386), togY, Si(196), true);
            ctxCard.Controls.Add(_chkOpenFolder);

            page.Controls.Add(ctxCard);
            y += ctxCardH + Si(12);

            // Prompt Editor
            _lblPromptHeader = new Label
            {
                Text = L.T("HANDOFF PROMPT (EDITABLE BEFORE COPY OR SYNC)", "HANDOFF-PROMPT (VOR KOPIEREN ODER SYNC EDITIERBAR)"),
                UseMnemonic = false,
                Location = new Point(pad + Si(2), y),
                Size = new Size(Si(460), Si(18)),
                BackColor = BgCard,
                ForeColor = TextDim,
                Font = ObsidianChrome.CreateUiFont(8.4f, true)
            };
            page.Controls.Add(_lblPromptHeader);
            _lblTokenCount = new Label
            {
                Location = new Point(page.Width - pad - Si(220), y),
                Size = new Size(Si(220), Si(18)),
                BackColor = BgCard,
                ForeColor = TextDim,
                TextAlign = ContentAlignment.MiddleRight,
                Font = ObsidianChrome.CreateUiFont(8.4f, false)
            };
            page.Controls.Add(_lblTokenCount);
            y += Si(20);

            int editorH = Math.Max(Si(180), page.Height - y - Si(12));
            var editorCard = CreateFintechCard(pad, y, fullW, editorH);
            editorCard.BackColor = BgInput;
            _txtPrompt = CreateDarkPromptBox(Si(10), Si(10), fullW - Si(20), editorH - Si(20));
            _txtPrompt.TextChanged += delegate
            {
                if (!_suppressPromptEvent) _userEditedPrompt = true;
                UpdateTokenLabel(_txtPrompt, _lblTokenCount);
            };
            editorCard.Controls.Add(_txtPrompt);
            page.Controls.Add(editorCard);
        }

        // ====================================================================
        // TAB 1: SYNC INBOX (CROSS-PC + CROSS-AI RESUME)
        // ====================================================================

        private void BuildInboxPage(Panel page)
        {
            int pad = Si(18);
            int fullW = page.Width - pad * 2;
            int y = Si(14);

            // Inbox List Header + Actions
            page.Controls.Add(new Label
            {
                Text = L.T("SYNCED CAPSULES (PC ↔ LAPTOP · ANY AI)", "GESYNCTE CAPSULES (PC ↔ LAPTOP · JEDE AI)"),
                UseMnemonic = false,
                Location = new Point(pad + Si(2), y + Si(4)),
                Size = new Size(Si(340), Si(18)),
                BackColor = BgCard,
                ForeColor = TextDim,
                Font = new Font("Segoe UI Semibold", 7.6f, FontStyle.Regular)
            });

            int delW = Si(68);
            int impW = Si(86);
            int syncW = Si(94);
            _btnInboxDelete = CreateCardGhostButton(L.T("Delete", "Löschen"), page.Width - pad - delW, y, delW, Si(24), BgCard);
            _btnInboxDelete.ForeColor = RedDanger;
            _btnInboxDelete.Click += OnDeleteInboxCapsuleClick;
            page.Controls.Add(_btnInboxDelete);

            _btnInboxImport = CreateCardGhostButton(L.T("Import…", "Import…"), _btnInboxDelete.Left - impW - Si(6), y, impW, Si(24), BgCard);
            _btnInboxImport.Click += OnImportCapsuleClick;
            page.Controls.Add(_btnInboxImport);

            _btnInboxSync = CreateCardGhostButton(L.T("↻ Sync Now", "↻ Sync jetzt"), _btnInboxImport.Left - syncW - Si(6), y, syncW, Si(24), BgCard);
            _btnInboxSync.ForeColor = TextLight;
            _btnInboxSync.Click += delegate { RefreshInboxAsync(true); };
            page.Controls.Add(_btnInboxSync);
            y += Si(30);

            // Capsule List Card
            int listCardH = Si(126);
            var listCard = CreateFintechCard(pad, y, fullW, listCardH);
            listCard.BackColor = BgInput;
            _lstInbox = new ListBox
            {
                Location = new Point(Si(6), Si(6)),
                Size = new Size(fullW - Si(12), listCardH - Si(12)),
                BackColor = BgInput,
                ForeColor = TextLight,
                BorderStyle = BorderStyle.None,
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = Si(38)
            };
            _lstInbox.HandleCreated += delegate { try { SetWindowTheme(_lstInbox.Handle, "DarkMode_Explorer", null); } catch { } };
            _lstInbox.DrawItem += OnDrawInboxItem;
            _lstInbox.SelectedIndexChanged += OnInboxSelectionChanged;
            listCard.Controls.Add(_lstInbox);

            _lblInboxEmpty = new Label
            {
                Location = new Point(Si(18), Si(38)),
                Size = new Size(fullW - Si(36), Si(50)),
                BackColor = BgInput,
                ForeColor = TextDim,
                TextAlign = ContentAlignment.MiddleCenter,
                UseMnemonic = false,
                Font = new Font("Segoe UI", 8.2f),
                Text = L.T("No synced capsules yet — click '↑ Push to Sync' on your PC or 'Import…' above.", "Noch keine Sync-Capsules vorhanden — klicke am PC auf '↑ Sync senden' oder oben auf 'Import…'.")
            };
            listCard.Controls.Add(_lblInboxEmpty);
            _lblInboxEmpty.BringToFront();
            page.Controls.Add(listCard);
            y += listCardH + Si(10);

            // Resume Target AI + Safe WIP Apply Card
            int resCardH = Si(122);
            var resCard = CreateFintechCard(pad, y, fullW, resCardH);
            int rowLblW = Si(74);
            int stripX = Si(14) + rowLblW;
            int stripW = fullW - stripX - Si(14);

            resCard.Controls.Add(CreateRowLabel(L.T("RESUME IN", "ZIEL-AI"), Si(14), Si(11), rowLblW, Si(32)));
            _inboxTargetStrip = new AgentPillStrip(_apps, _quotas, _scale, false)
            {
                Location = new Point(stripX, Si(11)),
                Size = new Size(stripW, Si(32)),
                SelectedAppId = _inboxTargetAppId
            };
            _inboxTargetStrip.SelectionChanged += delegate
            {
                _inboxTargetAppId = _inboxTargetStrip.SelectedAppId;
                UpdateInboxPrimaryButton();
                UpdateInboxOpenFolderVisibility();
                RebuildInboxPromptPreview();
            };
            resCard.Controls.Add(_inboxTargetStrip);

            resCard.Controls.Add(new Panel { Location = new Point(Si(14), Si(51)), Size = new Size(fullW - Si(28), 1), BackColor = DividerHairline });

            int applyW = Si(130);
            int pickW = Si(74);
            _btnInboxApplyCode = new HandoffButton
            {
                Text = L.T("Apply WIP Code", "WIP-Code anwenden"),
                Location = new Point(fullW - Si(14) - applyW, Si(58)),
                Size = new Size(applyW, Si(26)),
                BackColor = Color.FromArgb(20, 48, 42),
                ForeColor = Color.FromArgb(110, 231, 183),
                BorderColor = Color.FromArgb(34, 112, 92),
                CornerBackdrop = BgCard,
                CornerRadius = S(6),
                Font = new Font("Segoe UI Semibold", 7.8f, FontStyle.Regular)
            };
            _btnInboxApplyCode.Click += OnApplyInboxCodeClick;
            resCard.Controls.Add(_btnInboxApplyCode);

            _btnInboxPickFolder = CreateCardGhostButton(L.T("Folder…", "Ordner…"), _btnInboxApplyCode.Left - pickW - Si(6), Si(58), pickW, Si(26), BgCard);
            _btnInboxPickFolder.Click += OnPickInboxFolderClick;
            resCard.Controls.Add(_btnInboxPickFolder);

            _lblInboxLocalPath = new Label
            {
                Location = new Point(Si(14), Si(57)),
                Size = new Size(_btnInboxPickFolder.Left - Si(22), Si(16)),
                BackColor = BgCard,
                ForeColor = TextLight,
                AutoEllipsis = true,
                UseMnemonic = false,
                Font = new Font("Segoe UI Semibold", 7.9f, FontStyle.Regular),
                Text = L.T("Select a synced capsule above", "Oben eine Sync-Capsule auswählen")
            };
            resCard.Controls.Add(_lblInboxLocalPath);

            _lblInboxRepoStatus = new Label
            {
                Location = new Point(Si(14), Si(74)),
                Size = new Size(_btnInboxPickFolder.Left - Si(22), Si(15)),
                BackColor = BgCard,
                ForeColor = TextDim,
                AutoEllipsis = true,
                UseMnemonic = false,
                Font = new Font("Segoe UI", 7.4f)
            };
            resCard.Controls.Add(_lblInboxRepoStatus);

            _chkInboxSafeBranch = CreateInlineToggle(L.T("Safe branch if diverged", "Safe-Branch bei Abweichung"), Si(14), Si(93), Si(214), false);
            resCard.Controls.Add(_chkInboxSafeBranch);

            _chkInboxOpenFolder = CreateInlineToggle(L.T("Open folder in target", "Projektordner öffnen"), Si(236), Si(93), Si(196), true);
            resCard.Controls.Add(_chkInboxOpenFolder);

            page.Controls.Add(resCard);
            y += resCardH + Si(10);

            // Inbox Resume Prompt Preview
            page.Controls.Add(new Label
            {
                Text = L.T("RESUME PROMPT (ADAPTED TO TARGET AI)", "FORTSETZUNGS-PROMPT (AN ZIEL-AI ANGEPASST)"),
                UseMnemonic = false,
                Location = new Point(pad + Si(2), y),
                Size = new Size(Si(360), Si(16)),
                BackColor = BgCard,
                ForeColor = TextDim,
                Font = new Font("Segoe UI Semibold", 7.6f, FontStyle.Regular)
            });
            _lblInboxTokenCount = new Label
            {
                Location = new Point(page.Width - pad - Si(210), y),
                Size = new Size(Si(210), Si(16)),
                BackColor = BgCard,
                ForeColor = TextDim,
                TextAlign = ContentAlignment.MiddleRight,
                Font = ObsidianChrome.CreateUiFont(8.8f, false)
            };
            page.Controls.Add(_lblInboxTokenCount);
            y += Si(20);

            int edH = Math.Max(Si(140), page.Height - y - Si(12));
            var edCard = CreateFintechCard(pad, y, fullW, edH);
            edCard.BackColor = BgInput;
            _txtInboxPrompt = CreateDarkPromptBox(Si(10), Si(10), fullW - Si(20), edH - Si(20));
            _txtInboxPrompt.TextChanged += delegate { UpdateTokenLabel(_txtInboxPrompt, _lblInboxTokenCount); };
            edCard.Controls.Add(_txtInboxPrompt);
            page.Controls.Add(edCard);
        }

        // ====================================================================
        // TAB 2: SYNC SETUP (PRIVATE GIT REPO + SYNC FOLDER + AES-256)
        // ====================================================================

        private void BuildSetupPage(Panel page)
        {
            int pad = Si(18);
            int fullW = page.Width - pad * 2;
            int y = Si(14);

            // Card 1: Transport Configuration
            int tCardH = Si(224);
            var tCard = CreateFintechCard(pad, y, fullW, tCardH);

            tCard.Controls.Add(new Label
            {
                Text = L.T("SYNC TRANSPORT (PC ↔ LAPTOP)", "SYNC-TRANSPORT (PC ↔ LAPTOP)"),
                UseMnemonic = false,
                Location = new Point(Si(14), Si(12)),
                Size = new Size(Si(260), Si(16)),
                BackColor = BgCard,
                ForeColor = TextDim,
                Font = ObsidianChrome.CreateUiFont(8.3f, true)
            });

            _segTransport = new FintechSegmentedControl
            {
                Location = new Point(Si(14), Si(32)),
                Size = new Size(fullW - Si(28), Si(30)),
                DpiScale = _scale,
                Font = new Font("Segoe UI Semibold", 8.1f, FontStyle.Regular),
                Items = new string[]
                {
                    L.T("Off (Local Only)", "Aus (Nur lokal)"),
                    L.T("Private Git Repo (Free)", "Privates Git-Repo (Kostenlos)"),
                    L.T("Sync Folder (OneDrive / LAN)", "Sync-Ordner (OneDrive / LAN)")
                }
            };
            _segTransport.SelectedIndexChanged += OnTransportSegmentChanged;
            tCard.Controls.Add(_segTransport);

            int bodyY = Si(74);
            int bodyW = fullW - Si(28);
            int bodyH = Si(108);

            // Sub-panel: Off hint
            _pnlOffHint = new Panel { Location = new Point(Si(14), bodyY), Size = new Size(bodyW, bodyH), BackColor = BgCard };
            _pnlOffHint.Controls.Add(new Label
            {
                Text = L.T(
                    "Local AI-to-AI Handoff always works with zero setup.\n\nChoose 'Private Git Repo (Free)' to sync chats & uncommitted WIP code seamlessly between your PC and Laptop using your own private GitHub / GitLab / Gitea repository — or choose 'Sync Folder' for OneDrive, Dropbox, Syncthing, or NAS.",
                    "Lokaler AI-zu-AI-Handoff funktioniert immer ohne Setup.\n\nWähle 'Privates Git-Repo (Kostenlos)', um Chats & uncommitteten WIP-Code nahtlos zwischen PC und Laptop über dein eigenes privates GitHub-/GitLab-/Gitea-Repo zu syncen — oder 'Sync-Ordner' für OneDrive, Dropbox, Syncthing oder NAS."),
                UseMnemonic = false,
                Location = new Point(0, Si(6)),
                Size = new Size(bodyW, Si(96)),
                BackColor = BgCard,
                ForeColor = TextSub,
                Font = new Font("Segoe UI", 8.2f)
            });
            tCard.Controls.Add(_pnlOffHint);

            // Sub-panel: Private Git Repo
            _pnlGitSetup = new Panel { Location = new Point(Si(14), bodyY), Size = new Size(bodyW, bodyH), BackColor = BgCard, Visible = false };
            _btnAutoGitHub = new HandoffButton
            {
                Text = L.T("⚡ 1-Click Connect Private GitHub Sync Repo (aioverseer-sync)", "⚡ 1-Klick Privates GitHub-Sync-Repo verbinden (aioverseer-sync)"),
                Location = new Point(0, Si(2)),
                Size = new Size(bodyW, Si(32)),
                BackColor = Color.FromArgb(248, 250, 252),
                ForeColor = Color.FromArgb(9, 11, 16),
                BorderColor = Color.Transparent,
                CornerBackdrop = BgCard,
                CornerRadius = S(7),
                Font = new Font("Segoe UI Semibold", 8.3f, FontStyle.Regular)
            };
            _btnAutoGitHub.Click += OnAutoConnectGitHubClick;
            _pnlGitSetup.Controls.Add(_btnAutoGitHub);

            _pnlGitSetup.Controls.Add(new Label
            {
                Text = L.T("Or paste any private Git URL (GitHub, GitLab, Gitea, SSH):", "Oder beliebige private Git-Repo-URL einfügen (GitHub, GitLab, Gitea, SSH):"),
                UseMnemonic = false,
                Location = new Point(0, Si(44)),
                Size = new Size(bodyW, Si(18)),
                BackColor = BgCard,
                ForeColor = TextSub,
                Font = ObsidianChrome.CreateUiFont(8.8f, false)
            });

            int connW = Si(116);
            var gitUrlBox = CreateDarkInputField(0, Si(65), bodyW - connW - Si(8), Si(26), false, out _txtGitUrl);
            _pnlGitSetup.Controls.Add(gitUrlBox);

            _btnConnectGitUrl = CreateCardGhostButton(L.T("Connect URL", "URL verbinden"), bodyW - connW, Si(65), connW, Si(26), BgCard);
            _btnConnectGitUrl.ForeColor = TextLight;
            _btnConnectGitUrl.Click += OnConnectGitUrlClick;
            _pnlGitSetup.Controls.Add(_btnConnectGitUrl);
            tCard.Controls.Add(_pnlGitSetup);

            // Sub-panel: Sync Folder
            _pnlFolderSetup = new Panel { Location = new Point(Si(14), bodyY), Size = new Size(bodyW, bodyH), BackColor = BgCard, Visible = false };
            _pnlFolderSetup.Controls.Add(new Label
            {
                Text = L.T("Shared folder path (OneDrive, Dropbox, Google Drive, Syncthing, or SMB share):", "Geteilter Ordnerpfad (OneDrive, Dropbox, Google Drive, Syncthing oder Netzwerk-Share):"),
                UseMnemonic = false,
                Location = new Point(0, Si(4)),
                Size = new Size(bodyW, Si(18)),
                BackColor = BgCard,
                ForeColor = TextSub,
                Font = ObsidianChrome.CreateUiFont(8.8f, false)
            });

            int browseW = Si(82);
            var syncFolderBox = CreateDarkInputField(0, Si(27), bodyW - browseW - Si(8), Si(26), false, out _txtSyncFolder);
            _pnlFolderSetup.Controls.Add(syncFolderBox);

            _btnBrowseFolder = CreateCardGhostButton(L.T("Browse…", "Wählen…"), bodyW - browseW, Si(27), browseW, Si(26), BgCard);
            _btnBrowseFolder.Click += OnBrowseSyncFolderClick;
            _pnlFolderSetup.Controls.Add(_btnBrowseFolder);

            _btnAutoFolder = CreateCardGhostButton(L.T("Auto-Detect OneDrive / Cloud", "OneDrive / Cloud erkennen"), 0, Si(64), Si(196), Si(28), BgCard);
            _btnAutoFolder.Click += delegate
            {
                _txtSyncFolder.Text = SyncCapsuleService.DetectDefaultCloudSyncFolder();
            };
            _pnlFolderSetup.Controls.Add(_btnAutoFolder);

            _btnApplyFolder = new HandoffButton
            {
                Text = L.T("Save & Enable Folder Sync", "Ordner-Sync aktivieren"),
                Location = new Point(Si(206), Si(64)),
                Size = new Size(Si(184), Si(28)),
                BackColor = Color.FromArgb(248, 250, 252),
                ForeColor = Color.FromArgb(9, 11, 16),
                BorderColor = Color.Transparent,
                CornerBackdrop = BgCard,
                CornerRadius = S(6),
                Font = new Font("Segoe UI Semibold", 8.1f, FontStyle.Regular)
            };
            _btnApplyFolder.Click += OnApplySyncFolderClick;
            _pnlFolderSetup.Controls.Add(_btnApplyFolder);
            tCard.Controls.Add(_pnlFolderSetup);

            // Live status line at bottom of Transport Card
            tCard.Controls.Add(new Panel { Location = new Point(Si(14), Si(186)), Size = new Size(bodyW, 1), BackColor = DividerHairline });
            _lblSetupStatus = new Label
            {
                Location = new Point(Si(14), Si(193)),
                Size = new Size(bodyW, Si(22)),
                BackColor = BgCard,
                ForeColor = TextSub,
                AutoEllipsis = true,
                UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI Semibold", 7.9f, FontStyle.Regular),
                Text = ""
            };
            tCard.Controls.Add(_lblSetupStatus);

            page.Controls.Add(tCard);
            y += tCardH + Si(12);

            // Card 2: WIP Code & AES-256 Encryption
            int sCardH = Si(204);
            var sCard = CreateFintechCard(pad, y, fullW, sCardH);

            sCard.Controls.Add(new Label
            {
                Text = L.T("SECURITY & CODE SYNC OPTIONS", "SICHERHEIT & CODE-SYNC-OPTIONEN"),
                UseMnemonic = false,
                Location = new Point(Si(14), Si(12)),
                Size = new Size(Si(280), Si(16)),
                BackColor = BgCard,
                ForeColor = TextDim,
                Font = ObsidianChrome.CreateUiFont(8.3f, true)
            });

            _chkSyncWipCode = CreateInlineToggle(
                L.T("Include uncommitted WIP diff, small new files & unpushed patches", "Uncommitteten WIP-Diff, kleine neue Dateien & unpushed Patches mitsenden"),
                Si(14), Si(34), bodyW, true);
            _chkSyncWipCode.CheckedChanged += delegate
            {
                if (_loadingSetupUi) return;
                _config.SyncIncludeWipCode = _chkSyncWipCode.Checked;
                PersistSyncConfig();
            };
            sCard.Controls.Add(_chkSyncWipCode);

            sCard.Controls.Add(new Label
            {
                Text = L.T("Strictly excludes .env, private keys, credentials, node_modules & binaries. Secrets auto-redacted.",
                    "Schließt .env, Private Keys, Credentials, node_modules & Binaries strikt aus. Secrets werden automatisch entfernt."),
                UseMnemonic = false,
                Location = new Point(Si(58), Si(59)),
                Size = new Size(bodyW - Si(58), Si(16)),
                BackColor = BgCard,
                ForeColor = TextDim,
                Font = new Font("Segoe UI", 7.4f)
            });

            sCard.Controls.Add(new Panel { Location = new Point(Si(14), Si(82)), Size = new Size(bodyW, 1), BackColor = DividerHairline });

            _chkSyncEncrypt = CreateInlineToggle(
                L.T("Encrypt sync capsules with AES-256 + HMAC passphrase (recommended)", "Sync-Capsules mit AES-256 + HMAC-Passwort verschlüsseln (empfohlen)"),
                Si(14), Si(92), bodyW, false);
            _chkSyncEncrypt.CheckedChanged += delegate
            {
                if (_loadingSetupUi) return;
                _config.SyncEncryptEnabled = _chkSyncEncrypt.Checked;
                PersistSyncConfig();
                UpdatePassphraseControlsState();
            };
            sCard.Controls.Add(_chkSyncEncrypt);

            sCard.Controls.Add(new Label
            {
                Text = L.T("Shared passphrase (enter the same passphrase on PC & Laptop — stored via Windows DPAPI):",
                    "Gemeinsames Passwort (auf PC & Laptop gleich eingeben — lokal geschützt per Windows DPAPI):"),
                UseMnemonic = false,
                Location = new Point(Si(14), Si(122)),
                Size = new Size(bodyW, Si(16)),
                BackColor = BgCard,
                ForeColor = TextSub,
                Font = new Font("Segoe UI", 7.6f)
            });

            int savePwW = Si(126);
            var pwBox = CreateDarkInputField(Si(14), Si(142), bodyW - savePwW - Si(8), Si(26), true, out _txtPassphrase);
            sCard.Controls.Add(pwBox);

            _btnSavePassphrase = CreateCardGhostButton(L.T("Save Passphrase", "Passwort sichern"), Si(14) + bodyW - savePwW, Si(142), savePwW, Si(26), BgCard);
            _btnSavePassphrase.ForeColor = TextLight;
            _btnSavePassphrase.Click += OnSavePassphraseClick;
            sCard.Controls.Add(_btnSavePassphrase);

            _lblPassStatus = new Label
            {
                Location = new Point(Si(14), Si(174)),
                Size = new Size(bodyW, Si(18)),
                BackColor = BgCard,
                ForeColor = TextDim,
                UseMnemonic = false,
                Font = new Font("Segoe UI", 7.5f)
            };
            sCard.Controls.Add(_lblPassStatus);

            page.Controls.Add(sCard);
            y += sCardH + Si(10);

            page.Controls.Add(new Label
            {
                Text = L.F("Auto-retention: keeps newest {0} capsules (< 2 MB) · Silent background check every {1} min · Zero telemetry.",
                    "Auto-Cleanup: behält die neuesten {0} Capsules (< 2 MB) · Stiller Check alle {1} Min. · Null Telemetrie.",
                    _config.SyncRetentionCount, _config.SyncPollMinutes),
                UseMnemonic = false,
                Location = new Point(pad + Si(2), y),
                Size = new Size(fullW, Si(20)),
                BackColor = BgCard,
                ForeColor = TextDim,
                Font = ObsidianChrome.CreateUiFont(8.8f, false)
            });
        }

        // ====================================================================
        // SEND TAB LOGIC
        // ====================================================================

        private void UpdateSendFlowVisuals()
        {
            var src = FindApp(_sourceAppId);
            var dst = FindApp(_targetAppId);
            SelectedSourceName = src != null ? src.DisplayName : "Source";
            SelectedTargetName = dst != null ? dst.DisplayName : "Target";
            bool isSameAi = string.Equals(_sourceAppId, _targetAppId, StringComparison.OrdinalIgnoreCase);
            Color dstAccent = dst != null ? IconRenderer.ParseHexColor(dst.AccentHex, AccentBlue) : AccentBlue;

            if (_chkGit != null) _chkGit.OnColor = dstAccent;
            if (_chkTurns != null) _chkTurns.OnColor = dstAccent;
            if (_chkOpenFolder != null) _chkOpenFolder.OnColor = dstAccent;

            if (_lblPromptHeader != null)
            {
                if (isSameAi)
                {
                    _lblPromptHeader.Text = L.T("FRESH CHAT · COLD RESET PROMPT (COMPACT · ANTI-CONTEXT-ROT)", "NEUER CHAT · COLD-RESET-PROMPT (KOMPAKT · ANTI-CONTEXT-ROT)");
                    _lblPromptHeader.ForeColor = IconRenderer.VividTint(dstAccent, 0.22f);
                }
                else
                {
                    _lblPromptHeader.Text = L.T("HANDOFF PROMPT (EDITABLE BEFORE COPY OR SYNC)", "HANDOFF-PROMPT (VOR KOPIEREN ODER SYNC EDITIERBAR)");
                    _lblPromptHeader.ForeColor = TextDim;
                }
            }

            if (_activeMode == 0 && _btnFooterPrimary != null)
            {
                _btnFooterPrimary.Text = isSameAi
                    ? L.F("Copy & Fresh {0} →", "Kopieren & Fresh {0} →", SelectedTargetName)
                    : L.F("Copy & Open {0} →", "Kopieren & {0} →", SelectedTargetName);
                _btnFooterPrimary.BackColor = dstAccent;
                _btnFooterPrimary.ForeColor = Color.FromArgb(9, 9, 11);
                _btnFooterPrimary.Invalidate();
            }
        }

        private void UpdateOpenFolderToggleVisibility()
        {
            if (_chkOpenFolder == null) return;
            var dst = FindApp(_targetAppId);
            bool isSameAi = string.Equals(_sourceAppId, _targetAppId, StringComparison.OrdinalIgnoreCase);
            bool supportsFolder = IsIdeTarget(dst) && !isSameAi;
            _chkOpenFolder.Visible = supportsFolder;
            if (supportsFolder)
            {
                string ws = GetEffectiveSendWorkspacePath();
                _chkOpenFolder.Enabled = !string.IsNullOrWhiteSpace(ws) && Directory.Exists(ws);
            }
        }

        private string GetEffectiveSendWorkspacePath()
        {
            if (!string.IsNullOrWhiteSpace(_overrideWorkspacePath)) return _overrideWorkspacePath;
            return _selectedSession != null ? (_selectedSession.WorkspacePath ?? "") : "";
        }

        internal void LoadDemoPreviewState(HandoffSessionSummary demoSession, HandoffGitSnapshot demoGit)
        {
            _loadGeneration++;
            _currentSessions = demoSession != null ? new List<HandoffSessionSummary> { demoSession } : new List<HandoffSessionSummary>();
            _selectedSession = demoSession;
            _currentGit = demoGit ?? new HandoffGitSnapshot();
            _overrideWorkspacePath = demoSession != null ? (demoSession.WorkspacePath ?? "") : "";
            _userEditedPrompt = false;
            if (_sessionPicker != null)
            {
                _sessionPicker.DisplayText = demoSession != null ? demoSession.BuildDropdownLabel() : "";
                _sessionPicker.HasItems = demoSession != null;
            }
            UpdateSendFlowVisuals();
            RebuildSendPromptPreview(true);
        }

        private void BeginLoadSessionsForSource(string appId)
        {
            int gen = ++_loadGeneration;
            var app = FindApp(appId);
            string provKey = app != null ? HandoffService.NormalizeProviderKey(!string.IsNullOrEmpty(app.QuotaProvider) && app.QuotaProvider != "none" ? app.QuotaProvider : app.Id) : "";

            _sessionPicker.DisplayText = L.T("Loading recent sessions...", "Lade letzte Sessions...");
            _sessionPicker.HasItems = false;
            _lblWorkspace.Text = L.T("Scanning local sessions...", "Scanne lokale Sessions...");
            _lblGitBadge.Text = "";

            if (!_userEditedPrompt)
            {
                _suppressPromptEvent = true;
                _txtPrompt.Text = L.T("Reading recent local session & Git context...", "Lese lokale Session & Git-Kontext...");
                _suppressPromptEvent = false;
            }

            Task.Run(delegate
            {
                var sessions = HandoffService.DiscoverRecentSessions(provKey, 8);
                HandoffSessionSummary first = sessions.Count > 0 ? sessions[0] : null;
                string ws = !string.IsNullOrWhiteSpace(_overrideWorkspacePath)
                    ? _overrideWorkspacePath
                    : (first != null ? first.WorkspacePath : "");
                HandoffGitSnapshot git = new HandoffGitSnapshot();
                if (!string.IsNullOrWhiteSpace(ws) && Directory.Exists(ws))
                {
                    try { git = HandoffService.CollectGitSnapshotAsync(ws).GetAwaiter().GetResult(); } catch { }
                }

                try
                {
                    if (IsDisposed) return;
                    BeginInvoke((Action)delegate
                    {
                        if (IsDisposed || gen != _loadGeneration) return;
                        _currentSessions = sessions;
                        _selectedSession = first;
                        _currentGit = git;

                        if (sessions.Count == 0)
                        {
                            _sessionPicker.DisplayText = L.T("No local sessions found — pick a folder below", "Keine lokalen Sessions gefunden — Ordner unten wählen");
                            _sessionPicker.HasItems = false;
                        }
                        else
                        {
                            _sessionPicker.DisplayText = first.BuildDropdownLabel();
                            _sessionPicker.HasItems = true;
                        }
                        RebuildSendPromptPreview(true);
                    });
                }
                catch { }
            });
        }

        private void OnSessionPickerClick(object sender, EventArgs e)
        {
            if (_currentSessions == null || _currentSessions.Count == 0) return;
            var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), Font = new Font("Segoe UI", 8.4f) };
            for (int i = 0; i < _currentSessions.Count; i++)
            {
                int idx = i;
                var sess = _currentSessions[i];
                var item = new ToolStripMenuItem(sess.BuildDropdownLabel());
                item.Checked = (_selectedSession != null && string.Equals(_selectedSession.FilePath, sess.FilePath, StringComparison.OrdinalIgnoreCase));
                item.Click += delegate
                {
                    if (idx < 0 || idx >= _currentSessions.Count) return;
                    _selectedSession = _currentSessions[idx];
                    _sessionPicker.DisplayText = _selectedSession.BuildDropdownLabel();
                    _overrideWorkspacePath = "";
                    _userEditedPrompt = false;
                    RefreshSendGitAsync();
                };
                menu.Items.Add(item);
            }
            menu.Closed += delegate
            {
                if (!IsDisposed && IsHandleCreated) { try { BeginInvoke((Action)delegate { menu.Dispose(); }); } catch { } }
                else { try { menu.Dispose(); } catch { } }
            };
            menu.Show(_sessionPicker, new Point(0, _sessionPicker.Height + 2));
        }

        private void RefreshSendGitAsync()
        {
            int gen = ++_loadGeneration;
            string ws = GetEffectiveSendWorkspacePath();
            _lblWorkspace.Text = string.IsNullOrWhiteSpace(ws) ? L.T("No workspace detected", "Kein Projektordner erkannt") : ShortenPathForDisplay(ws, 44);
            _lblGitBadge.Text = !string.IsNullOrWhiteSpace(ws) ? L.T("Checking Git...", "Prüfe Git...") : "";

            Task.Run(delegate
            {
                HandoffGitSnapshot git = new HandoffGitSnapshot();
                if (!string.IsNullOrWhiteSpace(ws) && Directory.Exists(ws))
                {
                    try { git = HandoffService.CollectGitSnapshotAsync(ws).GetAwaiter().GetResult(); } catch { }
                }
                try
                {
                    if (IsDisposed) return;
                    BeginInvoke((Action)delegate
                    {
                        if (IsDisposed || gen != _loadGeneration) return;
                        _currentGit = git;
                        RebuildSendPromptPreview(true);
                    });
                }
                catch { }
            });
        }

        private void RebuildSendPromptPreview(bool forceOverwrite)
        {
            var opts = new HandoffBuildOptions
            {
                IncludeGitContext = _chkGit != null && _chkGit.Checked,
                IncludeRecentTurns = _chkTurns != null && _chkTurns.Checked,
                IncludeWorkspacePath = true,
                IsFreshChatReset = string.Equals(_sourceAppId, _targetAppId, StringComparison.OrdinalIgnoreCase),
                OverrideWorkspacePath = _overrideWorkspacePath
            };
            var pkg = HandoffService.BuildHandoffPackage(_selectedSession, SelectedSourceName, SelectedTargetName, _currentGit, opts);

            string ws = pkg.EffectiveWorkspacePath ?? "";
            if (string.IsNullOrWhiteSpace(ws))
            {
                _lblWorkspace.Text = L.T("No workspace folder detected", "Kein Projektordner erkannt");
                _lblWorkspace.ForeColor = TextSub;
                _toolTip.SetToolTip(_lblWorkspace, "");
            }
            else
            {
                _lblWorkspace.Text = ShortenPathForDisplay(ws, 44);
                _lblWorkspace.ForeColor = TextLight;
                _toolTip.SetToolTip(_lblWorkspace, ws);
            }

            if (_currentGit != null && _currentGit.IsGitRepo)
            {
                _lblGitBadge.ForeColor = _currentGit.TotalChangedCount > 0 ? AmberWarn : GreenOk;
                _lblGitBadge.Text = _currentGit.TotalChangedCount > 0
                    ? L.F("git: {0} ({1} chg)", "git: {0} ({1} Änd.)", _currentGit.Branch, _currentGit.TotalChangedCount)
                    : ("git: " + _currentGit.Branch + " ✓");
            }
            else
            {
                _lblGitBadge.ForeColor = TextDim;
                _lblGitBadge.Text = string.IsNullOrWhiteSpace(ws) ? "" : L.T("non-git folder", "kein Git-Repo");
            }

            if (pkg.RedactedSecretCount > 0)
            {
                _lblSecurityBadge.ForeColor = GreenOk;
                _lblSecurityBadge.Text = L.F("{0} secret(s) redacted", "{0} Secret(s) entfernt", pkg.RedactedSecretCount);
            }
            else
            {
                _lblSecurityBadge.ForeColor = TextDim;
                _lblSecurityBadge.Text = L.T("Secrets shielded ✓", "Secrets geschützt ✓");
            }

            UpdateOpenFolderToggleVisibility();

            if (forceOverwrite || !_userEditedPrompt)
            {
                _suppressPromptEvent = true;
                _txtPrompt.Text = pkg.Markdown;
                _txtPrompt.SelectionStart = 0;
                _txtPrompt.SelectionLength = 0;
                _suppressPromptEvent = false;
            }
            UpdateTokenLabel(_txtPrompt, _lblTokenCount);
        }

        private void OnPickSendFolderClick(object sender, EventArgs e)
        {
            string picked = BrowseFolder(L.T("Select project folder for handoff & sync", "Projektordner für Handoff & Sync wählen"), GetEffectiveSendWorkspacePath());
            if (!string.IsNullOrEmpty(picked))
            {
                _overrideWorkspacePath = picked;
                _userEditedPrompt = false;
                RefreshSendGitAsync();
            }
        }

        private async void OnPushToSyncClick(object sender, EventArgs e)
        {
            if (string.Equals(_config.SyncMode, "off", StringComparison.OrdinalIgnoreCase))
            {
                SwitchMode(2);
                SetSetupStatus(L.T("Choose 'Private Git Repo' or 'Sync Folder' first to push across PCs.", "Wähle erst 'Privates Git-Repo' oder 'Sync-Ordner', um zwischen PCs zu syncen."), AmberWarn);
                return;
            }

            string pass = _config.SyncEncryptEnabled ? SyncCapsuleService.LoadSavedPassphrase() : "";
            if (_config.SyncEncryptEnabled && string.IsNullOrEmpty(pass))
            {
                SwitchMode(2);
                SetSetupStatus(L.T("Encryption is enabled — please set your Sync Passphrase below first.", "Verschlüsselung ist aktiv — bitte zuerst unten dein Sync-Passwort speichern."), AmberWarn);
                return;
            }

            _btnFooterPushSync.Enabled = false;
            _btnFooterPushSync.Text = L.T("Syncing...", "Sende...");
            _lblFooterStatus.ForeColor = TextSub;
            _lblFooterStatus.Text = L.T("Packing chat & Git WIP diff...", "Verpacke Chat & Git-WIP-Diff...");

            try
            {
                var src = FindApp(_sourceAppId);
                string srcProv = src != null ? (!string.IsNullOrEmpty(src.QuotaProvider) && src.QuotaProvider != "none" ? src.QuotaProvider : src.Id) : _sourceAppId;
                string ws = GetEffectiveSendWorkspacePath();
                bool incWip = _config.SyncIncludeWipCode && (_chkGit == null || _chkGit.Checked);
                bool incTurns = (_chkTurns == null || _chkTurns.Checked);

                var capsule = await SyncCapsuleService.PackCapsuleAsync(_selectedSession, srcProv, SelectedSourceName, ws, incWip, incTurns, "");
                var res = await SyncCapsuleService.PushCapsuleAsync(_config, capsule, pass, null);
                if (IsDisposed) return;

                if (res.Success)
                {
                    _lblFooterStatus.ForeColor = GreenOk;
                    _lblFooterStatus.Text = res.Message;
                    _feedbackTimer.Stop();
                    _feedbackTimer.Start();
                    RefreshInboxAsync(false);
                    NotifySyncStateChanged();
                }
                else
                {
                    _lblFooterStatus.ForeColor = RedDanger;
                    _lblFooterStatus.Text = res.Message;
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                {
                    _lblFooterStatus.ForeColor = RedDanger;
                    _lblFooterStatus.Text = ex.Message;
                }
            }
            finally
            {
                if (!IsDisposed)
                {
                    _btnFooterPushSync.Enabled = true;
                    _btnFooterPushSync.Text = L.T("↑ Push to Sync", "↑ Sync senden");
                }
            }
        }

        private async void OnExportCapsuleClick(object sender, EventArgs e)
        {
            string ws = GetEffectiveSendWorkspacePath();
            string proj = HandoffService.ExtractProjectName(ws, _selectedSession != null ? _selectedSession.ProjectName : "project");
            using (var sfd = new SaveFileDialog
            {
                Filter = "AIOverseer Handoff Capsule (*.amhandoff)|*.amhandoff",
                FileName = proj + "_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".amhandoff",
                Title = L.T("Export Portable Project Sync Capsule", "Portable Project-Sync-Capsule exportieren")
            })
            {
                if (sfd.ShowDialog(this) != DialogResult.OK) return;
                _btnFooterExport.Enabled = false;
                try
                {
                    var src = FindApp(_sourceAppId);
                    string srcProv = src != null ? (!string.IsNullOrEmpty(src.QuotaProvider) && src.QuotaProvider != "none" ? src.QuotaProvider : src.Id) : _sourceAppId;
                    string pass = _config.SyncEncryptEnabled ? SyncCapsuleService.LoadSavedPassphrase() : "";
                    var cap = await SyncCapsuleService.PackCapsuleAsync(_selectedSession, srcProv, SelectedSourceName, ws, _chkGit.Checked, _chkTurns.Checked, "");
                    bool ok = SyncCapsuleService.ExportCapsuleToFile(cap, sfd.FileName, pass);
                    if (!IsDisposed)
                    {
                        _lblFooterStatus.ForeColor = ok ? GreenOk : RedDanger;
                        _lblFooterStatus.Text = ok ? L.T("Capsule exported ✓", "Capsule exportiert ✓") : L.T("Export failed.", "Export fehlgeschlagen.");
                        _feedbackTimer.Stop();
                        _feedbackTimer.Start();
                    }
                }
                finally
                {
                    if (!IsDisposed) _btnFooterExport.Enabled = true;
                }
            }
        }

        // ====================================================================
        // INBOX TAB LOGIC (PULL, INSPECT, SAFE WIP APPLY, RESUME IN ANY AI)
        // ====================================================================

        private async void RefreshInboxAsync(bool fetchRemote)
        {
            _inboxLoadedOnce = true;
            if (_btnInboxSync != null)
            {
                _btnInboxSync.Enabled = false;
                _btnInboxSync.Text = L.T("Syncing...", "Lädt...");
            }

            try
            {
                string pass = SyncCapsuleService.LoadSavedPassphrase();
                var list = await SyncCapsuleService.PullInboxCapsulesAsync(_config, pass, fetchRemote, null);
                if (IsDisposed) return;

                _inboxCapsules = list ?? new List<SyncCapsule>();
                UpdateInboxTabBadge();
                PopulateInboxList();
                NotifySyncStateChanged();
            }
            catch { }
            finally
            {
                if (!IsDisposed && _btnInboxSync != null)
                {
                    _btnInboxSync.Enabled = true;
                    _btnInboxSync.Text = L.T("↻ Sync Now", "↻ Sync jetzt");
                }
            }
        }

        private void PopulateInboxList()
        {
            string prevId = !string.IsNullOrEmpty(_preselectCapsuleId)
                ? _preselectCapsuleId
                : (_selectedCapsule != null ? _selectedCapsule.CapsuleId : null);
            _preselectCapsuleId = null;

            _lstInbox.BeginUpdate();
            _lstInbox.Items.Clear();
            foreach (var c in _inboxCapsules)
            {
                _lstInbox.Items.Add(c);
            }
            _lstInbox.EndUpdate();

            if (_lblInboxEmpty != null) _lblInboxEmpty.Visible = (_inboxCapsules.Count == 0);
            if (_lstInbox != null) _lstInbox.Visible = (_inboxCapsules.Count > 0);
            if (_inboxCapsules.Count == 0)
            {
                _selectedCapsule = null;
                _lblInboxLocalPath.Text = string.Equals(_config.SyncMode, "off", StringComparison.OrdinalIgnoreCase)
                    ? L.T("Sync not configured — open 'Sync Setup' or click 'Import…'", "Sync nicht eingerichtet — 'Sync-Setup' öffnen oder 'Import…' nutzen")
                    : L.T("Inbox is empty — push a capsule from PC or Laptop to sync", "Inbox ist leer — sende eine Capsule vom PC oder Laptop");
                _lblInboxRepoStatus.Text = "";
                _btnInboxApplyCode.Enabled = false;
                _btnInboxDelete.Enabled = false;
                _txtInboxPrompt.Text = "";
                UpdateTokenLabel(_txtInboxPrompt, _lblInboxTokenCount);
                return;
            }

            int selIdx = 0;
            if (!string.IsNullOrEmpty(prevId))
            {
                for (int i = 0; i < _inboxCapsules.Count; i++)
                {
                    if (string.Equals(_inboxCapsules[i].CapsuleId, prevId, StringComparison.OrdinalIgnoreCase))
                    {
                        selIdx = i;
                        break;
                    }
                }
            }
            _lstInbox.SelectedIndex = selIdx;
        }

        private void OnDrawInboxItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _lstInbox.Items.Count) return;
            var cap = _lstInbox.Items[e.Index] as SyncCapsule;
            if (cap == null) return;

            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            bool sel = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            using (var bg = new SolidBrush(BgInput))
            {
                g.FillRectangle(bg, e.Bounds);
            }

            var r = new RectangleF(e.Bounds.X + S(2), e.Bounds.Y + S(2), e.Bounds.Width - S(4), e.Bounds.Height - S(4));
            using (var path = IconRenderer.CreateRoundedRect(r, S(7)))
            using (var fill = new SolidBrush(sel ? Color.FromArgb(28, 28, 34) : BgCard))
            using (var pen = new Pen(sel ? AccentBlue : BorderSubtle, 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }

            // Source AI color dot
            var matchedApp = FindApp(cap.SourceProviderId);
            Color dotCol = matchedApp != null ? IconRenderer.ParseHexColor(matchedApp.AccentHex, AccentBlue) : AccentBlue;
            using (var db = new SolidBrush(cap.IsLocked ? AmberWarn : dotCol))
            {
                g.FillEllipse(db, r.X + S(10), r.Y + S(10), S(7), S(7));
            }

            string age = HandoffService.FormatRelativeAge(cap.GetCreatedUtc());
            string originBadge = cap.IsFromCurrentMachine
                ? L.F("This PC · {0}", "Dieser PC · {0}", cap.SourceDisplayName ?? "AI")
                : string.Format("{0} · {1}", cap.SourceMachine ?? "PC", cap.SourceDisplayName ?? "AI");
            string titleLine = (cap.IsLocked ? "🔒 " : "") + (cap.ProjectName ?? "Project") + "   ·   " + originBadge;

            string subLine;
            if (cap.IsLocked)
            {
                subLine = cap.LockedReason ?? L.T("Encrypted — enter passphrase in Sync Setup", "Verschlüsselt — Passwort im Sync-Setup eingeben");
            }
            else
            {
                string wipInfo = cap.HasWipCode()
                    ? L.F(" · WIP: {0} mod, {1} new", " · WIP: {0} geänd., {1} neu", cap.WipFileCount, cap.UntrackedFiles.Count)
                    : "";
                string br = !string.IsNullOrWhiteSpace(cap.GitBranch) ? ("[" + cap.GitBranch + "] ") : "";
                subLine = br + (string.IsNullOrWhiteSpace(cap.SessionTitle) ? L.T("Synced session", "Gesyncte Session") : cap.SessionTitle) + wipInfo;
            }

            using (var f1 = new Font("Segoe UI Semibold", 8.2f, FontStyle.Regular))
            using (var f2 = new Font("Segoe UI", 7.4f))
            using (var b1 = new SolidBrush(TextLight))
            using (var b2 = new SolidBrush(cap.IsLocked ? AmberWarn : TextDim))
            using (var sfL = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            using (var sfR = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                float ageW = S(78);
                g.DrawString(titleLine, f1, b1, new RectangleF(r.X + S(23), r.Y + S(3), r.Width - S(30) - ageW, S(16)), sfL);
                g.DrawString(age, f2, b2, new RectangleF(r.Right - ageW - S(8), r.Y + S(3), ageW, S(16)), sfR);
                g.DrawString(subLine, f2, b2, new RectangleF(r.X + S(23), r.Y + S(19), r.Width - S(32), S(14)), sfL);
            }
        }

        private async void OnInboxSelectionChanged(object sender, EventArgs e)
        {
            int idx = _lstInbox.SelectedIndex;
            if (idx < 0 || idx >= _inboxCapsules.Count) return;

            _selectedCapsule = _inboxCapsules[idx];
            _inboxApplyNote = "";
            _btnInboxDelete.Enabled = !string.IsNullOrWhiteSpace(_selectedCapsule.FilePath);

            if (_selectedCapsule.IsLocked)
            {
                _inboxLocalWorkspace = "";
                _lblInboxLocalPath.Text = L.T("🔒 Locked Capsule", "🔒 Verschlüsselte Capsule");
                _lblInboxRepoStatus.ForeColor = AmberWarn;
                _lblInboxRepoStatus.Text = _selectedCapsule.LockedReason ?? "";
                _btnInboxApplyCode.Enabled = false;
                _txtInboxPrompt.Text = L.T(
                    "This capsule is AES-256 encrypted.\r\n\r\nOpen the 'Sync Setup' tab, save your shared Sync Passphrase, and click '↻ Sync Now' to unlock it.",
                    "Diese Capsule ist AES-256 verschlüsselt.\r\n\r\nÖffne den Tab 'Sync-Setup', speichere euer gemeinsames Sync-Passwort und klicke auf '↻ Sync jetzt'.");
                UpdateTokenLabel(_txtInboxPrompt, _lblInboxTokenCount);
                return;
            }

            // Resolve local repo path & inspect Git safety status asynchronously
            var cap = _selectedCapsule;
            _lblInboxLocalPath.Text = L.T("Locating local project repo...", "Suche lokales Projekt-Repo...");
            _lblInboxRepoStatus.Text = "";
            RebuildInboxPromptPreview();

            string resolved = await Task.Run(delegate { return SyncCapsuleService.ResolveLocalProjectPath(cap, null); });
            if (IsDisposed || _selectedCapsule != cap) return;
            _inboxLocalWorkspace = resolved ?? "";
            await InspectInboxLocalRepoAsync();
        }

        private async Task InspectInboxLocalRepoAsync()
        {
            var cap = _selectedCapsule;
            if (cap == null || cap.IsLocked) return;

            if (string.IsNullOrWhiteSpace(_inboxLocalWorkspace))
            {
                _lblInboxLocalPath.Text = L.T("Project folder not matched yet — click 'Folder…' to locate", "Projektordner noch nicht zugeordnet — auf 'Ordner…' klicken");
                _lblInboxLocalPath.ForeColor = AmberWarn;
                _lblInboxRepoStatus.ForeColor = TextDim;
                _lblInboxRepoStatus.Text = !string.IsNullOrWhiteSpace(cap.GitRemoteUrl) ? ("Remote: " + cap.GitRemoteUrl) : "";
                _btnInboxApplyCode.Enabled = false;
            }
            else
            {
                _lblInboxLocalPath.Text = ShortenPathForDisplay(_inboxLocalWorkspace, 48);
                _lblInboxLocalPath.ForeColor = TextLight;
                _toolTip.SetToolTip(_lblInboxLocalPath, _inboxLocalWorkspace);

                var insp = await SyncCapsuleService.InspectTargetRepoAsync(_inboxLocalWorkspace, cap);
                if (IsDisposed || _selectedCapsule != cap) return;

                _lblInboxRepoStatus.ForeColor = insp.IsDirty ? AmberWarn : (insp.IsGitRepo ? GreenOk : TextDim);
                _lblInboxRepoStatus.Text = cap.HasWipCode()
                    ? insp.Summary
                    : L.T("Chat-only capsule (no WIP diff attached)", "Reine Chat-Capsule (kein WIP-Diff angehängt)");
                _btnInboxApplyCode.Enabled = cap.HasWipCode() && insp.IsGitRepo;
            }

            UpdateInboxOpenFolderVisibility();
            RebuildInboxPromptPreview();
        }

        private void RebuildInboxPromptPreview()
        {
            if (_selectedCapsule == null || _selectedCapsule.IsLocked) return;
            var dst = FindApp(_inboxTargetAppId);
            string dstName = dst != null ? dst.DisplayName : "Target AI";
            string md = SyncCapsuleService.BuildResumeMarkdown(_selectedCapsule, dstName, _inboxLocalWorkspace, _inboxApplyNote);

            _txtInboxPrompt.Text = md;
            _txtInboxPrompt.SelectionStart = 0;
            _txtInboxPrompt.SelectionLength = 0;
            UpdateTokenLabel(_txtInboxPrompt, _lblInboxTokenCount);
        }

        private void UpdateInboxPrimaryButton()
        {
            var dst = FindApp(_inboxTargetAppId);
            string dstName = dst != null ? dst.DisplayName : "Target";
            if (_activeMode == 1 && _btnFooterPrimary != null)
            {
                _btnFooterPrimary.Text = L.F("Resume in {0}", "In {0} fortsetzen", dstName);
            }
        }

        private void UpdateInboxOpenFolderVisibility()
        {
            if (_chkInboxOpenFolder == null) return;
            var dst = FindApp(_inboxTargetAppId);
            bool ide = IsIdeTarget(dst);
            _chkInboxOpenFolder.Visible = ide;
            if (ide)
            {
                _chkInboxOpenFolder.Enabled = !string.IsNullOrWhiteSpace(_inboxLocalWorkspace) && Directory.Exists(_inboxLocalWorkspace);
            }
        }

        private async void OnPickInboxFolderClick(object sender, EventArgs e)
        {
            if (_selectedCapsule == null || _selectedCapsule.IsLocked) return;
            string picked = BrowseFolder(L.T("Locate local folder for this project", "Lokalen Ordner für dieses Projekt wählen"), _inboxLocalWorkspace);
            if (!string.IsNullOrEmpty(picked))
            {
                _inboxLocalWorkspace = picked;
                SyncCapsuleService.RememberProjectMapping(_selectedCapsule, picked);
                await InspectInboxLocalRepoAsync();
            }
        }

        private async void OnApplyInboxCodeClick(object sender, EventArgs e)
        {
            if (_selectedCapsule == null || _selectedCapsule.IsLocked || string.IsNullOrWhiteSpace(_inboxLocalWorkspace)) return;
            _btnInboxApplyCode.Enabled = false;
            _btnInboxApplyCode.Text = L.T("Applying...", "Wende an...");
            try
            {
                var res = await SyncCapsuleService.ApplyCapsuleCodeAsync(_inboxLocalWorkspace, _selectedCapsule, _chkInboxSafeBranch.Checked);
                if (IsDisposed) return;

                _lblInboxRepoStatus.ForeColor = res.Success ? GreenOk : RedDanger;
                _lblInboxRepoStatus.Text = res.Message;
                if (res.Success)
                {
                    _inboxApplyNote = res.Message;
                    RebuildInboxPromptPreview();
                }
            }
            finally
            {
                if (!IsDisposed)
                {
                    _btnInboxApplyCode.Text = L.T("Apply WIP Code", "WIP-Code anwenden");
                    _btnInboxApplyCode.Enabled = _selectedCapsule != null && !_selectedCapsule.IsLocked && _selectedCapsule.HasWipCode();
                }
            }
        }

        private void OnImportCapsuleClick(object sender, EventArgs e)
        {
            using (var ofd = new OpenFileDialog
            {
                Filter = "AIOverseer Handoff Capsule (*.amhandoff)|*.amhandoff|All files (*.*)|*.*",
                Title = L.T("Import Project Sync Capsule", "Project-Sync-Capsule importieren")
            })
            {
                if (ofd.ShowDialog(this) != DialogResult.OK) return;
                string pass = SyncCapsuleService.LoadSavedPassphrase();
                var cap = SyncCapsuleService.ImportCapsuleFromFile(ofd.FileName, pass);
                if (cap == null)
                {
                    MessageBox.Show(this, L.T("Could not read this .amhandoff file.", "Diese .amhandoff-Datei konnte nicht gelesen werden."), "AIOverseer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                _inboxCapsules.Insert(0, cap);
                _preselectCapsuleId = cap.CapsuleId;
                PopulateInboxList();
                UpdateInboxTabBadge();
            }
        }

        private async void OnDeleteInboxCapsuleClick(object sender, EventArgs e)
        {
            if (_selectedCapsule == null || string.IsNullOrWhiteSpace(_selectedCapsule.FilePath)) return;
            var cap = _selectedCapsule;
            _btnInboxDelete.Enabled = false;
            var res = await SyncCapsuleService.DeleteCapsuleAsync(_config, cap, null);
            if (IsDisposed) return;
            if (res.Success)
            {
                _inboxCapsules.Remove(cap);
                PopulateInboxList();
                UpdateInboxTabBadge();
                NotifySyncStateChanged();
            }
            else
            {
                _lblInboxRepoStatus.ForeColor = RedDanger;
                _lblInboxRepoStatus.Text = res.Message;
                _btnInboxDelete.Enabled = true;
            }
        }

        // ====================================================================
        // SYNC SETUP TAB LOGIC
        // ====================================================================

        private void LoadSetupValues()
        {
            _loadingSetupUi = true;
            try
            {
                string mode = (_config.SyncMode ?? "off").Trim().ToLowerInvariant();
                _segTransport.SelectedIndex = mode == "git" ? 1 : (mode == "folder" ? 2 : 0);
                _txtGitUrl.Text = _config.SyncGitRepoUrl ?? "";
                _txtSyncFolder.Text = !string.IsNullOrWhiteSpace(_config.SyncFolderPath)
                    ? _config.SyncFolderPath
                    : SyncCapsuleService.DetectDefaultCloudSyncFolder();
                _chkSyncWipCode.Checked = _config.SyncIncludeWipCode;
                _chkSyncEncrypt.Checked = _config.SyncEncryptEnabled;

                UpdateTransportSubPanels();
                UpdatePassphraseControlsState();

                if (mode == "git" && !string.IsNullOrWhiteSpace(_config.SyncGitRepoUrl))
                {
                    SetSetupStatus(L.F("Connected: Git Sync ({0}) ✓", "Verbunden: Git-Sync ({0}) ✓", SyncCapsuleService.NormalizeGitRemote(_config.SyncGitRepoUrl)), GreenOk);
                }
                else if (mode == "folder" && !string.IsNullOrWhiteSpace(_config.SyncFolderPath))
                {
                    SetSetupStatus(L.F("Connected: Folder Sync ({0}) ✓", "Verbunden: Ordner-Sync ({0}) ✓", _config.SyncFolderPath), GreenOk);
                }
                else
                {
                    SetSetupStatus(L.T("Sync is currently off (local AI handoff still works).", "Sync ist aktuell aus (lokaler AI-Handoff funktioniert trotzdem)."), TextDim);
                }
            }
            finally
            {
                _loadingSetupUi = false;
            }
        }

        private void OnTransportSegmentChanged(object sender, EventArgs e)
        {
            UpdateTransportSubPanels();
            if (_loadingSetupUi) return;

            if (_segTransport.SelectedIndex == 0)
            {
                _config.SyncMode = "off";
                PersistSyncConfig();
                SetSetupStatus(L.T("Cross-device Sync turned off.", "Geräte-Sync deaktiviert."), TextDim);
                NotifySyncStateChanged();
            }
        }

        private void UpdateTransportSubPanels()
        {
            int idx = _segTransport.SelectedIndex;
            _pnlOffHint.Visible = (idx == 0);
            _pnlGitSetup.Visible = (idx == 1);
            _pnlFolderSetup.Visible = (idx == 2);
        }

        private void UpdatePassphraseControlsState()
        {
            bool hasPw = SyncCapsuleService.HasSavedPassphrase();
            _txtPassphrase.Enabled = _chkSyncEncrypt.Checked;
            _btnSavePassphrase.Enabled = _chkSyncEncrypt.Checked;
            if (!_chkSyncEncrypt.Checked)
            {
                _lblPassStatus.ForeColor = TextDim;
                _lblPassStatus.Text = L.T("Encryption off (API keys/secrets are still auto-redacted).", "Verschlüsselung aus (API-Keys/Secrets werden trotzdem automatisch entfernt).");
            }
            else if (hasPw)
            {
                _lblPassStatus.ForeColor = GreenOk;
                _lblPassStatus.Text = L.T("Passphrase saved securely via Windows DPAPI ✓ (enter new text above to change)", "Passwort sicher per Windows DPAPI gespeichert ✓ (oben neu eingeben zum Ändern)");
            }
            else
            {
                _lblPassStatus.ForeColor = AmberWarn;
                _lblPassStatus.Text = L.T("Enter a passphrase above and click 'Save Passphrase'.", "Oben ein Passwort eingeben und auf 'Passwort sichern' klicken.");
            }
        }

        private void SetSetupStatus(string msg, Color color)
        {
            if (_lblSetupStatus == null || IsDisposed) return;
            _lblSetupStatus.ForeColor = color;
            _lblSetupStatus.Text = msg ?? "";
        }

        private async void OnAutoConnectGitHubClick(object sender, EventArgs e)
        {
            _btnAutoGitHub.Enabled = false;
            _btnConnectGitUrl.Enabled = false;
            SetSetupStatus(L.T("Connecting private GitHub repo 'aioverseer-sync'...", "Verbinde privates GitHub-Repo 'aioverseer-sync'..."), TextSub);

            try
            {
                var res = await SyncCapsuleService.AutoConnectGitHubSyncAsync("aioverseer-sync");
                if (IsDisposed) return;
                if (res.Success)
                {
                    _config.SyncMode = "git";
                    _config.SyncGitRepoUrl = res.RepoUrl;
                    _txtGitUrl.Text = res.RepoUrl;
                    PersistSyncConfig();
                    SetSetupStatus(res.Message + " (" + SyncCapsuleService.NormalizeGitRemote(res.RepoUrl) + ")", GreenOk);
                    RefreshInboxAsync(true);
                }
                else
                {
                    SetSetupStatus(res.Message, RedDanger);
                }
            }
            finally
            {
                if (!IsDisposed)
                {
                    _btnAutoGitHub.Enabled = true;
                    _btnConnectGitUrl.Enabled = true;
                }
            }
        }

        private async void OnConnectGitUrlClick(object sender, EventArgs e)
        {
            string url = (_txtGitUrl.Text ?? "").Trim();
            if (!SyncCapsuleService.IsSafeGitUrl(url))
            {
                SetSetupStatus(L.T("Please enter a valid https:// or ssh/git@ repository URL.", "Bitte eine gültige https://- oder ssh/git@-Repo-URL eingeben."), RedDanger);
                return;
            }

            _btnAutoGitHub.Enabled = false;
            _btnConnectGitUrl.Enabled = false;
            SetSetupStatus(L.T("Cloning & verifying Git sync repo...", "Klone & prüfe Git-Sync-Repo..."), TextSub);

            try
            {
                var res = await SyncCapsuleService.ConnectGitRepoUrlAsync(url, null);
                if (IsDisposed) return;
                if (res.Success)
                {
                    _config.SyncMode = "git";
                    _config.SyncGitRepoUrl = res.RepoUrl;
                    PersistSyncConfig();
                    SetSetupStatus(res.Message, GreenOk);
                    RefreshInboxAsync(true);
                }
                else
                {
                    SetSetupStatus(res.Message, RedDanger);
                }
            }
            finally
            {
                if (!IsDisposed)
                {
                    _btnAutoGitHub.Enabled = true;
                    _btnConnectGitUrl.Enabled = true;
                }
            }
        }

        private void OnBrowseSyncFolderClick(object sender, EventArgs e)
        {
            string picked = BrowseFolder(L.T("Select Sync Folder (e.g. OneDrive, Dropbox, Syncthing)", "Sync-Ordner wählen (z. B. OneDrive, Dropbox, Syncthing)"), _txtSyncFolder.Text);
            if (!string.IsNullOrEmpty(picked))
            {
                _txtSyncFolder.Text = picked;
            }
        }

        private void OnApplySyncFolderClick(object sender, EventArgs e)
        {
            string dir = (_txtSyncFolder.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(dir))
            {
                SetSetupStatus(L.T("Please choose a folder path first.", "Bitte zuerst einen Ordnerpfad wählen."), RedDanger);
                return;
            }
            try
            {
                Directory.CreateDirectory(Path.Combine(dir, "capsules"));
                _config.SyncMode = "folder";
                _config.SyncFolderPath = dir;
                PersistSyncConfig();
                SetSetupStatus(L.F("Folder Sync enabled ({0}) ✓", "Ordner-Sync aktiviert ({0}) ✓", dir), GreenOk);
                RefreshInboxAsync(false);
            }
            catch (Exception ex)
            {
                SetSetupStatus(ex.Message, RedDanger);
            }
        }

        private void OnSavePassphraseClick(object sender, EventArgs e)
        {
            string pw = _txtPassphrase.Text ?? "";
            if (pw.Length < 4)
            {
                _lblPassStatus.ForeColor = RedDanger;
                _lblPassStatus.Text = L.T("Use at least 4 characters for your Sync Passphrase.", "Bitte mindestens 4 Zeichen für dein Sync-Passwort verwenden.");
                return;
            }
            SyncCapsuleService.SavePassphrase(pw);
            _txtPassphrase.Text = "";
            UpdatePassphraseControlsState();
            RefreshInboxAsync(false);
        }

        private void PersistSyncConfig()
        {
            if (_saveConfigCallback != null)
            {
                try { _saveConfigCallback(_config); } catch { }
            }
            else
            {
                ConfigManager.Save(_config);
            }
        }

        private void NotifySyncStateChanged()
        {
            if (_syncStateChangedCallback != null)
            {
                try { _syncStateChangedCallback(); } catch { }
            }
        }

        // ====================================================================
        // FOOTER ACTIONS (COPY ONLY / PRIMARY HANDOFF / RESUME / DONE)
        // ====================================================================

        private bool CopyTextToClipboardSafe(string raw)
        {
            string trimmed = (raw ?? "").Trim();
            if (string.IsNullOrEmpty(trimmed)) return false;
            int r;
            string safe = HandoffService.RedactSecrets(trimmed, out r);
            CopiedPrompt = safe;
            try { Clipboard.SetText(safe, TextDataFormat.UnicodeText); return true; }
            catch
            {
                try { Clipboard.SetDataObject(safe, true, 5, 40); return true; }
                catch { return false; }
            }
        }

        private void OnCopyOnlyFooterClick(object sender, EventArgs e)
        {
            string srcText = _activeMode == 1 ? _txtInboxPrompt.Text : _txtPrompt.Text;
            if (CopyTextToClipboardSafe(srcText))
            {
                _btnFooterCopyOnly.Text = L.T("Copied ✓", "Kopiert ✓");
                _btnFooterCopyOnly.ForeColor = GreenOk;
                _feedbackTimer.Stop();
                _feedbackTimer.Start();
            }
        }

        private void OnPrimaryFooterClick(object sender, EventArgs e)
        {
            if (_activeMode == 2)
            {
                DialogResult = DialogResult.Cancel;
                Close();
                return;
            }

            if (_activeMode == 1)
            {
                if (_selectedCapsule == null || _selectedCapsule.IsLocked) return;
                if (!CopyTextToClipboardSafe(_txtInboxPrompt.Text)) return;

                SyncCapsuleService.MarkCapsuleDismissed(_selectedCapsule.CapsuleId);
                NotifySyncStateChanged();

                SelectedSourceName = _selectedCapsule.SourceDisplayName ?? "Synced";
                var dst = FindApp(_inboxTargetAppId);
                SelectedTargetName = dst != null ? dst.DisplayName : "Target";
                bool openFolder = _chkInboxOpenFolder != null && _chkInboxOpenFolder.Visible && _chkInboxOpenFolder.Enabled && _chkInboxOpenFolder.Checked;
                string ws = _inboxLocalWorkspace;
                string targetId = _inboxTargetAppId;

                DialogResult = DialogResult.OK;
                Close();
                if (_openTargetCallback != null) { try { _openTargetCallback(targetId, ws, openFolder); } catch { } }
                return;
            }

            // Tab 0: Local Send & Open
            if (!CopyTextToClipboardSafe(_txtPrompt.Text)) return;
            string sendWs = GetEffectiveSendWorkspacePath();
            bool sendOpenFolder = _chkOpenFolder != null && _chkOpenFolder.Visible && _chkOpenFolder.Enabled && _chkOpenFolder.Checked;
            string sendTarget = _targetAppId;

            DialogResult = DialogResult.OK;
            Close();
            if (_openTargetCallback != null) { try { _openTargetCallback(sendTarget, sendWs, sendOpenFolder); } catch { } }
        }

        private void OnDialogKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                Close();
                e.Handled = true;
            }
            else if (e.Control && e.KeyCode == Keys.Enter && _activeMode != 2)
            {
                OnPrimaryFooterClick(this, EventArgs.Empty);
                e.Handled = true;
            }
        }

        // ====================================================================
        // SHARED UI FACTORY HELPERS
        // ====================================================================

        private Label CreateRowLabel(string text, int x, int y, int w, int h)
        {
            return new Label
            {
                Text = text,
                UseMnemonic = false,
                Location = new Point(x, y),
                Size = new Size(w, h),
                BackColor = BgCard,
                ForeColor = TextDim,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = ObsidianChrome.CreateUiFont(8.3f, true)
            };
        }

        private HandoffButton CreateCardGhostButton(string text, int x, int y, int w, int h, Color backdrop)
        {
            return new HandoffButton
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(w, h),
                BackColor = Color.FromArgb(24, 24, 29),
                ForeColor = TextSub,
                BorderColor = BorderSubtle,
                CornerBackdrop = backdrop,
                CornerRadius = S(6),
                Font = ObsidianChrome.CreateUiFont(8.8f, false)
            };
        }

        private Panel CreateDarkInputField(int x, int y, int w, int h, bool password, out TextBox innerBox)
        {
            var host = new DoubleBufferedPanel
            {
                Location = new Point(x, y),
                Size = new Size(w, h),
                BackColor = BgCard
            };
            host.Paint += delegate(object s, PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(BgCard);
                var rect = new RectangleF(0.5f, 0.5f, host.Width - 1f, host.Height - 1f);
                using (var p = IconRenderer.CreateRoundedRect(rect, S(6)))
                using (var br = new SolidBrush(BgInput))
                using (var pen = new Pen(BorderSubtle, 1f))
                {
                    g.FillPath(br, p);
                    g.DrawPath(pen, p);
                }
            };
            var tb = new TextBox
            {
                Location = new Point(Si(8), Si(5)),
                Size = new Size(Math.Max(20, w - Si(16)), Math.Max(14, h - Si(8))),
                BackColor = BgInput,
                ForeColor = TextLight,
                BorderStyle = BorderStyle.None,
                UseSystemPasswordChar = password,
                Font = new Font("Segoe UI", 8.4f)
            };
            host.Controls.Add(tb);
            innerBox = tb;
            return host;
        }

        private TextBox CreateDarkPromptBox(int x, int y, int w, int h)
        {
            var tb = new TextBox
            {
                Location = new Point(x, y),
                Size = new Size(w, h),
                Multiline = true,
                WordWrap = true,
                ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.None,
                BackColor = BgInput,
                ForeColor = Color.FromArgb(234, 234, 240),
                Font = ObsidianChrome.CreateMonoFont(9.6f),
                AcceptsReturn = true
            };
            tb.HandleCreated += delegate { try { SetWindowTheme(tb.Handle, "DarkMode_Explorer", null); } catch { } };
            return tb;
        }

        private ModernToggleSwitch CreateInlineToggle(string text, int x, int y, int width, bool isChecked)
        {
            return new ModernToggleSwitch
            {
                Text = text,
                Checked = isChecked,
                Location = new Point(x, y),
                Size = new Size(width, Si(24)),
                BackColor = BgCard,
                ForeColor = TextSub,
                OnColor = AccentBlue,
                OnKnobColor = Color.FromArgb(250, 250, 250),
                DpiScale = _scale,
                Font = ObsidianChrome.CreateUiFont(8.8f, false)
            };
        }

        private Panel CreateFintechCard(int x, int y, int w, int h)
        {
            var p = new DoubleBufferedPanel
            {
                Location = new Point(x, y),
                Size = new Size(w, h),
                BackColor = BgCard
            };
            p.Paint += delegate(object s, PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Color fill = p.BackColor;
                g.Clear(BgCard);
                if (fill != BgCard)
                {
                    var rect = new RectangleF(0.5f, 0.5f, p.Width - 1f, p.Height - 1f);
                    using (var path = IconRenderer.CreateRoundedRect(rect, S(8)))
                    using (var br = new SolidBrush(fill))
                    using (var pen = new Pen(DividerHairline, 1f))
                    {
                        g.FillPath(br, path);
                        g.DrawPath(pen, path);
                    }
                }
                else
                {
                    using (var pen = new Pen(DividerHairline, 1f))
                    {
                        g.DrawLine(pen, 0, p.Height - 1, p.Width, p.Height - 1);
                    }
                }
            };
            return p;
        }

        private string BrowseFolder(string description, string initialPath)
        {
            using (var fbd = new FolderBrowserDialog { Description = description, ShowNewFolderButton = true })
            {
                if (!string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath))
                {
                    fbd.SelectedPath = initialPath;
                }
                return fbd.ShowDialog(this) == DialogResult.OK ? fbd.SelectedPath : "";
            }
        }

        private static void UpdateTokenLabel(TextBox tb, Label lbl)
        {
            if (tb == null || lbl == null) return;
            int chars = (tb.Text ?? "").Length;
            int estTokens = Math.Max(0, (int)Math.Ceiling(chars / 4.0));
            lbl.Text = L.F("~{0:N0} tokens · {1:N0} chars", "~{0:N0} Tokens · {1:N0} Zeichen", estTokens, chars);
        }

        private static string ShortenPathForDisplay(string path, int maxLen)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length <= maxLen) return path ?? "";
            try
            {
                string leaf = Path.GetFileName(path.TrimEnd('\\', '/'));
                string parent = Path.GetDirectoryName(path.TrimEnd('\\', '/'));
                string parentLeaf = !string.IsNullOrEmpty(parent) ? Path.GetFileName(parent.TrimEnd('\\', '/')) : "";
                string compact = string.IsNullOrEmpty(parentLeaf) ? ("…\\" + leaf) : ("…\\" + parentLeaf + "\\" + leaf);
                return TextHelpers.TruncateSafe(compact, maxLen, "…");
            }
            catch { return TextHelpers.TruncateSafe(path, maxLen, "…"); }
        }

        // ====================================================================
        // CUSTOM FINTECH CONTROLS
        // ====================================================================

        private class AgentPillStrip : Control
        {
            private readonly List<TrackedAppProfile> _apps;
            private readonly Dictionary<string, ProviderQuota> _quotas;
            private readonly float _scale;
            private readonly bool _isSource;
            private string _selectedAppId;
            private int _hoverIndex = -1;

            public event EventHandler SelectionChanged;

            public string SelectedAppId
            {
                get { return _selectedAppId; }
                set
                {
                    if (!string.Equals(_selectedAppId, value, StringComparison.OrdinalIgnoreCase))
                    {
                        _selectedAppId = value;
                        Invalidate();
                    }
                }
            }

            public AgentPillStrip(List<TrackedAppProfile> apps, Dictionary<string, ProviderQuota> quotas, float scale, bool isSource)
            {
                _apps = apps ?? new List<TrackedAppProfile>();
                _quotas = quotas ?? new Dictionary<string, ProviderQuota>(StringComparer.OrdinalIgnoreCase);
                _scale = Math.Max(1.0f, scale);
                _isSource = isSource;
                Cursor = Cursors.Hand;
                BackColor = BgCard;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            }

            private int VisibleCount { get { return Math.Min(5, _apps.Count); } }

            private int HitIndex(int x)
            {
                int n = VisibleCount;
                if (n <= 0) return -1;
                float gap = 5f * _scale;
                float pillW = (Width - gap * (n - 1)) / n;
                for (int i = 0; i < n; i++)
                {
                    float px = i * (pillW + gap);
                    if (x >= px && x <= px + pillW) return i;
                }
                return -1;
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
                if (e.Button != MouseButtons.Left) return;
                int idx = HitIndex(e.X);
                if (idx >= 0 && idx < VisibleCount)
                {
                    _selectedAppId = _apps[idx].Id;
                    Invalidate();
                    var h = SelectionChanged;
                    if (h != null) h(this, EventArgs.Empty);
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(BgCard);

                int n = VisibleCount;
                if (n <= 0) return;

                float s = _scale;
                float gap = 5f * s;
                float pillW = (Width - gap * (n - 1)) / n;

                using (var fName = ObsidianChrome.CreateUiFont(9.1f, true))
                using (var fPct = ObsidianChrome.CreateUiFont(8.6f, true))
                {
                    for (int i = 0; i < n; i++)
                    {
                        var app = _apps[i];
                        bool sel = string.Equals(app.Id, _selectedAppId, StringComparison.OrdinalIgnoreCase);
                        bool hov = (i == _hoverIndex && !sel);
                        Color accent = IconRenderer.ParseHexColor(app.AccentHex, AccentBlue);

                        var r = new RectangleF(i * (pillW + gap) + 0.5f, 0.5f, pillW - 1f, Height - 1f);
                        Color bg = sel ? Color.FromArgb(28, 28, 34) : (hov ? BgHover : BgInput);
                        Color border = sel ? Color.FromArgb(200, accent.R, accent.G, accent.B) : BorderSubtle;

                        using (var p = IconRenderer.CreateRoundedRect(r, 7f * s))
                        using (var br = new SolidBrush(bg))
                        using (var pen = new Pen(border, sel ? 1.25f : 1f))
                        {
                            g.FillPath(br, p);
                            g.DrawPath(pen, p);
                        }

                        float iconSz = 14.5f * s;
                        var iconRect = new RectangleF(r.X + 8f * s, r.Y + (r.Height - iconSz) / 2f, iconSz, iconSz);
                        BrandIcons.DrawBrandGlyph(g, app, iconRect, accent, false);

                        ProviderQuota q = null;
                        bool hasPct = !_isSource && _quotas.TryGetValue(app.Id, out q) && q != null && q.Primary != null;
                        string pctStr = hasPct ? string.Format("{0:0}%", q.Primary.RemainingPercent) : "";
                        float pctW = hasPct ? (ObsidianChrome.MeasureCrispText(g, pctStr, fPct).Width + 4f * s) : 0f;

                        float txtX = iconRect.Right + 6f * s;
                        float txtW = Math.Max(10f, r.Right - txtX - pctW - 6f * s);
                        ObsidianChrome.DrawCrispText(g, app.DisplayName, fName, new RectangleF(txtX, r.Y, txtW, r.Height),
                            sel ? TextLight : TextSub, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);

                        if (hasPct)
                        {
                            Color pCol = q.Primary.RemainingPercent <= 10 ? RedDanger : IconRenderer.VividTint(accent, 0.22f);
                            ObsidianChrome.DrawCrispText(g, pctStr, fPct, new RectangleF(r.Right - pctW - 6f * s, r.Y, pctW, r.Height),
                                pCol, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                        }
                    }
                }
            }
        }

        private class FintechDropdownButton : Control
        {
            private readonly float _scale;
            private bool _hovered;
            private string _displayText = "";
            private bool _hasItems;

            public string DisplayText
            {
                get { return _displayText; }
                set { _displayText = value ?? ""; Invalidate(); }
            }

            public bool HasItems
            {
                get { return _hasItems; }
                set { _hasItems = value; Cursor = value ? Cursors.Hand : Cursors.Default; Invalidate(); }
            }

            public FintechDropdownButton(float scale)
            {
                _scale = Math.Max(1.0f, scale);
                BackColor = BgCard;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            }

            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; Invalidate(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(BgCard);

                float s = _scale;
                var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
                Color bg = (_hovered && _hasItems) ? Color.FromArgb(20, 20, 25) : BgInput;
                Color border = (_hovered && _hasItems) ? Color.FromArgb(56, 56, 66) : BorderSubtle;

                using (var p = IconRenderer.CreateRoundedRect(rect, 6.5f * s))
                using (var br = new SolidBrush(bg))
                using (var pen = new Pen(border, 1f))
                {
                    g.FillPath(br, p);
                    g.DrawPath(pen, p);
                }

                float chevZone = 24f * s;
                var textRect = new RectangleF(10f * s, 0f, Math.Max(10f, Width - chevZone - 12f * s), Height);
                ObsidianChrome.DrawCrispText(g, _displayText, Font, textRect,
                    _hasItems ? TextLight : TextDim,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);

                float cx = Width - chevZone / 2f;
                float cy = Height / 2f;
                using (var cPen = new Pen(_hasItems ? TextSub : Color.FromArgb(62, 72, 90), 1.4f * s))
                {
                    cPen.StartCap = LineCap.Round;
                    cPen.EndCap = LineCap.Round;
                    g.DrawLine(cPen, cx - 3.3f * s, cy - 1.5f * s, cx, cy + 1.8f * s);
                    g.DrawLine(cPen, cx, cy + 1.8f * s, cx + 3.3f * s, cy - 1.5f * s);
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

        private class HandoffButton : Button
        {
            private bool _hovered;
            public Color BorderColor = Color.Transparent;
            public Color CornerBackdrop = Color.Transparent;
            public float CornerRadius = 7f;

            public HandoffButton()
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

                Color parentBg = CornerBackdrop.A > 0 ? CornerBackdrop : (Parent != null ? Parent.BackColor : BgWindow);
                g.Clear(parentBg);

                Color fill = BackColor;
                if (!Enabled)
                {
                    fill = Color.FromArgb(24, 24, 29);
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

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_feedbackTimer != null) _feedbackTimer.Dispose();
                if (_toolTip != null) _toolTip.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
