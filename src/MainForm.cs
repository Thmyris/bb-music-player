using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using BarkBark;

namespace BBMusicPlayer
{
    public sealed class MainForm : Form
    {
        private readonly AudioEngine _engine = new AudioEngine();
        private readonly AppSettings _settings;
        private readonly List<Playlist> _playlists;
        private readonly Random _rng = new Random();

        private readonly SpectrumAnalyzerControl _spectrum = new SpectrumAnalyzerControl();
        private readonly ModernVolumeSlider _volumeCtrl = new ModernVolumeSlider();
        private readonly ModernSeekBar _seekBar = new ModernSeekBar();
        private readonly PropertiesView _trackInfo = new PropertiesView();
        private readonly VirtualPlaylistView _playlistView = new VirtualPlaylistView();
        private readonly PlaylistTabs _tabs = new PlaylistTabs();
        private readonly SearchField _searchField = new SearchField();
        private readonly TextBox _searchBox;
        private readonly SplitContainer _mainSplit = new SplitContainer();
        private readonly SplitContainer _topSplit = new SplitContainer();

        private readonly Label _statusTech = new Label();
        private readonly Label _statusCount = new Label();
        private readonly Label _statusBanner = new Label();
        private readonly PillButton _orderBtn = new PillButton();
        private readonly PillButton _rgPillBtn = new PillButton();
        private readonly ToolTip _volTip = new ToolTip();
        private IconButton _playBtn;
        private IconButton _pauseBtn;
        private IconButton _stopBtn;
        private IconButton _prevBtn;
        private IconButton _nextBtn;
        private Panel _header;
        private Panel _toolPanel;
        private Panel _searchWrap;
        private Panel _orderWrap;
        private CaptionButton _capMin, _capMax, _capClose;
        private string _headerTitle = "";
        private string _lastTech = "";

        private readonly Font _headerTitleFont = new Font("Segoe UI", 9f);
        private Bitmap _brandBmp;

        private readonly System.Windows.Forms.Timer _uiTimer = new System.Windows.Forms.Timer();
        private readonly ContextMenuStrip _trackMenu = new ContextMenuStrip();
        private readonly ContextMenuStrip _orderMenu = new ContextMenuStrip();

        private int _activePlaylistIdx;
        private int _playingPlaylistIdx = -1;
        private int _playingTrackIdx = -1;
        private Track _playingTrack;
        private AppliedGain _currentAppliedGain;
        private List<Track> _visibleTracks = new List<Track>();
        private string _searchQuery = "";
        private string _orderName = "Default";
        private volatile bool _scanCancel;
        private volatile bool _scanRunning;

        public MainForm()
        {
            Theme.Current = Theme.DarkOnly(UiPalette.Accent);
            _settings = AppStore.LoadSettings();
            _playlists = AppStore.LoadPlaylists();
            _activePlaylistIdx = Math.Max(0, Math.Min(_playlists.Count - 1, _settings.ActivePlaylistIndex));
            _searchBox = _searchField.Box;

            Text = App.Name;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(Math.Max(880, _settings.WindowWidth), Math.Max(580, _settings.WindowHeight));
            MinimumSize = new Size(820, 520);
            BackColor = UiPalette.BgWindow;
            ForeColor = UiPalette.TextPrimary;
            Font = new Font("Segoe UI", 9f);
            KeyPreview = true;

            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            try { if (Icon != null) using (var ic = new Icon(Icon, 32, 32)) _brandBmp = ic.ToBitmap(); } catch { }

            BuildLayout();
            BuildTrackContextMenu();
            BuildOrderMenu();
            WireEvents();

            _volumeCtrl.Value = _settings.Volume;
            _volTip.SetToolTip(_volumeCtrl, "Volume " + (int)Math.Round(_settings.Volume * 100) + "%");
            UpdateOrderButtonText();
            RefreshSidebarPlaylists();
            RefreshPlaylistView();
            UpdateGainAndStatus();
            UpdateTransportUi();
            UpdateStatusTech();

            HandleCreated += (s, e) => Theme.Current.ApplyTitleBar(Handle);
            Load += (s, e) => ApplySplitters();

            _uiTimer.Interval = 33;
            _uiTimer.Tick += OnUiTick;
            _uiTimer.Start();
        }

        private static int S(float px) { return Dpi.Px(px); }

