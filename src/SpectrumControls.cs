using System;
using System.Drawing;
using System.Windows.Forms;

namespace BBMusicPlayer
{
    /// <summary>
    /// foobar2000-style full-width spectrum analyzer with dB grid (0dB to -60dB),
    /// crisp vertical bars, and falling peak-hold dots. Zero per-frame GDI allocations.
    /// </summary>
    public sealed class SpectrumAnalyzerControl : Control
    {
        private const int BarCount = 72;
        private readonly float[] _levels = new float[BarCount];
        private readonly float[] _peaks = new float[BarCount];
        private readonly float[] _scratch = new float[BarCount];

        private readonly Pen _gridPen = new Pen(Color.FromArgb(42, 42, 42));
        private readonly Brush _barBrushWhite = new SolidBrush(Color.FromArgb(238, 238, 238));
        private readonly Brush _barBrushWarm = new SolidBrush(Color.FromArgb(240, 170, 95));
        private readonly Brush _peakBrush = new SolidBrush(Color.FromArgb(190, 190, 190));
        private readonly Brush _labelBrush = new SolidBrush(Color.FromArgb(200, 200, 200));
        private readonly Font _labelFont = new Font("Segoe UI", 7.25f, FontStyle.Regular);
        private static readonly string[] DbLabels = { "0dB", "-10dB", "-20dB", "-30dB", "-40dB", "-50dB", "-60dB" };

        public SpectrumAnalyzerControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Black;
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

            g.Clear(Color.Black);

            int labelMarginRight = 42;
            int plotW = Math.Max(10, w - labelMarginRight);
            int topPad = 10;
            int bottomPad = 10;
            int plotH = Math.Max(10, h - topPad - bottomPad);

            // Horizontal dB grid lines + right-aligned labels
            for (int i = 0; i < DbLabels.Length; i++)
            {
                int y = topPad + (int)Math.Round(plotH * (i / 6.0));
                g.DrawLine(_gridPen, 0, y, plotW, y);
                g.DrawString(DbLabels[i], _labelFont, _labelBrush, plotW + 2, y - 6);
            }

            // Bars + peak dots
            float step = (float)plotW / BarCount;
            int barW = Math.Max(1, (int)Math.Floor(step) - 1);

