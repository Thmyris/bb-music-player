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

        private readonly SpectrumAnalyzerControl _bigSpectrum = new SpectrumAnalyzerControl();
        private readonly MiniSpectrumControl _miniSpectrum = new MiniSpectrumControl();
        private readonly FoobarVolumeControl _volumeCtrl = new FoobarVolumeControl();
        private readonly FoobarSeekBar _seekBar = new FoobarSeekBar();
        private readonly MetadataPanel _metadataPanel = new MetadataPanel();
        private readonly VirtualPlaylistView _playlistView = new VirtualPlaylistView();
        private readonly ComboBox _orderCombo = new ComboBox();
        private readonly FlowLayoutPanel _tabStrip = new FlowLayoutPanel();
        private readonly TextBox _searchBox = new TextBox();
        private readonly Panel _searchBar = new Panel();
        private readonly StatusStrip _statusStrip = new StatusStrip();
        private readonly ToolStripStatusLabel _statusLeft = new ToolStripStatusLabel();
        private readonly ToolStripStatusLabel _statusRg = new ToolStripStatusLabel();
        private readonly SplitContainer _mainSplit = new SplitContainer();
        private readonly SplitContainer _topSplit = new SplitContainer();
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
            Theme.Current = Theme.DarkOnly(Color.FromArgb(192, 38, 211));
            _settings = AppStore.LoadSettings();
            _playlists = AppStore.LoadPlaylists();
            _activePlaylistIdx = Math.Max(0, Math.Min(_playlists.Count - 1, _settings.ActivePlaylistIndex));

            Text = App.Name;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(Math.Max(780, _settings.WindowWidth), Math.Max(520, _settings.WindowHeight));
            MinimumSize = new Size(760, 480);
            BackColor = SystemColors.Control;
            KeyPreview = true;

            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch { }

            BuildLayout();
            BuildTrackContextMenu();
            WireEvents();

            _volumeCtrl.Value = _settings.Volume;
            _orderCombo.SelectedIndex = Math.Max(0, Math.Min(_orderCombo.Items.Count - 1, (int)_settings.Order));
            RefreshTabStrip();
            RefreshPlaylistView();
            UpdateGainAndStatus();

            // 60 FPS lightweight timer for spectrum + seek bar updates (only repaints when playing/changed)
            _uiTimer.Interval = 33;
            _uiTimer.Tick += OnUiTick;
            _uiTimer.Start();
        }

        private void BuildLayout()
        {
            // --- Top Row 1: Menu + Transport + Mini Spectrum + Wedge Volume + Order ---
            var topRow1 = new Panel
            {
                Dock = DockStyle.Top,
                Height = 30,
                BackColor = Color.FromArgb(248, 248, 248),
                Padding = new Padding(4, 2, 6, 2),
            };

            var menu = new MenuStrip
            {
                Dock = DockStyle.Left,
                LayoutStyle = ToolStripLayoutStyle.HorizontalStackWithOverflow,
                AutoSize = false,
                Width = 345,
                CanOverflow = false,
                BackColor = Color.FromArgb(248, 248, 248),
                Padding = new Padding(2, 2, 0, 0),
            };
            foreach (var item in BuildMenuItems())
            {
                item.Padding = new Padding(3, 1, 3, 1);
                menu.Items.Add(item);
            }

            var transportPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Left,
                AutoSize = true,
                WrapContents = false,
                BackColor = Color.Transparent,
                Padding = new Padding(4, 1, 4, 0),
                Margin = Padding.Empty,
            };
            transportPanel.Controls.Add(MakeSeparator());
            transportPanel.Controls.Add(MakeTransportButton("\u25A0", "Stop", () => StopPlayback()));
            transportPanel.Controls.Add(MakeTransportButton("\u25B6", "Play", () => PlayOrResume()));
            transportPanel.Controls.Add(MakeTransportButton("\u275A\u275A", "Pause / Resume", () => TogglePause()));
            transportPanel.Controls.Add(MakeTransportButton("\u23EE", "Previous", () => PlayPrevious()));
            transportPanel.Controls.Add(MakeTransportButton("\u23ED", "Next", () => PlayNext(false)));
            transportPanel.Controls.Add(MakeTransportButton("\u21C4", "Random track", () => PlayRandomTrack()));
            transportPanel.Controls.Add(MakeSeparator());

            _miniSpectrum.Margin = new Padding(4, 1, 4, 0);
            transportPanel.Controls.Add(_miniSpectrum);
            transportPanel.Controls.Add(MakeSeparator());

            _volumeCtrl.Margin = new Padding(4, 1, 4, 0);
            transportPanel.Controls.Add(_volumeCtrl);

            var orderPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                WrapContents = false,
                BackColor = Color.Transparent,
                Padding = new Padding(2, 2, 0, 0),
            };
            orderPanel.Controls.Add(MakeSeparator());
            orderPanel.Controls.Add(new Label
            {
                Text = "Order:",
                AutoSize = true,
                Margin = new Padding(4, 4, 4, 0),
                ForeColor = Color.FromArgb(40, 40, 40),
            });
            _orderCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            _orderCombo.Width = 128;
            _orderCombo.Margin = new Padding(0, 1, 0, 0);
            foreach (PlaybackOrder ord in Enum.GetValues(typeof(PlaybackOrder)))
            {
                _orderCombo.Items.Add(AppStore.OrderLabel(ord));
            }
            orderPanel.Controls.Add(_orderCombo);

            // Add in Dock order: Right first, then Left
            topRow1.Controls.Add(orderPanel);
            topRow1.Controls.Add(transportPanel);
            topRow1.Controls.Add(menu);

            // --- Top Row 2: Full-width Seek Bar ---
            var topRow2 = new Panel
            {
                Dock = DockStyle.Top,
                Height = 22,
                BackColor = Color.FromArgb(245, 245, 245),
                Padding = new Padding(4, 1, 4, 2),
            };
            _seekBar.Dock = DockStyle.Fill;
            topRow2.Controls.Add(_seekBar);

            // --- Middle + Bottom SplitContainer ---
            _mainSplit.Dock = DockStyle.Fill;
            _mainSplit.Orientation = Orientation.Horizontal;
            _mainSplit.SplitterWidth = 4;
            _mainSplit.BackColor = Color.FromArgb(230, 230, 230);

            // Middle Left (Spectrum) | Right (Metadata)
            _topSplit.Dock = DockStyle.Fill;
            _topSplit.Orientation = Orientation.Vertical;
            _topSplit.SplitterWidth = 4;
            _topSplit.BackColor = Color.FromArgb(230, 230, 230);

            _bigSpectrum.Dock = DockStyle.Fill;
            _metadataPanel.Dock = DockStyle.Fill;
            _topSplit.Panel1.Controls.Add(_bigSpectrum);
            _topSplit.Panel2.Controls.Add(_metadataPanel);
            _mainSplit.Panel1.Controls.Add(_topSplit);

            // Bottom: Playlist Tabs + optional Search bar + VirtualPlaylistView
            var tabBarHost = new Panel
            {
                Dock = DockStyle.Top,
                Height = 25,
                BackColor = Color.FromArgb(240, 240, 240),
            };
            _tabStrip.Dock = DockStyle.Fill;
            _tabStrip.WrapContents = false;
            _tabStrip.AutoScroll = false;
            _tabStrip.Padding = new Padding(4, 2, 4, 0);
            _tabStrip.BackColor = Color.Transparent;
            tabBarHost.Controls.Add(_tabStrip);

            _searchBar.Dock = DockStyle.Top;
            _searchBar.Height = 28;
            _searchBar.BackColor = Color.FromArgb(28, 28, 32);
            _searchBar.Padding = new Padding(6, 3, 6, 3);
            _searchBar.Visible = false;
            var searchLbl = new Label
            {
                Text = "Filter:",
                Dock = DockStyle.Left,
                Width = 44,
                ForeColor = Color.FromArgb(200, 200, 210),
                TextAlign = ContentAlignment.MiddleLeft,
            };
            _searchBox.Dock = DockStyle.Fill;
            _searchBox.BackColor = Color.FromArgb(16, 16, 18);
            _searchBox.ForeColor = Color.White;
            _searchBox.BorderStyle = BorderStyle.FixedSingle;
            var closeSearch = new Button
            {
                Text = "X",
                Dock = DockStyle.Right,
                Width = 26,
                FlatStyle = FlatStyle.Flat,
                ForeColor = Color.White,
                BackColor = Color.FromArgb(45, 45, 52),
            };
            closeSearch.Click += (s, e) => { _searchBox.Text = ""; _searchBar.Visible = false; _playlistView.Focus(); };
            _searchBar.Controls.Add(_searchBox);
            _searchBar.Controls.Add(searchLbl);
            _searchBar.Controls.Add(closeSearch);

            _playlistView.Dock = DockStyle.Fill;
            _mainSplit.Panel2.Controls.Add(_playlistView);
            _mainSplit.Panel2.Controls.Add(_searchBar);
            _mainSplit.Panel2.Controls.Add(tabBarHost);

            // --- Status Strip ---
            _statusStrip.SizingGrip = true;
            _statusStrip.BackColor = Color.FromArgb(245, 245, 245);
            _statusLeft.Spring = true;
            _statusLeft.TextAlign = ContentAlignment.MiddleLeft;
            _statusLeft.Text = "Ready";
            _statusRg.IsLink = false;
            _statusRg.ForeColor = Color.FromArgb(130, 30, 150);
            _statusRg.ToolTipText = "Click to configure ReplayGain";
            _statusRg.Click += (s, e) => OpenReplayGainDialog();
            _statusStrip.Items.Add(_statusLeft);
            _statusStrip.Items.Add(_statusRg);

            Controls.Add(_mainSplit);
            Controls.Add(topRow2);
            Controls.Add(topRow1);
            Controls.Add(_statusStrip);

            Load += (s, e) =>
            {
                try
                {
                    if (_mainSplit.Height > 320)
                    {
                        _mainSplit.Panel1MinSize = 110;
                        _mainSplit.Panel2MinSize = 180;
                        _mainSplit.SplitterDistance = Math.Max(110, Math.Min(_mainSplit.Height - 184, _settings.SplitterTopDistance));
                    }
                    if (_topSplit.Width > 420)
                    {
                        _topSplit.Panel1MinSize = 180;
                        _topSplit.Panel2MinSize = 200;
                        _topSplit.SplitterDistance = Math.Max(180, Math.Min(_topSplit.Width - 204, _settings.SplitterMidDistance));
                    }
                }
                catch { }
            };
        }

        private ToolStripItem[] BuildMenuItems()
        {
            var mFile = new ToolStripMenuItem("File");
            mFile.DropDownItems.Add("Add Files...", null, (s, e) => PromptAddFiles());
            mFile.DropDownItems.Add("Add Folder...", null, (s, e) => PromptAddFolder());
            mFile.DropDownItems.Add(new ToolStripSeparator());
            mFile.DropDownItems.Add("New Playlist", null, (s, e) => CreateNewPlaylist());
            mFile.DropDownItems.Add("Import Playlist (.m3u / .m3u8)...", null, (s, e) => ImportM3uPlaylist());
            mFile.DropDownItems.Add("Export Playlist (.m3u8)...", null, (s, e) => ExportM3uPlaylist());
            mFile.DropDownItems.Add(new ToolStripSeparator());
            mFile.DropDownItems.Add("Exit", null, (s, e) => Close());

            var mEdit = new ToolStripMenuItem("Edit");
            mEdit.DropDownItems.Add("Filter / Search (Ctrl+F)", null, (s, e) => ShowSearchBar());
            mEdit.DropDownItems.Add("Remove Selected from Playlist (Del)", null, (s, e) => RemoveSelectedFromPlaylist());
            mEdit.DropDownItems.Add("Clear Current Playlist", null, (s, e) => ClearCurrentPlaylist());

            var mView = new ToolStripMenuItem("View");
            var toggleSpectrum = new ToolStripMenuItem("Show Top Spectrum & Metadata") { Checked = true, CheckOnClick = true };
            toggleSpectrum.CheckedChanged += (s, e) => { _mainSplit.Panel1Collapsed = !toggleSpectrum.Checked; };
            mView.DropDownItems.Add(toggleSpectrum);

            var mPlayback = new ToolStripMenuItem("Playback");
            mPlayback.DropDownItems.Add("Play / Resume", null, (s, e) => PlayOrResume());
            mPlayback.DropDownItems.Add("Pause", null, (s, e) => TogglePause());
            mPlayback.DropDownItems.Add("Stop", null, (s, e) => StopPlayback());
            mPlayback.DropDownItems.Add("Previous", null, (s, e) => PlayPrevious());
            mPlayback.DropDownItems.Add("Next", null, (s, e) => PlayNext(false));
            mPlayback.DropDownItems.Add(new ToolStripSeparator());
            mPlayback.DropDownItems.Add("ReplayGain Settings & Scanner...", null, (s, e) => OpenReplayGainDialog());

            var mLibrary = new ToolStripMenuItem("Library");
            mLibrary.DropDownItems.Add("Rescan Current Playlist Tags & ReplayGain", null, (s, e) => RefreshTagsForCurrentPlaylist());
            mLibrary.DropDownItems.Add("Scan Missing ReplayGain (ffmpeg EBU R128)", null, (s, e) => StartReplayGainScan(false));
            mLibrary.DropDownItems.Add("Rescan All ReplayGain", null, (s, e) => StartReplayGainScan(true));

            var mHelp = new ToolStripMenuItem("Help");
            mHelp.DropDownItems.Add("Check for updates...", null, (s, e) => CheckForUpdatesManual());
            mHelp.DropDownItems.Add("About " + App.Name, null, (s, e) =>
            {
                MessageBox.Show(
                    this,
                    App.Name + " v" + App.Version + "\n\nNative Windows foobar2000-style music player with ReplayGain 2.0 DSP and real-time FFT spectrum.",
                    "About " + App.Name,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            });

            return new ToolStripItem[] { mFile, mEdit, mView, mPlayback, mLibrary, mHelp };
        }

        private void BuildTrackContextMenu()
        {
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
                UpdateGainAndStatus();
            };

            _orderCombo.SelectedIndexChanged += (s, e) =>
            {
                if (_orderCombo.SelectedIndex >= 0)
                {
                    _settings.Order = (PlaybackOrder)_orderCombo.SelectedIndex;
                    UpdateGainAndStatus();
                }
            };

            _seekBar.SeekCommitted += posMs =>
            {
                if (_playingTrack != null)
                {
                    try { _engine.Play(_playingTrack.FilePath, posMs); } catch { }
                }
            };

            _playlistView.TrackActivated += idx => PlayVisibleIndex(idx);
            _playlistView.SelectionChanged += idx =>
            {
                var tr = _playlistView.SelectedTrack ?? _playingTrack;
                _metadataPanel.SetTrack(tr);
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
                    _searchBar.Visible = false;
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
            if (e.Control && e.KeyCode == Keys.F)
            {
                ShowSearchBar();
                e.Handled = true;
            }
            else if (e.Control && e.KeyCode == Keys.O)
            {
                PromptAddFiles();
                e.Handled = true;
            }
            else if (e.Control && e.KeyCode == Keys.D)
            {
                PromptAddFolder();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Space && !_searchBox.Focused)
            {
                if (_engine.IsActive) TogglePause();
                else PlayOrResume();
                e.Handled = true;
            }
            else if (e.Control && e.KeyCode == Keys.Right)
            {
                PlayNext(false);
                e.Handled = true;
            }
            else if (e.Control && e.KeyCode == Keys.Left)
            {
                PlayPrevious();
                e.Handled = true;
            }
        }

        private void OnUiTick(object sender, EventArgs e)
        {
            _bigSpectrum.UpdateFromEngine(_engine);
            _miniSpectrum.UpdateFromEngine(_engine);

            if (_playingTrack != null && _engine.IsActive)
            {
                long pos = _engine.PositionMs;
                long dur = _playingTrack.DurationMs;
                if (dur > 0 && pos > dur) pos = dur;
                _seekBar.SetProgress(pos, dur);
                if (!_scanRunning)
                {
                    _statusLeft.Text = BuildPlaybackStatusText(_playingTrack, pos);
                }
            }
        }

        private string BuildPlaybackStatusText(Track tr, long posMs)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(tr.Codec)) parts.Add(tr.Codec);
            if (tr.BitrateKbps > 0) parts.Add(tr.BitrateKbps + " kbps");
            if (tr.SampleRate > 0) parts.Add(tr.SampleRate + " Hz");
            if (tr.Channels > 0) parts.Add(tr.Channels == 1 ? "mono" : (tr.Channels == 2 ? "stereo" : tr.Channels + " ch"));
            parts.Add(AppStore.FormatDuration(posMs) + " / " + AppStore.FormatDuration(tr.DurationMs));
            return string.Join(" | ", parts);
        }

        private Playlist ActivePlaylist
        {
            get { return _playlists[Math.Max(0, Math.Min(_playlists.Count - 1, _activePlaylistIdx))]; }
        }

        private void RefreshTabStrip()
        {
            _tabStrip.SuspendLayout();
            _tabStrip.Controls.Clear();

            for (int i = 0; i < _playlists.Count; i++)
            {
                int idx = i;
                var pl = _playlists[i];
                bool active = (i == _activePlaylistIdx);
                var btn = new Button
                {
                    Text = pl.Name,
                    AutoSize = true,
                    Height = 22,
                    FlatStyle = FlatStyle.Flat,
                    Margin = new Padding(0, 0, 2, 0),
                    Padding = new Padding(6, 0, 6, 0),
                    BackColor = active ? Color.White : Color.FromArgb(228, 228, 228),
                    ForeColor = Color.FromArgb(25, 25, 25),
                    Font = new Font("Segoe UI", 8.5f, active ? FontStyle.Regular : FontStyle.Regular),
                };
                btn.FlatAppearance.BorderColor = active ? Color.FromArgb(170, 170, 170) : Color.FromArgb(205, 205, 205);
                btn.Click += (s, e) =>
                {
                    _activePlaylistIdx = idx;
                    _settings.ActivePlaylistIndex = idx;
                    RefreshTabStrip();
                    RefreshPlaylistView();
                };
                btn.MouseUp += (s, e) =>
                {
                    if (e.Button == MouseButtons.Right) ShowTabContextMenu(idx, btn, e.Location);
                };
                _tabStrip.Controls.Add(btn);
            }

            var addBtn = new Button
            {
                Text = "+",
                Width = 24,
                Height = 22,
                FlatStyle = FlatStyle.Flat,
                Margin = new Padding(2, 0, 0, 0),
                BackColor = Color.FromArgb(232, 232, 232),
                ForeColor = Color.FromArgb(40, 40, 40),
            };
            addBtn.FlatAppearance.BorderColor = Color.FromArgb(195, 195, 195);
            addBtn.Click += (s, e) => CreateNewPlaylist();
            _tabStrip.Controls.Add(addBtn);

            _tabStrip.ResumeLayout();
        }

        private void ShowTabContextMenu(int playlistIdx, Control anchor, Point pt)
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("Rename Playlist...", null, (s, e) => RenamePlaylist(playlistIdx));
            if (_playlists.Count > 1)
            {
                menu.Items.Add("Delete Playlist", null, (s, e) =>
                {
                    _playlists.RemoveAt(playlistIdx);
                    if (_activePlaylistIdx >= _playlists.Count) _activePlaylistIdx = _playlists.Count - 1;
                    RefreshTabStrip();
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
                Name = "New Playlist (" + n + ")",
            });
            _activePlaylistIdx = _playlists.Count - 1;
            RefreshTabStrip();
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
                dlg.ClientSize = new Size(320, 104);
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;

                var tb = new TextBox { Text = _playlists[idx].Name, Location = new Point(12, 14), Width = 296 };
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(150, 56), Width = 75 };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(233, 56), Width = 75 };
                dlg.AcceptButton = ok;
                dlg.CancelButton = cancel;
                dlg.Controls.AddRange(new Control[] { tb, ok, cancel });
                if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(tb.Text))
                {
                    _playlists[idx].Name = tb.Text.Trim();
                    RefreshTabStrip();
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
            _metadataPanel.SetTrack(sel);
        }

        private void PlayVisibleIndex(int visibleIdx)
        {
            if (visibleIdx < 0 || visibleIdx >= _visibleTracks.Count) return;
            var tr = _visibleTracks[visibleIdx];
            var pl = ActivePlaylist;
            int realIdx = pl.Tracks.IndexOf(tr);
            if (realIdx < 0) realIdx = 0;

            _playingPlaylistIdx = _activePlaylistIdx;
            _playingTrackIdx = realIdx;
            _playingTrack = tr;

            UpdateGainAndStatus();
            try
            {
                _engine.Play(tr.FilePath, 0);
                _playlistView.SetPlayingTrack(tr.Id, false);
                _playlistView.SelectedIndex = visibleIdx;
                _metadataPanel.SetTrack(tr);
                UpdateWindowTitle(tr);
            }
            catch (Exception ex)
            {
                _statusLeft.Text = "Playback error: " + ex.Message;
            }
        }

        private void PlayOrResume()
        {
            if (_engine.IsPaused)
            {
                _engine.Resume();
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
                if (_playingTrack != null) _playlistView.SetPlayingTrack(_playingTrack.Id, false);
            }
            else
            {
                _engine.Pause();
                if (_playingTrack != null) _playlistView.SetPlayingTrack(_playingTrack.Id, true);
            }
        }

        private void StopPlayback()
        {
            _engine.Stop();
            _seekBar.SetProgress(0, _playingTrack != null ? _playingTrack.DurationMs : 0);
            _playlistView.SetPlayingTrack(null, false);
            _statusLeft.Text = "Stopped";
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

        private void PlayRandomTrack()
        {
            var pl = ActivePlaylist;
            if (pl.Tracks.Count == 0) return;
            PlayFromPlaylist(_activePlaylistIdx, _rng.Next(pl.Tracks.Count));
        }

        private void PlayFromPlaylist(int playlistIdx, int trackIdx)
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
                _playlistView.SetPlayingTrack(_playingTrack.Id, false);
                if (playlistIdx == _activePlaylistIdx)
                {
                    int vis = _visibleTracks.IndexOf(_playingTrack);
                    if (vis >= 0) _playlistView.SelectedIndex = vis;
                }
                _metadataPanel.SetTrack(_playingTrack);
                UpdateWindowTitle(_playingTrack);
            }
            catch (Exception ex)
            {
                _statusLeft.Text = "Playback error: " + ex.Message;
            }
        }

        private void UpdateWindowTitle(Track tr)
        {
            if (tr == null) { Text = App.Name; return; }
            string prefix = string.IsNullOrWhiteSpace(tr.Artist) ? tr.DisplayTitle : (tr.Artist + " - " + tr.DisplayTitle);
            Text = prefix + "  [" + App.Name + "]";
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
                _statusRg.Text = "RG: Off";
            }
            else
            {
                string clip = _currentAppliedGain.ClippingPrevented ? " (clip guard)" : "";
                _statusRg.Text = string.Format("RG {0}: {1:+0.0;-0.0;+0.0} dB{2}",
                    _currentAppliedGain.SourceLabel, _currentAppliedGain.EffectiveGainDb, clip);
            }
        }

        private void OpenReplayGainDialog()
        {
            using (var dlg = new ReplayGainSettingsDialog(
                _settings.ReplayGain,
                () =>
                {
                    UpdateGainAndStatus();
                    AppStore.SaveSettings(_settings);
                },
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
                _statusLeft.Text = "All tracks in playlist already have ReplayGain.";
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
                    SafeUi(() => _statusLeft.Text = string.Format("Scanning ReplayGain {0}/{1}: {2}", snap, targets.Count, tr.DisplayTitle));
                    var rg = AudioTagReader.ScanTrackReplayGain(tr.FilePath);
                    if (rg != null)
                    {
                        tr.ReplayGain = rg;
                    }
                }
                _scanRunning = false;
                SafeUi(() =>
                {
                    AppStore.SavePlaylists(_playlists);
                    UpdateGainAndStatus();
                    _metadataPanel.SetTrack(_playlistView.SelectedTrack ?? _playingTrack);
                    _statusLeft.Text = string.Format("ReplayGain scan finished ({0} tracks).", done);
                });
            });
        }

        private void ScanSingleTrackRg(Track tr)
        {
            if (_scanRunning || tr == null) return;
            _scanRunning = true;
            _statusLeft.Text = "Scanning ReplayGain: " + tr.DisplayTitle + "...";
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var rg = AudioTagReader.ScanTrackReplayGain(tr.FilePath);
                if (rg != null) tr.ReplayGain = rg;
                _scanRunning = false;
                SafeUi(() =>
                {
                    AppStore.SavePlaylists(_playlists);
                    UpdateGainAndStatus();
                    _metadataPanel.SetTrack(_playlistView.SelectedTrack ?? _playingTrack);
                    _statusLeft.Text = rg != null ? "ReplayGain updated for " + tr.DisplayTitle : "ReplayGain scan failed.";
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
                    SafeUi(() => _statusLeft.Text = string.Format("Refreshing tags {0}/{1}...", snap, targets.Count));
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
                    _statusLeft.Text = "Refreshed tags for " + count + " tracks.";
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
                {
                    AddPathsToCurrentPlaylist(ofd.FileNames);
                }
            }
        }

        private void PromptAddFolder()
        {
            using (var fbd = new FolderBrowserDialog())
            {
                fbd.Description = "Select a music folder to add to the current playlist";
                if (fbd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(fbd.SelectedPath))
                {
                    AddPathsToCurrentPlaylist(new[] { fbd.SelectedPath });
                }
            }
        }

        private void AddPathsToCurrentPlaylist(string[] paths)
        {
            var files = new List<string>();
            foreach (string p in paths)
            {
                if (File.Exists(p) && AudioTagReader.IsAudioFile(p))
                {
                    files.Add(p);
                }
                else if (Directory.Exists(p))
                {
                    CollectAudioFilesSafe(p, files);
                }
            }
            if (files.Count == 0) return;

            var targetPlaylist = ActivePlaylist;
            _statusLeft.Text = "Importing " + files.Count + " audio files...";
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
                    RefreshPlaylistView();
                    _statusLeft.Text = "Added " + added.Count + " track(s).";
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
                {
                    if (AudioTagReader.IsAudioFile(f.FullName)) results.Add(f.FullName);
                }
                foreach (var sub in di.EnumerateDirectories())
                {
                    CollectAudioFilesSafe(sub.FullName, results);
                }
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
                _statusLeft.Text = "Exported " + ActivePlaylist.Tracks.Count + " tracks.";
            }
        }

        private void RemoveSelectedFromPlaylist()
        {
            var tr = _playlistView.SelectedTrack;
            if (tr == null) return;
            ActivePlaylist.Tracks.Remove(tr);
            AppStore.SavePlaylists(_playlists);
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
            if (_playingTrack != null && _playingTrack.Id == tr.Id)
            {
                StopPlayback();
            }
            if (File.Exists(tr.FilePath))
            {
                RecycleBinHelper.SendToRecycleBin(tr.FilePath);
            }
            ActivePlaylist.Tracks.Remove(tr);
            AppStore.SavePlaylists(_playlists);
            RefreshPlaylistView();
            _statusLeft.Text = "Moved to Recycle Bin: " + tr.DisplayTitle;
        }

        private void ClearCurrentPlaylist()
        {
            if (ActivePlaylist.Tracks.Count == 0) return;
            ActivePlaylist.Tracks.Clear();
            AppStore.SavePlaylists(_playlists);
            RefreshPlaylistView();
        }

        private void ShowSearchBar()
        {
            _searchBar.Visible = true;
            _searchBox.Focus();
            _searchBox.SelectAll();
        }

        private void CheckForUpdatesManual()
        {
            _statusLeft.Text = "Checking for updates...";
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var latest = Updater.FetchLatest();
                    SafeUi(() =>
                    {
                        _statusLeft.Text = "Ready";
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
                        _statusLeft.Text = "Update check failed.";
                        MessageBox.Show(this, "Could not check for updates: " + ex.Message, App.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    });
                }
            });
        }

        private void RunSelfUpdate(Updater.Release release)
        {
            string appDir = Path.GetDirectoryName(Application.ExecutablePath) ?? "";
            bool installed = Updater.Installed(appDir);
            var asset = release.Assets.FirstOrDefault(a =>
                string.Equals(a.Name, installed ? Updater.SetupAsset : Updater.PortableAsset, StringComparison.OrdinalIgnoreCase));
            if (asset == null)
            {
                if (!string.IsNullOrWhiteSpace(release.PageUrl))
                    try { Process.Start(release.PageUrl); } catch { }
                return;
            }
            _statusLeft.Text = "Downloading update v" + release.Version + "...";
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    string folder = Updater.UpdateFolder;
                    string path = Updater.Download(asset, folder, pct =>
                        SafeUi(() => _statusLeft.Text = string.Format("Downloading update: {0:0}%", pct * 100.0)));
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

        private static Button MakeTransportButton(string glyph, string tooltip, Action onClick)
        {
            var b = new Button
            {
                Text = glyph,
                Size = new Size(25, 24),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.Transparent,
                ForeColor = Color.FromArgb(40, 40, 40),
                Font = new Font("Segoe UI Symbol", 9f, FontStyle.Regular),
                Margin = new Padding(1, 0, 1, 0),
                Padding = Padding.Empty,
                TabStop = false,
            };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(222, 222, 222);
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(200, 200, 200);
            b.Click += (s, e) => onClick();
            var tt = new ToolTip();
            tt.SetToolTip(b, tooltip);
            return b;
        }

        private static Control MakeSeparator()
        {
            return new Panel
            {
                Width = 1,
                Height = 20,
                BackColor = Color.FromArgb(200, 200, 200),
                Margin = new Padding(4, 2, 4, 2),
            };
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
            try
            {
                _settings.SplitterTopDistance = _mainSplit.SplitterDistance;
                _settings.SplitterMidDistance = _topSplit.SplitterDistance;
            }
            catch { }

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
