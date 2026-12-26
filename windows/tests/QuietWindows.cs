// Keeps every window a C# test process creates invisible (alpha 0) and unable to take the
// foreground or keyboard focus from the user, logs any accidental foreground change to this
// process, and captures bitmaps of hidden windows with PrintWindow.
//
// Copy unchanged into <app>\tests\QuietWindows.cs and call QuietWindows.Install() at the start
// of Main() before creating any Form or Control. Set BARKBARK_SHOW_TESTS=1 only when watching on
// a non-primary monitor.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

static class QuietWindows
{
    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int obj, int child, uint thread, uint time);

    [StructLayout(LayoutKind.Sequential)]
    struct CREATESTRUCT
    {
        public IntPtr lpCreateParams, hInstance, hMenu, hwndParent;
        public int cy, cx, y, x, style;
        public IntPtr lpszName, lpszClass;
        public int dwExStyle;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CWPSTRUCT
    {
        public IntPtr lParam, wParam;
        public uint message;
        public IntPtr hwnd;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    const int WH_CALLWNDPROC = 4, WH_CBT = 5;
    const int HCBT_CREATEWND = 3, HCBT_ACTIVATE = 5;
    const uint WM_SHOWWINDOW = 0x0018;
    const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
    const int WS_CHILD = 0x40000000;
    const int WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x00000080,
              WS_EX_LAYERED = 0x00080000, WS_EX_TRANSPARENT = 0x00000020;
    const uint LWA_ALPHA = 0x2;
    const uint EVENT_SYSTEM_FOREGROUND = 3;
    const uint PW_RENDERFULLCONTENT = 0x00000002;

    static HookProc cbtProc, cwpProc;
    static WinEventProc fgProc;
    static IntPtr cbtHook, cwpHook, fgHook;
    static int selfPid;
    static bool showTests;

    public static int RefusedActivations;
    public static int ForegroundHits;
    public static readonly List<string> ForegroundLog = new List<string>();

    public static void Install()
    {
        if (cbtHook != IntPtr.Zero) return;
        selfPid = Process.GetCurrentProcess().Id;
        showTests = Environment.GetEnvironmentVariable("BARKBARK_SHOW_TESTS") == "1";
        uint tid = GetCurrentThreadId();
        cbtProc = OnCbt;
        cbtHook = SetWindowsHookEx(WH_CBT, cbtProc, IntPtr.Zero, tid);
        if (cbtHook == IntPtr.Zero)
            throw new InvalidOperationException("CBT hook failed");
        cwpProc = OnCallWndProc;
        cwpHook = SetWindowsHookEx(WH_CALLWNDPROC, cwpProc, IntPtr.Zero, tid);
        fgProc = OnForeground;
        fgHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, fgProc, 0, 0, 0);
    }

    public static void Uninstall()
    {
        if (cbtHook != IntPtr.Zero) { UnhookWindowsHookEx(cbtHook); cbtHook = IntPtr.Zero; }
        if (cwpHook != IntPtr.Zero) { UnhookWindowsHookEx(cwpHook); cwpHook = IntPtr.Zero; }
        if (fgHook != IntPtr.Zero) { UnhookWinEvent(fgHook); fgHook = IntPtr.Zero; }
    }

    static Point ParkPosition()
    {
        foreach (Screen s in Screen.AllScreens)
            if (!s.Primary) return new Point(s.WorkingArea.Left + 60, s.WorkingArea.Top + 60);
        return new Point(SystemInformation.VirtualScreen.Right + 200, 0);
    }

    static IntPtr OnCbt(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code == HCBT_CREATEWND)
        {
            IntPtr pcs = Marshal.ReadIntPtr(lParam);
            CREATESTRUCT cs = (CREATESTRUCT)Marshal.PtrToStructure(pcs, typeof(CREATESTRUCT));
            if ((cs.style & WS_CHILD) == 0)
            {
                cs.dwExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
                if (!showTests)
                    cs.dwExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT;
                Point park = ParkPosition();
                cs.x = park.X;
                cs.y = park.Y;
                Marshal.StructureToPtr(cs, pcs, false);
            }
        }
        else if (code == HCBT_ACTIVATE)
        {
            RefusedActivations++;
            return new IntPtr(1);
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    static IntPtr OnCallWndProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && !showTests)
        {
            CWPSTRUCT m = (CWPSTRUCT)Marshal.PtrToStructure(lParam, typeof(CWPSTRUCT));
            if (m.message == WM_SHOWWINDOW && m.wParam != IntPtr.Zero)
            {
                int style = GetWindowLong(m.hwnd, GWL_STYLE);
                if ((style & WS_CHILD) == 0)
                {
                    int ex = GetWindowLong(m.hwnd, GWL_EXSTYLE);
                    SetWindowLong(m.hwnd, GWL_EXSTYLE, ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_TRANSPARENT);
                    SetLayeredWindowAttributes(m.hwnd, 0, 0, LWA_ALPHA);
                }
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    static void OnForeground(IntPtr hook, uint evt, IntPtr hwnd, int obj, int child, uint thread, uint time)
    {
        int pid;
        GetWindowThreadProcessId(hwnd, out pid);
        if (pid != selfPid) return;
        ForegroundHits++;
        ForegroundLog.Add("foreground went to this process: hwnd " + hwnd);
    }

    public static bool ForegroundIsSelf()
    {
        int pid;
        GetWindowThreadProcessId(GetForegroundWindow(), out pid);
        return pid == selfPid;
    }

    // Renders a hidden (alpha 0) window to a Bitmap using PrintWindow.
    public static Bitmap GrabWindow(IntPtr hwnd)
    {
        RECT r;
        if (!GetWindowRect(hwnd, out r)) return null;
        int w = Math.Max(1, r.Right - r.Left), h = Math.Max(1, r.Bottom - r.Top);
        Bitmap bmp = new Bitmap(w, h);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            IntPtr hdc = g.GetHdc();
            try
            {
                if (!PrintWindow(hwnd, hdc, PW_RENDERFULLCONTENT))
                    PrintWindow(hwnd, hdc, 0);
            }
            finally { g.ReleaseHdc(hdc); }
        }
        return bmp;
    }
}
