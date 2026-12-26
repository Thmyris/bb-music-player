using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BBMusicPlayer
{
    /// <summary>
    /// Dark virtual owner-drawn track table: O(1) rendering (100k+ tracks), two-line title/artist
    /// rows, rounded hover/selection highlights, equalizer "now playing" marker, ReplayGain column,
    /// sortable headers with arrows, and drag &amp; drop of files/folders.
    /// </summary>
    public sealed class VirtualPlaylistView : Control
    {
        private readonly int HeaderHeight = Gfx.S(34);
        private readonly int RowHeight = Gfx.S(46);
        private readonly int ColIndexWidth = Gfx.S(52);
        private readonly int ColRgWidth = Gfx.S(84);
        private readonly int ColDurationWidth = Gfx.S(72);
        private readonly int ScrollBarWidth = Gfx.S(12);
        private readonly int RowInset = Gfx.S(10);

        private int _scrollOffset;
        private bool _draggingScroll;
        private bool _scrollHover;
        private List<Track> _tracks = new List<Track>();
        private int _selectedIndex = -1;
        private int _hoveredIndex = -1;
        private string _playingTrackId;
        private bool _isPlayingPaused;

        private readonly Font _headerFont = new Font("Segoe UI Semibold", 7.75f);
        private readonly Font _rowFont = new Font("Segoe UI", 9.75f);
        private readonly Font _rowBoldFont = new Font("Segoe UI Semibold", 9.75f);
        private readonly Font _subFont = new Font("Segoe UI", 8.5f);
        private readonly Font _emptyTitleFont = new Font("Segoe UI Semibold", 12f);

        private readonly Brush _windowBg = new SolidBrush(UiPalette.BgWindow);
        private readonly Pen _borderPen = new Pen(UiPalette.Border);
        private readonly Brush _hoverBg = new SolidBrush(UiPalette.BgHover);
        private readonly Brush _selectedBg = new SolidBrush(UiPalette.BgSelected);
        private readonly Brush _accentBrush = new SolidBrush(UiPalette.Accent);
        private readonly Brush _playGlyphBrush = new SolidBrush(UiPalette.AccentBright);
        private readonly Brush _scrollBrush = new SolidBrush(Color.FromArgb(52, 52, 70));
        private readonly Brush _scrollHotBrush = new SolidBrush(Color.FromArgb(84, 84, 108));

        private int _sortColumn = -1;
        private bool _sortAsc = true;

        public string EmptyTitle = "Your playlist is empty";
        public string EmptyHint = "Drop music files or folders here, or press Ctrl+D to add a folder";

        public event Action<int> TrackActivated;
        public event Action<int> SelectionChanged;
        public event Action<int> RemoveRequested;
        public event Action<string[]> FilesDropped;
        public event Action<int, Point> TrackContextMenuRequested;

        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set
            {
                int next = (_tracks.Count == 0) ? -1 : Math.Max(-1, Math.Min(_tracks.Count - 1, value));
                if (next != _selectedIndex)
                {
                    _selectedIndex = next;
                    EnsureVisible(_selectedIndex);
                    Invalidate();
                    var h = SelectionChanged;
                    if (h != null) h(_selectedIndex);
                }
            }
        }

        public Track SelectedTrack
        {
            get { return (_selectedIndex >= 0 && _selectedIndex < _tracks.Count) ? _tracks[_selectedIndex] : null; }
        }

        public VirtualPlaylistView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = UiPalette.BgWindow;
            AllowDrop = true;
        }

        public void SetTracks(List<Track> tracks, string playingTrackId = null)
        {
            _tracks = tracks ?? new List<Track>();
            if (playingTrackId != null) _playingTrackId = playingTrackId;
            if (_selectedIndex >= _tracks.Count) _selectedIndex = _tracks.Count - 1;
            UpdateScrollBar();
            Invalidate();
        }

        public void SetPlayingTrack(string trackId, bool isPaused)
        {
            _playingTrackId = trackId;
            _isPlayingPaused = isPaused;
            Invalidate();
        }

        private int VisibleRowCount { get { return Math.Max(1, (ClientSize.Height - HeaderHeight) / RowHeight); } }
        private int MaxScrollOffset { get { return Math.Max(0, _tracks.Count - VisibleRowCount); } }

        public void EnsureVisible(int index)
        {
            if (index < 0 || index >= _tracks.Count) return;
            int vis = VisibleRowCount;
            if (index < _scrollOffset) _scrollOffset = Math.Max(0, index);
            else if (index >= _scrollOffset + vis) _scrollOffset = Math.Max(0, Math.Min(MaxScrollOffset, index - vis + 1));
        }

        private void UpdateScrollBar()
        {
            _scrollOffset = Math.Max(0, Math.Min(MaxScrollOffset, _scrollOffset));
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); UpdateScrollBar(); }

        private struct Columns
        {
            public int ContentW, TitleX, TitleW, AlbumX, AlbumW, RgX, DurX;
        }

        private Columns ComputeColumns()
        {
            var c = new Columns();
            c.ContentW = Math.Max(Gfx.S(260), ClientSize.Width - ScrollBarWidth);
            int flexW = Math.Max(Gfx.S(180), c.ContentW - RowInset * 2 - ColIndexWidth - ColRgWidth - ColDurationWidth);
            c.TitleX = RowInset + ColIndexWidth;
            c.TitleW = (int)(flexW * 0.56);
            c.AlbumX = c.TitleX + c.TitleW;
            c.AlbumW = flexW - c.TitleW;
            c.RgX = c.AlbumX + c.AlbumW;
            c.DurX = c.RgX + ColRgWidth;
            return c;
        }

        private bool OverScrollBar(int x)
        {
            return MaxScrollOffset > 0 && x >= ClientSize.Width - ScrollBarWidth - Gfx.S(2);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_draggingScroll && MaxScrollOffset > 0)
            {
                int trackH = Math.Max(1, ClientSize.Height - HeaderHeight);
                double frac = Math.Max(0.0, Math.Min(1.0, (e.Y - HeaderHeight) / (double)trackH));
                int next = (int)Math.Round(frac * MaxScrollOffset);
                if (next != _scrollOffset) { _scrollOffset = next; Invalidate(); }
                return;
            }
            bool sh = OverScrollBar(e.X) && e.Y >= HeaderHeight;
            if (sh != _scrollHover) { _scrollHover = sh; Invalidate(); }

            int nextHover = (e.Y >= HeaderHeight && e.X < ClientSize.Width - ScrollBarWidth) ? _scrollOffset + ((e.Y - HeaderHeight) / RowHeight) : -1;
            if (nextHover < 0 || nextHover >= _tracks.Count) nextHover = -1;
            if (nextHover != _hoveredIndex)
            {
                _hoveredIndex = nextHover;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _draggingScroll = false;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoveredIndex != -1 || _scrollHover) { _hoveredIndex = -1; _scrollHover = false; Invalidate(); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (MaxScrollOffset <= 0) return;
            int next = Math.Max(0, Math.Min(MaxScrollOffset, _scrollOffset + (e.Delta > 0 ? -3 : 3)));
            if (next != _scrollOffset) { _scrollOffset = next; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Y < HeaderHeight) { HandleHeaderClick(e.X); return; }
            if (OverScrollBar(e.X))
            {
                _draggingScroll = true;
                return;
            }

            int idx = _scrollOffset + ((e.Y - HeaderHeight) / RowHeight);
            if (idx >= 0 && idx < _tracks.Count)
            {
                SelectedIndex = idx;
                if (e.Button == MouseButtons.Right)
                {
                    var ctx = TrackContextMenuRequested;
                    if (ctx != null) ctx(idx, e.Location);
                }
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Y < HeaderHeight || e.X >= ClientSize.Width - ScrollBarWidth) return;
            int idx = _scrollOffset + ((e.Y - HeaderHeight) / RowHeight);
            if (idx >= 0 && idx < _tracks.Count)
            {
                SelectedIndex = idx;
                var act = TrackActivated;
                if (act != null) act(idx);
            }
        }

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Up:
                case Keys.Down:
                case Keys.Home:
                case Keys.End:
                case Keys.PageUp:
                case Keys.PageDown:
                case Keys.Enter:
                case Keys.Delete:
                    return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_tracks.Count == 0) return;

            int visibleRows = VisibleRowCount;
            if (e.KeyCode == Keys.Down) { SelectedIndex = _selectedIndex < 0 ? 0 : Math.Min(_tracks.Count - 1, _selectedIndex + 1); e.Handled = true; }
            else if (e.KeyCode == Keys.Up) { SelectedIndex = _selectedIndex <= 0 ? 0 : _selectedIndex - 1; e.Handled = true; }
            else if (e.KeyCode == Keys.PageDown) { SelectedIndex = Math.Min(_tracks.Count - 1, Math.Max(0, _selectedIndex) + visibleRows); e.Handled = true; }
            else if (e.KeyCode == Keys.PageUp) { SelectedIndex = Math.Max(0, _selectedIndex - visibleRows); e.Handled = true; }
            else if (e.KeyCode == Keys.Home) { SelectedIndex = 0; e.Handled = true; }
            else if (e.KeyCode == Keys.End) { SelectedIndex = _tracks.Count - 1; e.Handled = true; }
            else if (e.KeyCode == Keys.Enter && _selectedIndex >= 0) { var act = TrackActivated; if (act != null) act(_selectedIndex); e.Handled = true; }
            else if (e.KeyCode == Keys.Delete && _selectedIndex >= 0) { var rem = RemoveRequested; if (rem != null) rem(_selectedIndex); e.Handled = true; }
        }

        protected override void OnDragEnter(DragEventArgs drgevent)
        {
            base.OnDragEnter(drgevent);
            if (drgevent.Data != null && drgevent.Data.GetDataPresent(DataFormats.FileDrop))
                drgevent.Effect = DragDropEffects.Copy;
        }

        protected override void OnDragDrop(DragEventArgs drgevent)
        {
            base.OnDragDrop(drgevent);
            if (drgevent.Data != null && drgevent.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var paths = drgevent.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths != null && paths.Length > 0)
                {
                    var h = FilesDropped;
                    if (h != null) h(paths);
                }
            }
        }

        private void HandleHeaderClick(int x)
        {
            var c = ComputeColumns();
            int col = -1;
            if (x >= c.TitleX && x < c.AlbumX) col = 1;
            else if (x >= c.AlbumX && x < c.RgX) col = 2;
            else if (x >= c.DurX && x < c.ContentW) col = 3;

            if (col < 0 || _tracks.Count <= 1) return;
            if (_sortColumn == col) _sortAsc = !_sortAsc;
            else { _sortColumn = col; _sortAsc = true; }

            int dir = _sortAsc ? 1 : -1;
            _tracks.Sort((a, b) =>
            {
                if (col == 1) return dir * StringComparer.OrdinalIgnoreCase.Compare(a.DisplayTitle, b.DisplayTitle);
                if (col == 2)
                {
                    int r = StringComparer.OrdinalIgnoreCase.Compare(a.Album ?? "", b.Album ?? "");
                    return dir * (r != 0 ? r : StringComparer.OrdinalIgnoreCase.Compare(a.Artist ?? "", b.Artist ?? ""));
                }
                return dir * a.DurationMs.CompareTo(b.DurationMs);
            });
            Invalidate();
        }

        private void DrawHeaderLabel(Graphics g, string text, int col, Rectangle r, bool rightAlign)
        {
            bool sorted = _sortColumn == col;
            Color color = sorted ? UiPalette.TextPrimary : UiPalette.TextMuted;
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | (rightAlign ? TextFormatFlags.Right : TextFormatFlags.Left);
            TextRenderer.DrawText(g, text, _headerFont, r, color, flags);
            if (!sorted) return;

            int tw = TextRenderer.MeasureText(g, text, _headerFont, r.Size, TextFormatFlags.NoPadding).Width;
            float ax = rightAlign ? r.Right - tw - Gfx.S(12) : r.X + tw + Gfx.S(8);
            float ay = r.Y + r.Height / 2f;
            float s = Gfx.S(3.5f);
            var prev = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(UiPalette.AccentBright))
            {
                if (_sortAsc)
                    g.FillPolygon(b, new[] { new PointF(ax - s, ay + s * 0.6f), new PointF(ax + s, ay + s * 0.6f), new PointF(ax, ay - s * 0.8f) });
                else
                    g.FillPolygon(b, new[] { new PointF(ax - s, ay - s * 0.6f), new PointF(ax + s, ay - s * 0.6f), new PointF(ax, ay + s * 0.8f) });
            }
            g.SmoothingMode = prev;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int h = ClientSize.Height;
            var c = ComputeColumns();

            g.FillRectangle(_windowBg, 0, 0, ClientSize.Width, h);

            // Header
            int hx0 = RowInset;
            TextRenderer.DrawText(g, "#", _headerFont, new Rectangle(hx0, 0, ColIndexWidth, HeaderHeight), UiPalette.TextMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            DrawHeaderLabel(g, "TITLE", 1, new Rectangle(c.TitleX + Gfx.S(4), 0, c.TitleW - Gfx.S(8), HeaderHeight), false);
            DrawHeaderLabel(g, "ALBUM", 2, new Rectangle(c.AlbumX + Gfx.S(4), 0, c.AlbumW - Gfx.S(8), HeaderHeight), false);
            TextRenderer.DrawText(g, "GAIN", _headerFont, new Rectangle(c.RgX, 0, ColRgWidth - Gfx.S(8), HeaderHeight), UiPalette.TextMuted,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            DrawHeaderLabel(g, "TIME", 3, new Rectangle(c.DurX, 0, ColDurationWidth - Gfx.S(12), HeaderHeight), true);
            g.DrawLine(_borderPen, RowInset, HeaderHeight - 1, c.ContentW - RowInset, HeaderHeight - 1);

            if (_tracks.Count == 0)
            {
                PaintEmptyState(g, new Rectangle(0, HeaderHeight, ClientSize.Width, Math.Max(60, h - HeaderHeight)));
                return;
            }

            var oldClip = g.Clip;
            g.SetClip(new Rectangle(0, HeaderHeight, ClientSize.Width, Math.Max(0, h - HeaderHeight)));

            int firstRow = _scrollOffset;
            int visibleCount = ((h - HeaderHeight) / RowHeight) + 2;
            int lastRow = Math.Min(_tracks.Count - 1, firstRow + visibleCount);
            float radius = Gfx.S(8);

            for (int i = firstRow; i <= lastRow; i++)
            {
                int y = HeaderHeight + (i - firstRow) * RowHeight;
                var tr = _tracks[i];
                bool isSelected = (i == _selectedIndex);
                bool isHovered = (i == _hoveredIndex);
                bool isPlaying = !string.IsNullOrEmpty(_playingTrackId) && string.Equals(tr.Id, _playingTrackId, StringComparison.Ordinal);

                var rowRect = new RectangleF(RowInset, y + Gfx.S(2), c.ContentW - RowInset * 2, RowHeight - Gfx.S(4));
                if (isSelected || isHovered)
                {
                    var prev = g.SmoothingMode;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    Gfx.FillRound(g, isSelected ? _selectedBg : _hoverBg, rowRect, radius);
                    if (isSelected)
                        Gfx.FillRound(g, _accentBrush, new RectangleF(rowRect.X, rowRect.Y + Gfx.S(10), Gfx.S(3), rowRect.Height - Gfx.S(20)), Gfx.S(1.5f));
                    g.SmoothingMode = prev;
                }

                int cy = y + RowHeight / 2;
                if (isPlaying)
                {
                    PaintPlayingMarker(g, RowInset + ColIndexWidth / 2, cy);
                }
                else
                {
                    TextRenderer.DrawText(g, (i + 1).ToString(), _subFont, new Rectangle(RowInset, y, ColIndexWidth, RowHeight),
                        UiPalette.TextMuted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }

                // Title (line 1) + artist (line 2)
                int lineH = Gfx.S(19);
                int textX = c.TitleX + Gfx.S(4);
                int textW = c.TitleW - Gfx.S(12);
                Color titleColor = isPlaying ? UiPalette.AccentBright : UiPalette.TextHeading;
                TextRenderer.DrawText(g, tr.DisplayTitle, isPlaying ? _rowBoldFont : _rowFont,
                    new Rectangle(textX, cy - lineH, textW, lineH), titleColor,
                    TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                string artist = string.IsNullOrWhiteSpace(tr.Artist) ? "Unknown artist" : tr.Artist.Trim();
                TextRenderer.DrawText(g, artist, _subFont,
                    new Rectangle(textX, cy + Gfx.S(1), textW, lineH), isSelected ? UiPalette.TextSecondary : UiPalette.TextMuted,
                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                string album = string.IsNullOrWhiteSpace(tr.Album) ? "\u2014" : tr.Album.Trim();
                TextRenderer.DrawText(g, album, _subFont,
                    new Rectangle(c.AlbumX + Gfx.S(4), y, c.AlbumW - Gfx.S(12), RowHeight),
                    isSelected ? UiPalette.TextPrimary : UiPalette.TextSecondary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                PaintGainChip(g, tr, new Rectangle(c.RgX, y, ColRgWidth - Gfx.S(8), RowHeight));

                TextRenderer.DrawText(g, AppStore.FormatDuration(tr.DurationMs), _subFont,
                    new Rectangle(c.DurX, y, ColDurationWidth - Gfx.S(12), RowHeight),
                    UiPalette.TextSecondary,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }

            g.Clip = oldClip;

            // Rounded overlay scrollbar (only when scrollable)
            if (MaxScrollOffset > 0)
            {
                int trackTop = HeaderHeight + Gfx.S(4);
                int trackH = Math.Max(20, h - HeaderHeight - Gfx.S(8));
                int thumbH = Math.Max(Gfx.S(32), (int)(trackH * (VisibleRowCount / (double)_tracks.Count)));
                int thumbY = trackTop + (int)((trackH - thumbH) * (_scrollOffset / (double)MaxScrollOffset));
                int tw = (_scrollHover || _draggingScroll) ? Gfx.S(8) : Gfx.S(5);
                var prev = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Gfx.FillRound(g, (_scrollHover || _draggingScroll) ? _scrollHotBrush : _scrollBrush,
                    new RectangleF(ClientSize.Width - Gfx.S(3) - tw, thumbY, tw, thumbH), tw / 2f);
                g.SmoothingMode = prev;
            }
        }

        private void PaintPlayingMarker(Graphics g, int cx, int cy)
        {
            var prev = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float bw = Gfx.S(3);
            float gap = Gfx.S(2);
            if (_isPlayingPaused)
            {
                Gfx.FillRound(g, _playGlyphBrush, new RectangleF(cx - bw - gap / 2f, cy - Gfx.S(6), bw, Gfx.S(12)), bw / 2f);
                Gfx.FillRound(g, _playGlyphBrush, new RectangleF(cx + gap / 2f, cy - Gfx.S(6), bw, Gfx.S(12)), bw / 2f);
            }
            else
            {
                float[] heights = { 8f, 14f, 6f, 11f };
                float total = heights.Length * bw + (heights.Length - 1) * gap;
                float x = cx - total / 2f;
                float baseY = cy + Gfx.S(7);
                foreach (float hh in heights)
                {
                    float bh = Gfx.S(hh);
                    Gfx.FillRound(g, _playGlyphBrush, new RectangleF(x, baseY - bh, bw, bh), bw / 2f);
                    x += bw + gap;
                }
            }
            g.SmoothingMode = prev;
        }

        private void PaintGainChip(Graphics g, Track tr, Rectangle cell)
        {
            if (tr.ReplayGain == null || !tr.ReplayGain.HasAnyGain)
            {
                TextRenderer.DrawText(g, "\u2014", _subFont, cell, Color.FromArgb(72, 74, 94),
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                return;
            }
            float gVal = tr.ReplayGain.TrackGainDb ?? tr.ReplayGain.AlbumGainDb ?? 0f;
            string text = string.Format("{0:+0.0;-0.0;+0.0} dB", gVal);
            int tw = TextRenderer.MeasureText(g, text, _subFont, cell.Size, TextFormatFlags.NoPadding).Width;
            int chipW = tw + Gfx.S(14);
            int chipH = Gfx.S(20);
            var chip = new RectangleF(cell.Right - chipW, cell.Y + (cell.Height - chipH) / 2f, chipW, chipH);
            var prev = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(Color.FromArgb(38, UiPalette.Accent)))
                Gfx.FillRound(g, b, chip, chipH / 2f);
            g.SmoothingMode = prev;
            TextRenderer.DrawText(g, text, _subFont, Rectangle.Round(chip), UiPalette.AccentBright,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }

        private void PaintEmptyState(Graphics g, Rectangle area)
        {
            int circle = Gfx.S(72);
            int blockH = circle + Gfx.S(70);
            int top = area.Y + Math.Max(Gfx.S(16), (area.Height - blockH) / 2 - Gfx.S(20));
            int cx = area.X + area.Width / 2;

            var prev = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var cr = new Rectangle(cx - circle / 2, top, circle, circle);
            using (var b = new LinearGradientBrush(cr, Color.FromArgb(60, UiPalette.Accent), Color.FromArgb(40, UiPalette.AccentSoft), 45f))
                g.FillEllipse(b, cr);
            using (var p = new Pen(Color.FromArgb(90, UiPalette.AccentBright), 1.2f))
                g.DrawEllipse(p, cr);
            g.SmoothingMode = prev;
            int gs = (int)(circle * 0.42f);
            GlyphPainter.Draw(g, Glyph.Music, new RectangleF(cx - gs / 2f, top + (circle - gs) / 2f, gs, gs), UiPalette.AccentBright);

            TextRenderer.DrawText(g, EmptyTitle, _emptyTitleFont,
                new Rectangle(area.X, top + circle + Gfx.S(14), area.Width, Gfx.S(28)), UiPalette.TextHeading,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, EmptyHint, _rowFont,
                new Rectangle(area.X + Gfx.S(20), top + circle + Gfx.S(44), area.Width - Gfx.S(40), Gfx.S(24)), UiPalette.TextMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _headerFont.Dispose();
                _rowFont.Dispose();
                _rowBoldFont.Dispose();
                _subFont.Dispose();
                _emptyTitleFont.Dispose();
                _windowBg.Dispose();
                _borderPen.Dispose();
                _hoverBg.Dispose();
                _selectedBg.Dispose();
                _accentBrush.Dispose();
                _playGlyphBrush.Dispose();
                _scrollBrush.Dispose();
                _scrollHotBrush.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Sidebar track card: generated art tile, title and artist, then a compact
    /// metadata list (album, year, genre, format, ReplayGain).
    /// </summary>
    public sealed class TrackInfoCard : Control
    {
        private Track _track;
        private readonly List<KeyValuePair<string, string>> _rows = new List<KeyValuePair<string, string>>();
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
                    if (track.SampleRate > 0) tech += " \u00B7 " + (track.SampleRate / 1000.0).ToString("0.#") + "kHz";
                    _rows.Add(new KeyValuePair<string, string>("Format", tech));
                }
                if (track.ReplayGain != null && track.ReplayGain.HasAnyGain)
                {
                    if (track.ReplayGain.TrackGainDb.HasValue)
                        _rows.Add(new KeyValuePair<string, string>("RG Track", string.Format("{0:+0.00;-0.00;+0.00} dB", track.ReplayGain.TrackGainDb.Value)));
                    if (track.ReplayGain.AlbumGainDb.HasValue)
                        _rows.Add(new KeyValuePair<string, string>("RG Album", string.Format("{0:+0.00;-0.00;+0.00} dB", track.ReplayGain.AlbumGainDb.Value)));
                }
            }
            Invalidate();
        }

        private void AddIfAny(string key, string val)
        {
            if (!string.IsNullOrWhiteSpace(val)) _rows.Add(new KeyValuePair<string, string>(key, val));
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
