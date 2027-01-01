using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AIOverseer
{
    public class HotkeyManager : IDisposable
    {
        private const int WM_HOTKEY = 0x0312;
        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_SHIFT = 0x0004;
        private const uint MOD_WIN = 0x0008;
        private const uint MOD_NOREPEAT = 0x4000;
        private const int HOTKEY_ID_MUTE_ALL = 0xA101;
        private static readonly IntPtr HWND_MESSAGE = new IntPtr(-3);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private readonly HotkeyMessageWindow _window;
        private IntPtr _registeredHwnd = IntPtr.Zero;
        private bool _registered;
        private bool _disposed;

        public event Action MuteAllTriggered;
        public string ActiveSpec { get; private set; }
        public int LastWin32Error { get; private set; }

        public HotkeyManager()
        {
            ActiveSpec = "";
            _window = new HotkeyMessageWindow(this);
        }

        public bool Register(string spec)
        {
            if (_disposed) return false;
            LastWin32Error = 0;

            if (string.IsNullOrWhiteSpace(spec) || string.Equals(spec.Trim(), "Aus", StringComparison.OrdinalIgnoreCase))
            {
                Unregister();
                return true;
            }

            uint mods;
            Keys key;
            if (!TryParseSpec(spec, out mods, out key))
            {
                // Do not wipe previous valid hotkey when parsing invalid spec
                return false;
            }

            if (_window == null || _window.Handle == IntPtr.Zero)
            {
                return false;
            }

            string prevSpec = ActiveSpec;
            Unregister();

            IntPtr hwnd = _window.Handle;
            if (RegisterHotKey(hwnd, HOTKEY_ID_MUTE_ALL, mods | MOD_NOREPEAT, (uint)key))
            {
                _registered = true;
                _registeredHwnd = hwnd;
                ActiveSpec = spec.Trim();
                return true;
            }

            LastWin32Error = Marshal.GetLastWin32Error();

            // Restore previous working hotkey if replacement failed
            if (!string.IsNullOrEmpty(prevSpec) && !string.Equals(prevSpec, spec.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                uint prevMods;
                Keys prevKey;
                if (TryParseSpec(prevSpec, out prevMods, out prevKey) &&
                    RegisterHotKey(hwnd, HOTKEY_ID_MUTE_ALL, prevMods | MOD_NOREPEAT, (uint)prevKey))
                {
                    _registered = true;
                    _registeredHwnd = hwnd;
                    ActiveSpec = prevSpec;
                }
            }

            return false;
        }

        public void Unregister()
        {
            if (_registered && _registeredHwnd != IntPtr.Zero)
            {
                try
                {
                    UnregisterHotKey(_registeredHwnd, HOTKEY_ID_MUTE_ALL);
                }
                catch
                {
                }
                _registered = false;
                _registeredHwnd = IntPtr.Zero;
            }
            ActiveSpec = "";
        }

        public static bool TryParseSpec(string spec, out uint modifiers, out Keys key)
        {
            modifiers = 0;
            key = Keys.None;
            if (string.IsNullOrWhiteSpace(spec)) return false;
            if (spec.IndexOf(',') >= 0) return false;

            var parts = spec.Split(new char[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            int keyCount = 0;

            foreach (var raw in parts)
            {
                string p = raw.Trim();
                if (string.IsNullOrEmpty(p)) return false;

                if (string.Equals(p, "Ctrl", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p, "Control", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= MOD_CONTROL;
                }
                else if (string.Equals(p, "Alt", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= MOD_ALT;
                }
                else if (string.Equals(p, "Shift", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= MOD_SHIFT;
                }
                else if (string.Equals(p, "Win", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= MOD_WIN;
                }
                else
                {
                    keyCount++;
                    if (keyCount > 1) return false;

                    // Map single digit "0"-"9" to Keys.D0..D9 rather than numeric enum value (1 = LButton!)
                    if (p.Length == 1 && p[0] >= '0' && p[0] <= '9')
                    {
                        key = (Keys)((int)Keys.D0 + (p[0] - '0'));
                        continue;
                    }

                    // Reject raw numeric strings (e.g. "12345", "-1")
                    int dummyNum;
                    if (int.TryParse(p, out dummyNum)) return false;

                    Keys parsed;
                    if (!Enum.TryParse<Keys>(p, true, out parsed)) return false;
                    if (!Enum.IsDefined(typeof(Keys), parsed)) return false;

                    int vk = (int)(parsed & Keys.KeyCode);
                    if ((int)parsed != vk) return false;
                    if (!IsValidHotkeyVk(vk)) return false;

                    key = parsed;
                }
            }

            return keyCount == 1 && key != Keys.None && modifiers != 0;
        }

        private static bool IsValidHotkeyVk(int vk)
        {
            if (vk < 0x08 || vk > 0xFE) return false;
            // Exclude mouse buttons (0x01..0x06) and modifier keys (Shift/Ctrl/Alt/Win)
            if (vk == 0x10 || vk == 0x11 || vk == 0x12) return false;
            if (vk == 0x5B || vk == 0x5C) return false;
            if (vk >= 0xA0 && vk <= 0xA5) return false;
            return true;
        }

        private void OnHotKey(long id)
        {
            if (id == HOTKEY_ID_MUTE_ALL)
            {
                var h = MuteAllTriggered;
                if (h != null) h();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Unregister();
            if (_window != null)
            {
                _window.DestroyHandle();
            }
        }

        private class HotkeyMessageWindow : NativeWindow
        {
            private readonly HotkeyManager _owner;

            public HotkeyMessageWindow(HotkeyManager owner)
            {
                _owner = owner;
                var cp = new CreateParams();
                cp.Parent = HWND_MESSAGE;
                CreateHandle(cp);
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_HOTKEY)
                {
                    _owner.OnHotKey(m.WParam.ToInt64());
                }
                base.WndProc(ref m);
            }
        }
    }
}
