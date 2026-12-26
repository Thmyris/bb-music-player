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
    /// Transparent FFT spectrum visualizer: magenta-to-violet gradient bars with rounded tops,
    /// falling peak caps and a soft mirrored reflection. Brushes are cached per size, so frames
    /// allocate no GDI objects.
    /// </summary>
    public sealed class SpectrumAnalyzerControl : Control
    {
        private const int BarCount = 64;
        private readonly float[] _levels = new float[BarCount];
        private readonly float[] _peaks = new float[BarCount];
        private readonly float[] _scratch = new float[BarCount];

        private readonly Brush _restBrush = new SolidBrush(Color.FromArgb(46, 40, 62));
        private readonly Brush _peakBrush = new SolidBrush(UiPalette.AccentBright);
        private LinearGradientBrush _barBrush;
        private LinearGradientBrush _reflectBrush;
        private Size _brushSize;

        public SpectrumAnalyzerControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        public void UpdateFromEngine(AudioEngine engine)
        {
            if (engine != null) engine.ComputeSpectrum(_scratch);
            else Array.Clear(_scratch, 0, _scratch.Length);

            bool changed = false;
            for (int i = 0; i < BarCount; i++)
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

        private void EnsureBrushes(int top, int baseY, int reflectH)
        {
            var size = new Size(ClientSize.Width, ClientSize.Height);
            if (_barBrush != null && size == _brushSize) return;
            if (_barBrush != null) _barBrush.Dispose();
            if (_reflectBrush != null) _reflectBrush.Dispose();

            _barBrush = new LinearGradientBrush(new Rectangle(0, top - 1, 10, Math.Max(2, baseY - top + 2)), Color.White, Color.White, 90f);
            _barBrush.InterpolationColors = new ColorBlend
            {
                Colors = new[] { Color.FromArgb(244, 171, 252), UiPalette.Accent, UiPalette.AccentSoft },
                Positions = new[] { 0f, 0.45f, 1f },
            };
            _reflectBrush = new LinearGradientBrush(new Rectangle(0, baseY, 10, Math.Max(2, reflectH + 1)),
                Color.FromArgb(70, UiPalette.AccentSoft), Color.FromArgb(0, UiPalette.AccentSoft), 90f);
            _brushSize = size;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            if (w <= 8 || h <= 8) return;

            int padX = Gfx.S(8);
            int top = Gfx.S(14);
            int bottom = Gfx.S(6);
            int usable = Math.Max(10, h - top - bottom);
            int plotH = (int)(usable * 0.80f);
            int reflectH = usable - plotH;
            int baseY = top + plotH;
            EnsureBrushes(top, baseY, reflectH);

            int plotW = Math.Max(10, w - padX * 2);
            float step = (float)plotW / BarCount;
            int gap = step >= 6 ? 2 : 1;
            int barW = Math.Max(2, (int)Math.Floor(step) - gap);

            for (int i = 0; i < BarCount; i++)
            {
                int x = padX + (int)Math.Floor(i * step);
                float lv = _levels[i];
                if (lv > 0.004f)
                {
                    int bh = Math.Max(2, (int)Math.Round(lv * plotH));
                    g.FillRectangle(_barBrush, x, baseY - bh, barW, bh);
                    int rh = Math.Min(reflectH, (int)Math.Round(bh * 0.35f));
                    if (rh > 0) g.FillRectangle(_reflectBrush, x, baseY + 1, barW, rh);
                }
                else
                {
                    g.FillRectangle(_restBrush, x, baseY - 2, barW, 2);
                }

                float pk = _peaks[i];
                if (pk > 0.015f)
                {
                    int py = baseY - (int)Math.Round(pk * plotH);
                    g.FillRectangle(_peakBrush, x, Math.Max(top, py - 3), barW, 2);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _restBrush.Dispose();
                _peakBrush.Dispose();
                if (_barBrush != null) _barBrush.Dispose();
                if (_reflectBrush != null) _reflectBrush.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Thin rounded volume slider with a gradient fill and a white thumb.</summary>
    public sealed class ModernVolumeSlider : Control
    {
        private float _value = 0.85f;
        private bool _dragging;
        private bool _hovered;

        private readonly Brush _trackBg = new SolidBrush(Color.FromArgb(48, 48, 66));
        private readonly Brush _thumbBrush = new SolidBrush(Color.White);

        public event Action<float> VolumeChanged;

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
            BackColor = UiPalette.BgDock;
            Size = new Size(Gfx.S(110), Gfx.S(24));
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
            _dragging = false;
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            SetAndNotify(_value + (e.Delta > 0 ? 0.04f : -0.04f));
        }

        private int Pad { get { return Gfx.S(8); } }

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
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            int w = ClientSize.Width;
            int h = ClientSize.Height;

            int pad = Pad;
            float trackH = Gfx.S(4);
            float trackY = (h - trackH) / 2f;
            int span = Math.Max(1, w - pad * 2);
            float fillW = _value * span;

            Gfx.FillRound(g, _trackBg, new RectangleF(pad, trackY, span, trackH), trackH / 2f);
            if (fillW > 1f)
            {
                var fillR = new RectangleF(pad, trackY, fillW, trackH);
                using (var b = new LinearGradientBrush(new RectangleF(pad - 1, trackY, span + 2, trackH), UiPalette.AccentSoft, UiPalette.AccentBright, 0f))
                    Gfx.FillRound(g, b, fillR, trackH / 2f);
            }

            float r = (_hovered || _dragging) ? Gfx.S(7) : Gfx.S(5.5f);
            float cx = pad + fillW;
            float cy = h / 2f;
            g.FillEllipse(_thumbBrush, cx - r, cy - r, r * 2, r * 2);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _trackBg.Dispose();
                _thumbBrush.Dispose();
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
            float trackY = (h - trackH) / 2f;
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
                float cy = h / 2f;
                g.FillEllipse(_thumbGlow, cx - r - Gfx.S(3), cy - r - Gfx.S(3), (r + Gfx.S(3)) * 2, (r + Gfx.S(3)) * 2);
                g.FillEllipse(_thumbBrush, cx - r, cy - r, r * 2, r * 2);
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

    /// <summary>Gradient circular play/pause button with a soft hover glow.</summary>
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
                using (var gb = new SolidBrush(Color.FromArgb(55, UiPalette.Accent)))
                    g.FillEllipse(gb, x - glow, y - glow, d + glow * 2, d + glow * 2);
            }
            var circle = new RectangleF(x, y, d, d);
            Color c1 = _hovered ? Color.FromArgb(214, 70, 232) : UiPalette.Accent;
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
