using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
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
    /// (Ctrl/Alt/Shift/Win). Runs WH_KEYBOARD_LL and WH_MOUSE_LL on a dedicated lightweight
    /// message-pump thread so UI-thread work (file I/O, dialogs, handle recreation) can never
    /// cause Windows to time out and drop the hooks. Also switches tracks when clicking Mouse
    /// Back (XButton1) or Forward (XButton2) or pressing BrowserBack/BrowserForward while
    /// hovering over any part of the main window, even when global hotkeys are disabled or
    /// those buttons are unbound.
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

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public POINT pt;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);
        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")]
        private static extern bool GetPhysicalCursorPos(out POINT lpPoint);
        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPhysicalPoint(POINT point);
        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(POINT point);
        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
        [DllImport("user32.dll")]
        private static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

        private const int WH_KEYBOARD_LL = 13;
        private const int WH_MOUSE_LL = 14;
        private const int WM_QUIT = 0x0012;
        private const uint WM_SYNC_HOOKS = 0x8001; // WM_APP + 1
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_MOUSEMOVE = 0x0200;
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
        internal const int VK_BROWSER_BACK = 0xA6;
        internal const int VK_BROWSER_FORWARD = 0xA7;

        private readonly Control _invokeTarget;
        private readonly Action<string> _onAction;
        private readonly HookProc _kbProc;
        private readonly HookProc _msProc;
        private readonly object _hookLock = new object();
        private readonly ManualResetEvent _hookReady = new ManualResetEvent(false);
        private Thread _hookThread;
        private uint _hookThreadId;
        private IntPtr _kbHook = IntPtr.Zero;
        private IntPtr _msHook = IntPtr.Zero;
        private long _targetHwnd;
        private List<HotkeyBinding> _bindings = new List<HotkeyBinding>();
        private volatile bool _enabled = true;
        private volatile bool _hoverMouseNavEnabled = true;
        private volatile bool _wantKbHook;
        private volatile bool _wantMsHook;
        private volatile bool _suspended;
        private bool _suppressX1Up;
        private bool _suppressX2Up;
        private volatile bool _disposed;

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
                _wantMsHook = _enabled || _hoverMouseNavEnabled;
                if (!DisableInTests && !_disposed)
                    RequestHookSync();
            }
        }

        internal uint HookThreadIdForTest { get { return _hookThreadId; } }
        internal bool HasMouseHookForTest { get { return _msHook != IntPtr.Zero; } }

        public GlobalHotkeyManager(Control invokeTarget, Action<string> onAction)
        {
            _invokeTarget = invokeTarget;
            _onAction = onAction;
            _kbProc = OnKeyboardHook;
            _msProc = OnMouseHook;
            if (_invokeTarget != null)
            {
                _invokeTarget.HandleCreated += OnTargetHandleCreated;
                _invokeTarget.HandleDestroyed += OnTargetHandleDestroyed;
                RefreshTargetHandle();
            }
        }

        private void OnTargetHandleCreated(object sender, EventArgs e) { RefreshTargetHandle(); }
        private void OnTargetHandleDestroyed(object sender, EventArgs e) { Interlocked.Exchange(ref _targetHwnd, 0); }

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
            _wantKbHook = enabled;
            _wantMsHook = enabled || _hoverMouseNavEnabled;
            RefreshTargetHandle();
            if (!DisableInTests && !_disposed)
                RequestHookSync();
        }

        public bool HasUnmodifiedGlobalMouseBinding(string mouseButton)
        {
            if (!_enabled || string.IsNullOrEmpty(mouseButton)) return false;
            var list = _bindings;
            for (int i = 0; i < list.Count; i++)
            {
                var b = list[i];
                if (!b.Ctrl && !b.Alt && !b.Shift && !b.Win &&
                    string.Equals(b.MouseButton, mouseButton, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        public bool HasUnmodifiedGlobalKeyBinding(int vk)
        {
            if (!_enabled || vk == 0) return false;
            var list = _bindings;
            for (int i = 0; i < list.Count; i++)
            {
                var b = list[i];
                if (string.IsNullOrEmpty(b.MouseButton) &&
                    !b.Ctrl && !b.Alt && !b.Shift && !b.Win && b.KeyCode == vk)
                    return true;
            }
            return false;
        }

        private void RefreshTargetHandle()
        {
            IntPtr h = (_invokeTarget != null && !_invokeTarget.IsDisposed && _invokeTarget.IsHandleCreated)
                ? _invokeTarget.Handle
                : IntPtr.Zero;
            Interlocked.Exchange(ref _targetHwnd, h.ToInt64());
        }

        private IntPtr GetTargetHandle()
        {
            return new IntPtr(Interlocked.Read(ref _targetHwnd));
        }

        private void RequestHookSync()
        {
            uint tid;
            bool needStart = false;
            lock (_hookLock)
            {
                if (_disposed) return;
                if (_hookThread == null)
                {
                    if (!_wantKbHook && !_wantMsHook) return;
                    _hookReady.Reset();
                    _hookThread = new Thread(HookThreadMain)
                    {
                        IsBackground = true,
                        Name = "BBMusicPlayer.InputHooks",
                    };
                    _hookThread.Start();
                    needStart = true;
                }
                tid = _hookThreadId;
            }
            if (needStart)
            {
                _hookReady.WaitOne(2000);
                lock (_hookLock) { tid = _hookThreadId; }
            }
            if (tid != 0)
                PostThreadMessage(tid, WM_SYNC_HOOKS, IntPtr.Zero, IntPtr.Zero);
        }

        private void HookThreadMain()
        {
            MSG msg;
            // Force Windows to create the thread message queue before signaling ready.
            PeekMessage(out msg, IntPtr.Zero, 0, 0, 0);
            lock (_hookLock) { _hookThreadId = GetCurrentThreadId(); }
            SyncHooksOnHookThread();
            _hookReady.Set();

            try
            {
                while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
                {
                    if (msg.message == WM_SYNC_HOOKS)
                        SyncHooksOnHookThread();
                }
            }
            finally
            {
                UninstallKeyboardHook();
                UninstallMouseHook();
                lock (_hookLock)
                {
                    _hookThreadId = 0;
                    _hookThread = null;
                }
            }
        }

        private void SyncHooksOnHookThread()
        {
            if (_disposed || DisableInTests)
            {
                UninstallKeyboardHook();
                UninstallMouseHook();
                return;
            }
            if (_wantKbHook) InstallKeyboardHook();
            else UninstallKeyboardHook();

            if (_wantMsHook) InstallMouseHook();
            else UninstallMouseHook();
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
            IntPtr target = GetTargetHandle();
            if (target == IntPtr.Zero || !IsWindowVisible(target) || IsIconic(target) || !IsWindowEnabled(target))
                return false;
            var pt = new POINT { x = x, y = y };
            IntPtr hit = WindowFromPhysicalPoint(pt);
            if (hit == IntPtr.Zero) hit = WindowFromPoint(pt);
            if (hit == IntPtr.Zero) return false;
            return hit == target || GetAncestor(hit, GA_ROOT) == target;
        }

        private bool IsCursorOverTarget()
        {
            POINT pt;
            return GetPhysicalCursorPos(out pt) && IsPointOverTarget(pt.x, pt.y);
        }

        private void Dispatch(string actionId)
        {
            if (_invokeTarget == null || _invokeTarget.IsDisposed || GetTargetHandle() == IntPtr.Zero) return;
            try { _invokeTarget.BeginInvoke(new Action(() => _onAction(actionId))); } catch { }
        }

        internal string ProcessKeyMessage(
            int vk,
            Func<bool> isOverTarget,
            Func<int, bool> isKeyDown,
            out bool suppress)
        {
            suppress = false;
            if (_suspended) return null;

            // Ignore bare modifier keys
            if (vk == VK_CONTROL || vk == VK_MENU || vk == VK_SHIFT || vk == VK_LWIN || vk == VK_RWIN ||
                vk == 0xA0 || vk == 0xA1 || vk == 0xA2 || vk == 0xA3 || vk == 0xA4 || vk == 0xA5)
                return null;

            bool matchedGlobal = false;
            if (_enabled)
            {
                var list = _bindings;
                for (int i = 0; i < list.Count; i++)
                {
                    var b = list[i];
                    if (string.IsNullOrEmpty(b.MouseButton) && b.KeyCode == vk && ModifiersMatch(b, isKeyDown))
                    {
                        matchedGlobal = true;
                        suppress = b.Suppress;
                        return b.ActionId;
                    }
                }
            }

            if (!matchedGlobal && _hoverMouseNavEnabled &&
                (vk == VK_BROWSER_BACK || vk == VK_BROWSER_FORWARD) &&
                !HasAnyModifier(isKeyDown) && isOverTarget != null && isOverTarget())
            {
                suppress = true;
                return vk == VK_BROWSER_BACK ? "Prev" : "Next";
            }

            return null;
        }

        private IntPtr OnKeyboardHook(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0 && !_suspended && (_enabled || _hoverMouseNavEnabled))
            {
                int msg = wParam.ToInt32();
                if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                {
                    var kb = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                    bool suppress;
                    string action = ProcessKeyMessage((int)kb.vkCode, IsCursorOverTarget, IsDown, out suppress);
                    if (action != null) Dispatch(action);
                    if (suppress) return (IntPtr)1;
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
                if (msg == WM_MOUSEMOVE)
                    return CallNextHookEx(_msHook, code, wParam, lParam);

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
            _wantKbHook = false;
            _wantMsHook = false;
            Interlocked.Exchange(ref _targetHwnd, 0);

            if (_invokeTarget != null)
            {
                _invokeTarget.HandleCreated -= OnTargetHandleCreated;
                _invokeTarget.HandleDestroyed -= OnTargetHandleDestroyed;
            }

            uint tid;
            Thread thread;
            lock (_hookLock)
            {
                tid = _hookThreadId;
                thread = _hookThread;
            }
            if (tid != 0)
                PostThreadMessage(tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            if (thread != null && thread != Thread.CurrentThread)
                thread.Join(1000);
            try { _hookReady.Close(); } catch { }
        }
    }
}
