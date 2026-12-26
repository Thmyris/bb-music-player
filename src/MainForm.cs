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
        private readonly CirclePlayButton _playBtn = new CirclePlayButton();
        private readonly TrackInfoCard _trackInfo = new TrackInfoCard();
        private readonly VirtualPlaylistView _playlistView = new VirtualPlaylistView();
        private readonly FlowLayoutPanel _playlistListPanel = new FlowLayoutPanel();
        private readonly SearchField _searchField = new SearchField();
        private readonly TextBox _searchBox;
        private readonly HeroPanel _hero = new HeroPanel();
        private readonly ArtTile _nowArt = new ArtTile();
        private readonly Panel _bottomDock = new Panel();

        private readonly Label _nowTitle = new Label();
        private readonly Label _nowSub = new Label();
        private readonly Label _timeLeft = new Label();
        private readonly Label _timeRight = new Label();
        private readonly Label _volPct = new Label();
        private readonly IconButton _orderBtn = new IconButton();
        private readonly IconButton _volIcon = new IconButton();
        private readonly PillButton _rgPillBtn = new PillButton();
        private readonly Label _statusBanner = new Label();
        private IconButton _prevBtn;
        private IconButton _nextBtn;
        private IconButton _stopBtn;
        private Panel _header;
        private CaptionButton _capMin, _capMax, _capClose;

        private readonly Font _brandFont = new Font("Segoe UI Semibold", 11f);
        private Bitmap _brandBmp;

        private readonly System.Windows.Forms.Timer _uiTimer = new System.Windows.Forms.Timer();
        private readonly ContextMenuStrip _trackMenu = new ContextMenuStrip();

        private int _activePlaylistIdx;
        private int _playingPlaylistIdx = -1;
        private int _playingTrackIdx = -1;
        private Track _playingTrack;
        private AppliedGain _currentAppliedGain;
        private List<Track> _visibleTracks = new List<Track>();
        private string _searchQuery = "";
        private string _orderName = "In order";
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
            WireEvents();

            _volumeCtrl.Value = _settings.Volume;
            _volPct.Text = ((int)Math.Round(_settings.Volume * 100)) + "%";
            UpdateVolumeIcon();
            UpdateOrderButtonText();
            RefreshSidebarPlaylists();
            RefreshPlaylistView();
            UpdateGainAndStatus();

            HandleCreated += (s, e) => Theme.Current.ApplyTitleBar(Handle);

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
            // --- 1. Header: brand, menus, search ---
            var header = new DragPanel { Dock = DockStyle.Top, Height = S(54), BackColor = UiPalette.BgHeader, Padding = new Padding(0, 0, 0, 1) };
            _header = header;
            BorderLine(header, false, true, false);

            var brand = new DragPanel { Dock = DockStyle.Left, Width = S(200), BackColor = UiPalette.BgHeader };
            brand.Paint += (s, e) =>
            {
                var g = e.Graphics;
                int icon = S(26);
                int x = S(18);
                if (_brandBmp != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(_brandBmp, new Rectangle(x, (brand.Height - icon) / 2, icon, icon));
                    x += icon + S(10);
                }
                if (brand.Width < S(120)) return; // compact header: icon only
                const string a = "BarkBark";
                const string b = "Music";
                var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
                int aw = TextRenderer.MeasureText(g, a, _brandFont, Size.Empty, flags).Width;
                TextRenderer.DrawText(g, a, _brandFont, new Rectangle(x, 0, aw + S(2), brand.Height), UiPalette.TextHeading, flags);
                TextRenderer.DrawText(g, b, _brandFont, new Rectangle(x + aw + S(5), 0, S(80), brand.Height), UiPalette.AccentBright, flags);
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
                Font = new Font("Segoe UI", 9.25f),
            };
            foreach (var item in BuildMenuItems())
            {
                item.ForeColor = UiPalette.TextSecondary;
                item.Padding = new Padding(S(7), S(3), S(7), S(3));
                menu.Items.Add(item);
            }
            int menuW = menu.Padding.Horizontal + S(16);
            foreach (ToolStripItem item in menu.Items)
                menuW += item.GetPreferredSize(Size.Empty).Width + item.Margin.Horizontal;
            menu.Width = menuW;

            var searchWrap = new DragPanel
            {
                Dock = DockStyle.Right,
                Width = S(320),
                BackColor = UiPalette.BgHeader,
                Padding = new Padding(S(8), S(10), S(14), S(10)),
            };
            _searchField.Dock = DockStyle.Fill;
            _searchField.Placeholder = "Search title, artist, album   Ctrl+F";
            searchWrap.Controls.Add(_searchField);

            // Window caption buttons (the OS title bar is removed; this header is the title bar)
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
            header.Controls.Add(searchWrap);
            header.Controls.Add(captionPanel);
            header.Controls.Add(menu);
            header.Controls.Add(brand);
            header.Resize += (s, e) =>
            {
                int fixedW = menu.Width + captionPanel.Width + S(8);
                bool compact = header.ClientSize.Width - fixedW - S(200) < S(220);
                int brandW = compact ? S(62) : S(200);
                if (brand.Width != brandW) { brand.Width = brandW; brand.Invalidate(); }
                int free = header.ClientSize.Width - brandW - fixedW;
                searchWrap.Width = Math.Max(S(150), Math.Min(S(320), free));
            };

            // --- 2. Bottom player dock ---
            _bottomDock.Dock = DockStyle.Bottom;
            _bottomDock.Height = S(100);
            _bottomDock.BackColor = UiPalette.BgDock;
            BorderLine(_bottomDock, true, false, false);

            _nowTitle.Text = "Ready to play";
            _nowTitle.Font = new Font("Segoe UI Semibold", 10.5f);
            _nowTitle.ForeColor = UiPalette.TextHeading;
            _nowTitle.BackColor = UiPalette.BgDock;
            _nowTitle.AutoEllipsis = true;
            _nowTitle.UseMnemonic = false;
            _nowTitle.TextAlign = ContentAlignment.BottomLeft;

            _nowSub.Text = "Add music or drop files anywhere";
            _nowSub.Font = new Font("Segoe UI", 8.75f);
            _nowSub.ForeColor = UiPalette.TextMuted;
            _nowSub.BackColor = UiPalette.BgDock;
            _nowSub.AutoEllipsis = true;
            _nowSub.UseMnemonic = false;
            _nowSub.TextAlign = ContentAlignment.TopLeft;

            foreach (var t in new[] { _timeLeft, _timeRight })
            {
                t.Text = "0:00";
                t.ForeColor = UiPalette.TextMuted;
                t.BackColor = UiPalette.BgDock;
                t.Font = new Font("Segoe UI", 8f);
            }
            _timeLeft.TextAlign = ContentAlignment.MiddleRight;
            _timeRight.TextAlign = ContentAlignment.MiddleLeft;

            _stopBtn = MakeIconBtn(Glyph.Stop, "Stop", () => StopPlayback());
            _prevBtn = MakeIconBtn(Glyph.Prev, "Previous (Ctrl+Left)", () => PlayPrevious());
            _nextBtn = MakeIconBtn(Glyph.Next, "Next (Ctrl+Right)", () => PlayNext(false));
            _stopBtn.GlyphScale = 0.42f;
            _playBtn.Click += (s, e) => { if (_engine.IsActive) TogglePause(); else PlayOrResume(); };

            _orderBtn.Size = new Size(S(36), S(36));
            _orderBtn.GlyphScale = 0.48f;
            _orderBtn.Click += (s, e) => CyclePlaybackOrder();

            _rgPillBtn.Glyph = Glyph.None;
            _rgPillBtn.ToolTipText = "ReplayGain settings & scanner";
            _rgPillBtn.Click += (s, e) => OpenReplayGainDialog();
            _rgPillBtn.SizeChanged += (s, e) => LayoutDock();

            _volIcon.Size = new Size(S(30), S(30));
            _volIcon.Interactive = false;
            _volIcon.Cursor = Cursors.Default;
            _volIcon.GlyphScale = 0.56f;

            _volPct.ForeColor = UiPalette.TextMuted;
            _volPct.BackColor = UiPalette.BgDock;
            _volPct.Font = new Font("Segoe UI", 8f);
            _volPct.TextAlign = ContentAlignment.MiddleLeft;

            _bottomDock.Controls.AddRange(new Control[]
            {
                _nowArt, _nowTitle, _nowSub,
                _stopBtn, _prevBtn, _playBtn, _nextBtn, _orderBtn,
                _timeLeft, _seekBar, _timeRight,
                _rgPillBtn, _volIcon, _volumeCtrl, _volPct,
            });
            _bottomDock.Resize += (s, e) => LayoutDock();

            // --- 3. Left sidebar: playlists + track card ---
            var sidebar = new Panel { Dock = DockStyle.Left, Width = S(244), BackColor = UiPalette.BgSidebar };
            BorderLine(sidebar, false, false, true);

            var sideHeader = new Panel { Dock = DockStyle.Top, Height = S(48), BackColor = UiPalette.BgSidebar };
            var plTitle = new Label
            {
                Text = "PLAYLISTS",
                AutoSize = false,
                ForeColor = UiPalette.TextMuted,
                BackColor = UiPalette.BgSidebar,
                Font = new Font("Segoe UI Semibold", 7.75f),
                TextAlign = ContentAlignment.MiddleLeft,
            };
            var newPlBtn = MakeIconBtn(Glyph.Plus, "New playlist", () => CreateNewPlaylist());
            newPlBtn.Size = new Size(S(30), S(30));
            newPlBtn.GlyphScale = 0.46f;
            sideHeader.Controls.Add(plTitle);
            sideHeader.Controls.Add(newPlBtn);
            sideHeader.Resize += (s, e) =>
            {
                plTitle.SetBounds(S(22), S(14), S(120), S(24));
                newPlBtn.Location = new Point(sideHeader.Width - newPlBtn.Width - S(14), S(11));
            };

            _trackInfo.Dock = DockStyle.Bottom;
            _trackInfo.Height = S(240);

            _playlistListPanel.Dock = DockStyle.Fill;
            _playlistListPanel.FlowDirection = FlowDirection.TopDown;
            _playlistListPanel.WrapContents = false;
            _playlistListPanel.AutoScroll = true;
            _playlistListPanel.BackColor = UiPalette.BgSidebar;
            _playlistListPanel.Padding = new Padding(S(10), 0, S(10), S(6));
            _playlistListPanel.Resize += (s, e) => FitSidebarRows();

            sidebar.Controls.Add(_playlistListPanel);
            sidebar.Controls.Add(sideHeader);
            sidebar.Controls.Add(_trackInfo);

            // --- 4. Main area: playlist hero (with spectrum) + track table ---
            var mainArea = new Panel { Dock = DockStyle.Fill, BackColor = UiPalette.BgWindow };

            _hero.Dock = DockStyle.Top;
            _hero.Height = S(122);
            _spectrum.Dock = DockStyle.Right;
            _statusBanner.AutoSize = false;
            _statusBanner.BackColor = Color.Transparent;
            _statusBanner.ForeColor = UiPalette.AccentBright;
            _statusBanner.Font = new Font("Segoe UI", 8.5f);
            _statusBanner.AutoEllipsis = true;
            _statusBanner.UseMnemonic = false;
            _statusBanner.TextAlign = ContentAlignment.MiddleLeft;
            _statusBanner.Text = "";
            _hero.Controls.Add(_spectrum);
            _hero.Controls.Add(_statusBanner);
            _hero.Resize += (s, e) => LayoutHero();

            _playlistView.Dock = DockStyle.Fill;
            mainArea.Controls.Add(_playlistView);
            mainArea.Controls.Add(_hero);

            // Dock order: Fill first, then Left, Bottom, Top
            Controls.Add(mainArea);
            Controls.Add(sidebar);
            Controls.Add(_bottomDock);
            Controls.Add(header);
        }

        private void LayoutHero()
        {
            int w = _hero.ClientSize.Width;
            _spectrum.Width = Math.Max(S(220), (int)(w * 0.46));
            int textRight = _spectrum.Visible ? w - _spectrum.Width - S(8) : w - S(16);
            _hero.TextRight = textRight;
            _statusBanner.SetBounds(S(24), S(96), Math.Max(S(40), textRight - S(24)), S(20));
            _hero.Invalidate();
        }

        private void LayoutDock()
        {
            int w = _bottomDock.ClientSize.Width;
            int h = _bottomDock.ClientSize.Height;
            if (w <= 0 || h <= 0) return;
            bool narrow = w < S(1000);

            // Right column (volume + ReplayGain), laid out right-to-left
            int rx = w - S(18);
            _volPct.Visible = !narrow;
            if (!narrow)
            {
                _volPct.SetBounds(rx - S(36), (h - S(20)) / 2, S(36), S(20));
                rx -= S(36) + S(2);
            }
            _volumeCtrl.Size = new Size(narrow ? S(86) : S(112), S(24));
            _volumeCtrl.Location = new Point(rx - _volumeCtrl.Width, (h - _volumeCtrl.Height) / 2);
            rx = _volumeCtrl.Left;
            _volIcon.Location = new Point(rx - _volIcon.Width, (h - _volIcon.Height) / 2);
            rx = _volIcon.Left - S(12);
            _rgPillBtn.Location = new Point(rx - _rgPillBtn.Width, (h - _rgPillBtn.Height) / 2);
            int rightW = w - _rgPillBtn.Left;

            // Center column (transport + seek), centered in the dock
            int centerW = Math.Max(S(250), Math.Min(S(640), w - 2 * (rightW + S(20))));
            int centerX = (w - centerW) / 2;
            int rowY = S(8);
            int play = _playBtn.Height;
            int btn = _prevBtn.Height;
            int gap = S(10);
            int midX = w / 2;
            int by = rowY + (play - btn) / 2;
            _playBtn.Location = new Point(midX - _playBtn.Width / 2, rowY);
            _prevBtn.Location = new Point(_playBtn.Left - gap - btn, by);
            _nextBtn.Location = new Point(_playBtn.Right + gap, by);
            _stopBtn.Location = new Point(_prevBtn.Left - gap - btn, by);
            _orderBtn.Location = new Point(_nextBtn.Right + gap, by);

            int seekY = rowY + play + S(6);
            int timeW = S(44);
            int seekH = S(20);
            _timeLeft.SetBounds(centerX, seekY, timeW, seekH);
            _timeRight.SetBounds(centerX + centerW - timeW, seekY, timeW, seekH);
            _seekBar.SetBounds(centerX + timeW, seekY + (seekH - _seekBar.Height) / 2, Math.Max(S(40), centerW - timeW * 2), _seekBar.Height);

            // Left column (art + now playing)
            int art = S(58);
            _nowArt.SetBounds(S(18), (h - art) / 2, art, art);
            int textX = _nowArt.Right + S(12);
            int textW = Math.Max(S(40), Math.Min(centerX, _stopBtn.Left) - S(16) - textX);
            _nowTitle.SetBounds(textX, h / 2 - S(23), textW, S(23));
            _nowSub.SetBounds(textX, h / 2 + S(1), textW, S(20));
        }

        private void FitSidebarRows()
        {
            int w = Math.Max(S(60), _playlistListPanel.ClientSize.Width - _playlistListPanel.Padding.Horizontal);
            foreach (Control c in _playlistListPanel.Controls) c.Width = w;
        }

        private void UpdateVolumeIcon()
        {
            float v = _settings.Volume;
            _volIcon.Glyph = v <= 0.001f ? Glyph.VolumeOff : (v < 0.5f ? Glyph.VolumeLow : Glyph.VolumeHigh);
        }

        private void UpdateHero()
        {
            var pl = ActivePlaylist;
            _hero.Title = pl.Name;
            long totalMs = 0;
            foreach (var t in pl.Tracks) totalMs += Math.Max(0L, t.DurationMs);
            string stats = pl.Tracks.Count == 1 ? "1 track" : pl.Tracks.Count + " tracks";
            if (totalMs > 0) stats += "  \u00B7  " + FormatLongDuration(totalMs);
            if (!string.IsNullOrWhiteSpace(_searchQuery))
                stats += "  \u00B7  " + _visibleTracks.Count + (_visibleTracks.Count == 1 ? " match" : " matches") + " for \u201C" + _searchQuery + "\u201D";
            _hero.Subtitle = stats;
        }

        private static string FormatLongDuration(long ms)
        {
            long totalSec = ms / 1000;
            long hours = totalSec / 3600;
            long mins = (totalSec % 3600) / 60;
            if (hours > 0) return hours + " hr " + mins + " min";
            if (mins > 0) return mins + " min";
            return totalSec + " sec";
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
            toggleSpec.CheckedChanged += (s, e) => { _spectrum.Visible = toggleSpec.Checked; LayoutHero(); };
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
                _volPct.Text = ((int)Math.Round(v * 100)) + "%";
                UpdateVolumeIcon();
                UpdateGainAndStatus();
            };

            _seekBar.SeekCommitted += posMs =>
            {
                if (_playingTrack != null)
                {
                    try { _engine.Play(_playingTrack.FilePath, posMs); _playBtn.IsPlaying = true; } catch { }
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
            if (_spectrum.Visible)
                _spectrum.UpdateFromEngine(_engine);

            if (_playingTrack != null && _engine.IsActive)
            {
                long pos = _engine.PositionMs;
                long dur = _playingTrack.DurationMs;
                if (dur > 0 && pos > dur) pos = dur;
                _seekBar.SetProgress(pos, dur);
                _timeLeft.Text = AppStore.FormatDuration(pos);
                _timeRight.Text = AppStore.FormatDuration(dur);
            }
        }

        private Playlist ActivePlaylist
        {
            get { return _playlists[Math.Max(0, Math.Min(_playlists.Count - 1, _activePlaylistIdx))]; }
        }

        private void RefreshSidebarPlaylists()
        {
            _playlistListPanel.SuspendLayout();
            _playlistListPanel.Controls.Clear();

            for (int i = 0; i < _playlists.Count; i++)
            {
                int idx = i;
                var pl = _playlists[i];
                bool active = (i == _activePlaylistIdx);

                var row = new SidebarItem
                {
                    Text = pl.Name,
                    Count = pl.Tracks.Count,
                    Selected = active,
                    Margin = new Padding(0, 0, 0, S(1)),
                };
                row.Click += (s, e) =>
                {
                    _activePlaylistIdx = idx;
                    _settings.ActivePlaylistIndex = idx;
                    RefreshSidebarPlaylists();
                    RefreshPlaylistView();
                };
                row.MouseUp += (s, e) =>
                {
                    if (e.Button == MouseButtons.Right) ShowPlaylistMenu(idx, row, e.Location);
                };
                _playlistListPanel.Controls.Add(row);
            }

            _playlistListPanel.ResumeLayout();
            FitSidebarRows();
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
                    UpdateHero();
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
            UpdateHero();
        }

        private void CyclePlaybackOrder()
        {
            int next = ((int)_settings.Order + 1) % Enum.GetValues(typeof(PlaybackOrder)).Length;
            _settings.Order = (PlaybackOrder)next;
            UpdateOrderButtonText();
            UpdateGainAndStatus();
            AppStore.SaveSettings(_settings);
        }

        private void UpdateOrderButtonText()
        {
            switch (_settings.Order)
            {
                case PlaybackOrder.RepeatPlaylist: _orderName = "Repeat all"; _orderBtn.Glyph = Glyph.Repeat; break;
                case PlaybackOrder.RepeatTrack: _orderName = "Repeat one"; _orderBtn.Glyph = Glyph.RepeatOne; break;
                case PlaybackOrder.Random: _orderName = "Random"; _orderBtn.Glyph = Glyph.Random; break;
                case PlaybackOrder.ShuffleTracks: _orderName = "Shuffle tracks"; _orderBtn.Glyph = Glyph.Shuffle; break;
                case PlaybackOrder.ShuffleAlbums: _orderName = "Shuffle albums"; _orderBtn.Glyph = Glyph.ShuffleAlbums; break;
                default: _orderName = "In order"; _orderBtn.Glyph = Glyph.InOrder; break;
            }
            _orderBtn.Active = _settings.Order != PlaybackOrder.Default;
            _orderBtn.ToolTipText = "Order: " + _orderName + " (click to change)";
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
                _playBtn.IsPlaying = true;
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
                _nowArt.SetTrack(null);
                _nowTitle.Text = "Ready to play";
                _nowSub.Text = "Add music or drop files anywhere";
                Text = App.Name;
                return;
            }
            _nowArt.SetTrack(tr);
            _nowTitle.Text = tr.DisplayTitle;
            var subParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(tr.Artist)) subParts.Add(tr.Artist);
            if (!string.IsNullOrWhiteSpace(tr.Codec)) subParts.Add(tr.Codec);
            if (tr.BitrateKbps > 0) subParts.Add(tr.BitrateKbps + " kbps");
            if (tr.SampleRate > 0) subParts.Add((tr.SampleRate / 1000.0).ToString("0.#") + " kHz");
            _nowSub.Text = subParts.Count > 0 ? string.Join(" \u2022 ", subParts) : tr.FilePath;

            string prefix = string.IsNullOrWhiteSpace(tr.Artist) ? tr.DisplayTitle : (tr.Artist + " - " + tr.DisplayTitle);
            Text = prefix + "  \u2014  " + App.Name;
        }

        private void PlayOrResume()
        {
            if (_engine.IsPaused)
            {
                _engine.Resume();
                _playBtn.IsPlaying = true;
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
                _playBtn.IsPlaying = true;
                if (_playingTrack != null) _playlistView.SetPlayingTrack(_playingTrack.Id, false);
            }
            else
            {
                _engine.Pause();
                _playBtn.IsPlaying = false;
                if (_playingTrack != null) _playlistView.SetPlayingTrack(_playingTrack.Id, true);
            }
        }

        private void StopPlayback()
        {
            _engine.Stop();
            _playBtn.IsPlaying = false;
            _seekBar.SetProgress(0, _playingTrack != null ? _playingTrack.DurationMs : 0);
            _timeLeft.Text = "0:00";
            _playlistView.SetPlayingTrack(null, false);
            Text = App.Name;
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
                _brandFont.Dispose();
                if (_brandBmp != null) _brandBmp.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
