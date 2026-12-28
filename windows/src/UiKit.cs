using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using BarkBark;

namespace BBMusicPlayer
{
    /// <summary>Panel that lets mouse hits fall through to the form, so empty header space drags the window.</summary>
    public class DragPanel : Panel
    {
        protected override void WndProc(ref Message m)
        {
            const int WM_NCHITTEST = 0x0084, HTTRANSPARENT = -1;
            if (m.Msg == WM_NCHITTEST) { m.Result = (IntPtr)HTTRANSPARENT; return; }
            base.WndProc(ref m);
        }
    }

    public enum CaptionKind { Minimize, Maximize, Close }

    /// <summary>Window caption button (minimize / maximize-restore / close) drawn in the dark header.</summary>
    public sealed class CaptionButton : Control
    {
        private bool _hover;
        private bool _down;
        private readonly ToolTip _tip = new ToolTip();
        public readonly CaptionKind Kind;
        private bool _maximized;

        public bool Maximized
        {
            get { return _maximized; }
            set
            {
                if (_maximized == value) return;
                _maximized = value;
                if (Kind == CaptionKind.Maximize) _tip.SetToolTip(this, value ? "Restore" : "Maximize");
                Invalidate();
            }
        }

        public CaptionButton(CaptionKind kind)
        {
            Kind = kind;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            BackColor = UiPalette.BgHeader;
            Width = Gfx.S(46);
            _tip.SetToolTip(this, kind == CaptionKind.Minimize ? "Minimize" : kind == CaptionKind.Close ? "Close" : "Maximize");
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; _down = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _down = true; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _down = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Color bg = BackColor;
            Color fg = UiPalette.TextSecondary;
            if (Kind == CaptionKind.Close && (_hover || _down))
            {
                bg = _down ? Color.FromArgb(148, 30, 22) : Color.FromArgb(196, 43, 28);
                fg = Color.White;
            }
            else if (_hover || _down)
            {
                bg = _down ? Color.FromArgb(38, 255, 255, 255) : Color.FromArgb(22, 255, 255, 255);
                fg = UiPalette.TextHeading;
            }
            g.Clear(bg);

            int s = Gfx.S(10);
            int x = (ClientSize.Width - s) / 2;
            int y = (ClientSize.Height - s) / 2;
            using (var pen = new Pen(fg, Math.Max(1f, Gfx.S(1))))
            {
                switch (Kind)
                {
                    case CaptionKind.Minimize:
                        g.DrawLine(pen, x, y + s / 2, x + s, y + s / 2);
                        break;
                    case CaptionKind.Maximize:
                        if (_maximized)
                        {
                            int o = Gfx.S(2);
                            g.DrawRectangle(pen, x, y + o, s - o, s - o);
                            g.DrawLine(pen, x + o, y + o, x + o, y);
                            g.DrawLine(pen, x + o, y, x + s, y);
                            g.DrawLine(pen, x + s, y, x + s, y + s - o);
                            g.DrawLine(pen, x + s, y + s - o, x + s - o, y + s - o);
                        }
                        else g.DrawRectangle(pen, x, y, s, s);
                        break;
                    case CaptionKind.Close:
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.DrawLine(pen, x, y, x + s, y + s);
                        g.DrawLine(pen, x + s, y, x, y + s);
                        break;
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tip.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Small drawing helpers shared by the custom-painted controls.</summary>
    internal static class Gfx
    {
        public static int S(float px) { return Dpi.Px(px); }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, Brush b, RectangleF r, float radius)
        {
            using (var p = Round(r, radius)) g.FillPath(b, p);
        }

        public static void DrawRound(Graphics g, Pen pen, RectangleF r, float radius)
        {
            using (var p = Round(r, radius)) g.DrawPath(pen, p);
        }

        public static Color Mix(Color a, Color b, float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb(
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }
    }

    public enum Glyph
    {
        None, Play, Pause, Prev, Next, Stop, Plus, Close, Search, Music, Playlist,
        VolumeOff, VolumeLow, VolumeHigh,
        InOrder, Repeat, RepeatOne, Shuffle, ShuffleAlbums, Random,
    }

    /// <summary>Anti-aliased vector icons drawn on a 16x16 grid, scaled to any box.</summary>
    internal static class GlyphPainter
    {
        public static void Draw(Graphics g, Glyph glyph, RectangleF box, Color color)
        {
            if (glyph == Glyph.None) return;
            var oldMode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = Math.Min(box.Width, box.Height);
            float ox = box.X + (box.Width - s) / 2f;
            float oy = box.Y + (box.Height - s) / 2f;
            float u = s / 16f;
            Func<float, float, PointF> P = (x, y) => new PointF(ox + x * u, oy + y * u);

            using (var br = new SolidBrush(color))
            using (var pen = new Pen(color, Math.Max(1.2f, 1.5f * u)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                switch (glyph)
                {
                    case Glyph.Play:
                        g.FillPolygon(br, new[] { P(4, 2.5f), P(13.5f, 8), P(4, 13.5f) });
                        break;
                    case Glyph.Pause:
                        Gfx.FillRound(g, br, new RectangleF(P(3.5f, 3).X, P(3.5f, 3).Y, 3f * u, 10f * u), 0.8f * u);
                        Gfx.FillRound(g, br, new RectangleF(P(9.5f, 3).X, P(9.5f, 3).Y, 3f * u, 10f * u), 0.8f * u);
                        break;
                    case Glyph.Prev:
                        Gfx.FillRound(g, br, new RectangleF(P(2.5f, 3).X, P(2.5f, 3).Y, 2.2f * u, 10f * u), 0.8f * u);
                        g.FillPolygon(br, new[] { P(13.5f, 3), P(13.5f, 13), P(5.5f, 8) });
                        break;
                    case Glyph.Next:
                        g.FillPolygon(br, new[] { P(2.5f, 3), P(2.5f, 13), P(10.5f, 8) });
                        Gfx.FillRound(g, br, new RectangleF(P(11.3f, 3).X, P(11.3f, 3).Y, 2.2f * u, 10f * u), 0.8f * u);
                        break;
                    case Glyph.Stop:
                        Gfx.FillRound(g, br, new RectangleF(P(3.5f, 3.5f).X, P(3.5f, 3.5f).Y, 9f * u, 9f * u), 1.6f * u);
                        break;
                    case Glyph.Plus:
                        g.DrawLine(pen, P(8, 3), P(8, 13));
                        g.DrawLine(pen, P(3, 8), P(13, 8));
                        break;
                    case Glyph.Close:
                        g.DrawLine(pen, P(4, 4), P(12, 12));
                        g.DrawLine(pen, P(12, 4), P(4, 12));
                        break;
                    case Glyph.Search:
                        g.DrawEllipse(pen, P(2.5f, 2.5f).X, P(2.5f, 2.5f).Y, 8.5f * u, 8.5f * u);
                        g.DrawLine(pen, P(10.2f, 10.2f), P(13.5f, 13.5f));
                        break;
                    case Glyph.Music:
                        g.FillEllipse(br, P(1.8f, 10.2f).X, P(1.8f, 10.2f).Y, 4.6f * u, 3.6f * u);
                        g.FillEllipse(br, P(8.8f, 8.7f).X, P(8.8f, 8.7f).Y, 4.6f * u, 3.6f * u);
                        g.DrawLine(pen, P(5.9f, 12f), P(5.9f, 3.6f));
                        g.DrawLine(pen, P(12.9f, 10.5f), P(12.9f, 2.1f));
                        g.DrawLine(pen, P(5.9f, 3.6f), P(12.9f, 2.1f));
                        break;
                    case Glyph.Playlist:
                        g.DrawLine(pen, P(2.5f, 4), P(11, 4));
                        g.DrawLine(pen, P(2.5f, 8), P(11, 8));
                        g.DrawLine(pen, P(2.5f, 12), P(7.5f, 12));
                        g.FillPolygon(br, new[] { P(10, 9.8f), P(10, 14.6f), P(14.2f, 12.2f) });
                        break;
                    case Glyph.VolumeOff:
                    case Glyph.VolumeLow:
                    case Glyph.VolumeHigh:
                        g.FillPolygon(br, new[] { P(1.8f, 6), P(4.8f, 6), P(8.6f, 2.6f), P(8.6f, 13.4f), P(4.8f, 10), P(1.8f, 10) });
                        if (glyph == Glyph.VolumeOff)
                        {
                            g.DrawLine(pen, P(11, 6), P(14.5f, 10));
                            g.DrawLine(pen, P(14.5f, 6), P(11, 10));
                        }
                        else
                        {
                            g.DrawArc(pen, P(7.4f, 5.2f).X, P(7.4f, 5.2f).Y, 4.4f * u, 5.6f * u, -55, 110);
                            if (glyph == Glyph.VolumeHigh)
                                g.DrawArc(pen, P(7.4f, 2.4f).X, P(7.4f, 2.4f).Y, 7.4f * u, 11.2f * u, -55, 110);
                        }
                        break;
                    case Glyph.InOrder:
                        g.DrawLine(pen, P(2.5f, 5), P(9, 5));
                        g.DrawLine(pen, P(2.5f, 11), P(13.5f, 11));
                        g.DrawLine(pen, P(10.5f, 8), P(13.5f, 11));
                        g.DrawLine(pen, P(10.5f, 14), P(13.5f, 11));
                        break;
                    case Glyph.Repeat:
                    case Glyph.RepeatOne:
                        Gfx.DrawRound(g, pen, new RectangleF(P(2.5f, 4.5f).X, P(2.5f, 4.5f).Y, 11f * u, 7.5f * u), 3f * u);
                        g.FillPolygon(br, new[] { P(8.6f, 2.0f), P(11.6f, 4.5f), P(8.6f, 7.0f) });
                        if (glyph == Glyph.RepeatOne)
                        {
                            using (var f = new Font("Segoe UI", Math.Max(5f, 6.2f * u), FontStyle.Bold, GraphicsUnit.Pixel))
                            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                                g.DrawString("1", f, br, new RectangleF(P(4, 6.2f).X, P(4, 6.2f).Y, 8f * u, 5.2f * u), sf);
                        }
                        break;
                    case Glyph.Shuffle:
                    case Glyph.ShuffleAlbums:
                        g.DrawLines(pen, new[] { P(2, 4.5f), P(5, 4.5f), P(10, 11.5f), P(12.5f, 11.5f) });
                        g.DrawLines(pen, new[] { P(2, 11.5f), P(5, 11.5f), P(10, 4.5f), P(12.5f, 4.5f) });
                        g.FillPolygon(br, new[] { P(11.5f, 2.3f), P(14.5f, 4.5f), P(11.5f, 6.7f) });
                        g.FillPolygon(br, new[] { P(11.5f, 9.3f), P(14.5f, 11.5f), P(11.5f, 13.7f) });
                        if (glyph == Glyph.ShuffleAlbums)
                            g.FillEllipse(br, P(6.4f, 13.2f).X, P(6.4f, 13.2f).Y, 2.6f * u, 2.6f * u);
                        break;
                    case Glyph.Random:
                        Gfx.DrawRound(g, pen, new RectangleF(P(2.5f, 2.5f).X, P(2.5f, 2.5f).Y, 11f * u, 11f * u), 2.5f * u);
                        float dr = 2.2f * u;
                        foreach (var c in new[] { P(5.5f, 5.5f), P(8, 8), P(10.5f, 10.5f) })
                            g.FillEllipse(br, c.X - dr / 2f, c.Y - dr / 2f, dr, dr);
                        break;
                }
            }
            g.SmoothingMode = oldMode;
        }
    }

    /// <summary>Flat round icon button with hover halo and an optional "active" accent state.</summary>
    public sealed class IconButton : Control
    {
        private Glyph _glyph;
        private bool _active;
        private bool _hover;
        private bool _down;
        private readonly ToolTip _tip = new ToolTip();

        public float GlyphScale = 0.5f;
        public bool Interactive = true;

        public Glyph Glyph
        {
            get { return _glyph; }
            set { if (_glyph != value) { _glyph = value; Invalidate(); } }
        }

        public bool Active
        {
            get { return _active; }
            set { if (_active != value) { _active = value; Invalidate(); } }
        }

        public string ToolTipText
        {
            set { _tip.SetToolTip(this, value); }
        }

        public IconButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Color.Transparent;
            Size = new Size(Gfx.S(34), Gfx.S(34));
            Cursor = Cursors.Hand;
            TabStop = false;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; _down = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _down = true; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _down = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int d = Math.Min(ClientSize.Width, ClientSize.Height) - 2;
            var circle = new RectangleF((ClientSize.Width - d) / 2f, (ClientSize.Height - d) / 2f, d, d);
            if (Interactive && (_hover || _down))
            {
                using (var b = new SolidBrush(_down ? Color.FromArgb(42, UiPalette.AccentBright) : Color.FromArgb(24, 255, 255, 255)))
                    g.FillEllipse(b, circle);
            }

            Color c = _active ? UiPalette.AccentBright
                : (Interactive && _hover ? UiPalette.TextPrimary : UiPalette.TextSecondary);
            float gs = d * GlyphScale;
            float yShift = _active ? -Gfx.S(2) : 0;
            GlyphPainter.Draw(g, _glyph, new RectangleF(circle.X + (d - gs) / 2f, circle.Y + (d - gs) / 2f + yShift, gs, gs), c);

            if (_active)
            {
                float dot = Math.Max(3f, Gfx.S(4));
                using (var b = new SolidBrush(UiPalette.AccentBright))
                    g.FillEllipse(b, ClientSize.Width / 2f - dot / 2f, circle.Bottom - dot - Gfx.S(3), dot, dot);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tip.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Rounded pill button with an optional leading glyph; width follows its text.</summary>
    public sealed class PillButton : Control
    {
        private bool _hover;
        private Glyph _glyph;
        private readonly ToolTip _tip = new ToolTip();

        public Glyph Glyph
        {
            get { return _glyph; }
            set { if (_glyph != value) { _glyph = value; FitWidth(); Invalidate(); } }
        }

        public string ToolTipText
        {
            set { _tip.SetToolTip(this, value); }
        }

        public PillButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Color.Transparent;
            ForeColor = UiPalette.AccentBright;
            Font = new Font("Segoe UI Semibold", 8.5f);
            Height = Gfx.S(30);
            Cursor = Cursors.Hand;
            TabStop = false;
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); FitWidth(); Invalidate(); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); FitWidth(); }
        protected override void OnForeColorChanged(EventArgs e) { base.OnForeColorChanged(e); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

        private int IconSize { get { return Gfx.S(14); } }

        private void FitWidth()
        {
            int textW = TextRenderer.MeasureText(Text ?? "", Font).Width;
            int w = Gfx.S(14) + textW + Gfx.S(10) + (_glyph != Glyph.None ? IconSize + Gfx.S(6) : 0);
            if (w != Width) Width = w;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, ClientSize.Width - 1.5f, ClientSize.Height - 1.5f);
            using (var b = new SolidBrush(_hover ? UiPalette.BgHover : UiPalette.BgSurfaceAlt))
                Gfx.FillRound(g, b, r, r.Height / 2f);
            using (var p = new Pen(_hover ? Gfx.Mix(UiPalette.Border, ForeColor, 0.45f) : UiPalette.Border))
                Gfx.DrawRound(g, p, r, r.Height / 2f);

            int x = Gfx.S(12);
            if (_glyph != Glyph.None)
            {
                GlyphPainter.Draw(g, _glyph, new RectangleF(x, (ClientSize.Height - IconSize) / 2f, IconSize, IconSize), ForeColor);
                x += IconSize + Gfx.S(6);
            }
            TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, ClientSize.Width - x - Gfx.S(8), ClientSize.Height),
                ForeColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tip.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Rounded search field with a magnifier icon, placeholder hint, and inline clear button.</summary>
    public sealed class SearchField : Control
    {
        public readonly TextBox Box = new TextBox();
        private readonly Label _hint = new Label();
        private bool _clearHovered;

        public SearchField()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = UiPalette.BgHeader;
            Cursor = Cursors.IBeam;

            Box.BorderStyle = BorderStyle.None;
            Box.BackColor = UiPalette.BgSurfaceAlt;
            Box.ForeColor = UiPalette.TextHeading;
            Box.Font = new Font("Segoe UI", 9.5f);

            _hint.AutoSize = false;
            _hint.BackColor = UiPalette.BgSurfaceAlt;
            _hint.ForeColor = UiPalette.TextMuted;
            _hint.Font = Box.Font;
            _hint.TextAlign = ContentAlignment.MiddleLeft;
            _hint.Cursor = Cursors.IBeam;
            _hint.Click += (s, e) => Box.Focus();

            Box.GotFocus += (s, e) => { UpdateHint(); Invalidate(); };
            Box.LostFocus += (s, e) => { UpdateHint(); Invalidate(); };
            Box.TextChanged += (s, e) =>
            {
                if (string.IsNullOrEmpty(Box.Text)) _clearHovered = false;
                UpdateHint();
                PerformLayout();
                Invalidate();
            };

            Controls.Add(Box);
            Controls.Add(_hint);
            _hint.BringToFront();
        }

        public string Placeholder
        {
            get { return _hint.Text; }
            set { _hint.Text = value; }
        }

        private bool HasText { get { return !string.IsNullOrEmpty(Box.Text); } }

        private RectangleF ClearRect
        {
            get
            {
                float sz = Math.Min(ClientSize.Height - Gfx.S(8), Gfx.S(20));
                if (sz < 12f) sz = 12f;
                return new RectangleF(ClientSize.Width - sz - Gfx.S(7), (ClientSize.Height - sz) / 2f, sz, sz);
            }
        }

        private void UpdateHint()
        {
            _hint.Visible = string.IsNullOrEmpty(Box.Text) && !Box.Focused;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool over = HasText && ClearRect.Contains(e.Location);
            if (over != _clearHovered)
            {
                _clearHovered = over;
                Cursor = over ? Cursors.Hand : Cursors.IBeam;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_clearHovered)
            {
                _clearHovered = false;
                Cursor = Cursors.IBeam;
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && HasText && ClearRect.Contains(e.Location))
            {
                Box.Text = "";
                _clearHovered = false;
                Cursor = Cursors.IBeam;
                Box.Focus();
            }
        }

        protected override void OnClick(EventArgs e) { base.OnClick(e); Box.Focus(); }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            int left = Gfx.S(36);
            int right = HasText ? Gfx.S(32) : Gfx.S(14);
            int w = Math.Max(10, ClientSize.Width - left - right);
            Box.SetBounds(left, (ClientSize.Height - Box.Height) / 2, w, Box.Height);
            _hint.SetBounds(left + Gfx.S(1), Box.Top, w - Gfx.S(1), Box.Height);
            _hint.Padding = Padding.Empty;
            _hint.TextAlign = ContentAlignment.TopLeft;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, ClientSize.Width - 1.5f, ClientSize.Height - 1.5f);
            using (var b = new SolidBrush(UiPalette.BgSurfaceAlt))
                Gfx.FillRound(g, b, r, r.Height / 2f);
            using (var p = new Pen(Box.Focused ? UiPalette.Accent : UiPalette.Border, Box.Focused ? 1.5f : 1f))
                Gfx.DrawRound(g, p, r, r.Height / 2f);
            int gs = Gfx.S(14);
            GlyphPainter.Draw(g, Glyph.Search, new RectangleF(Gfx.S(13), (ClientSize.Height - gs) / 2f, gs, gs),
                Box.Focused ? UiPalette.AccentBright : UiPalette.TextMuted);

            if (HasText)
            {
                RectangleF cr = ClearRect;
                if (_clearHovered)
                {
                    using (var hb = new SolidBrush(Color.FromArgb(48, 255, 255, 255)))
                        g.FillEllipse(hb, cr);
                }
                float cs = Gfx.S(11);
                GlyphPainter.Draw(g, Glyph.Close,
                    new RectangleF(cr.X + (cr.Width - cs) / 2f, cr.Y + (cr.Height - cs) / 2f, cs, cs),
                    _clearHovered ? UiPalette.TextHeading : UiPalette.TextMuted);
            }
        }
    }

    /// <summary>
    /// Crisp dark ToolStrip/ContextMenuStrip renderer with readable light text, proper auto-sizing,
    /// and subtle hover highlights (no harsh system white/blue flashes).
    /// </summary>
    public sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkMenuColors())
        {
            RoundedEdges = false;
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            if (e.ToolStrip is MenuStrip)
            {
                using (var b = new SolidBrush(UiPalette.BgHeader))
                    e.Graphics.FillRectangle(b, e.AffectedBounds);
                return;
            }
            using (var b = new SolidBrush(UiPalette.BgSurface))
                e.Graphics.FillRectangle(b, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (e.ToolStrip is MenuStrip) return;
            using (var p = new Pen(UiPalette.Border))
                e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            using (var b = new SolidBrush(UiPalette.BgSurface))
                e.Graphics.FillRectangle(b, e.AffectedBounds);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            bool topLevel = e.ToolStrip is MenuStrip;
            var rect = new Rectangle(topLevel ? 1 : 3, 1, Math.Max(1, e.Item.Width - (topLevel ? 2 : 6)), Math.Max(1, e.Item.Height - 2));
            if (e.Item.Pressed && topLevel)
            {
                using (var b = new SolidBrush(UiPalette.BgSurfaceAlt))
                    e.Graphics.FillRectangle(b, rect);
                return;
            }
            if (e.Item.Selected && e.Item.Enabled)
            {
                Color fill = topLevel ? Color.FromArgb(24, 255, 255, 255) : UiPalette.BgHover;
                using (var b = new SolidBrush(fill))
                    e.Graphics.FillRectangle(b, rect);
            }
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (!e.Item.Enabled) e.TextColor = UiPalette.TextMuted;
            else if (e.Item.Selected || e.Item.Pressed) e.TextColor = UiPalette.TextHeading;
            else e.TextColor = UiPalette.TextPrimary;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item != null && e.Item.Enabled ? UiPalette.TextSecondary : UiPalette.TextMuted;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (var p = new Pen(UiPalette.Border))
                e.Graphics.DrawLine(p, 8, y, e.Item.Width - 8, y);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var g = e.Graphics;
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = e.ImageRectangle;
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;
            using (var p = new Pen(UiPalette.AccentBright, 1.8f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                g.DrawLines(p, new[]
                {
                    new PointF(cx - 4f, cy),
                    new PointF(cx - 1f, cy + 3.5f),
                    new PointF(cx + 4.5f, cy - 3.5f),
                });
            }
            g.SmoothingMode = old;
        }

        private sealed class DarkMenuColors : ProfessionalColorTable
        {
            public DarkMenuColors() { UseSystemColors = false; }
            public override Color ToolStripDropDownBackground { get { return UiPalette.BgSurface; } }
            public override Color ImageMarginGradientBegin { get { return UiPalette.BgSurface; } }
            public override Color ImageMarginGradientMiddle { get { return UiPalette.BgSurface; } }
            public override Color ImageMarginGradientEnd { get { return UiPalette.BgSurface; } }
            public override Color MenuBorder { get { return UiPalette.Border; } }
            public override Color MenuItemBorder { get { return Color.Transparent; } }
            public override Color MenuItemSelected { get { return UiPalette.BgHover; } }
            public override Color MenuItemSelectedGradientBegin { get { return UiPalette.BgHover; } }
            public override Color MenuItemSelectedGradientEnd { get { return UiPalette.BgHover; } }
            public override Color MenuItemPressedGradientBegin { get { return UiPalette.BgSurfaceAlt; } }
            public override Color MenuItemPressedGradientMiddle { get { return UiPalette.BgSurfaceAlt; } }
            public override Color MenuItemPressedGradientEnd { get { return UiPalette.BgSurfaceAlt; } }
            public override Color MenuStripGradientBegin { get { return UiPalette.BgHeader; } }
            public override Color MenuStripGradientEnd { get { return UiPalette.BgHeader; } }
            public override Color SeparatorDark { get { return UiPalette.Border; } }
            public override Color SeparatorLight { get { return UiPalette.Border; } }
            public override Color CheckBackground { get { return Color.Transparent; } }
            public override Color CheckSelectedBackground { get { return Color.Transparent; } }
            public override Color CheckPressedBackground { get { return Color.Transparent; } }
        }
    }

    /// <summary>Generated "album art" tile used by the Modern Sidebar layout.</summary>
    internal static class ArtPainter
    {
        private static readonly Color[] Hues =
        {
            Color.FromArgb(192, 38, 211),
            Color.FromArgb(124, 58, 237),
            Color.FromArgb(219, 39, 119),
            Color.FromArgb(79, 70, 229),
            Color.FromArgb(147, 51, 234),
            Color.FromArgb(225, 29, 72),
            Color.FromArgb(37, 99, 235),
        };

        public static void Paint(Graphics g, Rectangle r, Track track)
        {
            if (r.Width <= 2 || r.Height <= 2) return;
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float radius = Math.Max(4f, r.Width * 0.16f);

            if (track == null)
            {
                using (var b = new LinearGradientBrush(r, UiPalette.BgHover, UiPalette.BgSurfaceAlt, 45f))
                    Gfx.FillRound(g, b, r, radius);
                float gs = r.Width * 0.42f;
                GlyphPainter.Draw(g, Glyph.Music, new RectangleF(r.X + (r.Width - gs) / 2f, r.Y + (r.Height - gs) / 2f, gs, gs), UiPalette.TextMuted);
                g.SmoothingMode = old;
                return;
            }

            string seed = !string.IsNullOrWhiteSpace(track.Album) ? track.Album
                : (!string.IsNullOrWhiteSpace(track.Artist) ? track.Artist : track.DisplayTitle);
            seed = seed ?? "";
            int hash = 17;
            foreach (char ch in seed.ToLowerInvariant()) hash = unchecked(hash * 31 + ch);
            hash = hash & 0x7fffffff;
            Color c1 = Hues[hash % Hues.Length];
            Color c2 = Hues[(hash / 7 + 1) % Hues.Length];
            if (c1 == c2) c2 = Hues[(hash + 3) % Hues.Length];

            using (var b = new LinearGradientBrush(r, c1, Gfx.Mix(c2, Color.Black, 0.25f), 50f))
                Gfx.FillRound(g, b, r, radius);
            using (var gloss = new LinearGradientBrush(r, Color.FromArgb(60, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                Gfx.FillRound(g, gloss, new RectangleF(r.X, r.Y, r.Width, r.Height * 0.55f), radius);

            string initials = Initials(seed);
            using (var f = new Font("Segoe UI Semibold", Math.Max(6f, r.Height * 0.34f), FontStyle.Regular, GraphicsUnit.Pixel))
                TextRenderer.DrawText(g, initials, f, r, Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            g.SmoothingMode = old;
        }

        private static string Initials(string s)
        {
            var parts = s.Split(new[] { ' ', '-', '_', '.', '(', '[' }, StringSplitOptions.RemoveEmptyEntries);
            string res = "";
            foreach (var p in parts)
            {
                char c = p[0];
                if (!char.IsLetterOrDigit(c)) continue;
                res += char.ToUpperInvariant(c);
                if (res.Length == 2) break;
            }
            return res.Length > 0 ? res : "\u266A";
        }
    }

    public sealed class ArtTile : Control
    {
        private Track _track;

        public ArtTile()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Size = new Size(Gfx.S(56), Gfx.S(56));
        }

        public void SetTrack(Track t)
        {
            _track = t;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            ArtPainter.Paint(e.Graphics, new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height - 1), _track);
        }
    }

    /// <summary>Sidebar playlist entry used by the Modern Sidebar layout.</summary>
    public sealed class SidebarItem : Control
    {
        private bool _hover;
        private bool _selected;
        private int _count;
        private readonly Font _font = new Font("Segoe UI", 9.5f);
        private readonly Font _boldFont = new Font("Segoe UI Semibold", 9.5f);
        private readonly Font _badgeFont = new Font("Segoe UI", 7.75f);

        public bool Selected
        {
            get { return _selected; }
            set { _selected = value; Invalidate(); }
        }

        public int Count
        {
            get { return _count; }
            set { _count = value; Invalidate(); }
        }

        public SidebarItem()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = UiPalette.BgSidebar;
            Height = Gfx.S(38);
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0, Gfx.S(2), ClientSize.Width - 1, ClientSize.Height - Gfx.S(4));
            if (_selected || _hover)
            {
                using (var b = new SolidBrush(_selected ? UiPalette.BgSelected : UiPalette.BgHover))
                    Gfx.FillRound(g, b, r, Gfx.S(8));
            }
            if (_selected)
            {
                using (var b = new SolidBrush(UiPalette.Accent))
                    Gfx.FillRound(g, b, new RectangleF(r.X + Gfx.S(2), r.Y + Gfx.S(9), Gfx.S(3), r.Height - Gfx.S(18)), Gfx.S(1.5f));
            }

            int gs = Gfx.S(15);
            GlyphPainter.Draw(g, Glyph.Playlist, new RectangleF(Gfx.S(14), (ClientSize.Height - gs) / 2f, gs, gs),
                _selected ? UiPalette.AccentBright : UiPalette.TextMuted);

            string badge = _count.ToString();
            int badgeW = Math.Max(Gfx.S(24), TextRenderer.MeasureText(badge, _badgeFont).Width + Gfx.S(8));
            int badgeH = Gfx.S(18);
            var badgeR = new RectangleF(ClientSize.Width - badgeW - Gfx.S(10), (ClientSize.Height - badgeH) / 2f, badgeW, badgeH);
            using (var b = new SolidBrush(_selected ? Color.FromArgb(70, UiPalette.Accent) : UiPalette.BgSurfaceAlt))
                Gfx.FillRound(g, b, badgeR, badgeH / 2f);
            TextRenderer.DrawText(g, badge, _badgeFont, Rectangle.Round(badgeR),
                _selected ? UiPalette.TextHeading : UiPalette.TextMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            int textX = Gfx.S(40);
            TextRenderer.DrawText(g, Text, _selected ? _boldFont : _font,
                new Rectangle(textX, 0, (int)badgeR.X - textX - Gfx.S(6), ClientSize.Height),
                _selected ? UiPalette.TextHeading : UiPalette.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _font.Dispose();
                _boldFont.Dispose();
                _badgeFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Playlist hero header used by the Modern Sidebar layout.</summary>
    public sealed class HeroPanel : Panel
    {
        private string _title = "";
        private string _subtitle = "";
        private readonly Font _overFont = new Font("Segoe UI Semibold", 7.75f);
        private readonly Font _titleFont = new Font("Segoe UI Semibold", 20f);
        private readonly Font _subFont = new Font("Segoe UI", 9f);
        private LinearGradientBrush _bg;
        private int _bgHeight = -1;

        public int TextRight { get; set; }

        public string Title
        {
            get { return _title; }
            set { if (_title != value) { _title = value ?? ""; Invalidate(false); } }
        }

        public string Subtitle
        {
            get { return _subtitle; }
            set { if (_subtitle != value) { _subtitle = value ?? ""; Invalidate(false); } }
        }

        public HeroPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = UiPalette.BgWindow;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            int h = Math.Max(2, ClientSize.Height);
            if (_bg == null || _bgHeight != h)
            {
                if (_bg != null) _bg.Dispose();
                _bg = new LinearGradientBrush(new Rectangle(0, 0, 10, h),
                    Gfx.Mix(UiPalette.BgWindow, UiPalette.Accent, 0.13f), UiPalette.BgWindow, 90f);
                _bgHeight = h;
            }
            e.Graphics.FillRectangle(_bg, ClientRectangle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int x = Gfx.S(24);
            int right = TextRight > 0 ? TextRight : ClientSize.Width - Gfx.S(16);
            int w = Math.Max(40, right - x);
            TextRenderer.DrawText(g, "PLAYLIST", _overFont, new Rectangle(x, Gfx.S(16), w, Gfx.S(16)), UiPalette.AccentBright,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, _title, _titleFont, new Rectangle(x - Gfx.S(2), Gfx.S(32), w, Gfx.S(42)), UiPalette.TextHeading,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, _subtitle, _subFont, new Rectangle(x, Gfx.S(74), w, Gfx.S(20)), UiPalette.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_bg != null) _bg.Dispose();
                _overFont.Dispose();
                _titleFont.Dispose();
                _subFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Compact sidebar track card used by the Modern Sidebar layout.</summary>
    public sealed class TrackInfoCard : Control
    {
        private Track _track;
        private readonly System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, string>> _rows =
            new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, string>>();
        private readonly Font _headerFont = new Font("Segoe UI Semibold", 7.75f);
        private readonly Font _titleFont = new Font("Segoe UI Semibold", 9.75f);
        private readonly Font _artistFont = new Font("Segoe UI", 8.5f);
        private readonly Font _keyFont = new Font("Segoe UI", 8f);
        private readonly Font _valFont = new Font("Segoe UI", 8.25f);

        public TrackInfoCard()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = UiPalette.BgSidebar;
        }

        public void SetTrack(Track track)
        {
            _track = track;
            _rows.Clear();
            if (track != null)
            {
                AddIfAny("Album", track.Album);
                AddIfAny("Year", track.Date);
                AddIfAny("Genre", track.Genre);
                if (!string.IsNullOrWhiteSpace(track.Codec))
                {
                    string tech = track.Codec;
                    if (track.BitrateKbps > 0) tech += " \u00B7 " + track.BitrateKbps + "k";
                    _rows.Add(new System.Collections.Generic.KeyValuePair<string, string>("Format", tech));
                }
                if (track.ReplayGain != null && track.ReplayGain.HasAnyGain)
                {
                    if (track.ReplayGain.TrackGainDb.HasValue)
                        _rows.Add(new System.Collections.Generic.KeyValuePair<string, string>("RG Track", string.Format("{0:+0.00;-0.00;+0.00} dB", track.ReplayGain.TrackGainDb.Value)));
                    if (track.ReplayGain.AlbumGainDb.HasValue)
                        _rows.Add(new System.Collections.Generic.KeyValuePair<string, string>("RG Album", string.Format("{0:+0.00;-0.00;+0.00} dB", track.ReplayGain.AlbumGainDb.Value)));
                }
            }
            Invalidate();
        }

        private void AddIfAny(string key, string val)
        {
            if (!string.IsNullOrWhiteSpace(val)) _rows.Add(new System.Collections.Generic.KeyValuePair<string, string>(key, val));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            g.Clear(BackColor);

            int pad = Gfx.S(12);
            var card = new RectangleF(pad - Gfx.S(2), Gfx.S(4), w - pad * 2 + Gfx.S(4), h - Gfx.S(14));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(UiPalette.BgSurface))
                Gfx.FillRound(g, b, card, Gfx.S(10));
            using (var p = new Pen(UiPalette.Border))
                Gfx.DrawRound(g, p, card, Gfx.S(10));
            g.SmoothingMode = SmoothingMode.None;

            int x = (int)card.X + Gfx.S(12);
            int innerW = (int)card.Width - Gfx.S(24);
            int y = (int)card.Y + Gfx.S(10);
            TextRenderer.DrawText(g, "TRACK INFO", _headerFont, new Rectangle(x, y, innerW, Gfx.S(16)), UiPalette.TextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            y += Gfx.S(24);

            int art = Gfx.S(52);
            ArtPainter.Paint(g, new Rectangle(x, y, art, art), _track);
            int tx = x + art + Gfx.S(10);
            int tw = Math.Max(10, x + innerW - tx);
            if (_track == null)
            {
                TextRenderer.DrawText(g, "No track selected", _titleFont, new Rectangle(tx, y + Gfx.S(6), tw, Gfx.S(20)), UiPalette.TextSecondary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, "Pick a song to see details", _artistFont, new Rectangle(tx, y + Gfx.S(26), tw, Gfx.S(18)), UiPalette.TextMuted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                return;
            }

            TextRenderer.DrawText(g, _track.DisplayTitle, _titleFont, new Rectangle(tx, y + Gfx.S(4), tw, Gfx.S(22)), UiPalette.TextHeading,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            string artist = string.IsNullOrWhiteSpace(_track.Artist) ? "Unknown artist" : _track.Artist;
            TextRenderer.DrawText(g, artist, _artistFont, new Rectangle(tx, y + Gfx.S(26), tw, Gfx.S(18)), UiPalette.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            y += art + Gfx.S(10);

            int keyW = Gfx.S(60);
            int rowH = Gfx.S(19);
            int bottom = (int)card.Bottom - Gfx.S(8);
            foreach (var kv in _rows)
            {
                if (y + rowH > bottom) break;
                TextRenderer.DrawText(g, kv.Key, _keyFont, new Rectangle(x, y, keyW, rowH), UiPalette.TextMuted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                Color vc = kv.Key.StartsWith("RG") ? UiPalette.AccentBright : UiPalette.TextPrimary;
                TextRenderer.DrawText(g, kv.Value, _valFont, new Rectangle(x + keyW, y, innerW - keyW, rowH), vc,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                y += rowH;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _headerFont.Dispose();
                _titleFont.Dispose();
                _artistFont.Dispose();
                _keyFont.Dispose();
                _valFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
