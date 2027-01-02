using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AIOverseer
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

        // Obsidian Hairline Palette (Pure Neutral Carbon — zero cold blue cast, zero muddy yellow)
        private static readonly Color BgRoot = Color.FromArgb(9, 9, 11);
        private static readonly Color BgHeader = Color.FromArgb(9, 9, 11);
        private static readonly Color BgCard = Color.FromArgb(16, 16, 19);
        private static readonly Color BgCardHover = Color.FromArgb(20, 20, 24);
        private static readonly Color BgControl = Color.FromArgb(24, 24, 29);
        private static readonly Color BgControlHover = Color.FromArgb(34, 34, 41);
        private static readonly Color BorderSubtle = Color.FromArgb(35, 35, 41);
        private static readonly Color BorderControl = Color.FromArgb(42, 42, 50);
        private static readonly Color DividerColor = Color.FromArgb(29, 29, 34);
        private static readonly Color TrackBg = Color.FromArgb(34, 34, 40);
        private static readonly Color SliderFill = Color.FromArgb(212, 212, 220);
        private static readonly Color TextPrimary = Color.FromArgb(250, 250, 250);
        private static readonly Color TextSecondary = Color.FromArgb(164, 164, 174);
        private static readonly Color TextMuted = Color.FromArgb(116, 116, 128);
        private static readonly Color RedMuted = Color.FromArgb(244, 63, 94);
        private static readonly Color RedMutedHover = Color.FromArgb(251, 113, 133);
        private static readonly Color MutedPillBg = Color.FromArgb(38, 16, 22);
        private static readonly Color MutedPillBorder = Color.FromArgb(88, 28, 42);
        private static readonly Color GreenActive = Color.FromArgb(34, 211, 138);
        private static readonly Color AccentIndigo = Color.FromArgb(77, 143, 255);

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
        private SyncCapsule _pendingIncomingSync;
        private int _pendingIncomingSyncCount;
        private List<OtherAudioAppRow> _otherApps = new List<OtherAudioAppRow>();
        private bool _isRefreshingQuota;
        private DateTime _lastQuotaRefreshLocal = DateTime.MinValue;
        private bool _hotkeyConflict;
        private bool _win11RoundedBorder;
        private bool? _hasClaudeCliCached;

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
        private Font _fontBigPct;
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
                int borderColorRef = 0x00292323; // BGR for #232329 (Obsidian Hairline outer bevel)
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
            // Full-weight Windows 11 Segoe UI Variable Text + TextContrast=0 eliminates thin/grainy dark-mode text!
            _fontTitle = ObsidianChrome.CreateUiFont(10.8f, true);
            _fontAppName = ObsidianChrome.CreateUiFont(10.4f, true);
            _fontBigPct = ObsidianChrome.CreateUiFont(13.2f, true);
            _fontBody = ObsidianChrome.CreateUiFont(9.3f, false);
            _fontSmall = ObsidianChrome.CreateUiFont(9.0f, false);
            _fontSmallBold = ObsidianChrome.CreateUiFont(9.0f, true);
            _fontMicro = ObsidianChrome.CreateUiFont(8.7f, false);
            _fontBadge = new Font("Segoe UI", 12.0f, FontStyle.Bold);
            _fontBadgeSmall = new Font("Segoe UI", 9.5f, FontStyle.Bold);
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
            UpdateData(config, states, quotas, otherApps, isRefreshingQuota, lastQuotaRefreshLocal, hotkeyConflict,
                activities, burnMetrics, callFocus, recommendation, updateInfo, _pendingIncomingSync, _pendingIncomingSyncCount);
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
            UpdateCheckResult updateInfo,
            SyncCapsule pendingIncomingSync,
            int pendingIncomingSyncCount)
        {
            _config = config;
            _audioStates = states ?? new Dictionary<string, AppAudioState>(StringComparer.OrdinalIgnoreCase);
            _quotas = quotas ?? new Dictionary<string, ProviderQuota>(StringComparer.OrdinalIgnoreCase);
            _activities = activities ?? new Dictionary<string, AgentActivityInfo>(StringComparer.OrdinalIgnoreCase);
            _burnMetrics = burnMetrics ?? new Dictionary<string, BurnRateMetrics>(StringComparer.OrdinalIgnoreCase);
            _callFocus = callFocus ?? new CallFocusSnapshot();
            _recommendation = recommendation;
            _updateInfo = updateInfo;
            _pendingIncomingSync = pendingIncomingSync;
            _pendingIncomingSyncCount = pendingIncomingSyncCount;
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

            int width = Math.Min(Si(396), Math.Max(Si(296), wa.Width - margin * 2));
            int headerH = Si(52);
            int footerH = Si(36);

            int bannersH = 0;
            if (ShowPowerBanner()) bannersH += Si(34);
            if (ShowCallBanner()) bannersH += Si(34);
            if (ShowSyncBanner()) bannersH += Si(34);
            if (ShowRecBanner()) bannersH += Si(34);
            if (bannersH > 0) bannersH += Si(10);

            int cardsH = 0;
            if (_config != null && _config.Apps != null)
            {
                foreach (var app in _config.Apps)
                {
                    cardsH += ComputeCardHeight(app);
                }
            }

            int otherH = 0;
            if (_config == null || _config.ShowOtherAudioApps)
            {
                otherH += Si(36);
                if (_otherAppsExpanded)
                {
                    int rows = Math.Max(1, _otherApps.Count);
                    otherH += rows * Si(36) + Si(6);
                }
            }

            _contentHeight = bannersH + cardsH + otherH;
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

        private string _powerBannerText = "";

        /// <summary>Shown while "sleep / shut down when agents are done" is on. Empty hides it.</summary>
        public void SetPowerBanner(string text)
        {
            text = text ?? "";
            if (_powerBannerText == text) return;
            _powerBannerText = text;
            if (Visible) Invalidate();
        }

        private bool ShowPowerBanner()
        {
            return _powerBannerText.Length > 0;
        }

        private bool ShowCallBanner()
        {
            return _config != null && _config.CallAutoMuteEnabled && _callFocus != null && _callFocus.IsInCall &&
                   _callFocus.ActiveCallApps != null && _callFocus.ActiveCallApps.Count > 0;
        }

        private bool ShowSyncBanner()
        {
            return _pendingIncomingSync != null;
        }

        private bool ShowRecBanner()
        {
            return _recommendation != null && _recommendation.ShouldWarnSwitch && !string.IsNullOrEmpty(_recommendation.BannerText);
        }

        private bool HasBurnAlert(string appId)
        {
            ProviderQuota q;
            if (_quotas.TryGetValue(appId, out q) && q != null && q.Status == QuotaStatus.Cached)
            {
                return false;
            }
            BurnRateMetrics bm;
            return _burnMetrics.TryGetValue(appId, out bm) && bm != null &&
                   bm.WillHitLimitBeforeReset && !string.IsNullOrEmpty(bm.SummaryText);
        }

        private bool HasStaleNotice(string appId)
        {
            ProviderQuota q;
            return _quotas.TryGetValue(appId, out q) && q != null && q.Primary != null &&
                   q.Status == QuotaStatus.Cached && !string.IsNullOrWhiteSpace(q.Footnote);
        }

        private int ComputeCardHeight(TrackedAppProfile app)
        {
            if (app == null) return Si(84);
            bool hasQuota = !string.IsNullOrEmpty(app.QuotaProvider) && !string.Equals(app.QuotaProvider, "none", StringComparison.OrdinalIgnoreCase);
            if (!hasQuota) return Si(82);

            ProviderQuota q;
            _quotas.TryGetValue(app.Id, out q);
            if (q != null && q.Primary != null)
            {
                int extra = (HasBurnAlert(app.Id) || HasStaleNotice(app.Id)) ? Si(34) : 0;
                return Si(126) + extra;
            }
            return Si(128);
        }

        // ====================================================================
        // RENDERING
        // ====================================================================

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.TextContrast = 0;
            g.Clear(BgRoot);

            _hitZones.Clear();
            _scrollbarTrackRect = RectangleF.Empty;
            _scrollbarThumbRect = RectangleF.Empty;

            int headerH = Si(52);
            int footerH = Si(36);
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
                    Color.FromArgb(190, BgCard), Color.FromArgb(0, BgCard), LinearGradientMode.Vertical))
                {
                    g.FillRectangle(topFade, 0, scrollAreaTop, Width, S(12));
                }
            }
            if (_contentHeight - _scrollOffset > scrollAreaHeight + 2)
            {
                float fy = scrollAreaTop + scrollAreaHeight - S(12);
                using (var botFade = new LinearGradientBrush(
                    new RectangleF(0, fy, Width, S(12)),
                    Color.FromArgb(0, BgCard), Color.FromArgb(190, BgCard), LinearGradientMode.Vertical))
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
                _scrollbarThumbRect = new RectangleF(Width - S(6), barY + S(2), S(3.5f), barH - S(4));

                bool sbHover = _draggingScrollbar || _hoveredHitId == "scrollbar";
                using (var sbPath = IconRenderer.CreateRoundedRect(_scrollbarThumbRect, S(1.8f)))
                using (var sbBrush = new SolidBrush(Color.FromArgb(sbHover ? 165 : 85, 160, 160, 172)))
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
            // Whisper-thin top specular sheen + bottom 1px hairline divider
            using (var topSheen = new Pen(Color.FromArgb(16, 255, 255, 255), 1f))
            using (var div = new Pen(DividerColor, 1f))
            {
                g.DrawLine(topSheen, 0, 0, Width, 0);
                g.DrawLine(div, 0, headerH - 1, Width, headerH - 1);
            }

            int mutedCount = 0;
            int totalCount = 0;
            bool anyPlaying = false;
            bool[] barMuted = new bool[3];
            Color[] barColors = new Color[]
            {
                Color.FromArgb(230, 123, 82),
                Color.FromArgb(91, 150, 255),
                Color.FromArgb(24, 196, 143)
            };
            if (_config != null && _config.Apps != null)
            {
                totalCount = _config.Apps.Count;
                for (int i = 0; i < _config.Apps.Count; i++)
                {
                    var app = _config.Apps[i];
                    AppAudioState st;
                    bool hasSt = _audioStates.TryGetValue(app.Id, out st);
                    bool m = hasSt ? st.IsMuted : app.DesiredMuted;
                    if (m) mutedCount++;
                    if (hasSt && !m && st.PeakLevel > 0.015f) anyPlaying = true;
                    if (i < 3)
                    {
                        barMuted[i] = m;
                        barColors[i] = IconRenderer.ParseHexColor(app.AccentHex, barColors[i]);
                    }
                }
            }
            bool allMuted = totalCount > 0 && mutedCount >= totalCount;

            // Left Obsidian Equalizer brand mark (21x21)
            float lx = S(16);
            float ly = (headerH - S(21)) / 2f;
            IconRenderer.DrawObsidianEqualizerBadge(g, new RectangleF(lx, ly, S(21), S(21)), barMuted, barColors, allMuted, anyPlaying);

            // Clean title only — zero redundant "all muted" / "1/3 muted" badge
            float tx = lx + S(29);
            using (var bTitle = new SolidBrush(TextPrimary))
            using (var sfMid = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                float titleW = g.MeasureString("AIOverseer", _fontTitle).Width + S(2);
                g.DrawString("AIOverseer", _fontTitle, bTitle, new RectangleF(tx, 0, titleW, headerH), sfMid);
            }

            // Right action controls: [⇄ Sync] [Silence All] [↻] [📌] [⚙]
            float btnSize = S(26);
            float btnY = (headerH - btnSize) / 2f;
            float rx = Width - S(13);

            // Settings button
            rx -= btnSize;
            var settingsRect = new RectangleF(rx, btnY, btnSize, btnSize);
            DrawIconButton(g, "hdr_settings", settingsRect, L.T("Settings & manage apps", "Einstellungen & Apps verwalten"), false, delegate(Graphics gg, RectangleF r, Color fg)
            {
                DrawGearGlyph(gg, r, fg);
            });

            // Pin Flyout Open button
            rx -= btnSize + S(2);
            var pinRect = new RectangleF(rx, btnY, btnSize, btnSize);
            DrawIconButton(g, "hdr_pin", pinRect,
                _pinnedOpen ? L.T("Unpin flyout (closes on outside click)", "Flyout lösen (schließt bei Klick außerhalb)") : L.T("Keep flyout pinned open", "Flyout angeheftet lassen"),
                _pinnedOpen, delegate(Graphics gg, RectangleF r, Color fg)
            {
                DrawPinGlyph(gg, r, fg, _pinnedOpen);
            });

            // Refresh Quota button
            rx -= btnSize + S(2);
            var refreshRect = new RectangleF(rx, btnY, btnSize, btnSize);
            DrawIconButton(g, "hdr_refresh", refreshRect,
                _isRefreshingQuota ? L.T("Refreshing quota...", "Quota wird aktualisiert...") : L.T("Refresh quota now", "Quota jetzt aktualisieren"),
                false, delegate(Graphics gg, RectangleF r, Color fg)
            {
                DrawRefreshGlyph(gg, r, _isRefreshingQuota ? AccentIndigo : fg, _isRefreshingQuota ? _spinnerAngle : 0f);
            });

            // Calm Monochrome "Silence All" pill (shifts to refined rose only when all muted)
            string muteAllLabel = allMuted ? L.T("Unmute All", "Alle an") : L.T("Silence All", "Alle stumm");
            float pillW = Math.Max(S(74), g.MeasureString(muteAllLabel, _fontSmallBold).Width + S(16));
            rx -= pillW + S(5);
            var muteAllRect = new RectangleF(rx, btnY, pillW, btnSize);
            bool hoverMuteAll = (_hoveredHitId == "hdr_muteall");
            Color pillBg = allMuted
                ? (hoverMuteAll ? Color.FromArgb(52, 20, 29) : MutedPillBg)
                : (hoverMuteAll ? BgControlHover : BgControl);
            Color pillBorder = allMuted
                ? (hoverMuteAll ? Color.FromArgb(128, 244, 63, 94) : MutedPillBorder)
                : (hoverMuteAll ? Color.FromArgb(56, 56, 66) : BorderControl);
            Color pillText = allMuted ? RedMutedHover : (hoverMuteAll ? TextPrimary : Color.FromArgb(228, 228, 232));

            using (var path = IconRenderer.CreateRoundedRect(muteAllRect, S(7.5f)))
            using (var bg = new SolidBrush(pillBg))
            using (var pen = new Pen(pillBorder, 1f))
            using (var tb = new SolidBrush(pillText))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                g.FillPath(bg, path);
                g.DrawPath(pen, path);
                g.DrawString(muteAllLabel, _fontSmallBold, tb, muteAllRect, sf);
            }
            AddHit("hdr_muteall", "muteall", "", muteAllRect,
                allMuted ? L.T("Unmute all tracked apps", "Alle getrackten Apps entmuten") : L.T("Mute all tracked apps", "Alle getrackten Apps stummschalten"), false);

            // Prominent 1-Click "⇄ Sync" pill right in the header for AI-to-AI Handoff & Cross-PC Project Sync!
            string syncBtnLabel = L.T("Sync", "Sync");
            float syncPillW = Math.Max(S(58), g.MeasureString(syncBtnLabel, _fontSmallBold).Width + S(28));
            rx -= syncPillW + S(5);
            var syncBtnRect = new RectangleF(rx, btnY, syncPillW, btnSize);
            bool hoverSyncBtn = (_hoveredHitId == "hdr_handoff");
            bool hasPendingSync = _pendingIncomingSyncCount > 0;
            Color sbBg = hasPendingSync
                ? BlendOver(BgHeader, AccentIndigo, hoverSyncBtn ? 0.24f : 0.16f)
                : (hoverSyncBtn ? BgControlHover : BgControl);
            Color sbBorder = hasPendingSync
                ? BlendOver(BgHeader, AccentIndigo, 0.48f)
                : (hoverSyncBtn ? Color.FromArgb(56, 56, 66) : BorderControl);
            Color sbFg = hasPendingSync
                ? IconRenderer.Lighten(AccentIndigo, 0.34f)
                : (hoverSyncBtn ? TextPrimary : Color.FromArgb(220, 220, 226));

            using (var sp = IconRenderer.CreateRoundedRect(syncBtnRect, S(7.5f)))
            using (var sbg = new SolidBrush(sbBg))
            using (var spen = new Pen(sbBorder, 1f))
            using (var sfg = new SolidBrush(sbFg))
            using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                g.FillPath(sbg, sp);
                g.DrawPath(spen, sp);
                DrawHandoffGlyph(g, new RectangleF(syncBtnRect.X + S(4), syncBtnRect.Y, S(18), syncBtnRect.Height), sbFg);
                g.DrawString(syncBtnLabel, _fontSmallBold, sfg, new RectangleF(syncBtnRect.X + S(22), syncBtnRect.Y, syncBtnRect.Width - S(25), syncBtnRect.Height), sf);
            }
            AddHit("hdr_handoff", "hdr_handoff", "", syncBtnRect,
                L.T("AI Handoff & Cross-PC Project Sync (AI ↔ AI · PC ↔ Laptop)", "AI-Handoff & PC-zu-PC Project Sync (AI ↔ AI · PC ↔ Laptop)"), false);
        }

        private void DrawScrollBody(Graphics g, int startY)
        {
            float padX = S(16);
            float innerW = Width - padX * 2;
            float y = startY;

            // Optional sleek top banners (Call Auto-Mute / Cross-PC Sync / Recommendation)
            bool hasBanners = ShowPowerBanner() || ShowCallBanner() || ShowSyncBanner() || ShowRecBanner();
            if (hasBanners)
            {
                y += S(10);
            }

            if (ShowPowerBanner())
            {
                var wRect = new RectangleF(padX, y, innerW, S(28));
                bool wHov = (_hoveredHitId == "power_cancel");
                Color amber = Color.FromArgb(251, 191, 36);
                using (var wp = IconRenderer.CreateRoundedRect(wRect, S(7)))
                using (var wbg = new SolidBrush(BlendOver(BgCard, amber, 0.10f)))
                using (var wpen = new Pen(BlendOver(BgCard, amber, 0.30f), 1f))
                {
                    g.FillPath(wbg, wp);
                    g.DrawPath(wpen, wp);
                }

                float bw = g.MeasureString(L.Cancel, _fontMicro).Width + S(14);
                var bRect = new RectangleF(wRect.Right - bw - S(4), wRect.Y + S(3.5f), bw, wRect.Height - S(7));
                using (var bp = IconRenderer.CreateRoundedRect(bRect, S(5)))
                using (var bbg = new SolidBrush(wHov ? amber : BlendOver(BgCard, amber, 0.24f)))
                using (var bfg = new SolidBrush(wHov ? Color.FromArgb(9, 9, 11) : TextPrimary))
                using (var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                {
                    g.FillPath(bbg, bp);
                    g.DrawString(L.Cancel, _fontMicro, bfg, bRect, sfC);
                }

                using (var wfg = new SolidBrush(IconRenderer.Lighten(amber, 0.34f)))
                using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                {
                    g.DrawString(_powerBannerText, _fontSmallBold, wfg, new RectangleF(wRect.X + S(10), wRect.Y, Math.Max(S(24), bRect.X - wRect.X - S(14)), wRect.Height), sf);
                }
                AddHit("power_cancel", "power_cancel", "", bRect, L.T("Keep the PC on", "PC anlassen"), true);
                y += S(34);
            }

            if (ShowCallBanner())
            {
                var cRect = new RectangleF(padX, y, innerW, S(28));
                using (var cp = IconRenderer.CreateRoundedRect(cRect, S(7)))
                using (var cbg = new SolidBrush(MutedPillBg))
                using (var cpen = new Pen(MutedPillBorder, 1f))
                using (var cfg = new SolidBrush(RedMutedHover))
                using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                {
                    g.FillPath(cbg, cp);
                    g.DrawPath(cpen, cp);
                    string msg = L.T("Call Auto-Mute active (", "Call-Auto-Mute aktiv (") + string.Join(", ", _callFocus.ActiveCallApps) + ")";
                    g.DrawString(msg, _fontSmallBold, cfg, new RectangleF(cRect.X + S(10), cRect.Y, cRect.Width - S(20), cRect.Height), sf);
                }
                y += S(34);
            }

            if (ShowSyncBanner())
            {
                var sRect = new RectangleF(padX, y, innerW, S(28));
                bool sHov = (_hoveredHitId == "sync_inbox_banner");
                using (var sp = IconRenderer.CreateRoundedRect(sRect, S(7)))
                using (var sbg = new SolidBrush(sHov ? Color.FromArgb(24, 32, 48) : Color.FromArgb(18, 24, 36)))
                using (var spen = new Pen(Color.FromArgb(56, 91, 150, 255), 1f))
                {
                    g.FillPath(sbg, sp);
                    g.DrawPath(spen, sp);
                }

                string pillTxt = _pendingIncomingSyncCount > 1
                    ? L.F("Inbox ({0}) →", "Inbox ({0}) →", _pendingIncomingSyncCount)
                    : L.T("Resume →", "Öffnen →");
                float pw = g.MeasureString(pillTxt, _fontMicro).Width + S(14);
                var pRect = new RectangleF(sRect.Right - pw - S(4), sRect.Y + S(3.5f), pw, sRect.Height - S(7));
                using (var pp = IconRenderer.CreateRoundedRect(pRect, S(5)))
                using (var pbg = new SolidBrush(sHov ? AccentIndigo : Color.FromArgb(40, 91, 150, 255)))
                using (var pfg = new SolidBrush(sHov ? Color.White : Color.FromArgb(195, 220, 255)))
                using (var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                {
                    g.FillPath(pbg, pp);
                    g.DrawString(pillTxt, _fontMicro, pfg, pRect, sfC);
                }

                string msg = string.Format("↓ Sync: {0} · {1} ({2})",
                    _pendingIncomingSync.ProjectName ?? "Project",
                    _pendingIncomingSync.SourceMachine ?? "PC",
                    _pendingIncomingSync.SourceDisplayName ?? "AI");
                using (var fg = new SolidBrush(Color.FromArgb(196, 221, 255)))
                using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                {
                    g.DrawString(msg, _fontSmallBold, fg, new RectangleF(sRect.X + S(10), sRect.Y, Math.Max(S(24), pRect.X - sRect.X - S(14)), sRect.Height), sf);
                }
                AddHit("sync_inbox_banner", "sync_inbox", _pendingIncomingSync.CapsuleId ?? "", sRect,
                    L.T("Open Sync Inbox and resume project on this PC", "Sync-Inbox öffnen & Projekt auf diesem PC fortsetzen"), true);
                y += S(34);
            }

            if (ShowRecBanner())
            {
                var rRect = new RectangleF(padX, y, innerW, S(28));
                bool rHov = (_hoveredHitId == "rec_jump");
                bool hHov = (_hoveredHitId == "rec_handoff");
                Color recAccent = Color.FromArgb(24, 196, 143);
                if (_config != null && _config.Apps != null && !string.IsNullOrEmpty(_recommendation.BestAppId))
                {
                    var bestApp = _config.Apps.FirstOrDefault(delegate(TrackedAppProfile a) { return string.Equals(a.Id, _recommendation.BestAppId, StringComparison.OrdinalIgnoreCase); });
                    if (bestApp != null) recAccent = IconRenderer.ParseHexColor(bestApp.AccentHex, recAccent);
                }
                Color recBg = BlendOver(BgCard, recAccent, rHov ? 0.16f : 0.11f);
                Color recBorder = BlendOver(BgCard, recAccent, 0.30f);
                Color recFg = IconRenderer.Lighten(recAccent, 0.34f);

                using (var rp = IconRenderer.CreateRoundedRect(rRect, S(7)))
                using (var rbg = new SolidBrush(recBg))
                using (var rpen = new Pen(recBorder, 1f))
                {
                    g.FillPath(rbg, rp);
                    g.DrawPath(rpen, rp);
                }

                string hoText = L.T("⇄ Handoff", "⇄ Handoff");
                float hoW = g.MeasureString(hoText, _fontMicro).Width + S(14);
                var hoRect = new RectangleF(rRect.Right - hoW - S(4), rRect.Y + S(3.5f), hoW, rRect.Height - S(7));
                using (var hp = IconRenderer.CreateRoundedRect(hoRect, S(5)))
                using (var hbg = new SolidBrush(hHov ? recAccent : BlendOver(BgCard, recAccent, 0.24f)))
                using (var hfg = new SolidBrush(hHov ? Color.FromArgb(9, 9, 11) : TextPrimary))
                using (var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                {
                    g.FillPath(hbg, hp);
                    g.DrawString(hoText, _fontMicro, hfg, hoRect, sfC);
                }

                using (var rfg = new SolidBrush(recFg))
                using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                {
                    g.DrawString(_recommendation.BannerText, _fontSmallBold, rfg, new RectangleF(rRect.X + S(10), rRect.Y, Math.Max(S(24), hoRect.X - rRect.X - S(14)), rRect.Height), sf);
                }

                AddHit("rec_jump", "focus", _recommendation.BestAppId ?? "", new RectangleF(rRect.X, rRect.Y, hoRect.X - rRect.X, rRect.Height), L.F("Switch to {0}", "Zu {0} wechseln", _recommendation.BestAppName), true);
                AddHit("rec_handoff", "rec_handoff", _recommendation.BestAppId ?? "", hoRect, L.F("Hand off active session to {0}", "Aktive Session an {0} übergeben", _recommendation.BestAppName), true);
                y += S(34);
            }

            if (hasBanners)
            {
                using (var div = new Pen(DividerColor, 1f))
                {
                    g.DrawLine(div, 0, y - 1, Width, y - 1);
                }
            }

            // Unified Obsidian Hairline Agent Sheet (edge-to-edge #101013 separated by 1px #1D1D22 dividers — ZERO nested boxes!)
            if (_config != null && _config.Apps != null)
            {
                for (int i = 0; i < _config.Apps.Count; i++)
                {
                    var app = _config.Apps[i];
                    int h = ComputeCardHeight(app);
                    var rowRect = new RectangleF(0, y, Width, h);
                    DrawTrackedAppCard(g, app, rowRect, i > 0);
                    y += h;
                }
            }

            if (_config == null || _config.ShowOtherAudioApps)
            {
                DrawOtherAudioAppsSection(g, 0, y, Width);
            }
        }

        private static Color BlendOver(Color backdrop, Color overlay, float alpha)
        {
            float a = Math.Max(0f, Math.Min(1f, alpha));
            int r = (int)Math.Round(backdrop.R * (1f - a) + overlay.R * a);
            int g = (int)Math.Round(backdrop.G * (1f - a) + overlay.G * a);
            int b = (int)Math.Round(backdrop.B * (1f - a) + overlay.B * a);
            return Color.FromArgb(255, Math.Max(0, Math.Min(255, r)), Math.Max(0, Math.Min(255, g)), Math.Max(0, Math.Min(255, b)));
        }

        private void DrawTrackedAppCard(Graphics g, TrackedAppProfile app, RectangleF row, bool drawTopDivider)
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

            bool rowHovered = IsCardHovered(app.Id);

            // Flat continuous Obsidian Hairline row (NO outer card border, NO inner boxes!)
            using (var bg = new SolidBrush(rowHovered ? BgCardHover : BgCard))
            {
                g.FillRectangle(bg, row);
            }
            if (drawTopDivider)
            {
                using (var div = new Pen(DividerColor, 1f))
                {
                    g.DrawLine(div, 0, row.Y, Width, row.Y);
                }
            }

            // Register row-level hover hit FIRST so all buttons/sliders painted on top take priority
            AddHit("row:" + app.Id, "qinfo", app.Id, row, "", true);

            float innerX = S(16);
            float innerRight = Width - S(16);
            float topY = row.Y + S(13);

            // Row 1: Bare crisp real App Icon (no box!) + Name + Live Dot + Hover-only Source | Right: Ghost Handoff, Ghost Tray, Calm Mute Pill
            float iconSz = S(20);
            var glyphRect = new RectangleF(innerX, topY + S(3), iconSz, iconSz);
            if (!BrandIcons.DrawBrandGlyph(g, app, glyphRect, accent, false))
            {
                BrandIcons.DrawAppAvatar(g, app, glyphRect, accent, isMuted, S(5));
            }

            // Right side: Crisp Icon-Only Tactile Sound/Mute Button (zero redundant "Live" text!)
            float muteBtnW = S(28);
            float muteBtnH = S(25);
            var muteRect = new RectangleF(innerRight - muteBtnW, topY + S(0.5f), muteBtnW, muteBtnH);
            string muteHitId = "mute:" + app.Id;
            bool muteHover = (_hoveredHitId == muteHitId);

            Color mpBg = isMuted
                ? (muteHover ? Color.FromArgb(52, 20, 29) : MutedPillBg)
                : (muteHover ? BgControlHover : BgControl);
            Color mpBorder = isMuted
                ? (muteHover ? Color.FromArgb(130, 244, 63, 94) : MutedPillBorder)
                : (muteHover ? Color.FromArgb(56, 56, 66) : BorderControl);
            Color mpFg = isMuted ? RedMutedHover : (muteHover ? TextPrimary : Color.FromArgb(222, 222, 228));

            using (var mp = IconRenderer.CreateRoundedRect(muteRect, S(7)))
            using (var br = new SolidBrush(mpBg))
            using (var pen = new Pen(mpBorder, 1f))
            {
                g.FillPath(br, mp);
                g.DrawPath(pen, mp);
                float spkSz = S(13.0f);
                DrawMiniSpeakerGlyph(g, muteRect.X + (muteRect.Width - spkSz) / 2f, muteRect.Y + (muteRect.Height - spkSz) / 2f, spkSz, isMuted, mpFg);
            }
            AddHit(muteHitId, "mute", app.Id, muteRect, isMuted ? L.F("Unmute {0}", "{0} entmuten", app.DisplayName) : L.F("Mute {0}", "{0} stummschalten", app.DisplayName), true);

            // Borderless Ghost Separate Tray Icon Toggle left of Mute Pill
            float ghostSz = S(25);
            var trayPinRect = new RectangleF(muteRect.X - ghostSz - S(4), topY + S(0.5f), ghostSz, ghostSz);
            string pinHitId = "traypin:" + app.Id;
            bool pinHover = (_hoveredHitId == pinHitId);
            if (app.ShowOwnTrayIcon || pinHover)
            {
                Color pBg = app.ShowOwnTrayIcon
                    ? BlendOver(BgCard, accent, pinHover ? 0.24f : 0.16f)
                    : BgControlHover;
                using (var pPath = IconRenderer.CreateRoundedRect(trayPinRect, S(6.5f)))
                using (var pbg = new SolidBrush(pBg))
                {
                    g.FillPath(pbg, pPath);
                }
            }
            Color pFg = app.ShowOwnTrayIcon ? IconRenderer.Lighten(accent, 0.28f) : (pinHover ? TextPrimary : TextSecondary);
            DrawTrayBadgeGlyph(g, trayPinRect, pFg, app.ShowOwnTrayIcon);
            AddHit(pinHitId, "traypin", app.Id, trayPinRect,
                app.ShowOwnTrayIcon
                    ? L.F("Hide separate system tray icon for {0}", "Eigenes Taskleisten-Icon für {0} ausblenden", app.DisplayName)
                    : L.F("Show separate 1-click tray icon for {0}", "Eigenes 1-Klick Sound-Icon für {0} in Taskleiste anzeigen", app.DisplayName), true);

            // Borderless Ghost 1-Click AI Handoff button (⇄) left of Tray Pin
            var handoffRect = new RectangleF(trayPinRect.X - ghostSz - S(2), topY + S(0.5f), ghostSz, ghostSz);
            string hoHitId = "handoff:" + app.Id;
            bool hoHover = (_hoveredHitId == hoHitId);
            if (hoHover)
            {
                using (var hPath = IconRenderer.CreateRoundedRect(handoffRect, S(6.5f)))
                using (var hbg = new SolidBrush(BgControlHover))
                {
                    g.FillPath(hbg, hPath);
                }
            }
            DrawHandoffGlyph(g, handoffRect, hoHover ? TextPrimary : TextSecondary);
            AddHit(hoHitId, "handoff", app.Id, handoffRect,
                L.F("Hand off {0} to another AI or start a Fresh Chat (Cold Reset)", "{0} an andere AI übergeben oder Neuen Chat (Cold Reset) starten", app.DisplayName), true);

            // App Name + Subtle Activity Dot + Progressive Hover Metadata (Source & Usage ↗)
            float nameX = glyphRect.Right + S(10);
            float rightLimit = handoffRect.X - S(6);
            float availNameW = Math.Max(S(24), rightLimit - nameX);

            using (var bName = new SolidBrush(TextPrimary))
            using (var sfMid = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            {
                float measuredNameW = Math.Min(availNameW, g.MeasureString(app.DisplayName, _fontAppName).Width + S(2));
                g.DrawString(app.DisplayName, _fontAppName, bName, new RectangleF(nameX, topY, measuredNameW, S(26)), sfMid);

                float cursorX = nameX + measuredNameW + S(5);
                if ((isWorking || isWaiting || isPlaying) && cursorX + S(8) < rightLimit)
                {
                    // Waiting uses the AI's own brand accent (never muddy yellow!)
                    Color dotCol = isWaiting ? accent : GreenActive;
                    using (var dotBr = new SolidBrush(dotCol))
                    {
                        g.FillEllipse(dotBr, cursorX, topY + S(10), S(6), S(6));
                    }
                    cursorX += S(11);
                }

                // Progressive disclosure: show quiet source tag (and Usage ↗ if no burn pill) ONLY on hover!
                bool showBurnPill = HasBurnAlert(app.Id);
                bool hasUrl = !string.IsNullOrWhiteSpace(app.DashboardUrl);
                if (rowHovered && cursorX + S(26) < rightLimit)
                {
                    if (!showBurnPill && hasUrl && cursorX + S(48) < rightLimit)
                    {
                        string uTxt = L.T("Usage ↗", "Usage ↗");
                        float uW = g.MeasureString(uTxt, _fontMicro).Width + S(6);
                        var uRect = new RectangleF(rightLimit - uW, topY + S(4), uW, S(18));
                        string linkId = "url:" + app.Id;
                        bool uHov = (_hoveredHitId == linkId);
                        using (var uBr = new SolidBrush(uHov ? IconRenderer.Lighten(accent, 0.25f) : TextSecondary))
                        using (var sfR = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                        {
                            g.DrawString(uTxt, _fontMicro, uBr, uRect, sfR);
                        }
                        AddHit(linkId, "url", app.Id, uRect, L.T("Open usage dashboard", "Usage-Dashboard öffnen"), true);
                        rightLimit = uRect.X - S(6);
                    }

                    string srcTag = (quota != null && !string.IsNullOrEmpty(quota.SourceTag)) ? quota.SourceTag : "";
                    if (!string.IsNullOrEmpty(srcTag) && cursorX + S(20) < rightLimit)
                    {
                        bool warnTag = quota.Status == QuotaStatus.RateLimited || quota.Status == QuotaStatus.Error;
                        using (var srcBr = new SolidBrush(warnTag ? RedMutedHover : TextMuted))
                        {
                            g.DrawString(srcTag, _fontMicro, srcBr, new RectangleF(cursorX, topY, rightLimit - cursorX, S(26)), sfMid);
                        }
                    }
                }
            }

            // Clicking avatar or title jumps straight to the app window
            AddHit("focus:" + app.Id, "focus", app.Id, new RectangleF(innerX, topY, Math.Max(S(20), rightLimit - innerX), S(26)),
                L.F("Focus {0} window", "Direkt ins {0}-Fenster springen", app.DisplayName), true);

            // Row 2: Borderless Obsidian Hairline Quota Block (ZERO nested inner tiles!)
            bool showQuota = !string.IsNullOrEmpty(app.QuotaProvider) && !string.Equals(app.QuotaProvider, "none", StringComparison.OrdinalIgnoreCase);
            float sliderY;
            if (showQuota)
            {
                float qTop = topY + S(36);
                float qBottom = DrawBentoQuotaSection(g, app, quota, burn, accent, isMuted, new RectangleF(innerX, qTop, innerRight - innerX, row.Bottom - qTop - S(28)));
                sliderY = qBottom + S(13);
            }
            else
            {
                sliderY = topY + S(38);
            }

            // Row 3: Calm Monochrome Titanium Volume Rail (NEVER competes with AI-colored quota meters!)
            float pctLabelW = S(36);
            float spkSize = S(12.5f);
            var spkHitRect = new RectangleF(innerX - S(2), sliderY - S(4), spkSize + S(6), S(18));
            DrawMiniSpeakerGlyph(g, innerX, sliderY - S(1), spkSize, isMuted, isMuted ? RedMutedHover : TextSecondary);
            AddHit("mute_spk:" + app.Id, "mute", app.Id, spkHitRect, isMuted ? L.F("Unmute {0}", "{0} entmuten", app.DisplayName) : L.F("Mute {0}", "{0} stummschalten", app.DisplayName), true);

            float sliderX = innerX + spkSize + S(10);
            float sliderW = Math.Max(S(40), (innerRight - pctLabelW - S(8)) - sliderX);
            var sliderHitRect = new RectangleF(sliderX, sliderY - S(6), sliderW, S(18));

            bool isDraggingThis = (_draggingVolumeAppId == app.Id);
            float displayVol = isDraggingThis ? _draggingVolumeValue : st.Volume;
            bool sliderDimmed = !st.HasAudioSession;

            float trackH = S(3.0f);
            float trackY = sliderY + S(3.5f);
            using (var trackPath = IconRenderer.CreateRoundedRect(new RectangleF(sliderX, trackY, sliderW, trackH), trackH / 2f))
            using (var trackBrush = new SolidBrush(TrackBg))
            {
                g.FillPath(trackBrush, trackPath);
            }

            float fillW = Math.Max(0, sliderW * displayVol);
            if (fillW > S(1.5f))
            {
                Color fillCol = isMuted
                    ? Color.FromArgb(82, 82, 91)
                    : (sliderDimmed ? Color.FromArgb(132, 132, 142) : SliderFill);
                using (var fillPath = IconRenderer.CreateRoundedRect(new RectangleF(sliderX, trackY, fillW, trackH), trackH / 2f))
                using (var fillBrush = new SolidBrush(fillCol))
                {
                    g.FillPath(fillBrush, fillPath);
                }
            }

            if (!isMuted && st.PeakLevel > 0.01f)
            {
                float peakW = Math.Min(fillW, sliderW * st.PeakLevel * displayVol);
                if (peakW > S(2))
                {
                    using (var peakPath = IconRenderer.CreateRoundedRect(new RectangleF(sliderX, trackY, peakW, trackH), trackH / 2f))
                    using (var peakBrush = new SolidBrush(Color.FromArgb(190, 255, 255, 255)))
                    {
                        g.FillPath(peakBrush, peakPath);
                    }
                }
            }

            string sliderHitId = "vol:" + app.Id;
            bool sliderHover = (_hoveredHitId == sliderHitId || isDraggingThis);
            float thumbSize = sliderHover ? S(12.5f) : S(10.5f);
            float thumbX = sliderX + fillW - thumbSize / 2f;
            float thumbY = trackY + trackH / 2f - thumbSize / 2f;
            using (var tBrush = new SolidBrush((isMuted || sliderDimmed) ? TextSecondary : TextPrimary))
            using (var tPen = new Pen(Color.FromArgb(200, 9, 9, 11), S(1.2f)))
            {
                g.FillEllipse(tBrush, thumbX, thumbY, thumbSize, thumbSize);
                g.DrawEllipse(tPen, thumbX, thumbY, thumbSize, thumbSize);
            }
            AddHit(sliderHitId, st.HasAudioSession ? "vol" : "qinfo", app.Id, sliderHitRect, "", true);

            using (var volBrush = new SolidBrush((isMuted || sliderDimmed) ? TextMuted : TextSecondary))
            using (var sf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                g.DrawString(string.Format("{0:0}%", displayVol * 100f), _fontMicro, volBrush,
                    new RectangleF(innerRight - pctLabelW, sliderY - S(4), pctLabelW, S(18)), sf);
            }
        }

        private float DrawBentoQuotaSection(Graphics g, TrackedAppProfile app, ProviderQuota quota, BurnRateMetrics burn, Color brandColor, bool isMuted, RectangleF area)
        {
            if (quota == null || quota.Status == QuotaStatus.Loading)
            {
                using (var tb = new SolidBrush(TextMuted))
                using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString(L.T("Loading quota...", "Lade Quota..."), _fontSmall, tb, new RectangleF(area.X, area.Y, area.Width, S(34)), sf);
                }
                return area.Y + S(34);
            }

            if (quota.Primary != null)
            {
                float blockH = S(32);
                bool isStale = quota.Status == QuotaStatus.Cached;
                int primaryAlpha = isStale ? 148 : (isMuted ? 130 : 255);
                int secondaryAlpha = isStale ? 148 : (isMuted ? 130 : 242);
                if (quota.Secondary != null)
                {
                    float gap = S(26);
                    float halfW = (area.Width - gap) / 2f;
                    DrawHairlineQuotaColumn(g, new RectangleF(area.X, area.Y, halfW, blockH), quota.Primary, brandColor, primaryAlpha);
                    // Single crisp vertical hairline between 5H and 7D columns
                    float midX = area.X + halfW + gap / 2f;
                    using (var vDiv = new Pen(DividerColor, 1f))
                    {
                        g.DrawLine(vDiv, midX, area.Y + S(2), midX, area.Y + blockH - S(1));
                    }
                    DrawHairlineQuotaColumn(g, new RectangleF(area.X + halfW + gap, area.Y, halfW, blockH), quota.Secondary, brandColor, secondaryAlpha);
                }
                else
                {
                    DrawHairlineQuotaColumn(g, new RectangleF(area.X, area.Y, area.Width, blockH), quota.Primary, brandColor, primaryAlpha);
                }

                // Tooltip over entire quota zone shows full details including source & reset timestamps
                AddHit("qinfo:" + app.Id, "qinfo", app.Id, new RectangleF(area.X, area.Y, area.Width, blockH), BuildQuotaTooltip(app.DisplayName, quota), true);

                float curY = area.Y + blockH;

                // Optional Burn-Rate Alert Pill — tinted strictly in THIS AI's OWN BRAND COLOR (ZERO muddy yellow!)
                if (!isStale && burn != null && burn.WillHitLimitBeforeReset && !string.IsNullOrEmpty(burn.SummaryText))
                {
                    float pillTop = curY + S(10);
                    float pillH = S(24);
                    var pillRect = new RectangleF(area.X, pillTop, area.Width, pillH);

                    bool criticalEmpty = quota.Primary != null && quota.Primary.RemainingPercent <= 10.0;
                    Color pillAccent = criticalEmpty ? RedMuted : brandColor;
                    Color pillBg = BlendOver(BgCard, pillAccent, 0.13f);
                    Color pillBorder = BlendOver(BgCard, pillAccent, 0.34f);
                    Color pillFg = criticalEmpty ? RedMutedHover : IconRenderer.VividTint(pillAccent, 0.22f);

                    using (var pp = IconRenderer.CreateRoundedRect(pillRect, S(6.5f)))
                    using (var pbg = new SolidBrush(pillBg))
                    using (var ppen = new Pen(pillBorder, 1f))
                    {
                        g.FillPath(pbg, pp);
                        g.DrawPath(ppen, pp);
                    }

                    float textRight = pillRect.Right - S(8);
                    if (!string.IsNullOrWhiteSpace(app.DashboardUrl))
                    {
                        string linkTxt = L.T("Usage ↗", "Usage ↗");
                        float lw = g.MeasureString(linkTxt, _fontMicro).Width + S(8);
                        var linkRect = new RectangleF(pillRect.Right - lw - S(6), pillRect.Y, lw, pillRect.Height);
                        string linkId = "url:" + app.Id;
                        bool lHover = (_hoveredHitId == linkId);
                        using (var lfg = new SolidBrush(lHover ? TextPrimary : pillFg))
                        using (var sf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                        {
                            g.DrawString(linkTxt, _fontMicro, lfg, linkRect, sf);
                        }
                        AddHit(linkId, "url", app.Id, linkRect, L.T("Open usage dashboard", "Usage-Dashboard öffnen"), true);
                        textRight = linkRect.X - S(6);
                    }

                    // Crisp vector triangle icon + cleaned burn-rate message in the AI's own brand color
                    float triX = pillRect.X + S(10);
                    float triCy = pillRect.Y + pillRect.Height / 2f;
                    PointF[] tri = new PointF[]
                    {
                        new PointF(triX + S(3.5f), triCy - S(3.2f)),
                        new PointF(triX + S(7.0f), triCy + S(3.0f)),
                        new PointF(triX, triCy + S(3.0f))
                    };
                    using (var tBr = new SolidBrush(pillFg))
                    {
                        g.FillPolygon(tBr, tri);
                    }

                    string cleanMsg = burn.SummaryText.Trim();
                    if (cleanMsg.StartsWith("⚠") || cleanMsg.StartsWith("▲"))
                    {
                        cleanMsg = cleanMsg.Substring(1).Trim();
                    }

                    using (var mb = new SolidBrush(pillFg))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                    {
                        g.DrawString(cleanMsg, _fontMicro, mb, new RectangleF(triX + S(12), pillRect.Y, Math.Max(S(24), textRight - (triX + S(12))), pillRect.Height), sf);
                    }
                    curY = pillRect.Bottom;
                }
                else if (isStale && !string.IsNullOrWhiteSpace(quota.Footnote))
                {
                    // Calm neutral Obsidian notice when a provider paused background polling (e.g. Claude Desktop after 24h)
                    float pillTop = curY + S(10);
                    float pillH = S(24);
                    var pillRect = new RectangleF(area.X, pillTop, area.Width, pillH);

                    using (var pp = IconRenderer.CreateRoundedRect(pillRect, S(6.5f)))
                    using (var pbg = new SolidBrush(Color.FromArgb(20, 20, 24)))
                    using (var ppen = new Pen(BorderControl, 1f))
                    {
                        g.FillPath(pbg, pp);
                        g.DrawPath(ppen, pp);
                    }

                    float textRight = pillRect.Right - S(8);
                    if (quota.NeedsSignIn && string.Equals(app.QuotaProvider, "claude", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!_hasClaudeCliCached.HasValue)
                        {
                            _hasClaudeCliCached = !string.IsNullOrEmpty(QuotaService.FindClaudeCliPath());
                        }
                        if (_hasClaudeCliCached.Value)
                        {
                            string signTxt = L.T("Sign in", "Anmelden");
                            float sw = g.MeasureString(signTxt, _fontMicro).Width + S(12);
                            var signRect = new RectangleF(pillRect.Right - sw - S(3), pillRect.Y + S(2.5f), sw, pillRect.Height - S(5));
                            string signId = "claudereauth:" + app.Id;
                            bool sHov = (_hoveredHitId == signId);
                            using (var sp = IconRenderer.CreateRoundedRect(signRect, S(4.5f)))
                            using (var sbg = new SolidBrush(sHov ? brandColor : BlendOver(BgCard, brandColor, 0.16f)))
                            using (var sfg = new SolidBrush(sHov ? Color.White : IconRenderer.VividTint(brandColor, 0.25f)))
                            using (var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                            {
                                g.FillPath(sbg, sp);
                                g.DrawString(signTxt, _fontMicro, sfg, signRect, sfC);
                            }
                            AddHit(signId, "claudereauth", app.Id, signRect,
                                L.T("Sign in once via Claude CLI (claude auth login) for automatic live 5h/7d %", "Einmalig via Claude CLI anmelden für automatische Live-5h/7d-%"), true);
                            textRight = signRect.X - S(6);
                        }
                    }

                    using (var mb = new SolidBrush(TextSecondary))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                    {
                        g.DrawString(quota.Footnote, _fontMicro, mb, new RectangleF(pillRect.X + S(9), pillRect.Y, Math.Max(S(24), textRight - (pillRect.X + S(9))), pillRect.Height), sf);
                    }
                    curY = pillRect.Bottom;
                }
                return curY;
            }
            else
            {
                // Clean flat fallback state (offline / waiting for first sample) — ZERO nested tile border!
                float blockH = S(36);
                float rightLimit = area.Right;

                if (!string.IsNullOrWhiteSpace(app.DashboardUrl))
                {
                    string uTxt = L.T("Usage ↗", "Usage ↗");
                    float uW = g.MeasureString(uTxt, _fontMicro).Width + S(8);
                    var linkRect = new RectangleF(area.Right - uW, area.Y + S(2), uW, S(20));
                    string linkId = "url:" + app.Id;
                    bool lHover = (_hoveredHitId == linkId);
                    using (var lfg = new SolidBrush(lHover ? TextPrimary : TextSecondary))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
                    {
                        g.DrawString(uTxt, _fontMicro, lfg, linkRect, sf);
                    }
                    AddHit(linkId, "url", app.Id, linkRect, L.T("Open usage dashboard", "Usage-Dashboard öffnen"), true);
                    rightLimit = linkRect.X - S(6);
                }

                if (quota.NeedsSignIn && string.Equals(app.QuotaProvider, "claude", StringComparison.OrdinalIgnoreCase))
                {
                    if (!_hasClaudeCliCached.HasValue)
                    {
                        _hasClaudeCliCached = !string.IsNullOrEmpty(QuotaService.FindClaudeCliPath());
                    }
                    if (_hasClaudeCliCached.Value)
                    {
                        string signTxt = L.T("Sign in", "Anmelden");
                        float sw = g.MeasureString(signTxt, _fontMicro).Width + S(14);
                        var signRect = new RectangleF(rightLimit - sw, area.Y + S(1), sw, S(22));
                        string signId = "claudereauth:" + app.Id;
                        bool sHov = (_hoveredHitId == signId);
                        Color sBg = sHov ? brandColor : BlendOver(BgCard, brandColor, 0.14f);
                        Color sFg = sHov ? Color.White : IconRenderer.Lighten(brandColor, 0.30f);
                        using (var sp = IconRenderer.CreateRoundedRect(signRect, S(6)))
                        using (var br = new SolidBrush(sBg))
                        using (var pen = new Pen(BlendOver(BgCard, brandColor, 0.35f), 1f))
                        using (var fg = new SolidBrush(sFg))
                        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                        {
                            g.FillPath(br, sp);
                            g.DrawPath(pen, sp);
                            g.DrawString(signTxt, _fontMicro, fg, signRect, sf);
                        }
                        AddHit(signId, "claudereauth", app.Id, signRect,
                            L.T("Sign in via Claude CLI (claude auth login) for exact live 5h/7d %", "Per Claude CLI anmelden (claude auth login) für exakte Live-5h/7d-%"), true);
                        rightLimit = signRect.X - S(6);
                    }
                }

                using (var hb = new SolidBrush(TextSecondary))
                using (var fb = new SolidBrush(TextMuted))
                using (var sf = new StringFormat { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                {
                    string headline = quota.Headline ?? L.T("No data", "Keine Daten");
                    g.DrawString(headline, _fontSmallBold, hb, new RectangleF(area.X, area.Y + S(1), Math.Max(S(24), rightLimit - area.X), S(17)), sf);
                    if (!string.IsNullOrEmpty(quota.Footnote))
                    {
                        float footW = quota.NeedsSignIn ? Math.Max(S(24), rightLimit - area.X) : area.Width;
                        g.DrawString(quota.Footnote, _fontMicro, fb, new RectangleF(area.X, area.Y + S(19), footW, S(16)), sf);
                    }
                }
                return area.Y + blockH;
            }
        }

        private void DrawHairlineQuotaColumn(Graphics g, RectangleF col, QuotaWindow win, Color brandColor, int alpha)
        {
            bool resetPassed = win.ResetsAtUtc.HasValue && win.ResetsAtUtc.Value <= DateTime.UtcNow;
            double roundedUsed = resetPassed ? 0.0 : Math.Round(win.UsedPercent);
            double roundedRem = Math.Max(0.0, Math.Min(100.0, 100.0 - roundedUsed));
            Color effectiveAccent = (roundedRem <= 10.0)
                ? Color.FromArgb(alpha, RedMuted.R, RedMuted.G, RedMuted.B)
                : Color.FromArgb(alpha, brandColor.R, brandColor.G, brandColor.B);

            // Compact, ultra-clean window tag ("5H", "7D") — strips redundant "GEMINI" / "QUOTA" clutter
            string rawLabel = (win.Label ?? "5H").Trim().ToUpperInvariant();
            string winLabel;
            if (rawLabel.IndexOf("5H", StringComparison.OrdinalIgnoreCase) >= 0) winLabel = "5H";
            else if (rawLabel.IndexOf("7D", StringComparison.OrdinalIgnoreCase) >= 0 || rawLabel.IndexOf("WEEK", StringComparison.OrdinalIgnoreCase) >= 0) winLabel = "7D";
            else winLabel = rawLabel.Length > 8 ? rawLabel.Substring(0, 8) : rawLabel;

            string resetText = win.FormatResetCountdown();
            if (resetText.StartsWith("Reset ", StringComparison.OrdinalIgnoreCase))
            {
                resetText = resetText.Substring(6);
            }

            string pctTxt = string.Format("{0:0}%", roundedRem);
            float pctW = g.MeasureString(pctTxt, _fontBigPct).Width + S(2);
            float leftAvail = Math.Max(S(24), col.Width - pctW - S(4));

            // Top line: Left [5H  53m] · Right [100%] — crisp tabular alignment, ZERO redundant "free"!
            using (var lblBr = new SolidBrush(TextSecondary))
            using (var rstBr = new SolidBrush(TextMuted))
            using (var pctBr = new SolidBrush(roundedRem <= 10.0 ? RedMutedHover : TextPrimary))
            using (var sfL = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            using (var sfR = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                float lblW = Math.Min(leftAvail, g.MeasureString(winLabel, _fontSmallBold).Width + S(2));
                g.DrawString(winLabel, _fontSmallBold, lblBr, new RectangleF(col.X, col.Y + S(4), lblW, S(18)), sfL);
                if (!string.IsNullOrEmpty(resetText) && leftAvail - lblW > S(18))
                {
                    string displayReset = (col.Width > S(220)) ? (L.T("Resets ", "Reset ") + resetText) : ("↻ " + resetText);
                    g.DrawString(displayReset, _fontMicro, rstBr, new RectangleF(col.X + lblW + S(4), col.Y + S(4.5f), leftAvail - lblW - S(4), S(17)), sfL);
                }
                g.DrawString(pctTxt, _fontBigPct, pctBr, new RectangleF(col.Right - pctW, col.Y, pctW, S(22)), sfR);
            }

            // Razor-clean 3.2px rounded AI-colored progress track directly beneath
            float barH = S(3.2f);
            float barY = col.Bottom - barH;
            using (var bgPath = IconRenderer.CreateRoundedRect(new RectangleF(col.X, barY, col.Width, barH), barH / 2f))
            using (var bgBr = new SolidBrush(TrackBg))
            {
                g.FillPath(bgBr, bgPath);
            }
            float fillW = roundedRem > 0.5 ? Math.Max(S(4), col.Width * (float)(roundedRem / 100.0)) : 0f;
            if (fillW > 0f)
            {
                using (var fPath = IconRenderer.CreateRoundedRect(new RectangleF(col.X, barY, Math.Min(col.Width, fillW), barH), barH / 2f))
                using (var fBr = new SolidBrush(effectiveAccent))
                {
                    g.FillPath(fBr, fPath);
                }
            }
        }

        private void DrawOtherAudioAppsSection(Graphics g, float x, float y, float width)
        {
            var hdrRect = new RectangleF(x, y, width, S(36));
            bool hoverHdr = (_hoveredHitId == "other_toggle");
            using (var bg = new SolidBrush(hoverHdr ? BgCardHover : BgRoot))
            using (var div = new Pen(DividerColor, 1f))
            {
                g.FillRectangle(bg, hdrRect);
                g.DrawLine(div, x, y, x + width, y);
            }

            string arrow = _otherAppsExpanded ? "▾" : "▸";
            string text = arrow + "  " + L.T("Other Audio Apps", "Weitere Audio-Apps");
            using (var tb = new SolidBrush(hoverHdr ? TextPrimary : TextSecondary))
            using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
            {
                g.DrawString(text, _fontSmallBold, tb, new RectangleF(x + S(16), y, width - S(64), S(36)), sf);
            }

            // Quiet neutral count badge on right
            string cntTxt = _otherApps.Count.ToString();
            float cntW = Math.Max(S(20), g.MeasureString(cntTxt, _fontMicro).Width + S(10));
            var cntRect = new RectangleF(x + width - S(16) - cntW, y + S(9), cntW, S(18));
            using (var cp = IconRenderer.CreateRoundedRect(cntRect, S(5)))
            using (var cbg = new SolidBrush(TrackBg))
            using (var cfg = new SolidBrush(TextSecondary))
            using (var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.FillPath(cbg, cp);
                g.DrawString(cntTxt, _fontMicro, cfg, cntRect, sfC);
            }
            AddHit("other_toggle", "other_toggle", "", hdrRect, L.T("Expand/collapse other active audio apps", "Weitere laufende Audio-Apps ein-/ausklappen & pinnen"), true);

            if (!_otherAppsExpanded) return;

            float rowY = y + S(36);
            if (_otherApps.Count == 0)
            {
                using (var bg = new SolidBrush(BgCard))
                using (var b = new SolidBrush(TextMuted))
                {
                    g.FillRectangle(bg, x, rowY, width, S(36));
                    g.DrawString(L.T("No other active audio sessions right now.", "Aktuell keine weiteren Audio-Sessions aktiv."), _fontSmall, b, x + S(16), rowY + S(9));
                }
                return;
            }

            foreach (var row in _otherApps)
            {
                var rRect = new RectangleF(x, rowY, width, S(36));
                using (var bg = new SolidBrush(BgCard))
                using (var pen = new Pen(DividerColor, 1f))
                {
                    g.FillRectangle(bg, rRect);
                    g.DrawLine(pen, x + S(16), rowY, x + width - S(16), rowY);
                }

                Color dot = row.IsMuted ? RedMuted : (row.PeakLevel > 0.015f ? GreenActive : TextMuted);
                using (var db = new SolidBrush(dot))
                {
                    g.FillEllipse(db, rRect.X + S(16), rRect.Y + S(14.5f), S(6.5f), S(6.5f));
                }

                using (var nb = new SolidBrush(TextPrimary))
                using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                {
                    g.DrawString(row.DisplayName, _fontBody, nb, new RectangleF(rRect.X + S(30), rRect.Y, Math.Max(S(24), rRect.Width - S(156)), rRect.Height), sf);
                }

                // + Pin / Assign button
                var pinRect = new RectangleF(rRect.Right - S(120), rRect.Y + S(6), S(50), S(24));
                string pinId = "addother:" + row.ProcessName;
                bool pHov = (_hoveredHitId == pinId);
                using (var pp = IconRenderer.CreateRoundedRect(pinRect, S(6)))
                using (var pbg = new SolidBrush(pHov ? BgControlHover : BgControl))
                using (var ppen = new Pen(BorderControl, 1f))
                using (var pfg = new SolidBrush(pHov ? TextPrimary : TextSecondary))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.FillPath(pbg, pp);
                    g.DrawPath(ppen, pp);
                    g.DrawString("+ Pin", _fontMicro, pfg, pinRect, sf);
                }
                AddHit(pinId, "addother", row.ProcessName, pinRect, L.F("Pin {0} as card or assign to an AI app", "{0} als Karte pinnen oder einer AI-App zuordnen", row.DisplayName), true);

                // Quick Mute Button
                var mRect = new RectangleF(rRect.Right - S(64), rRect.Y + S(6), S(48), S(24));
                string mId = "muteother:" + row.ProcessName;
                bool mHov = (_hoveredHitId == mId);
                using (var mp = IconRenderer.CreateRoundedRect(mRect, S(6)))
                using (var mbg = new SolidBrush(row.IsMuted ? (mHov ? Color.FromArgb(52, 20, 29) : MutedPillBg) : (mHov ? BgControlHover : BgControl)))
                using (var mpen = new Pen(row.IsMuted ? MutedPillBorder : BorderControl, 1f))
                using (var mfg = new SolidBrush(row.IsMuted ? RedMutedHover : (mHov ? TextPrimary : TextSecondary)))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.FillPath(mbg, mp);
                    g.DrawPath(mpen, mp);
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

            // Right links: Quit, Ko-fi (calm neutral, zero hot pink!), Sync timestamp / Update pill
            float exitW = Math.Max(S(34), g.MeasureString(L.Quit, _fontMicro).Width + S(6));
            var exitRect = new RectangleF(Width - S(16) - exitW, y + S(6), exitW, footerH - S(12));
            bool exitHover = (_hoveredHitId == "ftr_exit");
            using (var eb = new SolidBrush(exitHover ? RedMutedHover : TextSecondary))
            using (var sf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
            {
                g.DrawString(L.Quit, _fontMicro, eb, exitRect, sf);
            }
            AddHit("ftr_exit", "exit", "", exitRect, L.T("Quit AIOverseer completely", "AIOverseer komplett beenden"), false);

            float kofiW = Math.Max(S(38), g.MeasureString("Ko-fi", _fontMicro).Width + S(6));
            var kofiRect = new RectangleF(exitRect.X - S(12) - kofiW, y + S(6), kofiW, footerH - S(12));
            bool kofiHover = (_hoveredHitId == "ftr_kofi");
            using (var kb = new SolidBrush(kofiHover ? TextPrimary : TextSecondary))
            using (var sf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
            {
                g.DrawString("Ko-fi", _fontMicro, kb, kofiRect, sf);
            }
            AddHit("ftr_kofi", "kofi", "", kofiRect, L.T("Support AIOverseer on Ko-fi", "AIOverseer auf Ko-fi unterstützen"), false);

            bool hasUpdate = _updateInfo != null && _updateInfo.UpdateAvailable && !string.IsNullOrEmpty(_updateInfo.LatestVersion);
            float rightBound = kofiRect.X - S(12);

            if (hasUpdate)
            {
                string updLabel = "↑ v" + _updateInfo.LatestVersion;
                float updW = Math.Min(S(96), g.MeasureString(updLabel, _fontMicro).Width + S(14));
                var updRect = new RectangleF(rightBound - updW, y + (footerH - S(20)) / 2f, updW, S(20));
                bool updHover = (_hoveredHitId == "ftr_update");
                using (var up = IconRenderer.CreateRoundedRect(updRect, S(6)))
                using (var ubg = new SolidBrush(updHover ? AccentIndigo : BlendOver(BgRoot, AccentIndigo, 0.18f)))
                using (var upen = new Pen(BlendOver(BgRoot, AccentIndigo, 0.45f), 1f))
                using (var ufg = new SolidBrush(updHover ? Color.White : IconRenderer.Lighten(AccentIndigo, 0.32f)))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                {
                    g.FillPath(ubg, up);
                    g.DrawPath(upen, up);
                    g.DrawString(updLabel, _fontMicro, ufg, updRect, sf);
                }
                AddHit("ftr_update", "update", "", updRect, L.F("Download new version v{0}", "Neue Version v{0} herunterladen", _updateInfo.LatestVersion), false);
                rightBound = updRect.X - S(10);
            }
            else
            {
                string syncLabel = _lastQuotaRefreshLocal > DateTime.MinValue
                    ? _lastQuotaRefreshLocal.ToString("HH:mm")
                    : "";
                if (!string.IsNullOrEmpty(syncLabel))
                {
                    float syncW = g.MeasureString(syncLabel, _fontMicro).Width + S(4);
                    using (var sb = new SolidBrush(TextMuted))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
                    {
                        g.DrawString(syncLabel, _fontMicro, sb, new RectangleF(rightBound - syncW, y, syncW, footerH), sf);
                    }
                    rightBound -= syncW + S(10);
                }
            }

            // Quiet hotkey indicator on left (subtle rose dot if in-use, click opens Settings — ZERO loud amber text!)
            string hotkeyText;
            string hotkeyTip = "";
            if (_config != null && _config.GlobalHotkeyEnabled && !string.IsNullOrWhiteSpace(_config.GlobalHotkeySpec))
            {
                hotkeyText = _config.GlobalHotkeySpec;
                hotkeyTip = _hotkeyConflict
                    ? L.F("Hotkey {0} is already used by another app — click to change in Settings", "Hotkey {0} wird bereits von einer anderen App belegt — Klick für Settings", _config.GlobalHotkeySpec)
                    : L.F("Global mute shortcut: {0}", "Globaler Mute-Shortcut: {0}", _config.GlobalHotkeySpec);
            }
            else
            {
                hotkeyText = L.T("Hotkey off", "Hotkey aus");
                hotkeyTip = L.T("Click to configure global mute hotkey in Settings", "Klick um globalen Mute-Hotkey einzurichten");
            }

            float hkX = S(16);
            if (_hotkeyConflict)
            {
                using (var dotBr = new SolidBrush(RedMutedHover))
                {
                    g.FillEllipse(dotBr, hkX, y + (footerH - S(5.5f)) / 2f, S(5.5f), S(5.5f));
                }
                hkX += S(10);
            }
            float hkMaxW = Math.Max(S(50), rightBound - hkX);
            var hkRect = new RectangleF(S(14), y + S(4), Math.Min(hkMaxW + S(14), g.MeasureString(hotkeyText, _fontMicro).Width + S(22)), footerH - S(8));
            bool hkHover = (_hoveredHitId == "ftr_hotkey");
            using (var b = new SolidBrush(hkHover ? TextPrimary : TextMuted))
            using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            {
                g.DrawString(hotkeyText, _fontMicro, b, new RectangleF(hkX, y, hkMaxW, footerH), sf);
            }
            AddHit("ftr_hotkey", "hdr_settings", "", hkRect, hotkeyTip, false);
        }

        // ====================================================================
        // MINI VECTOR GLYPHS & PILLS
        // ====================================================================

        private bool IsCardHovered(string appId)
        {
            if (string.IsNullOrEmpty(_hoveredHitId) || string.IsNullOrEmpty(appId)) return false;
            string suffix = ":" + appId;
            if (!_hoveredHitId.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return false;
            return _hoveredHitId.StartsWith("row:", StringComparison.OrdinalIgnoreCase) ||
                   _hoveredHitId.StartsWith("mute:", StringComparison.OrdinalIgnoreCase) ||
                   _hoveredHitId.StartsWith("mute_spk:", StringComparison.OrdinalIgnoreCase) ||
                   _hoveredHitId.StartsWith("traypin:", StringComparison.OrdinalIgnoreCase) ||
                   _hoveredHitId.StartsWith("handoff:", StringComparison.OrdinalIgnoreCase) ||
                   _hoveredHitId.StartsWith("focus:", StringComparison.OrdinalIgnoreCase) ||
                   _hoveredHitId.StartsWith("vol:", StringComparison.OrdinalIgnoreCase) ||
                   _hoveredHitId.StartsWith("url:", StringComparison.OrdinalIgnoreCase) ||
                   _hoveredHitId.StartsWith("claudereauth:", StringComparison.OrdinalIgnoreCase) ||
                   _hoveredHitId.StartsWith("qinfo:", StringComparison.OrdinalIgnoreCase);
        }

        private void DrawIconButton(Graphics g, string id, RectangleF rect, string tooltip, bool active, Action<Graphics, RectangleF, Color> drawGlyph)
        {
            bool hover = (_hoveredHitId == id);
            if (active || hover)
            {
                Color bg = active ? Color.FromArgb(40, 40, 48) : BgControlHover;
                using (var p = IconRenderer.CreateRoundedRect(rect, S(7)))
                using (var br = new SolidBrush(bg))
                {
                    g.FillPath(br, p);
                }
            }
            Color fg = active ? TextPrimary : (hover ? TextPrimary : TextSecondary);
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
            float rad = S(5.2f);

            var state = g.Save();
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TranslateTransform(cx, cy);
            if (rotationDeg != 0f) g.RotateTransform(rotationDeg);

            using (var pen = new Pen(fg, Math.Max(1.3f, S(1.38f))))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                // Clean Lucide RotateCw: open circular arc sweeping 290 deg clockwise into -40 deg (top-right)
                g.DrawArc(pen, -rad, -rad, rad * 2f, rad * 2f, 30f, 290f);

                // Crisp minimalist chevron arrowhead aligned cleanly with the -40 deg arc tip
                float ang = (float)(-40.0 * Math.PI / 180.0);
                float tx = (float)(Math.Cos(ang) * rad);
                float ty = (float)(Math.Sin(ang) * rad);
                float arm = S(2.9f);
                g.DrawLines(pen, new PointF[]
                {
                    new PointF(tx - arm * 1.05f, ty - arm * 0.15f),
                    new PointF(tx + S(0.3f), ty + S(0.1f)),
                    new PointF(tx + arm * 0.12f, ty - arm * 1.05f)
                });
            }
            g.Restore(state);
        }

        // Crisp bidirectional handoff arrows (⇄) for porting active sessions between AI agents
        private void DrawHandoffGlyph(Graphics g, RectangleF r, Color fg)
        {
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;
            float halfW = S(5.2f);
            float dy = S(2.6f);
            float head = S(2.4f);

            using (var pen = new Pen(fg, S(1.35f)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                // Top arrow pointing right ->
                float yTop = cy - dy;
                g.DrawLine(pen, cx - halfW, yTop, cx + halfW, yTop);
                g.DrawLines(pen, new PointF[]
                {
                    new PointF(cx + halfW - head, yTop - head),
                    new PointF(cx + halfW, yTop),
                    new PointF(cx + halfW - head, yTop + head)
                });

                // Bottom arrow pointing left <-
                float yBot = cy + dy;
                g.DrawLine(pen, cx + halfW, yBot, cx - halfW, yBot);
                g.DrawLines(pen, new PointF[]
                {
                    new PointF(cx - halfW + head, yBot - head),
                    new PointF(cx - halfW, yBot),
                    new PointF(cx - halfW + head, yBot + head)
                });
            }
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
            var state = g.Save();
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TranslateTransform(cx, cy);
            g.RotateTransform(45f); // Sleek Lucide / SF-Symbols 45-deg pushpin!

            using (var pen = new Pen(fg, Math.Max(1.3f, S(1.35f))))
            using (var br = new SolidBrush(fg))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                PointF[] body = new PointF[]
                {
                    new PointF(-S(2.1f), -S(4.6f)),
                    new PointF(S(2.1f), -S(4.6f)),
                    new PointF(S(2.9f), S(0.6f)),
                    new PointF(-S(2.9f), S(0.6f))
                };
                if (filled) g.FillPolygon(br, body);
                g.DrawPolygon(pen, body);

                // Top cap & base collar + tapered needle
                g.DrawLine(pen, -S(2.8f), -S(4.6f), S(2.8f), -S(4.6f));
                g.DrawLine(pen, -S(4.0f), S(0.6f), S(4.0f), S(0.6f));
                g.DrawLine(pen, 0f, S(0.6f), 0f, S(5.5f));
            }
            g.Restore(state);
        }

        private void DrawGearGlyph(Graphics g, RectangleF r, Color fg)
        {
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;
            var state = g.Save();
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            // Crisp continuous 8-tooth Lucide-style rounded precision gear (single clean outline + center bore)
            const int teeth = 8;
            const int steps = teeth * 4;
            float rOuter = S(5.9f);
            float rInner = S(4.45f);
            float rHole = S(2.05f);

            var pts = new PointF[steps];
            for (int i = 0; i < steps; i++)
            {
                double ang = (i * 2.0 * Math.PI / steps) - Math.PI / 2.0;
                int phase = i % 4;
                float rad = (phase == 0 || phase == 1) ? rOuter : rInner;
                pts[i] = new PointF(cx + (float)(Math.Cos(ang) * rad), cy + (float)(Math.Sin(ang) * rad));
            }

            using (var pen = new Pen(fg, Math.Max(1.25f, S(1.32f))))
            {
                pen.LineJoin = LineJoin.Round;
                g.DrawPolygon(pen, pts);
                g.DrawEllipse(pen, cx - rHole, cy - rHole, rHole * 2f, rHole * 2f);
            }
            g.Restore(state);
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
            if (usedPercent >= 90.0) return RedMutedHover;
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
            int headerH = Si(52);
            int footerTop = Height - Si(36);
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
            else if (hit.Kind == "handoff")
            {
                _controller.OpenHandoffDialog(hit.TargetId, null);
            }
            else if (hit.Kind == "rec_handoff")
            {
                string srcId = _recommendation != null ? _recommendation.LowestAppId : null;
                string dstId = _recommendation != null ? _recommendation.BestAppId : hit.TargetId;
                _controller.OpenHandoffDialog(srcId, dstId);
            }
            else if (hit.Kind == "sync_inbox")
            {
                _controller.OpenHandoffDialog(null, null, 1, hit.TargetId);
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
            else if (hit.Kind == "claudereauth")
            {
                _controller.LaunchClaudeReAuth();
            }
            else if (hit.Kind == "hdr_handoff")
            {
                _controller.OpenHandoffDialog(null, null, _pendingIncomingSyncCount > 0 ? 1 : 0, null);
            }
            else if (hit.Kind == "power_cancel")
            {
                _controller.SetPowerWhenDone(PowerWhenDoneAction.None);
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
            else if (hit.Kind == "kofi")
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(UpdateService.SupportUrl) { UseShellExecute = true });
                }
                catch { }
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

            int headerH = Si(52);
            int footerH = Si(36);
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
            int headerH = Si(52);
            int footerH = Si(36);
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
            if (_fontBigPct != null) { _fontBigPct.Dispose(); _fontBigPct = null; }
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