        // --- Custom title bar: keep the native frame (snap, shadow, resize, animations) but drop the OS caption ---
        private const int WM_NCCALCSIZE = 0x0083, WM_NCHITTEST = 0x0084;
        private const int HTCLIENT = 1, HTCAPTION = 2, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;
            SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
            {
                // rgrc[0] is the first RECT of NCCALCSIZE_PARAMS: left, top, right, bottom
                int origLeft = System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 0);
                int origTop = System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 4);
                base.WndProc(ref m);
                int newLeft = System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 0);
                // Normal: client starts at the window top (no caption). Maximized: inset by the frame so nothing hangs off-screen.
                int top = WindowState == FormWindowState.Maximized ? origTop + (newLeft - origLeft) : origTop;
                System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 4, top);
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == WM_NCHITTEST)
            {
                base.WndProc(ref m);
                if ((int)m.Result != HTCLIENT || _header == null) return;
                long lp = m.LParam.ToInt64();
                var pt = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                if (WindowState != FormWindowState.Maximized && pt.Y < S(5))
                {
                    int corner = S(12);
                    m.Result = (IntPtr)(pt.X < corner ? HTTOPLEFT : pt.X >= ClientSize.Width - corner ? HTTOPRIGHT : HTTOP);
                }
                else if (pt.Y < _header.Height)
                {
                    m.Result = (IntPtr)HTCAPTION;
                }
                return;
            }
            base.WndProc(ref m);
        }

        private static void BorderLine(Control c, bool top, bool bottom, bool right)
        {
            c.Paint += (s, e) =>
            {
                using (var p = new Pen(UiPalette.Border))
                {
                    if (top) e.Graphics.DrawLine(p, 0, 0, c.Width, 0);
                    if (bottom) e.Graphics.DrawLine(p, 0, c.Height - 1, c.Width, c.Height - 1);
                    if (right) e.Graphics.DrawLine(p, c.Width - 1, 0, c.Width - 1, c.Height);
                }
            };
        }

        private void BuildLayout()
        {
            // --- 1. Title bar row: icon, menus, transport, volume | now playing | search, order, window buttons ---
            var header = new DragPanel { Dock = DockStyle.Top, Height = S(40), BackColor = UiPalette.BgHeader, Padding = new Padding(0, 0, 0, 1) };
            _header = header;
            BorderLine(header, false, true, false);
            header.Paint += PaintHeaderTitle;

            var brand = new DragPanel { Dock = DockStyle.Left, Width = S(40), BackColor = UiPalette.BgHeader };
            brand.Paint += (s, e) =>
            {
                if (_brandBmp == null) return;
                int icon = S(20);
                e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                e.Graphics.DrawImage(_brandBmp, new Rectangle((brand.Width - icon) / 2 + S(2), (brand.Height - icon) / 2, icon, icon));
            };

            var menu = new MenuStrip
            {
                Dock = DockStyle.Left,
                LayoutStyle = ToolStripLayoutStyle.HorizontalStackWithOverflow,
                AutoSize = false,
                CanOverflow = false,
                BackColor = UiPalette.BgHeader,
                ForeColor = UiPalette.TextPrimary,
                Renderer = Theme.Current.MenuRenderer(),
                Padding = new Padding(0),
                Font = new Font("Segoe UI", 9f),
            };
            foreach (var item in BuildMenuItems())
            {
                item.ForeColor = UiPalette.TextPrimary;
                item.Padding = new Padding(S(5), S(2), S(5), S(2));
                menu.Items.Add(item);
            }
            int menuW = menu.Padding.Horizontal + S(8);
            foreach (ToolStripItem item in menu.Items)
                menuW += item.GetPreferredSize(Size.Empty).Width + item.Margin.Horizontal;
            menu.Width = menuW;

            // Transport + volume, foobar-style, right after the menus
            _toolPanel = new DragPanel { Dock = DockStyle.Left, BackColor = UiPalette.BgHeader };
            _stopBtn = MakeIconBtn(Glyph.Stop, "Stop", () => StopPlayback());
            _playBtn = MakeIconBtn(Glyph.Play, "Play", () => PlayButtonPressed());
            _pauseBtn = MakeIconBtn(Glyph.Pause, "Pause (Space)", () => TogglePause());
            _prevBtn = MakeIconBtn(Glyph.Prev, "Previous (Ctrl+Left)", () => PlayPrevious());
            _nextBtn = MakeIconBtn(Glyph.Next, "Next (Ctrl+Right)", () => PlayNext(false));
            int bx = S(8);
            foreach (var b in new[] { _stopBtn, _playBtn, _pauseBtn, _prevBtn, _nextBtn })
            {
                b.Size = new Size(S(30), S(30));
                b.GlyphScale = b == _stopBtn ? 0.4f : 0.46f;
                b.Location = new Point(bx, (S(40) - 1 - b.Height) / 2);
                _toolPanel.Controls.Add(b);
                bx += b.Width + S(1);
            }
            bx += S(4);
            _toolPanel.Width = bx;
            _toolPanel.Paint += (s, e) =>
            {
                using (var p = new Pen(UiPalette.Border))
                    e.Graphics.DrawLine(p, S(2), S(10), S(2), _toolPanel.Height - S(11));
            };

            // Right side: search, order, window buttons
            _searchWrap = new DragPanel
            {
                Dock = DockStyle.Right,
                Width = S(240),
                BackColor = UiPalette.BgHeader,
                Padding = new Padding(S(6), S(6), S(6), S(7)),
            };
            _searchField.Dock = DockStyle.Fill;
            _searchField.Placeholder = "Search  (Ctrl+F)";
            _searchWrap.Controls.Add(_searchField);

            _orderWrap = new DragPanel { Dock = DockStyle.Right, BackColor = UiPalette.BgHeader };
            _orderBtn.Height = S(26);
            _orderBtn.Font = new Font("Segoe UI", 8.5f);
            _orderBtn.ToolTipText = "Playback order";
            _orderBtn.Click += (s, e) => _orderMenu.Show(_orderBtn, new Point(0, _orderBtn.Height + S(2)));
            _orderWrap.Controls.Add(_orderBtn);
            Action layoutOrder = () =>
            {
                _orderWrap.Width = _orderBtn.Width + S(8);
                _orderBtn.Location = new Point(S(2), (S(40) - 1 - _orderBtn.Height) / 2);
            };
            _orderBtn.SizeChanged += (s, e) => { layoutOrder(); LayoutHeader(); };
            layoutOrder();

            var captionPanel = new Panel { Dock = DockStyle.Right, BackColor = UiPalette.BgHeader };
            _capClose = new CaptionButton(CaptionKind.Close) { Dock = DockStyle.Right };
            _capMax = new CaptionButton(CaptionKind.Maximize) { Dock = DockStyle.Right };
            _capMin = new CaptionButton(CaptionKind.Minimize) { Dock = DockStyle.Right };
            _capClose.Click += (s, e) => Close();
            _capMax.Click += (s, e) => WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
            _capMin.Click += (s, e) => WindowState = FormWindowState.Minimized;
            captionPanel.Controls.Add(_capMin);
            captionPanel.Controls.Add(_capMax);
            captionPanel.Controls.Add(_capClose);
            captionPanel.Width = _capMin.Width + _capMax.Width + _capClose.Width;
            Resize += (s, e) => _capMax.Maximized = WindowState == FormWindowState.Maximized;

            // Docking runs from the last-added control, so add right-most items before their left neighbours
            header.Controls.Add(_searchWrap);
            header.Controls.Add(_orderWrap);
            header.Controls.Add(captionPanel);
            header.Controls.Add(_toolPanel);
            header.Controls.Add(menu);
            header.Controls.Add(brand);
            _brand = brand;
            _menu = menu;
            _captionPanel = captionPanel;
            header.Resize += (s, e) => LayoutHeader();

            // --- 2. Seek bar row ---
            var seekRow = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(24),
                BackColor = UiPalette.BgHeader,
                Padding = new Padding(S(4), S(3), S(4), S(4)),
            };
            BorderLine(seekRow, false, true, false);
            _seekBar.BackColor = UiPalette.BgHeader;
            _seekBar.Dock = DockStyle.Fill;
            var volWrap = new Panel { Dock = DockStyle.Right, Width = S(132), BackColor = UiPalette.BgHeader };
            _volumeCtrl.BackColor = UiPalette.BgHeader;
            _volumeCtrl.Size = new Size(S(104), S(17));
            _volumeCtrl.Location = new Point(S(22), 0);
            var volIcon = new IconButton { Glyph = Glyph.VolumeHigh, Interactive = false, GlyphScale = 0.8f, Size = new Size(S(17), S(17)), Location = new Point(S(4), 0), Cursor = Cursors.Default };
            volIcon.BackColor = UiPalette.BgHeader;
            volWrap.Controls.Add(volIcon);
            volWrap.Controls.Add(_volumeCtrl);
            seekRow.Controls.Add(_seekBar);
            seekRow.Controls.Add(volWrap);

            // --- 3. Status bar: tech info | messages | item count, ReplayGain ---
            var status = new Panel { Dock = DockStyle.Bottom, Height = S(24), BackColor = UiPalette.BgHeader };
            BorderLine(status, true, false, false);
            foreach (var l in new[] { _statusTech, _statusCount, _statusBanner })
            {
                l.AutoSize = false;
                l.BackColor = UiPalette.BgHeader;
                l.Font = new Font("Segoe UI", 8.5f);
                l.TextAlign = ContentAlignment.MiddleLeft;
                l.UseMnemonic = false;
                l.AutoEllipsis = true;
                l.Padding = new Padding(S(8), S(1), S(8), 0);
            }
            _statusTech.Dock = DockStyle.Left;
            _statusTech.ForeColor = UiPalette.TextSecondary;
            _statusTech.TextChanged += (s, e) => _statusTech.Width = TextRenderer.MeasureText(_statusTech.Text, _statusTech.Font).Width + S(24);
            _statusBanner.Dock = DockStyle.Fill;
            _statusBanner.ForeColor = UiPalette.AccentBright;
            _statusCount.Dock = DockStyle.Right;
            _statusCount.ForeColor = UiPalette.TextMuted;
            _statusCount.TextAlign = ContentAlignment.MiddleRight;
            _statusCount.TextChanged += (s, e) => _statusCount.Width = TextRenderer.MeasureText(_statusCount.Text, _statusCount.Font).Width + S(24);

            var rgWrap = new Panel { Dock = DockStyle.Right, BackColor = UiPalette.BgHeader };
            _rgPillBtn.Height = S(18);
            _rgPillBtn.Font = new Font("Segoe UI Semibold", 7.75f);
            _rgPillBtn.ToolTipText = "ReplayGain settings & scanner";
            _rgPillBtn.Click += (s, e) => OpenReplayGainDialog();
            rgWrap.Controls.Add(_rgPillBtn);
            Action layoutRg = () =>
            {
                rgWrap.Width = _rgPillBtn.Width + S(10);
                _rgPillBtn.Location = new Point(S(2), (S(24) - _rgPillBtn.Height) / 2 + S(1));
            };
            _rgPillBtn.SizeChanged += (s, e) => layoutRg();
            layoutRg();

            status.Controls.Add(_statusBanner);
            status.Controls.Add(_statusCount);
            status.Controls.Add(rgWrap);
            status.Controls.Add(_statusTech);

            // --- 4. Main area: [spectrum | properties] over [playlist tabs + track table] ---
            foreach (var sc in new[] { _mainSplit, _topSplit })
            {
                sc.Dock = DockStyle.Fill;
                sc.BackColor = UiPalette.BgHeader;
                sc.SplitterWidth = S(5);
                sc.TabStop = false;
                sc.Panel1.BackColor = UiPalette.BgWindow;
                sc.Panel2.BackColor = UiPalette.BgWindow;
            }
            _mainSplit.Orientation = Orientation.Horizontal;
            _mainSplit.FixedPanel = FixedPanel.Panel1;
            _topSplit.Orientation = Orientation.Vertical;
            _topSplit.FixedPanel = FixedPanel.Panel2;

            _spectrum.Dock = DockStyle.Fill;
            _topSplit.Panel1.Controls.Add(_spectrum);
            _trackInfo.Dock = DockStyle.Fill;
            _topSplit.Panel2.Controls.Add(_trackInfo);
            _mainSplit.Panel1.Controls.Add(_topSplit);

            _tabs.Dock = DockStyle.Top;
            _playlistView.Dock = DockStyle.Fill;
            _mainSplit.Panel2.Controls.Add(_playlistView);
            _mainSplit.Panel2.Controls.Add(_tabs);

            // Dock order: Fill first, then Bottom, then Tops (last added sits on top)
            Controls.Add(_mainSplit);
            Controls.Add(status);
            Controls.Add(seekRow);
            Controls.Add(header);
        }

        private Control _brand;
        private Control _menu;
        private Control _captionPanel;
        private bool _orderShort;

        private string OrderText(bool shortText)
        {
            return (shortText ? "" : "Order: ") + OrderLabel(_settings.Order) + "  \u25BE";
        }

        private void LayoutHeader()
        {
            if (_header == null || _brand == null) return;
            int fixedW = _brand.Width + _menu.Width + _toolPanel.Width + _captionPanel.Width;
            int fullOrderW = S(14) + TextRenderer.MeasureText(OrderText(false), _orderBtn.Font).Width + S(10) + S(8);
            bool wantShort = _header.ClientSize.Width - fixedW - fullOrderW < S(16);
            if (wantShort != _orderShort)
            {
                _orderShort = wantShort;
                UpdateOrderButtonText();
            }
            int free = _header.ClientSize.Width - fixedW - _orderWrap.Width;
            _searchWrap.Visible = free >= S(150);
            if (_searchWrap.Visible) _searchWrap.Width = Math.Min(S(260), free - S(10));
            _header.Invalidate();
        }

        private void ApplySplitters()
        {
            try
            {
                int top = _settings.SplitterTopDistance > 0 ? _settings.SplitterTopDistance : S(210);
                _mainSplit.SplitterDistance = Math.Max(S(90), Math.Min(_mainSplit.Height - S(150), top));
                int mid = _settings.SplitterMidDistance > 0 ? _settings.SplitterMidDistance : _topSplit.Width - S(440);
                _topSplit.SplitterDistance = Math.Max(S(160), Math.Min(_topSplit.Width - S(200), mid));
            }
            catch { }
        }

        private void PaintHeaderTitle(object sender, PaintEventArgs e)
        {
            if (string.IsNullOrEmpty(_headerTitle) || _toolPanel == null) return;
            int left = _toolPanel.Right + S(14);
            int right = (_searchWrap.Visible ? _searchWrap.Left : _orderWrap.Left) - S(14);
            if (right - left < S(60)) return;
            TextRenderer.DrawText(e.Graphics, _headerTitle, _headerTitleFont, new Rectangle(left, 0, right - left, _header.Height - 1),
                UiPalette.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }

        private void BuildOrderMenu()
        {
            _orderMenu.Renderer = Theme.Current.MenuRenderer();
            foreach (PlaybackOrder o in Enum.GetValues(typeof(PlaybackOrder)))
            {
                var order = o;
                var item = new ToolStripMenuItem(OrderLabel(order)) { Tag = order };
                item.Click += (s, e) => SetPlaybackOrder(order);
                _orderMenu.Items.Add(item);
            }
            _orderMenu.Opening += (s, e) =>
            {
                foreach (ToolStripMenuItem it in _orderMenu.Items)
                    it.Checked = (PlaybackOrder)it.Tag == _settings.Order;
            };
        }

        private static string OrderLabel(PlaybackOrder o)
        {
            switch (o)
            {
                case PlaybackOrder.RepeatPlaylist: return "Repeat (playlist)";
                case PlaybackOrder.RepeatTrack: return "Repeat (track)";
                case PlaybackOrder.Random: return "Random";
                case PlaybackOrder.ShuffleTracks: return "Shuffle (tracks)";
                case PlaybackOrder.ShuffleAlbums: return "Shuffle (albums)";
                default: return "Default";
            }
        }

        private void SetPlaybackOrder(PlaybackOrder order)
        {
            _settings.Order = order;
            UpdateOrderButtonText();
            UpdateGainAndStatus();
            AppStore.SaveSettings(_settings);
        }

        private void PlayButtonPressed()
        {
            if (_engine.IsActive && !_engine.IsPaused && _playlistView.SelectedIndex >= 0)
                PlayVisibleIndex(_playlistView.SelectedIndex);
            else
                PlayOrResume();
        }

        private void UpdateTransportUi()
        {
            bool active = _engine.IsActive;
            bool paused = active && _engine.IsPaused;
            _playBtn.Active = active && !paused;
            _pauseBtn.Active = paused;
        }

        private void UpdateStatusTech()
        {
            string text;
            var tr = _playingTrack;
            if (tr != null && _engine.IsActive)
            {
                var parts = new List<string>();
                if (_engine.IsPaused) parts.Add("Paused");
                if (!string.IsNullOrWhiteSpace(tr.Codec)) parts.Add(tr.Codec);
                if (tr.BitrateKbps > 0) parts.Add(tr.BitrateKbps + " kbps");
                if (tr.SampleRate > 0) parts.Add(tr.SampleRate + " Hz");
                if (tr.Channels > 0) parts.Add(tr.Channels == 1 ? "mono" : tr.Channels == 2 ? "stereo" : tr.Channels + " ch");
                long pos = _engine.PositionMs;
                if (tr.DurationMs > 0 && pos > tr.DurationMs) pos = tr.DurationMs;
                parts.Add(AppStore.FormatDuration(pos) + " / " + AppStore.FormatDuration(tr.DurationMs));
                text = string.Join("  |  ", parts);
            }
            else
            {
                text = "Stopped.";
            }
            if (text != _lastTech)
            {
                _lastTech = text;
                _statusTech.Text = text;
            }
        }

        private void UpdateStatusCount()
        {
            var pl = ActivePlaylist;
            long totalMs = 0;
            foreach (var t in pl.Tracks) totalMs += Math.Max(0L, t.DurationMs);
            string stats = pl.Tracks.Count == 1 ? "1 item" : pl.Tracks.Count + " items";
            if (totalMs > 0) stats += "  |  " + FormatLongDuration(totalMs);
            if (!string.IsNullOrWhiteSpace(_searchQuery))
                stats = _visibleTracks.Count + (_visibleTracks.Count == 1 ? " match" : " matches") + "  |  " + stats;
            _statusCount.Text = stats;
        }

        private static string FormatLongDuration(long ms)
        {
            var ts = TimeSpan.FromMilliseconds(ms);
            long hours = (long)ts.TotalHours;
            return hours > 0
                ? string.Format("{0}:{1:00}:{2:00}", hours, ts.Minutes, ts.Seconds)
                : string.Format("{0}:{1:00}", ts.Minutes, ts.Seconds);
        }

        private ToolStripItem[] BuildMenuItems()
        {
            var mFile = new ToolStripMenuItem("File");
            mFile.DropDownItems.Add("Add Files... (Ctrl+O)", null, (s, e) => PromptAddFiles());
            mFile.DropDownItems.Add("Add Folder... (Ctrl+D)", null, (s, e) => PromptAddFolder());
            mFile.DropDownItems.Add(new ToolStripSeparator());
            mFile.DropDownItems.Add("New Playlist", null, (s, e) => CreateNewPlaylist());
            mFile.DropDownItems.Add("Import Playlist (.m3u / .m3u8)...", null, (s, e) => ImportM3uPlaylist());
            mFile.DropDownItems.Add("Export Playlist (.m3u8)...", null, (s, e) => ExportM3uPlaylist());
            mFile.DropDownItems.Add(new ToolStripSeparator());
            mFile.DropDownItems.Add("Exit", null, (s, e) => Close());

            var mEdit = new ToolStripMenuItem("Edit");
            mEdit.DropDownItems.Add("Search Library (Ctrl+F)", null, (s, e) => FocusSearchBox());
            mEdit.DropDownItems.Add("Remove Selected from Playlist (Del)", null, (s, e) => RemoveSelectedFromPlaylist());
            mEdit.DropDownItems.Add("Clear Current Playlist", null, (s, e) => ClearCurrentPlaylist());

            var mView = new ToolStripMenuItem("View");
            var toggleSpec = new ToolStripMenuItem("Show Spectrum Visualizer") { Checked = true, CheckOnClick = true };
            toggleSpec.CheckedChanged += (s, e) => { _topSplit.Panel1Collapsed = !toggleSpec.Checked; };
            mView.DropDownItems.Add(toggleSpec);

            var mPlayback = new ToolStripMenuItem("Playback");
            mPlayback.DropDownItems.Add("Play / Pause (Space)", null, (s, e) => { if (_engine.IsActive) TogglePause(); else PlayOrResume(); });
            mPlayback.DropDownItems.Add("Stop", null, (s, e) => StopPlayback());
            mPlayback.DropDownItems.Add("Previous (Ctrl+Left)", null, (s, e) => PlayPrevious());
            mPlayback.DropDownItems.Add("Next (Ctrl+Right)", null, (s, e) => PlayNext(false));
            mPlayback.DropDownItems.Add(new ToolStripSeparator());
            mPlayback.DropDownItems.Add("ReplayGain Settings & Scanner...", null, (s, e) => OpenReplayGainDialog());

            var mLibrary = new ToolStripMenuItem("Library");
            mLibrary.DropDownItems.Add("Refresh Tags & ReplayGain", null, (s, e) => RefreshTagsForCurrentPlaylist());
            mLibrary.DropDownItems.Add("Scan Missing ReplayGain (ffmpeg)", null, (s, e) => StartReplayGainScan(false));
            mLibrary.DropDownItems.Add("Rescan All ReplayGain", null, (s, e) => StartReplayGainScan(true));

            var mHelp = new ToolStripMenuItem("Help");
            mHelp.DropDownItems.Add("Check for updates...", null, (s, e) => CheckForUpdatesManual());
            mHelp.DropDownItems.Add("About " + App.Name, null, (s, e) =>
            {
                MessageBox.Show(
                    this,
                    App.Name + " v" + App.Version + "\n\nNative dark Windows music player with ReplayGain 2.0 DSP, virtual playlists, and real-time FFT visualizer.",
                    "About " + App.Name,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            });

            return new ToolStripItem[] { mFile, mEdit, mView, mPlayback, mLibrary, mHelp };
        }

        private void BuildTrackContextMenu()
        {
            _trackMenu.Renderer = Theme.Current.MenuRenderer();
            _trackMenu.Items.Add("Play", null, (s, e) =>
            {
                if (_playlistView.SelectedIndex >= 0) PlayVisibleIndex(_playlistView.SelectedIndex);
            });
            _trackMenu.Items.Add("Scan ReplayGain for Track", null, (s, e) =>
            {
                var tr = _playlistView.SelectedTrack;
                if (tr != null) ScanSingleTrackRg(tr);
            });
            _trackMenu.Items.Add("Open Containing Folder", null, (s, e) =>
            {
                var tr = _playlistView.SelectedTrack;
                if (tr != null && File.Exists(tr.FilePath))
                {
                    try { Process.Start("explorer.exe", "/select,\"" + tr.FilePath + "\""); } catch { }
                }
            });
            _trackMenu.Items.Add(new ToolStripSeparator());
            _trackMenu.Items.Add("Remove from Playlist", null, (s, e) => RemoveSelectedFromPlaylist());
            _trackMenu.Items.Add("Delete File to Recycle Bin...", null, (s, e) => DeleteSelectedToRecycleBin());
        }

        private void WireEvents()
        {
            _volumeCtrl.VolumeChanged += v =>
            {
                _settings.Volume = v;
                _volTip.SetToolTip(_volumeCtrl, "Volume " + (int)Math.Round(v * 100) + "%");
                UpdateGainAndStatus();
            };

            _seekBar.SeekCommitted += posMs =>
            {
                if (_playingTrack != null)
                {
                    try { _engine.Play(_playingTrack.FilePath, posMs); UpdateTransportUi(); } catch { }
                }
            };

            _playlistView.TrackActivated += idx => PlayVisibleIndex(idx);
            _playlistView.SelectionChanged += idx =>
            {
                _trackInfo.SetTrack(_playlistView.SelectedTrack ?? _playingTrack);
            };
            _playlistView.RemoveRequested += idx => RemoveSelectedFromPlaylist();
            _playlistView.FilesDropped += paths => AddPathsToCurrentPlaylist(paths);
            _playlistView.TrackContextMenuRequested += (idx, pt) => _trackMenu.Show(_playlistView, pt);

            _searchBox.TextChanged += (s, e) =>
            {
                _searchQuery = (_searchBox.Text ?? "").Trim();
                RefreshPlaylistView();
            };
            _searchBox.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape)
                {
                    _searchBox.Text = "";
                    _playlistView.Focus();
                    e.Handled = true;
                }
            };

            _engine.TrackEnded += () =>
            {
                if (IsDisposed || !IsHandleCreated) return;
                try { BeginInvoke(new Action(() => PlayNext(true))); } catch { }
            };

            KeyDown += OnGlobalKeyDown;
            FormClosing += OnFormClosing;

            _tabs.TabSelected += idx =>
            {
                if (idx == _activePlaylistIdx) return;
                _activePlaylistIdx = idx;
                _settings.ActivePlaylistIndex = idx;
                RefreshSidebarPlaylists();
                RefreshPlaylistView();
            };
            _tabs.TabMenuRequested += (idx, pt) => ShowPlaylistMenu(idx, _tabs, pt);
            _tabs.NewRequested += () => CreateNewPlaylist();
        }

        private void OnGlobalKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.F) { FocusSearchBox(); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.O) { PromptAddFiles(); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.D) { PromptAddFolder(); e.Handled = true; }
            else if (e.KeyCode == Keys.Space && !_searchBox.Focused)
            {
                if (_engine.IsActive) TogglePause();
                else PlayOrResume();
                e.Handled = true;
            }
            else if (e.Control && e.KeyCode == Keys.Right) { PlayNext(false); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.Left) { PlayPrevious(); e.Handled = true; }
        }

        private void OnUiTick(object sender, EventArgs e)
        {
            if (!_topSplit.Panel1Collapsed)
                _spectrum.UpdateFromEngine(_engine);

            if (_playingTrack != null && _engine.IsActive)
            {
                long pos = _engine.PositionMs;
                long dur = _playingTrack.DurationMs;
                if (dur > 0 && pos > dur) pos = dur;
                _seekBar.SetProgress(pos, dur);
            }
            UpdateStatusTech();
        }

        private Playlist ActivePlaylist
        {
            get { return _playlists[Math.Max(0, Math.Min(_playlists.Count - 1, _activePlaylistIdx))]; }
        }

        private void RefreshSidebarPlaylists()
        {
            _tabs.SetTabs(_playlists.Select(p => p.Name).ToList(), _activePlaylistIdx);
            UpdateStatusCount();
        }

        private void ShowPlaylistMenu(int playlistIdx, Control anchor, Point pt)
        {
            var menu = new ContextMenuStrip { Renderer = Theme.Current.MenuRenderer() };
            menu.Items.Add("Rename Playlist...", null, (s, e) => RenamePlaylist(playlistIdx));
            if (_playlists.Count > 1)
            {
                menu.Items.Add("Delete Playlist", null, (s, e) =>
                {
                    _playlists.RemoveAt(playlistIdx);
                    if (_activePlaylistIdx >= _playlists.Count) _activePlaylistIdx = _playlists.Count - 1;
                    RefreshSidebarPlaylists();
                    RefreshPlaylistView();
                    AppStore.SavePlaylists(_playlists);
                });
            }
            menu.Show(anchor, pt);
        }

        private void CreateNewPlaylist()
        {
            int n = _playlists.Count + 1;
            _playlists.Add(new Playlist
            {
                Id = Guid.NewGuid().ToString("N").Substring(0, 10),
                Name = "Playlist " + n,
            });
            _activePlaylistIdx = _playlists.Count - 1;
            RefreshSidebarPlaylists();
            RefreshPlaylistView();
            AppStore.SavePlaylists(_playlists);
        }

        private void RenamePlaylist(int idx)
        {
            if (idx < 0 || idx >= _playlists.Count) return;
            using (var dlg = new Form())
            {
                dlg.Text = "Rename Playlist";
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.ClientSize = new Size(320, 108);
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.BackColor = UiPalette.BgSurface;
                dlg.ForeColor = UiPalette.TextPrimary;

                var tb = new TextBox
                {
                    Text = _playlists[idx].Name,
                    Location = new Point(14, 16),
                    Width = 292,
                    BackColor = UiPalette.BgWindow,
                    ForeColor = UiPalette.TextHeading,
                    BorderStyle = BorderStyle.FixedSingle,
                };
                var ok = new Button
                {
                    Text = "Save",
                    DialogResult = DialogResult.OK,
                    Location = new Point(150, 60),
                    Width = 74,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = UiPalette.Accent,
                    ForeColor = Color.White,
                };
                var cancel = new Button
                {
                    Text = "Cancel",
                    DialogResult = DialogResult.Cancel,
                    Location = new Point(232, 60),
                    Width = 74,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = UiPalette.BgSurfaceAlt,
                    ForeColor = UiPalette.TextPrimary,
                };
                dlg.AcceptButton = ok;
                dlg.CancelButton = cancel;
                dlg.Controls.AddRange(new Control[] { tb, ok, cancel });
                if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(tb.Text))
                {
                    _playlists[idx].Name = tb.Text.Trim();
                    RefreshSidebarPlaylists();
                    UpdateStatusCount();
                    AppStore.SavePlaylists(_playlists);
                }
            }
        }

        private void RefreshPlaylistView()
        {
            var src = ActivePlaylist.Tracks;
            if (string.IsNullOrWhiteSpace(_searchQuery))
            {
                _visibleTracks = src;
            }
            else
            {
                string q = _searchQuery;
                _visibleTracks = src.Where(t =>
                    (t.DisplayTitle != null && t.DisplayTitle.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (t.Artist != null && t.Artist.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (t.Album != null && t.Album.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
            }

            _playlistView.SetTracks(_visibleTracks, _playingTrack != null ? _playingTrack.Id : null);
            var sel = _playlistView.SelectedTrack ?? _playingTrack ?? (_visibleTracks.Count > 0 ? _visibleTracks[0] : null);
            _trackInfo.SetTrack(sel);
            UpdateStatusCount();
        }

        private void UpdateOrderButtonText()
        {
            _orderName = OrderLabel(_settings.Order);
            _orderBtn.Text = OrderText(_orderShort);
            _orderBtn.ToolTipText = "Playback order";
            _orderBtn.ForeColor = _settings.Order == PlaybackOrder.Default ? UiPalette.TextPrimary : UiPalette.AccentBright;
        }

        private void PlayVisibleIndex(int visibleIdx)
        {
            if (visibleIdx < 0 || visibleIdx >= _visibleTracks.Count) return;
            var tr = _visibleTracks[visibleIdx];
            var pl = ActivePlaylist;
            int realIdx = pl.Tracks.IndexOf(tr);
            if (realIdx < 0) realIdx = 0;

            PlayFromPlaylist(_activePlaylistIdx, realIdx, visibleIdx);
        }

        private void PlayFromPlaylist(int playlistIdx, int trackIdx, int? knownVisibleIdx = null)
        {
            if (playlistIdx < 0 || playlistIdx >= _playlists.Count) return;
            var pl = _playlists[playlistIdx];
            if (trackIdx < 0 || trackIdx >= pl.Tracks.Count) return;

            _playingPlaylistIdx = playlistIdx;
            _playingTrackIdx = trackIdx;
            _playingTrack = pl.Tracks[trackIdx];

            UpdateGainAndStatus();
            try
            {
                _engine.Play(_playingTrack.FilePath, 0);
                UpdateTransportUi();
                _playlistView.SetPlayingTrack(_playingTrack.Id, false);
                if (playlistIdx == _activePlaylistIdx)
                {
                    int vis = knownVisibleIdx ?? _visibleTracks.IndexOf(_playingTrack);
                    if (vis >= 0) _playlistView.SelectedIndex = vis;
                }
                _trackInfo.SetTrack(_playingTrack);
                UpdateNowPlayingLabels(_playingTrack);
            }
            catch (Exception ex)
            {
                _statusBanner.Text = "Playback error: " + ex.Message;
            }
        }

        private void UpdateNowPlayingLabels(Track tr)
        {
            if (tr == null)
            {
                _headerTitle = "";
                if (_header != null) _header.Invalidate();
                Text = App.Name;
                return;
            }
            string prefix = string.IsNullOrWhiteSpace(tr.Artist) ? tr.DisplayTitle : (tr.Artist + " - " + tr.DisplayTitle);
            _headerTitle = prefix;
            if (_header != null) _header.Invalidate();
            Text = prefix + "  \u2014  " + App.Name;
        }

        private void PlayOrResume()
        {
            if (_engine.IsPaused)
            {
                _engine.Resume();
                UpdateTransportUi();
                if (_playingTrack != null) _playlistView.SetPlayingTrack(_playingTrack.Id, false);
                return;
            }
            if (_playlistView.SelectedIndex >= 0) PlayVisibleIndex(_playlistView.SelectedIndex);
            else if (_visibleTracks.Count > 0) PlayVisibleIndex(0);
        }

        private void TogglePause()
        {
            if (!_engine.IsActive) return;
            if (_engine.IsPaused)
            {
                _engine.Resume();
                UpdateTransportUi();
                if (_playingTrack != null) _playlistView.SetPlayingTrack(_playingTrack.Id, false);
            }
            else
            {
                _engine.Pause();
                UpdateTransportUi();
                if (_playingTrack != null) _playlistView.SetPlayingTrack(_playingTrack.Id, true);
            }
        }

        private void StopPlayback()
        {
            _engine.Stop();
            UpdateTransportUi();
            _seekBar.SetProgress(0, _playingTrack != null ? _playingTrack.DurationMs : 0);
            UpdateStatusTech();
            _playlistView.SetPlayingTrack(null, false);
            UpdateNowPlayingLabels(null);
        }

        private void PlayNext(bool autoAdvance)
        {
            var pl = (_playingPlaylistIdx >= 0 && _playingPlaylistIdx < _playlists.Count)
                ? _playlists[_playingPlaylistIdx]
                : ActivePlaylist;
            if (pl.Tracks.Count == 0) return;

            int nextIdx = _playingTrackIdx;
            switch (_settings.Order)
            {
                case PlaybackOrder.RepeatTrack:
                    if (!autoAdvance) nextIdx = (_playingTrackIdx + 1) % pl.Tracks.Count;
                    break;
                case PlaybackOrder.Random:
                case PlaybackOrder.ShuffleTracks:
                case PlaybackOrder.ShuffleAlbums:
                    nextIdx = pl.Tracks.Count == 1 ? 0 : _rng.Next(pl.Tracks.Count);
                    break;
                case PlaybackOrder.RepeatPlaylist:
                    nextIdx = (_playingTrackIdx + 1) % pl.Tracks.Count;
                    break;
                default:
                    nextIdx = _playingTrackIdx + 1;
                    if (nextIdx >= pl.Tracks.Count)
                    {
                        if (autoAdvance) { StopPlayback(); return; }
                        nextIdx = 0;
                    }
                    break;
            }

            PlayFromPlaylist(_playingPlaylistIdx >= 0 ? _playingPlaylistIdx : _activePlaylistIdx, nextIdx);
        }

        private void PlayPrevious()
        {
            var pl = (_playingPlaylistIdx >= 0 && _playingPlaylistIdx < _playlists.Count)
                ? _playlists[_playingPlaylistIdx]
                : ActivePlaylist;
            if (pl.Tracks.Count == 0) return;

            int prevIdx = _playingTrackIdx <= 0 ? pl.Tracks.Count - 1 : _playingTrackIdx - 1;
            PlayFromPlaylist(_playingPlaylistIdx >= 0 ? _playingPlaylistIdx : _activePlaylistIdx, prevIdx);
        }

        private void UpdateGainAndStatus()
        {
            bool isShuffle = _settings.Order == PlaybackOrder.Random ||
                             _settings.Order == PlaybackOrder.ShuffleTracks ||
                             _settings.Order == PlaybackOrder.ShuffleAlbums;
            _currentAppliedGain = ReplayGainCalculator.Compute(
                _playingTrack != null ? _playingTrack.ReplayGain : null,
                _settings.ReplayGain,
                isShuffle);
            _engine.SetVolumeAndGain(_settings.Volume, _currentAppliedGain.LinearMultiplier);

            if (_settings.ReplayGain.Mode == ReplayGainMode.Off)
            {
                _rgPillBtn.Text = "RG Off";
                _rgPillBtn.ForeColor = UiPalette.TextMuted;
            }
            else
            {
                string clip = _currentAppliedGain.ClippingPrevented ? " !" : "";
                string src = _currentAppliedGain.SourceLabel == "No RG" ? "RG" : ("RG " + _currentAppliedGain.SourceLabel);
                _rgPillBtn.Text = string.Format("{0}: {1:+0.0;-0.0;+0.0} dB{2}",
                    src, _currentAppliedGain.EffectiveGainDb, clip);
                _rgPillBtn.ForeColor = UiPalette.AccentBright;
            }
        }

        private void OpenReplayGainDialog()
        {
            using (var dlg = new ReplayGainSettingsDialog(
                _settings.ReplayGain,
                () => { UpdateGainAndStatus(); AppStore.SaveSettings(_settings); },
                forceRescan => StartReplayGainScan(forceRescan)))
            {
                dlg.ShowDialog(this);
            }
        }

        private void StartReplayGainScan(bool forceRescan)
        {
            if (_scanRunning) return;
            var targets = ActivePlaylist.Tracks
                .Where(t => forceRescan || t.ReplayGain == null || !t.ReplayGain.HasAnyGain)
                .ToList();
            if (targets.Count == 0)
            {
                _statusBanner.Text = "All tracks already have ReplayGain.";
                return;
            }

            _scanRunning = true;
            _scanCancel = false;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                int done = 0;
                foreach (var tr in targets)
                {
                    if (_scanCancel || IsDisposed) break;
                    done++;
                    int snap = done;
                    SafeUi(() => _statusBanner.Text = string.Format("Scanning RG {0}/{1}: {2}", snap, targets.Count, tr.DisplayTitle));
                    var rg = AudioTagReader.ScanTrackReplayGain(tr.FilePath);
                    if (rg != null) tr.ReplayGain = rg;
                }
                _scanRunning = false;
                SafeUi(() =>
                {
                    AppStore.SavePlaylists(_playlists);
                    UpdateGainAndStatus();
                    _playlistView.Invalidate();
                    _trackInfo.SetTrack(_playlistView.SelectedTrack ?? _playingTrack);
                    _statusBanner.Text = string.Format("ReplayGain scan done ({0} tracks).", done);
                });
            });
        }

        private void ScanSingleTrackRg(Track tr)
        {
            if (_scanRunning || tr == null) return;
            _scanRunning = true;
            _statusBanner.Text = "Scanning RG: " + tr.DisplayTitle + "...";
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var rg = AudioTagReader.ScanTrackReplayGain(tr.FilePath);
                if (rg != null) tr.ReplayGain = rg;
                _scanRunning = false;
                SafeUi(() =>
                {
                    AppStore.SavePlaylists(_playlists);
                    UpdateGainAndStatus();
                    _playlistView.Invalidate();
                    _trackInfo.SetTrack(_playlistView.SelectedTrack ?? _playingTrack);
                    _statusBanner.Text = rg != null ? "ReplayGain updated." : "ReplayGain scan failed.";
                });
            });
        }

        private void RefreshTagsForCurrentPlaylist()
        {
            if (_scanRunning) return;
            var targets = ActivePlaylist.Tracks.ToList();
            if (targets.Count == 0) return;

            _scanRunning = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                int count = 0;
                foreach (var tr in targets)
                {
                    if (IsDisposed) break;
                    count++;
                    int snap = count;
                    SafeUi(() => _statusBanner.Text = string.Format("Refreshing tags {0}/{1}...", snap, targets.Count));
                    var fresh = AudioTagReader.ReadTrack(tr.FilePath, true);
                    tr.Title = fresh.Title;
                    tr.Artist = fresh.Artist;
                    tr.Album = fresh.Album;
                    tr.Date = fresh.Date;
                    tr.Genre = fresh.Genre;
                    tr.Codec = fresh.Codec;
                    tr.BitrateKbps = fresh.BitrateKbps;
                    tr.SampleRate = fresh.SampleRate;
                    tr.Channels = fresh.Channels;
                    tr.DurationMs = fresh.DurationMs;
                    if (fresh.ReplayGain != null && fresh.ReplayGain.HasAnyGain)
                        tr.ReplayGain = fresh.ReplayGain;
                }
                _scanRunning = false;
                SafeUi(() =>
                {
                    AppStore.SavePlaylists(_playlists);
                    RefreshPlaylistView();
                    UpdateGainAndStatus();
                    _statusBanner.Text = "Refreshed tags for " + count + " tracks.";
                });
            });
        }

        private void PromptAddFiles()
        {
            using (var ofd = new OpenFileDialog())
            {
                ofd.Multiselect = true;
                ofd.Filter = "Audio Files|*.mp3;*.flac;*.opus;*.ogg;*.m4a;*.aac;*.wav;*.wma;*.webm;*.wv;*.ape|All Files|*.*";
                if (ofd.ShowDialog(this) == DialogResult.OK && ofd.FileNames.Length > 0)
                    AddPathsToCurrentPlaylist(ofd.FileNames);
            }
        }

        private void PromptAddFolder()
        {
            using (var fbd = new FolderBrowserDialog())
            {
                fbd.Description = "Select a music folder to add";
                if (fbd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(fbd.SelectedPath))
                    AddPathsToCurrentPlaylist(new[] { fbd.SelectedPath });
            }
        }

        private void AddPathsToCurrentPlaylist(string[] paths)
        {
            var files = new List<string>();
            foreach (string p in paths)
            {
                if (File.Exists(p) && AudioTagReader.IsAudioFile(p)) files.Add(p);
                else if (Directory.Exists(p)) CollectAudioFilesSafe(p, files);
            }
            if (files.Count == 0) return;

            var targetPlaylist = ActivePlaylist;
            _statusBanner.Text = "Importing " + files.Count + " files...";
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var added = new List<Track>(files.Count);
                foreach (string f in files)
                {
                    if (IsDisposed) break;
                    added.Add(AudioTagReader.ReadTrack(f, true));
                }
                SafeUi(() =>
                {
                    targetPlaylist.Tracks.AddRange(added);
                    AppStore.SavePlaylists(_playlists);
                    RefreshSidebarPlaylists();
                    RefreshPlaylistView();
                    _statusBanner.Text = "Added " + added.Count + " track(s).";
                });
            });
        }

        private static void CollectAudioFilesSafe(string dir, List<string> results)
        {
            try
            {
                var di = new DirectoryInfo(dir);
                if ((di.Attributes & FileAttributes.ReparsePoint) != 0) return;
                foreach (var f in di.EnumerateFiles())
                    if (AudioTagReader.IsAudioFile(f.FullName)) results.Add(f.FullName);
                foreach (var sub in di.EnumerateDirectories())
                    CollectAudioFilesSafe(sub.FullName, results);
            }
            catch { }
        }

        private void ImportM3uPlaylist()
        {
            using (var ofd = new OpenFileDialog { Filter = "Playlists|*.m3u;*.m3u8|All Files|*.*" })
            {
                if (ofd.ShowDialog(this) != DialogResult.OK) return;
                string baseDir = Path.GetDirectoryName(ofd.FileName) ?? "";
                var paths = new List<string>();
                foreach (string raw in File.ReadAllLines(ofd.FileName))
                {
                    string line = (raw ?? "").Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    string full = Path.IsPathRooted(line) ? line : Path.Combine(baseDir, line);
                    if (File.Exists(full)) paths.Add(full);
                }
                if (paths.Count > 0) AddPathsToCurrentPlaylist(paths.ToArray());
            }
        }

        private void ExportM3uPlaylist()
        {
            using (var sfd = new SaveFileDialog { Filter = "M3U8 Playlist|*.m3u8", FileName = ActivePlaylist.Name + ".m3u8" })
            {
                if (sfd.ShowDialog(this) != DialogResult.OK) return;
                var lines = new List<string> { "#EXTM3U" };
                foreach (var tr in ActivePlaylist.Tracks)
                {
                    lines.Add("#EXTINF:" + (tr.DurationMs / 1000) + "," + tr.DisplayTitle);
                    lines.Add(tr.FilePath);
                }
                File.WriteAllLines(sfd.FileName, lines);
                _statusBanner.Text = "Exported " + ActivePlaylist.Tracks.Count + " tracks.";
            }
        }

        private void RemoveSelectedFromPlaylist()
        {
            var tr = _playlistView.SelectedTrack;
            if (tr == null) return;
            ActivePlaylist.Tracks.Remove(tr);
            AppStore.SavePlaylists(_playlists);
            RefreshSidebarPlaylists();
            RefreshPlaylistView();
        }

        private void DeleteSelectedToRecycleBin()
        {
            var tr = _playlistView.SelectedTrack;
            if (tr == null) return;
            using (var dlg = new SafeDeleteConfirmDialog(tr))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
            }
            if (_playingTrack != null && _playingTrack.Id == tr.Id) StopPlayback();
            if (File.Exists(tr.FilePath)) RecycleBinHelper.SendToRecycleBin(tr.FilePath);
            ActivePlaylist.Tracks.Remove(tr);
            AppStore.SavePlaylists(_playlists);
            RefreshSidebarPlaylists();
            RefreshPlaylistView();
            _statusBanner.Text = "Moved to Recycle Bin: " + tr.DisplayTitle;
        }

        private void ClearCurrentPlaylist()
        {
            if (ActivePlaylist.Tracks.Count == 0) return;
            ActivePlaylist.Tracks.Clear();
            AppStore.SavePlaylists(_playlists);
            RefreshSidebarPlaylists();
            RefreshPlaylistView();
        }

        private void FocusSearchBox()
        {
            _searchBox.Focus();
            _searchBox.SelectAll();
        }

        private void CheckForUpdatesManual()
        {
            _statusBanner.Text = "Checking for updates...";
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var latest = Updater.FetchLatest();
                    SafeUi(() =>
                    {
                        _statusBanner.Text = "";
                        if (latest == null)
                        {
                            MessageBox.Show(this, "No release has been published yet.", App.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                            return;
                        }
                        if (Updater.IsNewer(latest.Version, App.Version))
                        {
                            string notes = Updater.UpdateNotes(latest, Updater.FetchReleasesSince(App.Version));
                            using (var dlg = new UpdateDialog(latest, _settings.CheckUpdatesAuto, notes, auto =>
                            {
                                _settings.CheckUpdatesAuto = auto;
                                AppStore.SaveSettings(_settings);
                            }))
                            {
                                dlg.ShowDialog(this);
                                if (dlg.Choice == "skip")
                                {
                                    _settings.SkippedVersion = latest.Version;
                                    AppStore.SaveSettings(_settings);
                                }
                                else if (dlg.Choice == "update")
                                {
                                    RunSelfUpdate(latest);
                                }
                            }
                        }
                        else
                        {
                            UpdateDialog.ShowLatest(this, latest);
                        }
                    });
                }
                catch (Exception ex)
                {
                    SafeUi(() =>
                    {
                        _statusBanner.Text = "Update check failed.";
                        MessageBox.Show(this, "Could not check for updates: " + ex.Message, App.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    });
                }
            });
        }

        private void RunSelfUpdate(Updater.Release release)
        {
            string appDir = Path.GetDirectoryName(Application.ExecutablePath) ?? "";
            bool installed = Updater.Installed(appDir);
            var asset = release.Find(installed ? Updater.SetupAsset : Updater.PortableAsset);
            if (asset == null)
            {
                if (!string.IsNullOrWhiteSpace(release.PageUrl))
                    try { Process.Start(release.PageUrl); } catch { }
                return;
            }
            _statusBanner.Text = "Downloading update v" + release.Version + "...";
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    string folder = Updater.UpdateFolder;
                    string path = Updater.Download(asset, folder, pct =>
                        SafeUi(() => _statusBanner.Text = string.Format("Downloading update: {0:0}%", pct * 100.0)));
                    string setup = installed ? path : null;
                    string newExe = installed ? null : Updater.UnpackPortable(path, folder);
                    SafeUi(() =>
                    {
                        var r = MessageBox.Show(
                            this,
                            App.Name + " will close, update itself to v" + release.Version + " and start again.",
                            "Ready to update",
                            MessageBoxButtons.OKCancel,
                            MessageBoxIcon.Information);
                        if (r == DialogResult.OK)
                        {
                            string script = Updater.HelperScript(Process.GetCurrentProcess().Id, appDir, setup, newExe, release.Version, true, true);
                            Updater.LaunchHelper(script);
                            Close();
                        }
                    });
                }
                catch (Exception ex)
                {
                    SafeUi(() => MessageBox.Show(this, "Update download failed: " + ex.Message, App.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning));
                }
            });
        }

        private void SafeUi(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(action); } catch { }
        }

        private static IconButton MakeIconBtn(Glyph glyph, string tooltip, Action onClick)
        {
            var b = new IconButton { Glyph = glyph, ToolTipText = tooltip };
            b.Click += (s, e) => onClick();
            return b;
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            _scanCancel = true;
            _uiTimer.Stop();
            _engine.Stop();

            if (WindowState == FormWindowState.Normal)
            {
                _settings.WindowWidth = Width;
                _settings.WindowHeight = Height;
            }
            _settings.SplitterTopDistance = _mainSplit.SplitterDistance;
            _settings.SplitterMidDistance = _topSplit.SplitterDistance;
            AppStore.SaveSettings(_settings);
            AppStore.SavePlaylists(_playlists);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _uiTimer.Dispose();
                _engine.Dispose();
                _trackMenu.Dispose();
                _orderMenu.Dispose();
                _volTip.Dispose();
                _headerTitleFont.Dispose();
                if (_brandBmp != null) _brandBmp.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
