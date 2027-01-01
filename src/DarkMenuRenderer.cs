using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AIOverseer
{
    public class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        private static readonly Color BgMenu = Color.FromArgb(16, 16, 19);
        private static readonly Color BgHover = Color.FromArgb(30, 30, 36);
        private static readonly Color BorderCol = Color.FromArgb(38, 38, 46);
        private static readonly Color TextLight = Color.FromArgb(250, 250, 250);
        private static readonly Color TextDim = Color.FromArgb(148, 148, 158);
        private static readonly Color AccentCheck = Color.FromArgb(251, 113, 133);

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
            e.TextFormat = (e.TextFormat & ~TextFormatFlags.HidePrefix) | TextFormatFlags.NoPrefix;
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

    /// <summary>
    /// Ensures a ContextMenuStrip opened from a WS_EX_NOACTIVATE taskbar overlay behaves like a true modal
    /// Windows context menu: clicking anywhere outside the menu swallows the click (preventing accidental clicks
    /// on underlying windows) and immediately dismisses the menu. Hook is ONLY installed while the menu is visible.
    /// </summary>
    public sealed class ContextMenuModalGuard : IDisposable
    {
        private const int WH_MOUSE_LL = 14;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_MBUTTONUP = 0x0208;
        private const int WM_XBUTTONDOWN = 0x020B;
        private const int WM_XBUTTONUP = 0x020C;

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        private readonly ContextMenuStrip _menu;
        private readonly LowLevelMouseProc _proc;
        private readonly Timer _releaseTimer;
        private IntPtr _hook = IntPtr.Zero;
        private int _swallowUpMsg;
        private int _swallowUpTick;
        private bool _disposed;

        private ContextMenuModalGuard(ContextMenuStrip menu)
        {
            _menu = menu;
            _proc = HookCallback;
            _releaseTimer = new Timer { Interval = 650 };
            _releaseTimer.Tick += delegate
            {
                _releaseTimer.Stop();
                _swallowUpMsg = 0;
                if (_menu == null || _menu.IsDisposed || !_menu.Visible)
                {
                    UninstallHook();
                }
            };

            _menu.Opened += OnMenuOpened;
            _menu.Closed += OnMenuClosed;
            _menu.Disposed += OnMenuDisposed;
        }

        public static ContextMenuModalGuard Attach(ContextMenuStrip menu)
        {
            if (menu == null) return null;
            return new ContextMenuModalGuard(menu);
        }

        private void OnMenuOpened(object sender, EventArgs e)
        {
            if (_disposed) return;
            _swallowUpMsg = 0;
            _releaseTimer.Stop();
            InstallHook();
            try
            {
                if (_menu != null && !_menu.IsDisposed && _menu.IsHandleCreated)
                {
                    SetForegroundWindow(_menu.Handle);
                }
            }
            catch { }
        }

        private void OnMenuClosed(object sender, ToolStripDropDownClosedEventArgs e)
        {
            if (_disposed) return;
            if (_swallowUpMsg != 0)
            {
                // Keep hook alive briefly just to swallow the matching WM_*BUTTONUP of the dismissed click
                _releaseTimer.Stop();
                _releaseTimer.Start();
            }
            else
            {
                UninstallHook();
            }
        }

        private void OnMenuDisposed(object sender, EventArgs e)
        {
            Dispose();
        }

        private void InstallHook()
        {
            if (_hook != IntPtr.Zero || _disposed) return;
            try
            {
                _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
            }
            catch
            {
                _hook = IntPtr.Zero;
            }
        }

        private void UninstallHook()
        {
            IntPtr h = _hook;
            _hook = IntPtr.Zero;
            if (h != IntPtr.Zero)
            {
                try { UnhookWindowsHookEx(h); } catch { }
            }
        }

        private static bool IsPointInDropDownTree(ToolStripDropDown dd, Point pt)
        {
            if (dd == null || dd.IsDisposed || !dd.Visible) return false;
            if (dd.Bounds.Contains(pt)) return true;
            foreach (ToolStripItem item in dd.Items)
            {
                var ddi = item as ToolStripDropDownItem;
                if (ddi != null && ddi.HasDropDownItems && ddi.DropDown != null && ddi.DropDown.Visible)
                {
                    if (IsPointInDropDownTree(ddi.DropDown, pt)) return true;
                }
            }
            return false;
        }

        private static int GetMatchingButtonUp(int downMsg)
        {
            switch (downMsg)
            {
                case WM_LBUTTONDOWN: return WM_LBUTTONUP;
                case WM_RBUTTONDOWN: return WM_RBUTTONUP;
                case WM_MBUTTONDOWN: return WM_MBUTTONUP;
                case WM_XBUTTONDOWN: return WM_XBUTTONUP;
                default: return 0;
            }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && !_disposed)
            {
                int msg = wParam.ToInt32();

                if (_swallowUpMsg != 0)
                {
                    if (msg == _swallowUpMsg)
                    {
                        _swallowUpMsg = 0;
                        UninstallHook();
                        return new IntPtr(1);
                    }
                    if (unchecked(Environment.TickCount - _swallowUpTick) > 650)
                    {
                        _swallowUpMsg = 0;
                        if (_menu == null || _menu.IsDisposed || !_menu.Visible)
                        {
                            UninstallHook();
                        }
                    }
                }
                else if (_menu != null && !_menu.IsDisposed && _menu.Visible)
                {
                    int matchUp = GetMatchingButtonUp(msg);
                    if (matchUp != 0)
                    {
                        var info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                        var pt = new Point(info.pt.x, info.pt.y);
                        if (!IsPointInDropDownTree(_menu, pt))
                        {
                            _swallowUpMsg = matchUp;
                            _swallowUpTick = Environment.TickCount;
                            try
                            {
                                _menu.BeginInvoke((Action)delegate
                                {
                                    if (!_disposed && _menu != null && !_menu.IsDisposed && _menu.Visible)
                                    {
                                        _menu.Close(ToolStripDropDownCloseReason.AppClicked);
                                    }
                                });
                            }
                            catch
                            {
                                _swallowUpMsg = 0;
                                UninstallHook();
                            }
                            return new IntPtr(1);
                        }
                    }
                }
            }
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _swallowUpMsg = 0;
            UninstallHook();
            try
            {
                if (_releaseTimer != null)
                {
                    _releaseTimer.Stop();
                    _releaseTimer.Dispose();
                }
            }
            catch { }
            try
            {
                if (_menu != null)
                {
                    _menu.Opened -= OnMenuOpened;
                    _menu.Closed -= OnMenuClosed;
                    _menu.Disposed -= OnMenuDisposed;
                }
            }
            catch { }
        }
    }
}
