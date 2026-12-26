using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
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
        private readonly TextBox _searchBox = new TextBox();

        private readonly Label _nowTitle = new Label();
        private readonly Label _nowSub = new Label();
        private readonly Label _timeLeft = new Label();
        private readonly Label _timeRight = new Label();
        private readonly Label _volPct = new Label();
        private readonly Button _orderBtn = new Button();
        private readonly Button _rgPillBtn = new Button();
        private readonly Label _statusBanner = new Label();
        private readonly Panel _spectrumHost = new Panel();

        private readonly System.Windows.Forms.Timer _uiTimer = new System.Windows.Forms.Timer();
        private readonly ContextMenuStrip _trackMenu = new ContextMenuStrip();

        private int _activePlaylistIdx;
        private int _playingPlaylistIdx = -1;
        private int _playingTrackIdx = -1;
        private Track _playingTrack;
        private AppliedGain _currentAppliedGain;
        private List<Track> _visibleTracks = new List<Track>();
        private string _searchQuery = "";
        private volatile bool _scanCancel;
        private volatile bool _scanRunning;

        public MainForm()
        {
            Theme.Current = Theme.DarkOnly(UiPalette.Accent);
            _settings = AppStore.LoadSettings();
            _playlists = AppStore.LoadPlaylists();
            _activePlaylistIdx = Math.Max(0, Math.Min(_playlists.Count - 1, _settings.ActivePlaylistIndex));

            Text = App.Name;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(Math.Max(880, _settings.WindowWidth), Math.Max(580, _settings.WindowHeight));
            MinimumSize = new Size(820, 520);
            BackColor = UiPalette.BgWindow;
            ForeColor = UiPalette.TextPrimary;
            Font = new Font("Segoe UI", 9f);
            KeyPreview = true;

            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            BuildLayout();
            BuildTrackContextMenu();
            WireEvents();

            _volumeCtrl.Value = _settings.Volume;
            _volPct.Text = ((int)Math.Round(_settings.Volume * 100)) + "%";
            UpdateOrderButtonText();
            RefreshSidebarPlaylists();
            RefreshPlaylistView();
            UpdateGainAndStatus();

            HandleCreated += (s, e) => Theme.Current.ApplyTitleBar(Handle);

            _uiTimer.Interval = 33;
            _uiTimer.Tick += OnUiTick;
            _uiTimer.Start();
        }

        private void BuildLayout()
        {
            // --- 1. Top Header Bar (dark MenuStrip + Search box) ---
            var headerBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 40,
                BackColor = UiPalette.BgSurface,
                Padding = new Padding(8, 6, 12, 6),
            };
            headerBar.Paint += (s, e) =>
            {
                using (var p = new Pen(UiPalette.Border))
                    e.Graphics.DrawLine(p, 0, headerBar.Height - 1, headerBar.Width, headerBar.Height - 1);
            };

            var menu = new MenuStrip
            {
                Dock = DockStyle.Left,
                LayoutStyle = ToolStripLayoutStyle.HorizontalStackWithOverflow,
                AutoSize = false,
                Width = 420,
                CanOverflow = false,
                BackColor = UiPalette.BgSurface,
                ForeColor = UiPalette.TextPrimary,
                Renderer = Theme.Current.MenuRenderer(),
                Padding = new Padding(0, 2, 0, 0),
            };
            foreach (var item in BuildMenuItems())
            {
                item.ForeColor = UiPalette.TextPrimary;
                item.Padding = new Padding(6, 2, 6, 2);
                menu.Items.Add(item);
            }

            var searchWrap = new Panel
            {
                Dock = DockStyle.Right,
                Width = 240,
                BackColor = UiPalette.BgWindow,
                Padding = new Padding(8, 4, 8, 4),
            };
            searchWrap.Paint += (s, e) =>
            {
                using (var p = new Pen(UiPalette.Border))
                    e.Graphics.DrawRectangle(p, 0, 0, searchWrap.Width - 1, searchWrap.Height - 1);
            };
            _searchBox.Dock = DockStyle.Fill;
            _searchBox.BorderStyle = BorderStyle.None;
            _searchBox.BackColor = UiPalette.BgWindow;
            _searchBox.ForeColor = UiPalette.TextHeading;
            _searchBox.Font = new Font("Segoe UI", 9f);
            var searchHint = new Label
            {
                Text = "Search library (Ctrl+F)",
                Dock = DockStyle.Fill,
                ForeColor = UiPalette.TextMuted,
                BackColor = UiPalette.BgWindow,
                TextAlign = ContentAlignment.MiddleLeft,
                Cursor = Cursors.IBeam,
            };
            searchHint.Click += (s, e) => { searchHint.Visible = false; _searchBox.Focus(); };
            _searchBox.GotFocus += (s, e) => { searchHint.Visible = false; };
            _searchBox.LostFocus += (s, e) => { searchHint.Visible = string.IsNullOrEmpty(_searchBox.Text); };
            _searchBox.TextChanged += (s, e) => { searchHint.Visible = string.IsNullOrEmpty(_searchBox.Text) && !_searchBox.Focused; };
            searchWrap.Controls.Add(_searchBox);
            searchWrap.Controls.Add(searchHint);
            searchHint.BringToFront();

            _statusBanner.Dock = DockStyle.Fill;
            _statusBanner.ForeColor = UiPalette.TextMuted;
            _statusBanner.TextAlign = ContentAlignment.MiddleCenter;
            _statusBanner.AutoEllipsis = true;
            _statusBanner.Text = "";

            headerBar.Controls.Add(_statusBanner);
            headerBar.Controls.Add(searchWrap);
            headerBar.Controls.Add(menu);

            // --- 2. Bottom Pinned Player Dock (88px) ---
            var bottomDock = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 88,
                BackColor = UiPalette.BgSurface,
            };
            bottomDock.Paint += (s, e) =>
            {
                using (var p = new Pen(UiPalette.Border))
                    e.Graphics.DrawLine(p, 0, 0, bottomDock.Width, 0);
            };

            // Seek bar row at top of dock
            var seekRow = new Panel
            {
                Dock = DockStyle.Top,
                Height = 22,
                BackColor = UiPalette.BgSurface,
                Padding = new Padding(10, 4, 10, 0),
            };
            _timeLeft.Dock = DockStyle.Left;
            _timeLeft.Width = 48;
            _timeLeft.Text = "0:00";
            _timeLeft.ForeColor = UiPalette.TextMuted;
            _timeLeft.Font = new Font("Segoe UI", 8f);
            _timeLeft.TextAlign = ContentAlignment.MiddleRight;

            _timeRight.Dock = DockStyle.Right;
            _timeRight.Width = 48;
            _timeRight.Text = "0:00";
            _timeRight.ForeColor = UiPalette.TextMuted;
            _timeRight.Font = new Font("Segoe UI", 8f);
            _timeRight.TextAlign = ContentAlignment.MiddleLeft;

            _seekBar.Dock = DockStyle.Fill;
            seekRow.Controls.Add(_seekBar);
            seekRow.Controls.Add(_timeLeft);
            seekRow.Controls.Add(_timeRight);

            // 3-column controls row below seek bar
            var controlsGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 1,
                BackColor = UiPalette.BgSurface,
                Padding = new Padding(14, 4, 14, 8),
            };
            controlsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28f));
            controlsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32f));
            controlsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40f));
            controlsGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            // Left: Now Playing info
            var nowBox = new Panel { Dock = DockStyle.Fill, BackColor = UiPalette.BgSurface };
            _nowTitle.Dock = DockStyle.Top;
            _nowTitle.Height = 24;
            _nowTitle.Text = "Ready to play";
            _nowTitle.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            _nowTitle.ForeColor = UiPalette.TextHeading;
            _nowTitle.AutoEllipsis = true;
            _nowTitle.TextAlign = ContentAlignment.BottomLeft;

            _nowSub.Dock = DockStyle.Top;
            _nowSub.Height = 20;
            _nowSub.Text = "Add music or drop files anywhere";
            _nowSub.Font = new Font("Segoe UI", 8.5f);
            _nowSub.ForeColor = UiPalette.TextMuted;
            _nowSub.AutoEllipsis = true;
            _nowSub.TextAlign = ContentAlignment.TopLeft;

            nowBox.Controls.Add(_nowSub);
            nowBox.Controls.Add(_nowTitle);

            // Center: Pinned Transport buttons
            var centerWrap = new Panel { Dock = DockStyle.Fill, BackColor = UiPalette.BgSurface };
            var transportFlow = new FlowLayoutPanel
            {
                AutoSize = true,
                WrapContents = false,
                BackColor = UiPalette.BgSurface,
            };
            _orderBtn.AutoSize = true;
            _orderBtn.MinimumSize = new Size(64, 28);
            _orderBtn.FlatStyle = FlatStyle.Flat;
            _orderBtn.BackColor = UiPalette.BgSurfaceAlt;
            _orderBtn.ForeColor = UiPalette.TextMuted;
            _orderBtn.Font = new Font("Segoe UI", 8f);
            _orderBtn.FlatAppearance.BorderColor = UiPalette.Border;
            _orderBtn.Margin = new Padding(0, 8, 8, 0);
            _orderBtn.Cursor = Cursors.Hand;
            _orderBtn.Click += (s, e) => CyclePlaybackOrder();

            var prevBtn = MakeIconBtn("\u23EE", "Previous (Ctrl+Left)", () => PlayPrevious());
            var stopBtn = MakeIconBtn("\u25A0", "Stop", () => StopPlayback());
            var nextBtn = MakeIconBtn("\u23ED", "Next (Ctrl+Right)", () => PlayNext(false));
            _playBtn.Margin = new Padding(6, 2, 6, 0);
            _playBtn.Click += (s, e) => { if (_engine.IsActive) TogglePause(); else PlayOrResume(); };

            transportFlow.Controls.Add(_orderBtn);
            transportFlow.Controls.Add(prevBtn);
            transportFlow.Controls.Add(_playBtn);
            transportFlow.Controls.Add(nextBtn);
            transportFlow.Controls.Add(stopBtn);
            centerWrap.Controls.Add(transportFlow);
            centerWrap.Resize += (s, e) =>
            {
                transportFlow.Location = new Point(
                    Math.Max(0, (centerWrap.Width - transportFlow.Width) / 2),
                    Math.Max(0, (centerWrap.Height - transportFlow.Height) / 2));
            };

            // Right: ReplayGain pill + Volume slider
            var rightWrap = new Panel { Dock = DockStyle.Fill, BackColor = UiPalette.BgSurface };
            var rightFlow = new FlowLayoutPanel
            {
                AutoSize = true,
                WrapContents = false,
                BackColor = UiPalette.BgSurface,
            };
            _rgPillBtn.AutoSize = true;
            _rgPillBtn.Height = 26;
            _rgPillBtn.FlatStyle = FlatStyle.Flat;
            _rgPillBtn.BackColor = UiPalette.BgSurfaceAlt;
            _rgPillBtn.ForeColor = UiPalette.AccentBright;
            _rgPillBtn.Font = new Font("Segoe UI", 8f, FontStyle.Bold);
            _rgPillBtn.FlatAppearance.BorderColor = UiPalette.Border;
            _rgPillBtn.Margin = new Padding(0, 10, 10, 0);
            _rgPillBtn.Cursor = Cursors.Hand;
            _rgPillBtn.Click += (s, e) => OpenReplayGainDialog();

            _volumeCtrl.Margin = new Padding(0, 11, 4, 0);
            _volPct.AutoSize = true;
            _volPct.ForeColor = UiPalette.TextMuted;
            _volPct.Font = new Font("Segoe UI", 8f);
            _volPct.Margin = new Padding(0, 15, 0, 0);

            rightFlow.Controls.Add(_rgPillBtn);
            rightFlow.Controls.Add(_volumeCtrl);
            rightFlow.Controls.Add(_volPct);
            rightWrap.Controls.Add(rightFlow);
            rightWrap.Resize += (s, e) =>
            {
                rightFlow.Location = new Point(
                    Math.Max(0, rightWrap.Width - rightFlow.Width),
                    Math.Max(0, (rightWrap.Height - rightFlow.Height) / 2));
            };

            controlsGrid.Controls.Add(nowBox, 0, 0);
            controlsGrid.Controls.Add(centerWrap, 1, 0);
            controlsGrid.Controls.Add(rightWrap, 2, 0);

            bottomDock.Controls.Add(controlsGrid);
            bottomDock.Controls.Add(seekRow);

            // --- 3. Left Sidebar (Playlists + Track Info) ---
            var sidebar = new Panel
            {
                Dock = DockStyle.Left,
                Width = 216,
                BackColor = UiPalette.BgSidebar,
            };
            sidebar.Paint += (s, e) =>
            {
                using (var p = new Pen(UiPalette.Border))
                    e.Graphics.DrawLine(p, sidebar.Width - 1, 0, sidebar.Width - 1, sidebar.Height);
            };

            var sideHeader = new Panel
            {
                Dock = DockStyle.Top,
                Height = 36,
                BackColor = UiPalette.BgSidebar,
                Padding = new Padding(12, 8, 10, 4),
            };
            var plTitle = new Label
            {
                Text = "PLAYLISTS",
                Dock = DockStyle.Left,
                Width = 90,
                ForeColor = UiPalette.TextMuted,
                Font = new Font("Segoe UI", 8f, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft,
            };
            var newPlBtn = new Button
            {
                Text = "+ New",
                Dock = DockStyle.Right,
                Width = 68,
                Padding = Padding.Empty,
                FlatStyle = FlatStyle.Flat,
                BackColor = UiPalette.BgSurfaceAlt,
                ForeColor = UiPalette.TextPrimary,
                Font = new Font("Segoe UI", 8f),
                Cursor = Cursors.Hand,
            };
            newPlBtn.FlatAppearance.BorderColor = UiPalette.Border;
            newPlBtn.Click += (s, e) => CreateNewPlaylist();
            sideHeader.Controls.Add(plTitle);
            sideHeader.Controls.Add(newPlBtn);

            _trackInfo.Dock = DockStyle.Bottom;
            _trackInfo.Height = 162;

            _playlistListPanel.Dock = DockStyle.Fill;
            _playlistListPanel.FlowDirection = FlowDirection.TopDown;
            _playlistListPanel.WrapContents = false;
            _playlistListPanel.AutoScroll = true;
            _playlistListPanel.BackColor = UiPalette.BgSidebar;
            _playlistListPanel.Padding = new Padding(8, 4, 8, 4);

            sidebar.Controls.Add(_playlistListPanel);
            sidebar.Controls.Add(sideHeader);
            sidebar.Controls.Add(_trackInfo);

            // --- 4. Main Content (Collapsible Spectrum + VirtualPlaylistView) ---
            var mainArea = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = UiPalette.BgWindow,
            };

            _spectrumHost.Dock = DockStyle.Top;
            _spectrumHost.Height = 86;
            _spectrumHost.BackColor = UiPalette.BgWindow;
            _spectrumHost.Paint += (s, e) =>
            {
                using (var p = new Pen(UiPalette.Border))
                    e.Graphics.DrawLine(p, 0, _spectrumHost.Height - 1, _spectrumHost.Width, _spectrumHost.Height - 1);
            };
            _spectrum.Dock = DockStyle.Fill;
            _spectrumHost.Controls.Add(_spectrum);

            _playlistView.Dock = DockStyle.Fill;
            mainArea.Controls.Add(_playlistView);
            mainArea.Controls.Add(_spectrumHost);

            // Add in proper Dock order: Fill first, then Left, Bottom, Top
            Controls.Add(mainArea);
            Controls.Add(sidebar);
            Controls.Add(bottomDock);
            Controls.Add(headerBar);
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
            toggleSpec.CheckedChanged += (s, e) => { _spectrumHost.Visible = toggleSpec.Checked; };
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
            if (_spectrumHost.Visible)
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

                var row = new Button
                {
                    Text = string.Format("{0}  ({1})", pl.Name, pl.Tracks.Count),
                    Width = 192,
                    Height = 32,
                    TextAlign = ContentAlignment.MiddleLeft,
                    FlatStyle = FlatStyle.Flat,
                    Margin = new Padding(0, 1, 0, 2),
                    Padding = new Padding(8, 0, 6, 0),
                    BackColor = active ? UiPalette.BgSelected : Color.Transparent,
                    ForeColor = active ? UiPalette.TextHeading : UiPalette.TextPrimary,
                    Font = new Font("Segoe UI", 9f, active ? FontStyle.Bold : FontStyle.Regular),
                    Cursor = Cursors.Hand,
                };
                row.FlatAppearance.BorderSize = active ? 1 : 0;
                row.FlatAppearance.BorderColor = UiPalette.Accent;
                row.FlatAppearance.MouseOverBackColor = active ? UiPalette.BgSelected : UiPalette.BgHover;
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
                case PlaybackOrder.RepeatPlaylist: _orderBtn.Text = "Repeat All"; break;
                case PlaybackOrder.RepeatTrack: _orderBtn.Text = "Repeat 1"; break;
                case PlaybackOrder.Random: _orderBtn.Text = "Random"; break;
                case PlaybackOrder.ShuffleTracks: _orderBtn.Text = "Shuffle"; break;
                case PlaybackOrder.ShuffleAlbums: _orderBtn.Text = "Shuffle Alb"; break;
                default: _orderBtn.Text = "In Order"; break;
            }
            bool active = _settings.Order != PlaybackOrder.Default;
            _orderBtn.ForeColor = active ? UiPalette.AccentBright : UiPalette.TextMuted;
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
                _nowTitle.Text = "Ready to play";
                _nowSub.Text = "Add music or drop files anywhere";
                Text = App.Name;
                return;
            }
            _nowTitle.Text = tr.DisplayTitle;
            var subParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(tr.Artist)) subParts.Add(tr.Artist);
            if (!string.IsNullOrWhiteSpace(tr.Codec)) subParts.Add(tr.Codec);
            if (tr.BitrateKbps > 0) subParts.Add(tr.BitrateKbps + " kbps");
            if (tr.SampleRate > 0) subParts.Add((tr.SampleRate / 1000.0).ToString("0.#") + " kHz");
            _nowSub.Text = subParts.Count > 0 ? string.Join(" \u2022 ", subParts) : tr.FilePath;

            string prefix = string.IsNullOrWhiteSpace(tr.Artist) ? tr.DisplayTitle : (tr.Artist + " - " + tr.DisplayTitle);
            Text = prefix + "  —  " + App.Name;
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

        private static Button MakeIconBtn(string glyph, string tooltip, Action onClick)
        {
            var b = new Button
            {
                Text = glyph,
                Size = new Size(32, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.Transparent,
                ForeColor = UiPalette.TextPrimary,
                Font = new Font("Segoe UI Symbol", 11f),
                Margin = new Padding(2, 7, 2, 0),
                Padding = Padding.Empty,
                Cursor = Cursors.Hand,
                TabStop = false,
            };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = UiPalette.BgHover;
            b.FlatAppearance.MouseDownBackColor = UiPalette.BgSelected;
            b.Click += (s, e) => onClick();
            var tt = new ToolTip();
            tt.SetToolTip(b, tooltip);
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
            }
            base.Dispose(disposing);
        }
    }
}
