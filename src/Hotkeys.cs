using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BBMusicPlayer
{
    public sealed class HotkeyActionDef
    {
        public readonly string Id;
        public readonly string Label;
        public HotkeyActionDef(string id, string label) { Id = id; Label = label; }
    }

    /// <summary>
    /// System-wide hotkey manager supporting both keyboard keys and mouse buttons
    /// (Mouse4/XButton1, Mouse5/XButton2, Middle Click, Wheel Up/Down) with optional modifiers
    /// (Ctrl/Alt/Shift/Win). Uses WH_KEYBOARD_LL and WH_MOUSE_LL so bindings work globally even
    /// when the player is minimized or unfocused.
    /// </summary>
    public sealed class GlobalHotkeyManager : IDisposable
    {
        public static readonly HotkeyActionDef[] Actions =
        {
            new HotkeyActionDef("PlayPause", "Play / Pause"),
            new HotkeyActionDef("Stop", "Stop"),
            new HotkeyActionDef("Prev", "Previous Track"),
            new HotkeyActionDef("Next", "Next Track"),
            new HotkeyActionDef("VolUp", "Volume Up"),
            new HotkeyActionDef("VolDown", "Volume Down"),
            new HotkeyActionDef("Mute", "Mute / Unmute"),
            new HotkeyActionDef("SeekBack", "Seek Back 5s"),
            new HotkeyActionDef("SeekForward", "Seek Forward 5s"),
            new HotkeyActionDef("CycleOrder", "Cycle Playback Order"),
        };

        /// <summary>Unit tests set this to avoid installing OS-wide hooks.</summary>
        public static bool DisableInTests;

        private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x; public int y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private const int WH_KEYBOARD_LL = 13;
        private const int WH_MOUSE_LL = 14;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int WM_XBUTTONDOWN = 0x020B;
        private const int VK_SHIFT = 0x10;
        private const int VK_CONTROL = 0x11;
        private const int VK_MENU = 0x12;
        private const int VK_LWIN = 0x5B;
        private const int VK_RWIN = 0x5C;

        private readonly Control _invokeTarget;
        private readonly Action<string> _onAction;
        private readonly HookProc _kbProc;
        private readonly HookProc _msProc;
        private IntPtr _kbHook = IntPtr.Zero;
        private IntPtr _msHook = IntPtr.Zero;
        private List<HotkeyBinding> _bindings = new List<HotkeyBinding>();
        private volatile bool _enabled = true;
        private volatile bool _suspended;
        private bool _disposed;

        public bool Suspended
        {
            get { return _suspended; }
            set { _suspended = value; }
        }

        public GlobalHotkeyManager(Control invokeTarget, Action<string> onAction)
        {
            _invokeTarget = invokeTarget;
            _onAction = onAction;
            _kbProc = OnKeyboardHook;
            _msProc = OnMouseHook;
        }

        public void Configure(IList<HotkeyBinding> bindings, bool enabled)
        {
            var copy = new List<HotkeyBinding>();
            if (bindings != null)
            {
                foreach (var b in bindings)
                    if (b != null && b.IsBound) copy.Add(b.Clone());
            }
            _bindings = copy;
            _enabled = enabled;
            if (enabled && !DisableInTests) Install();
            else Uninstall();
        }

        private void Install()
        {
            if (_disposed || DisableInTests) return;
            IntPtr mod = IntPtr.Zero;
            try
            {
                using (var cur = Process.GetCurrentProcess())
                using (var m = cur.MainModule)
                    mod = GetModuleHandle(m != null ? m.ModuleName : null);
            }
            catch { }

            if (_kbHook == IntPtr.Zero)
                _kbHook = SetWindowsHookEx(WH_KEYBOARD_LL, _kbProc, mod, 0);
            if (_msHook == IntPtr.Zero)
                _msHook = SetWindowsHookEx(WH_MOUSE_LL, _msProc, mod, 0);
        }

        private void Uninstall()
        {
            if (_kbHook != IntPtr.Zero)
            {
                try { UnhookWindowsHookEx(_kbHook); } catch { }
                _kbHook = IntPtr.Zero;
            }
            if (_msHook != IntPtr.Zero)
            {
                try { UnhookWindowsHookEx(_msHook); } catch { }
                _msHook = IntPtr.Zero;
            }
        }

        private static bool IsDown(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

        private static bool ModifiersMatch(HotkeyBinding b)
        {
            bool ctrl = IsDown(VK_CONTROL);
            bool alt = IsDown(VK_MENU);
            bool shift = IsDown(VK_SHIFT);
            bool win = IsDown(VK_LWIN) || IsDown(VK_RWIN);
            return b.Ctrl == ctrl && b.Alt == alt && b.Shift == shift && b.Win == win;
        }

        private void Dispatch(string actionId)
        {
            if (_invokeTarget == null || _invokeTarget.IsDisposed || !_invokeTarget.IsHandleCreated) return;
            try { _invokeTarget.BeginInvoke(new Action(() => _onAction(actionId))); } catch { }
        }

        private IntPtr OnKeyboardHook(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0 && _enabled && !_suspended)
            {
                int msg = wParam.ToInt32();
                if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                {
                    var kb = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                    int vk = (int)kb.vkCode;
                    // Ignore bare modifier keys
                    if (vk != VK_CONTROL && vk != VK_MENU && vk != VK_SHIFT && vk != VK_LWIN && vk != VK_RWIN &&
                        vk != 0xA0 && vk != 0xA1 && vk != 0xA2 && vk != 0xA3 && vk != 0xA4 && vk != 0xA5)
                    {
                        var list = _bindings;
                        for (int i = 0; i < list.Count; i++)
                        {
                            var b = list[i];
                            if (string.IsNullOrEmpty(b.MouseButton) && b.KeyCode == vk && ModifiersMatch(b))
                            {
                                Dispatch(b.ActionId);
                                if (b.Suppress) return (IntPtr)1;
                                break;
                            }
                        }
                    }
                }
            }
            return CallNextHookEx(_kbHook, code, wParam, lParam);
        }

        private IntPtr OnMouseHook(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0 && _enabled && !_suspended)
            {
                int msg = wParam.ToInt32();
                string btn = null;
                if (msg == WM_XBUTTONDOWN)
                {
                    var ms = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                    int hi = (int)((ms.mouseData >> 16) & 0xFFFF);
                    btn = hi == 1 ? "XButton1" : (hi == 2 ? "XButton2" : null);
                }
                else if (msg == WM_MBUTTONDOWN)
                {
                    btn = "Middle";
                }
                else if (msg == WM_MOUSEWHEEL)
                {
                    var ms = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                    short delta = (short)((ms.mouseData >> 16) & 0xFFFF);
                    btn = delta > 0 ? "WheelUp" : (delta < 0 ? "WheelDown" : null);
                }

                if (btn != null)
                {
                    var list = _bindings;
                    for (int i = 0; i < list.Count; i++)
                    {
                        var b = list[i];
                        if (string.Equals(b.MouseButton, btn, StringComparison.Ordinal) && ModifiersMatch(b))
                        {
                            Dispatch(b.ActionId);
                            if (b.Suppress) return (IntPtr)1;
                            break;
                        }
                    }
                }
            }
            return CallNextHookEx(_msHook, code, wParam, lParam);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Uninstall();
        }
    }
}
