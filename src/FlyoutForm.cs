using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AgentMute
{
    public class FlyoutForm : Form
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWCP_ROUND = 2;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        // Theme palette (Fluent Dark)
        private static readonly Color BgRoot = Color.FromArgb(18, 21, 28);
        private static readonly Color BgHeader = Color.FromArgb(22, 26, 35);
        private static readonly Color BgCard = Color.FromArgb(26, 30, 41);
        private static readonly Color BgCardHover = Color.FromArgb(32, 37, 50);
        private static readonly Color BorderSubtle = Color.FromArgb(44, 51, 68);
        private static readonly Color DividerColor = Color.FromArgb(38, 44, 58);
        private static readonly Color TextPrimary = Color.FromArgb(241, 245, 249);
        private static readonly Color TextSecondary = Color.FromArgb(148, 163, 184);
        private static readonly Color TextMuted = Color.FromArgb(100, 116, 139);
        private static readonly Color RedMuted = Color.FromArgb(220, 38, 38);
        private static readonly Color RedMutedHover = Color.FromArgb(239, 68, 68);
        private static readonly Color GreenActive = Color.FromArgb(16, 185, 129);
        private static readonly Color AmberWarn = Color.FromArgb(245, 158, 11);
        private static readonly Color AccentIndigo = Color.FromArgb(99, 102, 241);

        private readonly TrayApplicationContext _controller;
        private readonly ToolTip _toolTip;
        private readonly Timer _spinnerTimer;

        private AppConfig _config;
        private Dictionary<string, AppAudioState> _audioStates = new Dictionary<string, AppAudioState>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, ProviderQuota> _quotas = new Dictionary<string, ProviderQuota>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, AgentActivityInfo> _activities = new Dictionary<string, AgentActivityInfo>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, BurnRateMetrics> _burnMetrics = new Dictionary<string, BurnRateMetrics>(StringComparer.OrdinalIgnoreCase);
        private CallFocusSnapshot _callFocus = new CallFocusSnapshot();
        private SmartRecommendation _recommendation;
        private UpdateCheckResult _updateInfo;
        private List<OtherAudioAppRow> _otherApps = new List<OtherAudioAppRow>();
        private bool _isRefreshingQuota;
        private DateTime _lastQuotaRefreshLocal = DateTime.MinValue;
        private bool _hotkeyConflict;
        private bool _win11RoundedBorder;

        private bool _pinnedOpen;
        private bool _otherAppsExpanded;
        private int _scrollOffset;
        private int _contentHeight;
        private string _hoveredHitId;
        private string _lastTipText;

        // Volume slider drag state
        private string _draggingVolumeAppId;
        private float _draggingVolumeValue;
        private RectangleF _draggingSliderRect;
        private int _lastVolumeCommitTick;

        // Scrollbar drag state
        private bool _draggingScrollbar;
        private float _scrollDragOffsetY;
        private RectangleF _scrollbarTrackRect;
        private RectangleF _scrollbarThumbRect;

        // Refresh spinner animation angle
        private float _spinnerAngle;

        private readonly List<HitZone> _hitZones = new List<HitZone>();
        private float _scale = 1.0f;

        private Font _fontTitle;
        private Font _fontAppName;
        private Font _fontBody;
        private Font _fontSmall;
        private Font _fontSmallBold;
        private Font _fontMicro;
        private Font _fontBadge;
        private Font _fontBadgeSmall;

        public class OtherAudioAppRow
        {
            public string ProcessName;
            public string DisplayName;
            public bool IsMuted;
            public float Volume;
            public float PeakLevel;
            public bool IsActive;
        }

        private class HitZone
        {
            public string Id;
            public string Kind;
            public string TargetId;
            public RectangleF Rect;
            public string Tooltip;
            public bool InScrollArea;
        }

        public bool SuppressDeactivate { get; set; }
        public int LastDeactivateHideTick { get; private set; }
        public bool IsDraggingVolume { get { return _draggingVolumeAppId != null; } }

        public FlyoutForm(TrayApplicationContext controller)
        {
            _controller = controller;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = BgRoot;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            _toolTip = new ToolTip();
            _toolTip.InitialDelay = 350;
            _toolTip.ReshowDelay = 150;
            _toolTip.AutoPopDelay = 8000;

            _spinnerTimer = new Timer();
            _spinnerTimer.Interval = 50;
            _spinnerTimer.Tick += delegate
            {
                if (!Visible || !_isRefreshingQuota)
                {
                    _spinnerTimer.Stop();
                    return;
                }
                _spinnerAngle = (_spinnerAngle + 24f) % 360f;
                Invalidate(new Rectangle(0, 0, Width, Si(58)));
            };

            InitScaleAndFonts();

            KeyPreview = true;
            KeyDown += OnFlyoutKeyDown;
            Deactivate += OnFlyoutDeactivate;
            MouseMove += OnFlyoutMouseMove;
            MouseDown += OnFlyoutMouseDown;
            MouseUp += OnFlyoutMouseUp;
            MouseLeave += OnFlyoutMouseLeave;
            MouseWheel += OnFlyoutMouseWheel;
            MouseCaptureChanged += OnFlyoutMouseCaptureChanged;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                const int CS_DROPSHADOW = 0x00020000;
                const int WS_EX_TOOLWINDOW = 0x00000080;
                var cp = base.CreateParams;
                cp.ClassStyle |= CS_DROPSHADOW;
                cp.ExStyle |= WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyWindows11Styling();
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            float newScale = Math.Max(1.0f, e.DeviceDpiNew / 96f);
            if (Math.Abs(newScale - _scale) > 0.01f)
            {
                _scale = newScale;
                RebuildFonts();
                UpdateDimensionsAndPosition(true);
                Invalidate();
            }
        }

        private void ApplyWindows11Styling()
        {
            try
            {
                int dark = 1;
                DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
                int round = DWMWCP_ROUND;
                int hr = DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
                int borderColorRef = 0x0044332C; // BGR for #2C3344
                int hrBorder = DwmSetWindowAttribute(Handle, DWMWA_BORDER_COLOR, ref borderColorRef, sizeof(int));
                _win11RoundedBorder = (hr == 0 && hrBorder == 0);
            }
            catch
            {
                _win11RoundedBorder = false;
            }
        }

        private void InitScaleAndFonts()
        {
            using (var g = CreateGraphics())
            {
                _scale = Math.Max(1.0f, g.DpiX / 96f);
            }
            RebuildFonts();
        }

        private void RefreshScaleFromCurrentDpi()
        {
            try
            {
                float detected = _scale;
                if (IsHandleCreated)
                {
                    uint dpi = GetDpiForWindow(Handle);
                    if (dpi >= 96 && dpi <= 480) detected = dpi / 96f;
                }
                else
                {
                    using (var g = CreateGraphics())
                    {
                        detected = Math.Max(1.0f, g.DpiX / 96f);
                    }
                }
                if (Math.Abs(detected - _scale) > 0.01f)
                {
                    _scale = detected;
                    RebuildFonts();
                }
            }
            catch
            {
            }
        }

        private void RebuildFonts()
        {
            DisposeFonts();
            // Use FontStyle.Regular on Segoe UI Semibold to avoid synthetic bold widening
            _fontTitle = new Font("Segoe UI Semibold", 11.5f, FontStyle.Regular);
            _fontAppName = new Font("Segoe UI Semibold", 10.2f, FontStyle.Regular);
            _fontBody = new Font("Segoe UI", 8.8f, FontStyle.Regular);
            _fontSmall = new Font("Segoe UI", 8.0f, FontStyle.Regular);
            _fontSmallBold = new Font("Segoe UI Semibold", 8.0f, FontStyle.Regular);
            _fontMicro = new Font("Segoe UI", 7.4f, FontStyle.Regular);
            _fontBadge = new Font("Segoe UI", 12.2f, FontStyle.Bold);
            _fontBadgeSmall = new Font("Segoe UI", 9.6f, FontStyle.Bold);
        }

        private float S(float px) { return px * _scale; }
        private int Si(float px) { return (int)Math.Round(px * _scale); }

        public void UpdateData(
            AppConfig config,
            Dictionary<string, AppAudioState> states,
            Dictionary<string, ProviderQuota> quotas,
            List<OtherAudioAppRow> otherApps,
            bool isRefreshingQuota,
            DateTime lastQuotaRefreshLocal)
        {
            UpdateData(config, states, quotas, otherApps, isRefreshingQuota, lastQuotaRefreshLocal, false);
        }

        public void UpdateData(
            AppConfig config,
            Dictionary<string, AppAudioState> states,
            Dictionary<string, ProviderQuota> quotas,
            List<OtherAudioAppRow> otherApps,
            bool isRefreshingQuota,
            DateTime lastQuotaRefreshLocal,
            bool hotkeyConflict)
        {
            UpdateData(config, states, quotas, otherApps, isRefreshingQuota, lastQuotaRefreshLocal, hotkeyConflict, null, null, null, null);
        }

        public void UpdateData(
            AppConfig config,
            Dictionary<string, AppAudioState> states,
            Dictionary<string, ProviderQuota> quotas,
            List<OtherAudioAppRow> otherApps,
            bool isRefreshingQuota,
            DateTime lastQuotaRefreshLocal,
            bool hotkeyConflict,
            Dictionary<string, AgentActivityInfo> activities,
            Dictionary<string, BurnRateMetrics> burnMetrics,
            CallFocusSnapshot callFocus,
            SmartRecommendation recommendation)
        {
            UpdateData(config, states, quotas, otherApps, isRefreshingQuota, lastQuotaRefreshLocal, hotkeyConflict,
                activities, burnMetrics, callFocus, recommendation, _updateInfo);
        }

        public void UpdateData(
            AppConfig config,
            Dictionary<string, AppAudioState> states,
            Dictionary<string, ProviderQuota> quotas,
            List<OtherAudioAppRow> otherApps,
            bool isRefreshingQuota,
            DateTime lastQuotaRefreshLocal,
            bool hotkeyConflict,
            Dictionary<string, AgentActivityInfo> activities,
            Dictionary<string, BurnRateMetrics> burnMetrics,
            CallFocusSnapshot callFocus,
            SmartRecommendation recommendation,
            UpdateCheckResult updateInfo)
        {
            _config = config;
            _audioStates = states ?? new Dictionary<string, AppAudioState>(StringComparer.OrdinalIgnoreCase);
            _quotas = quotas ?? new Dictionary<string, ProviderQuota>(StringComparer.OrdinalIgnoreCase);
            _activities = activities ?? new Dictionary<string, AgentActivityInfo>(StringComparer.OrdinalIgnoreCase);
            _burnMetrics = burnMetrics ?? new Dictionary<string, BurnRateMetrics>(StringComparer.OrdinalIgnoreCase);
            _callFocus = callFocus ?? new CallFocusSnapshot();
            _recommendation = recommendation;
            _updateInfo = updateInfo;
            _otherApps = otherApps ?? new List<OtherAudioAppRow>();
            _isRefreshingQuota = isRefreshingQuota;
            _lastQuotaRefreshLocal = lastQuotaRefreshLocal;
            _hotkeyConflict = hotkeyConflict;

            if (_isRefreshingQuota && Visible)
            {
                if (!_spinnerTimer.Enabled) _spinnerTimer.Start();
            }
            else if (!_isRefreshingQuota && _spinnerTimer.Enabled)
            {
                _spinnerTimer.Stop();
            }

            UpdateDimensionsAndPosition(false);
            Invalidate();
        }

        public void ShowNearTaskbar()
        {
            RefreshScaleFromCurrentDpi();
            UpdateDimensionsAndPosition(true);
            if (!Visible)
            {
                Show();
            }
            // Re-check DPI once shown on target monitor (PerMonitorV2 may rescale HWND on Show)
            RefreshScaleFromCurrentDpi();
            UpdateDimensionsAndPosition(true);
            if (_isRefreshingQuota && !_spinnerTimer.Enabled)
            {
                _spinnerTimer.Start();
            }
            Activate();
            Focus();
            Invalidate();
        }

        private void UpdateDimensionsAndPosition(bool forceAnchorToCursorScreen)
        {
            var screen = (Visible && !forceAnchorToCursorScreen)
                ? Screen.FromControl(this)
                : Screen.FromPoint(Cursor.Position);
            var wa = screen.WorkingArea;
            int margin = Si(12);

            int width = Math.Min(Si(416), Math.Max(Si(290), wa.Width - margin * 2));
            int headerH = Si(56);
            int footerH = Si(34);
            int pad = Si(12);
            int cardGap = Si(9);

            int bannersH = 0;
            if (ShowCallBanner()) bannersH += Si(32);
            if (ShowRecBanner()) bannersH += Si(30);

            int cardsH = 0;
            if (_config != null && _config.Apps != null)
            {
                foreach (var app in _config.Apps)
                {
                    cardsH += ComputeCardHeight(app) + cardGap;
                }
            }

            int otherH = 0;
            if (_config == null || _config.ShowOtherAudioApps)
            {
                otherH += Si(30);
                if (_otherAppsExpanded)
                {
                    int rows = Math.Max(1, _otherApps.Count);
                    otherH += rows * Si(36) + Si(6);
                }
            }

            _contentHeight = pad + bannersH + cardsH + otherH + Si(6);
            int maxHeight = Math.Max(Si(280), wa.Height - margin * 2);
            int desiredHeight = Math.Min(maxHeight, headerH + _contentHeight + footerH);

            int maxScroll = Math.Max(0, _contentHeight - (desiredHeight - headerH - footerH));
            if (_scrollOffset > maxScroll) _scrollOffset = maxScroll;
            if (_scrollOffset < 0) _scrollOffset = 0;

            bool taskbarOnTop = wa.Top > screen.Bounds.Top;
            bool taskbarOnLeft = wa.Left > screen.Bounds.Left;
            int oldBottom = Bottom;

            bool sizeChanged = (Width != width || Height != desiredHeight);
            if (sizeChanged)
            {
                Size = new Size(width, desiredHeight);
            }

            if (forceAnchorToCursorScreen || !Visible)
            {
                int x = taskbarOnLeft ? (wa.Left + margin) : (wa.Right - Width - margin);
                int y = taskbarOnTop ? (wa.Top + margin) : (wa.Bottom - Height - margin);
                x = ClampCoord(x, wa.Left + margin, wa.Right - Width - margin);
                y = ClampCoord(y, wa.Top + margin, wa.Bottom - Height - margin);
                Location = new Point(x, y);
            }
            else if (sizeChanged)
            {
                // Keep bottom edge anchored to taskbar when expanding/updating quotas while visible!
                int x = ClampCoord(Left, wa.Left + margin, wa.Right - Width - margin);
                int y = taskbarOnTop
                    ? ClampCoord(Top, wa.Top + margin, wa.Bottom - Height - margin)
                    : ClampCoord(oldBottom - Height, wa.Top + margin, wa.Bottom - Height - margin);
                Location = new Point(x, y);
            }
        }

        private static int ClampCoord(int val, int min, int max)
        {
            if (max < min) return min;
            if (val < min) return min;
            if (val > max) return max;
            return val;
        }

        private bool ShowCallBanner()
        {
            return _config != null && _config.CallAutoMuteEnabled && _callFocus != null && _callFocus.IsInCall &&
                   _callFocus.ActiveCallApps != null && _callFocus.ActiveCallApps.Count > 0;
        }

        private bool ShowRecBanner()
        {
            return _recommendation != null && _recommendation.ShouldWarnSwitch && !string.IsNullOrEmpty(_recommendation.BannerText);
        }

        private int ComputeCardHeight(TrackedAppProfile app)
        {
            if (app == null) return Si(110);
            bool hasQuota = !string.IsNullOrEmpty(app.QuotaProvider) && !string.Equals(app.QuotaProvider, "none", StringComparison.OrdinalIgnoreCase);
            if (!hasQuota) return Si(86);

            BurnRateMetrics bm;
            bool hasBurn = _burnMetrics.TryGetValue(app.Id, out bm) && bm != null && !string.IsNullOrEmpty(bm.SummaryText);
            int extra = hasBurn ? Si(17) : 0;

            ProviderQuota q;
            _quotas.TryGetValue(app.Id, out q);
            if (q != null && q.Primary != null && q.Secondary != null)
            {
                return Si(144) + extra;
            }
            return Si(124) + extra;
        }

        // ====================================================================
        // RENDERING
        // ====================================================================

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(BgRoot);

            _hitZones.Clear();
            _scrollbarTrackRect = RectangleF.Empty;
            _scrollbarThumbRect = RectangleF.Empty;

            int headerH = Si(56);
            int footerH = Si(34);
            int scrollAreaTop = headerH;
            int scrollAreaHeight = Math.Max(10, Height - headerH - footerH);

            DrawHeader(g, headerH);

            // Clipped scrollable body
            var savedState = g.Save();
            g.SetClip(new Rectangle(0, scrollAreaTop, Width, scrollAreaHeight));
            DrawScrollBody(g, scrollAreaTop - _scrollOffset);

            // Subtle scroll fade hints when content extends above or below
            if (_scrollOffset > 2)
            {
                using (var topFade = new LinearGradientBrush(
                    new RectangleF(0, scrollAreaTop, Width, S(12)),
                    Color.FromArgb(185, BgRoot), Color.FromArgb(0, BgRoot), LinearGradientMode.Vertical))
                {
                    g.FillRectangle(topFade, 0, scrollAreaTop, Width, S(12));
                }
            }
            if (_contentHeight - _scrollOffset > scrollAreaHeight + 2)
            {
                float fy = scrollAreaTop + scrollAreaHeight - S(12);
                using (var botFade = new LinearGradientBrush(
                    new RectangleF(0, fy, Width, S(12)),
                    Color.FromArgb(0, BgRoot), Color.FromArgb(185, BgRoot), LinearGradientMode.Vertical))
                {
                    g.FillRectangle(botFade, 0, fy, Width, S(12));
                }
            }
            g.Restore(savedState);

            // Interactive scrollbar when overflowing
            if (_contentHeight > scrollAreaHeight)
            {
                float ratio = (float)scrollAreaHeight / _contentHeight;
                float barH = Math.Max(S(26), scrollAreaHeight * ratio);
                float maxScroll = Math.Max(1, _contentHeight - scrollAreaHeight);
                float barY = scrollAreaTop + (_scrollOffset / maxScroll) * (scrollAreaHeight - barH);

                _scrollbarTrackRect = new RectangleF(Width - S(9), scrollAreaTop + S(2), S(8), scrollAreaHeight - S(4));
                _scrollbarThumbRect = new RectangleF(Width - S(6), barY + S(2), S(4), barH - S(4));

                bool sbHover = _draggingScrollbar || _hoveredHitId == "scrollbar";
                using (var sbPath = IconRenderer.CreateRoundedRect(_scrollbarThumbRect, S(2f)))
                using (var sbBrush = new SolidBrush(Color.FromArgb(sbHover ? 175 : 95, 148, 163, 184)))
                {
                    g.FillPath(sbBrush, sbPath);
                }
                AddHit("scrollbar", "scrollbar", "", _scrollbarTrackRect, "", false);
            }

            DrawFooter(g, Height - footerH, footerH);

            // Draw crisp 1px outer frame only when Win11 DWM rounded border is unavailable
            if (!_win11RoundedBorder)
            {
                using (var framePen = new Pen(BorderSubtle, 1f))
                {
                    g.DrawRectangle(framePen, 0, 0, Width - 1, Height - 1);
                }
            }
        }

        private void DrawHeader(Graphics g, int headerH)
        {
            using (var bg = new SolidBrush(BgHeader))
            {
                g.FillRectangle(bg, 0, 0, Width, headerH);
            }
            using (var div = new Pen(DividerColor, 1f))
            {
                g.DrawLine(div, 0, headerH - 1, Width, headerH - 1);
            }

            int mutedCount = 0;
            int totalCount = 0;
            if (_config != null && _config.Apps != null)
            {
                totalCount = _config.Apps.Count;
                foreach (var app in _config.Apps)
                {
                    AppAudioState st;
                    bool m = _audioStates.TryGetValue(app.Id, out st) ? st.IsMuted : app.DesiredMuted;
                    if (m) mutedCount++;
                }
            }
            bool allMuted = totalCount > 0 && mutedCount >= totalCount;

            // Left logo icon
            float lx = S(14);
            float ly = S(14);
            using (var logoPath = IconRenderer.CreateRoundedRect(new RectangleF(lx, ly, S(28), S(28)), S(8)))
            using (var logoBg = new LinearGradientBrush(new RectangleF(lx, ly, S(28), S(28)), AccentIndigo, Color.FromArgb(79, 70, 229), 45f))
            {
                g.FillPath(logoBg, logoPath);
            }
            DrawMiniSpeakerGlyph(g, lx + S(5.5f), ly + S(6.5f), S(17), allMuted, Color.White);

            // Title + muted summary
            float tx = lx + S(36);
            using (var bTitle = new SolidBrush(TextPrimary))
            using (var bSub = new SolidBrush(allMuted ? Color.FromArgb(248, 113, 113) : (mutedCount > 0 ? AmberWarn : GreenActive)))
            {
                g.DrawString("AgentMute", _fontTitle, bTitle, tx, S(9));
                string statusText = allMuted
                    ? L.T("All muted", "Alle stumm")
                    : (mutedCount > 0 ? L.F("{0}/{1} muted", "{0}/{1} stumm", mutedCount, totalCount) : L.T("All active", "Alle aktiv"));
                g.DrawString(statusText, _fontMicro, bSub, tx, S(31));
            }

            // Right action buttons (right to left)
            float btnSize = S(28);
            float btnY = (headerH - btnSize) / 2f;
            float rx = Width - S(12);

            // Settings button
            rx -= btnSize;
            var settingsRect = new RectangleF(rx, btnY, btnSize, btnSize);
            DrawIconButton(g, "hdr_settings", settingsRect, L.T("Settings & manage apps", "Einstellungen & Apps verwalten"), false, delegate(Graphics gg, RectangleF r, Color fg)
            {
                DrawGearGlyph(gg, r, fg);
            });

            // Pin Flyout Open button (distinct Keep-Open Pin glyph)
            rx -= btnSize + S(5);
            var pinRect = new RectangleF(rx, btnY, btnSize, btnSize);
            DrawIconButton(g, "hdr_pin", pinRect,
                _pinnedOpen ? L.T("Unpin flyout (closes on outside click)", "Flyout lösen (schließt bei Klick außerhalb)") : L.T("Keep flyout pinned open", "Flyout angeheftet lassen"),
                _pinnedOpen, delegate(Graphics gg, RectangleF r, Color fg)
            {
                DrawPinGlyph(gg, r, fg, _pinnedOpen);
            });

            // Refresh Quota button (animated spinning arrow while refreshing)
            rx -= btnSize + S(5);
            var refreshRect = new RectangleF(rx, btnY, btnSize, btnSize);
            DrawIconButton(g, "hdr_refresh", refreshRect,
                _isRefreshingQuota ? L.T("Refreshing quota...", "Quota wird aktualisiert...") : L.T("Refresh quota now", "Quota jetzt aktualisieren"),
                false, delegate(Graphics gg, RectangleF r, Color fg)
            {
                DrawRefreshGlyph(gg, r, _isRefreshingQuota ? AccentIndigo : fg, _isRefreshingQuota ? _spinnerAngle : 0f);
            });

            // Mute All / Unmute All Pill
            float pillW = S(86);
            rx -= pillW + S(7);
            var muteAllRect = new RectangleF(rx, btnY, pillW, btnSize);
            bool hoverMuteAll = (_hoveredHitId == "hdr_muteall");
            Color pillBg = allMuted ? (hoverMuteAll ? Color.FromArgb(24, 145, 104) : Color.FromArgb(16, 122, 87))
                                    : (hoverMuteAll ? RedMutedHover : Color.FromArgb(46, 30, 36));
            Color pillBorder = allMuted ? GreenActive : Color.FromArgb(153, 45, 55);
            Color pillText = allMuted ? Color.White : Color.FromArgb(252, 165, 165);

            using (var path = IconRenderer.CreateRoundedRect(muteAllRect, S(7)))
            using (var bg = new SolidBrush(pillBg))
            using (var pen = new Pen(pillBorder, Math.Max(1f, S(1f))))
            using (var tb = new SolidBrush(pillText))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                g.FillPath(bg, path);
                g.DrawPath(pen, path);
                g.DrawString(allMuted ? L.T("Unmute all", "Alle an") : L.T("Mute all", "Alle stumm"), _fontSmallBold, tb, muteAllRect, sf);
            }
            AddHit("hdr_muteall", "muteall", "", muteAllRect,
                allMuted ? L.T("Unmute all tracked apps", "Alle getrackten Apps entmuten") : L.T("Mute all tracked apps", "Alle getrackten Apps stummschalten"), false);
        }

        private void DrawScrollBody(Graphics g, int startY)
        {
            float pad = S(12);
            float cardW = Width - pad * 2;
            float y = startY + pad;

            // Live Call-Focus Auto-Mute Banner
            if (ShowCallBanner())
            {
                var cRect = new RectangleF(pad, y, cardW, S(26));
                using (var cp = IconRenderer.CreateRoundedRect(cRect, S(7)))
                using (var cbg = new SolidBrush(Color.FromArgb(62, 26, 30)))
                using (var cpen = new Pen(Color.FromArgb(165, 239, 68, 68), 1f))
                using (var cfg = new SolidBrush(Color.FromArgb(254, 202, 202)))
                using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                {
                    g.FillPath(cbg, cp);
                    g.DrawPath(cpen, cp);
                    string msg = L.T("Call Auto-Mute active (", "Call-Auto-Mute aktiv (") + string.Join(", ", _callFocus.ActiveCallApps) + ")";
                    g.DrawString(msg, _fontSmallBold, cfg, new RectangleF(cRect.X + S(10), cRect.Y, cRect.Width - S(20), cRect.Height), sf);
                }
                y += S(32);
            }

            // Smart Agent Recommendation Banner (clickable -> jumps straight to recommended agent!)
            if (ShowRecBanner())
            {
                var rRect = new RectangleF(pad, y, cardW, S(24));
                bool rHov = (_hoveredHitId == "rec_jump");
                using (var rp = IconRenderer.CreateRoundedRect(rRect, S(7)))
                using (var rbg = new SolidBrush(rHov ? Color.FromArgb(24, 68, 56) : Color.FromArgb(17, 50, 42)))
                using (var rpen = new Pen(Color.FromArgb(45, 165, 125), 1f))
                using (var rfg = new SolidBrush(Color.FromArgb(110, 231, 183)))
                using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                {
                    g.FillPath(rbg, rp);
                    g.DrawPath(rpen, rp);
                    g.DrawString(_recommendation.BannerText + "  →", _fontSmallBold, rfg, new RectangleF(rRect.X + S(10), rRect.Y, rRect.Width - S(20), rRect.Height), sf);
                }
                AddHit("rec_jump", "focus", _recommendation.BestAppId ?? "", rRect, L.F("Switch to {0}", "Zu {0} wechseln", _recommendation.BestAppName), true);
                y += S(30);
            }

            if (_config != null && _config.Apps != null)
            {
                foreach (var app in _config.Apps)
                {
                    int h = ComputeCardHeight(app);
                    var cardRect = new RectangleF(pad, y, cardW, h);
                    DrawTrackedAppCard(g, app, cardRect);
                    y += h + S(9);
                }
            }

            if (_config == null || _config.ShowOtherAudioApps)
            {
                DrawOtherAudioAppsSection(g, pad, y, cardW);
            }
        }

        private void DrawTrackedAppCard(Graphics g, TrackedAppProfile app, RectangleF card)
        {
            AppAudioState st;
            if (!_audioStates.TryGetValue(app.Id, out st))
            {
                bool stickyOn = (_config == null || _config.StickyMuteGlobal) && app.StickyMute;
                st = new AppAudioState { AppId = app.Id, IsMuted = stickyOn && app.DesiredMuted, StickyArmed = stickyOn && app.DesiredMuted, Volume = 1f };
            }
            ProviderQuota quota;
            _quotas.TryGetValue(app.Id, out quota);
            AgentActivityInfo activity;
            _activities.TryGetValue(app.Id, out activity);
            BurnRateMetrics burn;
            _burnMetrics.TryGetValue(app.Id, out burn);

            bool isWaiting = (_config == null || _config.AgentStatusEnabled) && activity != null && activity.State == AgentActivityState.DoneWaiting;
            bool isWorking = (_config == null || _config.AgentStatusEnabled) && activity != null && activity.State == AgentActivityState.Working;

            bool isMuted = st.IsMuted;
            bool isPlaying = !isMuted && st.PeakLevel > 0.015f;
            Color accent = IconRenderer.ParseHexColor(app.AccentHex, AccentIndigo);

            bool cardHovered = IsCardHovered(app.Id);
            Color cardBorder = isWaiting ? AmberWarn : (isPlaying ? Color.FromArgb(145, GreenActive.R, GreenActive.G, GreenActive.B) : BorderSubtle);
            using (var path = IconRenderer.CreateRoundedRect(card, S(11)))
            using (var bg = new SolidBrush(cardHovered ? BgCardHover : BgCard))
            using (var border = new Pen(cardBorder, Math.Max(1f, S(1f))))
            {
                g.FillPath(bg, path);
                g.DrawPath(border, path);
            }

            // Left subtle colored accent strip
            using (var stripPath = IconRenderer.CreateRoundedRect(new RectangleF(card.X + S(1.5f), card.Y + S(10), S(3.2f), card.Height - S(20)), S(1.6f)))
            using (var stripBrush = new SolidBrush(isMuted ? Color.FromArgb(95, accent.R, accent.G, accent.B) : accent))
            {
                g.FillPath(stripBrush, stripPath);
            }

            float innerX = card.X + S(13);
            float innerRight = card.Right - S(12);
            float topY = card.Y + S(11);

            // App Avatar Badge (34x34)
            var avatarRect = new RectangleF(innerX, topY, S(34), S(34));
            if (isPlaying)
            {
                using (var glowPen = new Pen(Color.FromArgb(135, 52, 211, 153), S(2.5f)))
                using (var glowPath = IconRenderer.CreateRoundedRect(RectangleF.Inflate(avatarRect, S(2), S(2)), S(10)))
                {
                    g.DrawPath(glowPen, glowPath);
                }
            }
            BrandIcons.DrawAppAvatar(g, app, avatarRect, accent, isMuted, S(9));

            // Right controls on Top Row: Big Mute Pill + Separate Tray Icon Toggle (distinct tray-dock icon!)
            float muteW = S(94);
            float muteH = S(30);
            var muteRect = new RectangleF(innerRight - muteW, topY + S(2), muteW, muteH);
            string muteHitId = "mute:" + app.Id;
            bool muteHover = (_hoveredHitId == muteHitId);

            Color mBg = isMuted ? (muteHover ? RedMutedHover : RedMuted)
                                : (muteHover ? Color.FromArgb(22, 66, 56) : Color.FromArgb(17, 47, 40));
            Color mBorder = isMuted ? RedMutedHover : Color.FromArgb(40, 160, 120);
            Color mFg = isMuted ? Color.White : Color.FromArgb(110, 231, 183);

            using (var mPath = IconRenderer.CreateRoundedRect(muteRect, S(8)))
            using (var bg = new SolidBrush(mBg))
            using (var pen = new Pen(mBorder, Math.Max(1f, S(1f))))
            using (var tb = new SolidBrush(mFg))
            using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                g.FillPath(bg, mPath);
                g.DrawPath(pen, mPath);
                DrawMiniSpeakerGlyph(g, muteRect.X + S(8), muteRect.Y + S(7.5f), S(15), isMuted, mFg);
                g.DrawString(isMuted ? L.MutedUpper : L.SoundOnUpper, _fontSmallBold, tb, new RectangleF(muteRect.X + S(27), muteRect.Y, muteRect.Width - S(29), muteRect.Height), sf);
            }
            AddHit(muteHitId, "mute", app.Id, muteRect, isMuted ? L.F("Unmute {0}", "{0} entmuten", app.DisplayName) : L.F("Mute {0}", "{0} stummschalten", app.DisplayName), true);

            // Per-App Separate Tray Icon Toggle (distinct tray-bar glyph so it's never confused with Flyout Pin!)
            float pinBtnSize = S(28);
            var trayPinRect = new RectangleF(muteRect.X - pinBtnSize - S(6), topY + S(3), pinBtnSize, pinBtnSize);
            string pinHitId = "traypin:" + app.Id;
            bool pinHover = (_hoveredHitId == pinHitId);
            Color pBg = app.ShowOwnTrayIcon
                ? Color.FromArgb(pinHover ? 105 : 70, accent.R, accent.G, accent.B)
                : (pinHover ? Color.FromArgb(50, 60, 80) : Color.FromArgb(34, 39, 52));
            Color pBorder = app.ShowOwnTrayIcon ? accent : BorderSubtle;
            Color pFg = app.ShowOwnTrayIcon ? Color.White : TextSecondary;

            using (var pPath = IconRenderer.CreateRoundedRect(trayPinRect, S(7)))
            using (var bg = new SolidBrush(pBg))
            using (var pen = new Pen(pBorder, Math.Max(1f, S(1f))))
            {
                g.FillPath(bg, pPath);
                g.DrawPath(pen, pPath);
                DrawTrayBadgeGlyph(g, trayPinRect, pFg, app.ShowOwnTrayIcon);
            }
            AddHit(pinHitId, "traypin", app.Id, trayPinRect,
                app.ShowOwnTrayIcon
                    ? L.F("Hide separate system tray icon for {0}", "Eigenes Taskleisten-Icon für {0} ausblenden", app.DisplayName)
                    : L.F("Show separate 1-click tray icon for {0}", "Eigenes 1-Klick Sound-Icon für {0} in Taskleiste anzeigen", app.DisplayName), true);

            // App Title & Live Status (strictly bounded left of trayPinRect with ellipsis!)
            float nameX = avatarRect.Right + S(10);
            float maxTextW = Math.Max(S(24), trayPinRect.X - S(8) - nameX);

            using (var bName = new SolidBrush(TextPrimary))
            using (var sfEllipsis = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            {
                g.DrawString(app.DisplayName, _fontAppName, bName, new RectangleF(nameX, topY - S(1), maxTextW, S(20)), sfEllipsis);
            }

            // Clicking avatar or title jumps straight to that app's window!
            AddHit("focus:" + app.Id, "focus", app.Id, new RectangleF(innerX, topY, (trayPinRect.X - S(6)) - innerX, S(34)),
                L.F("Click: Focus {0} window", "Klick: Direkt ins {0}-Fenster springen", app.DisplayName), true);

            Color dotColor;
            string statusLine;
            if (isWaiting)
            {
                dotColor = AmberWarn;
                statusLine = L.DoneWaiting;
            }
            else if (isWorking)
            {
                dotColor = GreenActive;
                statusLine = isPlaying ? L.T("Working · Playing audio", "Arbeitet · Spielt Audio") : L.Working;
            }
            else if (isPlaying)
            {
                dotColor = GreenActive;
                statusLine = L.T("Playing audio", "Spielt Audio");
            }
            else if (st.HasAudioSession)
            {
                dotColor = isMuted ? RedMuted : Color.FromArgb(96, 165, 250);
                statusLine = isMuted ? L.T("Audio session muted", "Audio-Session stumm") : L.T("Audio session active", "Audio-Session aktiv");
            }
            else if (st.IsProcessRunning)
            {
                dotColor = isMuted ? AmberWarn : Color.FromArgb(148, 163, 184);
                statusLine = isMuted ? L.T("Running · Auto-Mute armed", "Läuft · Auto-Stumm aktiv") : L.T("Running (no audio)", "Läuft (kein Audio)");
            }
            else
            {
                dotColor = st.StickyArmed ? Color.FromArgb(180, 120, 70) : TextMuted;
                statusLine = st.StickyArmed ? L.T("Auto-Mute armed", "Auto-Stumm vorgemerkt") : L.Offline;
            }

            using (var dotBrush = new SolidBrush(dotColor))
            using (var stBrush = new SolidBrush(TextSecondary))
            using (var sfEllipsis = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            {
                g.FillEllipse(dotBrush, nameX, topY + S(21.5f), S(6.5f), S(6.5f));
                g.DrawString(statusLine, _fontMicro, stBrush, new RectangleF(nameX + S(10), topY + S(18), Math.Max(S(20), maxTextW - S(10)), S(16)), sfEllipsis);
            }

            // Middle Row: Volume Slider + Live Audio Peak Meter
            float sliderY = topY + S(44);
            float pctLabelW = S(38);
            float sliderX = innerX;
            float sliderW = Math.Max(S(40), (innerRight - pctLabelW - S(6)) - sliderX);
            var sliderHitRect = new RectangleF(sliderX, sliderY - S(7), sliderW, S(20));

            bool isDraggingThis = (_draggingVolumeAppId == app.Id);
            float displayVol = isDraggingThis ? _draggingVolumeValue : st.Volume;
            bool sliderDimmed = !st.HasAudioSession;

            float trackH = S(5.5f);
            float trackY = sliderY;
            using (var trackPath = IconRenderer.CreateRoundedRect(new RectangleF(sliderX, trackY, sliderW, trackH), trackH / 2f))
            using (var trackBrush = new SolidBrush(Color.FromArgb(42, 48, 64)))
            {
                g.FillPath(trackBrush, trackPath);
            }

            float fillW = Math.Max(0, sliderW * displayVol);
            if (fillW > S(2))
            {
                Color fillCol = isMuted
                    ? Color.FromArgb(100, 116, 139)
                    : (sliderDimmed ? Color.FromArgb(115, accent.R, accent.G, accent.B) : accent);
                using (var fillPath = IconRenderer.CreateRoundedRect(new RectangleF(sliderX, trackY, fillW, trackH), trackH / 2f))
                using (var fillBrush = new SolidBrush(fillCol))
                {
                    g.FillPath(fillBrush, fillPath);
                }
            }

            // Live Audio Peak Meter overlay inside slider track (bright mint-white cap pops cleanly even on green Codex!)
            if (!isMuted && st.PeakLevel > 0.01f)
            {
                float peakW = Math.Min(fillW, sliderW * st.PeakLevel * displayVol);
                if (peakW > S(2))
                {
                    using (var peakPath = IconRenderer.CreateRoundedRect(new RectangleF(sliderX, trackY, peakW, trackH), trackH / 2f))
                    using (var peakBrush = new SolidBrush(Color.FromArgb(175, 167, 243, 208)))
                    {
                        g.FillPath(peakBrush, peakPath);
                    }
                    // Leading crisp white peak pip
                    float pipX = sliderX + Math.Max(S(2), peakW - S(2.5f));
                    using (var pipBrush = new SolidBrush(Color.FromArgb(230, 255, 255, 255)))
                    {
                        g.FillRectangle(pipBrush, pipX, trackY, S(2.2f), trackH);
                    }
                }
            }

            // Slider Thumb
            string sliderHitId = "vol:" + app.Id;
            bool sliderHover = (_hoveredHitId == sliderHitId || isDraggingThis);
            float thumbSize = sliderHover ? S(14) : S(11.5f);
            float thumbX = sliderX + fillW - thumbSize / 2f;
            float thumbY = trackY + trackH / 2f - thumbSize / 2f;
            using (var tBrush = new SolidBrush((isMuted || sliderDimmed) ? Color.FromArgb(160, 175, 195) : Color.White))
            using (var tPen = new Pen((isMuted || sliderDimmed) ? BorderSubtle : accent, S(1.6f)))
            {
                g.FillEllipse(tBrush, thumbX, thumbY, thumbSize, thumbSize);
                g.DrawEllipse(tPen, thumbX, thumbY, thumbSize, thumbSize);
            }
            AddHit(sliderHitId, st.HasAudioSession ? "vol" : "qinfo", app.Id, sliderHitRect,
                st.HasAudioSession ? L.T("Drag or scroll to adjust volume", "Lautstärke ziehen oder Mausrad nutzen") : L.T("App has no active audio session right now", "App hat aktuell keine aktive Audio-Session"), true);

            // Volume percentage text
            using (var volBrush = new SolidBrush((isMuted || sliderDimmed) ? TextMuted : TextSecondary))
            using (var sf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                g.DrawString(string.Format("{0:0}%", displayVol * 100f), _fontSmall, volBrush,
                    new RectangleF(innerRight - pctLabelW, sliderY - S(6), pctLabelW, S(18)), sf);
            }

            // Bottom Row: Quota Section
            bool showQuota = !string.IsNullOrEmpty(app.QuotaProvider) && !string.Equals(app.QuotaProvider, "none", StringComparison.OrdinalIgnoreCase);
            if (showQuota)
            {
                float qTop = sliderY + S(18);
                using (var divPen = new Pen(DividerColor, 1f))
                {
                    g.DrawLine(divPen, innerX, qTop, innerRight, qTop);
                }
                DrawQuotaBlock(g, app, quota, burn, new RectangleF(innerX, qTop + S(7), innerRight - innerX, card.Bottom - qTop - S(12)));
            }
        }

        private void DrawQuotaBlock(Graphics g, TrackedAppProfile app, ProviderQuota quota, BurnRateMetrics burn, RectangleF area)
        {
            // Dashboard jump link button on right
            float linkW = S(22);
            var linkRect = new RectangleF(area.Right - linkW, area.Y, linkW, S(18));
            bool hasUrl = !string.IsNullOrWhiteSpace(app.DashboardUrl);
            if (hasUrl)
            {
                string linkId = "url:" + app.Id;
                bool lHover = (_hoveredHitId == linkId);
                using (var lp = IconRenderer.CreateRoundedRect(linkRect, S(4)))
                using (var lbg = new SolidBrush(lHover ? Color.FromArgb(55, 65, 85) : Color.FromArgb(34, 40, 54)))
                using (var lfg = new SolidBrush(lHover ? TextPrimary : TextSecondary))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.FillPath(lbg, lp);
                    g.DrawString("↗", _fontSmallBold, lfg, linkRect, sf);
                }
                AddHit(linkId, "url", app.Id, linkRect, L.T("Open usage dashboard in browser (", "Usage-Dashboard im Browser öffnen (") + app.DashboardUrl + ")", true);
            }

            float contentRight = hasUrl ? (linkRect.X - S(6)) : area.Right;
            float contentW = Math.Max(S(40), contentRight - area.X);

            if (quota == null || quota.Status == QuotaStatus.Loading)
            {
                using (var b = new SolidBrush(TextMuted))
                {
                    g.DrawString(L.T("Loading quota...", "Lade Quota..."), _fontSmall, b, area.X, area.Y + S(2));
                }
                return;
            }

            string detailTip = BuildQuotaTooltip(app.DisplayName, quota);

            if (quota.Primary != null)
            {
                DrawQuotaBarRow(g, quota.Primary, area.X, area.Y, contentW, quota.SourceTag, true);
                float nextY = area.Y + S(25);
                if (quota.Secondary != null)
                {
                    DrawQuotaBarRow(g, quota.Secondary, area.X, nextY, contentW, null, false);
                    nextY += S(23);
                }
                else if (!string.IsNullOrEmpty(quota.Footnote))
                {
                    using (var fb = new SolidBrush(TextMuted))
                    using (var sf = new StringFormat { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                    {
                        g.DrawString(quota.Footnote, _fontMicro, fb, new RectangleF(area.X, nextY, area.Width, S(16)), sf);
                    }
                    nextY += S(17);
                }
                if (burn != null && !string.IsNullOrEmpty(burn.SummaryText))
                {
                    using (var bb = new SolidBrush(burn.WillHitLimitBeforeReset ? AmberWarn : TextMuted))
                    using (var sf = new StringFormat { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                    {
                        g.DrawString(burn.SummaryText, _fontMicro, bb, new RectangleF(area.X, nextY, area.Width, S(15)), sf);
                    }
                }
                AddHit("qinfo:" + app.Id, "qinfo", app.Id, new RectangleF(area.X, area.Y, contentW, area.Height), detailTip, true);
            }
            else
            {
                // Bounded local text summary / error / not-configured block (zero overflow!)
                string tag = quota.SourceTag ?? "";
                float tagW = 0;
                if (!string.IsNullOrEmpty(tag))
                {
                    tagW = Math.Min(S(90), MeasurePillWidth(g, tag));
                    bool warnTag = quota.Status == QuotaStatus.RateLimited || quota.Status == QuotaStatus.Error;
                    DrawMiniPill(g, tag, area.X, area.Y + S(1), tagW,
                        warnTag ? Color.FromArgb(62, 34, 34) : Color.FromArgb(38, 46, 62),
                        warnTag ? Color.FromArgb(252, 165, 165) : TextSecondary);
                }

                float headX = area.X + (tagW > 0 ? tagW + S(6) : 0);
                float headW = Math.Max(S(24), contentRight - headX);

                using (var hb = new SolidBrush(TextSecondary))
                using (var fb = new SolidBrush(TextMuted))
                using (var sf = new StringFormat { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                {
                    string headline = quota.Headline ?? "Keine Daten";
                    g.DrawString(headline, _fontSmallBold, hb, new RectangleF(headX, area.Y + S(1), headW, S(17)), sf);
                    if (!string.IsNullOrEmpty(quota.Footnote))
                    {
                        g.DrawString(quota.Footnote, _fontMicro, fb, new RectangleF(area.X, area.Y + S(20), area.Width, S(16)), sf);
                    }
                }
                AddHit("qinfo:" + app.Id, "qinfo", app.Id, new RectangleF(area.X, area.Y, contentW, area.Height), detailTip, true);
            }
        }

        private void DrawQuotaBarRow(Graphics g, QuotaWindow win, float x, float y, float width, string sourceTag, bool showTag)
        {
            double roundedUsed = Math.Round(win.UsedPercent);
            double roundedRem = Math.Max(0, Math.Min(100, 100 - roundedUsed));
            Color barColor = GetQuotaColor(roundedUsed);
            string resetText = win.FormatResetCountdown();

            // Measure & lay out right side FIRST so left label can never collide!
            float rightEdge = x + width;
            if (showTag && !string.IsNullOrEmpty(sourceTag))
            {
                float pillW = Math.Min(S(96), MeasurePillWidth(g, sourceTag));
                rightEdge -= pillW;
                bool isWarnPill = sourceTag.IndexOf("429", StringComparison.OrdinalIgnoreCase) >= 0;
                DrawMiniPill(g, sourceTag, rightEdge, y - S(1), pillW,
                    isWarnPill ? Color.FromArgb(68, 36, 26) : Color.FromArgb(36, 44, 60),
                    isWarnPill ? AmberWarn : TextSecondary);
                rightEdge -= S(6);
            }

            if (!string.IsNullOrEmpty(resetText))
            {
                var resetSize = g.MeasureString(resetText, _fontMicro);
                float rw = Math.Min(S(96), resetSize.Width + S(2));
                rightEdge -= rw;
                using (var rb = new SolidBrush(TextMuted))
                using (var sf = new StringFormat { Alignment = StringAlignment.Far, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                {
                    g.DrawString(resetText, _fontMicro, rb, new RectangleF(rightEdge, y, rw, S(15)), sf);
                }
                rightEdge -= S(6);
            }

            // Left side: [Trimmed Label:] [XX% frei] bounded strictly left of rightEdge
            string pctText = L.F("{0:0}% free", "{0:0}% frei", roundedRem);
            float pctW = g.MeasureString(pctText, _fontSmallBold).Width + S(2);
            float availLeftW = Math.Max(S(30), rightEdge - x);
            float maxLblW = Math.Max(S(18), availLeftW - pctW - S(2));

            string lblWithColon = (win.Label ?? "Pool") + ":";
            float rawLblW = g.MeasureString(lblWithColon, _fontMicro).Width;
            float actualLblW = Math.Min(rawLblW, maxLblW);

            using (var lblBrush = new SolidBrush(TextSecondary))
            using (var pctBrush = new SolidBrush(barColor))
            using (var sf = new StringFormat { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            {
                g.DrawString(lblWithColon, _fontMicro, lblBrush, new RectangleF(x, y, actualLblW + S(2), S(15)), sf);
                float pctX = x + actualLblW + S(2);
                float pctAvail = Math.Max(S(16), rightEdge - pctX);
                g.DrawString(pctText, _fontSmallBold, pctBrush, new RectangleF(pctX, y - S(1), pctAvail, S(16)), sf);
            }

            // Fuel gauge progress bar
            float barY = y + S(15);
            float barH = S(4.5f);
            using (var bgPath = IconRenderer.CreateRoundedRect(new RectangleF(x, barY, width, barH), barH / 2f))
            using (var bgBrush = new SolidBrush(Color.FromArgb(38, 44, 58)))
            {
                g.FillPath(bgBrush, bgPath);
            }

            float remFrac = (float)(win.RemainingPercent / 100.0);
            float barFillW = Math.Max(remFrac > 0.01f ? S(4) : 0, width * remFrac);
            if (barFillW > 0)
            {
                using (var fPath = IconRenderer.CreateRoundedRect(new RectangleF(x, barY, barFillW, barH), barH / 2f))
                using (var fBrush = new SolidBrush(barColor))
                {
                    g.FillPath(fBrush, fPath);
                }
            }
        }

        private void DrawOtherAudioAppsSection(Graphics g, float x, float y, float width)
        {
            var hdrRect = new RectangleF(x, y, width, S(26));
            bool hoverHdr = (_hoveredHitId == "other_toggle");
            using (var path = IconRenderer.CreateRoundedRect(hdrRect, S(6)))
            using (var bg = new SolidBrush(hoverHdr ? Color.FromArgb(30, 35, 48) : Color.Transparent))
            using (var tb = new SolidBrush(TextSecondary))
            using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
            {
                g.FillPath(bg, path);
                string arrow = _otherAppsExpanded ? "▾" : "▸";
                string text = L.F("{0} Other Windows Audio Apps ({1})", "{0} Weitere Windows Audio-Apps ({1})", arrow, _otherApps.Count);
                g.DrawString(text, _fontSmallBold, tb, new RectangleF(x + S(6), y, width - S(12), S(26)), sf);
            }
            AddHit("other_toggle", "other_toggle", "", hdrRect, L.T("Expand/collapse other active audio apps", "Weitere laufende Audio-Apps ein-/ausklappen & pinnen"), true);

            if (!_otherAppsExpanded) return;

            float rowY = y + S(30);
            if (_otherApps.Count == 0)
            {
                using (var b = new SolidBrush(TextMuted))
                {
                    g.DrawString(L.T("No other active audio sessions right now.", "Aktuell keine weiteren Audio-Sessions aktiv."), _fontSmall, b, x + S(8), rowY + S(6));
                }
                return;
            }

            foreach (var row in _otherApps)
            {
                var rRect = new RectangleF(x, rowY, width, S(32));
                using (var rp = IconRenderer.CreateRoundedRect(rRect, S(7)))
                using (var bg = new SolidBrush(BgCard))
                using (var pen = new Pen(BorderSubtle, 1f))
                {
                    g.FillPath(bg, rp);
                    g.DrawPath(pen, rp);
                }

                Color dot = row.IsMuted ? RedMuted : (row.PeakLevel > 0.015f ? GreenActive : TextMuted);
                using (var db = new SolidBrush(dot))
                {
                    g.FillEllipse(db, rRect.X + S(10), rRect.Y + S(12.5f), S(7), S(7));
                }

                using (var nb = new SolidBrush(TextPrimary))
                using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                {
                    g.DrawString(row.DisplayName, _fontBody, nb, new RectangleF(rRect.X + S(23), rRect.Y, Math.Max(S(24), rRect.Width - S(138)), rRect.Height), sf);
                }

                // + Pin / Assign button (opens choice menu: New Card OR Assign to Claude/Antigravity/Codex!)
                var pinRect = new RectangleF(rRect.Right - S(108), rRect.Y + S(4), S(50), S(24));
                string pinId = "addother:" + row.ProcessName;
                bool pHov = (_hoveredHitId == pinId);
                using (var pp = IconRenderer.CreateRoundedRect(pinRect, S(5)))
                using (var pbg = new SolidBrush(pHov ? Color.FromArgb(55, 65, 90) : Color.FromArgb(36, 42, 56)))
                using (var pfg = new SolidBrush(TextPrimary))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.FillPath(pbg, pp);
                    g.DrawString("+ Pin", _fontMicro, pfg, pinRect, sf);
                }
                AddHit(pinId, "addother", row.ProcessName, pinRect, L.F("Pin {0} as card or assign to an AI app", "{0} als Karte pinnen oder einer AI-App zuordnen", row.DisplayName), true);

                // Quick Mute Button
                var mRect = new RectangleF(rRect.Right - S(54), rRect.Y + S(4), S(48), S(24));
                string mId = "muteother:" + row.ProcessName;
                bool mHov = (_hoveredHitId == mId);
                using (var mp = IconRenderer.CreateRoundedRect(mRect, S(5)))
                using (var mbg = new SolidBrush(row.IsMuted ? (mHov ? RedMutedHover : RedMuted) : (mHov ? Color.FromArgb(46, 54, 72) : Color.FromArgb(34, 40, 54))))
                using (var mfg = new SolidBrush(row.IsMuted ? Color.White : TextPrimary))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.FillPath(mbg, mp);
                    g.DrawString(row.IsMuted ? L.MutedShort : L.OnShort, _fontMicro, mfg, mRect, sf);
                }
                AddHit(mId, "muteother", row.ProcessName, mRect, row.IsMuted ? L.F("Unmute {0}", "{0} entmuten", row.DisplayName) : L.F("Mute {0}", "{0} stummschalten", row.DisplayName), true);

                rowY += S(36);
            }
        }

        private void DrawFooter(Graphics g, int y, int footerH)
        {
            using (var bg = new SolidBrush(BgHeader))
            {
                g.FillRectangle(bg, 0, y, Width, footerH);
            }
            using (var div = new Pen(DividerColor, 1f))
            {
                g.DrawLine(div, 0, y, Width, y);
            }

            string hotkeyText;
            Color hkColor = TextMuted;
            if (_config != null && _config.GlobalHotkeyEnabled && !string.IsNullOrWhiteSpace(_config.GlobalHotkeySpec))
            {
                if (_hotkeyConflict)
                {
                    hotkeyText = L.F("Hotkey in use ({0})", "Hotkey belegt ({0})", _config.GlobalHotkeySpec);
                    hkColor = AmberWarn;
                }
                else
                {
                    hotkeyText = _config.GlobalHotkeySpec + L.T(": Mute all", ": Alle stumm");
                }
            }
            else
            {
                hotkeyText = L.T("Hotkey off", "Hotkey aus");
            }

            var exitRect = new RectangleF(Width - S(64), y + S(5), S(52), footerH - S(10));
            bool exitHover = (_hoveredHitId == "ftr_exit");
            using (var eb = new SolidBrush(exitHover ? RedMutedHover : TextMuted))
            using (var sf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
            {
                g.DrawString(L.Quit, _fontMicro, eb, exitRect, sf);
            }
            AddHit("ftr_exit", "exit", "", exitRect, L.T("Quit AgentMute completely", "AgentMute komplett beenden"), false);

            bool hasUpdate = _updateInfo != null && _updateInfo.UpdateAvailable && !string.IsNullOrEmpty(_updateInfo.LatestVersion);
            float rightBound = exitRect.X - S(6);

            if (hasUpdate)
            {
                string updLabel = "↑ Update v" + _updateInfo.LatestVersion;
                float updW = Math.Min(S(104), g.MeasureString(updLabel, _fontMicro).Width + S(12));
                var updRect = new RectangleF(rightBound - updW, y + (footerH - S(18)) / 2f, updW, S(18));
                bool updHover = (_hoveredHitId == "ftr_update");
                using (var up = IconRenderer.CreateRoundedRect(updRect, S(5)))
                using (var ubg = new SolidBrush(updHover ? Color.FromArgb(79, 82, 225) : Color.FromArgb(44, 48, 102)))
                using (var upen = new Pen(AccentIndigo, 1f))
                using (var ufg = new SolidBrush(Color.White))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                {
                    g.FillPath(ubg, up);
                    g.DrawPath(upen, up);
                    g.DrawString(updLabel, _fontMicro, ufg, updRect, sf);
                }
                AddHit("ftr_update", "update", "", updRect, L.F("Download new version v{0}", "Neue Version v{0} herunterladen", _updateInfo.LatestVersion), false);
                rightBound = updRect.X - S(6);
            }
            else
            {
                string syncLabel = _lastQuotaRefreshLocal > DateTime.MinValue
                    ? ("Quota " + _lastQuotaRefreshLocal.ToString("HH:mm"))
                    : "";
                if (!string.IsNullOrEmpty(syncLabel))
                {
                    float syncW = S(86);
                    using (var sb = new SolidBrush(TextMuted))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
                    {
                        g.DrawString(syncLabel, _fontMicro, sb, new RectangleF(rightBound - syncW, y, syncW, footerH), sf);
                    }
                    rightBound -= syncW + S(4);
                }
            }

            float hkMaxW = Math.Max(S(60), rightBound - S(14));
            using (var b = new SolidBrush(hkColor))
            using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            {
                g.DrawString(hotkeyText, _fontMicro, b, new RectangleF(S(14), y, hkMaxW, footerH), sf);
            }
        }

        // ====================================================================
        // MINI VECTOR GLYPHS & PILLS
        // ====================================================================

        private bool IsCardHovered(string appId)
        {
            if (string.IsNullOrEmpty(_hoveredHitId) || string.IsNullOrEmpty(appId)) return false;
            string suffix = ":" + appId;
            if (!_hoveredHitId.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return false;
            return _hoveredHitId.StartsWith("mute:", StringComparison.OrdinalIgnoreCase) ||
                   _hoveredHitId.StartsWith("traypin:", StringComparison.OrdinalIgnoreCase) ||
                   _hoveredHitId.StartsWith("focus:", StringComparison.OrdinalIgnoreCase) ||
                   _hoveredHitId.StartsWith("vol:", StringComparison.OrdinalIgnoreCase) ||
                   _hoveredHitId.StartsWith("url:", StringComparison.OrdinalIgnoreCase) ||
                   _hoveredHitId.StartsWith("qinfo:", StringComparison.OrdinalIgnoreCase);
        }

        private void DrawIconButton(Graphics g, string id, RectangleF rect, string tooltip, bool active, Action<Graphics, RectangleF, Color> drawGlyph)
        {
            bool hover = (_hoveredHitId == id);
            Color bg = active ? Color.FromArgb(55, AccentIndigo.R, AccentIndigo.G, AccentIndigo.B)
                              : (hover ? Color.FromArgb(46, 54, 72) : Color.FromArgb(30, 35, 48));
            Color border = active ? AccentIndigo : BorderSubtle;
            Color fg = active ? Color.White : (hover ? TextPrimary : TextSecondary);

            using (var p = IconRenderer.CreateRoundedRect(rect, S(7)))
            using (var br = new SolidBrush(bg))
            using (var pen = new Pen(border, Math.Max(1f, S(1f))))
            {
                g.FillPath(br, p);
                g.DrawPath(pen, p);
            }
            drawGlyph(g, rect, fg);
            AddHit(id, id, "", rect, tooltip, false);
        }

        private static void DrawMiniSpeakerGlyph(Graphics g, float x, float y, float size, bool muted, Color color)
        {
            float u = size / 16f;
            PointF[] cone = new PointF[]
            {
                new PointF(x + 1.5f * u, y + 5.5f * u),
                new PointF(x + 4.8f * u, y + 5.5f * u),
                new PointF(x + 8.8f * u, y + 2.2f * u),
                new PointF(x + 8.8f * u, y + 13.8f * u),
                new PointF(x + 4.8f * u, y + 10.5f * u),
                new PointF(x + 1.5f * u, y + 10.5f * u)
            };
            using (var br = new SolidBrush(color))
            {
                g.FillPolygon(br, cone);
            }

            using (var pen = new Pen(color, Math.Max(1.4f, 1.5f * u)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                if (muted)
                {
                    g.DrawLine(pen, x + 10.8f * u, y + 5.2f * u, x + 14.8f * u, y + 10.8f * u);
                    g.DrawLine(pen, x + 14.8f * u, y + 5.2f * u, x + 10.8f * u, y + 10.8f * u);
                }
                else
                {
                    g.DrawArc(pen, x + 7.6f * u, y + 4.8f * u, 4.4f * u, 6.4f * u, -55, 110);
                    g.DrawArc(pen, x + 8.6f * u, y + 2.6f * u, 6.4f * u, 10.8f * u, -55, 110);
                }
            }
        }

        private void DrawRefreshGlyph(Graphics g, RectangleF r, Color fg, float rotationDeg)
        {
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;
            float rad = S(5.5f);

            var state = g.Save();
            g.TranslateTransform(cx, cy);
            if (rotationDeg != 0f) g.RotateTransform(rotationDeg);

            using (var pen = new Pen(fg, S(1.6f)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawArc(pen, -rad, -rad, rad * 2, rad * 2, -45, 285);
                // Crisp tangential arrowhead at start angle (-45 deg -> top-right)
                float tipX = (float)(Math.Cos(-Math.PI / 4.0) * rad);
                float tipY = (float)(Math.Sin(-Math.PI / 4.0) * rad);
                g.DrawLine(pen, tipX, tipY, tipX - S(3.2f), tipY - S(0.4f));
                g.DrawLine(pen, tipX, tipY, tipX + S(0.4f), tipY - S(3.2f));
            }
            g.Restore(state);
        }

        // Distinct mini taskbar/tray-dock glyph for Per-App Separate Tray Icon button (avoids confusion with header Flyout Pin!)
        private void DrawTrayBadgeGlyph(Graphics g, RectangleF r, Color fg, bool filled)
        {
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;
            var box = new RectangleF(cx - S(6), cy - S(4.5f), S(12), S(9));
            using (var pen = new Pen(fg, S(1.4f)))
            using (var br = new SolidBrush(fg))
            {
                using (var p = IconRenderer.CreateRoundedRect(box, S(2)))
                {
                    g.DrawPath(pen, p);
                }
                // Mini taskbar strip at bottom + right tray dot
                var bar = new RectangleF(box.X + S(1.5f), box.Bottom - S(3.2f), box.Width - S(3f), S(1.8f));
                if (filled) g.FillRectangle(br, bar);
                else g.DrawLine(pen, bar.X, bar.Bottom - S(0.5f), bar.Right, bar.Bottom - S(0.5f));
                g.FillEllipse(br, box.Right - S(3.6f), box.Y + S(1.8f), S(2.0f), S(2.0f));
            }
        }

        private void DrawPinGlyph(Graphics g, RectangleF r, Color fg, bool filled)
        {
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;
            using (var pen = new Pen(fg, S(1.5f)))
            using (var br = new SolidBrush(fg))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                var head = new RectangleF(cx - S(3.5f), cy - S(5.5f), S(7), S(5.5f));
                if (filled) g.FillRectangle(br, head);
                else g.DrawRectangle(pen, head.X, head.Y, head.Width, head.Height);
                g.DrawLine(pen, cx - S(5), cy + S(0.5f), cx + S(5), cy + S(0.5f));
                g.DrawLine(pen, cx, cy + S(0.5f), cx, cy + S(6));
            }
        }

        private void DrawGearGlyph(Graphics g, RectangleF r, Color fg)
        {
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;
            float outer = S(5.8f);
            float inner = S(2.6f);
            using (var pen = new Pen(fg, S(1.6f)))
            {
                g.DrawEllipse(pen, cx - inner, cy - inner, inner * 2, inner * 2);
                g.DrawEllipse(pen, cx - outer * 0.78f, cy - outer * 0.78f, outer * 1.56f, outer * 1.56f);
                for (int i = 0; i < 6; i++)
                {
                    double ang = i * Math.PI / 3.0;
                    float x1 = cx + (float)(Math.Cos(ang) * outer * 0.78f);
                    float y1 = cy + (float)(Math.Sin(ang) * outer * 0.78f);
                    float x2 = cx + (float)(Math.Cos(ang) * (outer + S(1.2f)));
                    float y2 = cy + (float)(Math.Sin(ang) * (outer + S(1.2f)));
                    g.DrawLine(pen, x1, y1, x2, y2);
                }
            }
        }

        private float MeasurePillWidth(Graphics g, string text)
        {
            var sz = g.MeasureString(text, _fontMicro);
            return sz.Width + S(8);
        }

        private void DrawMiniPill(Graphics g, string text, float x, float y, float w, Color bgColor, Color fgColor)
        {
            var rect = new RectangleF(x, y, w, S(14));
            using (var p = IconRenderer.CreateRoundedRect(rect, S(4)))
            using (var bg = new SolidBrush(bgColor))
            using (var fg = new SolidBrush(fgColor))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            {
                g.FillPath(bg, p);
                g.DrawString(text, _fontMicro, fg, rect, sf);
            }
        }

        private static Color GetQuotaColor(double usedPercent)
        {
            if (usedPercent >= 85.0) return Color.FromArgb(248, 113, 113);
            if (usedPercent >= 60.0) return AmberWarn;
            return GreenActive;
        }

        private static string BuildQuotaTooltip(string appName, ProviderQuota q)
        {
            var lines = new List<string>();
            lines.Add(string.Format("{0} Quota ({1})", appName, q.SourceTag ?? q.Status.ToString()));
            if (q.AllWindows != null && q.AllWindows.Count > 0)
            {
                foreach (var w in q.AllWindows)
                {
                    string reset = w.FormatResetCountdown();
                    lines.Add(string.Format("• {0}: {1:0}% frei ({2:0}% genutzt){3}",
                        w.Label, w.RemainingPercent, w.UsedPercent,
                        string.IsNullOrEmpty(reset) ? "" : (" · " + reset)));
                }
            }
            else if (!string.IsNullOrEmpty(q.Headline))
            {
                lines.Add(q.Headline);
            }
            if (!string.IsNullOrEmpty(q.Footnote))
            {
                lines.Add(q.Footnote);
            }
            return string.Join("\n", lines);
        }

        // ====================================================================
        // HIT TESTING & INTERACTION
        // ====================================================================

        private void AddHit(string id, string kind, string targetId, RectangleF rect, string tooltip, bool inScrollArea)
        {
            _hitZones.Add(new HitZone
            {
                Id = id,
                Kind = kind,
                TargetId = targetId,
                Rect = rect,
                Tooltip = tooltip,
                InScrollArea = inScrollArea
            });
        }

        private HitZone FindHit(Point pt)
        {
            int headerH = Si(56);
            int footerTop = Height - Si(34);
            for (int i = _hitZones.Count - 1; i >= 0; i--)
            {
                var z = _hitZones[i];
                if (z.InScrollArea && (pt.Y < headerH || pt.Y > footerTop)) continue;
                if (z.Rect.Contains(pt)) return z;
            }
            return null;
        }

        private void OnFlyoutMouseMove(object sender, MouseEventArgs e)
        {
            if (_draggingScrollbar)
            {
                UpdateScrollFromMouseY(e.Y);
                return;
            }
            if (_draggingVolumeAppId != null)
            {
                UpdateSliderFromMouseX(_draggingVolumeAppId, _draggingSliderRect, e.X, false);
                return;
            }

            var hit = FindHit(e.Location);
            string newId = hit != null ? hit.Id : null;
            if (newId != _hoveredHitId)
            {
                _hoveredHitId = newId;
                Cursor = (hit != null && hit.Kind != "qinfo") ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }

            string tip = hit != null ? (hit.Tooltip ?? "") : "";
            if (tip != _lastTipText)
            {
                _lastTipText = tip;
                if (string.IsNullOrEmpty(tip)) _toolTip.Hide(this);
                else _toolTip.SetToolTip(this, tip);
            }
        }

        private void OnFlyoutMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;

            var hit = FindHit(e.Location);
            if (hit == null) return;

            if (hit.Kind == "scrollbar")
            {
                _draggingScrollbar = true;
                Capture = true;
                if (_scrollbarThumbRect.Contains(e.Location))
                {
                    _scrollDragOffsetY = e.Y - _scrollbarThumbRect.Y;
                }
                else
                {
                    _scrollDragOffsetY = _scrollbarThumbRect.Height / 2f;
                    UpdateScrollFromMouseY(e.Y);
                }
                return;
            }

            if (_controller == null) return;

            if (hit.Kind == "mute")
            {
                _controller.ToggleAppMute(hit.TargetId);
            }
            else if (hit.Kind == "focus")
            {
                if (_controller.FocusAppWindow(hit.TargetId) && !_pinnedOpen)
                {
                    Hide();
                }
            }
            else if (hit.Kind == "traypin")
            {
                _controller.TogglePerAppTrayIcon(hit.TargetId);
            }
            else if (hit.Kind == "vol")
            {
                _draggingVolumeAppId = hit.TargetId;
                _draggingSliderRect = hit.Rect;
                Capture = true;
                UpdateSliderFromMouseX(hit.TargetId, hit.Rect, e.X, true);
            }
            else if (hit.Kind == "url")
            {
                _controller.OpenAppDashboard(hit.TargetId);
            }
            else if (hit.Kind == "muteall")
            {
                _controller.ToggleMuteAll();
            }
            else if (hit.Kind == "hdr_refresh")
            {
                _controller.TriggerQuotaRefresh(true);
            }
            else if (hit.Kind == "hdr_pin")
            {
                _pinnedOpen = !_pinnedOpen;
                Invalidate();
            }
            else if (hit.Kind == "hdr_settings")
            {
                _controller.OpenSettingsDialog();
            }
            else if (hit.Kind == "other_toggle")
            {
                _otherAppsExpanded = !_otherAppsExpanded;
                _hoveredHitId = null;
                UpdateDimensionsAndPosition(false);
                Invalidate();
            }
            else if (hit.Kind == "muteother")
            {
                _controller.ToggleOtherProcessMute(hit.TargetId);
            }
            else if (hit.Kind == "addother")
            {
                ShowPinOtherAppMenu(hit.TargetId, e.Location);
            }
            else if (hit.Kind == "update")
            {
                _controller.OpenUpdateReleasePage();
            }
            else if (hit.Kind == "exit")
            {
                _controller.ExitApplication();
            }
        }

        private void ShowPinOtherAppMenu(string processName, Point pt)
        {
            if (_controller == null || string.IsNullOrWhiteSpace(processName)) return;

            var menu = new ContextMenuStrip();
            menu.Renderer = new DarkMenuRenderer();
            SuppressDeactivate = true;

            bool isSharedHost = string.Equals(processName, "msedgewebview2", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(processName, "svchost", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(processName, "rundll32", StringComparison.OrdinalIgnoreCase);

            var asCard = new ToolStripMenuItem(isSharedHost
                ? L.T("Pin as card (Note: shared host)", "Als eigene Karte (Achtung: Shared Host)")
                : L.T("Pin as own card", "Als eigene Karte hinzufügen"));
            asCard.Click += delegate { _controller.PinOtherProcessAsTrackedApp(processName); };
            menu.Items.Add(asCard);

            if (_config != null && _config.Apps != null && _config.Apps.Count > 0)
            {
                menu.Items.Add(new ToolStripSeparator());
                foreach (var app in _config.Apps)
                {
                    var capturedAppId = app.Id;
                    var assignItem = new ToolStripMenuItem(L.F("Assign to \"{0}\"", "Zu \"{0}\" zuordnen", app.DisplayName));
                    assignItem.Click += delegate { _controller.AssignProcessToTrackedApp(capturedAppId, processName); };
                    menu.Items.Add(assignItem);
                }
            }

            menu.Closed += delegate
            {
                SuppressDeactivate = false;
                if (!IsDisposed && IsHandleCreated)
                {
                    try { BeginInvoke((Action)delegate { menu.Dispose(); }); } catch { }
                }
                else
                {
                    try { menu.Dispose(); } catch { }
                }
            };

            menu.Show(this, pt);
        }

        private void OnFlyoutMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;

            if (_draggingScrollbar)
            {
                _draggingScrollbar = false;
                Capture = false;
                Invalidate();
            }
            if (_draggingVolumeAppId != null)
            {
                string id = _draggingVolumeAppId;
                float val = _draggingVolumeValue;
                _draggingVolumeAppId = null;
                Capture = false;
                if (_controller != null) _controller.SetAppVolume(id, val, true);
                Invalidate();
            }
        }

        private void OnFlyoutMouseCaptureChanged(object sender, EventArgs e)
        {
            if (_draggingVolumeAppId != null || _draggingScrollbar)
            {
                _draggingVolumeAppId = null;
                _draggingScrollbar = false;
                Invalidate();
            }
        }

        private void OnFlyoutMouseLeave(object sender, EventArgs e)
        {
            if (_draggingVolumeAppId == null && !_draggingScrollbar)
            {
                if (_hoveredHitId != null)
                {
                    _hoveredHitId = null;
                    Cursor = Cursors.Default;
                    Invalidate();
                }
                if (!string.IsNullOrEmpty(_lastTipText))
                {
                    _lastTipText = "";
                    _toolTip.Hide(this);
                }
            }
        }

        private void OnFlyoutMouseWheel(object sender, MouseEventArgs e)
        {
            var hit = FindHit(e.Location);
            float notches = e.Delta / 120f;

            if (hit != null && hit.Kind == "vol" && _controller != null)
            {
                AppAudioState st;
                float current = _audioStates.TryGetValue(hit.TargetId, out st) ? st.Volume : 1.0f;
                float next = Math.Max(0f, Math.Min(1f, current + notches * 0.05f));
                _controller.SetAppVolume(hit.TargetId, next, true);
                return;
            }

            int headerH = Si(56);
            int footerH = Si(34);
            int viewH = Math.Max(10, Height - headerH - footerH);
            int maxScroll = Math.Max(0, _contentHeight - viewH);
            if (maxScroll > 0)
            {
                _scrollOffset -= (int)Math.Round(notches * Si(36));
                if (_scrollOffset < 0) _scrollOffset = 0;
                if (_scrollOffset > maxScroll) _scrollOffset = maxScroll;
                Invalidate();
            }
        }

        private void UpdateScrollFromMouseY(int mouseY)
        {
            int headerH = Si(56);
            int footerH = Si(34);
            int viewH = Math.Max(10, Height - headerH - footerH);
            int maxScroll = Math.Max(0, _contentHeight - viewH);
            if (maxScroll <= 0) return;

            float usableTrack = Math.Max(1f, _scrollbarTrackRect.Height - _scrollbarThumbRect.Height);
            float frac = ((mouseY - _scrollDragOffsetY) - _scrollbarTrackRect.Y) / usableTrack;
            if (frac < 0f) frac = 0f;
            if (frac > 1f) frac = 1f;
            _scrollOffset = (int)Math.Round(frac * maxScroll);
            Invalidate();
        }

        private void UpdateSliderFromMouseX(string appId, RectangleF sliderRect, int mouseX, bool immediateCommit)
        {
            if (sliderRect.Width <= 1f) return;
            float frac = (mouseX - sliderRect.X) / sliderRect.Width;
            if (frac < 0f) frac = 0f;
            if (frac > 1f) frac = 1f;
            _draggingVolumeValue = frac;

            // Throttle COM volume writes during smooth dragging (~35ms) while repainting thumb instantly at 60fps
            int now = Environment.TickCount;
            if (_controller != null && (immediateCommit || unchecked(now - _lastVolumeCommitTick) >= 35))
            {
                _lastVolumeCommitTick = now;
                _controller.SetAppVolume(appId, frac, false);
            }
            Invalidate();
        }

        private void OnFlyoutKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                Hide();
                e.Handled = true;
            }
        }

        private void OnFlyoutDeactivate(object sender, EventArgs e)
        {
            if (!_pinnedOpen && !SuppressDeactivate)
            {
                LastDeactivateHideTick = Environment.TickCount;
                Hide();
            }
        }

        private void DisposeFonts()
        {
            if (_fontTitle != null) { _fontTitle.Dispose(); _fontTitle = null; }
            if (_fontAppName != null) { _fontAppName.Dispose(); _fontAppName = null; }
            if (_fontBody != null) { _fontBody.Dispose(); _fontBody = null; }
            if (_fontSmall != null) { _fontSmall.Dispose(); _fontSmall = null; }
            if (_fontSmallBold != null) { _fontSmallBold.Dispose(); _fontSmallBold = null; }
            if (_fontMicro != null) { _fontMicro.Dispose(); _fontMicro = null; }
            if (_fontBadge != null) { _fontBadge.Dispose(); _fontBadge = null; }
            if (_fontBadgeSmall != null) { _fontBadgeSmall.Dispose(); _fontBadgeSmall = null; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_spinnerTimer != null) _spinnerTimer.Dispose();
                DisposeFonts();
                if (_toolTip != null) _toolTip.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
