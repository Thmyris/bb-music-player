using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace BBMusicPlayer
{
    /// <summary>
    /// Semi-transparent ghost preview window shown under the cursor while dragging tracks to reorder.
    /// Uses WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW so it never steals focus or blocks mouse hits.
    /// </summary>
    internal sealed class DragGhostWindow : Form
    {
        private string _title = "";
        private string _subtitle = "";
        private readonly Font _titleFont = new Font("Segoe UI Semibold", 9f);
        private readonly Font _subFont = new Font("Segoe UI", 8f);

        public DragGhostWindow()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            Opacity = 0.88;
            Size = new Size(Gfx.S(250), Gfx.S(44));
            BackColor = UiPalette.BgSurfaceAlt;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00000020 | 0x00000080 | 0x08000000; // WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
                return cp;
            }
        }

        public void SetContent(string title, string subtitle)
        {
            _title = title ?? "";
            _subtitle = subtitle ?? "";
            int w = TextRenderer.MeasureText(_title, _titleFont).Width + Gfx.S(42);
            if (_subtitle.Length > 0)
                w = Math.Max(w, TextRenderer.MeasureText(_subtitle, _subFont).Width + Gfx.S(42));
            w = Math.Max(Gfx.S(150), Math.Min(Gfx.S(340), w));
            Size = new Size(w, _subtitle.Length > 0 ? Gfx.S(46) : Gfx.S(32));
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(UiPalette.BgSurfaceAlt);
            using (var p = new Pen(UiPalette.Accent, 1.5f))
                g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            using (var bar = new SolidBrush(UiPalette.Accent))
                g.FillRectangle(bar, 0, 0, Gfx.S(4), Height);

            int textX = Gfx.S(12);
            int textW = Math.Max(20, Width - textX - Gfx.S(10));
            var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            if (_subtitle.Length > 0)
            {
                TextRenderer.DrawText(g, _title, _titleFont, new Rectangle(textX, Gfx.S(5), textW, Gfx.S(20)), UiPalette.TextHeading, flags);
                TextRenderer.DrawText(g, _subtitle, _subFont, new Rectangle(textX, Gfx.S(24), textW, Gfx.S(17)), UiPalette.AccentBright, flags);
            }
            else
            {
                TextRenderer.DrawText(g, _title, _titleFont, new Rectangle(textX, 0, textW, Height), UiPalette.TextHeading, flags);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _titleFont.Dispose();
                _subFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Virtual owner-drawn track table with full multi-select (Ctrl+A, Ctrl+Click, Shift+Click / Shift+Arrows),
    /// dynamic drag-and-drop reordering with floating ghost preview and insertion line,
    /// resizable/sortable columns, playing marker, and file drag &amp; drop.
    /// Supports both dense single-line (Foobar Dense) and roomy two-line (Modern Sidebar) row styles.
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
            new Column("", Gfx.S(26), Gfx.S(18), false, -1),
            new Column("Title / track artist", Gfx.S(400), Gfx.S(80), false, SortTitle),
            new Column("Duration", Gfx.S(64), Gfx.S(44), true, SortDuration),
            new Column("Artist / album", Gfx.S(230), Gfx.S(60), false, SortArtist),
            new Column("Gain", Gfx.S(72), Gfx.S(40), true, SortGain),
        };

        private bool _compactMode = true;
        private int HeaderHeight { get { return _compactMode ? Gfx.S(23) : Gfx.S(30); } }
        private int RowHeight { get { return _compactMode ? Gfx.S(21) : Gfx.S(44); } }
        private readonly int ScrollBarWidth = Gfx.S(12);
        private readonly int CellPad = Gfx.S(6);
        private readonly int DividerGrab = Gfx.S(4);

        private int _scrollOffset;
        private bool _draggingScroll;
        private bool _scrollHover;
        private List<Track> _tracks = new List<Track>();
        private readonly HashSet<int> _selected = new HashSet<int>();
        private int _selectedIndex = -1; // focused/primary row
        private int _anchorIndex = -1;   // shift-select anchor
        private int _hoveredIndex = -1;
        private string _playingTrackId;
        private bool _isPlayingPaused;

        // Column resize state
        private int _resizeCol = -1;
        private int _resizeStartX;
        private int _resizeStartW;
        private int _dividerHover = -1;

        // Track reorder drag state
        private bool _pendingRowClick;
        private int _pendingRowIdx = -1;
        private Point _dragStartPt;
        private bool _reordering;
        private int _dropInsertIndex = -1;
        private DragGhostWindow _ghost;
        private readonly Timer _autoScrollTimer = new Timer { Interval = 45 };
        private int _autoScrollDir;

        private readonly Font _headerFont = new Font("Segoe UI", 8.25f);
        private readonly Font _rowFont = new Font("Segoe UI", 9f);
        private readonly Font _rowBoldFont = new Font("Segoe UI Semibold", 9f);
        private readonly Font _modernTitleFont = new Font("Segoe UI", 9.5f);
        private readonly Font _modernTitleBold = new Font("Segoe UI Semibold", 9.5f);
        private readonly Font _subFont = new Font("Segoe UI", 8.25f);

        private readonly Brush _windowBg = new SolidBrush(UiPalette.BgWindow);
        private readonly Brush _headerBg = new SolidBrush(UiPalette.BgHeader);
        private readonly Pen _borderPen = new Pen(UiPalette.Border);
        private readonly Brush _hoverBg = new SolidBrush(UiPalette.BgHover);
        private readonly Brush _selectedBg = new SolidBrush(UiPalette.BgSelected);
        private readonly Pen _focusPen = new Pen(Color.FromArgb(145, UiPalette.Accent));
        private readonly Brush _accentBrush = new SolidBrush(UiPalette.Accent);
        private readonly Brush _playGlyphBrush = new SolidBrush(UiPalette.AccentBright);
        private readonly Brush _scrollTrackBrush = new SolidBrush(Color.FromArgb(20, 20, 28));
        private readonly Brush _scrollBrush = new SolidBrush(Color.FromArgb(58, 58, 78));
        private readonly Brush _scrollHotBrush = new SolidBrush(Color.FromArgb(90, 90, 116));

        private int _sortKey = -1;
        private bool _sortAsc = true;

        public string EmptyTitle = "Playlist is empty";
        public string EmptyHint = "Drop music files or folders here, or press Ctrl+D to add a folder";
        public bool AllowReorder = true;

        public event Action<int> TrackActivated;
        public event Action<int> SelectionChanged;
        public event Action<int> RemoveRequested;
        public event Action<string[]> FilesDropped;
        public event Action<int, Point> TrackContextMenuRequested;
        public event Action TracksReordered;

        public bool CompactMode
        {
            get { return _compactMode; }
            set
            {
                if (_compactMode == value) return;
                _compactMode = value;
                UpdateScrollBar();
                Invalidate();
            }
        }

        public int SelectedCount { get { return _selected.Count; } }

        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set
            {
                int next = (_tracks.Count == 0) ? -1 : Math.Max(-1, Math.Min(_tracks.Count - 1, value));
                _selected.Clear();
                if (next >= 0) _selected.Add(next);
                _selectedIndex = next;
                _anchorIndex = next;
                if (next >= 0) EnsureVisible(next);
                Invalidate();
                var h = SelectionChanged;
                if (h != null) h(_selectedIndex);
            }
        }

        public Track SelectedTrack
        {
            get { return (_selectedIndex >= 0 && _selectedIndex < _tracks.Count) ? _tracks[_selectedIndex] : null; }
        }

        public List<int> GetSelectedIndices()
        {
            var list = new List<int>(_selected.Count);
            foreach (int i in _selected)
                if (i >= 0 && i < _tracks.Count) list.Add(i);
            list.Sort();
            return list;
        }

        public List<Track> GetSelectedTracks()
        {
            var indices = GetSelectedIndices();
            var list = new List<Track>(indices.Count);
            foreach (int i in indices) list.Add(_tracks[i]);
            return list;
        }

        public void SelectAll()
        {
            _selected.Clear();
            for (int i = 0; i < _tracks.Count; i++) _selected.Add(i);
            if (_tracks.Count > 0 && _selectedIndex < 0) _selectedIndex = 0;
            if (_tracks.Count > 0 && _anchorIndex < 0) _anchorIndex = 0;
            Invalidate();
            var h = SelectionChanged;
            if (h != null) h(_selectedIndex);
        }

        public VirtualPlaylistView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = UiPalette.BgWindow;
            AllowDrop = true;
            _autoScrollTimer.Tick += OnAutoScrollTick;
        }

        public void SetTracks(List<Track> tracks, string playingTrackId = null)
        {
            CancelReorder();
            _tracks = tracks ?? new List<Track>();
            if (playingTrackId != null) _playingTrackId = playingTrackId;
            _selected.RemoveWhere(i => i < 0 || i >= _tracks.Count);
            if (_selectedIndex >= _tracks.Count) _selectedIndex = _tracks.Count - 1;
            if (_anchorIndex >= _tracks.Count) _anchorIndex = _tracks.Count - 1;
            if (_selectedIndex >= 0 && _selected.Count == 0) _selected.Add(_selectedIndex);
            UpdateScrollBar();
            Invalidate();
        }

        public void SetPlayingTrack(string trackId, bool isPaused)
        {
            _playingTrackId = trackId;
            _isPlayingPaused = isPaused;
            Invalidate();
        }

        /// <summary>Moves all currently selected tracks contiguously to insertIndex (0..Count). Returns true if order changed.</summary>
        public bool MoveSelectedTo(int insertIndex)
        {
            if (_tracks.Count <= 1 || _selected.Count == 0) return false;
            var selIdx = GetSelectedIndices();
            if (selIdx.Count == 0) return false;

            insertIndex = Math.Max(0, Math.Min(_tracks.Count, insertIndex));
            var selSet = new HashSet<int>(selIdx);
            var moving = new List<Track>(selIdx.Count);
            var remaining = new List<Track>(_tracks.Count - selIdx.Count);
            int adjustedInsert = 0;

            for (int i = 0; i < _tracks.Count; i++)
            {
                if (selSet.Contains(i))
                {
                    moving.Add(_tracks[i]);
                }
                else
                {
                    remaining.Add(_tracks[i]);
                    if (i < insertIndex) adjustedInsert++;
                }
            }

            if (adjustedInsert == selIdx[0] && selIdx[selIdx.Count - 1] - selIdx[0] + 1 == selIdx.Count)
                return false; // Already in exact same contiguous spot

            _tracks.Clear();
            for (int i = 0; i < adjustedInsert; i++) _tracks.Add(remaining[i]);
            _tracks.AddRange(moving);
            for (int i = adjustedInsert; i < remaining.Count; i++) _tracks.Add(remaining[i]);

            _selected.Clear();
            for (int i = 0; i < moving.Count; i++) _selected.Add(adjustedInsert + i);
            _selectedIndex = adjustedInsert;
            _anchorIndex = adjustedInsert;
            EnsureVisible(_selectedIndex);
            Invalidate();

            var ev = TracksReordered;
            if (ev != null) ev();
            return true;
        }

        /// <summary>Fisher-Yates shuffles only the selected tracks in-place (preserving unselected slots).</summary>
        public bool ShuffleSelected(Random rng)
        {
            var indices = GetSelectedIndices();
            if (indices.Count < 2) return false;
            var items = new Track[indices.Count];
            for (int i = 0; i < indices.Count; i++) items[i] = _tracks[indices[i]];
            for (int i = items.Length - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                var tmp = items[i]; items[i] = items[j]; items[j] = tmp;
            }
            for (int i = 0; i < indices.Count; i++) _tracks[indices[i]] = items[i];
            Invalidate();
            var ev = TracksReordered;
            if (ev != null) ev();
            return true;
        }

        /// <summary>Fisher-Yates shuffles the entire track list.</summary>
        public bool ShuffleAll(Random rng)
        {
            if (_tracks.Count < 2) return false;
            for (int i = _tracks.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                var tmp = _tracks[i]; _tracks[i] = _tracks[j]; _tracks[j] = tmp;
            }
            Invalidate();
            var ev = TracksReordered;
            if (ev != null) ev();
            return true;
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

        private int InsertIndexAt(int y)
        {
            if (_tracks.Count == 0) return 0;
            if (y <= HeaderHeight) return _scrollOffset;
            double rel = (y - HeaderHeight) / (double)RowHeight;
            int idx = _scrollOffset + (int)Math.Round(rel);
            return Math.Max(0, Math.Min(_tracks.Count, idx));
        }

        private void SelectRange(int anchor, int target)
        {
            if (_tracks.Count == 0) return;
            anchor = Math.Max(0, Math.Min(_tracks.Count - 1, anchor));
            target = Math.Max(0, Math.Min(_tracks.Count - 1, target));
            int a = Math.Min(anchor, target);
            int b = Math.Max(anchor, target);
            _selected.Clear();
            for (int i = a; i <= b; i++) _selected.Add(i);
            _selectedIndex = target;
            _anchorIndex = anchor;
            EnsureVisible(target);
            Invalidate();
            var h = SelectionChanged;
            if (h != null) h(_selectedIndex);
        }

        private void BeginReorderDrag()
        {
            if (_selected.Count == 0 || !AllowReorder) return;
            _reordering = true;
            _pendingRowClick = false;
            Capture = true;
            Cursor = Cursors.SizeAll;

            if (_ghost == null) _ghost = new DragGhostWindow();
            var sel = GetSelectedTracks();
            if (sel.Count == 1)
            {
                _ghost.SetContent(sel[0].DisplayTitle, ArtistAlbum(sel[0]));
            }
            else
            {
                _ghost.SetContent("Moving " + sel.Count + " tracks", sel[0].DisplayTitle);
            }
            var scr = Cursor.Position;
            _ghost.Location = new Point(scr.X + Gfx.S(16), scr.Y + Gfx.S(12));
            _ghost.Show();
            _autoScrollTimer.Start();
        }

        private void CancelReorder()
        {
            _pendingRowClick = false;
            if (!_reordering) return;
            _reordering = false;
            _dropInsertIndex = -1;
            _autoScrollDir = 0;
            _autoScrollTimer.Stop();
            Capture = false;
            Cursor = Cursors.Default;
            if (_ghost != null) _ghost.Hide();
            Invalidate();
        }

        private void OnAutoScrollTick(object sender, EventArgs e)
        {
            if (!_reordering || _autoScrollDir == 0 || MaxScrollOffset <= 0) return;
            int next = Math.Max(0, Math.Min(MaxScrollOffset, _scrollOffset + _autoScrollDir));
            if (next != _scrollOffset)
            {
                _scrollOffset = next;
                var pt = PointToClient(Cursor.Position);
                _dropInsertIndex = InsertIndexAt(pt.Y);
                Invalidate();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_reordering)
            {
                _dropInsertIndex = InsertIndexAt(e.Y);
                var scr = Cursor.Position;
                if (_ghost != null) _ghost.Location = new Point(scr.X + Gfx.S(16), scr.Y + Gfx.S(12));

                if (e.Y < HeaderHeight + RowHeight) _autoScrollDir = -1;
                else if (e.Y > ClientSize.Height - RowHeight) _autoScrollDir = 1;
                else _autoScrollDir = 0;

                Invalidate();
                return;
            }
            if (_pendingRowClick && AllowReorder && e.Button == MouseButtons.Left)
            {
                var drag = SystemInformation.DragSize;
                if (Math.Abs(e.X - _dragStartPt.X) >= drag.Width / 2 || Math.Abs(e.Y - _dragStartPt.Y) >= drag.Height / 2)
                {
                    BeginReorderDrag();
                    _dropInsertIndex = InsertIndexAt(e.Y);
                    Invalidate();
                    return;
                }
            }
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

            int dh = (_compactMode && e.Y < HeaderHeight) ? HitDivider(e.X) : -1;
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
            if (_reordering)
            {
                int insertAt = _dropInsertIndex;
                CancelReorder();
                if (insertAt >= 0) MoveSelectedTo(insertAt);
                return;
            }
            if (_pendingRowClick)
            {
                int idx = _pendingRowIdx;
                _pendingRowClick = false;
                if (e.Button == MouseButtons.Left && (ModifierKeys & (Keys.Control | Keys.Shift)) == 0 && idx >= 0 && idx < _tracks.Count)
                    SelectedIndex = idx;
            }
            _draggingScroll = false;
            _resizeCol = -1;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_reordering) return;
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
            int step = _compactMode ? 3 : 2;
            int next = Math.Max(0, Math.Min(MaxScrollOffset, _scrollOffset + (e.Delta > 0 ? -step : step)));
            if (next != _scrollOffset) { _scrollOffset = next; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Y < HeaderHeight)
            {
                if (_compactMode)
                {
                    int d = HitDivider(e.X);
                    if (d >= 0 && e.Button == MouseButtons.Left)
                    {
                        _resizeCol = d;
                        _resizeStartX = e.X;
                        _resizeStartW = _cols[d].Width;
                        return;
                    }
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
            if (idx < 0) return;

            bool ctrl = (ModifierKeys & Keys.Control) != 0;
            bool shift = (ModifierKeys & Keys.Shift) != 0;

            if (e.Button == MouseButtons.Right)
            {
                // Preserve multi-selection when right-clicking on an already selected row (e.g. after Ctrl+A or Shift+Click).
                if (!_selected.Contains(idx)) SelectedIndex = idx;
                else _selectedIndex = idx;
                var ctx = TrackContextMenuRequested;
                if (ctx != null) ctx(idx, e.Location);
                return;
            }

            if (e.Button == MouseButtons.Left)
            {
                if (shift)
                {
                    int anchor = _anchorIndex >= 0 ? _anchorIndex : (_selectedIndex >= 0 ? _selectedIndex : idx);
                    SelectRange(anchor, idx);
                }
                else if (ctrl)
                {
                    if (_selected.Contains(idx))
                    {
                        _selected.Remove(idx);
                        if (_selectedIndex == idx)
                            _selectedIndex = _selected.Count > 0 ? _selected.First() : -1;
                    }
                    else
                    {
                        _selected.Add(idx);
                        _selectedIndex = idx;
                    }
                    _anchorIndex = idx;
                    Invalidate();
                    var h = SelectionChanged;
                    if (h != null) h(_selectedIndex);
                }
                else if (_selected.Contains(idx))
                {
                    // Keep multi-selection intact in case the user starts dragging these items.
                    _pendingRowClick = true;
                    _pendingRowIdx = idx;
                    _dragStartPt = e.Location;
                    _selectedIndex = idx;
                }
                else
                {
                    SelectedIndex = idx;
                    _pendingRowClick = true;
                    _pendingRowIdx = idx;
                    _dragStartPt = e.Location;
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
                case Keys.Escape:
                    return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape && _reordering)
            {
                CancelReorder();
                e.Handled = true;
                return;
            }
            if (_tracks.Count == 0) return;

            if (e.Control && e.KeyCode == Keys.A)
            {
                SelectAll();
                e.Handled = true;
                return;
            }

            int visibleRows = VisibleRowCount;
            int next = _selectedIndex;
            bool moveKey = false;
            if (e.KeyCode == Keys.Down) { next = _selectedIndex < 0 ? 0 : Math.Min(_tracks.Count - 1, _selectedIndex + 1); moveKey = true; }
            else if (e.KeyCode == Keys.Up) { next = _selectedIndex <= 0 ? 0 : _selectedIndex - 1; moveKey = true; }
            else if (e.KeyCode == Keys.PageDown) { next = Math.Min(_tracks.Count - 1, Math.Max(0, _selectedIndex) + visibleRows); moveKey = true; }
            else if (e.KeyCode == Keys.PageUp) { next = Math.Max(0, _selectedIndex - visibleRows); moveKey = true; }
            else if (e.KeyCode == Keys.Home) { next = 0; moveKey = true; }
            else if (e.KeyCode == Keys.End) { next = _tracks.Count - 1; moveKey = true; }

            if (moveKey)
            {
                if (e.Shift)
                {
                    int anchor = _anchorIndex >= 0 ? _anchorIndex : Math.Max(0, _selectedIndex);
                    SelectRange(anchor, next);
                }
                else
                {
                    SelectedIndex = next;
                }
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Enter && _selectedIndex >= 0) { var act = TrackActivated; if (act != null) act(_selectedIndex); e.Handled = true; }
            else if (e.KeyCode == Keys.Delete && _selected.Count > 0) { var rem = RemoveRequested; if (rem != null) rem(_selectedIndex); e.Handled = true; }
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
            int key = -1;
            if (_compactMode)
            {
                int col = HitColumn(x);
                if (col < 0) return;
                key = _cols[col].SortKey;
            }
            else
            {
                int contentW = Math.Max(Gfx.S(260), ClientSize.Width - ScrollBarWidth);
                int idxW = Gfx.S(46), rgW = Gfx.S(84), durW = Gfx.S(70), inset = Gfx.S(10);
                int flexW = Math.Max(Gfx.S(180), contentW - inset * 2 - idxW - rgW - durW);
                int titleX = inset + idxW;
                int albumX = titleX + (int)(flexW * 0.56);
                int rgX = titleX + flexW;
                int durX = rgX + rgW;
                if (x >= titleX && x < albumX) key = SortTitle;
                else if (x >= albumX && x < rgX) key = SortArtist;
                else if (x >= rgX && x < durX) key = SortGain;
                else if (x >= durX) key = SortDuration;
            }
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
            var ev = TracksReordered;
            if (ev != null) ev();
        }

        internal static float DisplayGainDb(Track t, float rawDb)
        {
            if (t != null &&
                !string.IsNullOrEmpty(t.FilePath) &&
                t.FilePath.EndsWith(".opus", StringComparison.OrdinalIgnoreCase) &&
                t.ReplayGain != null &&
                string.Equals(t.ReplayGain.Source, "r128", StringComparison.OrdinalIgnoreCase))
            {
                return rawDb - 5.0f;
            }
            return rawDb;
        }

        private static float GainOf(Track t)
        {
            if (t.ReplayGain == null || !t.ReplayGain.HasAnyGain) return float.MinValue;
            float raw = t.ReplayGain.TrackGainDb ?? t.ReplayGain.AlbumGainDb ?? 0f;
            return DisplayGainDb(t, raw);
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
            if (_compactMode) PaintCompact(e.Graphics);
            else PaintModern(e.Graphics);
        }

        private void PaintCompact(Graphics g)
        {
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            int hh = HeaderHeight;
            int rh = RowHeight;
            bool scrollable = MaxScrollOffset > 0;
            int contentW = w - (scrollable ? ScrollBarWidth : 0);

            g.FillRectangle(_windowBg, 0, 0, w, h);

            // Header
            g.FillRectangle(_headerBg, 0, 0, w, hh);
            g.DrawLine(_borderPen, 0, hh - 1, w, hh - 1);
            int hx = 0;
            for (int i = 0; i < _cols.Length; i++)
            {
                var col = _cols[i];
                if (col.Header.Length > 0)
                {
                    bool sorted = col.SortKey >= 0 && col.SortKey == _sortKey;
                    var r = new Rectangle(hx + CellPad, 0, Math.Max(0, col.Width - CellPad * 2), hh - 1);
                    var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis |
                                (col.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
                    TextRenderer.DrawText(g, col.Header, _headerFont, r, sorted ? UiPalette.TextHeading : UiPalette.TextSecondary, flags);
                    if (sorted) PaintSortArrow(g, hx + col.Width - Gfx.S(9), hh / 2, col.Right ? hx + Gfx.S(9) : -1);
                }
                hx += col.Width;
                using (var p = new Pen(i == _dividerHover || i == _resizeCol ? UiPalette.Accent : UiPalette.Border))
                    g.DrawLine(p, hx - 1, Gfx.S(4), hx - 1, hh - Gfx.S(5));
            }

            if (_tracks.Count == 0)
            {
                PaintEmptyState(g, new Rectangle(0, hh, w, Math.Max(40, h - hh)));
                return;
            }

            var oldClip = g.Clip;
            g.SetClip(new Rectangle(0, hh, contentW, Math.Max(0, h - hh)));

            int firstRow = _scrollOffset;
            int lastRow = Math.Min(_tracks.Count - 1, firstRow + VisibleRowCount + 1);
            int tableW = Math.Min(contentW, ColumnX(_cols.Length));
            var cellFlags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

            for (int i = firstRow; i <= lastRow; i++)
            {
                int y = hh + (i - firstRow) * rh;
                var tr = _tracks[i];
                bool isSelected = _selected.Contains(i);
                bool isFocus = (i == _selectedIndex);
                bool isHovered = (i == _hoveredIndex);
                bool isPlaying = !string.IsNullOrEmpty(_playingTrackId) && string.Equals(tr.Id, _playingTrackId, StringComparison.Ordinal);

                if (isSelected)
                {
                    g.FillRectangle(_selectedBg, 0, y, contentW, rh);
                    if (isFocus) g.DrawRectangle(_focusPen, 0, y, Math.Max(1, tableW - 1), rh - 1);
                }
                else if (isHovered)
                {
                    g.FillRectangle(_hoverBg, 0, y, contentW, rh);
                }

                Color main = isPlaying ? UiPalette.AccentBright : (isSelected ? UiPalette.TextHeading : UiPalette.TextPrimary);
                Color sub = isPlaying ? UiPalette.AccentBright : (isSelected ? UiPalette.TextPrimary : UiPalette.TextSecondary);
                Font font = isPlaying ? _rowBoldFont : _rowFont;

                int x = 0;
                for (int c = 0; c < _cols.Length; c++)
                {
                    var col = _cols[c];
                    var cell = new Rectangle(x + CellPad, y, Math.Max(0, col.Width - CellPad * 2), rh);
                    var flags = cellFlags | (col.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
                    switch (c)
                    {
                        case ColPlaying:
                            if (isPlaying) PaintPlayingMarker(g, x + col.Width / 2, y + rh / 2);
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
                                float gv = DisplayGainDb(tr, tr.ReplayGain.TrackGainDb ?? tr.ReplayGain.AlbumGainDb ?? 0f);
                                TextRenderer.DrawText(g, string.Format("{0:+0.0;-0.0;+0.0} dB", gv), _rowFont, cell,
                                    isSelected || isPlaying ? UiPalette.AccentBright : Gfx.Mix(UiPalette.TextSecondary, UiPalette.AccentBright, 0.45f), flags);
                            }
                            break;
                    }
                    x += col.Width;
                }
            }

            PaintDropLine(g, hh, rh, contentW);
            g.Clip = oldClip;

            if (scrollable) PaintScrollBar(g, w, h, hh);
        }

        private void PaintModern(Graphics g)
        {
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            int hh = HeaderHeight;
            int rh = RowHeight;
            bool scrollable = MaxScrollOffset > 0;
            int contentW = w - (scrollable ? ScrollBarWidth : 0);
            int inset = Gfx.S(10);
            int idxW = Gfx.S(46), rgW = Gfx.S(84), durW = Gfx.S(70);
            int flexW = Math.Max(Gfx.S(180), contentW - inset * 2 - idxW - rgW - durW);
            int titleX = inset + idxW;
            int titleW = (int)(flexW * 0.56);
            int albumX = titleX + titleW;
            int albumW = flexW - titleW;
            int rgX = albumX + albumW;
            int durX = rgX + rgW;

            g.FillRectangle(_windowBg, 0, 0, w, h);

            TextRenderer.DrawText(g, "#", _headerFont, new Rectangle(inset, 0, idxW, hh), UiPalette.TextMuted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, "TITLE", _headerFont, new Rectangle(titleX + 4, 0, titleW - 8, hh), UiPalette.TextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, "ALBUM", _headerFont, new Rectangle(albumX + 4, 0, albumW - 8, hh), UiPalette.TextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, "GAIN", _headerFont, new Rectangle(rgX, 0, rgW - 8, hh), UiPalette.TextMuted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, "TIME", _headerFont, new Rectangle(durX, 0, durW - 10, hh), UiPalette.TextMuted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            g.DrawLine(_borderPen, inset, hh - 1, contentW - inset, hh - 1);

            if (_tracks.Count == 0)
            {
                PaintEmptyState(g, new Rectangle(0, hh, w, Math.Max(40, h - hh)));
                return;
            }

            var oldClip = g.Clip;
            g.SetClip(new Rectangle(0, hh, contentW, Math.Max(0, h - hh)));

            int firstRow = _scrollOffset;
            int lastRow = Math.Min(_tracks.Count - 1, firstRow + VisibleRowCount + 1);
            float radius = Gfx.S(8);

            for (int i = firstRow; i <= lastRow; i++)
            {
                int y = hh + (i - firstRow) * rh;
                var tr = _tracks[i];
                bool isSelected = _selected.Contains(i);
                bool isHovered = (i == _hoveredIndex);
                bool isPlaying = !string.IsNullOrEmpty(_playingTrackId) && string.Equals(tr.Id, _playingTrackId, StringComparison.Ordinal);

                var rowRect = new RectangleF(inset, y + Gfx.S(2), contentW - inset * 2, rh - Gfx.S(4));
                if (isSelected || isHovered)
                {
                    var prev = g.SmoothingMode;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    Gfx.FillRound(g, isSelected ? _selectedBg : _hoverBg, rowRect, radius);
                    if (isSelected)
                        Gfx.FillRound(g, _accentBrush, new RectangleF(rowRect.X, rowRect.Y + Gfx.S(10), Gfx.S(3), rowRect.Height - Gfx.S(20)), Gfx.S(1.5f));
                    g.SmoothingMode = prev;
                }

                int cy = y + rh / 2;
                if (isPlaying)
                    PaintPlayingMarker(g, inset + idxW / 2, cy);
                else
                    TextRenderer.DrawText(g, (i + 1).ToString(), _subFont, new Rectangle(inset, y, idxW, rh), UiPalette.TextMuted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

                int lineH = Gfx.S(18);
                int tx = titleX + Gfx.S(4);
                int tw = Math.Max(20, titleW - Gfx.S(12));
                TextRenderer.DrawText(g, tr.DisplayTitle, isPlaying ? _modernTitleBold : _modernTitleFont,
                    new Rectangle(tx, cy - lineH, tw, lineH), isPlaying ? UiPalette.AccentBright : UiPalette.TextHeading,
                    TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                string artist = string.IsNullOrWhiteSpace(tr.Artist) ? "Unknown artist" : tr.Artist.Trim();
                TextRenderer.DrawText(g, artist, _subFont, new Rectangle(tx, cy + Gfx.S(1), tw, lineH),
                    isSelected ? UiPalette.TextSecondary : UiPalette.TextMuted,
                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                string album = string.IsNullOrWhiteSpace(tr.Album) ? "\u2014" : tr.Album.Trim();
                TextRenderer.DrawText(g, album, _subFont, new Rectangle(albumX + Gfx.S(4), y, albumW - Gfx.S(12), rh),
                    isSelected ? UiPalette.TextPrimary : UiPalette.TextSecondary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                if (tr.ReplayGain != null && tr.ReplayGain.HasAnyGain)
                {
                    float gv = DisplayGainDb(tr, tr.ReplayGain.TrackGainDb ?? tr.ReplayGain.AlbumGainDb ?? 0f);
                    string gt = string.Format("{0:+0.0;-0.0;+0.0} dB", gv);
                    int cw = TextRenderer.MeasureText(g, gt, _subFont, Size.Empty, TextFormatFlags.NoPadding).Width + Gfx.S(14);
                    int ch = Gfx.S(20);
                    var chip = new RectangleF(rgX + rgW - Gfx.S(8) - cw, y + (rh - ch) / 2f, cw, ch);
                    var prev = g.SmoothingMode;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var b = new SolidBrush(Color.FromArgb(38, UiPalette.Accent))) Gfx.FillRound(g, b, chip, ch / 2f);
                    g.SmoothingMode = prev;
                    TextRenderer.DrawText(g, gt, _subFont, Rectangle.Round(chip), UiPalette.AccentBright,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                }
                else
                {
                    TextRenderer.DrawText(g, "\u2014", _subFont, new Rectangle(rgX, y, rgW - Gfx.S(8), rh), Color.FromArgb(72, 74, 94),
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }

                TextRenderer.DrawText(g, AppStore.FormatDuration(tr.DurationMs), _subFont, new Rectangle(durX, y, durW - Gfx.S(10), rh),
                    UiPalette.TextSecondary, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }

            PaintDropLine(g, hh, rh, contentW);
            g.Clip = oldClip;

            if (scrollable) PaintScrollBar(g, w, h, hh);
        }

        private void PaintDropLine(Graphics g, int hh, int rh, int contentW)
        {
            if (!_reordering || _dropInsertIndex < 0) return;
            int y = hh + (_dropInsertIndex - _scrollOffset) * rh;
            if (y < hh - 2 || y > ClientSize.Height + 2) return;
            var prev = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(UiPalette.AccentBright, 2f))
                g.DrawLine(pen, Gfx.S(8), y, contentW - Gfx.S(8), y);
            g.FillEllipse(_playGlyphBrush, Gfx.S(4), y - Gfx.S(4), Gfx.S(8), Gfx.S(8));
            g.SmoothingMode = prev;
        }

        private void PaintScrollBar(Graphics g, int w, int h, int hh)
        {
            int trackX = w - ScrollBarWidth;
            g.FillRectangle(_scrollTrackBrush, trackX, hh, ScrollBarWidth, h - hh);
            int trackTop = hh + Gfx.S(2);
            int trackH = Math.Max(20, h - hh - Gfx.S(4));
            int thumbH = Math.Max(Gfx.S(28), (int)(trackH * (VisibleRowCount / (double)_tracks.Count)));
            int thumbY = trackTop + (int)((trackH - thumbH) * (_scrollOffset / (double)MaxScrollOffset));
            int tw = (_scrollHover || _draggingScroll) ? Gfx.S(8) : Gfx.S(6);
            var prev = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Gfx.FillRound(g, (_scrollHover || _draggingScroll) ? _scrollHotBrush : _scrollBrush,
                new RectangleF(trackX + (ScrollBarWidth - tw) / 2f, thumbY, tw, thumbH), tw / 2f);
            g.SmoothingMode = prev;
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
                CancelReorder();
                _autoScrollTimer.Dispose();
                if (_ghost != null) { _ghost.Dispose(); _ghost = null; }
                _headerFont.Dispose();
                _rowFont.Dispose();
                _rowBoldFont.Dispose();
                _modernTitleFont.Dispose();
                _modernTitleBold.Dispose();
                _subFont.Dispose();
                _windowBg.Dispose();
                _headerBg.Dispose();
                _borderPen.Dispose();
                _hoverBg.Dispose();
                _selectedBg.Dispose();
                _focusPen.Dispose();
                _accentBrush.Dispose();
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
                    if (rg.TrackGainDb.HasValue) Add("Track gain", string.Format("{0:+0.00;-0.00;+0.00} dB", VirtualPlaylistView.DisplayGainDb(track, rg.TrackGainDb.Value)));
                    if (rg.TrackPeak.HasValue) Add("Track peak", rg.TrackPeak.Value.ToString("0.000000"));
                    if (rg.AlbumGainDb.HasValue) Add("Album gain", string.Format("{0:+0.00;-0.00;+0.00} dB", VirtualPlaylistView.DisplayGainDb(track, rg.AlbumGainDb.Value)));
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
