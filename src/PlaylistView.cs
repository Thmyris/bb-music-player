using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BBMusicPlayer
{
    /// <summary>
    /// Modern dark virtual owner-drawn track table:
    /// O(1) rendering (100k+ tracks at 60 FPS), hover row highlight, magenta active accent bar,
    /// dedicated ReplayGain dB column, sortable headers, drag & drop files/folders.
    /// </summary>
    public sealed class VirtualPlaylistView : Control
    {
        private const int HeaderHeight = 28;
        private const int RowHeight = 32;
        private const int ColIndexWidth = 38;
        private const int ColRgWidth = 76;
        private const int ColDurationWidth = 68;

        private const int ScrollBarWidth = 10;
        private int _scrollOffset;
        private bool _draggingScroll;
        private List<Track> _tracks = new List<Track>();
        private int _selectedIndex = -1;
        private int _hoveredIndex = -1;
        private string _playingTrackId;
        private bool _isPlayingPaused;

        private readonly Font _headerFont = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        private readonly Font _rowFont = new Font("Segoe UI", 9.5f, FontStyle.Regular);
        private readonly Font _rowBoldFont = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        private readonly Font _subFont = new Font("Segoe UI", 8.5f, FontStyle.Regular);

        private readonly Brush _windowBg = new SolidBrush(UiPalette.BgWindow);
        private readonly Brush _headerBg = new SolidBrush(UiPalette.BgSurface);
        private readonly Pen _borderPen = new Pen(UiPalette.Border);
        private readonly Brush _rowAltBg = new SolidBrush(Color.FromArgb(18, 20, 27));
        private readonly Brush _hoverBg = new SolidBrush(UiPalette.BgHover);
        private readonly Brush _selectedBg = new SolidBrush(UiPalette.BgSelected);
        private readonly Brush _accentBrush = new SolidBrush(UiPalette.Accent);
        private readonly Brush _playGlyphBrush = new SolidBrush(UiPalette.AccentBright);

        private int _sortColumn = -1;
        private bool _sortAsc = true;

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
            if (_hoveredIndex != -1) { _hoveredIndex = -1; Invalidate(); }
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
            if (MaxScrollOffset > 0 && e.X >= ClientSize.Width - ScrollBarWidth - 2)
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

            int visibleRows = Math.Max(1, (ClientSize.Height - HeaderHeight) / RowHeight);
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
            int contentW = Math.Max(260, ClientSize.Width - ScrollBarWidth);
            int titleW = Math.Max(140, (int)((contentW - ColIndexWidth - ColRgWidth - ColDurationWidth) * 0.58));
            int artX = ColIndexWidth + titleW;
            int rgX = contentW - ColDurationWidth - ColRgWidth;
            int durX = contentW - ColDurationWidth;

            int col = -1;
            if (x >= ColIndexWidth && x < artX) col = 1;
            else if (x >= artX && x < rgX) col = 2;
            else if (x >= durX) col = 3;

            if (col < 0 || _tracks.Count <= 1) return;
            if (_sortColumn == col) _sortAsc = !_sortAsc;
            else { _sortColumn = col; _sortAsc = true; }

            int dir = _sortAsc ? 1 : -1;
            _tracks.Sort((a, b) =>
            {
                if (col == 1) return dir * StringComparer.OrdinalIgnoreCase.Compare(a.DisplayTitle, b.DisplayTitle);
                if (col == 2) return dir * StringComparer.OrdinalIgnoreCase.Compare(a.DisplayArtistAlbum, b.DisplayArtistAlbum);
                return dir * a.DurationMs.CompareTo(b.DurationMs);
            });
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int contentW = Math.Max(220, ClientSize.Width - ScrollBarWidth);
            int h = ClientSize.Height;

            int flexW = Math.Max(180, contentW - ColIndexWidth - ColRgWidth - ColDurationWidth);
            int titleW = (int)(flexW * 0.58);
            int artX = ColIndexWidth + titleW;
            int artW = flexW - titleW;
            int rgX = artX + artW;
            int durX = rgX + ColRgWidth;

            // Header bar (full width)
            g.FillRectangle(_headerBg, 0, 0, ClientSize.Width, HeaderHeight);
            g.DrawLine(_borderPen, 0, HeaderHeight - 1, ClientSize.Width, HeaderHeight - 1);

            TextRenderer.DrawText(g, "#", _headerFont, new Rectangle(0, 0, ColIndexWidth, HeaderHeight), UiPalette.TextMuted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, "TITLE", _headerFont, new Rectangle(ColIndexWidth + 6, 0, titleW - 10, HeaderHeight), UiPalette.TextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, "ARTIST / ALBUM", _headerFont, new Rectangle(artX + 6, 0, artW - 10, HeaderHeight), UiPalette.TextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, "RG", _headerFont, new Rectangle(rgX, 0, ColRgWidth - 6, HeaderHeight), UiPalette.TextMuted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, "TIME", _headerFont, new Rectangle(durX, 0, ColDurationWidth - 10, HeaderHeight), UiPalette.TextMuted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);

            // Body (full width)
            g.FillRectangle(_windowBg, 0, HeaderHeight, ClientSize.Width, Math.Max(0, h - HeaderHeight));

            if (_tracks.Count == 0)
            {
                TextRenderer.DrawText(
                    g,
                    "Drop music files or folders here — or click File → Add Folder…",
                    _rowFont,
                    new Rectangle(0, HeaderHeight, ClientSize.Width, Math.Max(40, h - HeaderHeight)),
                    UiPalette.TextMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }

            int firstRow = _scrollOffset;
            int visibleCount = ((h - HeaderHeight) / RowHeight) + 2;
            int lastRow = Math.Min(_tracks.Count - 1, firstRow + visibleCount);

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
                    g.FillRectangle(_accentBrush, 0, y, 3, RowHeight);
                }
                else if (isHovered)
                {
                    g.FillRectangle(_hoverBg, 0, y, contentW, RowHeight);
                }
                else if ((i & 1) == 1)
                {
                    g.FillRectangle(_rowAltBg, 0, y, contentW, RowHeight);
                }

                if (isPlaying)
                {
                    var prev = g.SmoothingMode;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    int cy = y + RowHeight / 2;
                    if (_isPlayingPaused)
                    {
                        g.FillRectangle(_playGlyphBrush, 14, cy - 5, 3, 10);
                        g.FillRectangle(_playGlyphBrush, 19, cy - 5, 3, 10);
                    }
                    else
                    {
                        var pts = new[] { new Point(14, cy - 5), new Point(24, cy), new Point(14, cy + 5) };
                        g.FillPolygon(_playGlyphBrush, pts);
                    }
                    g.SmoothingMode = prev;
                }
                else
                {
                    TextRenderer.DrawText(
                        g,
                        (i + 1).ToString(),
                        _subFont,
                        new Rectangle(0, y, ColIndexWidth, RowHeight),
                        UiPalette.TextMuted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }

                Color titleColor = isPlaying ? UiPalette.AccentBright : UiPalette.TextHeading;
                TextRenderer.DrawText(
                    g,
                    tr.DisplayTitle,
                    isPlaying ? _rowBoldFont : _rowFont,
                    new Rectangle(ColIndexWidth + 6, y, titleW - 12, RowHeight),
                    titleColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                TextRenderer.DrawText(
                    g,
                    tr.DisplayArtistAlbum,
                    _subFont,
                    new Rectangle(artX + 6, y, artW - 12, RowHeight),
                    isSelected ? UiPalette.TextPrimary : UiPalette.TextMuted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                string rgText = "—";
                Color rgColor = Color.FromArgb(80, 86, 105);
                if (tr.ReplayGain != null && tr.ReplayGain.HasAnyGain)
                {
                    float gVal = tr.ReplayGain.TrackGainDb ?? tr.ReplayGain.AlbumGainDb ?? 0f;
                    rgText = string.Format("{0:+0.0;-0.0;+0.0} dB", gVal);
                    rgColor = UiPalette.AccentBright;
                }
                TextRenderer.DrawText(
                    g,
                    rgText,
                    _subFont,
                    new Rectangle(rgX, y, ColRgWidth - 6, RowHeight),
                    rgColor,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

                TextRenderer.DrawText(
                    g,
                    AppStore.FormatDuration(tr.DurationMs),
                    _subFont,
                    new Rectangle(durX, y, ColDurationWidth - 10, RowHeight),
                    UiPalette.TextMuted,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }

            // Custom sleek dark scrollbar thumb (only shown when scrollable)
            if (MaxScrollOffset > 0)
            {
                int trackTop = HeaderHeight + 2;
                int trackH = Math.Max(20, h - HeaderHeight - 4);
                int thumbH = Math.Max(28, (int)(trackH * (VisibleRowCount / (double)_tracks.Count)));
                int thumbY = trackTop + (int)((trackH - thumbH) * (_scrollOffset / (double)MaxScrollOffset));
                g.FillRectangle(_hoverBg, ClientSize.Width - ScrollBarWidth + 2, thumbY, ScrollBarWidth - 4, thumbH);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _headerFont.Dispose();
                _rowFont.Dispose();
                _rowBoldFont.Dispose();
                _subFont.Dispose();
                _windowBg.Dispose();
                _headerBg.Dispose();
                _borderPen.Dispose();
                _rowAltBg.Dispose();
                _hoverBg.Dispose();
                _selectedBg.Dispose();
                _accentBrush.Dispose();
                _playGlyphBrush.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Compact dark Track Info card in the bottom of the left sidebar.
    /// </summary>
    public sealed class TrackInfoCard : Control
    {
        private readonly List<KeyValuePair<string, string>> _rows = new List<KeyValuePair<string, string>>();
        private readonly Font _headerFont = new Font("Segoe UI", 8f, FontStyle.Bold);
        private readonly Font _keyFont = new Font("Segoe UI", 8f, FontStyle.Regular);
        private readonly Font _valFont = new Font("Segoe UI", 8.25f, FontStyle.Regular);
        private readonly Pen _borderPen = new Pen(UiPalette.Border);

        public TrackInfoCard()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = UiPalette.BgSidebar;
        }

        public void SetTrack(Track track)
        {
            _rows.Clear();
            if (track != null)
            {
                AddIfAny("Artist", track.Artist);
                AddIfAny("Album", track.Album);
                AddIfAny("Year", track.Date);
                AddIfAny("Genre", track.Genre);
                if (!string.IsNullOrWhiteSpace(track.Codec))
                {
                    string tech = track.Codec;
                    if (track.BitrateKbps > 0) tech += " • " + track.BitrateKbps + "k";
                    if (track.SampleRate > 0) tech += " • " + (track.SampleRate / 1000.0).ToString("0.#") + "kHz";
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
            g.Clear(UiPalette.BgSidebar);
            g.DrawLine(_borderPen, 0, 0, w, 0);

            TextRenderer.DrawText(g, "TRACK INFO", _headerFont, new Rectangle(12, 8, w - 24, 18), UiPalette.TextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

            if (_rows.Count == 0)
            {
                TextRenderer.DrawText(g, "No track selected", _keyFont, new Rectangle(12, 30, w - 24, 20), Color.FromArgb(90, 96, 114), TextFormatFlags.Left);
                return;
            }

            int y = 30;
            int keyW = 58;
            foreach (var kv in _rows)
            {
                if (y + 18 > h) break;
                TextRenderer.DrawText(g, kv.Key, _keyFont, new Rectangle(12, y, keyW, 18), UiPalette.TextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, kv.Value, _valFont, new Rectangle(12 + keyW, y, w - 24 - keyW, 18), UiPalette.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                y += 19;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _headerFont.Dispose();
                _keyFont.Dispose();
                _valFont.Dispose();
                _borderPen.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
