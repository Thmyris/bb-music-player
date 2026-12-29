using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BBMusicPlayer
{
    public static class UiPalette
    {
        public static readonly Color BgWindow = Color.FromArgb(13, 13, 18);
        public static readonly Color BgHeader = Color.FromArgb(17, 17, 24);
        public static readonly Color BgSidebar = Color.FromArgb(17, 17, 24);
        public static readonly Color BgDock = Color.FromArgb(19, 19, 27);
        public static readonly Color BgSurface = Color.FromArgb(22, 22, 31);
        public static readonly Color BgSurfaceAlt = Color.FromArgb(29, 29, 40);
        public static readonly Color BgHover = Color.FromArgb(35, 35, 48);
        public static readonly Color BgSelected = Color.FromArgb(50, 29, 62);
        public static readonly Color Border = Color.FromArgb(38, 38, 52);
        public static readonly Color Accent = Color.FromArgb(192, 38, 211);       // BarkBark Music magenta #C026D3
        public static readonly Color AccentBright = Color.FromArgb(232, 121, 249); // #E879F9
        public static readonly Color AccentSoft = Color.FromArgb(124, 58, 237);   // #7C3AED violet
        public static readonly Color TextHeading = Color.FromArgb(246, 246, 251);
        public static readonly Color TextPrimary = Color.FromArgb(218, 219, 232);
        public static readonly Color TextSecondary = Color.FromArgb(168, 170, 192);
        public static readonly Color TextMuted = Color.FromArgb(116, 119, 142);
    }

    /// <summary>
    /// foobar-style FFT spectrum: magenta-to-violet gradient bars with falling peak caps over a
    /// 0..-60 dB grid with labels. Right-click to choose the number of bars.
    /// Brushes are cached per size, so frames allocate no GDI objects.
    /// </summary>
    public sealed class SpectrumAnalyzerControl : Control
    {
        public static readonly int[] BarCountChoices = { 16, 24, 32, 48, 64, 96, 128, 160, 240 };

        private int _barCount = 64;
        private float[] _levels = new float[64];
        private float[] _peaks = new float[64];
        private float[] _scratch = new float[64];
        private bool _showGrid = true;

        private readonly Brush _restBrush = new SolidBrush(Color.FromArgb(46, 40, 62));
        private readonly Brush _peakBrush = new SolidBrush(UiPalette.AccentBright);
        private readonly Pen _gridPen = new Pen(Color.FromArgb(30, 30, 42));
        private readonly Font _labelFont = new Font("Segoe UI", 7f);
        private readonly ContextMenuStrip _menu = new ContextMenuStrip();
        private LinearGradientBrush _barBrush;
        private Size _brushSize;

        public event Action<int> BarCountChanged;

        public bool ShowGrid
        {
            get { return _showGrid; }
            set { if (_showGrid != value) { _showGrid = value; Invalidate(); } }
        }

        public int BarCount
        {
            get { return _barCount; }
            set
            {
                int clamped = Math.Max(8, Math.Min(256, value));
                if (clamped == _barCount) return;
                _barCount = clamped;
                _levels = new float[clamped];
                _peaks = new float[clamped];
                _scratch = new float[clamped];
                Invalidate();
            }
        }

        public SpectrumAnalyzerControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = UiPalette.BgWindow;

            _menu.Renderer = new DarkMenuRenderer();
            var header = new ToolStripMenuItem("Spectrum Bars") { Enabled = false };
            _menu.Items.Add(header);
            _menu.Items.Add(new ToolStripSeparator());
            foreach (int choice in BarCountChoices)
            {
                int n = choice;
                var item = new ToolStripMenuItem(n + " bars") { Tag = n };
                item.Click += (s, e) =>
                {
                    BarCount = n;
                    var cb = BarCountChanged;
                    if (cb != null) cb(n);
                };
                _menu.Items.Add(item);
            }
            _menu.Opening += (s, e) =>
            {
                foreach (ToolStripItem it in _menu.Items)
                {
                    var mi = it as ToolStripMenuItem;
                    if (mi != null && mi.Tag is int) mi.Checked = ((int)mi.Tag == _barCount);
                }
            };
            ContextMenuStrip = _menu;
        }

        public void UpdateFromEngine(AudioEngine engine)
        {
            if (engine != null) engine.ComputeSpectrum(_scratch);
            else Array.Clear(_scratch, 0, _scratch.Length);

            int count = _barCount;
            bool changed = false;
            for (int i = 0; i < count; i++)
            {
                float target = _scratch[i];
                float cur = _levels[i];
                float next = target >= cur ? target : Math.Max(0f, cur - 0.055f);
                if (Math.Abs(next - cur) > 0.002f) changed = true;
                _levels[i] = next;

                float pk = _peaks[i];
                float nextPk = next >= pk ? next : Math.Max(0f, pk - 0.015f);
                if (Math.Abs(nextPk - pk) > 0.002f) changed = true;
                _peaks[i] = nextPk;
            }
            if (changed) Invalidate();
        }

        private void EnsureBrushes(int top, int baseY)
        {
            var size = new Size(ClientSize.Width, ClientSize.Height);
            if (_barBrush != null && size == _brushSize) return;
            if (_barBrush != null) _barBrush.Dispose();

            _barBrush = new LinearGradientBrush(new Rectangle(0, top - 1, 10, Math.Max(2, baseY - top + 2)), Color.White, Color.White, 90f);
            _barBrush.InterpolationColors = new ColorBlend
            {
                Colors = new[] { Color.FromArgb(244, 171, 252), UiPalette.Accent, UiPalette.AccentSoft },
                Positions = new[] { 0f, 0.45f, 1f },
            };
            _brushSize = size;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            if (w <= 8 || h <= 8) return;

            if (BackColor != Color.Transparent) g.Clear(BackColor);
            int padX = Gfx.S(8);
            int labelW = _showGrid ? Gfx.S(38) : padX;
            int top = Gfx.S(10);
            int bottom = Gfx.S(8);
            int plotH = Math.Max(10, h - top - bottom);
            int baseY = top + plotH;
            EnsureBrushes(top, baseY);

            int plotW = Math.Max(10, w - padX - labelW);
            if (_showGrid)
            {
                for (int db = 0; db >= -60; db -= 10)
                {
                    int gy = top + (int)Math.Round(-db / 60f * plotH);
                    g.DrawLine(_gridPen, padX, gy, padX + plotW, gy);
                    TextRenderer.DrawText(g, db + "dB", _labelFont, new Rectangle(padX + plotW + Gfx.S(4), gy - Gfx.S(8), labelW - Gfx.S(4), Gfx.S(16)),
                        UiPalette.TextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
            }
            int count = _barCount;
            int barW, gap;
            int drawCount = ComputeBarLayout(plotW, count, out barW, out gap);

            for (int i = 0; i < drawCount; i++)
            {
                int b0 = i * count / drawCount;
                int b1 = Math.Max(b0 + 1, (i + 1) * count / drawCount);
                if (b1 > count) b1 = count;
                float lv = 0f, pk = 0f;
                for (int b = b0; b < b1; b++)
                {
                    if (_levels[b] > lv) lv = _levels[b];
                    if (_peaks[b] > pk) pk = _peaks[b];
                }

                int x = padX + GetBarX(i, drawCount, plotW, barW);
                if (lv > 0.004f)
                {
                    int bh = Math.Max(2, (int)Math.Round(lv * plotH));
                    g.FillRectangle(_barBrush, x, baseY - bh, barW, bh);
                }
                else
                {
                    g.FillRectangle(_restBrush, x, baseY - 2, barW, 2);
                }

                if (pk > 0.015f)
                {
                    int py = baseY - (int)Math.Round(pk * plotH);
                    g.FillRectangle(_peakBrush, x, Math.Max(top, py - 3), barW, 2);
                }
            }
        }

        public static int ComputeBarLayout(int plotW, int count, out int barW, out int gap)
        {
            if (plotW <= 1 || count <= 0)
            {
                barW = 1;
                gap = 0;
                return Math.Max(0, Math.Min(count, plotW));
            }
            int maxBars = Math.Max(1, (plotW + 1) / 2);
            int drawCount = Math.Min(count, maxBars);
            if (drawCount <= 1)
            {
                barW = plotW;
                gap = 0;
                return 1;
            }
            float step = (float)plotW / drawCount;
            int minGap = step >= 6f ? 2 : 1;
            int maxBarW = (plotW - (drawCount - 1) * minGap) / drawCount;
            if (maxBarW < 1)
            {
                minGap = 1;
                maxBarW = (plotW - (drawCount - 1)) / drawCount;
            }
            barW = Math.Max(1, maxBarW);
            gap = minGap;
            return drawCount;
        }

        public static int GetBarX(int index, int drawCount, int plotW, int barW)
        {
            if (drawCount <= 1) return 0;
            return (int)Math.Round((double)index * (plotW - barW) / (drawCount - 1));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _menu.Dispose();
                _restBrush.Dispose();
                _peakBrush.Dispose();
                if (_barBrush != null) _barBrush.Dispose();
                _gridPen.Dispose();
                _labelFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Wide volume slider with subtle measurement ticks and a vertical line indicator (no circle knob).</summary>
    public sealed class ModernVolumeSlider : Control
    {
        private float _value = 0.85f;
        private bool _dragging;
        private bool _hovered;

        private readonly Brush _trackBg = new SolidBrush(Color.FromArgb(42, 42, 58));
        private readonly Pen _tickPen = new Pen(Color.FromArgb(72, 74, 96));
        private readonly Brush _thumbBrush = new SolidBrush(Color.FromArgb(246, 246, 251));
        private readonly Brush _thumbHotBrush = new SolidBrush(UiPalette.AccentBright);

        public event Action<float> VolumeChanged;
        public event Action DragEnded;

        public bool IsDragging { get { return _dragging; } }

        public float Value
        {
            get { return _value; }
            set
            {
                float clamped = Math.Max(0f, Math.Min(1f, value));
                if (Math.Abs(clamped - _value) > 0.0005f)
                {
                    _value = clamped;
                    Invalidate();
                }
            }
        }

        public ModernVolumeSlider()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = UiPalette.BgHeader;
            Size = new Size(Gfx.S(210), Gfx.S(24));
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) { _dragging = true; UpdateFromX(e.X); }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging) UpdateFromX(e.X);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragging && e.Button == MouseButtons.Left)
            {
                _dragging = false;
                Invalidate();
                var d = DragEnded;
                if (d != null) d();
            }
            else if (_dragging && (Control.MouseButtons & MouseButtons.Left) == 0)
            {
                _dragging = false;
                Invalidate();
                var d = DragEnded;
                if (d != null) d();
            }
        }

        private float _wheelStep = 0.03f;
        public float WheelStep
        {
            get { return _wheelStep; }
            set { _wheelStep = value; }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            float step = Math.Max(0.01f, Math.Min(0.25f, _wheelStep));
            SetAndNotify(_value + (e.Delta > 0 ? step : -step));
        }

        private int Pad { get { return Gfx.S(4); } }

        private void UpdateFromX(int x)
        {
            int span = Math.Max(1, ClientSize.Width - Pad * 2);
            SetAndNotify((x - Pad) / (float)span);
        }

        private void SetAndNotify(float v)
        {
            float clamped = Math.Max(0f, Math.Min(1f, v));
            if (Math.Abs(clamped - _value) > 0.0005f)
            {
                _value = clamped;
                Invalidate();
                var h = VolumeChanged;
                if (h != null) h(_value);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            int w = ClientSize.Width;
            int h = ClientSize.Height;

            int pad = Pad;
            int span = Math.Max(1, w - pad * 2);
            float trackH = Math.Max(4f, Gfx.S(6));
            float trackY = (h - trackH) / 2f;
            float fillW = _value * span;

            // Subtle border & track background
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Gfx.FillRound(g, _trackBg, new RectangleF(pad, trackY, span, trackH), Gfx.S(2));
            if (fillW > 1f)
            {
                var fillR = new RectangleF(pad, trackY, fillW, trackH);
                using (var b = new LinearGradientBrush(new RectangleF(pad - 1, trackY, span + 2, trackH), UiPalette.AccentSoft, UiPalette.AccentBright, 0f))
                    Gfx.FillRound(g, b, fillR, Gfx.S(2));
            }

            // Measurement tick marks every 10% (major ticks at 0%, 25%, 50%, 75%, 100%)
            g.SmoothingMode = SmoothingMode.None;
            for (int i = 0; i <= 10; i++)
            {
                int tx = pad + (int)Math.Round(span * (i / 10.0));
                bool major = (i == 0 || i == 5 || i == 10);
                int tickH = major ? Gfx.S(3) : Gfx.S(2);
                int yBot = (int)Math.Ceiling(trackY + trackH) + Gfx.S(2);
                g.DrawLine(_tickPen, tx, yBot, tx, Math.Min(h - 1, yBot + tickH));
            }

            // Vertical line handle (crisp bar, no circle)
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float barW = (_hovered || _dragging) ? Math.Max(3f, Gfx.S(3.5f)) : Math.Max(2.5f, Gfx.S(3));
            float barH = Math.Min(h - 2, trackH + Gfx.S(10));
            float cx = pad + fillW;
            var handle = new RectangleF(cx - barW / 2f, (h - barH) / 2f, barW, barH);
            Gfx.FillRound(g, (_hovered || _dragging) ? _thumbHotBrush : _thumbBrush, handle, barW / 2f);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _trackBg.Dispose();
                _tickPen.Dispose();
                _thumbBrush.Dispose();
                _thumbHotBrush.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Rounded seek bar: gradient progress, thumb appears on hover/drag.</summary>
    public sealed class ModernSeekBar : Control
    {
        private long _durationMs;
        private long _positionMs;
        private bool _dragging;
        private bool _hovered;
        private long _dragPosMs;

        private readonly Brush _trackBg = new SolidBrush(Color.FromArgb(44, 44, 61));
        private readonly Brush _thumbBrush = new SolidBrush(Color.White);
        private readonly Brush _thumbGlow = new SolidBrush(Color.FromArgb(70, UiPalette.AccentBright));

        public event Action<long> SeekCommitted;
        public bool DrawBottomBorder { get; set; }
        public int TrackCenterOffsetY { get; set; }

        public ModernSeekBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = UiPalette.BgDock;
            Height = Gfx.S(18);
            Cursor = Cursors.Hand;
        }

        public void SetProgress(long positionMs, long durationMs)
        {
            _durationMs = Math.Max(0L, durationMs);
            if (!_dragging)
            {
                long clamped = Math.Max(0L, Math.Min(_durationMs, positionMs));
                if (clamped != _positionMs)
                {
                    _positionMs = clamped;
                    Invalidate();
                }
            }
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && _durationMs > 0)
            {
                _dragging = true;
                _dragPosMs = PosFromX(e.X);
                Invalidate();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging && _durationMs > 0)
            {
                _dragPosMs = PosFromX(e.X);
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragging)
            {
                _dragging = false;
                _positionMs = _dragPosMs;
                Invalidate();
                var h = SeekCommitted;
                if (h != null) h(_positionMs);
            }
        }

        private int Pad { get { return Gfx.S(8); } }

        private long PosFromX(int x)
        {
            int span = Math.Max(1, ClientSize.Width - Pad * 2);
            double frac = Math.Max(0.0, Math.Min(1.0, (x - Pad) / (double)span));
            return (long)Math.Round(frac * _durationMs);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            int w = ClientSize.Width;
            int h = ClientSize.Height;

            int pad = Pad;
            bool hot = _hovered || _dragging;
            float trackH = hot ? Gfx.S(5) : Gfx.S(4);
            float cy = TrackCenterOffsetY > 0 ? TrackCenterOffsetY : (h / 2f);
            float trackY = cy - trackH / 2f;
            int span = Math.Max(1, w - pad * 2);

            double frac = _durationMs > 0
                ? Math.Max(0.0, Math.Min(1.0, (_dragging ? _dragPosMs : _positionMs) / (double)_durationMs))
                : 0.0;
            float fillW = (float)(frac * span);

            Gfx.FillRound(g, _trackBg, new RectangleF(pad, trackY, span, trackH), trackH / 2f);
            if (fillW > 1f)
            {
                using (var b = new LinearGradientBrush(new RectangleF(pad - 1, trackY, span + 2, trackH), UiPalette.AccentSoft, UiPalette.AccentBright, 0f))
                    Gfx.FillRound(g, b, new RectangleF(pad, trackY, fillW, trackH), trackH / 2f);
            }

            if (_durationMs > 0 && hot)
            {
                float r = Gfx.S(6.5f);
                float cx = pad + fillW;
                g.FillEllipse(_thumbGlow, cx - r - Gfx.S(3), cy - r - Gfx.S(3), (r + Gfx.S(3)) * 2, (r + Gfx.S(3)) * 2);
                g.FillEllipse(_thumbBrush, cx - r, cy - r, r * 2, r * 2);
            }

            if (DrawBottomBorder && h > 0)
            {
                g.SmoothingMode = SmoothingMode.None;
                using (var p = new Pen(UiPalette.Border))
                    g.DrawLine(p, 0, h - 1, w, h - 1);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _trackBg.Dispose();
                _thumbBrush.Dispose();
                _thumbGlow.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Gradient circular play/pause button used by the Modern Sidebar layout.</summary>
    public sealed class CirclePlayButton : Control
    {
        private bool _isPlaying;
        private bool _hovered;
        private bool _down;

        public bool IsPlaying
        {
            get { return _isPlaying; }
            set { if (_isPlaying != value) { _isPlaying = value; Invalidate(); } }
        }

        public CirclePlayButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Size = new Size(Gfx.S(48), Gfx.S(48));
            Cursor = Cursors.Hand;
            BackColor = UiPalette.BgDock;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; _down = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _down = true; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _down = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);

            float full = Math.Min(ClientSize.Width, ClientSize.Height) - 1;
            float glow = Gfx.S(4);
            float d = full - glow * 2;
            if (_down) d -= Gfx.S(2);
            float x = (ClientSize.Width - d) / 2f;
            float y = (ClientSize.Height - d) / 2f;

            if (_hovered)
            {
                using (var gb = new SolidBrush(Color.FromArgb(45, UiPalette.Accent)))
                    g.FillEllipse(gb, x - glow, y - glow, d + glow * 2, d + glow * 2);
            }
            var circle = new RectangleF(x, y, d, d);
            Color c1 = _hovered ? Color.FromArgb(210, 62, 228) : UiPalette.Accent;
            using (var b = new LinearGradientBrush(circle, c1, UiPalette.AccentSoft, 45f))
                g.FillEllipse(b, circle);

            float cx = ClientSize.Width / 2f;
            float cy = ClientSize.Height / 2f;
            float u = d / 40f;
            if (_isPlaying)
            {
                Gfx.FillRound(g, Brushes.White, new RectangleF(cx - 6.5f * u, cy - 8f * u, 4.5f * u, 16f * u), 1.5f * u);
                Gfx.FillRound(g, Brushes.White, new RectangleF(cx + 2f * u, cy - 8f * u, 4.5f * u, 16f * u), 1.5f * u);
            }
            else
            {
                g.FillPolygon(Brushes.White, new[]
                {
                    new PointF(cx - 5f * u, cy - 9f * u),
                    new PointF(cx + 9f * u, cy),
                    new PointF(cx - 5f * u, cy + 9f * u),
                });
            }
        }
    }
}
