// Shared BarkBark theme, DPI scaling, dark title bar, dark scrollbars, and tray/context menu
// renderer for C# (.NET Framework 4.5+ WinForms) desktop apps.
//
// Copy unchanged into <app>\src\BarkBarkTheme.cs.
//   - Standalone window apps stay dark ("Dark, the BarkBark way"): Theme.DarkOnly(appAccent)
//   - Tray / shell flyout apps that sit next to Windows UI can follow Windows: Theme.FollowWindows()
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BarkBark
{
    // System DPI seen by the process once the app manifest's <dpiAware>true</dpiAware> is active.
    // Control.DeviceDpi stays 96 in .NET Framework unless WinForms' separate high-DPI switch is on.
    public static class Dpi
    {
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("gdi32.dll")] static extern int GetDeviceCaps(IntPtr dc, int index);
        const int LOGPIXELSX = 88;

        static int value;

        public static int Value
        {
            get
            {
                if (value == 0)
                {
                    IntPtr dc = GetDC(IntPtr.Zero);
                    value = dc != IntPtr.Zero ? GetDeviceCaps(dc, LOGPIXELSX) : 96;
                    if (dc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, dc);
                    if (value <= 0) value = 96;
                }
                return value;
            }
        }

        public static float Scale { get { return Value / 96f; } }
        public static int Px(float px) { return (int)Math.Round(px * Scale); }
    }

    public sealed class Theme
    {
        public bool Dark;
        public Color Back, Surface, Hover, Pressed, Text, SubText, Separator, Accent, Good, Warn, Bad;

        static Theme current;
        public static Theme Current
        {
            get { if (current == null) current = DarkOnly(); return current; }
            set { current = value; }
        }

        public static int Px(float px) { return Dpi.Px(px); }

        // Always-dark BarkBark palette (matches the paw badge's #262626 / #606060 / #D8D8D8 family).
        public static Theme DarkOnly(Color? accent = null)
        {
            Color rawAccent = accent ?? ReadAccent(Color.FromArgb(34, 197, 94));
            return new Theme
            {
                Dark = true,
                Back = Color.FromArgb(24, 24, 24),         // #181818
                Surface = Color.FromArgb(34, 34, 34),      // #222222
                Hover = Color.FromArgb(46, 46, 46),        // #2E2E2E
                Pressed = Color.FromArgb(56, 56, 56),      // #383838
                Text = Color.FromArgb(240, 240, 240),      // #F0F0F0
                SubText = Color.FromArgb(165, 165, 165),   // #A5A5A5
                Separator = Color.FromArgb(56, 56, 56),    // #383838
                Accent = Lift(rawAccent, 0.35f),
                Good = Color.FromArgb(67, 160, 71),        // #43A047
                Warn = Color.FromArgb(249, 168, 37),       // #F9A825
                Bad = Color.FromArgb(229, 83, 75),         // #E5534B
            };
        }

        // Follows Windows' dark or light theme and DWM accent colour (for tray flyouts / taskbar UI).
        // systemTheme=true reads SystemUsesLightTheme first (taskbar/shell); false reads AppsUseLightTheme.
        public static Theme FollowWindows(bool systemTheme = false, Color? fallbackAccent = null)
        {
            int light = -1;
            if (systemTheme)
                light = ReadDword(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", -1);
            if (light == -1)
                light = ReadDword(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0);

            Color accent = ReadAccent(fallbackAccent ?? Color.FromArgb(0, 120, 215));
            if (light == 0)
                return DarkOnly(accent);

            return new Theme
            {
                Dark = false,
                Back = Color.FromArgb(246, 246, 246),
                Surface = Color.FromArgb(255, 255, 255),
                Hover = Color.FromArgb(232, 232, 232),
                Pressed = Color.FromArgb(216, 216, 216),
                Text = Color.FromArgb(24, 24, 24),
                SubText = Color.FromArgb(96, 96, 96),
                Separator = Color.FromArgb(214, 214, 214),
                Accent = accent,
                Good = Color.FromArgb(30, 142, 62),
                Warn = Color.FromArgb(196, 127, 0),
                Bad = Color.FromArgb(200, 30, 30),
            };
        }

        // HKCU\Software\Microsoft\Windows\DWM\AccentColor is 0xAABBGGRR.
        public static Color ReadAccent(Color fallback)
        {
            int v = ReadDword(@"Software\Microsoft\Windows\DWM", "AccentColor", -1);
            if (v == -1) return fallback;
            return Color.FromArgb(v & 0xFF, (v >> 8) & 0xFF, (v >> 16) & 0xFF);
        }

        static int ReadDword(string key, string name, int fallback)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key))
                {
                    object o = k != null ? k.GetValue(name) : null;
                    return o is int ? (int)o : fallback;
                }
            }
            catch { return fallback; }
        }

        public static Color Lift(Color c, float amount)
        {
            float lum = (0.299f * c.R + 0.587f * c.G + 0.114f * c.B) / 255f;
            if (lum >= 0.5f) return c;
            return Color.FromArgb(
                (int)(c.R + (255 - c.R) * amount),
                (int)(c.G + (255 - c.G) * amount),
                (int)(c.B + (255 - c.B) * amount));
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

        // Dark or light native title bar (attribute 20 on Windows 10 20H1+, 19 on 1809-1909).
        public void ApplyTitleBar(IntPtr hwnd)
        {
            int on = Dark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, 20, ref on, 4) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref on, 4);
        }

        // Dark or light native scrollbars / combo boxes.
        public void ApplyControl(Control c, string darkTheme = "DarkMode_Explorer")
        {
            if (c != null && c.IsHandleCreated)
                SetWindowTheme(c.Handle, Dark ? darkTheme : "Explorer", null);
        }

        // Renders ContextMenuStrip / MenuStrip in this theme's colours, with a crisp check glyph.
        public ToolStripRenderer MenuRenderer() { return new MenuPainter(this); }

        sealed class MenuPainter : ToolStripProfessionalRenderer
        {
            readonly Theme t;
            public MenuPainter(Theme t) : base(new MenuColors(t)) { this.t = t; RoundedEdges = false; }

            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                using (Font f = new Font("Segoe MDL2 Assets", e.Item.Font.SizeInPoints))
                    TextRenderer.DrawText(e.Graphics, "\uE73E", f, e.ImageRectangle, t.Text,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        sealed class MenuColors : ProfessionalColorTable
        {
            readonly Theme t;
            public MenuColors(Theme t) { this.t = t; UseSystemColors = false; }
            public override Color ToolStripDropDownBackground { get { return t.Surface; } }
            public override Color ImageMarginGradientBegin { get { return t.Surface; } }
            public override Color ImageMarginGradientMiddle { get { return t.Surface; } }
            public override Color ImageMarginGradientEnd { get { return t.Surface; } }
            public override Color MenuBorder { get { return t.Separator; } }
            public override Color MenuItemBorder { get { return t.Hover; } }
            public override Color MenuItemSelected { get { return t.Hover; } }
            public override Color SeparatorDark { get { return t.Separator; } }
            public override Color SeparatorLight { get { return t.Separator; } }
        }
    }
}
