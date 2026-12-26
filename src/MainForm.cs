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
        private readonly GlobalHotkeyManager _hotkeys;
        private readonly DarkMenuRenderer _menuRenderer = new DarkMenuRenderer();

        // Shared interactive controls reused across layout switches
        private readonly SpectrumAnalyzerControl _spectrum = new SpectrumAnalyzerControl();
        private readonly ModernVolumeSlider _volumeCtrl = new ModernVolumeSlider();
        private readonly ModernSeekBar _seekBar = new ModernSeekBar();
        private readonly PropertiesView _propertiesView = new PropertiesView();
        private readonly TrackInfoCard _modernTrackCard = new TrackInfoCard();
        private readonly VirtualPlaylistView _playlistView = new VirtualPlaylistView();
        private readonly PlaylistTabs _tabs = new PlaylistTabs();
        private readonly FlowLayoutPanel _sidebarList = new FlowLayoutPanel();
        private readonly HeroPanel _hero = new HeroPanel();
        private readonly ArtTile _nowArt = new ArtTile();
        private readonly SearchField _searchField = new SearchField();
        private readonly TextBox _searchBox;
        private readonly CirclePlayButton _modernPlayBtn = new CirclePlayButton();

        // Shared labels/buttons
        private readonly Label _statusTech = new Label();
        private readonly Label _statusCount = new Label();
        private readonly Label _statusBanner = new Label();
        private readonly Label _nowTitle = new Label();
        private readonly Label _nowSub = new Label();
        private readonly Label _timeLeft = new Label();
        private readonly Label _timeRight = new Label();
        private readonly Label _volPct = new Label();
        private readonly PillButton _orderBtn = new PillButton();
        private readonly PillButton _rgPillBtn = new PillButton();
        private readonly IconButton _volIcon = new IconButton();
        private readonly ToolTip _volTip = new ToolTip();

        // Layout-specific containers rebuilt on layout switch
        private Panel _header;
        private Control _brand;
        private Control _menu;
        private Control _captionPanel;
        private Panel _searchWrap;
        private Panel _controlBar;
        private Panel _bottomDock;
        private SplitContainer _mainSplit;
        private SplitContainer _topSplit;
        private CaptionButton _capMin, _capMax, _capClose;
        private IconButton _fbPlayBtn, _fbPauseBtn, _fbStopBtn, _fbPrevBtn, _fbNextBtn;
        private IconButton _modOrderBtn, _modPrevBtn, _modNextBtn, _modStopBtn;
        private Panel _controlOrderWrap;
        private bool _specVisible = true;
        private bool _splitterPending;
        private bool _wantBrandText;
        private readonly List<Control> _shellContainers = new List<Control>();

        private string _headerTitle = "";
        private string _lastTech = "";
        private float _preMuteVolume = 0.85f;
        private bool _isMuted;

        private readonly Font _headerTitleFont = new Font("Segoe UI", 9f);
        private readonly Font _brandFont = new Font("Segoe UI Semibold", 10.5f);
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
        private volatile bool _scanCancel;
        private volatile bool _scanRunning;

        // Track menu items updated dynamically on Opening
        private ToolStripMenuItem _miPlay;
        private ToolStripMenuItem _miScanRg;
        private ToolStripMenuItem _miOpenFolder;
        private ToolStripMenuItem _miShuffleSel;
        private ToolStripMenuItem _miShuffleAll;
        private ToolStripMenuItem _miRemoveSel;
        private ToolStripMenuItem _miDeleteBin;

        public MainForm()
        {
            Theme.Current = Theme.DarkOnly(UiPalette.Accent);
            _settings = AppStore.LoadSettings();
            _playlists = AppStore.LoadPlaylists();
            _activePlaylistIdx = Math.Max(0, Math.Min(_playlists.Count - 1, _settings.ActivePlaylistIndex));
            _searchBox = _searchField.Box;
            _preMuteVolume = _settings.Volume > 0.01f ? _settings.Volume : 0.85f;

            _spectrum.BarCount = _settings.SpectrumBarCount;
            _spectrum.BarCountChanged += n =>
            {
                _settings.SpectrumBarCount = n;
                AppStore.SaveSettings(_settings);
            };

            Text = App.Name;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(Math.Max(920, _settings.WindowWidth), Math.Max(600, _settings.WindowHeight));
            MinimumSize = new Size(860, 540);
            BackColor = UiPalette.BgWindow;
            ForeColor = UiPalette.TextPrimary;
            Font = new Font("Segoe UI", 9f);
            KeyPreview = true;

            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            try { if (Icon != null) using (var ic = new Icon(Icon, 32, 32)) _brandBmp = ic.ToBitmap(); } catch { }

            _hotkeys = new GlobalHotkeyManager(this, HandleGlobalAction);

            BuildTrackContextMenu();
            BuildOrderMenu();
            WireSharedEvents();
            ApplyLayout(_settings.Layout, false);

            _volumeCtrl.Value = _settings.Volume;
            _timeLeft.Text = "0:00";
            _timeRight.Text = "0:00";
            UpdateVolumeUi();
            UpdateOrderButtonText();
            RefreshPlaylistLists();
            RefreshPlaylistView();
            UpdateGainAndStatus();
            UpdateTransportUi();
            UpdateStatusTech();

            HandleCreated += (s, e) =>
            {
                Theme.Current.ApplyTitleBar(Handle);
                _hotkeys.Configure(_settings.Hotkeys, _settings.GlobalHotkeysEnabled);
            };
            Load += (s, e) => ApplySplittersIfFoobar();
            Resize += (s, e) =>
            {
                if (_capMax != null) _capMax.Maximized = WindowState == FormWindowState.Maximized;
            };

            _uiTimer.Interval = 33;
            _uiTimer.Tick += OnUiTick;
            _uiTimer.Start();
        }

        internal void SetLayoutForTest(UiLayout layout)
        {
            ApplyLayout(layout, false);
        }

        private static int S(float px) { return Dpi.Px(px); }

        // --- Custom title bar: keep native frame (snap, shadow, resize, animations) without OS caption ---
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
                int origLeft = System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 0);
                int origTop = System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 4);
                base.WndProc(ref m);
                int newLeft = System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 0);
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

        private void ClearShellForRebuild()
        {
            // Save current Foobar splitter distances before tearing down
            if (_mainSplit != null && !_mainSplit.IsDisposed && _mainSplit.Height > S(200))
            {
                try
                {
                    _settings.SplitterTopDistance = _mainSplit.SplitterDistance;
                    _settings.SplitterMidDistance = _topSplit.SplitterDistance;
                }
                catch { }
            }

            // Detach shared controls so disposing layout containers never disposes them
            Control[] shared =
            {
                _spectrum, _volumeCtrl, _seekBar, _propertiesView, _modernTrackCard,
                _playlistView, _tabs, _sidebarList, _hero, _nowArt, _searchField,
                _modernPlayBtn, _statusTech, _statusCount, _statusBanner,
                _nowTitle, _nowSub, _timeLeft, _timeRight, _volPct,
                _orderBtn, _rgPillBtn, _volIcon,
            };
            foreach (var c in shared)
            {
                if (c != null && c.Parent != null) c.Parent.Controls.Remove(c);
            }

            Controls.Clear();
            foreach (var old in _shellContainers)
            {
                try { old.Dispose(); } catch { }
            }
            _shellContainers.Clear();

            _header = null; _brand = null; _menu = null; _captionPanel = null;
            _searchWrap = null; _controlBar = null; _bottomDock = null;
            _mainSplit = null; _topSplit = null; _controlOrderWrap = null;
            _capMin = null; _capMax = null; _capClose = null;
            _fbPlayBtn = null; _fbPauseBtn = null; _fbStopBtn = null; _fbPrevBtn = null; _fbNextBtn = null;
            _modOrderBtn = null; _modPrevBtn = null; _modNextBtn = null; _modStopBtn = null;
        }

        private void ApplyLayout(UiLayout layout, bool save)
        {
            _settings.Layout = layout;
            if (save) AppStore.SaveSettings(_settings);

            SuspendLayout();
            ClearShellForRebuild();

            if (layout == UiLayout.ModernSidebar) BuildModernSidebarLayout();
            else BuildFoobarDenseLayout();

            ResumeLayout(true);

            RefreshPlaylistLists();
            UpdateOrderButtonText();
            UpdateVolumeUi();
            UpdateTransportUi();
            UpdateStatusTech();
            UpdateStatusCount();
            UpdateNowPlayingLabels(_playingTrack);
            _propertiesView.SetTrack(_playlistView.SelectedTrack ?? _playingTrack);
            _modernTrackCard.SetTrack(_playlistView.SelectedTrack ?? _playingTrack);

            if (layout == UiLayout.FoobarDense)
            {
                if (IsHandleCreated) ApplySplittersIfFoobar();
                else _splitterPending = true;
            }
            Invalidate(true);
        }

        private void BuildHeaderBase(bool showBrandText)
        {
            _wantBrandText = showBrandText;
            var header = new DragPanel
            {
                Dock = DockStyle.Top,
                Height = showBrandText ? S(44) : S(38),
                BackColor = UiPalette.BgHeader,
                Padding = new Padding(0, 0, 0, 1),
            };
            _header = header;
            BorderLine(header, false, true, false);
            header.Paint += PaintHeaderTitle;

            var brand = new DragPanel
            {
                Dock = DockStyle.Left,
                Width = showBrandText ? S(176) : S(40),
                BackColor = UiPalette.BgHeader,
            };
            brand.Paint += (s, e) =>
            {
                var g = e.Graphics;
                bool drawText = _wantBrandText && brand.Width > S(80);
                int icon = S(20);
                int x = drawText ? S(14) : (brand.Width - icon) / 2 + S(2);
                if (_brandBmp != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(_brandBmp, new Rectangle(x, (brand.Height - icon) / 2, icon, icon));
                    x += icon + S(8);
                }
                if (drawText)
                {
                    var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
                    int aw = TextRenderer.MeasureText(g, "BarkBark", _brandFont, Size.Empty, flags).Width;
                    TextRenderer.DrawText(g, "BarkBark", _brandFont, new Rectangle(x, 0, aw + S(2), brand.Height), UiPalette.TextHeading, flags);
                    TextRenderer.DrawText(g, "Music", _brandFont, new Rectangle(x + aw + S(4), 0, S(64), brand.Height), UiPalette.AccentBright, flags);
                }
            };

            var menu = new MenuStrip
            {
                Dock = DockStyle.Left,
                LayoutStyle = ToolStripLayoutStyle.HorizontalStackWithOverflow,
                AutoSize = false,
                CanOverflow = false,
                BackColor = UiPalette.BgHeader,
                ForeColor = UiPalette.TextPrimary,
                Renderer = _menuRenderer,
                Padding = new Padding(0, showBrandText ? S(8) : S(5), 0, 0),
                Font = new Font("Segoe UI", 9f),
            };
            foreach (var item in BuildMenuItems())
            {
                item.ForeColor = UiPalette.TextPrimary;
                item.Padding = new Padding(S(6), S(2), S(6), S(2));
                menu.Items.Add(item);
            }
            int menuW = S(10);
            foreach (ToolStripItem item in menu.Items)
                menuW += item.GetPreferredSize(Size.Empty).Width + item.Margin.Horizontal;
            menu.Width = menuW;

            _searchWrap = new DragPanel
            {
                Dock = DockStyle.Right,
                Width = S(230),
                BackColor = UiPalette.BgHeader,
                Padding = new Padding(S(6), showBrandText ? S(8) : S(6), S(8), showBrandText ? S(9) : S(6)),
            };
            _searchField.Dock = DockStyle.Fill;
            _searchField.BackColor = UiPalette.BgHeader;
            _searchField.Placeholder = "Search  (Ctrl+F)";
            _searchWrap.Controls.Add(_searchField);

            var captionPanel = new Panel { Dock = DockStyle.Right, BackColor = UiPalette.BgHeader };
            _capClose = new CaptionButton(CaptionKind.Close) { Dock = DockStyle.Right };
            _capMax = new CaptionButton(CaptionKind.Maximize) { Dock = DockStyle.Right };
            _capMin = new CaptionButton(CaptionKind.Minimize) { Dock = DockStyle.Right };
            _capClose.Click += (s, e) => Close();
            _capMax.Click += (s, e) => WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
            _capMin.Click += (s, e) => WindowState = FormWindowState.Minimized;
            _capMax.Maximized = WindowState == FormWindowState.Maximized;
            captionPanel.Controls.Add(_capMin);
            captionPanel.Controls.Add(_capMax);
            captionPanel.Controls.Add(_capClose);
            captionPanel.Width = _capMin.Width + _capMax.Width + _capClose.Width;

            header.Controls.Add(_searchWrap);
            header.Controls.Add(captionPanel);
            header.Controls.Add(menu);
            header.Controls.Add(brand);

            _brand = brand;
            _menu = menu;
            _captionPanel = captionPanel;
            header.Resize += (s, e) => LayoutHeader();
            _shellContainers.Add(header);
        }

        // --- LAYOUT 1: FOOBAR DENSE (title bar + single unified transport/seek/BIG volume bar + splits + tabs + status) ---
        private void BuildFoobarDenseLayout()
        {
            BuildHeaderBase(false);

            // Single full-width transport + order + seek + large vertical-line volume bar
            _controlBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(38),
                BackColor = UiPalette.BgSurface,
            };
            BorderLine(_controlBar, false, true, false);

            _fbStopBtn = MakeIconBtn(Glyph.Stop, "Stop", () => StopPlayback());
            _fbPlayBtn = MakeIconBtn(Glyph.Play, "Play", () => PlayButtonPressed());
            _fbPauseBtn = MakeIconBtn(Glyph.Pause, "Pause (Space)", () => TogglePause());
            _fbPrevBtn = MakeIconBtn(Glyph.Prev, "Previous (Ctrl+Left)", () => PlayPrevious());
            _fbNextBtn = MakeIconBtn(Glyph.Next, "Next (Ctrl+Right)", () => PlayNext(false));
            foreach (var b in new[] { _fbStopBtn, _fbPlayBtn, _fbPauseBtn, _fbPrevBtn, _fbNextBtn })
            {
                b.Size = new Size(S(30), S(30));
                b.GlyphScale = b == _fbStopBtn ? 0.42f : 0.48f;
                b.BackColor = Color.Transparent;
            }

            _controlOrderWrap = new Panel { BackColor = UiPalette.BgSurface };
            _orderBtn.Height = S(26);
            _orderBtn.Font = new Font("Segoe UI", 8.25f);
            _orderBtn.ToolTipText = "Playback order";
            _controlOrderWrap.Controls.Add(_orderBtn);

            _timeLeft.AutoSize = false;
            _timeLeft.BackColor = UiPalette.BgSurface;
            _timeLeft.ForeColor = UiPalette.TextMuted;
            _timeLeft.Font = new Font("Segoe UI", 8f);
            _timeLeft.TextAlign = ContentAlignment.MiddleRight;

            _timeRight.AutoSize = false;
            _timeRight.BackColor = UiPalette.BgSurface;
            _timeRight.ForeColor = UiPalette.TextMuted;
            _timeRight.Font = new Font("Segoe UI", 8f);
            _timeRight.TextAlign = ContentAlignment.MiddleLeft;

            _seekBar.Dock = DockStyle.None;
            _seekBar.BackColor = UiPalette.BgSurface;
            _seekBar.Height = S(18);

            _volIcon.Size = new Size(S(26), S(26));
            _volIcon.Interactive = true;
            _volIcon.Cursor = Cursors.Hand;
            _volIcon.GlyphScale = 0.62f;
            _volIcon.ToolTipText = "Mute / unmute";

            _volumeCtrl.BackColor = UiPalette.BgSurface;
            _volumeCtrl.Height = S(24);

            _volPct.AutoSize = false;
            _volPct.BackColor = UiPalette.BgSurface;
            _volPct.ForeColor = UiPalette.TextSecondary;
            _volPct.Font = new Font("Segoe UI", 8f);
            _volPct.TextAlign = ContentAlignment.MiddleRight;

            _controlBar.Controls.AddRange(new Control[]
            {
                _fbStopBtn, _fbPlayBtn, _fbPauseBtn, _fbPrevBtn, _fbNextBtn,
                _controlOrderWrap, _timeLeft, _seekBar, _timeRight,
                _volIcon, _volumeCtrl, _volPct,
            });
            _controlBar.Paint += (s, e) =>
            {
                using (var p = new Pen(UiPalette.Border))
                {
                    int sep1 = _fbNextBtn.Right + S(6);
                    int sep2 = _controlOrderWrap.Right + S(6);
                    int sep3 = _volIcon.Left - S(8);
                    e.Graphics.DrawLine(p, sep1, S(8), sep1, _controlBar.Height - S(9));
                    e.Graphics.DrawLine(p, sep2, S(8), sep2, _controlBar.Height - S(9));
                    e.Graphics.DrawLine(p, sep3, S(8), sep3, _controlBar.Height - S(9));
                }
            };
            _controlBar.Resize += (s, e) => LayoutFoobarControlBar();
            _shellContainers.Add(_controlBar);

            // Status bar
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
            _statusBanner.Dock = DockStyle.Fill;
            _statusBanner.ForeColor = UiPalette.AccentBright;
            _statusCount.Dock = DockStyle.Right;
            _statusCount.ForeColor = UiPalette.TextMuted;
            _statusCount.TextAlign = ContentAlignment.MiddleRight;

            var rgWrap = new Panel { Dock = DockStyle.Right, BackColor = UiPalette.BgHeader };
            _rgPillBtn.Height = S(18);
            _rgPillBtn.Font = new Font("Segoe UI Semibold", 7.75f);
            rgWrap.Controls.Add(_rgPillBtn);
            Action layoutRg = () =>
            {
                if (rgWrap.IsDisposed) return;
                rgWrap.Width = _rgPillBtn.Width + S(10);
                _rgPillBtn.Location = new Point(S(2), (S(24) - _rgPillBtn.Height) / 2 + S(1));
            };
            _rgPillBtn.SizeChanged += (s, e) => layoutRg();
            layoutRg();

            status.Controls.Add(_statusBanner);
            status.Controls.Add(_statusCount);
            status.Controls.Add(rgWrap);
            status.Controls.Add(_statusTech);
            _shellContainers.Add(status);

            // Main splits: [spectrum | properties] over [tabs + virtual playlist]
            _mainSplit = new SplitContainer();
            _topSplit = new SplitContainer();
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
            _mainSplit.Panel1Collapsed = !_specVisible;
            _topSplit.Orientation = Orientation.Vertical;
            _topSplit.FixedPanel = FixedPanel.Panel2;

            _spectrum.Dock = DockStyle.Fill;
            _spectrum.BackColor = UiPalette.BgWindow;
            _spectrum.ShowGrid = true;
            _topSplit.Panel1.Controls.Add(_spectrum);

            _propertiesView.Dock = DockStyle.Fill;
            _topSplit.Panel2.Controls.Add(_propertiesView);
            _mainSplit.Panel1.Controls.Add(_topSplit);

            _tabs.Dock = DockStyle.Top;
            _playlistView.Dock = DockStyle.Fill;
            _playlistView.CompactMode = true;
            _mainSplit.Panel2.Controls.Add(_playlistView);
            _mainSplit.Panel2.Controls.Add(_tabs);
            _shellContainers.Add(_mainSplit);

            // Dock order: Fill first, then Bottom, then Tops (last added sits on top)
            Controls.Add(_mainSplit);
            Controls.Add(status);
            Controls.Add(_controlBar);
            Controls.Add(_header);

            LayoutFoobarControlBar();
            LayoutHeader();
        }

        private void LayoutFoobarControlBar()
        {
            if (_controlBar == null || _fbPlayBtn == null) return;
            int w = _controlBar.ClientSize.Width;
            int h = _controlBar.ClientSize.Height;
            if (w <= 0 || h <= 0) return;

            int bx = S(8);
            foreach (var b in new[] { _fbStopBtn, _fbPlayBtn, _fbPauseBtn, _fbPrevBtn, _fbNextBtn })
            {
                b.Location = new Point(bx, (h - b.Height) / 2);
                bx += b.Width + S(2);
            }

            int ox = bx + S(12);
            _controlOrderWrap.SetBounds(ox, 0, _orderBtn.Width + S(4), h);
            _orderBtn.Location = new Point(S(2), (h - _orderBtn.Height) / 2);

            // Right side: BIG vertical-line volume bar so volume is super easy to measure
            int volBarW = Math.Max(S(160), Math.Min(S(250), (int)(w * 0.22)));
            int rx = w - S(12);
            _volPct.SetBounds(rx - S(36), (h - S(20)) / 2, S(36), S(20));
            rx -= S(36) + S(4);
            _volumeCtrl.SetBounds(rx - volBarW, (h - _volumeCtrl.Height) / 2, volBarW, _volumeCtrl.Height);
            rx = _volumeCtrl.Left - S(4);
            _volIcon.Location = new Point(rx - _volIcon.Width, (h - _volIcon.Height) / 2);

            // Center: seek bar fills all remaining width on the same single line
            int seekLeft = _controlOrderWrap.Right + S(16);
            int seekRight = _volIcon.Left - S(18);
            int timeW = S(42);
            _timeLeft.SetBounds(seekLeft, (h - S(18)) / 2, timeW, S(18));
            _timeRight.SetBounds(Math.Max(seekLeft + timeW, seekRight - timeW), (h - S(18)) / 2, timeW, S(18));
            int sbX = _timeLeft.Right + S(4);
            int sbW = Math.Max(S(40), _timeRight.Left - S(4) - sbX);
            _seekBar.SetBounds(sbX, (h - _seekBar.Height) / 2, sbW, _seekBar.Height);
            _controlBar.Invalidate();
        }

        // --- LAYOUT 2: MODERN SIDEBAR (brand title bar + playlist sidebar + hero spectrum + two-line rows + dock) ---
        private void BuildModernSidebarLayout()
        {
            BuildHeaderBase(true);

            _bottomDock = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = S(96),
                BackColor = UiPalette.BgDock,
            };
            BorderLine(_bottomDock, true, false, false);

            _nowTitle.AutoSize = false;
            _nowTitle.Font = new Font("Segoe UI Semibold", 10f);
            _nowTitle.ForeColor = UiPalette.TextHeading;
            _nowTitle.BackColor = UiPalette.BgDock;
            _nowTitle.AutoEllipsis = true;
            _nowTitle.UseMnemonic = false;
            _nowTitle.TextAlign = ContentAlignment.BottomLeft;

            _nowSub.AutoSize = false;
            _nowSub.Font = new Font("Segoe UI", 8.5f);
            _nowSub.ForeColor = UiPalette.TextMuted;
            _nowSub.BackColor = UiPalette.BgDock;
            _nowSub.AutoEllipsis = true;
            _nowSub.UseMnemonic = false;
            _nowSub.TextAlign = ContentAlignment.TopLeft;

            foreach (var t in new[] { _timeLeft, _timeRight })
            {
                t.AutoSize = false;
                t.ForeColor = UiPalette.TextMuted;
                t.BackColor = UiPalette.BgDock;
                t.Font = new Font("Segoe UI", 8f);
            }
            _timeLeft.TextAlign = ContentAlignment.MiddleRight;
            _timeRight.TextAlign = ContentAlignment.MiddleLeft;

            _modOrderBtn = MakeIconBtn(Glyph.InOrder, "Playback order", () => CyclePlaybackOrder());
            _modOrderBtn.Size = new Size(S(34), S(34));
            _modOrderBtn.GlyphScale = 0.48f;
            _modPrevBtn = MakeIconBtn(Glyph.Prev, "Previous (Ctrl+Left)", () => PlayPrevious());
            _modNextBtn = MakeIconBtn(Glyph.Next, "Next (Ctrl+Right)", () => PlayNext(false));
            _modStopBtn = MakeIconBtn(Glyph.Stop, "Stop", () => StopPlayback());
            _modStopBtn.GlyphScale = 0.42f;

            _modernPlayBtn.BackColor = UiPalette.BgDock;
            _seekBar.Dock = DockStyle.None;
            _seekBar.BackColor = UiPalette.BgDock;
            _rgPillBtn.Height = S(26);
            _rgPillBtn.Font = new Font("Segoe UI Semibold", 8f);

            _volIcon.Size = new Size(S(26), S(26));
            _volIcon.Interactive = true;
            _volIcon.Cursor = Cursors.Hand;
            _volIcon.GlyphScale = 0.62f;

            _volumeCtrl.BackColor = UiPalette.BgDock;
            _volumeCtrl.Height = S(24);
            _volPct.AutoSize = false;
            _volPct.ForeColor = UiPalette.TextSecondary;
            _volPct.BackColor = UiPalette.BgDock;
            _volPct.Font = new Font("Segoe UI", 8f);
            _volPct.TextAlign = ContentAlignment.MiddleRight;

            _bottomDock.Controls.AddRange(new Control[]
            {
                _nowArt, _nowTitle, _nowSub,
                _modStopBtn, _modPrevBtn, _modernPlayBtn, _modNextBtn, _modOrderBtn,
                _timeLeft, _seekBar, _timeRight,
                _rgPillBtn, _volIcon, _volumeCtrl, _volPct,
            });
            _bottomDock.Resize += (s, e) => LayoutModernDock();
            _shellContainers.Add(_bottomDock);

            // Left sidebar
            var sidebar = new Panel { Dock = DockStyle.Left, Width = S(244), BackColor = UiPalette.BgSidebar };
            BorderLine(sidebar, false, false, true);
            var sideHeader = new Panel { Dock = DockStyle.Top, Height = S(46), BackColor = UiPalette.BgSidebar };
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
                plTitle.SetBounds(S(20), S(12), S(120), S(24));
                newPlBtn.Location = new Point(sideHeader.Width - newPlBtn.Width - S(12), S(9));
            };

            _modernTrackCard.Dock = DockStyle.Bottom;
            _modernTrackCard.Height = S(228);

            _sidebarList.Dock = DockStyle.Fill;
            _sidebarList.FlowDirection = FlowDirection.TopDown;
            _sidebarList.WrapContents = false;
            _sidebarList.AutoScroll = true;
            _sidebarList.BackColor = UiPalette.BgSidebar;
            _sidebarList.Padding = new Padding(S(10), 0, S(10), S(6));
            _sidebarList.Resize += (s, e) => FitSidebarRows();

            sidebar.Controls.Add(_sidebarList);
            sidebar.Controls.Add(sideHeader);
            sidebar.Controls.Add(_modernTrackCard);
            _shellContainers.Add(sidebar);

            // Main area: hero header (w/ spectrum on right) + roomy two-line virtual table
            var mainArea = new Panel { Dock = DockStyle.Fill, BackColor = UiPalette.BgWindow };
            _hero.Dock = DockStyle.Top;
            _hero.Height = S(120);
            _spectrum.Dock = DockStyle.Right;
            _spectrum.BackColor = Color.Transparent;
            _spectrum.ShowGrid = false;
            _spectrum.Visible = _specVisible;
            _statusBanner.AutoSize = false;
            _statusBanner.BackColor = Color.Transparent;
            _statusBanner.ForeColor = UiPalette.AccentBright;
            _statusBanner.Font = new Font("Segoe UI", 8.5f);
            _statusBanner.AutoEllipsis = true;
            _statusBanner.UseMnemonic = false;
            _statusBanner.TextAlign = ContentAlignment.MiddleLeft;
            _hero.Controls.Add(_spectrum);
            _hero.Controls.Add(_statusBanner);
            _hero.Resize += (s, e) => LayoutHero();

            _playlistView.Dock = DockStyle.Fill;
            _playlistView.CompactMode = false;
            mainArea.Controls.Add(_playlistView);
            mainArea.Controls.Add(_hero);
            _shellContainers.Add(mainArea);

            Controls.Add(mainArea);
            Controls.Add(sidebar);
            Controls.Add(_bottomDock);
            Controls.Add(_header);

            LayoutHero();
            LayoutModernDock();
            LayoutHeader();
        }

        private void LayoutHero()
        {
            if (_hero == null || _settings.Layout != UiLayout.ModernSidebar) return;
            int w = _hero.ClientSize.Width;
            _spectrum.Width = Math.Max(S(200), (int)(w * 0.45));
            int textRight = _spectrum.Visible ? w - _spectrum.Width - S(8) : w - S(16);
            _hero.TextRight = textRight;
            _statusBanner.SetBounds(S(24), S(95), Math.Max(S(40), textRight - S(24)), S(20));
            _hero.Invalidate();
        }

        private void LayoutModernDock()
        {
            if (_bottomDock == null || _modernPlayBtn == null) return;
            int w = _bottomDock.ClientSize.Width;
            int h = _bottomDock.ClientSize.Height;
            if (w <= 0 || h <= 0) return;

            bool compact = w < S(1040);
            int volBarW = compact ? S(128) : Math.Max(S(150), Math.Min(S(210), (int)(w * 0.18)));
            int rx = w - S(14);
            _volPct.Visible = !compact;
            if (!compact)
            {
                _volPct.SetBounds(rx - S(34), (h - S(20)) / 2, S(34), S(20));
                rx -= S(34) + S(4);
            }
            _volumeCtrl.SetBounds(rx - volBarW, (h - _volumeCtrl.Height) / 2, volBarW, _volumeCtrl.Height);
            rx = _volumeCtrl.Left - S(2);
            _volIcon.Location = new Point(rx - _volIcon.Width, (h - _volIcon.Height) / 2);
            rx = _volIcon.Left - S(10);
            _rgPillBtn.Location = new Point(rx - _rgPillBtn.Width, (h - _rgPillBtn.Height) / 2);
            int rightW = w - _rgPillBtn.Left;

            int gap = S(6);
            int transportW = _modStopBtn.Width + _modPrevBtn.Width + _modernPlayBtn.Width + _modNextBtn.Width + _modOrderBtn.Width + gap * 4;
            int maxCenterW = Math.Max(transportW + S(8), w - 2 * (rightW + S(14)));
            int centerW = Math.Min(S(560), maxCenterW);
            int midX = w / 2;
            // Clamp midX so transport buttons NEVER overlap the ReplayGain pill on narrow windows
            int maxMid = _rgPillBtn.Left - S(14) - transportW / 2;
            if (midX > maxMid) midX = maxMid;
            int centerX = midX - centerW / 2;

            int rowY = S(8);
            int by = rowY + (_modernPlayBtn.Height - _modPrevBtn.Height) / 2;
            _modernPlayBtn.Location = new Point(midX - _modernPlayBtn.Width / 2, rowY);
            _modPrevBtn.Location = new Point(_modernPlayBtn.Left - gap - _modPrevBtn.Width, by);
            _modNextBtn.Location = new Point(_modernPlayBtn.Right + gap, by);
            _modStopBtn.Location = new Point(_modPrevBtn.Left - gap - _modStopBtn.Width, by);
            _modOrderBtn.Location = new Point(_modNextBtn.Right + gap, by);

            int seekY = rowY + _modernPlayBtn.Height + S(4);
            int timeW = S(40);
            int seekRightEdge = Math.Min(centerX + centerW, _rgPillBtn.Left - S(14));
            int actualCenterW = Math.Max(S(140), seekRightEdge - centerX);
            _timeLeft.SetBounds(centerX, seekY, timeW, S(18));
            _timeRight.SetBounds(centerX + actualCenterW - timeW, seekY, timeW, S(18));
            _seekBar.SetBounds(centerX + timeW + S(2), seekY, Math.Max(S(40), actualCenterW - timeW * 2 - S(4)), _seekBar.Height);

            int art = S(56);
            _nowArt.SetBounds(S(14), (h - art) / 2, art, art);
            int textX = _nowArt.Right + S(12);
            int textW = Math.Max(S(40), Math.Min(centerX, _modStopBtn.Left) - S(12) - textX);
            _nowTitle.SetBounds(textX, h / 2 - S(22), textW, S(22));
            _nowSub.SetBounds(textX, h / 2 + S(1), textW, S(20));
        }

        private void FitSidebarRows()
        {
            if (_sidebarList == null) return;
            int w = Math.Max(S(60), _sidebarList.ClientSize.Width - _sidebarList.Padding.Horizontal);
            foreach (Control c in _sidebarList.Controls) c.Width = w;
        }

        private void LayoutHeader()
        {
            if (_header == null || _brand == null || _menu == null || _captionPanel == null) return;
            if (_wantBrandText)
            {
                bool showText = _header.ClientSize.Width >= S(980);
                int targetBrandW = showText ? S(176) : S(40);
                if (_brand.Width != targetBrandW)
                {
                    _brand.Width = targetBrandW;
                    _brand.Invalidate();
                }
            }
            int fixedW = _brand.Width + _menu.Width + _captionPanel.Width;
            int free = _header.ClientSize.Width - fixedW;
            _searchWrap.Visible = free >= S(140);
            if (_searchWrap.Visible) _searchWrap.Width = Math.Max(S(130), Math.Min(S(240), free - S(12)));
            _header.Invalidate();
        }

        private void ApplySplittersIfFoobar()
        {
            if (_mainSplit == null || _topSplit == null || _settings.Layout != UiLayout.FoobarDense) return;
            try
            {
                int top = _settings.SplitterTopDistance > 0 ? _settings.SplitterTopDistance : S(210);
                _mainSplit.SplitterDistance = Math.Max(S(90), Math.Min(_mainSplit.Height - S(150), top));
                int mid = _settings.SplitterMidDistance > 0 ? _settings.SplitterMidDistance : _topSplit.Width - S(440);
                _topSplit.SplitterDistance = Math.Max(S(160), Math.Min(_topSplit.Width - S(200), mid));
            }
            catch { }
            _splitterPending = false;
        }

        private void PaintHeaderTitle(object sender, PaintEventArgs e)
        {
            if (string.IsNullOrEmpty(_headerTitle) || _menu == null || _settings.Layout != UiLayout.FoobarDense) return;
            int left = _menu.Right + S(14);
            int right = (_searchWrap.Visible ? _searchWrap.Left : _captionPanel.Left) - S(14);
            if (right - left < S(60)) return;
            TextRenderer.DrawText(e.Graphics, _headerTitle, _headerTitleFont, new Rectangle(left, 0, right - left, _header.Height - 1),
                UiPalette.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }

        private void BuildOrderMenu()
        {
            _orderMenu.Renderer = _menuRenderer;
            foreach (PlaybackOrder o in Enum.GetValues(typeof(PlaybackOrder)))
            {
                var order = o;
                var item = new ToolStripMenuItem(AppStore.OrderLabel(order)) { Tag = order };
                item.Click += (s, e) => SetPlaybackOrder(order);
                _orderMenu.Items.Add(item);
            }
            _orderMenu.Opening += (s, e) =>
            {
                foreach (ToolStripMenuItem it in _orderMenu.Items)
                    it.Checked = (PlaybackOrder)it.Tag == _settings.Order;
            };
        }

        private ToolStripItem[] BuildMenuItems()
        {
            var mFile = new ToolStripMenuItem("File");
            mFile.DropDownItems.Add("Add Files...  (Ctrl+O)", null, (s, e) => PromptAddFiles());
            mFile.DropDownItems.Add("Add Folder...  (Ctrl+D)", null, (s, e) => PromptAddFolder());
            mFile.DropDownItems.Add(new ToolStripSeparator());
            mFile.DropDownItems.Add("New Playlist", null, (s, e) => CreateNewPlaylist());
            mFile.DropDownItems.Add("Import Playlist (.m3u / .m3u8)...", null, (s, e) => ImportM3uPlaylist());
            mFile.DropDownItems.Add("Export Playlist (.m3u8)...", null, (s, e) => ExportM3uPlaylist());
            mFile.DropDownItems.Add(new ToolStripSeparator());
            mFile.DropDownItems.Add("Exit", null, (s, e) => Close());

            var mEdit = new ToolStripMenuItem("Edit");
            mEdit.DropDownItems.Add("Select All  (Ctrl+A)", null, (s, e) => _playlistView.SelectAll());
            mEdit.DropDownItems.Add("Shuffle Playlist", null, (s, e) => ShufflePlaylistAction(false));
            mEdit.DropDownItems.Add("Search Library  (Ctrl+F)", null, (s, e) => FocusSearchBox());
            mEdit.DropDownItems.Add(new ToolStripSeparator());
            mEdit.DropDownItems.Add("Remove Selected from Playlist  (Del)", null, (s, e) => RemoveSelectedFromPlaylist());
            mEdit.DropDownItems.Add("Clear Current Playlist", null, (s, e) => ClearCurrentPlaylist());

            var mView = new ToolStripMenuItem("View");
            var toggleSpec = new ToolStripMenuItem("Show Spectrum Visualizer") { Checked = _specVisible, CheckOnClick = true };
            toggleSpec.CheckedChanged += (s, e) =>
            {
                _specVisible = toggleSpec.Checked;
                if (_mainSplit != null) _mainSplit.Panel1Collapsed = !_specVisible;
                else { _spectrum.Visible = _specVisible; LayoutHero(); }
            };
            mView.DropDownItems.Add(toggleSpec);
            mView.DropDownItems.Add(new ToolStripSeparator());
            var layoutSub = new ToolStripMenuItem("Layout");
            var miFoobar = new ToolStripMenuItem("Foobar Dense") { Checked = _settings.Layout == UiLayout.FoobarDense };
            var miModern = new ToolStripMenuItem("Modern Sidebar") { Checked = _settings.Layout == UiLayout.ModernSidebar };
            miFoobar.Click += (s, e) => ApplyLayout(UiLayout.FoobarDense, true);
            miModern.Click += (s, e) => ApplyLayout(UiLayout.ModernSidebar, true);
            layoutSub.DropDownItems.Add(miFoobar);
            layoutSub.DropDownItems.Add(miModern);
            layoutSub.DropDownOpening += (s, e) =>
            {
                miFoobar.Checked = _settings.Layout == UiLayout.FoobarDense;
                miModern.Checked = _settings.Layout == UiLayout.ModernSidebar;
            };
            mView.DropDownItems.Add(layoutSub);

            var mPlayback = new ToolStripMenuItem("Playback");
            mPlayback.DropDownItems.Add("Play / Pause  (Space)", null, (s, e) => { if (_engine.IsActive) TogglePause(); else PlayOrResume(); });
            mPlayback.DropDownItems.Add("Stop", null, (s, e) => StopPlayback());
            mPlayback.DropDownItems.Add("Previous  (Ctrl+Left)", null, (s, e) => PlayPrevious());
            mPlayback.DropDownItems.Add("Next  (Ctrl+Right)", null, (s, e) => PlayNext(false));
            mPlayback.DropDownItems.Add(new ToolStripSeparator());
            mPlayback.DropDownItems.Add("ReplayGain Settings & Scanner...", null, (s, e) => OpenReplayGainDialog());

            var mLibrary = new ToolStripMenuItem("Library");
            mLibrary.DropDownItems.Add("Refresh Tags & ReplayGain", null, (s, e) => RefreshTagsForCurrentPlaylist());
            mLibrary.DropDownItems.Add("Scan Missing ReplayGain (ffmpeg)", null, (s, e) => StartReplayGainScan(false));
            mLibrary.DropDownItems.Add("Rescan All ReplayGain", null, (s, e) => StartReplayGainScan(true));

            var mOptions = new ToolStripMenuItem("Options");
            mOptions.DropDownItems.Add("Options & Global Hotkeys...", null, (s, e) => OpenOptionsDialog());
            mOptions.DropDownItems.Add(new ToolStripSeparator());
            var optLayoutSub = new ToolStripMenuItem("UI Design");
            var oFoobar = new ToolStripMenuItem("Foobar Dense") { Checked = _settings.Layout == UiLayout.FoobarDense };
            var oModern = new ToolStripMenuItem("Modern Sidebar") { Checked = _settings.Layout == UiLayout.ModernSidebar };
            oFoobar.Click += (s, e) => ApplyLayout(UiLayout.FoobarDense, true);
            oModern.Click += (s, e) => ApplyLayout(UiLayout.ModernSidebar, true);
            optLayoutSub.DropDownItems.Add(oFoobar);
            optLayoutSub.DropDownItems.Add(oModern);
            optLayoutSub.DropDownOpening += (s, e) =>
            {
                oFoobar.Checked = _settings.Layout == UiLayout.FoobarDense;
                oModern.Checked = _settings.Layout == UiLayout.ModernSidebar;
            };
            mOptions.DropDownItems.Add(optLayoutSub);

            var hkToggle = new ToolStripMenuItem("Enable Global Hotkeys") { Checked = _settings.GlobalHotkeysEnabled };
            hkToggle.Click += (s, e) =>
            {
                _settings.GlobalHotkeysEnabled = !_settings.GlobalHotkeysEnabled;
                hkToggle.Checked = _settings.GlobalHotkeysEnabled;
                _hotkeys.Configure(_settings.Hotkeys, _settings.GlobalHotkeysEnabled);
                AppStore.SaveSettings(_settings);
                _statusBanner.Text = _settings.GlobalHotkeysEnabled ? "Global hotkeys enabled." : "Global hotkeys paused.";
            };
            mOptions.DropDownOpening += (s, e) => hkToggle.Checked = _settings.GlobalHotkeysEnabled;
            mOptions.DropDownItems.Add(hkToggle);
            mOptions.DropDownItems.Add(new ToolStripSeparator());
            mOptions.DropDownItems.Add("ReplayGain Settings...", null, (s, e) => OpenReplayGainDialog());

            var mHelp = new ToolStripMenuItem("Help");
            mHelp.DropDownItems.Add("Check for updates...", null, (s, e) => CheckForUpdatesManual());
            mHelp.DropDownItems.Add("About " + App.Name, null, (s, e) =>
            {
                MessageBox.Show(
                    this,
                    App.Name + " v" + App.Version + "\n\nNative dark Windows music player with ReplayGain 2.0 DSP, switchable layouts, global keyboard/mouse hotkeys, and real-time FFT visualizer.",
                    "About " + App.Name,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            });

            return new ToolStripItem[] { mFile, mEdit, mView, mPlayback, mLibrary, mOptions, mHelp };
        }

        private void BuildTrackContextMenu()
        {
            _trackMenu.Renderer = _menuRenderer;
            _trackMenu.AutoSize = true;
            _trackMenu.Font = new Font("Segoe UI", 9f);

            _miPlay = new ToolStripMenuItem("Play", null, (s, e) =>
            {
                if (_playlistView.SelectedIndex >= 0) PlayVisibleIndex(_playlistView.SelectedIndex);
            });
            _miScanRg = new ToolStripMenuItem("Scan ReplayGain for Track", null, (s, e) => ScanSelectedTracksRg());
            _miOpenFolder = new ToolStripMenuItem("Open Containing Folder", null, (s, e) =>
            {
                var tr = _playlistView.SelectedTrack;
                if (tr != null && File.Exists(tr.FilePath))
                {
                    try { Process.Start("explorer.exe", "/select,\"" + tr.FilePath + "\""); } catch { }
                }
            });
            var miSelectAll = new ToolStripMenuItem("Select All  (Ctrl+A)", null, (s, e) => _playlistView.SelectAll());
            _miShuffleSel = new ToolStripMenuItem("Shuffle Selected", null, (s, e) => ShufflePlaylistAction(true));
            _miShuffleAll = new ToolStripMenuItem("Shuffle Playlist", null, (s, e) => ShufflePlaylistAction(false));
            _miRemoveSel = new ToolStripMenuItem("Remove from Playlist", null, (s, e) => RemoveSelectedFromPlaylist());
            _miDeleteBin = new ToolStripMenuItem("Delete File to Recycle Bin...", null, (s, e) => DeleteSelectedToRecycleBin());

            _trackMenu.Items.AddRange(new ToolStripItem[]
            {
                _miPlay,
                _miScanRg,
                _miOpenFolder,
                new ToolStripSeparator(),
                miSelectAll,
                _miShuffleSel,
                _miShuffleAll,
                new ToolStripSeparator(),
                _miRemoveSel,
                _miDeleteBin,
            });

            _trackMenu.Opening += (s, e) =>
            {
                int selCount = _playlistView.SelectedCount;
                _miPlay.Enabled = selCount >= 1;
                _miScanRg.Text = selCount > 1 ? ("Scan ReplayGain for " + selCount + " Tracks") : "Scan ReplayGain for Track";
                _miScanRg.Enabled = selCount >= 1 && !_scanRunning;
                _miOpenFolder.Enabled = selCount == 1;
                _miShuffleSel.Text = selCount > 1 ? ("Shuffle Selected (" + selCount + ")") : "Shuffle Selected";
                _miShuffleSel.Enabled = selCount >= 2;
                _miShuffleAll.Enabled = _visibleTracks.Count >= 2;
                _miRemoveSel.Text = selCount > 1 ? ("Remove " + selCount + " Tracks from Playlist") : "Remove from Playlist";
                _miRemoveSel.Enabled = selCount >= 1;
                _miDeleteBin.Enabled = selCount == 1;
            };
        }

        private void WireSharedEvents()
        {
            _orderBtn.Click += (s, e) => _orderMenu.Show(_orderBtn, new Point(0, _orderBtn.Height + S(2)));
            _rgPillBtn.Click += (s, e) => OpenReplayGainDialog();
            _rgPillBtn.SizeChanged += (s, e) => { if (_bottomDock != null) LayoutModernDock(); };
            _orderBtn.SizeChanged += (s, e) => { if (_controlBar != null) LayoutFoobarControlBar(); };
            _modernPlayBtn.Click += (s, e) => { if (_engine.IsActive) TogglePause(); else PlayOrResume(); };

            _volIcon.Click += (s, e) => ToggleMute();
            _volumeCtrl.VolumeChanged += v =>
            {
                _isMuted = v <= 0.0005f;
                if (v > 0.01f) _preMuteVolume = v;
                _settings.Volume = v;
                UpdateVolumeUi();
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
                var tr = _playlistView.SelectedTrack ?? _playingTrack;
                _propertiesView.SetTrack(tr);
                _modernTrackCard.SetTrack(tr);
            };
            _playlistView.RemoveRequested += idx => RemoveSelectedFromPlaylist();
            _playlistView.FilesDropped += paths => AddPathsToCurrentPlaylist(paths);
            _playlistView.TrackContextMenuRequested += (idx, pt) => _trackMenu.Show(_playlistView, pt);
            _playlistView.TracksReordered += OnPlaylistReordered;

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

            _tabs.TabSelected += idx =>
            {
                if (idx == _activePlaylistIdx) return;
                _activePlaylistIdx = idx;
                _settings.ActivePlaylistIndex = idx;
                RefreshPlaylistLists();
                RefreshPlaylistView();
            };
            _tabs.TabMenuRequested += (idx, pt) => ShowPlaylistMenu(idx, _tabs, pt);
            _tabs.NewRequested += () => CreateNewPlaylist();

            _engine.TrackEnded += () =>
            {
                if (IsDisposed || !IsHandleCreated) return;
                try { BeginInvoke(new Action(() => PlayNext(true))); } catch { }
            };

            KeyDown += OnWindowKeyDown;
            FormClosing += OnFormClosing;
        }

        private void OnPlaylistReordered()
        {
            if (_playingTrack != null && _playingPlaylistIdx == _activePlaylistIdx)
            {
                int idx = ActivePlaylist.Tracks.IndexOf(_playingTrack);
                if (idx >= 0) _playingTrackIdx = idx;
            }
            AppStore.SavePlaylists(_playlists);
            _statusBanner.Text = "Playlist order updated.";
        }

        private void ShufflePlaylistAction(bool selectedOnly)
        {
            bool changed = selectedOnly
                ? _playlistView.ShuffleSelected(_rng)
                : _playlistView.ShuffleAll(_rng);
            if (changed)
            {
                _statusBanner.Text = selectedOnly
                    ? "Shuffled " + _playlistView.SelectedCount + " selected tracks."
                    : "Shuffled playlist.";
            }
        }

        private void HandleGlobalAction(string actionId)
        {
            switch (actionId)
            {
                case "PlayPause":
                    if (_engine.IsActive) TogglePause(); else PlayOrResume();
                    break;
                case "Stop": StopPlayback(); break;
                case "Prev": PlayPrevious(); break;
                case "Next": PlayNext(false); break;
                case "VolUp": AdjustVolume(+0.05f); break;
                case "VolDown": AdjustVolume(-0.05f); break;
                case "Mute": ToggleMute(); break;
                case "SeekBack": SeekRelative(-5000); break;
                case "SeekForward": SeekRelative(+5000); break;
                case "CycleOrder": CyclePlaybackOrder(); break;
            }
        }

        private void AdjustVolume(float delta)
        {
            float next = Math.Max(0f, Math.Min(1f, _settings.Volume + delta));
            _isMuted = next <= 0.0005f;
            if (next > 0.01f) _preMuteVolume = next;
            _settings.Volume = next;
            _volumeCtrl.Value = next;
            UpdateVolumeUi();
            UpdateGainAndStatus();
        }

        private void ToggleMute()
        {
            if (_isMuted || _settings.Volume <= 0.0005f)
            {
                float restore = _preMuteVolume > 0.01f ? _preMuteVolume : 0.7f;
                _isMuted = false;
                _settings.Volume = restore;
                _volumeCtrl.Value = restore;
            }
            else
            {
                _preMuteVolume = _settings.Volume;
                _isMuted = true;
                _settings.Volume = 0f;
                _volumeCtrl.Value = 0f;
            }
            UpdateVolumeUi();
            UpdateGainAndStatus();
        }

        private void SeekRelative(long deltaMs)
        {
            if (_playingTrack == null || !_engine.IsActive) return;
            long target = _engine.PositionMs + deltaMs;
            if (target < 0) target = 0;
            if (_playingTrack.DurationMs > 0 && target > _playingTrack.DurationMs)
                target = _playingTrack.DurationMs;
            try { _engine.Play(_playingTrack.FilePath, target); UpdateTransportUi(); } catch { }
        }

        private void UpdateVolumeUi()
        {
            float v = _settings.Volume;
            int pct = (int)Math.Round(v * 100);
            _volPct.Text = pct + "%";
            _volTip.SetToolTip(_volumeCtrl, "Volume " + pct + "%");
            _volIcon.Glyph = v <= 0.001f ? Glyph.VolumeOff : (v < 0.5f ? Glyph.VolumeLow : Glyph.VolumeHigh);
        }

        private void OpenOptionsDialog()
        {
            var prevLayout = _settings.Layout;
            using (var dlg = new OptionsDialog(_settings, _hotkeys, () =>
            {
                _spectrum.BarCount = _settings.SpectrumBarCount;
                _hotkeys.Configure(_settings.Hotkeys, _settings.GlobalHotkeysEnabled);
                AppStore.SaveSettings(_settings);
                if (_settings.Layout != prevLayout) ApplyLayout(_settings.Layout, false);
                _statusBanner.Text = "Options saved.";
            }))
            {
                dlg.ShowDialog(this);
            }
        }

        private void OnWindowKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.F) { FocusSearchBox(); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.O) { PromptAddFiles(); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.D) { PromptAddFolder(); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.A && !_searchBox.Focused) { _playlistView.SelectAll(); e.Handled = true; }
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
            if (_splitterPending && _settings.Layout == UiLayout.FoobarDense) ApplySplittersIfFoobar();

            bool specOn = _settings.Layout == UiLayout.FoobarDense
                ? (_mainSplit != null && !_mainSplit.Panel1Collapsed)
                : _spectrum.Visible;
            if (specOn) _spectrum.UpdateFromEngine(_engine);

            if (_playingTrack != null && _engine.IsActive)
            {
                long pos = _engine.PositionMs;
                long dur = _playingTrack.DurationMs;
                if (dur > 0 && pos > dur) pos = dur;
                _seekBar.SetProgress(pos, dur);
                _timeLeft.Text = AppStore.FormatDuration(pos);
                _timeRight.Text = AppStore.FormatDuration(dur);
            }
            UpdateStatusTech();
        }

        private Playlist ActivePlaylist
        {
            get { return _playlists[Math.Max(0, Math.Min(_playlists.Count - 1, _activePlaylistIdx))]; }
        }

        private void RefreshPlaylistLists()
        {
            _tabs.SetTabs(_playlists.Select(p => p.Name).ToList(), _activePlaylistIdx);

            if (_sidebarList != null)
            {
                _sidebarList.SuspendLayout();
                _sidebarList.Controls.Clear();
                for (int i = 0; i < _playlists.Count; i++)
                {
                    int idx = i;
                    var pl = _playlists[i];
                    var row = new SidebarItem
                    {
                        Text = pl.Name,
                        Count = pl.Tracks.Count,
                        Selected = (i == _activePlaylistIdx),
                        Margin = new Padding(0, 0, 0, S(2)),
                    };
                    row.Click += (s, e) =>
                    {
                        if (idx == _activePlaylistIdx) return;
                        _activePlaylistIdx = idx;
                        _settings.ActivePlaylistIndex = idx;
                        RefreshPlaylistLists();
                        RefreshPlaylistView();
                    };
                    row.MouseUp += (s, e) =>
                    {
                        if (e.Button == MouseButtons.Right) ShowPlaylistMenu(idx, row, e.Location);
                    };
                    _sidebarList.Controls.Add(row);
                }
                _sidebarList.ResumeLayout();
                FitSidebarRows();
            }

            UpdateStatusCount();
        }

        private void ShowPlaylistMenu(int playlistIdx, Control anchor, Point pt)
        {
            var menu = new ContextMenuStrip { Renderer = _menuRenderer };
            menu.Items.Add("Rename Playlist...", null, (s, e) => RenamePlaylist(playlistIdx));
            menu.Items.Add("Shuffle Playlist", null, (s, e) =>
            {
                _activePlaylistIdx = playlistIdx;
                RefreshPlaylistLists();
                RefreshPlaylistView();
                ShufflePlaylistAction(false);
            });
            if (_playlists.Count > 1)
            {
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("Delete Playlist", null, (s, e) =>
                {
                    _playlists.RemoveAt(playlistIdx);
                    if (_activePlaylistIdx >= _playlists.Count) _activePlaylistIdx = _playlists.Count - 1;
                    RefreshPlaylistLists();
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
            RefreshPlaylistLists();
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
                dlg.HandleCreated += (s, e) => Theme.Current.ApplyTitleBar(dlg.Handle);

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
                    RefreshPlaylistLists();
                    AppStore.SavePlaylists(_playlists);
                }
            }
        }

        private void RefreshPlaylistView()
        {
            var src = ActivePlaylist.Tracks;
            bool filtered = !string.IsNullOrWhiteSpace(_searchQuery);
            if (!filtered)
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

            _playlistView.AllowReorder = !filtered;
            _playlistView.SetTracks(_visibleTracks, _playingTrack != null ? _playingTrack.Id : null);
            var sel = _playlistView.SelectedTrack ?? _playingTrack ?? (_visibleTracks.Count > 0 ? _visibleTracks[0] : null);
            _propertiesView.SetTrack(sel);
            _modernTrackCard.SetTrack(sel);
            UpdateStatusCount();
        }

        private void CyclePlaybackOrder()
        {
            int next = ((int)_settings.Order + 1) % Enum.GetValues(typeof(PlaybackOrder)).Length;
            SetPlaybackOrder((PlaybackOrder)next);
        }

        private void SetPlaybackOrder(PlaybackOrder order)
        {
            _settings.Order = order;
            UpdateOrderButtonText();
            UpdateGainAndStatus();
            AppStore.SaveSettings(_settings);
        }

        private void UpdateOrderButtonText()
        {
            _orderBtn.Text = "Order: " + AppStore.OrderLabel(_settings.Order) + "  \u25BE";
            _orderBtn.ForeColor = _settings.Order == PlaybackOrder.Default ? UiPalette.TextPrimary : UiPalette.AccentBright;

            if (_modOrderBtn != null)
            {
                switch (_settings.Order)
                {
                    case PlaybackOrder.RepeatPlaylist: _modOrderBtn.Glyph = Glyph.Repeat; break;
                    case PlaybackOrder.RepeatTrack: _modOrderBtn.Glyph = Glyph.RepeatOne; break;
                    case PlaybackOrder.Random: _modOrderBtn.Glyph = Glyph.Random; break;
                    case PlaybackOrder.ShuffleTracks: _modOrderBtn.Glyph = Glyph.Shuffle; break;
                    case PlaybackOrder.ShuffleAlbums: _modOrderBtn.Glyph = Glyph.ShuffleAlbums; break;
                    default: _modOrderBtn.Glyph = Glyph.InOrder; break;
                }
                _modOrderBtn.Active = _settings.Order != PlaybackOrder.Default;
                _modOrderBtn.ToolTipText = "Order: " + AppStore.OrderLabel(_settings.Order);
            }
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
            if (_fbPlayBtn != null) _fbPlayBtn.Active = active && !paused;
            if (_fbPauseBtn != null) _fbPauseBtn.Active = paused;
            _modernPlayBtn.IsPlaying = active && !paused;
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
                _statusTech.Width = TextRenderer.MeasureText(_statusTech.Text, _statusTech.Font).Width + S(24);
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
            _statusCount.Width = TextRenderer.MeasureText(_statusCount.Text, _statusCount.Font).Width + S(24);

            _hero.Title = pl.Name;
            _hero.Subtitle = stats.Replace("|", "\u00B7");
        }

        private static string FormatLongDuration(long ms)
        {
            var ts = TimeSpan.FromMilliseconds(ms);
            long hours = (long)ts.TotalHours;
            return hours > 0
                ? string.Format("{0}:{1:00}:{2:00}", hours, ts.Minutes, ts.Seconds)
                : string.Format("{0}:{1:00}", ts.Minutes, ts.Seconds);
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
                _propertiesView.SetTrack(_playingTrack);
                _modernTrackCard.SetTrack(_playingTrack);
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
                _nowArt.SetTrack(null);
                _nowTitle.Text = "Ready to play";
                _nowSub.Text = "Add music or drop files anywhere";
                Text = App.Name;
                return;
            }
            string prefix = string.IsNullOrWhiteSpace(tr.Artist) ? tr.DisplayTitle : (tr.Artist + " - " + tr.DisplayTitle);
            _headerTitle = prefix;
            if (_header != null) _header.Invalidate();
            _nowArt.SetTrack(tr);
            _nowTitle.Text = tr.DisplayTitle;
            var subParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(tr.Artist)) subParts.Add(tr.Artist);
            if (!string.IsNullOrWhiteSpace(tr.Codec)) subParts.Add(tr.Codec);
            if (tr.BitrateKbps > 0) subParts.Add(tr.BitrateKbps + " kbps");
            _nowSub.Text = subParts.Count > 0 ? string.Join(" \u2022 ", subParts) : tr.FilePath;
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
            _timeLeft.Text = "0:00";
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
            RunRgScanTargets(targets);
        }

        private void ScanSelectedTracksRg()
        {
            if (_scanRunning) return;
            var targets = _playlistView.GetSelectedTracks();
            if (targets.Count == 0) return;
            RunRgScanTargets(targets);
        }

        private void RunRgScanTargets(List<Track> targets)
        {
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
                    var sel = _playlistView.SelectedTrack ?? _playingTrack;
                    _propertiesView.SetTrack(sel);
                    _modernTrackCard.SetTrack(sel);
                    _statusBanner.Text = string.Format("ReplayGain scan done ({0} tracks).", done);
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
                    RefreshPlaylistLists();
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
            var sel = _playlistView.GetSelectedTracks();
            if (sel.Count == 0) return;
            var removeSet = new HashSet<Track>(sel);
            ActivePlaylist.Tracks.RemoveAll(t => removeSet.Contains(t));
            AppStore.SavePlaylists(_playlists);
            RefreshPlaylistLists();
            RefreshPlaylistView();
            _statusBanner.Text = sel.Count == 1 ? "Removed 1 track." : ("Removed " + sel.Count + " tracks.");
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
            RefreshPlaylistLists();
            RefreshPlaylistView();
            _statusBanner.Text = "Moved to Recycle Bin: " + tr.DisplayTitle;
        }

        private void ClearCurrentPlaylist()
        {
            if (ActivePlaylist.Tracks.Count == 0) return;
            ActivePlaylist.Tracks.Clear();
            AppStore.SavePlaylists(_playlists);
            RefreshPlaylistLists();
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
            _hotkeys.Dispose();
            _engine.Stop();

            if (WindowState == FormWindowState.Normal)
            {
                _settings.WindowWidth = Width;
                _settings.WindowHeight = Height;
            }
            if (_mainSplit != null && !_mainSplit.IsDisposed)
            {
                try
                {
                    _settings.SplitterTopDistance = _mainSplit.SplitterDistance;
                    _settings.SplitterMidDistance = _topSplit.SplitterDistance;
                }
                catch { }
            }
            AppStore.SaveSettings(_settings);
            AppStore.SavePlaylists(_playlists);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _uiTimer.Dispose();
                _hotkeys.Dispose();
                _engine.Dispose();
                _trackMenu.Dispose();
                _orderMenu.Dispose();
                _volTip.Dispose();
                _headerTitleFont.Dispose();
                _brandFont.Dispose();
                if (_brandBmp != null) _brandBmp.Dispose();

                // Dispose shared controls cleanly
                _spectrum.Dispose();
                _volumeCtrl.Dispose();
                _seekBar.Dispose();
                _propertiesView.Dispose();
                _modernTrackCard.Dispose();
                _playlistView.Dispose();
                _tabs.Dispose();
                _sidebarList.Dispose();
                _hero.Dispose();
                _nowArt.Dispose();
                _searchField.Dispose();
                _modernPlayBtn.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
