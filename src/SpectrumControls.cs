using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BBMusicPlayer
{
    public static class UiPalette
    {
        public static readonly Color BgWindow = Color.FromArgb(14, 16, 21);
        public static readonly Color BgSidebar = Color.FromArgb(19, 21, 27);
        public static readonly Color BgSurface = Color.FromArgb(22, 24, 31);
        public static readonly Color BgSurfaceAlt = Color.FromArgb(28, 31, 41);
        public static readonly Color BgHover = Color.FromArgb(34, 38, 50);
        public static readonly Color BgSelected = Color.FromArgb(44, 27, 54);
        public static readonly Color Border = Color.FromArgb(40, 44, 58);
        public static readonly Color Accent = Color.FromArgb(192, 38, 211);      // BarkBark Music magenta #C026D3
        public static readonly Color AccentBright = Color.FromArgb(232, 121, 249); // #E879F9
        public static readonly Color AccentSoft = Color.FromArgb(124, 58, 237);  // #7C3AED violet
        public static readonly Color TextHeading = Color.FromArgb(245, 246, 250);
        public static readonly Color TextPrimary = Color.FromArgb(220, 224, 235);
        public static readonly Color TextMuted = Color.FromArgb(138, 144, 164);
    }

    /// <summary>
    /// Modern anti-aliased dark FFT spectrum visualizer with magenta-to-violet gradient bars
    /// and gently falling peak caps. Zero per-frame GDI allocations.
    /// </summary>
    public sealed class SpectrumAnalyzerControl : Control
    {
        private const int BarCount = 64;
        private readonly float[] _levels = new float[BarCount];
        private readonly float[] _peaks = new float[BarCount];
        private readonly float[] _scratch = new float[BarCount];

        private readonly Pen _gridPen = new Pen(Color.FromArgb(28, 31, 42));
        private readonly Brush _barBrushLow = new SolidBrush(UiPalette.Accent);
        private readonly Brush _barBrushMid = new SolidBrush(Color.FromArgb(168, 50, 226));
        private readonly Brush _barBrushHigh = new SolidBrush(UiPalette.AccentSoft);
        private readonly Brush _peakBrush = new SolidBrush(UiPalette.AccentBright);
        private readonly Brush _labelBrush = new SolidBrush(Color.FromArgb(95, 102, 124));
        private readonly Font _labelFont = new Font("Segoe UI", 7.25f, FontStyle.Regular);

        public SpectrumAnalyzerControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = UiPalette.BgWindow;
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

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            if (w <= 4 || h <= 4) return;

            g.Clear(UiPalette.BgWindow);

            int padX = 14;
            int topPad = 8;
            int bottomPad = 8;
            int plotW = Math.Max(10, w - padX * 2);
            int plotH = Math.Max(10, h - topPad - bottomPad);

            // Subtle horizontal guide lines
            for (int i = 1; i <= 3; i++)
            {
                int y = topPad + (int)(plotH * (i / 4.0));
                g.DrawLine(_gridPen, padX, y, padX + plotW, y);
            }

            float step = (float)plotW / BarCount;
            int barW = Math.Max(2, (int)Math.Floor(step) - 2);

            for (int i = 0; i < BarCount; i++)
            {
                int x = padX + (int)Math.Floor(i * step);
                float lv = _levels[i];
                if (lv > 0.004f)
                {
                    int bh = Math.Max(2, (int)Math.Round(lv * plotH));
                    int y = topPad + plotH - bh;
                    Brush b = i < BarCount / 3 ? _barBrushLow : (i < (BarCount * 2) / 3 ? _barBrushMid : _barBrushHigh);
                    g.FillRectangle(b, x, y, barW, bh);
                }
                else
                {
                    // Subtle resting baseline tick
                    g.FillRectangle(_gridPen.Brush, x, topPad + plotH - 2, barW, 2);
                }

                float pk = _peaks[i];
                if (pk > 0.015f)
                {
                    int py = topPad + plotH - (int)Math.Round(pk * plotH);
                    g.FillRectangle(_peakBrush, x, Math.Max(topPad, py - 2), barW, 2);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _gridPen.Dispose();
                _barBrushLow.Dispose();
                _barBrushMid.Dispose();
                _barBrushHigh.Dispose();
                _peakBrush.Dispose();
                _labelBrush.Dispose();
                _labelFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Modern dark horizontal volume slider with filled magenta track and circular thumb.
    /// </summary>
    public sealed class ModernVolumeSlider : Control
    {
        private float _value = 0.85f;
        private bool _dragging;
        private bool _hovered;

        private readonly Brush _trackBg = new SolidBrush(Color.FromArgb(46, 50, 66));
        private readonly Brush _trackFill = new SolidBrush(UiPalette.Accent);
        private readonly Brush _thumbBrush = new SolidBrush(Color.White);
        private readonly Pen _thumbRing = new Pen(UiPalette.Accent, 1.5f);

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
            BackColor = UiPalette.BgSurface;
            Size = new Size(106, 24);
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

        private void UpdateFromX(int x)
        {
            int pad = 8;
            int span = Math.Max(1, ClientSize.Width - pad * 2);
            SetAndNotify((x - pad) / (float)span);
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
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            g.Clear(UiPalette.BgSurface);

            int pad = 8;
            int trackH = 4;
            int trackY = (h - trackH) / 2;
            int span = Math.Max(1, w - pad * 2);
            int fillW = (int)Math.Round(_value * span);

            g.FillRectangle(_trackBg, pad, trackY, span, trackH);
            if (fillW > 0) g.FillRectangle(_trackFill, pad, trackY, fillW, trackH);

            int r = (_hovered || _dragging) ? 6 : 5;
            int cx = pad + fillW;
            int cy = h / 2;
            g.FillEllipse(_thumbBrush, cx - r, cy - r, r * 2, r * 2);
            g.DrawEllipse(_thumbRing, cx - r, cy - r, r * 2, r * 2);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _trackBg.Dispose();
                _trackFill.Dispose();
                _thumbBrush.Dispose();
                _thumbRing.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Full-width modern dark seek bar with magenta progress fill and circular thumb.
    /// </summary>
    public sealed class ModernSeekBar : Control
    {
        private long _durationMs;
        private long _positionMs;
        private bool _dragging;
        private bool _hovered;
        private long _dragPosMs;

        private readonly Brush _trackBg = new SolidBrush(Color.FromArgb(42, 46, 62));
        private readonly Brush _trackFill = new SolidBrush(UiPalette.Accent);
        private readonly Brush _thumbBrush = new SolidBrush(Color.White);
        private readonly Pen _thumbRing = new Pen(UiPalette.AccentBright, 1.5f);

        public event Action<long> SeekCommitted;

        public ModernSeekBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = UiPalette.BgSurface;
            Height = 16;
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

        private long PosFromX(int x)
        {
            int pad = 12;
            int span = Math.Max(1, ClientSize.Width - pad * 2);
            double frac = Math.Max(0.0, Math.Min(1.0, (x - pad) / (double)span));
            return (long)Math.Round(frac * _durationMs);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            g.Clear(UiPalette.BgSurface);

            int pad = 12;
            int trackH = (_hovered || _dragging) ? 5 : 4;
            int trackY = (h - trackH) / 2;
            int span = Math.Max(1, w - pad * 2);

            double frac = _durationMs > 0
                ? Math.Max(0.0, Math.Min(1.0, (_dragging ? _dragPosMs : _positionMs) / (double)_durationMs))
                : 0.0;
            int fillW = (int)Math.Round(frac * span);

            g.FillRectangle(_trackBg, pad, trackY, span, trackH);
            if (fillW > 0) g.FillRectangle(_trackFill, pad, trackY, fillW, trackH);

            if (_durationMs > 0)
            {
                int r = (_hovered || _dragging) ? 6 : 4;
                int cx = pad + fillW;
                int cy = h / 2;
                g.FillEllipse(_thumbBrush, cx - r, cy - r, r * 2, r * 2);
                g.DrawEllipse(_thumbRing, cx - r, cy - r, r * 2, r * 2);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _trackBg.Dispose();
                _trackFill.Dispose();
                _thumbBrush.Dispose();
                _thumbRing.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Crisp circular play/pause accent button with anti-aliased vector glyph.
    /// </summary>
    public sealed class CirclePlayButton : Control
    {
        private bool _isPlaying;
        private bool _hovered;
        private readonly Brush _bgNormal = new SolidBrush(UiPalette.Accent);
        private readonly Brush _bgHover = new SolidBrush(Color.FromArgb(212, 58, 230));

        public bool IsPlaying
        {
            get { return _isPlaying; }
            set { if (_isPlaying != value) { _isPlaying = value; Invalidate(); } }
        }

        public CirclePlayButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(42, 42);
            Cursor = Cursors.Hand;
            BackColor = UiPalette.BgSurface;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(UiPalette.BgSurface);

            int d = Math.Min(ClientSize.Width, ClientSize.Height) - 2;
            int x = (ClientSize.Width - d) / 2;
            int y = (ClientSize.Height - d) / 2;
            g.FillEllipse(_hovered ? _bgHover : _bgNormal, x, y, d, d);

            int cx = ClientSize.Width / 2;
            int cy = ClientSize.Height / 2;
            if (_isPlaying)
            {
                g.FillRectangle(Brushes.White, cx - 5, cy - 7, 3.5f, 14f);
                g.FillRectangle(Brushes.White, cx + 1.5f, cy - 7, 3.5f, 14f);
            }
            else
            {
                var pts = new[]
                {
                    new PointF(cx - 4f, cy - 7.5f),
                    new PointF(cx + 8f, cy),
                    new PointF(cx - 4f, cy + 7.5f),
                };
                g.FillPolygon(Brushes.White, pts);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _bgNormal.Dispose();
                _bgHover.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