            for (int i = 0; i < BarCount; i++)
            {
                int x = (int)Math.Floor(i * step);
                float lv = _levels[i];
                if (lv > 0.004f)
                {
                    int bh = Math.Max(1, (int)Math.Round(lv * plotH));
                    int y = topPad + plotH - bh;
                    // Subtle warm tint on low-end bass bars like the foobar2000 screenshot
                    var brush = i < 6 ? _barBrushWarm : _barBrushWhite;
                    g.FillRectangle(brush, x, y, barW, bh);
                }

                float pk = _peaks[i];
                if (pk > 0.01f)
                {
                    int py = topPad + plotH - (int)Math.Round(pk * plotH);
                    g.FillRectangle(_peakBrush, x, py, barW, 1);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _gridPen.Dispose();
                _barBrushWhite.Dispose();
                _barBrushWarm.Dispose();
                _peakBrush.Dispose();
                _labelBrush.Dispose();
                _labelFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Compact toolbar spectrum analyzer matching foobar2000's mini visualizer.
    /// </summary>
    public sealed class MiniSpectrumControl : Control
    {
        private const int BarCount = 24;
        private readonly float[] _levels = new float[BarCount];
        private readonly float[] _scratch = new float[BarCount];
        private readonly Brush _warmBrush = new SolidBrush(Color.FromArgb(240, 155, 70));
        private readonly Brush _whiteBrush = new SolidBrush(Color.FromArgb(235, 235, 235));
        private readonly Pen _borderPen = new Pen(Color.FromArgb(160, 160, 160));

        public MiniSpectrumControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Black;
            Size = new Size(138, 24);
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
                float next = target >= cur ? target : Math.Max(0f, cur - 0.08f);
                if (Math.Abs(next - cur) > 0.004f) changed = true;
                _levels[i] = next;
            }
            if (changed) Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            g.Clear(Color.Black);

            int pad = 2;
            int innerW = Math.Max(1, w - pad * 2);
            int innerH = Math.Max(1, h - pad * 2);
            float step = (float)innerW / BarCount;
            int barW = Math.Max(1, (int)Math.Floor(step) - 1);

            for (int i = 0; i < BarCount; i++)
            {
                float lv = _levels[i];
                if (lv <= 0.01f) continue;
                int bh = Math.Max(1, (int)Math.Round(lv * innerH));
                int x = pad + (int)Math.Floor(i * step);
                g.FillRectangle(i < 5 ? _warmBrush : _whiteBrush, x, pad + innerH - bh, barW, bh);
            }
            g.DrawRectangle(_borderPen, 0, 0, w - 1, h - 1);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _warmBrush.Dispose();
                _whiteBrush.Dispose();
                _borderPen.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// foobar2000-style diagonal wedge volume slider.
    /// </summary>
    public sealed class FoobarVolumeControl : Control
    {
        private float _value = 0.85f;
        private bool _dragging;
        private readonly Pen _linePen = new Pen(Color.FromArgb(145, 145, 145), 1f);
        private readonly Brush _thumbBrush = new SolidBrush(Color.FromArgb(0, 120, 215));
        private readonly Pen _thumbBorder = new Pen(Color.FromArgb(0, 90, 170));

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

        public FoobarVolumeControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(92, 24);
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                UpdateFromX(e.X);
            }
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
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            float delta = e.Delta > 0 ? 0.04f : -0.04f;
            SetAndNotify(_value + delta);
        }

        private void UpdateFromX(int x)
        {
            int pad = 6;
            int span = Math.Max(1, ClientSize.Width - pad * 2);
            float v = (x - pad) / (float)span;
            SetAndNotify(v);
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
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            g.Clear(Color.FromArgb(248, 248, 248));

            int pad = 6;
            int yBot = h - 5;
            int yTop = 5;
            // Diagonal ramp line like foobar2000
            g.DrawLine(_linePen, pad, yBot, w - pad, yTop);

            int span = Math.Max(1, w - pad * 2);
            int thumbX = pad + (int)Math.Round(_value * span);
            int thumbW = 9;
            int thumbH = h - 6;
            g.FillRectangle(_thumbBrush, thumbX - thumbW / 2, 3, thumbW, thumbH);
            g.DrawRectangle(_thumbBorder, thumbX - thumbW / 2, 3, thumbW, thumbH);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _linePen.Dispose();
                _thumbBrush.Dispose();
                _thumbBorder.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Full-width foobar2000-style seek bar with zero flicker and clean drag-to-seek.
    /// </summary>
    public sealed class FoobarSeekBar : Control
    {
        private long _durationMs;
        private long _positionMs;
        private bool _dragging;
        private long _dragPosMs;

        private readonly Brush _trackBg = new SolidBrush(Color.FromArgb(228, 228, 228));
        private readonly Pen _trackBorder = new Pen(Color.FromArgb(196, 196, 196));
        private readonly Brush _thumbBrush = new SolidBrush(Color.FromArgb(0, 120, 215));
        private readonly Pen _thumbBorder = new Pen(Color.FromArgb(0, 90, 170));

        public event Action<long> SeekCommitted;

        public bool IsDragging { get { return _dragging; } }

        public FoobarSeekBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = 20;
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
            int pad = 8;
            int span = Math.Max(1, ClientSize.Width - pad * 2);
            double frac = Math.Max(0.0, Math.Min(1.0, (x - pad) / (double)span));
            return (long)Math.Round(frac * _durationMs);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            g.Clear(Color.FromArgb(248, 248, 248));

            int pad = 8;
            int trackH = 5;
            int trackY = (h - trackH) / 2;
            int trackW = Math.Max(1, w - pad * 2);

            g.FillRectangle(_trackBg, pad, trackY, trackW, trackH);
            g.DrawRectangle(_trackBorder, pad, trackY, trackW, trackH);

            double frac = _durationMs > 0
                ? Math.Max(0.0, Math.Min(1.0, (_dragging ? _dragPosMs : _positionMs) / (double)_durationMs))
                : 0.0;
            int thumbX = pad + (int)Math.Round(frac * trackW);
            int thumbW = 9;
            int thumbH = h - 4;
            g.FillRectangle(_thumbBrush, thumbX - thumbW / 2, 2, thumbW, thumbH);
            g.DrawRectangle(_thumbBorder, thumbX - thumbW / 2, 2, thumbW, thumbH);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _trackBg.Dispose();
                _trackBorder.Dispose();
                _thumbBrush.Dispose();
                _thumbBorder.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
