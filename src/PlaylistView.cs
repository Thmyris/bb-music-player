using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace BBMusicPlayer
{
    /// <summary>
    /// Dense foobar-style virtual track table: single-line rows, resizable columns (drag the header
    /// dividers), sortable headers, playing marker column, overlay scrollbar, and file drag &amp; drop.
    /// Rendering is O(visible rows), so 100k+ tracks stay smooth.
    /// </summary>
    public sealed class VirtualPlaylistView : Control
    {
        private sealed class Column
        {
            public readonly string Header;
            public int Width;
            public readonly int MinWidth;
            public readonly bool Right;
            public readonly int SortKey;

            public Column(string header, int width, int minWidth, bool right, int sortKey)
            {
                Header = header; Width = width; MinWidth = minWidth; Right = right; SortKey = sortKey;
            }
        }

        private const int ColPlaying = 0, ColTitle = 1, ColDuration = 2, ColArtist = 3, ColGain = 4;
        private const int SortTitle = 1, SortArtist = 2, SortDuration = 3, SortGain = 4;

        private readonly Column[] _cols =
        {
            new Column("", Gfx.S(24), Gfx.S(18), false, -1),
            new Column("Title / track artist", Gfx.S(400), Gfx.S(80), false, SortTitle),
            new Column("Duration", Gfx.S(64), Gfx.S(44), true, SortDuration),
            new Column("Artist / album", Gfx.S(230), Gfx.S(60), false, SortArtist),
            new Column("Gain", Gfx.S(70), Gfx.S(40), true, SortGain),
        };

        private readonly int HeaderHeight = Gfx.S(22);
        private readonly int RowHeight = Gfx.S(21);
        private readonly int ScrollBarWidth = Gfx.S(12);
        private readonly int CellPad = Gfx.S(6);
        private readonly int DividerGrab = Gfx.S(4);

        private int _scrollOffset;
        private bool _draggingScroll;
        private bool _scrollHover;
        private List<Track> _tracks = new List<Track>();
        private int _selectedIndex = -1;
        private int _hoveredIndex = -1;
        private string _playingTrackId;
        private bool _isPlayingPaused;

        private int _resizeCol = -1;
        private int _resizeStartX;
        private int _resizeStartW;
        private int _dividerHover = -1;

        private readonly Font _headerFont = new Font("Segoe UI", 8.25f);
        private readonly Font _rowFont = new Font("Segoe UI", 9f);
        private readonly Font _rowBoldFont = new Font("Segoe UI Semibold", 9f);

        private readonly Brush _windowBg = new SolidBrush(UiPalette.BgWindow);
        private readonly Brush _headerBg = new SolidBrush(UiPalette.BgHeader);
        private readonly Pen _borderPen = new Pen(UiPalette.Border);
        private readonly Brush _hoverBg = new SolidBrush(UiPalette.BgHover);
        private readonly Brush _selectedBg = new SolidBrush(UiPalette.BgSelected);
        private readonly Pen _focusPen = new Pen(Color.FromArgb(150, UiPalette.Accent));
        private readonly Brush _playGlyphBrush = new SolidBrush(UiPalette.AccentBright);
        private readonly Brush _scrollTrackBrush = new SolidBrush(Color.FromArgb(20, 20, 28));
        private readonly Brush _scrollBrush = new SolidBrush(Color.FromArgb(58, 58, 78));
        private readonly Brush _scrollHotBrush = new SolidBrush(Color.FromArgb(90, 90, 116));

        private int _sortKey = -1;
        private bool _sortAsc = true;

        public string EmptyTitle = "Playlist is empty";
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

        private int ColumnX(int col)
        {
            int x = 0;
            for (int i = 0; i < col; i++) x += _cols[i].Width;
            return x;
        }

        private int HitDivider(int x)
        {
            int edge = 0;
            for (int i = 0; i < _cols.Length; i++)
            {
                edge += _cols[i].Width;
                if (Math.Abs(x - edge) <= DividerGrab) return i;
            }
            return -1;
        }

        private int HitColumn(int x)
        {
            int edge = 0;
            for (int i = 0; i < _cols.Length; i++)
            {
                if (x >= edge && x < edge + _cols[i].Width) return i;
                edge += _cols[i].Width;
            }
            return -1;
        }

        private bool OverScrollBar(int x)
        {
            return MaxScrollOffset > 0 && x >= ClientSize.Width - ScrollBarWidth;
        }

        private int RowAt(int y)
        {
            if (y < HeaderHeight) return -1;
            int idx = _scrollOffset + ((y - HeaderHeight) / RowHeight);
            return idx >= 0 && idx < _tracks.Count ? idx : -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_resizeCol >= 0)
            {
                var col = _cols[_resizeCol];
                int w = Math.Max(col.MinWidth, _resizeStartW + (e.X - _resizeStartX));
                if (w != col.Width) { col.Width = w; Invalidate(); }
                return;
            }
            if (_draggingScroll && MaxScrollOffset > 0)
            {
                int trackH = Math.Max(1, ClientSize.Height - HeaderHeight);
                double frac = Math.Max(0.0, Math.Min(1.0, (e.Y - HeaderHeight) / (double)trackH));
                int next = (int)Math.Round(frac * MaxScrollOffset);
                if (next != _scrollOffset) { _scrollOffset = next; Invalidate(); }
                return;
            }

            int dh = e.Y < HeaderHeight ? HitDivider(e.X) : -1;
            if (dh != _dividerHover) { _dividerHover = dh; Invalidate(new Rectangle(0, 0, ClientSize.Width, HeaderHeight)); }
            Cursor = dh >= 0 ? Cursors.VSplit : Cursors.Default;

            bool sh = OverScrollBar(e.X) && e.Y >= HeaderHeight;
            if (sh != _scrollHover) { _scrollHover = sh; Invalidate(); }

            int nextHover = (!sh) ? RowAt(e.Y) : -1;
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
            _resizeCol = -1;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoveredIndex != -1 || _scrollHover || _dividerHover != -1)
            {
                _hoveredIndex = -1; _scrollHover = false; _dividerHover = -1;
                Invalidate();
            }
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
            if (e.Y < HeaderHeight)
            {
                int d = HitDivider(e.X);
                if (d >= 0 && e.Button == MouseButtons.Left)
                {
                    _resizeCol = d;
                    _resizeStartX = e.X;
                    _resizeStartW = _cols[d].Width;
                    return;
                }
                if (e.Button == MouseButtons.Left) HandleHeaderClick(e.X);
                return;
            }
            if (OverScrollBar(e.X))
            {
                _draggingScroll = true;
                return;
            }

            int idx = RowAt(e.Y);
            if (idx >= 0)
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
            if (e.Y < HeaderHeight || OverScrollBar(e.X)) return;
            int idx = RowAt(e.Y);
            if (idx >= 0)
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
            if (e.Handled) Invalidate();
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
            int col = HitColumn(x);
            if (col < 0) return;
            int key = _cols[col].SortKey;
            if (key < 0 || _tracks.Count <= 1) return;
            if (_sortKey == key) _sortAsc = !_sortAsc;
            else { _sortKey = key; _sortAsc = true; }

            int dir = _sortAsc ? 1 : -1;
            var cmp = StringComparer.OrdinalIgnoreCase;
            _tracks.Sort((a, b) =>
            {
                switch (key)
                {
                    case SortTitle:
                        return dir * cmp.Compare(a.DisplayTitle ?? "", b.DisplayTitle ?? "");
                    case SortArtist:
                        int r = cmp.Compare(a.Artist ?? "", b.Artist ?? "");
                        return dir * (r != 0 ? r : cmp.Compare(a.Album ?? "", b.Album ?? ""));
                    case SortGain:
                        return dir * GainOf(a).CompareTo(GainOf(b));
                    default:
                        return dir * a.DurationMs.CompareTo(b.DurationMs);
                }
            });
            Invalidate();
        }

        private static float GainOf(Track t)
        {
            if (t.ReplayGain == null || !t.ReplayGain.HasAnyGain) return float.MinValue;
            return t.ReplayGain.TrackGainDb ?? t.ReplayGain.AlbumGainDb ?? 0f;
        }

        private static string ArtistAlbum(Track t)
        {
            string artist = string.IsNullOrWhiteSpace(t.Artist) ? "" : t.Artist.Trim();
            string album = string.IsNullOrWhiteSpace(t.Album) ? "" : t.Album.Trim();
            if (artist.Length > 0 && album.Length > 0) return artist + " - " + album;
            return artist.Length > 0 ? artist : album;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            bool scrollable = MaxScrollOffset > 0;
            int contentW = w - (scrollable ? ScrollBarWidth : 0);

            g.FillRectangle(_windowBg, 0, 0, w, h);

            // Header
            g.FillRectangle(_headerBg, 0, 0, w, HeaderHeight);
            g.DrawLine(_borderPen, 0, HeaderHeight - 1, w, HeaderHeight - 1);
            int hx = 0;
            for (int i = 0; i < _cols.Length; i++)
            {
                var col = _cols[i];
                if (col.Header.Length > 0)
                {
                    bool sorted = col.SortKey >= 0 && col.SortKey == _sortKey;
                    var r = new Rectangle(hx + CellPad, 0, Math.Max(0, col.Width - CellPad * 2), HeaderHeight - 1);
                    var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis |
                                (col.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
                    TextRenderer.DrawText(g, col.Header, _headerFont, r, sorted ? UiPalette.TextHeading : UiPalette.TextSecondary, flags);
                    if (sorted) PaintSortArrow(g, hx + col.Width - Gfx.S(9), HeaderHeight / 2, col.Right ? hx + Gfx.S(9) : -1);
                }
                hx += col.Width;
                using (var p = new Pen(i == _dividerHover || i == _resizeCol ? UiPalette.Accent : UiPalette.Border))
                    g.DrawLine(p, hx - 1, Gfx.S(4), hx - 1, HeaderHeight - Gfx.S(5));
            }

            if (_tracks.Count == 0)
            {
                PaintEmptyState(g, new Rectangle(0, HeaderHeight, w, Math.Max(40, h - HeaderHeight)));
                return;
            }

            var oldClip = g.Clip;
            g.SetClip(new Rectangle(0, HeaderHeight, contentW, Math.Max(0, h - HeaderHeight)));

            int firstRow = _scrollOffset;
            int lastRow = Math.Min(_tracks.Count - 1, firstRow + VisibleRowCount + 1);
            int tableW = Math.Min(contentW, ColumnX(_cols.Length));
            var cellFlags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

            for (int i = firstRow; i <= lastRow; i++)
            {
                int y = HeaderHeight + (i - firstRow) * RowHeight;
                var tr = _tracks[i];
                bool isSelected = (i == _selectedIndex);
                bool isHovered = (i == _hoveredIndex);
                bool isPlaying = !string.IsNullOrEmpty(_playingTrackId) && string.Equals(tr.Id, _playingTrackId, StringComparison.Ordinal);

                if (isSelected)
                {
                    g.FillRectangle(_selectedBg, 0, y, contentW, RowHeight);
                    g.DrawRectangle(_focusPen, 0, y, Math.Max(1, tableW - 1), RowHeight - 1);
                }
                else if (isHovered)
                {
                    g.FillRectangle(_hoverBg, 0, y, contentW, RowHeight);
                }

                Color main = isPlaying ? UiPalette.AccentBright : (isSelected ? UiPalette.TextHeading : UiPalette.TextPrimary);
                Color sub = isPlaying ? UiPalette.AccentBright : (isSelected ? UiPalette.TextPrimary : UiPalette.TextSecondary);
                Font font = isPlaying ? _rowBoldFont : _rowFont;

                int x = 0;
                for (int c = 0; c < _cols.Length; c++)
                {
                    var col = _cols[c];
                    var cell = new Rectangle(x + CellPad, y, Math.Max(0, col.Width - CellPad * 2), RowHeight);
                    var flags = cellFlags | (col.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
                    switch (c)
                    {
                        case ColPlaying:
                            if (isPlaying) PaintPlayingMarker(g, x + col.Width / 2, y + RowHeight / 2);
                            break;
                        case ColTitle:
                            TextRenderer.DrawText(g, tr.DisplayTitle, font, cell, main, flags);
                            break;
                        case ColDuration:
                            TextRenderer.DrawText(g, AppStore.FormatDuration(tr.DurationMs), _rowFont, cell, sub, flags);
                            break;
                        case ColArtist:
                            TextRenderer.DrawText(g, ArtistAlbum(tr), _rowFont, cell, sub, flags);
                            break;
                        case ColGain:
                            if (tr.ReplayGain != null && tr.ReplayGain.HasAnyGain)
                            {
                                float gv = tr.ReplayGain.TrackGainDb ?? tr.ReplayGain.AlbumGainDb ?? 0f;
                                TextRenderer.DrawText(g, string.Format("{0:+0.0;-0.0;+0.0} dB", gv), _rowFont, cell,
                                    isSelected || isPlaying ? UiPalette.AccentBright : Gfx.Mix(UiPalette.TextSecondary, UiPalette.AccentBright, 0.45f), flags);
                            }
                            break;
                    }
                    x += col.Width;
                }
            }

            g.Clip = oldClip;

            if (scrollable)
            {
                int trackX = w - ScrollBarWidth;
                g.FillRectangle(_scrollTrackBrush, trackX, HeaderHeight, ScrollBarWidth, h - HeaderHeight);
                int trackTop = HeaderHeight + Gfx.S(2);
                int trackH = Math.Max(20, h - HeaderHeight - Gfx.S(4));
                int thumbH = Math.Max(Gfx.S(28), (int)(trackH * (VisibleRowCount / (double)_tracks.Count)));
                int thumbY = trackTop + (int)((trackH - thumbH) * (_scrollOffset / (double)MaxScrollOffset));
                int tw = (_scrollHover || _draggingScroll) ? Gfx.S(8) : Gfx.S(6);
                var prev = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Gfx.FillRound(g, (_scrollHover || _draggingScroll) ? _scrollHotBrush : _scrollBrush,
                    new RectangleF(trackX + (ScrollBarWidth - tw) / 2f, thumbY, tw, thumbH), tw / 2f);
                g.SmoothingMode = prev;
            }
        }

        private void PaintSortArrow(Graphics g, int rightX, int cy, int leftX)
        {
            float ax = leftX >= 0 ? leftX : rightX;
            float s = Gfx.S(3f);
            var prev = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(UiPalette.AccentBright))
            {
                if (_sortAsc)
                    g.FillPolygon(b, new[] { new PointF(ax - s, cy + s * 0.6f), new PointF(ax + s, cy + s * 0.6f), new PointF(ax, cy - s * 0.8f) });
                else
                    g.FillPolygon(b, new[] { new PointF(ax - s, cy - s * 0.6f), new PointF(ax + s, cy - s * 0.6f), new PointF(ax, cy + s * 0.8f) });
            }
            g.SmoothingMode = prev;
        }

        private void PaintPlayingMarker(Graphics g, int cx, int cy)
        {
            var prev = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (_isPlayingPaused)
            {
                float bw = Gfx.S(2.5f), bh = Gfx.S(10), gap = Gfx.S(2.5f);
                g.FillRectangle(_playGlyphBrush, cx - bw - gap / 2f, cy - bh / 2f, bw, bh);
                g.FillRectangle(_playGlyphBrush, cx + gap / 2f, cy - bh / 2f, bw, bh);
            }
            else
            {
                float s = Gfx.S(5);
                g.FillPolygon(_playGlyphBrush, new[] { new PointF(cx - s * 0.7f, cy - s), new PointF(cx + s, cy), new PointF(cx - s * 0.7f, cy + s) });
            }
            g.SmoothingMode = prev;
        }

        private void PaintEmptyState(Graphics g, Rectangle area)
        {
            int cy = area.Y + Math.Max(Gfx.S(30), area.Height / 2 - Gfx.S(30));
            TextRenderer.DrawText(g, EmptyTitle, _rowBoldFont, new Rectangle(area.X, cy - Gfx.S(12), area.Width, Gfx.S(22)), UiPalette.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, EmptyHint, _rowFont, new Rectangle(area.X + Gfx.S(20), cy + Gfx.S(10), area.Width - Gfx.S(40), Gfx.S(22)), UiPalette.TextMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _headerFont.Dispose();
                _rowFont.Dispose();
                _rowBoldFont.Dispose();
                _windowBg.Dispose();
                _headerBg.Dispose();
                _borderPen.Dispose();
                _hoverBg.Dispose();
                _selectedBg.Dispose();
                _focusPen.Dispose();
                _playGlyphBrush.Dispose();
                _scrollTrackBrush.Dispose();
                _scrollBrush.Dispose();
                _scrollHotBrush.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// foobar-style properties panel: Name / Value table grouped into Metadata, Location, General
    /// and ReplayGain sections for the selected (or playing) track.
    /// </summary>
    public sealed class PropertiesView : Control
    {
        private struct Row
        {
            public string Name;
            public string Value;
            public bool Section;
        }

        private readonly List<Row> _rows = new List<Row>();
        private Track _track;
        private int _scroll;
        private int _nameW = Gfx.S(130);
        private bool _resizing;
        private bool _dividerHover;

        private readonly int HeaderHeight = Gfx.S(22);
        private readonly int RowHeight = Gfx.S(20);
        private readonly int SectionHeight = Gfx.S(24);
        private readonly int CellPad = Gfx.S(6);

        private readonly Font _headerFont = new Font("Segoe UI", 8.25f);
        private readonly Font _sectionFont = new Font("Segoe UI Semibold", 9.75f);
        private readonly Font _font = new Font("Segoe UI", 9f);

        public PropertiesView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = UiPalette.BgWindow;
        }

        public void SetTrack(Track track)
        {
            _track = track;
            _rows.Clear();
            if (track != null)
            {
                Section("Metadata");
                Add("Artist name", track.Artist);
                Add("Track title", track.DisplayTitle);
                Add("Album title", track.Album);
                Add("Date", track.Date);
                Add("Genre", track.Genre);

                Section("Location");
                string path = track.FilePath ?? "";
                string fileName = "", folder = "";
                try { fileName = Path.GetFileName(path); folder = Path.GetDirectoryName(path); } catch { }
                Add("File name", fileName);
                Add("Folder name", folder);
                Add("File path", path);
                if (track.FileSize > 0)
                    Add("File size", string.Format("{0:0.00} MB ({1:N0} bytes)", track.FileSize / 1048576.0, track.FileSize));
                if (track.LastWriteTicks > 0)
                {
                    try { Add("Last modified", new DateTime(track.LastWriteTicks, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")); }
                    catch { }
                }

                Section("General");
                if (track.DurationMs > 0) Add("Duration", AppStore.FormatDuration(track.DurationMs));
                Add("Codec", track.Codec);
                if (track.BitrateKbps > 0) Add("Bitrate", track.BitrateKbps + " kbps");
                if (track.SampleRate > 0) Add("Sample rate", track.SampleRate + " Hz");
                if (track.Channels > 0) Add("Channels", track.Channels == 1 ? "1 (mono)" : track.Channels == 2 ? "2 (stereo)" : track.Channels.ToString());

                var rg = track.ReplayGain;
                if (rg != null && rg.HasAnyGain)
                {
                    Section("ReplayGain");
                    if (rg.TrackGainDb.HasValue) Add("Track gain", string.Format("{0:+0.00;-0.00;+0.00} dB", rg.TrackGainDb.Value));
                    if (rg.TrackPeak.HasValue) Add("Track peak", rg.TrackPeak.Value.ToString("0.000000"));
                    if (rg.AlbumGainDb.HasValue) Add("Album gain", string.Format("{0:+0.00;-0.00;+0.00} dB", rg.AlbumGainDb.Value));
                    if (rg.AlbumPeak.HasValue) Add("Album peak", rg.AlbumPeak.Value.ToString("0.000000"));
                    Add("Source", rg.Source);
                }
            }
            _scroll = Math.Max(0, Math.Min(_scroll, MaxScroll));
            Invalidate();
        }

        private void Section(string name) { _rows.Add(new Row { Name = name, Section = true }); }

        private void Add(string name, string value)
        {
            if (!string.IsNullOrWhiteSpace(value)) _rows.Add(new Row { Name = name, Value = value.Trim() });
        }

        private int RowH(Row r) { return r.Section ? SectionHeight : RowHeight; }

        private int ContentHeight
        {
            get { int t = 0; foreach (var r in _rows) t += RowH(r); return t; }
        }

        private int MaxScroll { get { return Math.Max(0, ContentHeight - (ClientSize.Height - HeaderHeight)); } }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            _scroll = Math.Max(0, Math.Min(_scroll, MaxScroll));
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int next = Math.Max(0, Math.Min(MaxScroll, _scroll + (e.Delta > 0 ? -RowHeight * 3 : RowHeight * 3)));
            if (next != _scroll) { _scroll = next; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && e.Y < HeaderHeight && Math.Abs(e.X - _nameW) <= Gfx.S(4)) _resizing = true;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _resizing = false;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_resizing)
            {
                _nameW = Math.Max(Gfx.S(60), Math.Min(ClientSize.Width - Gfx.S(60), e.X));
                Invalidate();
                return;
            }
            bool hover = e.Y < HeaderHeight && Math.Abs(e.X - _nameW) <= Gfx.S(4);
            if (hover != _dividerHover) { _dividerHover = hover; Invalidate(new Rectangle(0, 0, ClientSize.Width, HeaderHeight)); }
            Cursor = hover ? Cursors.VSplit : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_dividerHover) { _dividerHover = false; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            g.Clear(BackColor);

            using (var hb = new SolidBrush(UiPalette.BgHeader)) g.FillRectangle(hb, 0, 0, w, HeaderHeight);
            using (var p = new Pen(UiPalette.Border))
            {
                g.DrawLine(p, 0, HeaderHeight - 1, w, HeaderHeight - 1);
                using (var dp = new Pen(_dividerHover || _resizing ? UiPalette.Accent : UiPalette.Border))
                    g.DrawLine(dp, _nameW - 1, Gfx.S(4), _nameW - 1, HeaderHeight - Gfx.S(5));
            }
            var hflags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(g, "Name", _headerFont, new Rectangle(CellPad, 0, _nameW - CellPad * 2, HeaderHeight - 1), UiPalette.TextSecondary, hflags);
            TextRenderer.DrawText(g, "Value", _headerFont, new Rectangle(_nameW + CellPad, 0, w - _nameW - CellPad * 2, HeaderHeight - 1), UiPalette.TextSecondary, hflags);

            if (_track == null)
            {
                TextRenderer.DrawText(g, "No track selected", _font, new Rectangle(0, HeaderHeight, w, Gfx.S(40)), UiPalette.TextMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                return;
            }

            var oldClip = g.Clip;
            g.SetClip(new Rectangle(0, HeaderHeight, w, Math.Max(0, h - HeaderHeight)));
            var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
            int y = HeaderHeight - _scroll;
            using (var linePen = new Pen(Color.FromArgb(110, UiPalette.Accent)))
            {
                foreach (var r in _rows)
                {
                    int rh = RowH(r);
                    if (y + rh >= HeaderHeight && y <= h)
                    {
                        if (r.Section)
                        {
                            int tw = TextRenderer.MeasureText(g, r.Name, _sectionFont, Size.Empty, TextFormatFlags.NoPadding).Width;
                            TextRenderer.DrawText(g, r.Name, _sectionFont, new Rectangle(CellPad, y, w - CellPad * 2, rh), UiPalette.AccentBright, flags);
                            int lx = CellPad + tw + Gfx.S(10);
                            if (lx < w - CellPad) g.DrawLine(linePen, lx, y + rh / 2, w - CellPad, y + rh / 2);
                        }
                        else
                        {
                            TextRenderer.DrawText(g, r.Name, _font, new Rectangle(CellPad, y, _nameW - CellPad * 2, rh), UiPalette.TextSecondary, flags);
                            TextRenderer.DrawText(g, r.Value, _font, new Rectangle(_nameW + CellPad, y, w - _nameW - CellPad * 2, rh), UiPalette.TextPrimary, flags);
                        }
                    }
                    y += rh;
                }
            }
            g.Clip = oldClip;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _headerFont.Dispose();
                _sectionFont.Dispose();
                _font.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Playlist tab strip with a trailing "+" tab; right-click a tab for its menu.</summary>
    public sealed class PlaylistTabs : Control
    {
        private readonly List<string> _names = new List<string>();
        private readonly List<Rectangle> _rects = new List<Rectangle>();
        private Rectangle _plusRect;
        private int _active;
        private int _hover = -1;
        private bool _plusHover;
        private readonly Font _font = new Font("Segoe UI", 9f);
        private readonly ToolTip _tip = new ToolTip();

        public event Action<int> TabSelected;
        public event Action<int, Point> TabMenuRequested;
        public event Action NewRequested;

        public PlaylistTabs()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = UiPalette.BgHeader;
            Height = Gfx.S(28);
        }

        public void SetTabs(IList<string> names, int active)
        {
            _names.Clear();
            _names.AddRange(names);
            _active = active;
            LayoutTabs();
            Invalidate();
        }

        private void LayoutTabs()
        {
            _rects.Clear();
            int x = Gfx.S(6);
            int top = Gfx.S(4);
            int h = Height - top;
            foreach (var n in _names)
            {
                int w = TextRenderer.MeasureText(n ?? "", _font).Width + Gfx.S(18);
                _rects.Add(new Rectangle(x, top, w, h));
                x += w + Gfx.S(2);
            }
            _plusRect = new Rectangle(x + Gfx.S(2), top, Gfx.S(26), h);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutTabs(); }

        private int HitTab(Point p)
        {
            for (int i = 0; i < _rects.Count; i++) if (_rects[i].Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int hv = HitTab(e.Location);
            bool ph = _plusRect.Contains(e.Location);
            if (hv != _hover || ph != _plusHover)
            {
                _hover = hv; _plusHover = ph;
                Cursor = (hv >= 0 || ph) ? Cursors.Hand : Cursors.Default;
                _tip.SetToolTip(this, ph ? "New playlist" : null);
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = -1; _plusHover = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (_plusRect.Contains(e.Location))
            {
                if (e.Button == MouseButtons.Left) { var n = NewRequested; if (n != null) n(); }
                return;
            }
            int idx = HitTab(e.Location);
            if (idx < 0) return;
            if (e.Button == MouseButtons.Left) { var s = TabSelected; if (s != null) s(idx); }
            else if (e.Button == MouseButtons.Right) { var m = TabMenuRequested; if (m != null) m(idx, e.Location); }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && HitTab(e.Location) < 0 && !_plusRect.Contains(e.Location))
            {
                var n = NewRequested;
                if (n != null) n();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int h = ClientSize.Height;
            g.Clear(BackColor);
            using (var border = new Pen(UiPalette.Border))
            {
                g.DrawLine(border, 0, h - 1, ClientSize.Width, h - 1);
                var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
                for (int i = 0; i < _rects.Count; i++)
                {
                    var r = _rects[i];
                    bool active = i == _active;
                    if (active)
                    {
                        using (var b = new SolidBrush(UiPalette.BgWindow)) g.FillRectangle(b, r.X, r.Y, r.Width, r.Height);
                        g.DrawLine(border, r.X, r.Y, r.X, r.Bottom - 1);
                        g.DrawLine(border, r.Right - 1, r.Y, r.Right - 1, r.Bottom - 1);
                        using (var acc = new SolidBrush(UiPalette.Accent)) g.FillRectangle(acc, r.X, r.Y, r.Width, Gfx.S(2));
                    }
                    else if (i == _hover)
                    {
                        using (var b = new SolidBrush(UiPalette.BgHover)) g.FillRectangle(b, r.X, r.Y, r.Width, r.Height - 1);
                    }
                    TextRenderer.DrawText(g, _names[i], _font, new Rectangle(r.X, r.Y + Gfx.S(1), r.Width, r.Height - Gfx.S(1)),
                        active ? UiPalette.TextHeading : (i == _hover ? UiPalette.TextPrimary : UiPalette.TextSecondary), flags);
                }
            }
            if (_plusHover)
                using (var b = new SolidBrush(UiPalette.BgHover)) g.FillRectangle(b, _plusRect.X, _plusRect.Y, _plusRect.Width, _plusRect.Height - 1);
            int gs = Gfx.S(11);
            GlyphPainter.Draw(g, Glyph.Plus, new RectangleF(_plusRect.X + (_plusRect.Width - gs) / 2f, _plusRect.Y + (_plusRect.Height - gs) / 2f, gs, gs),
                _plusHover ? UiPalette.TextHeading : UiPalette.TextMuted);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _font.Dispose(); _tip.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
