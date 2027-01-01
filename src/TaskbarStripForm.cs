using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AIOverseer
{
    public class TaskbarStripForm : Form
    {
        private const int WM_MOUSEACTIVATE = 0x0021;
        private const int MA_NOACTIVATE = 3;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_LAYERED = 0x00080000;

        private const byte AC_SRC_OVER = 0x00;
        private const byte AC_SRC_ALPHA = 0x01;
        private const int ULW_ALPHA = 0x00000002;

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;

        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        private const uint EVENT_SYSTEM_CAPTUREEND = 0x0009;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
        private const uint GW_HWNDPREV = 3;
        private const int GWL_STYLE = -16;
        private const int WS_CAPTION = 0x00C00000;
        private const int WS_THICKFRAME = 0x00040000;
        private const uint ABM_GETSTATE = 0x00000004;
        private const int ABS_AUTOHIDE = 0x0000001;

        private static readonly uint CurrentProcessId = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

        private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        [StructLayout(LayoutKind.Sequential)]
        private struct APPBARDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uCallbackMessage;
            public uint uEdge;
            public RECT rc;
            public IntPtr lParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE
        {
            public int Width;
            public int Height;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UpdateLayeredWindow(
            IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string lpszWindow);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int pquns);

        [DllImport("shell32.dll")]
        private static extern IntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegisterWindowMessage(string lpString);

        // Obsidian Hairline Segmented Strip (Real AI Icons + 4-Block Precision Meters + Brand-Tinted Text)
        // Alpha=3 (~1%) is visually invisible on dark/light taskbars while surviving 32bppPArgb for Win32 hit-testing.
        private static readonly Color HitBoxIdleDark = Color.FromArgb(3, 9, 9, 11);
        private static readonly Color HitBoxIdleLight = Color.FromArgb(2, 255, 255, 255);
        private static readonly Color DockDivDark = Color.FromArgb(24, 255, 255, 255);
        private static readonly Color DarkTrack = Color.FromArgb(44, 255, 255, 255);
        private static readonly Color DarkText = Color.FromArgb(250, 250, 250);
        private static readonly Color DarkTextSec = Color.FromArgb(182, 182, 192);
        private static readonly Color DarkTextDim = Color.FromArgb(132, 132, 144);

        private static readonly Color DockDivLight = Color.FromArgb(28, 15, 23, 42);
        private static readonly Color LightTrack = Color.FromArgb(42, 15, 23, 42);
        private static readonly Color LightText = Color.FromArgb(18, 18, 22);
        private static readonly Color LightTextSec = Color.FromArgb(64, 64, 74);
        private static readonly Color LightTextDim = Color.FromArgb(110, 110, 122);

        private static readonly Color RedMuted = Color.FromArgb(244, 63, 94);
        private static readonly Color GreenPlaying = Color.FromArgb(34, 197, 94);
        private static readonly Color AccentFallback = Color.FromArgb(91, 150, 255);

        private readonly TrayApplicationContext _controller;
        private readonly QuotaHoverPopup _hoverPopup;
        private readonly Timer _dockTimer;
        private readonly Timer _hoverTimer;
        private readonly Timer _zOrderFollowupTimer;
        private readonly Timer _pulseTimer;
        private readonly WinEventDelegate _winEventProc;
        private readonly int _taskbarCreatedMsg;
        private IntPtr _fgHook = IntPtr.Zero;
        private IntPtr _capHook = IntPtr.Zero;
        private ContextMenuStrip _stripMenu;

        public event Action ExplorerRestarted;

        private AppConfig _config;
        private Dictionary<string, AppAudioState> _audioStates = new Dictionary<string, AppAudioState>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, ProviderQuota> _quotas = new Dictionary<string, ProviderQuota>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, AgentActivityInfo> _activities = new Dictionary<string, AgentActivityInfo>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, BurnRateMetrics> _burnMetrics = new Dictionary<string, BurnRateMetrics>(StringComparer.OrdinalIgnoreCase);
        private CallFocusSnapshot _callFocus = new CallFocusSnapshot();
        private SmartRecommendation _recommendation;

        private readonly List<ModuleHit> _hits = new List<ModuleHit>();
        private string _hoveredAppId;
        private string _hoveredZone; // "mute", "focus", "call"
        private RectangleF _hoveredRect;
        private bool _isLightTaskbar;
        private bool _hiddenForFullscreen;
        private bool _userEnabled = true;
        private bool _disposingOrDisposed;
        private float _pulsePhase;

        private bool _draggingPosition;
        private int _dragStartScreenX;
        private int _dragStartOffsetX;

        private float _scale = 1.0f;
        private Font _fontLetter;
        private Font _fontBarPct;
        private Font _fontSubPct;
        private Font _fontTag;

        private class ModuleHit
        {
            public string AppId;
            public RectangleF FullRect;
            public RectangleF MuteRect;
            public RectangleF FocusRect;
        }

        private RectangleF _callBadgeRect = RectangleF.Empty;

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_LAYERED;
                return cp;
            }
        }

        public TaskbarStripForm(TrayApplicationContext controller)
        {
            _controller = controller;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            _hoverPopup = new QuotaHoverPopup();
            _taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");

            InitDpiAndFonts();
            RefreshTaskbarTheme();
            SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

            _dockTimer = new Timer();
            _dockTimer.Interval = 200;
            _dockTimer.Tick += delegate
            {
                if (_disposingOrDisposed || Disposing || IsDisposed) return;
                SyncWithTaskbar(false);
                // Guard against missed WM_MOUSELEAVE on WS_EX_NOACTIVATE layered windows
                if (!_draggingPosition && (_hoveredAppId != null || _hoveredZone != null || _hoverPopup.Visible))
                {
                    if (!Visible || !Bounds.Contains(Cursor.Position))
                    {
                        _hoverTimer.Stop();
                        _hoverPopup.HidePopup();
                        if (_hoveredAppId != null || _hoveredZone != null)
                        {
                            _hoveredAppId = null;
                            _hoveredZone = null;
                            Cursor = Cursors.Default;
                        }
                    }
                }
            };

            _zOrderFollowupTimer = new Timer();
            _zOrderFollowupTimer.Interval = 65;
            _zOrderFollowupTimer.Tick += delegate
            {
                _zOrderFollowupTimer.Stop();
                if (_disposingOrDisposed || Disposing || IsDisposed) return;
                SyncWithTaskbar(false);
            };

            _hoverTimer = new Timer();
            _hoverTimer.Interval = 170;
            _hoverTimer.Tick += OnHoverTimerTick;

            _pulseTimer = new Timer();
            _pulseTimer.Interval = 85;
            _pulseTimer.Tick += delegate
            {
                if (_disposingOrDisposed || Disposing || IsDisposed || !Visible || !NeedsPulseAnimation())
                {
                    _pulseTimer.Stop();
                    return;
                }
                if (IsScreenCaptureOverlayActive()) return;
                _pulsePhase = (_pulsePhase + 0.16f) % ((float)(Math.PI * 2.0));
                RedrawLayered();
            };

            _winEventProc = OnShellWinEvent;
            try
            {
                _fgHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
                _capHook = SetWinEventHook(EVENT_SYSTEM_CAPTUREEND, EVENT_SYSTEM_CAPTUREEND, IntPtr.Zero, _winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            }
            catch
            {
            }

            MouseMove += OnStripMouseMove;
            MouseDown += OnStripMouseDown;
            MouseUp += OnStripMouseUp;
            MouseLeave += OnStripMouseLeave;
            MouseWheel += OnStripMouseWheel;
            MouseCaptureChanged += delegate { _draggingPosition = false; };
        }

        private bool NeedsPulseAnimation()
        {
            if (_callFocus != null && _callFocus.IsInCall) return true;
            if (_config == null || !_config.AgentStatusEnabled) return false;
            foreach (var kv in _activities)
            {
                if (kv.Value != null && (kv.Value.State == AgentActivityState.Working || kv.Value.State == AgentActivityState.DoneWaiting))
                {
                    return true;
                }
            }
            return false;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_MOUSEACTIVATE)
            {
                m.Result = new IntPtr(MA_NOACTIVATE);
                return;
            }
            if (_taskbarCreatedMsg != 0 && m.Msg == _taskbarCreatedMsg)
            {
                var h = ExplorerRestarted;
                if (h != null) h();
                SyncWithTaskbar(true);
            }
            base.WndProc(ref m);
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
            RefreshDpiFromWindow();
        }

        private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (IsDisposed) return;
            try
            {
                if (IsHandleCreated) BeginInvoke((Action)delegate { RefreshTaskbarTheme(); });
            }
            catch { }
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            if (IsDisposed) return;
            try
            {
                if (IsHandleCreated)
                {
                    BeginInvoke((Action)delegate
                    {
                        RefreshDpiFromWindow();
                        RecalculateSize();
                        SyncWithTaskbar(true);
                    });
                }
            }
            catch { }
        }

        private void RefreshDpiFromWindow()
        {
            float next = _scale;
            try
            {
                if (IsHandleCreated)
                {
                    uint dpi = GetDpiForWindow(Handle);
                    if (dpi >= 96 && dpi <= 480) next = dpi / 96f;
                }
            }
            catch
            {
            }
            if (Math.Abs(next - _scale) > 0.01f)
            {
                _scale = next;
                RebuildFonts();
                RecalculateSize();
                RedrawLayered();
            }
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            float next = Math.Max(1.0f, e.DeviceDpiNew / 96f);
            if (Math.Abs(next - _scale) > 0.01f)
            {
                _scale = next;
                RebuildFonts();
                RecalculateSize();
                SyncWithTaskbar(true);
                RedrawLayered();
            }
        }

        private void InitDpiAndFonts()
        {
            using (var g = CreateGraphics())
            {
                _scale = Math.Max(1.0f, g.DpiX / 96f);
            }
            RebuildFonts();
        }

        private void RebuildFonts()
        {
            DisposeFonts();
            _fontLetter = new Font("Segoe UI", 8.8f, FontStyle.Bold);
            _fontBarPct = ObsidianChrome.CreateUiFont(8.6f, true);
            _fontSubPct = ObsidianChrome.CreateUiFont(8.5f, true);
            _fontTag = ObsidianChrome.CreateUiFont(7.6f, false);
        }

        private float S(float px) { return px * _scale; }
        private int Si(float px) { return (int)Math.Round(px * _scale); }

        private void OnShellWinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            if (!_userEnabled || _disposingOrDisposed || Disposing || IsDisposed) return;
            if (IsScreenCaptureOverlayActive())
            {
                _hoverPopup.HidePopup();
                return;
            }
            SyncWithTaskbar(false);
            if (!_zOrderFollowupTimer.Enabled) _zOrderFollowupTimer.Start();
        }

        public void SetStripContextMenu(ContextMenuStrip menu)
        {
            _stripMenu = menu;
        }

        public void SetPreviewTheme(bool lightTaskbar)
        {
            _isLightTaskbar = lightTaskbar;
            RedrawLayered();
        }

        public void SetEnabled(bool enabled)
        {
            _userEnabled = enabled;
            if (!enabled)
            {
                _dockTimer.Stop();
                _hoverTimer.Stop();
                _pulseTimer.Stop();
                _hoverPopup.HidePopup();
                if (Visible) Hide();
            }
            else
            {
                RecalculateSize();
                SyncWithTaskbar(true);
                if (!_dockTimer.Enabled) _dockTimer.Start();
                if (NeedsPulseAnimation() && !_pulseTimer.Enabled) _pulseTimer.Start();
            }
        }

        public void HideHoverPopup()
        {
            _hoverTimer.Stop();
            _hoverPopup.HidePopup();
        }

        public void UpdateData(
            AppConfig config,
            Dictionary<string, AppAudioState> states,
            Dictionary<string, ProviderQuota> quotas)
        {
            UpdateData(config, states, quotas, null, null, null, null);
        }

        public void UpdateData(
            AppConfig config,
            Dictionary<string, AppAudioState> states,
            Dictionary<string, ProviderQuota> quotas,
            Dictionary<string, AgentActivityInfo> activities,
            Dictionary<string, BurnRateMetrics> burnMetrics,
            CallFocusSnapshot callFocus,
            SmartRecommendation recommendation)
        {
            if (IsDisposed) return;
            _config = config;
            _audioStates = states ?? new Dictionary<string, AppAudioState>(StringComparer.OrdinalIgnoreCase);
            _quotas = quotas ?? new Dictionary<string, ProviderQuota>(StringComparer.OrdinalIgnoreCase);
            _activities = activities ?? new Dictionary<string, AgentActivityInfo>(StringComparer.OrdinalIgnoreCase);
            _burnMetrics = burnMetrics ?? new Dictionary<string, BurnRateMetrics>(StringComparer.OrdinalIgnoreCase);
            _callFocus = callFocus ?? new CallFocusSnapshot();
            _recommendation = recommendation;

            bool sizeChanged = RecalculateSize();
            if (sizeChanged && Visible)
            {
                SyncWithTaskbar(true);
            }

            if (Visible && NeedsPulseAnimation())
            {
                if (!_pulseTimer.Enabled) _pulseTimer.Start();
            }
            else if (_pulseTimer.Enabled)
            {
                _pulseTimer.Stop();
            }

            if (_hoverPopup.Visible && !string.IsNullOrEmpty(_hoveredAppId))
            {
                ShowHoverCardFor(_hoveredAppId, _hoveredRect);
            }
            RedrawLayered();
        }

        private int GetVisibleModuleCount()
        {
            if (_config == null || _config.Apps == null) return 0;
            return Math.Min(5, _config.Apps.Count);
        }

        private bool IsCallBadgeVisible()
        {
            return _config != null && _config.CallAutoMuteEnabled && _callFocus != null && _callFocus.IsInCall;
        }

        private bool RecalculateSize()
        {
            int count = GetVisibleModuleCount();
            int padX = Si(4);
            int modW = Si(92);
            int callW = IsCallBadgeVisible() ? Si(24) : 0;

            int totalW = Math.Max(Si(96), padX * 2 + callW + (count * modW));
            int targetH = Si(40);

            RECT barRect;
            IntPtr shellTray = FindWindow("Shell_TrayWnd", null);
            if (shellTray != IntPtr.Zero && GetWindowRect(shellTray, out barRect))
            {
                int barH = barRect.Bottom - barRect.Top;
                if (barH >= Si(32) && barH <= Si(96))
                {
                    targetH = Math.Max(Si(36), Math.Min(Si(42), barH - Si(6)));
                }
            }

            if (Width != totalW || Height != targetH)
            {
                Size = new Size(totalW, targetH);
                return true;
            }
            return false;
        }

        private void RefreshTaskbarTheme()
        {
            bool light = false;
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("SystemUsesLightTheme");
                        if (val is int) light = ((int)val) == 1;
                    }
                }
            }
            catch
            {
            }

            if (light != _isLightTaskbar)
            {
                _isLightTaskbar = light;
                RedrawLayered();
            }
        }

        private static bool IsTaskbarAutoHidden()
        {
            try
            {
                var abd = new APPBARDATA { cbSize = Marshal.SizeOf(typeof(APPBARDATA)) };
                int state = SHAppBarMessage(ABM_GETSTATE, ref abd).ToInt32();
                return (state & ABS_AUTOHIDE) != 0;
            }
            catch
            {
                return false;
            }
        }

        public void SyncWithTaskbar(bool forceReposition)
        {
            if (!_userEnabled || _disposingOrDisposed || Disposing || IsDisposed) return;

            // When Windows Snipping Tool (Win+Shift+S) or another screen-capture overlay is active,
            // stay quietly beneath the capture overlay instead of popping HWND_TOPMOST over it!
            if (IsScreenCaptureOverlayActive())
            {
                _hoverPopup.HidePopup();
                return;
            }

            if (IsFullscreenAppActive())
            {
                if (Visible)
                {
                    _hiddenForFullscreen = true;
                    _hoverPopup.HidePopup();
                    Hide();
                }
                return;
            }

            IntPtr shellTray = FindWindow("Shell_TrayWnd", null);
            if (shellTray == IntPtr.Zero || !IsWindowVisible(shellTray))
            {
                if (Visible)
                {
                    _hoverPopup.HidePopup();
                    Hide();
                }
                return;
            }

            RECT barRect;
            if (!GetWindowRect(shellTray, out barRect)) return;
            int barW = barRect.Right - barRect.Left;
            int barH = barRect.Bottom - barRect.Top;
            if (barW < 200 || barH < 24 || barH > barW)
            {
                if (Visible) Hide();
                return;
            }

            // Auto-hide taskbar retracted off primary monitor edge -> hide cleanly instead of bleeding onto monitor below!
            if (IsTaskbarAutoHidden())
            {
                var priBounds = Screen.PrimaryScreen.Bounds;
                bool retracted = (barRect.Top >= priBounds.Bottom - 4) || (barRect.Bottom <= priBounds.Top + 4);
                if (retracted)
                {
                    if (Visible)
                    {
                        _hoverPopup.HidePopup();
                        Hide();
                    }
                    return;
                }
            }

            int anchorRightX = barRect.Right - Si(180);
            IntPtr trayNotify = FindWindowEx(shellTray, IntPtr.Zero, "TrayNotifyWnd", null);
            RECT trayRect;
            if (trayNotify != IntPtr.Zero && GetWindowRect(trayNotify, out trayRect) && trayRect.Left > barRect.Left + Si(60))
            {
                anchorRightX = trayRect.Left;
            }

            int offsetX = _config != null ? _config.TaskbarStripOffsetX : 0;
            int x = anchorRightX - Width - Si(6) + offsetX;
            int y = barRect.Top + (barH - Height) / 2;

            x = Math.Max(barRect.Left + Si(48), Math.Min(x, anchorRightX - Width - Si(2)));

            bool needsShow = !Visible || _hiddenForFullscreen;
            _hiddenForFullscreen = false;

            IntPtr insertAfter = GetInsertAfterAboveTaskbar(shellTray);

            if (needsShow)
            {
                Location = new Point(x, y);
                Show();
                SetWindowPos(Handle, insertAfter, x, y, Width, Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                RedrawLayered();
            }
            else if (forceReposition || Math.Abs(Left - x) > 1 || Math.Abs(Top - y) > 1)
            {
                SetWindowPos(Handle, insertAfter, x, y, Width, Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                if (forceReposition) RedrawLayered();
            }
            else if (!IsAboveWindow(Handle, shellTray))
            {
                SetWindowPos(Handle, insertAfter, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
        }

        /// <summary>
        /// Places the strip IMMEDIATELY above Shell_TrayWnd and strictly BELOW any higher topmost overlays
        /// (Windows 11 Snipping Tool, Start Menu, Notification Center, Quick Settings) — zero Z-order fighting!
        /// </summary>
        private IntPtr GetInsertAfterAboveTaskbar(IntPtr shellTray)
        {
            if (shellTray == IntPtr.Zero) return HWND_TOPMOST;
            IntPtr prev = GetWindow(shellTray, GW_HWNDPREV);
            int guard = 0;
            while (prev == Handle && prev != IntPtr.Zero && guard++ < 8)
            {
                prev = GetWindow(prev, GW_HWNDPREV);
            }
            return prev != IntPtr.Zero ? prev : HWND_TOPMOST;
        }

        private static bool IsAboveWindow(IntPtr target, IntPtr reference)
        {
            if (target == IntPtr.Zero || reference == IntPtr.Zero) return false;
            IntPtr cur = reference;
            for (int i = 0; i < 24; i++)
            {
                cur = GetWindow(cur, GW_HWNDPREV);
                if (cur == IntPtr.Zero) return false;
                if (cur == target) return true;
            }
            return false;
        }

        private static readonly Dictionary<uint, string> _procNameCache = new Dictionary<uint, string>();

        private static string GetProcessFileNameFast(uint pid)
        {
            if (pid == 0) return "";
            string cached;
            if (_procNameCache.TryGetValue(pid, out cached)) return cached;
            string name = "";
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h != IntPtr.Zero)
            {
                try
                {
                    var sb = new StringBuilder(260);
                    uint len = (uint)sb.Capacity;
                    if (QueryFullProcessImageNameW(h, 0, sb, ref len))
                    {
                        string full = sb.ToString();
                        int slash = full.LastIndexOf('\\');
                        name = (slash >= 0 && slash + 1 < full.Length) ? full.Substring(slash + 1) : full;
                    }
                }
                catch { }
                finally { CloseHandle(h); }
            }
            if (_procNameCache.Count > 64) _procNameCache.Clear();
            _procNameCache[pid] = name;
            return name;
        }

        private static bool IsCaptureToolWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || IsIconic(hwnd) || !IsWindowVisible(hwnd)) return false;
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            if (pid == 0 || pid == CurrentProcessId) return false;

            string proc = GetProcessFileNameFast(pid);
            if (string.IsNullOrEmpty(proc)) return false;

            if (string.Equals(proc, "ScreenClippingHost.exe", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Windows 11 SnippingTool.exe capture bar & overlay are borderless (no WS_CAPTION);
            // the normal Snipping Tool editor window HAS WS_CAPTION so it won't falsely match.
            if (string.Equals(proc, "SnippingTool.exe", StringComparison.OrdinalIgnoreCase))
            {
                int style = GetWindowLong(hwnd, GWL_STYLE);
                if ((style & WS_CAPTION) != WS_CAPTION)
                {
                    return true;
                }
            }

            if (string.Equals(proc, "ShareX.exe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(proc, "Greenshot.exe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(proc, "Lightshot.exe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(proc, "flameshot.exe", StringComparison.OrdinalIgnoreCase))
            {
                int style = GetWindowLong(hwnd, GWL_STYLE);
                if ((style & WS_CAPTION) != WS_CAPTION)
                {
                    RECT r;
                    if (GetWindowRect(hwnd, out r))
                    {
                        var scr = Screen.FromHandle(hwnd).Bounds;
                        if ((r.Right - r.Left) >= scr.Width - 20 && (r.Bottom - r.Top) >= scr.Height - 20)
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        private static bool IsScreenCaptureOverlayActive()
        {
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (IsCaptureToolWindow(fg)) return true;

                // Also walk topmost windows immediately above Shell_TrayWnd (Snipping Tool overlay
                // may be topmost even before or without holding foreground focus)
                IntPtr shellTray = FindWindow("Shell_TrayWnd", null);
                if (shellTray != IntPtr.Zero)
                {
                    IntPtr cur = shellTray;
                    for (int i = 0; i < 12; i++)
                    {
                        cur = GetWindow(cur, GW_HWNDPREV);
                        if (cur == IntPtr.Zero) break;
                        if (IsCaptureToolWindow(cur)) return true;
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        private static bool IsFullscreenAppActive()
        {
            try
            {
                int state;
                if (SHQueryUserNotificationState(out state) == 0)
                {
                    // ONLY hide on true exclusive D3D fullscreen game (3), NEVER QUNS_BUSY (2)!
                    if (state == 3) return true;
                }

                IntPtr fg = GetForegroundWindow();
                if (fg == IntPtr.Zero || IsIconic(fg)) return false;

                uint fgPid;
                GetWindowThreadProcessId(fg, out fgPid);
                if (fgPid == CurrentProcessId) return false;

                // Normal maximized windows have caption/thickframe; true exclusive/borderless fullscreen windows do not!
                int style = GetWindowLong(fg, GWL_STYLE);
                if ((style & WS_CAPTION) == WS_CAPTION || (style & WS_THICKFRAME) == WS_THICKFRAME)
                {
                    return false;
                }

                var cls = new StringBuilder(64);
                GetClassName(fg, cls, cls.Capacity);
                string clsName = cls.ToString();
                if (string.IsNullOrEmpty(clsName) ||
                    clsName == "Shell_TrayWnd" ||
                    clsName == "Shell_SecondaryTrayWnd" ||
                    clsName == "Progman" ||
                    clsName == "WorkerW" ||
                    clsName == "Windows.UI.Core.CoreWindow" ||
                    clsName == "ForegroundStaging" ||
                    clsName == "TaskListThumbnailWnd" ||
                    clsName == "NotifyIconOverflowWindow" ||
                    clsName == "TopLevelWindowForOverflowXamlIsland")
                {
                    return false;
                }

                RECT r;
                if (GetWindowRect(fg, out r))
                {
                    int w = r.Right - r.Left;
                    int h = r.Bottom - r.Top;
                    if (w <= 0 || h <= 0) return false;
                    var fgScreen = Screen.FromHandle(fg);
                    if (!fgScreen.Primary) return false;
                    var scr = fgScreen.Bounds;
                    if (r.Left <= scr.Left && r.Top <= scr.Top && r.Right >= scr.Right && r.Bottom >= scr.Bottom)
                    {
                        return true;
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        // ====================================================================
        // RENDERING: TRUE PER-PIXEL ALPHA (UpdateLayeredWindow) + BRAND LOGOS
        // ====================================================================

        public Bitmap RenderStripBitmap()
        {
            int w = Math.Max(1, Width);
            int h = Math.Max(1, Height);
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            bmp.SetResolution(96f * _scale, 96f * _scale);
            using (var g = Graphics.FromImage(bmp))
            {
                RenderStripToGraphics(g, w, h);
            }
            return bmp;
        }

        public void RedrawLayered()
        {
            if (_disposingOrDisposed || Disposing || IsDisposed || !IsHandleCreated || !Visible) return;
            if (Width <= 0 || Height <= 0) return;

            using (var bmp = RenderStripBitmap())
            {
                ApplyLayeredBitmap(bmp);
            }
        }

        private void ApplyLayeredBitmap(Bitmap bmp)
        {
            if (bmp == null || IsDisposed || !IsHandleCreated) return;

            IntPtr screenDc = IntPtr.Zero;
            IntPtr memDc = IntPtr.Zero;
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;
            try
            {
                screenDc = GetDC(IntPtr.Zero);
                if (screenDc == IntPtr.Zero) return;
                memDc = CreateCompatibleDC(screenDc);
                if (memDc == IntPtr.Zero) return;
                hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
                if (hBitmap == IntPtr.Zero) return;
                oldBitmap = SelectObject(memDc, hBitmap);

                var size = new SIZE { Width = bmp.Width, Height = bmp.Height };
                var srcPt = new POINT { X = 0, Y = 0 };
                var dstPt = new POINT { X = Left, Y = Top };
                var blend = new BLENDFUNCTION
                {
                    BlendOp = AC_SRC_OVER,
                    BlendFlags = 0,
                    SourceConstantAlpha = 255,
                    AlphaFormat = AC_SRC_ALPHA
                };

                UpdateLayeredWindow(Handle, screenDc, ref dstPt, ref size, memDc, ref srcPt, 0, ref blend, ULW_ALPHA);
            }
            catch
            {
            }
            finally
            {
                if (oldBitmap != IntPtr.Zero && memDc != IntPtr.Zero) SelectObject(memDc, oldBitmap);
                if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
                if (memDc != IntPtr.Zero) DeleteDC(memDc);
                if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // Layered window pixels are managed directly via UpdateLayeredWindow
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // Layered window pixels are managed directly via UpdateLayeredWindow
        }

        private void RenderStripToGraphics(Graphics g, int width, int height)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.TextContrast = 0;
            g.CompositingQuality = CompositingQuality.HighQuality;

            // 100% pure transparent borderless canvas (Taskbar A — Fintech Micro-Hairline)
            g.Clear(Color.Transparent);
            _hits.Clear();
            _callBadgeRect = RectangleF.Empty;

            float padX = S(4);
            float padY = S(2);
            float modW = S(92);
            float modH = Math.Max(S(32), height - padY * 2f);

            float x = padX;
            bool drewAnyBefore = false;

            // Optional sleek Call-Focus Mic Badge (ONLY shown while actively in a call!)
            if (IsCallBadgeVisible())
            {
                _callBadgeRect = new RectangleF(x, padY, S(21), modH);
                using (var hb = new SolidBrush(_isLightTaskbar ? HitBoxIdleLight : HitBoxIdleDark))
                {
                    g.FillRectangle(hb, _callBadgeRect);
                }
                DrawCallMicBadge(g, _callBadgeRect);
                x += S(24);
                drewAnyBefore = true;
            }

            if (_config != null && _config.Apps != null)
            {
                int count = GetVisibleModuleCount();
                Color divCol = _isLightTaskbar ? DockDivLight : DockDivDark;
                for (int i = 0; i < count; i++)
                {
                    if (drewAnyBefore)
                    {
                        using (var divPen = new Pen(divCol, Math.Max(1f, S(1f))))
                        {
                            g.DrawLine(divPen, x, padY + S(6), x, padY + modH - S(6));
                        }
                    }

                    var app = _config.Apps[i];
                    var rect = new RectangleF(x, padY, modW, modH);
                    DrawCompanyModule(g, app, rect);
                    x += modW;
                    drewAnyBefore = true;
                }
            }
        }

        private void DrawCallMicBadge(Graphics g, RectangleF rect)
        {
            float pulse = 0.5f + 0.5f * (float)Math.Sin(_pulsePhase);
            int alpha = (int)(175 + 80 * pulse);

            float cx = rect.X + rect.Width / 2f;
            float cy = rect.Y + rect.Height / 2f;
            Color micCol = Color.FromArgb(alpha, 244, 63, 94);
            using (var br = new SolidBrush(micCol))
            using (var pen = new Pen(micCol, S(1.4f)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                using (var cap = IconRenderer.CreateRoundedRect(new RectangleF(cx - S(2.5f), cy - S(5.8f), S(5.0f), S(7.8f)), S(2.5f)))
                {
                    g.FillPath(br, cap);
                }
                g.DrawArc(pen, cx - S(4.4f), cy - S(3.0f), S(8.8f), S(7.2f), 0, 180);
                g.DrawLine(pen, cx, cy + S(4.2f), cx, cy + S(6.4f));
                g.DrawLine(pen, cx - S(2.4f), cy + S(6.4f), cx + S(2.4f), cy + S(6.4f));
            }
        }

        private void DrawCompanyModule(Graphics g, TrackedAppProfile app, RectangleF rect)
        {
            AppAudioState st;
            if (!_audioStates.TryGetValue(app.Id, out st))
            {
                bool stickyOn = (_config == null || _config.StickyMuteGlobal) && app.StickyMute;
                st = new AppAudioState { AppId = app.Id, IsMuted = stickyOn && app.DesiredMuted, Volume = 1f };
            }
            ProviderQuota q;
            _quotas.TryGetValue(app.Id, out q);
            AgentActivityInfo act;
            _activities.TryGetValue(app.Id, out act);

            bool showStatus = _config == null || _config.AgentStatusEnabled;
            bool isWorking = showStatus && act != null && act.State == AgentActivityState.Working;
            bool isWaiting = showStatus && act != null && act.State == AgentActivityState.DoneWaiting;

            bool isMuted = st.IsMuted;
            bool isPlaying = !isMuted && st.PeakLevel > 0.015f;
            Color companyColor = IconRenderer.ParseHexColor(app.AccentHex, AccentFallback);
            float pulse = 0.5f + 0.5f * (float)Math.Sin(_pulsePhase);

            // Invisible hit-surface (Alpha=3) keeps entire borderless module clickable on any taskbar
            using (var hb = new SolidBrush(_isLightTaskbar ? HitBoxIdleLight : HitBoxIdleDark))
            {
                g.FillRectangle(hb, rect);
            }

            // Left column: Real App Icon (top) + Crisp Speaker Toggle (bottom) = 1-Click Mute/Unmute (zero focus steal!)
            float leftColX = rect.X + S(5.0f);
            float leftColW = S(17.0f);
            float splitX = leftColX + leftColW + S(3.5f);
            var muteZone = new RectangleF(rect.X, rect.Y, splitX - rect.X, rect.Height);
            var focusZone = new RectangleF(splitX, rect.Y, rect.Right - splitX, rect.Height);

            float topSlotY = rect.Y + S(1.2f);
            float iconSize = S(15.5f);
            var glyphRect = new RectangleF(leftColX + (leftColW - iconSize) / 2f, topSlotY + S(0.8f), iconSize, iconSize);

            if (!BrandIcons.DrawBrandGlyph(g, app, glyphRect, companyColor, _isLightTaskbar))
            {
                string letter = string.IsNullOrWhiteSpace(app.ShortBadge) ? "?" : TextHelpers.FirstGrapheme(app.ShortBadge, "?").ToUpperInvariant();
                using (var lBr = new SolidBrush(companyColor))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                {
                    g.DrawString(letter, _fontLetter, lBr, glyphRect, sf);
                }
            }

            // Subtle pulsing activity dot on top-right of the real app icon (DoneWaiting uses AI's own brand color — no yellow!)
            if (isWorking || isWaiting)
            {
                Color dotCol = isWaiting ? companyColor : GreenPlaying;
                int dotAlpha = (int)(165 + 90 * pulse);
                float ds = S(4.4f);
                float dx = glyphRect.Right - ds + S(1.6f);
                float dy = glyphRect.Y - S(1.0f);
                using (var haloBr = new SolidBrush(_isLightTaskbar ? Color.FromArgb(225, 240, 243, 248) : Color.FromArgb(230, 14, 14, 18)))
                using (var dBr = new SolidBrush(Color.FromArgb(dotAlpha, dotCol)))
                {
                    g.FillEllipse(haloBr, dx - S(1.0f), dy - S(1.0f), ds + S(2.0f), ds + S(2.0f));
                    g.FillEllipse(dBr, dx, dy, ds, ds);
                }
            }

            // Crisp speaker toggle directly underneath the app icon
            float spkSize = S(11.4f);
            float spkX = leftColX + (leftColW - spkSize) / 2f;
            float spkY = rect.Bottom - spkSize - S(2.0f);
            Color spkColor = isMuted
                ? RedMuted
                : (isPlaying ? GreenPlaying : (_isLightTaskbar ? LightText : Color.FromArgb(228, 228, 234)));
            DrawSpeakerIcon(g, spkX, spkY, spkSize, isMuted, spkColor);

            // Right column: Ultra-Compact 4 Segmented Precision Blocks + Crisp Tabular "%" (zero confusing reset-timer clutter!)
            float colX = splitX + S(1.0f);
            float colW = Math.Max(S(58), rect.Right - colX - S(5.0f));
            bool isStale = (q != null && q.Status == QuotaStatus.Cached);

            QuotaWindow w1 = (q != null) ? q.Primary : null;
            QuotaWindow w2 = (q != null) ? q.Secondary : null;
            string topFallback = (q != null) ? q.StripTopText : null;
            string botFallback = (q != null) ? q.StripBottomText : null;

            bool singleMode = (w1 != null || !string.IsNullOrEmpty(topFallback)) &&
                              w2 == null && string.IsNullOrEmpty(botFallback);

            if (singleMode)
            {
                float rowH = S(15.5f);
                float rowY = rect.Y + (rect.Height - rowH) / 2f;
                DrawSegmentedQuotaRow(g, new RectangleF(colX, rowY, colW, rowH), w1, topFallback, companyColor, true, isMuted, isStale);
            }
            else
            {
                float rowGap = S(1.8f);
                float rowH = (rect.Height - S(3.6f) - rowGap) / 2f;
                float r1Y = rect.Y + S(1.8f);
                float r2Y = r1Y + rowH + rowGap;
                DrawSegmentedQuotaRow(g, new RectangleF(colX, r1Y, colW, rowH), w1, topFallback, companyColor, true, isMuted, isStale);
                DrawSegmentedQuotaRow(g, new RectangleF(colX, r2Y, colW, rowH), w2, botFallback, companyColor, false, isMuted, isStale);
            }

            _hits.Add(new ModuleHit { AppId = app.Id, FullRect = rect, MuteRect = muteZone, FocusRect = focusZone });
        }

        private static double? ComputeRemainingPercent(QuotaWindow win)
        {
            if (win == null) return null;
            bool resetPassed = win.ResetsAtUtc.HasValue && win.ResetsAtUtc.Value <= DateTime.UtcNow;
            double roundedUsed = resetPassed ? 0.0 : Math.Round(win.UsedPercent);
            return Math.Max(0.0, Math.Min(100.0, 100.0 - roundedUsed));
        }

        private void DrawSegmentedQuotaRow(Graphics g, RectangleF rect, QuotaWindow win, string fallbackText, Color brandColor, bool isPrimary, bool isMuted, bool isStale)
        {
            double? rem = ComputeRemainingPercent(win);
            bool critical = rem.HasValue && rem.Value <= 10.0;
            int barAlpha = isStale ? 140 : (isMuted ? 220 : 255);
            int txtAlpha = isStale ? 170 : (isMuted ? 225 : 255);
            Color baseFill = critical ? RedMuted : brandColor;
            Color fillCol = Color.FromArgb(barAlpha, baseFill.R, baseFill.G, baseFill.B);

            // 4 crisp rounded blocks (each = 25%, exact partial fill!)
            const int segCount = 4;
            float segW = S(6.4f);
            float segH = S(7.6f);
            float segGap = S(1.4f);
            float segRad = S(1.5f);
            float segY = rect.Y + (rect.Height - segH) / 2f;
            float blocksTotalW = segCount * segW + (segCount - 1) * segGap;
            Color emptySegCol = _isLightTaskbar ? LightTrack : DarkTrack;

            for (int k = 0; k < segCount; k++)
            {
                float sx = rect.X + k * (segW + segGap);
                var segRect = new RectangleF(sx, segY, segW, segH);
                using (var segPath = IconRenderer.CreateRoundedRect(segRect, segRad))
                using (var emptyBr = new SolidBrush(emptySegCol))
                {
                    g.FillPath(emptyBr, segPath);

                    if (rem.HasValue && rem.Value > 0.0)
                    {
                        double segStart = k * 25.0;
                        double frac = Math.Max(0.0, Math.Min(1.0, (rem.Value - segStart) / 25.0));
                        if (frac > 0.01)
                        {
                            float fw = Math.Max(S(1.4f), segW * (float)frac);
                            var state = g.Save();
                            try
                            {
                                g.SetClip(segPath, CombineMode.Intersect);
                                using (var fillBr = new SolidBrush(fillCol))
                                {
                                    g.FillRectangle(fillBr, sx, segY, Math.Min(segW, fw), segH);
                                }
                            }
                            finally
                            {
                                g.Restore(state);
                            }
                        }
                    }
                }
            }

            // Crisp right-aligned tabular percentage ONLY (exact reset times live cleanly labeled in Hover Card & Flyout!)
            string labelTxt = rem.HasValue
                ? string.Format("{0:0}%", rem.Value)
                : (!string.IsNullOrEmpty(fallbackText) ? fallbackText : "—");

            Color txtColor;
            if (!rem.HasValue)
            {
                txtColor = _isLightTaskbar ? LightTextDim : DarkTextDim;
            }
            else if (critical)
            {
                txtColor = _isLightTaskbar ? RedMuted : Color.FromArgb(txtAlpha, 251, 113, 133);
            }
            else
            {
                Color tinted = _isLightTaskbar
                    ? IconRenderer.Darken(brandColor, 0.28f)
                    : IconRenderer.VividTint(brandColor, isPrimary ? 0.22f : 0.16f);
                txtColor = Color.FromArgb(txtAlpha, tinted.R, tinted.G, tinted.B);
            }

            float textX = rect.X + blocksTotalW + S(3.5f);
            float textW = Math.Max(S(26), rect.Right - textX);
            using (var txtBr = new SolidBrush(txtColor))
            using (var sf = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                sf.Alignment = StringAlignment.Far;
                sf.LineAlignment = StringAlignment.Center;
                sf.FormatFlags |= StringFormatFlags.NoWrap;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                Font f = isPrimary ? _fontBarPct : _fontSubPct;
                g.DrawString(labelTxt, f, txtBr, new RectangleF(textX, rect.Y, textW, rect.Height), sf);
            }
        }

        private static void DrawSpeakerIcon(Graphics g, float x, float y, float size, bool muted, Color color)
        {
            float u = size / 14f;
            PointF[] cone = new PointF[]
            {
                new PointF(x + 1.0f * u, y + 4.8f * u),
                new PointF(x + 4.0f * u, y + 4.8f * u),
                new PointF(x + 7.5f * u, y + 1.8f * u),
                new PointF(x + 7.5f * u, y + 12.2f * u),
                new PointF(x + 4.0f * u, y + 9.2f * u),
                new PointF(x + 1.0f * u, y + 9.2f * u)
            };
            using (var br = new SolidBrush(color))
            {
                g.FillPolygon(br, cone);
            }

            using (var pen = new Pen(color, Math.Max(1.3f, 1.45f * u)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                if (muted)
                {
                    g.DrawLine(pen, x + 9.3f * u, y + 4.5f * u, x + 13.0f * u, y + 9.5f * u);
                    g.DrawLine(pen, x + 13.0f * u, y + 4.5f * u, x + 9.3f * u, y + 9.5f * u);
                }
                else
                {
                    g.DrawArc(pen, x + 6.5f * u, y + 4.0f * u, 4.0f * u, 6.0f * u, -55, 110);
                    g.DrawArc(pen, x + 7.5f * u, y + 2.0f * u, 5.8f * u, 10.0f * u, -55, 110);
                }
            }
        }

        // ====================================================================
        // INTERACTION & HOVER CARD
        // ====================================================================

        private ModuleHit FindHit(Point pt)
        {
            for (int i = _hits.Count - 1; i >= 0; i--)
            {
                if (_hits[i].FullRect.Contains(pt)) return _hits[i];
            }
            return null;
        }

        private void OnStripMouseMove(object sender, MouseEventArgs e)
        {
            if (_draggingPosition)
            {
                int delta = Cursor.Position.X - _dragStartScreenX;
                if (_config != null)
                {
                    int minOff = -Math.Max(800, Screen.PrimaryScreen.Bounds.Width - Width - Si(80));
                    _config.TaskbarStripOffsetX = Math.Max(minOff, Math.Min(0, _dragStartOffsetX + delta));
                }
                SyncWithTaskbar(true);
                return;
            }

            var hit = FindHit(e.Location);
            string newId = hit != null ? hit.AppId : null;
            string newZone = hit != null ? (hit.MuteRect.Contains(e.Location) ? "mute" : "focus") : null;

            bool changed = !string.Equals(newId, _hoveredAppId, StringComparison.OrdinalIgnoreCase) || newZone != _hoveredZone;
            if (changed)
            {
                bool appChanged = !string.Equals(newId, _hoveredAppId, StringComparison.OrdinalIgnoreCase);
                _hoveredAppId = newId;
                _hoveredZone = newZone;
                _hoveredRect = hit != null ? hit.FullRect : RectangleF.Empty;
                Cursor = (hit != null || (!_callBadgeRect.IsEmpty && _callBadgeRect.Contains(e.Location))) ? Cursors.Hand : Cursors.Default;

                if (appChanged)
                {
                    _hoverTimer.Stop();
                    if (string.IsNullOrEmpty(_hoveredAppId))
                    {
                        _hoverPopup.HidePopup();
                    }
                    else if (_hoverPopup.Visible)
                    {
                        ShowHoverCardFor(_hoveredAppId, _hoveredRect);
                    }
                    else
                    {
                        _hoverTimer.Start();
                    }
                }
            }
        }

        private void OnHoverTimerTick(object sender, EventArgs e)
        {
            _hoverTimer.Stop();
            if (!Visible || string.IsNullOrEmpty(_hoveredAppId) || _draggingPosition) return;
            ShowHoverCardFor(_hoveredAppId, _hoveredRect);
        }

        private void ShowHoverCardFor(string appId, RectangleF chipRect)
        {
            if (_config == null || _config.Apps == null) return;
            TrackedAppProfile app = null;
            foreach (var a in _config.Apps)
            {
                if (string.Equals(a.Id, appId, StringComparison.OrdinalIgnoreCase)) { app = a; break; }
            }
            if (app == null) return;

            AppAudioState st;
            if (!_audioStates.TryGetValue(app.Id, out st))
            {
                st = new AppAudioState { AppId = app.Id, IsMuted = app.DesiredMuted && _config.StickyMuteGlobal && app.StickyMute, Volume = 1f };
            }
            ProviderQuota q;
            _quotas.TryGetValue(app.Id, out q);
            AgentActivityInfo act;
            _activities.TryGetValue(app.Id, out act);
            BurnRateMetrics burn;
            _burnMetrics.TryGetValue(app.Id, out burn);

            Point screenAnchor = PointToScreen(new Point((int)(chipRect.X + chipRect.Width / 2f), 0));
            _hoverPopup.ShowFor(app, st, q, act, burn, _callFocus, _recommendation, screenAnchor.X, Top - Si(8));
        }

        private void OnStripMouseDown(object sender, MouseEventArgs e)
        {
            if (_controller == null) return;

            if (e.Button == MouseButtons.Left && (ModifierKeys & Keys.Alt) == Keys.Alt)
            {
                _hoverPopup.HidePopup();
                _draggingPosition = true;
                _dragStartScreenX = Cursor.Position.X;
                _dragStartOffsetX = _config != null ? _config.TaskbarStripOffsetX : 0;
                Capture = true;
                return;
            }

            if (e.Button == MouseButtons.Left && !_callBadgeRect.IsEmpty && _callBadgeRect.Contains(e.Location))
            {
                _controller.ToggleFlyoutFromStrip();
                return;
            }

            var hit = FindHit(e.Location);
            if (e.Button == MouseButtons.Left && hit != null)
            {
                if (hit.MuteRect.Contains(e.Location) || (_config != null && !_config.AgentStatusEnabled))
                {
                    // Left column (Letter + Speaker): INSTANT 1-click Mute/Unmute (zero focus steal!)
                    _controller.ToggleAppMute(hit.AppId);
                }
                else
                {
                    // Right side (5H/7D Bars): Jump straight to app window (or open Flyout if app isn't open — never accidentally mute!)
                    bool jumped = _controller.FocusAppWindow(hit.AppId);
                    if (!jumped)
                    {
                        _controller.ToggleFlyoutFromStrip();
                    }
                    else
                    {
                        _hoverPopup.HidePopup();
                    }
                }
            }
            else if (e.Button == MouseButtons.Right)
            {
                _hoverPopup.HidePopup();
                if (_stripMenu != null)
                {
                    _stripMenu.Show(Cursor.Position);
                    if (_stripMenu.IsHandleCreated)
                    {
                        ContextMenuModalGuard.SetForegroundWindow(_stripMenu.Handle);
                    }
                }
                else
                {
                    _controller.ToggleFlyoutFromStrip();
                }
            }
            else if (e.Button == MouseButtons.Middle)
            {
                _controller.ToggleMuteAll();
            }
        }

        private void OnStripMouseUp(object sender, MouseEventArgs e)
        {
            if (_draggingPosition)
            {
                _draggingPosition = false;
                Capture = false;
                if (_controller != null) _controller.SaveStripOffset();
            }
        }

        private void OnStripMouseLeave(object sender, EventArgs e)
        {
            _hoverTimer.Stop();
            _hoverPopup.HidePopup();
            if (_hoveredAppId != null || _hoveredZone != null)
            {
                _hoveredAppId = null;
                _hoveredZone = null;
                Cursor = Cursors.Default;
            }
        }

        private void OnStripMouseWheel(object sender, MouseEventArgs e)
        {
            if (_controller == null) return;
            var hit = FindHit(e.Location);
            if (hit == null) return;

            AppAudioState st;
            float cur = _audioStates.TryGetValue(hit.AppId, out st) ? st.Volume : 1.0f;
            float notches = e.Delta / 120f;
            float next = Math.Max(0f, Math.Min(1f, cur + notches * 0.05f));
            _controller.SetAppVolume(hit.AppId, next, true);
        }

        public Bitmap RenderHoverCardPreview(
            TrackedAppProfile app,
            AppAudioState st,
            ProviderQuota q,
            AgentActivityInfo act,
            BurnRateMetrics burn,
            CallFocusSnapshot callFocus,
            SmartRecommendation rec)
        {
            return _hoverPopup.RenderPreviewBitmap(app, st, q, act, burn, callFocus, rec);
        }

        private void DisposeFonts()
        {
            if (_fontLetter != null) { _fontLetter.Dispose(); _fontLetter = null; }
            if (_fontBarPct != null) { _fontBarPct.Dispose(); _fontBarPct = null; }
            if (_fontSubPct != null) { _fontSubPct.Dispose(); _fontSubPct = null; }
            if (_fontTag != null) { _fontTag.Dispose(); _fontTag = null; }
        }

        protected override void Dispose(bool disposing)
        {
            _disposingOrDisposed = true;
            if (disposing)
            {
                SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
                SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
                if (_fgHook != IntPtr.Zero) { UnhookWinEvent(_fgHook); _fgHook = IntPtr.Zero; }
                if (_capHook != IntPtr.Zero) { UnhookWinEvent(_capHook); _capHook = IntPtr.Zero; }
                if (_dockTimer != null) { _dockTimer.Stop(); _dockTimer.Dispose(); }
                if (_zOrderFollowupTimer != null) { _zOrderFollowupTimer.Stop(); _zOrderFollowupTimer.Dispose(); }
                if (_hoverTimer != null) { _hoverTimer.Stop(); _hoverTimer.Dispose(); }
                if (_pulseTimer != null) { _pulseTimer.Stop(); _pulseTimer.Dispose(); }
                if (_hoverPopup != null) { _hoverPopup.Close(); _hoverPopup.Dispose(); }
                DisposeFonts();
            }
            base.Dispose(disposing);
        }
    }

    // ========================================================================
    // SLEEK PRO GLASS HOVER CARD (5H/7D + ACTIVITY + BURN-RATE SPARKLINE + CALL)
    // ========================================================================
    internal class QuotaHoverPopup : Form
    {
        private const int WM_MOUSEACTIVATE = 0x0021;
        private const int MA_NOACTIVATE = 3;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWCP_ROUND = 2;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        private static readonly Color BgCard = Color.FromArgb(11, 11, 14);
        private static readonly Color TrackBg = Color.FromArgb(34, 34, 40);
        private static readonly Color Divider = Color.FromArgb(29, 29, 34);
        private static readonly Color TextPrimary = Color.FromArgb(250, 250, 250);
        private static readonly Color TextSecondary = Color.FromArgb(164, 164, 174);
        private static readonly Color TextMuted = Color.FromArgb(114, 114, 126);
        private static readonly Color RedMuted = Color.FromArgb(244, 63, 94);
        private static readonly Color RedMutedHover = Color.FromArgb(251, 113, 133);
        private static readonly Color GreenActive = Color.FromArgb(34, 211, 138);

        private TrackedAppProfile _app;
        private AppAudioState _state;
        private ProviderQuota _quota;
        private AgentActivityInfo _activity;
        private BurnRateMetrics _burn;
        private CallFocusSnapshot _callFocus;
        private SmartRecommendation _recommendation;
        private float _scale = 1.0f;

        private Font _fontHeader;
        private Font _fontLabel;
        private Font _fontBar;
        private Font _fontSub;
        private Font _fontMicro;

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                const int CS_DROPSHADOW = 0x00020000;
                var cp = base.CreateParams;
                cp.ClassStyle |= CS_DROPSHADOW;
                cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
                return cp;
            }
        }

        public QuotaHoverPopup()
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = BgCard;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);

            using (var g = CreateGraphics())
            {
                _scale = Math.Max(1.0f, g.DpiX / 96f);
            }
            _fontHeader = ObsidianChrome.CreateUiFont(10.4f, true);
            _fontLabel = ObsidianChrome.CreateUiFont(8.8f, true);
            _fontBar = ObsidianChrome.CreateUiFont(11.0f, true);
            _fontSub = ObsidianChrome.CreateUiFont(8.8f, false);
            _fontMicro = ObsidianChrome.CreateUiFont(8.5f, false);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_MOUSEACTIVATE)
            {
                m.Result = new IntPtr(MA_NOACTIVATE);
                return;
            }
            base.WndProc(ref m);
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
                int borderRef = 0x00292323; // BGR for #232329 (Obsidian Hairline)
                DwmSetWindowAttribute(Handle, DWMWA_BORDER_COLOR, ref borderRef, sizeof(int));
            }
            catch
            {
            }
        }

        private float S(float px) { return px * _scale; }
        private int Si(float px) { return (int)Math.Round(px * _scale); }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            float next = Math.Max(1.0f, e.DeviceDpiNew / 96f);
            if (Math.Abs(next - _scale) > 0.01f)
            {
                _scale = next;
                Size = ComputePreferredSize();
                Invalidate();
            }
        }

        public void ShowFor(
            TrackedAppProfile app,
            AppAudioState st,
            ProviderQuota q,
            AgentActivityInfo act,
            BurnRateMetrics burn,
            CallFocusSnapshot callFocus,
            SmartRecommendation rec,
            int centerScreenX,
            int anchorBottomY)
        {
            _app = app;
            _state = st;
            _quota = q;
            _activity = act;
            _burn = burn;
            _callFocus = callFocus;
            _recommendation = rec;

            try
            {
                if (IsHandleCreated)
                {
                    uint dpi = GetDpiForWindow(Handle);
                    if (dpi >= 96 && dpi <= 480) _scale = dpi / 96f;
                }
            }
            catch { }

            Size = ComputePreferredSize();
            var scr = Screen.FromPoint(new Point(centerScreenX, anchorBottomY));
            int x = Math.Max(scr.WorkingArea.Left + Si(8), Math.Min(centerScreenX - Width / 2, scr.WorkingArea.Right - Width - Si(8)));
            int y = Math.Max(scr.WorkingArea.Top + Si(8), anchorBottomY - Height);
            Location = new Point(x, y);

            if (!Visible) Show();
            Invalidate();
        }

        public void HidePopup()
        {
            if (Visible) Hide();
        }

        public Bitmap RenderPreviewBitmap(
            TrackedAppProfile app,
            AppAudioState st,
            ProviderQuota q,
            AgentActivityInfo act,
            BurnRateMetrics burn,
            CallFocusSnapshot callFocus,
            SmartRecommendation rec)
        {
            _app = app;
            _state = st;
            _quota = q;
            _activity = act;
            _burn = burn;
            _callFocus = callFocus;
            _recommendation = rec;
            Size = ComputePreferredSize();
            var unused = Handle;
            var bmp = new Bitmap(Width, Height);
            DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
            return bmp;
        }

        private List<QuotaWindow> GetDisplayWindows()
        {
            var list = new List<QuotaWindow>();
            if (_quota == null) return list;
            if (_quota.AllWindows != null && _quota.AllWindows.Count > 0)
            {
                for (int i = 0; i < Math.Min(4, _quota.AllWindows.Count); i++)
                {
                    list.Add(_quota.AllWindows[i]);
                }
            }
            else
            {
                if (_quota.Primary != null) list.Add(_quota.Primary);
                if (_quota.Secondary != null) list.Add(_quota.Secondary);
            }
            return list;
        }

        private bool HasBurnBlock()
        {
            return _burn != null && (!string.IsNullOrEmpty(_burn.SummaryText) || (_burn.SparklinePoints != null && _burn.SparklinePoints.Count >= 2));
        }

        private bool HasCallBanner()
        {
            return _callFocus != null && _callFocus.IsInCall && _callFocus.ActiveCallApps != null && _callFocus.ActiveCallApps.Count > 0;
        }

        private bool HasStaleNotice()
        {
            return _quota != null && _quota.Primary != null &&
                   _quota.Status == QuotaStatus.Cached &&
                   !string.IsNullOrWhiteSpace(_quota.Footnote);
        }

        private bool HasRecBanner()
        {
            return _recommendation != null && _recommendation.ShouldWarnSwitch && !string.IsNullOrEmpty(_recommendation.BannerText) &&
                   (_app == null || !string.Equals(_recommendation.BestAppId, _app.Id, StringComparison.OrdinalIgnoreCase));
        }

        private Size ComputePreferredSize()
        {
            int w = Si(264);
            var wins = GetDisplayWindows();
            int h = Si(60); // header band + hairline divider + top gap
            if (HasCallBanner()) h += Si(26);
            if (wins.Count > 0)
            {
                foreach (var win in wins)
                {
                    string resetCd = win.FormatResetCountdown();
                    h += string.IsNullOrEmpty(resetCd) ? Si(36) : Si(52);
                }
            }
            else h += Si(46);
            if (HasStaleNotice()) h += Si(26);
            if (HasBurnBlock())
            {
                bool hasSpark = _burn.SparklinePoints != null && _burn.SparklinePoints.Count >= 2;
                bool showText = !string.IsNullOrEmpty(_burn.SummaryText) && (_burn.WillHitLimitBeforeReset || !hasSpark);
                if (showText) h += Si(19);
                if (hasSpark) h += showText ? Si(26) : Si(30);
            }
            if (HasRecBanner()) h += Si(26);
            h += Si(46); // divider + source + click hint
            return new Size(w, h);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (_app == null) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.TextContrast = 0;
            g.Clear(BgCard);

            Color company = IconRenderer.ParseHexColor(_app.AccentHex, Color.FromArgb(91, 150, 255));
            float pad = S(14);
            float innerW = Width - pad * 2;
            float hdrH = S(50);

            // Obsidian Hairline header band (#09090B) + bottom 1px hairline divider
            using (var hdrBr = new SolidBrush(Color.FromArgb(9, 9, 11)))
            using (var topSheen = new Pen(Color.FromArgb(16, 255, 255, 255), 1f))
            using (var hDiv = new Pen(Divider, 1f))
            {
                g.FillRectangle(hdrBr, 0, 0, Width, hdrH);
                g.DrawLine(topSheen, 0, 0, Width, 0);
                g.DrawLine(hDiv, 0, hdrH - 1, Width, hdrH - 1);
            }

            float y = S(10);

            // Header: crisp bare brand glyph + bounded Name + calm Obsidian Mute status pill
            var hdrIconRect = new RectangleF(pad, y + S(3f), S(20), S(20));
            if (!BrandIcons.DrawBrandGlyph(g, _app, hdrIconRect, company, false))
            {
                BrandIcons.DrawAppAvatar(g, _app, hdrIconRect, company, false, S(4.5f));
            }
            bool muted = _state != null && _state.IsMuted;
            string pillTxt = muted ? L.T("Muted", "Stumm") : L.T("Live", "Aktiv");
            float pillW = Math.Max(S(46), g.MeasureString(pillTxt, _fontMicro).Width + S(14));
            var pillRect = new RectangleF(Width - pad - pillW, y + S(4), pillW, S(20));
            float nameMaxW = Math.Max(S(40), pillRect.X - S(8) - (pad + S(27)));
            using (var nameBr = new SolidBrush(TextPrimary))
            using (var nameSf = new StringFormat { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            {
                g.DrawString(_app.DisplayName, _fontHeader, nameBr, new RectangleF(pad + S(27), y, nameMaxW, S(18)), nameSf);
            }
            using (var pp = IconRenderer.CreateRoundedRect(pillRect, S(6)))
            using (var pbg = new SolidBrush(muted ? Color.FromArgb(38, 16, 22) : Color.FromArgb(24, 24, 29)))
            using (var ppen = new Pen(muted ? Color.FromArgb(88, 28, 42) : Color.FromArgb(42, 42, 50), 1f))
            using (var pfg = new SolidBrush(muted ? RedMutedHover : TextSecondary))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.FillPath(pbg, pp);
                g.DrawPath(ppen, pp);
                g.DrawString(pillTxt, _fontMicro, pfg, pillRect, sf);
            }

            // Live Activity Subtitle cleanly under the App Name (DoneWaiting uses brand accent — zero yellow!)
            string actText = L.Offline;
            Color actCol = TextMuted;
            if (_activity != null && !string.IsNullOrEmpty(_activity.StatusLabel))
            {
                actText = _activity.StatusLabel;
                if (_activity.State == AgentActivityState.Working) actCol = GreenActive;
                else if (_activity.State == AgentActivityState.DoneWaiting) actCol = IconRenderer.Lighten(company, 0.28f);
                else if (_activity.State == AgentActivityState.Idle) actCol = TextSecondary;
            }
            using (var ab = new SolidBrush(actCol))
            {
                g.DrawString(actText, _fontMicro, ab, pad + S(27), y + S(17));
            }
            y = hdrH + S(10);

            // Call-Focus Alert Pill
            if (HasCallBanner())
            {
                var cRect = new RectangleF(pad, y, innerW, S(21));
                using (var cp = IconRenderer.CreateRoundedRect(cRect, S(5)))
                using (var cbg = new SolidBrush(Color.FromArgb(38, 16, 22)))
                using (var cfg = new SolidBrush(RedMutedHover))
                using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                {
                    g.FillPath(cbg, cp);
                    g.DrawString(L.T("Call Auto-Mute: ", "Call-Auto-Mute: ") + string.Join(", ", _callFocus.ActiveCallApps), _fontMicro, cfg,
                        new RectangleF(cRect.X + S(7), cRect.Y, cRect.Width - S(14), cRect.Height), sf);
                }
                y += S(26);
            }

            // Quota windows — crisp Obsidian Hairline style (Label + bold % over clean 3.5px bar, omitting empty reset filler!)
            var wins = GetDisplayWindows();
            if (wins.Count > 0)
            {
                foreach (var win in wins)
                {
                    double rem = Math.Max(0, Math.Min(100, Math.Round(win.RemainingPercent)));
                    Color barCol = (rem <= 10.0) ? RedMuted : company;

                    string pctStr = string.Format("{0:0}%", rem);
                    using (var lblBr = new SolidBrush(TextSecondary))
                    using (var pctBr = new SolidBrush(rem <= 10.0 ? RedMutedHover : TextPrimary))
                    using (var sfL = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                    using (var sfR = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                    {
                        g.DrawString((win.Label ?? "QUOTA").ToUpperInvariant(), _fontLabel, lblBr, new RectangleF(pad, y, innerW * 0.65f, S(18)), sfL);
                        g.DrawString(pctStr, _fontBar, pctBr, new RectangleF(pad + innerW * 0.5f, y - S(1), innerW * 0.5f, S(20)), sfR);
                    }
                    y += S(21);

                    var barRect = new RectangleF(pad, y, innerW, S(3.5f));
                    using (var tp = IconRenderer.CreateRoundedRect(barRect, S(1.75f)))
                    using (var tb = new SolidBrush(TrackBg))
                    {
                        g.FillPath(tb, tp);
                    }
                    float fw = rem > 0 ? Math.Max(S(5), innerW * (float)(rem / 100.0)) : 0f;
                    if (fw > 0.5f)
                    {
                        using (var fp = IconRenderer.CreateRoundedRect(new RectangleF(barRect.X, barRect.Y, Math.Min(innerW, fw), barRect.Height), S(1.75f)))
                        using (var fb = new SolidBrush(barCol))
                        {
                            g.FillPath(fb, fp);
                        }
                    }

                    string resetCd = win.FormatResetCountdown();
                    if (!string.IsNullOrEmpty(resetCd))
                    {
                        y += S(8);
                        string resetClock = "";
                        if (win.ResetsAtUtc.HasValue && win.ResetsAtUtc.Value.Year > 2000)
                        {
                            var local = win.ResetsAtUtc.Value.Kind == DateTimeKind.Local
                                ? win.ResetsAtUtc.Value
                                : win.ResetsAtUtc.Value.ToLocalTime();
                            resetClock = local.ToString("HH:mm · dd.MM");
                        }

                        using (var rBr = new SolidBrush(TextMuted))
                        using (var sfL = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                        using (var sfR = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                        {
                            g.DrawString(resetCd, _fontMicro, rBr, new RectangleF(pad, y, innerW * 0.62f, S(15)), sfL);
                            if (!string.IsNullOrEmpty(resetClock))
                            {
                                g.DrawString(resetClock, _fontMicro, rBr, new RectangleF(pad + innerW * 0.55f, y, innerW * 0.45f, S(15)), sfR);
                            }
                        }
                        y += S(23);
                    }
                    else
                    {
                        y += S(15);
                    }
                }
            }
            else
            {
                string head = (_quota != null && !string.IsNullOrEmpty(_quota.Headline)) ? _quota.Headline : L.T("No live quota", "Keine Live-Quota");
                string foot = (_quota != null && !string.IsNullOrEmpty(_quota.Footnote)) ? _quota.Footnote : L.T("Right-click for Mixer & Setup", "Rechtsklick für Mixer & Setup");
                using (var hb = new SolidBrush(TextSecondary))
                using (var fb = new SolidBrush(TextMuted))
                using (var sf = new StringFormat { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                {
                    g.DrawString(head, _fontSub, hb, new RectangleF(pad, y + S(2), innerW, S(17)), sf);
                    g.DrawString(foot, _fontMicro, fb, new RectangleF(pad, y + S(21), innerW, S(16)), sf);
                }
                y += S(44);
            }

            // Honest stale/paused data notice (e.g. when Claude Desktop pauses background polling after 24h)
            if (HasStaleNotice())
            {
                var stRect = new RectangleF(pad, y, innerW, S(21));
                using (var sp = IconRenderer.CreateRoundedRect(stRect, S(5)))
                using (var sbg = new SolidBrush(Color.FromArgb(22, 22, 27)))
                using (var spen = new Pen(Color.FromArgb(44, 44, 52), 1f))
                using (var sfg = new SolidBrush(TextSecondary))
                using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                {
                    g.FillPath(sbg, sp);
                    g.DrawPath(spen, sp);
                    g.DrawString(_quota.Footnote, _fontMicro, sfg, new RectangleF(stRect.X + S(7), stRect.Y, stRect.Width - S(14), stRect.Height), sf);
                }
                y += S(26);
            }

            // Burn-Rate & Sparkline Block (uses THIS AI's OWN BRAND COLOR — zero muddy yellow, zero "Usage steady" noise when sparkline speaks for itself!)
            if (HasBurnBlock())
            {
                bool hasSpark = _burn.SparklinePoints != null && _burn.SparklinePoints.Count >= 2;
                bool showText = !string.IsNullOrEmpty(_burn.SummaryText) && (_burn.WillHitLimitBeforeReset || !hasSpark);
                if (showText)
                {
                    Color bCol = _burn.WillHitLimitBeforeReset ? IconRenderer.VividTint(company, 0.22f) : TextSecondary;
                    string cleanSummary = _burn.SummaryText.Trim();
                    if (cleanSummary.StartsWith("⚠")) cleanSummary = "▲ " + cleanSummary.Substring(1).Trim();
                    using (var bb = new SolidBrush(bCol))
                    using (var sf = new StringFormat { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                    {
                        g.DrawString(cleanSummary, _fontMicro, bb, new RectangleF(pad, y, innerW, S(16)), sf);
                    }
                    y += S(19);
                }

                if (hasSpark)
                {
                    if (!showText) y += S(4);
                    DrawSparkline(g, new RectangleF(pad, y, innerW, S(21)), _burn.SparklinePoints, company);
                    y += S(26);
                }
            }

            // Smart Recommender Tip
            if (HasRecBanner())
            {
                var rRect = new RectangleF(pad, y, innerW, S(21));
                using (var rp = IconRenderer.CreateRoundedRect(rRect, S(5)))
                using (var rbg = new SolidBrush(Color.FromArgb(18, 32, 26)))
                using (var rfg = new SolidBrush(Color.FromArgb(110, 231, 183)))
                using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                {
                    g.FillPath(rbg, rp);
                    g.DrawString(_recommendation.BannerText, _fontMicro, rfg, new RectangleF(rRect.X + S(7), rRect.Y, rRect.Width - S(14), rRect.Height), sf);
                }
                y += S(26);
            }

            // Bottom divider + source + quick hint
            using (var pen = new Pen(Divider, 1f))
            {
                g.DrawLine(pen, 0, y, Width, y);
            }
            y += S(8);

            string src = (_quota != null && !string.IsNullOrEmpty(_quota.SourceDetail))
                ? _quota.SourceDetail
                : ((_quota != null && !string.IsNullOrEmpty(_quota.SourceTag)) ? _quota.SourceTag : L.LocalTag);

            using (var sb = new SolidBrush(TextMuted))
            using (var sf = new StringFormat { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            {
                g.DrawString(src, _fontMicro, sb, new RectangleF(pad, y, innerW, S(15)), sf);
                g.DrawString(L.T("Icon: Mute · Blocks: Focus window", "Icon: Stumm · Blöcke: Fenster öffnen"), _fontMicro, sb, new RectangleF(pad, y + S(16), innerW, S(15)), sf);
            }
        }

        private void DrawSparkline(Graphics g, RectangleF rect, List<float> pts, Color color)
        {
            if (pts == null || pts.Count < 2) return;
            using (var bgP = IconRenderer.CreateRoundedRect(rect, S(4)))
            using (var bgB = new SolidBrush(Color.FromArgb(22, 22, 26)))
            {
                g.FillPath(bgB, bgP);
            }

            var coords = new PointF[pts.Count];
            float padX = S(3);
            float padY = S(3);
            float uw = Math.Max(4f, rect.Width - padX * 2);
            float uh = Math.Max(4f, rect.Height - padY * 2);

            for (int i = 0; i < pts.Count; i++)
            {
                float fx = (float)i / (pts.Count - 1);
                float fy = 1.0f - Math.Max(0f, Math.Min(1f, pts[i]));
                coords[i] = new PointF(rect.X + padX + fx * uw, rect.Y + padY + fy * uh);
            }

            using (var fillPath = new GraphicsPath())
            {
                fillPath.AddLines(coords);
                fillPath.AddLine(coords[coords.Length - 1].X, rect.Bottom - padY, coords[0].X, rect.Bottom - padY);
                fillPath.CloseFigure();
                using (var fillBr = new LinearGradientBrush(rect, Color.FromArgb(80, color), Color.FromArgb(5, color), LinearGradientMode.Vertical))
                {
                    g.FillPath(fillBr, fillPath);
                }
            }

            using (var pen = new Pen(color, S(1.4f)))
            {
                pen.LineJoin = LineJoin.Round;
                g.DrawLines(pen, coords);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_fontHeader != null) _fontHeader.Dispose();
                if (_fontLabel != null) _fontLabel.Dispose();
                if (_fontBar != null) _fontBar.Dispose();
                if (_fontSub != null) _fontSub.Dispose();
                if (_fontMicro != null) _fontMicro.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
