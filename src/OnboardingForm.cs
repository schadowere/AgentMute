using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AgentMute
{
    public class OnboardingForm : Form
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private static readonly Color BgDark = Color.FromArgb(18, 21, 28);
        private static readonly Color BgPanel = Color.FromArgb(24, 28, 38);
        private static readonly Color BgCard = Color.FromArgb(26, 31, 43);
        private static readonly Color BorderSubtle = Color.FromArgb(46, 54, 72);
        private static readonly Color TextPrimary = Color.FromArgb(241, 245, 249);
        private static readonly Color TextSecondary = Color.FromArgb(148, 163, 184);
        private static readonly Color TextDim = Color.FromArgb(100, 116, 139);
        private static readonly Color AccentIndigo = Color.FromArgb(99, 102, 241);
        private static readonly Color GreenOk = Color.FromArgb(16, 185, 129);
        private static readonly Color AmberWarn = Color.FromArgb(245, 158, 11);

        private readonly CoreAudioService _audio;
        private readonly Timer _autoPollTimer;
        private float _scale = 1.0f;
        private string _selectedLanguage;
        private bool _initialAutostart;
        private bool _initialLiveQuota;

        private ProviderCardPanel _cardClaude;
        private ProviderCardPanel _cardAgy;
        private ProviderCardPanel _cardCodex;
        private ModernToggleSwitch _chkLiveQuota;
        private ModernToggleSwitch _chkAutostart;
        private Label _lblSummary;
        private DiagnosticInfo _lastDiag = new DiagnosticInfo();
        private bool _pollInFlight;

        public bool StartWithWindowsSelected { get { return _chkAutostart != null && _chkAutostart.Checked; } }
        public bool LiveQuotaEnabledSelected { get { return _chkLiveQuota != null && _chkLiveQuota.Checked; } }
        public string SelectedLanguage { get { return _selectedLanguage; } }

        public OnboardingForm(bool initialAutostart, CoreAudioService audio)
            : this(initialAutostart, true, L.Setting, audio)
        {
        }

        public OnboardingForm(bool initialAutostart, bool initialLiveQuota, string languageSetting, CoreAudioService audio)
        {
            _audio = audio;
            _initialAutostart = initialAutostart;
            _initialLiveQuota = initialLiveQuota;
            _selectedLanguage = string.IsNullOrWhiteSpace(languageSetting) ? "auto" : languageSetting;

            AutoScaleMode = AutoScaleMode.None;
            using (var g = CreateGraphics())
            {
                _scale = Math.Max(1.0f, g.DpiX / 96f);
            }

            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            int targetW = Math.Min(Si(574), Math.Max(Si(480), wa.Width - Si(24)));
            int targetH = Math.Min(Si(574), Math.Max(Si(420), wa.Height - Si(44)));
            ClientSize = new Size(targetW, targetH);
            MinimumSize = new Size(targetW, targetH);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = BgDark;
            ForeColor = TextPrimary;
            Font = new Font("Segoe UI", 9.0f, FontStyle.Regular);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;

            _autoPollTimer = new Timer { Interval = 3000 };
            _autoPollTimer.Tick += delegate { if (Visible) RefreshStatuses(); };

            BuildUi();
        }

        private int Si(float px) { return (int)Math.Round(px * _scale); }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            RefreshStatuses();
            _autoPollTimer.Start();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _autoPollTimer.Stop();
            base.OnFormClosing(e);
        }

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
        }

        public static bool AreAllBuiltInProvidersReady(DiagnosticInfo diag)
        {
            if (diag == null) return false;
            bool agyReady = diag.AgyFound;
            bool claudeReady = diag.HasClaudeCredentials || diag.HasClaudeStatuslineBridge;
            bool codexReady = diag.HasCodexAuth || diag.HasCodexSessions;
            return agyReady && claudeReady && codexReady;
        }

        private void RebuildForLanguage(string langCode)
        {
            bool curAuto = _chkAutostart != null ? _chkAutostart.Checked : _initialAutostart;
            bool curLive = _chkLiveQuota != null ? _chkLiveQuota.Checked : _initialLiveQuota;
            _initialAutostart = curAuto;
            _initialLiveQuota = curLive;
            _selectedLanguage = langCode;
            L.SetLanguage(langCode);

            SuspendLayout();
            Controls.Clear();
            BuildUi();
            ResumeLayout(true);
            ApplyDiagnosticResult(_lastDiag);
        }

        private void BuildUi()
        {
            Text = L.T("AgentMute — Setup & Provider Check", "AgentMute — Setup & Provider-Check");

            var hero = new Panel { Dock = DockStyle.Top, Height = Si(78), BackColor = BgPanel };
            hero.Paint += OnPaintHero;

            // Live EN / DE toggle buttons in top-right hero bar
            var btnEn = CreateStyledButton("EN", !L.IsGerman ? AccentIndigo : Color.FromArgb(38, 44, 60), !L.IsGerman ? Color.White : TextSecondary, Si(34), Si(22));
            btnEn.Location = new Point(ClientSize.Width - Si(86), Si(18));
            btnEn.Font = new Font("Segoe UI Semibold", 7.8f, FontStyle.Regular);
            btnEn.Click += delegate { if (L.IsGerman) RebuildForLanguage("en"); };
            hero.Controls.Add(btnEn);

            var btnDe = CreateStyledButton("DE", L.IsGerman ? AccentIndigo : Color.FromArgb(38, 44, 60), L.IsGerman ? Color.White : TextSecondary, Si(34), Si(22));
            btnDe.Location = new Point(ClientSize.Width - Si(48), Si(18));
            btnDe.Font = new Font("Segoe UI Semibold", 7.8f, FontStyle.Regular);
            btnDe.Click += delegate { if (!L.IsGerman) RebuildForLanguage("de"); };
            hero.Controls.Add(btnDe);

            var bottomBar = new Panel { Dock = DockStyle.Bottom, Height = Si(56), BackColor = BgPanel };
            bottomBar.Paint += delegate(object s, PaintEventArgs pe)
            {
                using (var pen = new Pen(BorderSubtle, 1f))
                {
                    pe.Graphics.DrawLine(pen, 0, 0, bottomBar.Width, 0);
                }
            };

            var btnRecheck = CreateStyledButton(L.T("Refresh Status", "Status neu prüfen"), Color.FromArgb(40, 47, 64), TextPrimary, Si(136), Si(32));
            btnRecheck.Location = new Point(Si(18), Si(12));
            btnRecheck.Click += delegate { RefreshStatuses(); };
            bottomBar.Controls.Add(btnRecheck);

            var btnDone = CreateStyledButton(L.T("Done — Launch to Taskbar", "Fertig — In Taskleiste starten"), AccentIndigo, Color.White, Si(216), Si(32));
            btnDone.Location = new Point(ClientSize.Width - Si(18) - Si(216), Si(12));
            btnDone.Font = new Font("Segoe UI Semibold", 9.0f, FontStyle.Regular);
            btnDone.Click += delegate
            {
                DialogResult = DialogResult.OK;
                Close();
            };
            bottomBar.Controls.Add(btnDone);
            AcceptButton = btnDone;

            var body = new Panel { Dock = DockStyle.Fill, BackColor = BgDark, AutoScroll = true };

            int padX = Si(18);
            int cardW = Si(538);
            int y = Si(12);

            _lblSummary = new Label
            {
                Location = new Point(padX, y),
                Size = new Size(cardW, Si(22)),
                UseMnemonic = false,
                ForeColor = TextSecondary,
                Font = new Font("Segoe UI Semibold", 8.4f, FontStyle.Regular),
                Text = L.T("Audio Mute, Call Auto-Mute & Focus Jump work immediately for all apps.",
                           "Mute, Call-Auto-Mute & Fenster-Sprung funktionieren sofort für alle Apps.")
            };
            body.Controls.Add(_lblSummary);
            y += Si(26);

            _cardClaude = new ProviderCardPanel("C", "Claude", Color.FromArgb(217, 119, 87), _scale)
            {
                Location = new Point(padX, y),
                Size = new Size(cardW, Si(68))
            };
            _cardClaude.ActionClicked += OnClaudeAction;
            body.Controls.Add(_cardClaude);
            y += Si(76);

            _cardAgy = new ProviderCardPanel("A", "Antigravity", Color.FromArgb(91, 141, 239), _scale)
            {
                Location = new Point(padX, y),
                Size = new Size(cardW, Si(68))
            };
            _cardAgy.ActionClicked += OnAgyAction;
            body.Controls.Add(_cardAgy);
            y += Si(76);

            _cardCodex = new ProviderCardPanel("X", "Codex", Color.FromArgb(16, 163, 127), _scale)
            {
                Location = new Point(padX, y),
                Size = new Size(cardW, Si(68))
            };
            _cardCodex.ActionClicked += OnCodexAction;
            body.Controls.Add(_cardCodex);
            y += Si(78);

            // Split-Click Visual Guide Card
            var guideCard = new Panel
            {
                Location = new Point(padX, y),
                Size = new Size(cardW, Si(64)),
                BackColor = BgPanel
            };
            guideCard.Paint += OnPaintGuideCard;
            body.Controls.Add(guideCard);
            y += Si(74);

            // Explicit Opt-In Live Quota Consent Toggle
            _chkLiveQuota = new ModernToggleSwitch
            {
                Location = new Point(padX, y),
                Size = new Size(cardW, Si(26)),
                Text = L.T("Enable optional live cloud quota sync (best-effort · reads local CLI tokens)",
                           "Optionale Live-Cloud-Quota aktivieren (best-effort · nutzt lokale CLI-Tokens)"),
                Checked = _initialLiveQuota,
                ForeColor = TextPrimary,
                OnColor = AccentIndigo,
                DpiScale = _scale,
                Font = new Font("Segoe UI", 8.7f, FontStyle.Regular)
            };
            body.Controls.Add(_chkLiveQuota);
            y += Si(30);

            // Autostart Toggle
            _chkAutostart = new ModernToggleSwitch
            {
                Location = new Point(padX, y),
                Size = new Size(cardW, Si(26)),
                Text = L.T("Start AgentMute automatically with Windows (minimized in tray)",
                           "AgentMute automatisch mit Windows starten (minimiert im Tray)"),
                Checked = _initialAutostart,
                ForeColor = TextPrimary,
                OnColor = AccentIndigo,
                DpiScale = _scale,
                Font = new Font("Segoe UI", 8.7f, FontStyle.Regular)
            };
            body.Controls.Add(_chkAutostart);
            y += Si(30);

            // Privacy & Non-Affiliation Micro Footer
            var lblPriv = new Label
            {
                Location = new Point(padX, y),
                Size = new Size(cardW, Si(18)),
                UseMnemonic = false,
                ForeColor = TextDim,
                Font = new Font("Segoe UI", 7.6f, FontStyle.Regular),
                Text = L.T("100% local · Zero telemetry · Independent tool (not affiliated with Anthropic, OpenAI, or Google).",
                           "100% lokal · Null Telemetrie · Unabhängiges Tool (nicht verbunden mit Anthropic, OpenAI oder Google).")
            };
            body.Controls.Add(lblPriv);

            Controls.Add(body);
            Controls.Add(hero);
            Controls.Add(bottomBar);
        }

        private void OnPaintHero(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            var ctrl = (Control)sender;
            using (var pen = new Pen(BorderSubtle, 1f))
            {
                g.DrawLine(pen, 0, ctrl.Height - 1, ctrl.Width, ctrl.Height - 1);
            }

            float lx = Si(18);
            float ly = Si(19);
            float ls = Si(40);
            var logoRect = new RectangleF(lx, ly, ls, ls);
            using (var lp = IconRenderer.CreateRoundedRect(logoRect, Si(11)))
            using (var lb = new LinearGradientBrush(logoRect, AccentIndigo, Color.FromArgb(79, 70, 229), 45f))
            {
                g.FillPath(lb, lp);
            }

            float u = ls / 32f;
            PointF[] cone = new PointF[]
            {
                new PointF(lx + 7.0f * u, ly + 12.5f * u),
                new PointF(lx + 11.2f * u, ly + 12.5f * u),
                new PointF(lx + 16.6f * u, ly + 7.8f * u),
                new PointF(lx + 16.6f * u, ly + 24.2f * u),
                new PointF(lx + 11.2f * u, ly + 19.5f * u),
                new PointF(lx + 7.0f * u, ly + 19.5f * u)
            };
            using (var wb = new SolidBrush(Color.White))
            using (var wp = new Pen(Color.FromArgb(110, 231, 183), Math.Max(1.6f, 2.0f * u)))
            {
                wp.StartCap = LineCap.Round;
                wp.EndCap = LineCap.Round;
                g.FillPolygon(wb, cone);
                g.DrawArc(wp, lx + 15.8f * u, ly + 11.2f * u, 5.8f * u, 9.6f * u, -55, 110);
                g.DrawArc(wp, lx + 17.0f * u, ly + 8.0f * u, 8.8f * u, 16.0f * u, -55, 110);
            }

            float tx = lx + ls + Si(14);
            using (var fTitle = new Font("Segoe UI Semibold", 13.0f, FontStyle.Regular))
            using (var fSub = new Font("Segoe UI", 8.5f, FontStyle.Regular))
            using (var bTitle = new SolidBrush(TextPrimary))
            using (var bSub = new SolidBrush(TextSecondary))
            {
                g.DrawString(L.T("Welcome to AgentMute", "Willkommen bei AgentMute"), fTitle, bTitle, tx, Si(15));
                g.DrawString(L.T("1-Click Mute, Call Auto-Mute & Live Quotas — right in your taskbar.",
                                 "1-Klick-Mute, Call-Auto-Mute & Live-Quotas — direkt in der Taskleiste."), fSub, bSub, tx, Si(42));
            }
        }

        private void OnPaintGuideCard(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var ctrl = (Control)sender;

            using (var p = IconRenderer.CreateRoundedRect(new RectangleF(0.5f, 0.5f, ctrl.Width - 1f, ctrl.Height - 1f), Si(8)))
            using (var bg = new SolidBrush(BgPanel))
            using (var pen = new Pen(BorderSubtle, 1f))
            {
                g.FillPath(bg, p);
                g.DrawPath(pen, p);
            }

            var chip = new RectangleF(Si(12), Si(14), Si(82), Si(36));
            using (var cp = IconRenderer.CreateRoundedRect(chip, Si(6)))
            using (var cbg = new SolidBrush(Color.FromArgb(16, 18, 25)))
            using (var cpen = new Pen(Color.FromArgb(62, 72, 96), 1f))
            {
                g.FillPath(cbg, cp);
                g.DrawPath(cpen, cp);
            }

            var leftZone = new RectangleF(chip.X + Si(2), chip.Y + Si(2), Si(22), chip.Height - Si(4));
            using (var lp = IconRenderer.CreateRoundedRect(leftZone, Si(4)))
            using (var lbg = new SolidBrush(Color.FromArgb(32, 217, 119, 87)))
            {
                g.FillPath(lbg, lp);
            }
            BrandIcons.DrawBrandGlyphByKey(g, "C", new RectangleF(leftZone.X + Si(4.5f), leftZone.Y + Si(2.5f), Si(13), Si(13)), Color.FromArgb(217, 119, 87));

            float sx = leftZone.X + Si(6);
            float sy = leftZone.Y + Si(18);
            using (var sb = new SolidBrush(TextPrimary))
            {
                g.FillRectangle(sb, sx, sy + Si(3), Si(3), Si(4));
                g.FillPolygon(sb, new PointF[] { new PointF(sx + Si(3), sy + Si(3)), new PointF(sx + Si(6.5f), sy + Si(0.5f)), new PointF(sx + Si(6.5f), sy + Si(9.5f)), new PointF(sx + Si(3), sy + Si(7)) });
            }

            float bx = leftZone.Right + Si(4);
            float bw = chip.Right - bx - Si(4);
            DrawMiniGuideBar(g, new RectangleF(bx, chip.Y + Si(4), bw, Si(12)), 0.68f, Color.FromArgb(217, 119, 87));
            DrawMiniGuideBar(g, new RectangleF(bx, chip.Y + Si(19), bw, Si(12)), 0.84f, Color.FromArgb(185, 217, 119, 87));

            float tx = chip.Right + Si(14);
            using (var fBold = new Font("Segoe UI Semibold", 8.3f, FontStyle.Regular))
            using (var fReg = new Font("Segoe UI", 8.0f, FontStyle.Regular))
            using (var bMain = new SolidBrush(TextPrimary))
            using (var bSub = new SolidBrush(TextSecondary))
            {
                g.DrawString(L.T("Split-Click controls directly in your taskbar:", "Split-Click Bedienung direkt in der Taskleiste:"), fBold, bMain, tx, Si(8));
                g.DrawString(L.T("• Left (Icon + Speaker): 1-click Mute / Unmute (zero focus steal)", "• Links (Icon + Speaker): 1-Klick Stumm / Ton an (kein Fokusverlust)"), fReg, bSub, tx, Si(25));
                g.DrawString(L.T("• Right (5H/7D Bars): Focus app window · Alt+Drag: Move strip", "• Rechts (5H/7D Balken): Fenster öffnen · Alt+Ziehen: Verschieben"), fReg, bSub, tx, Si(41));
            }
        }

        private void DrawMiniGuideBar(Graphics g, RectangleF r, float frac, Color fill)
        {
            using (var tp = IconRenderer.CreateRoundedRect(r, Si(3)))
            using (var tb = new SolidBrush(Color.FromArgb(40, 44, 56)))
            {
                g.FillPath(tb, tp);
            }
            using (var fp = IconRenderer.CreateRoundedRect(new RectangleF(r.X, r.Y, r.Width * frac, r.Height), Si(3)))
            using (var fb = new SolidBrush(fill))
            {
                g.FillPath(fb, fp);
            }
        }

        public void RefreshStatuses()
        {
            if (IsDisposed || _pollInFlight) return;
            if (!IsHandleCreated)
            {
                ApplyDiagnosticResult(QuotaService.CollectDiagnostics(_audio));
                return;
            }
            _pollInFlight = true;
            System.Threading.Tasks.Task.Run(delegate
            {
                try
                {
                    var diag = QuotaService.CollectDiagnostics(_audio);
                    if (IsDisposed || !IsHandleCreated) return;
                    BeginInvoke((Action)delegate
                    {
                        if (!IsDisposed) ApplyDiagnosticResult(diag);
                    });
                }
                catch { }
                finally { _pollInFlight = false; }
            });
        }

        private void ApplyDiagnosticResult(DiagnosticInfo d)
        {
            if (d == null) return;
            _lastDiag = d;
            int readyCount = 0;

            bool claudeReady = d.HasClaudeCredentials || d.HasClaudeStatuslineBridge;
            bool hasClaudeCli = !string.IsNullOrWhiteSpace(d.ClaudeCliPath);
            if (claudeReady)
            {
                readyCount++;
                string src = d.HasClaudeStatuslineBridge
                    ? L.T("Live % via Claude Statusline bridge active", "Live-% via Claude Statusline-Bridge aktiv")
                    : L.F("OAuth active ({0})", "OAuth aktiv ({0})", TextHelpers.TruncateSafe(d.ClaudeCredentialsSource ?? "local", 40, "…"));
                _cardClaude.SetState(true, L.T("Connected ✓", "Verbunden ✓"), src, L.T("Usage (Web)", "Usage (Web)"), false);
            }
            else if (hasClaudeCli)
            {
                _cardClaude.SetState(false, L.T("Browser Login", "Browser-Login"),
                    L.T("Claude CLI detected · 1 click opens claude.ai sign-in", "Claude CLI erkannt · 1 Klick öffnet Claude.ai Login"),
                    L.T("Sign in", "Anmelden"), true);
            }
            else
            {
                string sub = d.HasClaudeLogs
                    ? L.T("Audio & activity ready ✓ · Live % via Statusline or Claude CLI", "Mute & Aktivität bereit ✓ · Live-% via Statusline oder Claude CLI")
                    : L.T("Audio Mute ready ✓ · Live % optional (Claude CLI / Web)", "Mute bereit ✓ · Live-% optional (Claude CLI / Web)");
                _cardClaude.SetState(false, L.T("Audio Ready", "Mute aktiv"), sub, L.T("Connect ▾", "Verbinden ▾"), true);
            }

            if (d.AgyFound)
            {
                readyCount++;
                _cardAgy.SetState(true, L.T("Connected ✓", "Verbunden ✓"),
                    L.T("agy CLI active — Live Gemini & 3P quotas enabled", "agy CLI aktiv — Live Gemini & 3P Quotas laufen automatisch"),
                    L.T("Plans (Web)", "Plans (Web)"), false);
            }
            else
            {
                _cardAgy.SetState(false, L.T("Audio Ready", "Mute aktiv"),
                    L.T("Audio Mute ready ✓ · Install official agy CLI for live %", "Mute bereit ✓ · Offizielle agy CLI für Live-% installieren"),
                    L.T("Setup Docs", "Setup-Doku"), true);
            }

            bool codexReady = d.HasCodexAuth || d.HasCodexSessions;
            if (codexReady)
            {
                readyCount++;
                string sub = d.HasCodexAuth && d.HasCodexSessions
                    ? L.T("Auth & local sessions found — Live 5H/7D active", "Auth & lokale Sessions erkannt — Live-5H/7D laufen automatisch")
                    : (d.HasCodexAuth ? L.T("Auth JSON found — Live quota ready", "Auth JSON gefunden — Live-Quota aktiv") : L.T("Local session logs detected", "Lokale Session-Logs gefunden"));
                _cardCodex.SetState(true, L.T("Connected ✓", "Verbunden ✓"), sub, L.T("Usage (Web)", "Usage (Web)"), false);
            }
            else
            {
                bool hasCodexCli = !string.IsNullOrWhiteSpace(d.CodexCliPath);
                _cardCodex.SetState(false, L.T("Audio Ready", "Mute aktiv"),
                    hasCodexCli ? L.T("Codex CLI detected · sign in for live 5H/7D", "Codex CLI erkannt · anmelden für Live-5H/7D") : L.T("Audio Mute ready ✓ · Open Codex App or Usage page", "Mute bereit ✓ · Codex App öffnen oder Usage prüfen"),
                    L.T("Usage (Web)", "Usage (Web)"), false);
            }

            _lblSummary.Text = L.F("Live Quota: {0}/3 detected · Audio Mute & Focus Jump always work offline",
                                   "Live-Quota: {0}/3 erkannt · Mute & Fenster-Sprung funktionieren immer offline", readyCount);
            _lblSummary.ForeColor = (readyCount == 3) ? GreenOk : TextSecondary;
        }

        private void OnClaudeAction(object sender, EventArgs e)
        {
            if (_cardClaude.IsReady)
            {
                OpenHttps("https://claude.ai/settings/usage");
                return;
            }

            if (_lastDiag != null && !string.IsNullOrWhiteSpace(_lastDiag.ClaudeCliPath))
            {
                LaunchResolvedCli(_lastDiag.ClaudeCliPath, "auth login");
                return;
            }

            // Defender-clean options menu: ZERO `irm | iex` download cradles!
            var menu = new ContextMenuStrip();
            menu.Renderer = new DarkMenuRenderer();

            var webItem = new ToolStripMenuItem(L.T("Open Claude Usage in browser (claude.ai)", "Claude Usage im Browser öffnen (claude.ai)"));
            webItem.Click += delegate { OpenHttps("https://claude.ai/settings/usage"); };
            menu.Items.Add(webItem);

            var statuslineItem = new ToolStripMenuItem(L.T("Copy Claude Code Statusline config (Zero API / Zero 429)", "Claude Code Statusline-Konfig kopieren (Zero API / Zero 429)"));
            statuslineItem.Click += delegate
            {
                try
                {
                    string exeEsc = Application.ExecutablePath.Replace("\\", "\\\\");
                    string snippet = "{\n  \"statusLine\": {\n    \"type\": \"command\",\n    \"command\": \"\\\"" + exeEsc + "\\\" --ingest-claude-statusline\"\n  }\n}";
                    Clipboard.SetText(snippet);
                    MessageBox.Show(this,
                        L.T("Statusline config copied to clipboard!\n\nPaste into %USERPROFILE%\\.claude\\settings.json to stream live 5H/7D limits directly from Claude Code with zero API calls.",
                            "Statusline-Konfig in die Zwischenablage kopiert!\n\nEinfach in %USERPROFILE%\\.claude\\settings.json einfügen für Live-5H/7D-Werte ohne API-Aufrufe."),
                        "AgentMute", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch { }
            };
            menu.Items.Add(statuslineItem);

            menu.Items.Add(new ToolStripSeparator());

            var docsItem = new ToolStripMenuItem(L.T("Open official Claude Code setup docs (anthropic.com)", "Offizielle Claude Code Setup-Doku öffnen (anthropic.com)"));
            docsItem.Click += delegate { OpenHttps("https://docs.anthropic.com/en/docs/claude-code/setup"); };
            menu.Items.Add(docsItem);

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
            _cardClaude.ShowActionMenu(menu);
        }

        private void OnAgyAction(object sender, EventArgs e)
        {
            OpenHttps("https://antigravity.google/docs/plans");
        }

        private void OnCodexAction(object sender, EventArgs e)
        {
            OpenHttps("https://chatgpt.com/codex/settings/usage");
        }

        private static void LaunchResolvedCli(string exePath, string args)
        {
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return;
            try
            {
                bool isBatch = exePath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                               exePath.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
                if (isBatch)
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                        Arguments = "/k \"\"" + exePath + "\" " + (args ?? "") + "\"",
                        UseShellExecute = true
                    });
                }
                else
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = exePath,
                        Arguments = args ?? "",
                        UseShellExecute = true
                    });
                }
            }
            catch { }
        }

        private static void OpenHttps(string url)
        {
            try
            {
                Uri uri;
                if (Uri.TryCreate(url, UriKind.Absolute, out uri) && uri.Scheme == Uri.UriSchemeHttps)
                {
                    Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                }
            }
            catch { }
        }

        private class FlatActionButton : Button
        {
            public override void NotifyDefault(bool value) { base.NotifyDefault(false); }
        }

        private Button CreateStyledButton(string text, Color bg, Color fg, int w, int h)
        {
            var btn = new FlatActionButton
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
            if (disposing && _autoPollTimer != null)
            {
                _autoPollTimer.Stop();
                _autoPollTimer.Dispose();
            }
            base.Dispose(disposing);
        }

        private class ProviderCardPanel : Panel
        {
            private readonly string _badge;
            private readonly string _title;
            private readonly Color _accent;
            private readonly float _scale;
            private readonly Button _actionBtn;

            private bool _isReady;
            private string _pillText = "...";
            private string _detailText = "";

            public bool IsReady { get { return _isReady; } }
            public event EventHandler ActionClicked;

            public ProviderCardPanel(string badge, string title, Color accent, float scale)
            {
                _badge = badge;
                _title = title;
                _accent = accent;
                _scale = Math.Max(1.0f, scale);

                DoubleBuffered = true;
                BackColor = BgDark;

                _actionBtn = new FlatActionButton
                {
                    Text = "...",
                    UseMnemonic = false,
                    Size = new Size(Si(116), Si(28)),
                    FlatStyle = FlatStyle.Flat,
                    Cursor = Cursors.Hand,
                    Font = new Font("Segoe UI Semibold", 8.2f, FontStyle.Regular)
                };
                _actionBtn.FlatAppearance.BorderSize = 0;
                _actionBtn.Click += delegate
                {
                    var h = ActionClicked;
                    if (h != null) h(this, EventArgs.Empty);
                };
                Controls.Add(_actionBtn);
            }

            private int Si(float px) { return (int)Math.Round(px * _scale); }

            public void ShowActionMenu(ContextMenuStrip menu)
            {
                if (menu != null) menu.Show(_actionBtn, new Point(0, _actionBtn.Height));
            }

            protected override void OnResize(EventArgs e)
            {
                base.OnResize(e);
                if (_actionBtn != null)
                {
                    _actionBtn.Location = new Point(Width - _actionBtn.Width - Si(12), (Height - _actionBtn.Height) / 2);
                }
            }

            public void SetState(bool ready, string pill, string detail, string buttonText, bool highlightAction)
            {
                _isReady = ready;
                _pillText = pill ?? "";
                _detailText = detail ?? "";
                _actionBtn.Text = buttonText ?? "";
                _actionBtn.BackColor = highlightAction ? Color.FromArgb(52, 58, 118) : Color.FromArgb(36, 42, 58);
                _actionBtn.ForeColor = highlightAction ? Color.White : TextSecondary;
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                var cardRect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
                using (var cp = IconRenderer.CreateRoundedRect(cardRect, Si(10)))
                using (var cbg = new SolidBrush(BgCard))
                using (var cpen = new Pen(_isReady ? Color.FromArgb(46, 86, 74) : BorderSubtle, 1f))
                {
                    g.FillPath(cbg, cp);
                    g.DrawPath(cpen, cp);
                }

                var av = new RectangleF(Si(13), (Height - Si(36)) / 2f, Si(36), Si(36));
                BrandIcons.DrawMonogramSquircle(g, _badge, av, _accent, false, Si(9));

                float tx = av.Right + Si(12);
                float maxTextW = Math.Max(Si(60), _actionBtn.Left - Si(10) - tx);

                using (var fName = new Font("Segoe UI Semibold", 10.0f, FontStyle.Regular))
                using (var fPill = new Font("Segoe UI Semibold", 7.4f, FontStyle.Regular))
                using (var fDet = new Font("Segoe UI", 8.0f, FontStyle.Regular))
                using (var bName = new SolidBrush(TextPrimary))
                using (var bDet = new SolidBrush(TextSecondary))
                using (var sf = new StringFormat { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                {
                    var titleSz = g.MeasureString(_title, fName);
                    g.DrawString(_title, fName, bName, tx, Si(13));

                    float pillX = tx + titleSz.Width + Si(6);
                    float pillW = Math.Min(Si(96), g.MeasureString(_pillText, fPill).Width + Si(12));
                    if (pillX + pillW < _actionBtn.Left - Si(6))
                    {
                        var pillRect = new RectangleF(pillX, Si(15), pillW, Si(17));
                        bool isInfo = !_isReady && (_pillText.IndexOf("Mute", StringComparison.OrdinalIgnoreCase) >= 0 || _pillText.IndexOf("Audio", StringComparison.OrdinalIgnoreCase) >= 0);
                        Color pillBg = _isReady
                            ? Color.FromArgb(18, 56, 44)
                            : (isInfo ? Color.FromArgb(26, 44, 68) : Color.FromArgb(62, 44, 18));
                        Color pillFg = _isReady
                            ? Color.FromArgb(110, 231, 183)
                            : (isInfo ? Color.FromArgb(125, 211, 252) : AmberWarn);
                        using (var pp = IconRenderer.CreateRoundedRect(pillRect, Si(5)))
                        using (var pbg = new SolidBrush(pillBg))
                        using (var pfg = new SolidBrush(pillFg))
                        using (var pSf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        {
                            g.FillPath(pbg, pp);
                            g.DrawString(_pillText, fPill, pfg, pillRect, pSf);
                        }
                    }

                    g.DrawString(_detailText, fDet, bDet, new RectangleF(tx, Si(36), maxTextW, Si(18)), sf);
                }
            }
        }
    }
}
