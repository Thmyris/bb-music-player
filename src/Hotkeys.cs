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
    /// when the player is minimized or unfocused. Also switches tracks when clicking Mouse Back
    /// (XButton1) or Forward (XButton2) while hovering over any part of the main window, even
    /// when global hotkeys are disabled or those buttons are unbound.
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
        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPhysicalPoint(POINT point);
        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        private const int WH_KEYBOARD_LL = 13;
        private const int WH_MOUSE_LL = 14;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;
        internal const int WM_MBUTTONDOWN = 0x0207;
        internal const int WM_MOUSEWHEEL = 0x020A;
        internal const int WM_XBUTTONDOWN = 0x020B;
        internal const int WM_XBUTTONUP = 0x020C;
        private const uint GA_ROOT = 2;
        internal const int VK_SHIFT = 0x10;
        internal const int VK_CONTROL = 0x11;
        internal const int VK_MENU = 0x12;
        internal const int VK_LWIN = 0x5B;
        internal const int VK_RWIN = 0x5C;

        private readonly Control _invokeTarget;
        private readonly Action<string> _onAction;
        private readonly HookProc _kbProc;
        private readonly HookProc _msProc;
        private IntPtr _kbHook = IntPtr.Zero;
        private IntPtr _msHook = IntPtr.Zero;
        private IntPtr _targetHandle = IntPtr.Zero;
        private List<HotkeyBinding> _bindings = new List<HotkeyBinding>();
        private volatile bool _enabled = true;
        private volatile bool _hoverMouseNavEnabled = true;
        private volatile bool _suspended;
        private bool _suppressX1Up;
        private bool _suppressX2Up;
        private bool _disposed;

        public bool Suspended
        {
            get { return _suspended; }
            set { _suspended = value; }
        }

        public bool HoverMouseNavEnabled
        {
            get { return _hoverMouseNavEnabled; }
            set
            {
                _hoverMouseNavEnabled = value;
                if (!DisableInTests && !_disposed)
                {
                    if (_enabled || _hoverMouseNavEnabled) InstallMouseHook();
                    else UninstallMouseHook();
                }
            }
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
            RefreshTargetHandle();
            if (!DisableInTests && !_disposed)
            {
                if (enabled) InstallKeyboardHook();
                else UninstallKeyboardHook();

                if (enabled || _hoverMouseNavEnabled) InstallMouseHook();
                else UninstallMouseHook();
            }
        }

        private void RefreshTargetHandle()
        {
            if (_invokeTarget != null && !_invokeTarget.IsDisposed && _invokeTarget.IsHandleCreated)
                _targetHandle = _invokeTarget.Handle;
            else
                _targetHandle = IntPtr.Zero;
        }

        private static IntPtr CurrentModuleHandle()
        {
            try
            {
                using (var cur = Process.GetCurrentProcess())
                using (var m = cur.MainModule)
                    return GetModuleHandle(m != null ? m.ModuleName : null);
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        private void InstallKeyboardHook()
        {
            if (_disposed || DisableInTests || _kbHook != IntPtr.Zero) return;
            _kbHook = SetWindowsHookEx(WH_KEYBOARD_LL, _kbProc, CurrentModuleHandle(), 0);
        }

        private void InstallMouseHook()
        {
            if (_disposed || DisableInTests || _msHook != IntPtr.Zero) return;
            _msHook = SetWindowsHookEx(WH_MOUSE_LL, _msProc, CurrentModuleHandle(), 0);
        }

        private void UninstallKeyboardHook()
        {
            if (_kbHook != IntPtr.Zero)
            {
                try { UnhookWindowsHookEx(_kbHook); } catch { }
                _kbHook = IntPtr.Zero;
            }
        }

        private void UninstallMouseHook()
        {
            if (_msHook != IntPtr.Zero)
            {
                try { UnhookWindowsHookEx(_msHook); } catch { }
                _msHook = IntPtr.Zero;
            }
            _suppressX1Up = false;
            _suppressX2Up = false;
        }

        private static bool IsDown(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

        private static bool ModifiersMatch(HotkeyBinding b, Func<int, bool> isKeyDown)
        {
            bool ctrl = isKeyDown(VK_CONTROL);
            bool alt = isKeyDown(VK_MENU);
            bool shift = isKeyDown(VK_SHIFT);
            bool win = isKeyDown(VK_LWIN) || isKeyDown(VK_RWIN);
            return b.Ctrl == ctrl && b.Alt == alt && b.Shift == shift && b.Win == win;
        }

        private static bool HasAnyModifier(Func<int, bool> isKeyDown)
        {
            return isKeyDown(VK_CONTROL) || isKeyDown(VK_MENU) || isKeyDown(VK_SHIFT) ||
                   isKeyDown(VK_LWIN) || isKeyDown(VK_RWIN);
        }

        private bool IsPointOverTarget(int x, int y)
        {
            IntPtr target = _targetHandle;
            if (target == IntPtr.Zero || !IsWindowVisible(target)) return false;
            IntPtr hit = WindowFromPhysicalPoint(new POINT { x = x, y = y });
            if (hit == IntPtr.Zero) return false;
            return hit == target || GetAncestor(hit, GA_ROOT) == target;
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
                            if (string.IsNullOrEmpty(b.MouseButton) && b.KeyCode == vk && ModifiersMatch(b, IsDown))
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

        internal string ProcessMouseMessage(
            int msg,
            uint mouseData,
            int x,
            int y,
            Func<int, int, bool> isOverTarget,
            Func<int, bool> isKeyDown,
            out bool suppress)
        {
            suppress = false;
            if (msg == WM_XBUTTONUP)
            {
                int upBtn = (int)((mouseData >> 16) & 0xFFFF);
                if (upBtn == 1 && _suppressX1Up) { _suppressX1Up = false; suppress = true; }
                else if (upBtn == 2 && _suppressX2Up) { _suppressX2Up = false; suppress = true; }
                return null;
            }

            if (_suspended) return null;

            string btn = null;
            int xBtn = 0;
            if (msg == WM_XBUTTONDOWN)
            {
                xBtn = (int)((mouseData >> 16) & 0xFFFF);
                btn = xBtn == 1 ? "XButton1" : (xBtn == 2 ? "XButton2" : null);
            }
            else if (msg == WM_MBUTTONDOWN)
            {
                btn = "Middle";
            }
            else if (msg == WM_MOUSEWHEEL)
            {
                short delta = (short)((mouseData >> 16) & 0xFFFF);
                btn = delta > 0 ? "WheelUp" : (delta < 0 ? "WheelDown" : null);
            }

            if (btn == null) return null;

            bool matchedGlobal = false;
            if (_enabled)
            {
                var list = _bindings;
                for (int i = 0; i < list.Count; i++)
                {
                    var b = list[i];
                    if (string.Equals(b.MouseButton, btn, StringComparison.Ordinal) && ModifiersMatch(b, isKeyDown))
                    {
                        matchedGlobal = true;
                        if (b.Suppress)
                        {
                            suppress = true;
                            if (xBtn == 1) _suppressX1Up = true;
                            else if (xBtn == 2) _suppressX2Up = true;
                        }
                        return b.ActionId;
                    }
                }
            }

            if (!matchedGlobal && xBtn != 0 && _hoverMouseNavEnabled &&
                !HasAnyModifier(isKeyDown) && isOverTarget != null && isOverTarget(x, y))
            {
                suppress = true;
                if (xBtn == 1) _suppressX1Up = true;
                else if (xBtn == 2) _suppressX2Up = true;
                return xBtn == 1 ? "Prev" : "Next";
            }

            return null;
        }

        private IntPtr OnMouseHook(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg == WM_XBUTTONUP)
                {
                    if (_suppressX1Up || _suppressX2Up)
                    {
                        var ms = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                        bool suppress;
                        ProcessMouseMessage(msg, ms.mouseData, ms.pt.x, ms.pt.y, IsPointOverTarget, IsDown, out suppress);
                        if (suppress) return (IntPtr)1;
                    }
                }
                else if (!_suspended && (msg == WM_XBUTTONDOWN || (_enabled && (msg == WM_MBUTTONDOWN || msg == WM_MOUSEWHEEL))))
                {
                    var ms = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                    bool suppress;
                    string action = ProcessMouseMessage(msg, ms.mouseData, ms.pt.x, ms.pt.y, IsPointOverTarget, IsDown, out suppress);
                    if (action != null) Dispatch(action);
                    if (suppress) return (IntPtr)1;
                }
            }
            return CallNextHookEx(_msHook, code, wParam, lParam);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _targetHandle = IntPtr.Zero;
            UninstallKeyboardHook();
            UninstallMouseHook();
        }
    }
}
