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
        private readonly MouseNavMessageFilter _mouseNavFilter;
        private bool _mouseNavFilterInstalled;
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
        private readonly PillButton _delayPillBtn = new PillButton();
        private readonly IconButton _volIcon = new IconButton();
        private readonly ToolTip _volTip = new ToolTip();

        // Layout-specific containers rebuilt on layout switch
        private Panel _header;
        private Control _brand;
        private Control _menu;
        private Control _captionPanel;
        private Panel _searchWrap;
        private Panel _headerOrderWrap;
        private Panel _playbackBar;
        private Panel _audioBar;
        private Panel _bottomDock;
        private SplitContainer _mainSplit;
        private SplitContainer _topSplit;
        private CaptionButton _capMin, _capMax, _capClose;
        private IconButton _fbPlayBtn, _fbPauseBtn, _fbStopBtn, _fbPrevBtn, _fbNextBtn;
        private IconButton _modOrderBtn, _modPrevBtn, _modNextBtn, _modStopBtn;
        private bool _specVisible = true;
        private bool _splitterPending;
        private bool _wantBrandText;
        private readonly List<Control> _shellContainers = new List<Control>();

        private string _headerTitle = "";
        private string _lastTech = "";
        private int _lastVolPct = -1;
        private Glyph _lastVolGlyph = (Glyph)(-1);
        private string _lastRgText = "";
        private Color _lastRgColor = Color.Empty;
        private float _preMuteVolume = 0.85f;
        private bool _isMuted;

        private readonly Font _headerTitleFont = new Font("Segoe UI", 9f);
        private readonly Font _brandFont = new Font("Segoe UI Semibold", 10.5f);
        private Bitmap _brandBmp;

        private readonly System.Windows.Forms.Timer _uiTimer = new System.Windows.Forms.Timer();
        private readonly ContextMenuStrip _trackMenu = new ContextMenuStrip();
        private readonly ContextMenuStrip _orderMenu = new ContextMenuStrip();
        private readonly ContextMenuStrip _delayMenu = new ContextMenuStrip();
        private readonly ContextMenuStrip _trayMenu = new ContextMenuStrip();
        private NotifyIcon _trayIcon;
        private PipeControlServer _pipeServer;
        private volatile MusicPipeState _pipeSnapshot = new MusicPipeState();
        private bool _hiddenToBackground;
        private bool _syncingTaskbar;
        private string _lastPipeKey = "";
        private DateTime _lastPipePushUtc = DateTime.MinValue;
        private DateTime _lastResumeSaveUtc = DateTime.MinValue;
        private bool _delayActive;
        private DateTime _delayEndUtc;
        private int _pendingNextPlaylistIdx = -1;
        private int _pendingNextTrackIdx = -1;
        private string _lastDelayText = "";

        private int _activePlaylistIdx;
        private int _playingPlaylistIdx = -1;
        private int _playingTrackIdx = -1;
        private Track _playingTrack;
        private AppliedGain _currentAppliedGain;
        private List<Track> _visibleTracks = new List<Track>();
        private string _searchQuery = "";
        private volatile bool _scanCancel;
        private volatile bool _scanRunning;
        private volatile bool _folderBusy;
        private string _startupFolderMsg;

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
            if (!PipeControlServer.DisableInTests)
            {
                _startupFolderMsg = MusicFolderManager.RecoverInterruptedMove(
                    null,
                    recoveredPath =>
                    {
                        _settings.MusicFolderPath = recoveredPath ?? "";
                        AppStore.SaveSettings(_settings);
                    });
            }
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
            _mouseNavFilter = new MouseNavMessageFilter(this);
            Application.AddMessageFilter(_mouseNavFilter);
            _mouseNavFilterInstalled = true;

            BuildTrackContextMenu();
            BuildOrderMenu();
            BuildDelayMenu();
            BuildTrayIcon();
            WireSharedEvents();
            ApplyLayout(_settings.Layout, false);

            _pipeServer = new PipeControlServer(
                () => _pipeSnapshot,
                (cmd, val) => SafeUi(() => HandlePipeCommand(cmd, val)),
                embedded => SafeUi(() => { SyncTaskbarAndTrayState(); PushPipeState(true); }));

            _volumeCtrl.Value = _settings.Volume;
            _volumeCtrl.WheelStep = Math.Max(1, Math.Min(25, _settings.VolumeStepPercent)) / 100f;
            _timeLeft.Text = "0:00";
            _timeRight.Text = "0:00";
            UpdateVolumeUi();
            UpdateOrderButtonText();
            RefreshPlaylistLists();
            RefreshPlaylistView();
            UpdateGainAndStatus();
            UpdateDelayPill();
            UpdateTransportUi();
            UpdateStatusTech();
            if (!string.IsNullOrEmpty(_startupFolderMsg)) _statusBanner.Text = _startupFolderMsg;
            PushPipeState(true);

            HandleCreated += (s, e) =>
            {
                Theme.Current.ApplyTitleBar(Handle);
                _hotkeys.Configure(_settings.Hotkeys, _settings.GlobalHotkeysEnabled);
            };
            Load += (s, e) => { ApplySplittersIfFoobar(); LayoutHeader(); SyncTaskbarAndTrayState(); PushPipeState(true); };
            Resize += (s, e) =>
            {
                if (_capMax != null) _capMax.Maximized = WindowState == FormWindowState.Maximized;
                if (!_syncingTaskbar && WindowState == FormWindowState.Minimized && !PipeControlServer.DisableInTests)
                    HideToBackground();
            };

            _uiTimer.Interval = 33;
            _uiTimer.Tick += OnUiTick;
            _uiTimer.Start();
        }

        internal bool SkipSaveOnCloseForTest { get; set; }
        internal Action<string> ActionObserverForTest { get; set; }
        internal GlobalHotkeyManager HotkeysForTest { get { return _hotkeys; } }
        internal Control PlaylistViewForTest { get { return _playlistView; } }
        internal Control SpectrumForTest { get { return _spectrum; } }

        internal void SetLayoutForTest(UiLayout layout)
        {
            ApplyLayout(layout, false);
        }

        private static int S(float px) { return Dpi.Px(px); }

        // --- Custom title bar: keep native frame (snap, shadow, resize, animations) without OS caption ---
        private const int WM_NCCALCSIZE = 0x0083, WM_NCHITTEST = 0x0084;
        private const int WM_NCXBUTTONDOWN = 0x00AB, WM_NCXBUTTONUP = 0x00AC, WM_NCXBUTTONDBLCLK = 0x00AD;
        private const int WM_XBUTTONDOWN = 0x020B, WM_XBUTTONUP = 0x020C, WM_XBUTTONDBLCLK = 0x020D;
        private const int WM_APPCOMMAND = 0x0319;
        private const int APPCOMMAND_BROWSER_BACKWARD = 1, APPCOMMAND_BROWSER_FORWARD = 2;
        private const int FAPPCOMMAND_MASK = 0xF000, FAPPCOMMAND_MOUSE = 0x8000, FAPPCOMMAND_KEY = 0x0000;
        private const int HTCLIENT = 1, HTCAPTION = 2, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14;
        private const uint GA_ROOT = 2;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool IsHungAppWindow(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int pid);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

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
            if (m.Msg == WM_XBUTTONDOWN || m.Msg == WM_XBUTTONDBLCLK ||
                m.Msg == WM_NCXBUTTONDOWN || m.Msg == WM_NCXBUTTONDBLCLK)
            {
                int xBtn = (int)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                if (TryHandleInAppXButton(xBtn))
                {
                    m.Result = (IntPtr)1;
                    return;
                }
            }
            if (m.Msg == WM_APPCOMMAND && TryHandleAppCommand(m.LParam))
            {
                m.Result = (IntPtr)1;
                return;
            }
            base.WndProc(ref m);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if ((keyData == Keys.BrowserBack || keyData == Keys.BrowserForward) &&
                _hotkeys != null && !_hotkeys.Suspended && _hotkeys.HoverMouseNavEnabled)
            {
                int vk = (int)keyData;
                if (!_hotkeys.HasUnmodifiedGlobalKeyBinding(vk))
                {
                    HandleGlobalAction(keyData == Keys.BrowserBack ? "Prev" : "Next");
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private bool IsOwnMainWindow(IntPtr hWnd)
        {
            if (!IsHandleCreated || IsDisposed || hWnd == IntPtr.Zero) return false;
            IntPtr self = Handle;
            return hWnd == self || GetAncestor(hWnd, GA_ROOT) == self;
        }

        private bool TryHandleInAppXButton(int xBtn)
        {
            if (xBtn != 1 && xBtn != 2) return false;
            if (_hotkeys == null || _hotkeys.Suspended || !_hotkeys.HoverMouseNavEnabled) return false;
            if (Control.ModifierKeys != Keys.None) return false;
            string btn = xBtn == 1 ? "XButton1" : "XButton2";
            if (_hotkeys.HasUnmodifiedGlobalMouseBinding(btn)) return false;
            HandleGlobalAction(xBtn == 1 ? "Prev" : "Next");
            return true;
        }

        private bool TryHandleAppCommand(IntPtr lParam)
        {
            int hi = (int)((lParam.ToInt64() >> 16) & 0xFFFF);
            int cmd = hi & ~FAPPCOMMAND_MASK;
            if (cmd != APPCOMMAND_BROWSER_BACKWARD && cmd != APPCOMMAND_BROWSER_FORWARD) return false;
            if (_hotkeys == null || _hotkeys.Suspended || !_hotkeys.HoverMouseNavEnabled) return false;
            if (Control.ModifierKeys != Keys.None) return false;
            int device = hi & FAPPCOMMAND_MASK;
            string btn = cmd == APPCOMMAND_BROWSER_BACKWARD ? "XButton1" : "XButton2";
            int vk = cmd == APPCOMMAND_BROWSER_BACKWARD
                ? GlobalHotkeyManager.VK_BROWSER_BACK
                : GlobalHotkeyManager.VK_BROWSER_FORWARD;
            if (device == FAPPCOMMAND_MOUSE && _hotkeys.HasUnmodifiedGlobalMouseBinding(btn)) return false;
            if (device == FAPPCOMMAND_KEY && _hotkeys.HasUnmodifiedGlobalKeyBinding(vk)) return false;
            HandleGlobalAction(cmd == APPCOMMAND_BROWSER_BACKWARD ? "Prev" : "Next");
            return true;
        }

        private sealed class MouseNavMessageFilter : IMessageFilter
        {
            private readonly MainForm _owner;
            private bool _consumeX1Up;
            private bool _consumeX2Up;

            public MouseNavMessageFilter(MainForm owner) { _owner = owner; }

            public bool PreFilterMessage(ref Message m)
            {
                int msg = m.Msg;
                if (msg == WM_XBUTTONUP || msg == WM_NCXBUTTONUP)
                {
                    int upBtn = (int)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                    if (upBtn == 1 && _consumeX1Up) { _consumeX1Up = false; return true; }
                    if (upBtn == 2 && _consumeX2Up) { _consumeX2Up = false; return true; }
                    return false;
                }
                if (msg == WM_XBUTTONDOWN || msg == WM_XBUTTONDBLCLK ||
                    msg == WM_NCXBUTTONDOWN || msg == WM_NCXBUTTONDBLCLK)
                {
                    if (!_owner.IsOwnMainWindow(m.HWnd)) return false;
                    int xBtn = (int)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                    if (_owner.TryHandleInAppXButton(xBtn))
                    {
                        if (xBtn == 1) _consumeX1Up = true;
                        else if (xBtn == 2) _consumeX2Up = true;
                        return true;
                    }
                }
                return false;
            }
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
                _orderBtn, _rgPillBtn, _delayPillBtn, _volIcon,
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
            _searchWrap = null; _headerOrderWrap = null; _playbackBar = null; _audioBar = null; _bottomDock = null;
            _mainSplit = null; _topSplit = null;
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
            UpdateDelayPill();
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
                Width = S(116),
                BackColor = UiPalette.BgHeader,
                Padding = new Padding(S(4), showBrandText ? S(8) : S(6), S(6), showBrandText ? S(9) : S(6)),
            };
            _searchField.Dock = DockStyle.Fill;
            _searchField.BackColor = UiPalette.BgHeader;
            _searchField.Placeholder = "Search";
            _searchWrap.Controls.Add(_searchField);

            if (!showBrandText)
            {
                _headerOrderWrap = new DragPanel
                {
                    Dock = DockStyle.Right,
                    Width = _orderBtn.Width + S(8),
                    BackColor = UiPalette.BgHeader,
                };
                _orderBtn.Height = S(24);
                _orderBtn.Font = new Font("Segoe UI", 8f);
                _orderBtn.ToolTipText = "Playback order";
                _headerOrderWrap.Controls.Add(_orderBtn);
                _headerOrderWrap.Resize += (s, e) =>
                {
                    _orderBtn.Location = new Point(S(2), (_headerOrderWrap.ClientSize.Height - _orderBtn.Height) / 2);
                };
                _orderBtn.Location = new Point(S(2), (header.Height - _orderBtn.Height) / 2);
            }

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

            if (_headerOrderWrap != null) header.Controls.Add(_headerOrderWrap);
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

        // --- LAYOUT 1: FOOBAR DENSE (top header w/ Order+Search + Playback/Volume line + Seek line + splits + tabs + status) ---
        private void BuildFoobarDenseLayout()
        {
            BuildHeaderBase(false);

            // Row 2: Dedicated PLAYBACK line (transport buttons + volume bar)
            _playbackBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(36),
                BackColor = UiPalette.BgSurface,
            };
            BorderLine(_playbackBar, false, true, false);

            _fbStopBtn = MakeIconBtn(Glyph.Stop, "Stop", () => StopPlayback());
            _fbPlayBtn = MakeIconBtn(Glyph.Play, "Play", () => PlayButtonPressed());
            _fbPauseBtn = MakeIconBtn(Glyph.Pause, "Pause (Space)", () => TogglePause());
            _fbPrevBtn = MakeIconBtn(Glyph.Prev, "Previous (Ctrl+Left)", () => PlayPrevious());
            _fbNextBtn = MakeIconBtn(Glyph.Next, "Next (Ctrl+Right)", () => PlayNext(false));
            foreach (var b in new[] { _fbStopBtn, _fbPlayBtn, _fbPauseBtn, _fbPrevBtn, _fbNextBtn })
            {
                b.Size = new Size(S(30), S(28));
                b.GlyphScale = b == _fbStopBtn ? 0.42f : 0.48f;
                b.BackColor = Color.Transparent;
            }

            _volIcon.Size = new Size(S(24), S(24));
            _volIcon.Interactive = true;
            _volIcon.Cursor = Cursors.Hand;
            _volIcon.GlyphScale = 0.62f;
            _volIcon.BackColor = Color.Transparent;
            _volIcon.ToolTipText = "Mute / unmute";

            _volumeCtrl.BackColor = UiPalette.BgSurface;
            _volumeCtrl.Height = S(22);

            _volPct.AutoSize = false;
            _volPct.Visible = true;
            _volPct.BackColor = UiPalette.BgSurface;
            _volPct.ForeColor = UiPalette.TextSecondary;
            _volPct.Font = new Font("Segoe UI Semibold", 8f);
            _volPct.TextAlign = ContentAlignment.MiddleRight;

            _playbackBar.Controls.AddRange(new Control[]
            {
                _fbStopBtn, _fbPlayBtn, _fbPauseBtn, _fbPrevBtn, _fbNextBtn,
                _volIcon, _volumeCtrl, _volPct,
            });
            _playbackBar.Paint += (s, e) =>
            {
                using (var p = new Pen(UiPalette.Border))
                {
                    int sep = _fbNextBtn.Right + S(8);
                    e.Graphics.DrawLine(p, sep, S(8), sep, _playbackBar.Height - S(9));
                }
            };
            _playbackBar.Resize += (s, e) => LayoutFoobarControlBars();
            _shellContainers.Add(_playbackBar);

            // Row 3: Full-width SEEK line (sits below playback/volume row)
            _audioBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(30),
                BackColor = UiPalette.BgSurfaceAlt,
            };
            BorderLine(_audioBar, false, true, false);

            _timeLeft.AutoSize = false;
            _timeLeft.BackColor = UiPalette.BgSurfaceAlt;
            _timeLeft.ForeColor = UiPalette.TextMuted;
            _timeLeft.Font = new Font("Segoe UI", 8f);
            _timeLeft.TextAlign = ContentAlignment.MiddleRight;

            _timeRight.AutoSize = false;
            _timeRight.BackColor = UiPalette.BgSurfaceAlt;
            _timeRight.ForeColor = UiPalette.TextMuted;
            _timeRight.Font = new Font("Segoe UI", 8f);
            _timeRight.TextAlign = ContentAlignment.MiddleLeft;

            _seekBar.Dock = DockStyle.None;
            _seekBar.BackColor = UiPalette.BgSurfaceAlt;
            _seekBar.DrawBottomBorder = true;
            _seekBar.TrackCenterOffsetY = 0;
            _seekBar.Height = _audioBar.Height;

            _audioBar.Controls.AddRange(new Control[] { _timeLeft, _seekBar, _timeRight });
            _audioBar.Resize += (s, e) => LayoutFoobarControlBars();
            _shellContainers.Add(_audioBar);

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

            var pillWrap = new Panel { Dock = DockStyle.Right, BackColor = UiPalette.BgHeader };
            _delayPillBtn.Height = S(18);
            _delayPillBtn.Font = new Font("Segoe UI Semibold", 7.75f);
            _delayPillBtn.ToolTipText = "Pause after track (right-click for quick actions)";
            _rgPillBtn.Height = S(18);
            _rgPillBtn.Visible = true;
            _rgPillBtn.Font = new Font("Segoe UI Semibold", 7.75f);
            pillWrap.Controls.Add(_delayPillBtn);
            pillWrap.Controls.Add(_rgPillBtn);
            Action layoutPills = () =>
            {
                if (pillWrap.IsDisposed) return;
                int py = (S(24) - _rgPillBtn.Height) / 2 + S(1);
                _delayPillBtn.Location = new Point(S(2), py);
                _rgPillBtn.Location = new Point(_delayPillBtn.Right + S(6), py);
                pillWrap.Width = _rgPillBtn.Right + S(8);
            };
            _rgPillBtn.SizeChanged += (s, e) => layoutPills();
            _delayPillBtn.SizeChanged += (s, e) => layoutPills();
            layoutPills();

            status.Controls.Add(_statusBanner);
            status.Controls.Add(_statusCount);
            status.Controls.Add(pillWrap);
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
            Controls.Add(_audioBar);
            Controls.Add(_playbackBar);
            Controls.Add(_header);

            LayoutFoobarControlBars();
            LayoutHeader();
        }

        private void LayoutFoobarControlBars()
        {
            if (_playbackBar != null && _fbPlayBtn != null)
            {
                int w = _playbackBar.ClientSize.Width;
                int h = _playbackBar.ClientSize.Height;
                if (w > 0 && h > 0)
                {
                    int bx = S(10);
                    foreach (var b in new[] { _fbStopBtn, _fbPlayBtn, _fbPauseBtn, _fbPrevBtn, _fbNextBtn })
                    {
                        b.Location = new Point(bx, (h - b.Height) / 2);
                        bx += b.Width + S(3);
                    }
                    _volIcon.Location = new Point(bx + S(14), (h - _volIcon.Height) / 2);
                    int barLeft = _volIcon.Right + S(8);
                    int pctW = S(40);
                    int barRight = w - S(12) - pctW - S(8);
                    int barW = Math.Max(S(80), barRight - barLeft);
                    _volumeCtrl.SetBounds(barLeft, (h - _volumeCtrl.Height) / 2, barW, _volumeCtrl.Height);
                    _volPct.SetBounds(w - S(12) - pctW, (h - S(18)) / 2, pctW, S(18));
                    _playbackBar.Invalidate();
                }
            }

            if (_audioBar != null)
            {
                int w = _audioBar.ClientSize.Width;
                int h = _audioBar.ClientSize.Height;
                if (w > 0 && h > 0)
                {
                    int seekLeft = S(10);
                    int seekRight = w - S(12);
                    int timeW = S(42);
                    _timeLeft.SetBounds(seekLeft, (h - S(18)) / 2, timeW, S(18));
                    _timeRight.SetBounds(Math.Max(seekLeft + timeW, seekRight - timeW), (h - S(18)) / 2, timeW, S(18));
                    int sbX = _timeLeft.Right + S(6);
                    int sbW = Math.Max(S(60), _timeRight.Left - S(6) - sbX);
                    _seekBar.SetBounds(sbX, 0, sbW, h);
                }
            }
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
            _seekBar.DrawBottomBorder = false;
            _rgPillBtn.Height = S(26);
            _rgPillBtn.Font = new Font("Segoe UI Semibold", 8f);
            _delayPillBtn.Height = S(26);
            _delayPillBtn.Font = new Font("Segoe UI Semibold", 8f);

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
                _delayPillBtn, _rgPillBtn, _volIcon, _volumeCtrl, _volPct,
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
            _statusBanner.Dock = DockStyle.None;
            _statusBanner.Padding = Padding.Empty;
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
            _delayPillBtn.Visible = true;
            _delayPillBtn.Location = new Point(rx - _delayPillBtn.Width, (h - _delayPillBtn.Height) / 2);
            _rgPillBtn.Visible = !compact;
            int pillsLeft = _delayPillBtn.Left;
            if (_rgPillBtn.Visible)
            {
                _rgPillBtn.Location = new Point(_delayPillBtn.Left - S(6) - _rgPillBtn.Width, (h - _rgPillBtn.Height) / 2);
                pillsLeft = _rgPillBtn.Left;
            }
            int rightW = w - pillsLeft;

            int gap = S(6);
            int transportW = _modStopBtn.Width + _modPrevBtn.Width + _modernPlayBtn.Width + _modNextBtn.Width + _modOrderBtn.Width + gap * 4;
            int maxCenterW = Math.Max(transportW + S(8), w - 2 * (rightW + S(14)));
            int centerW = Math.Min(S(560), maxCenterW);
            int midX = w / 2;
            // Clamp midX so transport buttons NEVER overlap the ReplayGain/Delay pills on narrow windows
            int maxMid = pillsLeft - S(14) - transportW / 2;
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
            int seekTop = rowY + _modernPlayBtn.Height;
            int seekH = Math.Max(S(18), h - seekTop);
            int timeW = S(40);
            int seekRightEdge = Math.Min(centerX + centerW, pillsLeft - S(14));
            int actualCenterW = Math.Max(S(140), seekRightEdge - centerX);
            _timeLeft.SetBounds(centerX, seekY, timeW, S(18));
            _timeRight.SetBounds(centerX + actualCenterW - timeW, seekY, timeW, S(18));
            _seekBar.TrackCenterOffsetY = (seekY + S(9)) - seekTop;
            _seekBar.SetBounds(centerX + timeW + S(2), seekTop, Math.Max(S(40), actualCenterW - timeW * 2 - S(4)), seekH);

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

            int orderW = 0;
            if (_headerOrderWrap != null)
            {
                orderW = _orderBtn.Width + S(8);
                bool showOrder = free >= Math.Max(S(140), orderW);
                _headerOrderWrap.Visible = showOrder;
                if (showOrder)
                {
                    _headerOrderWrap.Width = orderW;
                    _orderBtn.Location = new Point(S(2), (_headerOrderWrap.ClientSize.Height - _orderBtn.Height) / 2);
                }
                else
                {
                    orderW = 0;
                }
            }

            int freeForSearch = free - orderW;
            bool expanded = _searchBox.Focused || !string.IsNullOrEmpty(_searchBox.Text);
            int desiredSearchW = expanded ? S(240) : S(116);
            bool showSearch = freeForSearch >= S(84);
            _searchWrap.Visible = showSearch;
            if (showSearch)
                _searchWrap.Width = Math.Max(S(84), Math.Min(desiredSearchW, freeForSearch - S(8)));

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
            int right = _captionPanel.Left - S(14);
            if (_searchWrap != null && _searchWrap.Visible && _searchWrap.Left - S(14) < right) right = _searchWrap.Left - S(14);
            if (_headerOrderWrap != null && _headerOrderWrap.Visible && _headerOrderWrap.Left - S(14) < right) right = _headerOrderWrap.Left - S(14);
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

            var mLibrary = new ToolStripMenuItem("Library");
            mLibrary.DropDownItems.Add("Music Folder...", null, (s, e) => OpenMusicFolderDialog());
            var miRescanFolder = new ToolStripMenuItem("Rescan Music Folder", null, (s, e) => RescanMusicFolder());
            var miOpenMusicFolder = new ToolStripMenuItem("Open Music Folder", null, (s, e) => OpenMusicFolderInExplorer());
            mLibrary.DropDownItems.Add(miRescanFolder);
            mLibrary.DropDownItems.Add(miOpenMusicFolder);
            mLibrary.DropDownItems.Add(new ToolStripSeparator());
            mLibrary.DropDownItems.Add("Updater (YouTube / Spotify Sync)...", null, (s, e) => OpenUpdaterDialog());
            mLibrary.DropDownItems.Add(new ToolStripSeparator());
            mLibrary.DropDownItems.Add("Refresh Tags & ReplayGain", null, (s, e) => RefreshTagsForCurrentPlaylist());
            mLibrary.DropDownItems.Add("Scan Missing ReplayGain (ffmpeg)", null, (s, e) => StartReplayGainScan(false));
            mLibrary.DropDownItems.Add("Rescan All ReplayGain", null, (s, e) => StartReplayGainScan(true));
            mLibrary.DropDownOpening += (s, e) =>
            {
                bool hasFolder = !string.IsNullOrWhiteSpace(_settings.MusicFolderPath);
                miRescanFolder.Enabled = hasFolder && !_folderBusy;
                miOpenMusicFolder.Enabled = hasFolder;
            };

            var mOptions = new ToolStripMenuItem("Options");
            mOptions.DropDownItems.Add("Options...", null, (s, e) => OpenOptionsDialog());
            mOptions.DropDownItems.Add("Global Hotkeys...", null, (s, e) => OpenGlobalHotkeysDialog());
            var hkToggle = new ToolStripMenuItem("Enable Global Hotkeys") { Checked = _settings.GlobalHotkeysEnabled };
            hkToggle.Click += (s, e) =>
            {
                _settings.GlobalHotkeysEnabled = !_settings.GlobalHotkeysEnabled;
                hkToggle.Checked = _settings.GlobalHotkeysEnabled;
                _hotkeys.Configure(_settings.Hotkeys, _settings.GlobalHotkeysEnabled);
                AppStore.SaveSettings(_settings);
                _statusBanner.Text = _settings.GlobalHotkeysEnabled ? "Global hotkeys enabled." : "Global hotkeys paused.";
            };
            mOptions.DropDownItems.Add(hkToggle);
            mOptions.DropDownItems.Add(new ToolStripSeparator());

            // View items moved into Options
            var toggleSpec = new ToolStripMenuItem("Show Spectrum Visualizer") { Checked = _specVisible, CheckOnClick = true };
            toggleSpec.CheckedChanged += (s, e) =>
            {
                _specVisible = toggleSpec.Checked;
                if (_mainSplit != null) _mainSplit.Panel1Collapsed = !_specVisible;
                else { _spectrum.Visible = _specVisible; LayoutHero(); }
            };
            mOptions.DropDownItems.Add(toggleSpec);

            var optLayoutSub = new ToolStripMenuItem("Layout");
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
            mOptions.DropDownItems.Add(new ToolStripSeparator());

            // Playback items moved into Options
            mOptions.DropDownItems.Add("Play / Pause  (Space)", null, (s, e) => { if (_engine.IsActive) TogglePause(); else PlayOrResume(); });
            mOptions.DropDownItems.Add("Stop", null, (s, e) => StopPlayback());
            mOptions.DropDownItems.Add("Previous  (Ctrl+Left)", null, (s, e) => PlayPrevious());
            mOptions.DropDownItems.Add("Next  (Ctrl+Right)", null, (s, e) => PlayNext(false));
            mOptions.DropDownItems.Add(new ToolStripSeparator());
            mOptions.DropDownItems.Add("Pause After Track...", null, (s, e) => OpenTrackDelayDialog());
            mOptions.DropDownItems.Add("ReplayGain Settings & Scanner...", null, (s, e) => OpenReplayGainDialog());

            mOptions.DropDownOpening += (s, e) =>
            {
                hkToggle.Checked = _settings.GlobalHotkeysEnabled;
                toggleSpec.Checked = _specVisible;
            };

            var mHelp = new ToolStripMenuItem("Help");
            mHelp.DropDownItems.Add("Check for updates...", null, (s, e) => CheckForUpdatesManual());
            mHelp.DropDownItems.Add("About " + App.Name, null, (s, e) =>
            {
                MessageBox.Show(
                    this,
                    App.Name + " v" + App.Version + "\n\nNative dark Windows music player with ReplayGain 2.0 DSP, switchable layouts, global keyboard/mouse hotkeys, pause-after-track delay, and real-time FFT visualizer.",
                    "About " + App.Name,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            });

            return new ToolStripItem[] { mFile, mEdit, mLibrary, mOptions, mHelp };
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
            _delayPillBtn.Click += (s, e) => OpenTrackDelayDialog();
            _delayPillBtn.MouseUp += (s, e) => { if (e.Button == MouseButtons.Right) _delayMenu.Show(_delayPillBtn, e.Location); };
            _rgPillBtn.SizeChanged += (s, e) => { if (_bottomDock != null) LayoutModernDock(); };
            _delayPillBtn.SizeChanged += (s, e) => { if (_bottomDock != null) LayoutModernDock(); };
            _orderBtn.SizeChanged += (s, e) => { if (_headerOrderWrap != null) LayoutHeader(); };
            _modernPlayBtn.Click += (s, e) => { if (_engine.IsActive) TogglePause(); else PlayOrResume(); };

            _volIcon.Click += (s, e) => ToggleMute();
            _volumeCtrl.VolumeChanged += v =>
            {
                _isMuted = v <= 0.0005f;
                if (v > 0.01f) _preMuteVolume = v;
                _settings.Volume = v;
                UpdateVolumeUi();
                _engine.SetVolume(v);
            };
            _volumeCtrl.DragEnded += () => UpdateVolumeUi(true);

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
                LayoutHeader();
            };
            _searchBox.GotFocus += (s, e) => LayoutHeader();
            _searchBox.LostFocus += (s, e) => LayoutHeader();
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
            var obs = ActionObserverForTest;
            if (obs != null) { obs(actionId); return; }
            switch (actionId)
            {
                case "PlayPause":
                    if (_engine.IsActive) TogglePause(); else PlayOrResume();
                    break;
                case "Stop": StopPlayback(); break;
                case "Prev": PlayPrevious(); break;
                case "Next": PlayNext(false); break;
                case "VolUp": AdjustVolume(Math.Max(1, Math.Min(25, _settings.VolumeStepPercent)) / 100f); break;
                case "VolDown": AdjustVolume(-Math.Max(1, Math.Min(25, _settings.VolumeStepPercent)) / 100f); break;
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
            _engine.SetVolume(next);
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
            _engine.SetVolume(_settings.Volume);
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

        private void UpdateVolumeUi(bool forceTooltip = false)
        {
            float v = _settings.Volume;
            int pct = (int)Math.Round(v * 100);
            if (pct != _lastVolPct)
            {
                _lastVolPct = pct;
                _volPct.Text = pct + "%";
                if (!_volumeCtrl.IsDragging)
                    _volTip.SetToolTip(_volumeCtrl, "Volume " + pct + "%");
            }
            else if (forceTooltip && !_volumeCtrl.IsDragging)
            {
                _volTip.SetToolTip(_volumeCtrl, "Volume " + pct + "%");
            }
            Glyph glyph = v <= 0.001f ? Glyph.VolumeOff : (v < 0.5f ? Glyph.VolumeLow : Glyph.VolumeHigh);
            if (glyph != _lastVolGlyph)
            {
                _lastVolGlyph = glyph;
                _volIcon.Glyph = glyph;
            }
        }

        private void OpenOptionsDialog()
        {
            var prevLayout = _settings.Layout;
            using (var dlg = new OptionsDialog(
                _settings,
                () =>
                {
                    _spectrum.BarCount = _settings.SpectrumBarCount;
                    AppStore.SaveSettings(_settings);
                    SyncTaskbarAndTrayState();
                    PushPipeState(true);
                    if (_settings.Layout != prevLayout) ApplyLayout(_settings.Layout, false);
                    _statusBanner.Text = "Options saved.";
                },
                () => MusicFolderManager.ComputeStats(_settings.MusicFolderPath, _playlists),
                OpenMusicFolderDialog,
                RescanMusicFolder,
                OpenMusicFolderInExplorer))
            {
                dlg.ShowDialog(this);
            }
        }

        private void OpenMusicFolderDialog()
        {
            if (_folderBusy)
            {
                _statusBanner.Text = "A music folder operation is already running.";
                return;
            }
            var stats = MusicFolderManager.ComputeStats(_settings.MusicFolderPath, _playlists);
            using (var dlg = new MusicFolderDialog(_settings.MusicFolderPath, stats))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                switch (dlg.SelectedAction)
                {
                    case MusicFolderAction.MoveToFolder:
                        RunMoveMusicFolder(dlg.SelectedPath);
                        break;
                    case MusicFolderAction.OpenFolder:
                        RunChooseMusicFolder(dlg.SelectedPath, true);
                        break;
                    case MusicFolderAction.Rescan:
                        RescanMusicFolder();
                        break;
                    case MusicFolderAction.OpenInExplorer:
                        OpenMusicFolderInExplorer();
                        break;
                    case MusicFolderAction.Clear:
                        ClearMusicFolder();
                        break;
                }
            }
        }

        private void OpenMusicFolderInExplorer()
        {
            string dir = _settings.MusicFolderPath ?? "";
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            {
                _statusBanner.Text = "Music folder is not set or missing.";
                return;
            }
            try { Process.Start("explorer.exe", "\"" + dir + "\""); }
            catch (Exception ex) { _statusBanner.Text = "Could not open folder: " + ex.Message; }
        }

        private void ClearMusicFolder()
        {
            _settings.MusicFolderPath = "";
            AppStore.SaveSettings(_settings);
            _statusBanner.Text = "Music folder unset (playlists and files left untouched).";
        }

        private void RescanMusicFolder()
        {
            string dir = _settings.MusicFolderPath ?? "";
            if (string.IsNullOrWhiteSpace(dir))
            {
                OpenMusicFolderDialog();
                return;
            }
            RunChooseMusicFolder(dir, false);
        }

        private void RunChooseMusicFolder(string folderPath, bool switchActiveTab)
        {
            if (_folderBusy) return;
            string norm = MusicFolderManager.NormalizeDir(folderPath);
            if (norm.Length == 0 || !Directory.Exists(norm))
            {
                _statusBanner.Text = "Selected folder does not exist.";
                return;
            }

            _folderBusy = true;
            var snapshot = new List<Playlist>(_playlists);
            _statusBanner.Text = "Scanning music folder...";
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var res = MusicFolderManager.ScanFolder(
                        norm,
                        snapshot,
                        true,
                        (done, total, name) =>
                        {
                            if (IsDisposed || string.IsNullOrEmpty(name)) return;
                            SafeUi(() => _statusBanner.Text = string.Format("Scanning {0}/{1}: {2}", done + 1, total, name));
                        });
                    SafeUi(() =>
                    {
                        _settings.MusicFolderPath = res.FolderPath;
                        _playlists.Clear();
                        _playlists.AddRange(res.Playlists);
                        if (_playlists.Count == 0)
                            _playlists.Add(new Playlist { Id = "default", Name = "Default" });

                        if (switchActiveTab)
                        {
                            int allIdx = _playlists.FindIndex(p => string.Equals(p.Id, res.ActivePlaylistId, StringComparison.OrdinalIgnoreCase));
                            _activePlaylistIdx = allIdx >= 0 ? allIdx : 0;
                        }
                        else
                        {
                            _activePlaylistIdx = Math.Max(0, Math.Min(_playlists.Count - 1, _activePlaylistIdx));
                        }
                        _settings.ActivePlaylistIndex = _activePlaylistIdx;
                        AppStore.SaveSettings(_settings);
                        AppStore.SavePlaylists(_playlists);
                        RefreshPlaylistLists();
                        RefreshPlaylistView();
                        _statusBanner.Text = string.Format(
                            "Music folder: {0} ({1} track{2}, {3} playlist{4})",
                            res.FolderPath,
                            res.TrackCount, res.TrackCount == 1 ? "" : "s",
                            res.PlaylistCount, res.PlaylistCount == 1 ? "" : "s");
                    });
                }
                catch (Exception ex)
                {
                    SafeUi(() => _statusBanner.Text = "Could not scan music folder: " + ex.Message);
                }
                finally
                {
                    _folderBusy = false;
                }
            });
        }

        private void RunMoveMusicFolder(string destFolder)
        {
            if (_folderBusy) return;
            string srcFolder = _settings.MusicFolderPath ?? "";
            string normDst = MusicFolderManager.NormalizeDir(destFolder);
            if (normDst.Length == 0) return;

            bool wasActive = _engine.IsActive && _playingTrack != null;
            bool wasPaused = wasActive && _engine.IsPaused;
            long resumePosMs = wasActive ? Math.Max(0L, _engine.PositionMs) : 0L;
            Track activeTrackRef = _playingTrack;
            string oldActivePath = activeTrackRef != null ? (activeTrackRef.FilePath ?? "") : "";
            string oldLastPath = _settings.LastTrackFilePath ?? "";

            if (wasActive)
            {
                SavePlaybackPosition(true);
                _engine.Stop();
            }

            _folderBusy = true;
            _statusBanner.Text = "Preparing to move music folder...";
            var playlistsRef = _playlists;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var res = MusicFolderManager.MoveMusicFolder(
                        srcFolder,
                        normDst,
                        playlistsRef,
                        oldLastPath,
                        (done, total, name) =>
                        {
                            if (IsDisposed) return;
                            SafeUi(() => _statusBanner.Text = string.IsNullOrEmpty(name)
                                ? "Finishing move..."
                                : string.Format("Moving {0}/{1}: {2}", done + 1, total, name));
                        });

                    SafeUi(() =>
                    {
                        _settings.MusicFolderPath = res.DestFolder;
                        _settings.LastTrackFilePath = res.UpdatedLastTrackPath;
                        if (activeTrackRef != null && !string.IsNullOrEmpty(oldActivePath))
                        {
                            string mapped;
                            if (res.PathMap.TryGetValue(oldActivePath, out mapped))
                                activeTrackRef.FilePath = mapped;
                        }
                        AppStore.SaveSettings(_settings);
                        AppStore.SavePlaylists(_playlists);
                        RefreshPlaylistLists();
                        RefreshPlaylistView();

                        if (wasActive && activeTrackRef != null && File.Exists(activeTrackRef.FilePath))
                        {
                            try
                            {
                                _engine.Play(activeTrackRef.FilePath, resumePosMs);
                                if (wasPaused) _engine.Pause();
                                UpdateTransportUi();
                            }
                            catch { }
                        }

                        int count = res.MovedTracks + res.MovedExtraFiles;
                        if (count > 0)
                        {
                            _statusBanner.Text = string.Format("Moved {0} file{1} ({2}) to {3}.", count, count == 1 ? "" : "s", MusicFolderManager.FormatBytes(res.TotalBytesMoved), res.DestFolder);
                        }
                        else
                        {
                            _folderBusy = false;
                            RunChooseMusicFolder(res.DestFolder, true);
                        }
                    });
                }
                catch (Exception ex)
                {
                    SafeUi(() =>
                    {
                        if (wasActive && activeTrackRef != null && File.Exists(activeTrackRef.FilePath))
                        {
                            try
                            {
                                _engine.Play(activeTrackRef.FilePath, resumePosMs);
                                if (wasPaused) _engine.Pause();
                                UpdateTransportUi();
                            }
                            catch { }
                        }
                        _statusBanner.Text = ex.Message;
                    });
                }
                finally
                {
                    _folderBusy = false;
                }
            });
        }

        private void OpenGlobalHotkeysDialog()
        {
            using (var dlg = new GlobalHotkeysDialog(_settings, _hotkeys, () =>
            {
                _hotkeys.Configure(_settings.Hotkeys, _settings.GlobalHotkeysEnabled);
                AppStore.SaveSettings(_settings);
                _statusBanner.Text = "Global hotkeys saved.";
            }))
            {
                dlg.ShowDialog(this);
            }
        }

        private void BuildDelayMenu()
        {
            _delayMenu.Renderer = _menuRenderer;
            var miOpen = new ToolStripMenuItem("Pause After Track Settings...", null, (s, e) => OpenTrackDelayDialog());
            var miToggle = new ToolStripMenuItem("Enabled", null, (s, e) =>
            {
                _settings.TrackDelay.Enabled = !_settings.TrackDelay.Enabled;
                if (!_settings.TrackDelay.Enabled && _delayActive) CancelTrackDelay();
                AppStore.SaveSettings(_settings);
                UpdateDelayPill();
            });
            var miPlayNow = new ToolStripMenuItem("Skip Wait & Play Next Now", null, (s, e) => PlayPendingNextNow());
            var miCancel = new ToolStripMenuItem("Cancel Countdown (Stop)", null, (s, e) => CancelTrackDelay());
            _delayMenu.Items.AddRange(new ToolStripItem[] { miOpen, miToggle, new ToolStripSeparator(), miPlayNow, miCancel });
            _delayMenu.Opening += (s, e) =>
            {
                miToggle.Checked = _settings.TrackDelay.Enabled;
                miPlayNow.Enabled = _delayActive;
                miCancel.Enabled = _delayActive;
            };
        }

        private void OpenTrackDelayDialog()
        {
            using (var dlg = new TrackDelayDialog(
                _settings.TrackDelay,
                () =>
                {
                    if (!_settings.TrackDelay.Enabled && _delayActive) CancelTrackDelay();
                    AppStore.SaveSettings(_settings);
                    UpdateDelayPill();
                },
                GetDelayRemainingSeconds,
                PlayPendingNextNow,
                CancelTrackDelay))
            {
                dlg.ShowDialog(this);
            }
        }

        private double? GetDelayRemainingSeconds()
        {
            if (!_delayActive) return null;
            return Math.Max(0.0, (_delayEndUtc - DateTime.UtcNow).TotalSeconds);
        }

        private void CancelTrackDelay()
        {
            if (!_delayActive) return;
            _delayActive = false;
            _pendingNextPlaylistIdx = -1;
            _pendingNextTrackIdx = -1;
            _statusBanner.Text = "";
            UpdateDelayPill();
            UpdateStatusTech();
            PushPipeState(false);
        }

        private void PlayPendingNextNow()
        {
            if (!_delayActive) return;
            int pIdx = _pendingNextPlaylistIdx;
            int tIdx = _pendingNextTrackIdx;
            _delayActive = false;
            _pendingNextPlaylistIdx = -1;
            _pendingNextTrackIdx = -1;
            _statusBanner.Text = "";
            UpdateDelayPill();
            PlayFromPlaylist(pIdx, tIdx);
        }

        private void UpdateDelayPill()
        {
            string text;
            Color fg;
            if (_delayActive)
            {
                double rem = Math.Max(0.0, (_delayEndUtc - DateTime.UtcNow).TotalSeconds);
                text = "Next in " + TrackDelaySettings.FormatCountdown(rem);
                fg = UiPalette.AccentBright;
            }
            else if (_settings.TrackDelay.Enabled)
            {
                text = _settings.TrackDelay.ShortLabel();
                fg = UiPalette.AccentBright;
            }
            else
            {
                text = "Delay: Off";
                fg = UiPalette.TextMuted;
            }
            if (text != _lastDelayText)
            {
                _lastDelayText = text;
                _delayPillBtn.Text = text;
            }
            _delayPillBtn.ForeColor = fg;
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

            if (_delayActive)
            {
                double rem = (_delayEndUtc - DateTime.UtcNow).TotalSeconds;
                if (rem <= 0.0)
                {
                    PlayPendingNextNow();
                }
                else
                {
                    string cd = TrackDelaySettings.FormatCountdown(rem);
                    _statusBanner.Text = "Paused after track  •  Next in " + cd;
                    UpdateDelayPill();
                }
            }
            else if (_playingTrack != null && _engine.IsActive)
            {
                long pos = _engine.PositionMs;
                long dur = _playingTrack.DurationMs;
                if (dur > 0 && pos > dur) pos = dur;
                _seekBar.SetProgress(pos, dur);
                _timeLeft.Text = AppStore.FormatDuration(pos);
                _timeRight.Text = AppStore.FormatDuration(dur);
                if (!_engine.IsPaused && (DateTime.UtcNow - _lastResumeSaveUtc).TotalSeconds >= 10.0)
                    SavePlaybackPosition(true);
            }
            UpdateStatusTech();
            PushPipeState(false);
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
                long pos = _engine.PositionMs;
                if (tr.DurationMs > 0 && pos > tr.DurationMs) pos = tr.DurationMs;
                parts.Add(AppStore.FormatDuration(pos) + " / " + AppStore.FormatDuration(tr.DurationMs));
                text = string.Join("  |  ", parts);
            }
            else if (_delayActive)
            {
                double rem = Math.Max(0.0, (_delayEndUtc - DateTime.UtcNow).TotalSeconds);
                text = "Waiting  |  Next track in " + TrackDelaySettings.FormatCountdown(rem);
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

        private void PlayFromPlaylist(int playlistIdx, int trackIdx, int? knownVisibleIdx = null, long startMs = 0)
        {
            if (playlistIdx < 0 || playlistIdx >= _playlists.Count) return;
            var pl = _playlists[playlistIdx];
            if (trackIdx < 0 || trackIdx >= pl.Tracks.Count) return;

            if (_delayActive) CancelTrackDelay();
            _playingPlaylistIdx = playlistIdx;
            _playingTrackIdx = trackIdx;
            _playingTrack = pl.Tracks[trackIdx];

            long safeStart = startMs > 0 ? startMs : 0;
            if (_playingTrack.DurationMs > 0 && safeStart >= _playingTrack.DurationMs - 1000)
                safeStart = 0;

            _settings.LastTrackFilePath = _playingTrack.FilePath ?? "";
            _settings.LastTrackId = _playingTrack.Id ?? "";
            _settings.LastPlaylistIndex = playlistIdx;
            _settings.LastPositionMs = safeStart;
            _lastResumeSaveUtc = DateTime.UtcNow;
            AppStore.SaveSettings(_settings);

            UpdateGainAndStatus();
            try
            {
                _engine.Play(_playingTrack.FilePath, safeStart);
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

        private void SavePlaybackPosition(bool flushToDisk = false)
        {
            if (_playingTrack != null && _engine.IsActive)
            {
                _settings.LastTrackFilePath = _playingTrack.FilePath ?? "";
                _settings.LastTrackId = _playingTrack.Id ?? "";
                _settings.LastPlaylistIndex = _playingPlaylistIdx;
                long pos = _engine.PositionMs;
                if (pos < 0) pos = 0;
                if (_playingTrack.DurationMs > 0 && pos >= _playingTrack.DurationMs - 1000) pos = 0;
                _settings.LastPositionMs = pos;
                if (flushToDisk)
                {
                    _lastResumeSaveUtc = DateTime.UtcNow;
                    AppStore.SaveSettings(_settings);
                }
            }
        }

        private bool TryFindLastTrack(out int playlistIdx, out int trackIdx)
        {
            playlistIdx = -1;
            trackIdx = -1;
            string lastId = _settings.LastTrackId;
            string lastPath = _settings.LastTrackFilePath;
            if (string.IsNullOrEmpty(lastId) && string.IsNullOrEmpty(lastPath)) return false;

            if (_settings.LastPlaylistIndex >= 0 && _settings.LastPlaylistIndex < _playlists.Count)
            {
                var pl = _playlists[_settings.LastPlaylistIndex];
                for (int i = 0; i < pl.Tracks.Count; i++)
                {
                    var tr = pl.Tracks[i];
                    if ((!string.IsNullOrEmpty(lastId) && tr.Id == lastId) ||
                        (!string.IsNullOrEmpty(lastPath) && string.Equals(tr.FilePath, lastPath, StringComparison.OrdinalIgnoreCase)))
                    {
                        playlistIdx = _settings.LastPlaylistIndex;
                        trackIdx = i;
                        return true;
                    }
                }
            }
            for (int p = 0; p < _playlists.Count; p++)
            {
                var pl = _playlists[p];
                for (int i = 0; i < pl.Tracks.Count; i++)
                {
                    var tr = pl.Tracks[i];
                    if ((!string.IsNullOrEmpty(lastId) && tr.Id == lastId) ||
                        (!string.IsNullOrEmpty(lastPath) && string.Equals(tr.FilePath, lastPath, StringComparison.OrdinalIgnoreCase)))
                    {
                        playlistIdx = p;
                        trackIdx = i;
                        return true;
                    }
                }
            }
            return false;
        }

        private void PlayOrResume()
        {
            if (_delayActive) { PlayPendingNextNow(); return; }
            if (_engine.IsPaused)
            {
                _engine.Resume();
                UpdateTransportUi();
                if (_playingTrack != null) _playlistView.SetPlayingTrack(_playingTrack.Id, false);
                return;
            }
            int lastP, lastT;
            if (TryFindLastTrack(out lastP, out lastT))
            {
                PlayFromPlaylist(lastP, lastT, null, _settings.LastPositionMs);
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
                SavePlaybackPosition(true);
                UpdateTransportUi();
                if (_playingTrack != null) _playlistView.SetPlayingTrack(_playingTrack.Id, true);
            }
        }

        private void StopPlayback()
        {
            if (_delayActive) CancelTrackDelay();
            SavePlaybackPosition(true);
            _engine.Stop();
            UpdateTransportUi();
            _seekBar.SetProgress(_settings.LastPositionMs, _playingTrack != null ? _playingTrack.DurationMs : 0);
            _timeLeft.Text = AppStore.FormatDuration(_settings.LastPositionMs);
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
            int targetPl = _playingPlaylistIdx >= 0 ? _playingPlaylistIdx : _activePlaylistIdx;
            if (autoAdvance && _settings.TrackDelay != null && _settings.TrackDelay.Enabled)
            {
                int waitSec = _settings.TrackDelay.PickDelaySeconds(_rng);
                if (waitSec > 0)
                {
                    _engine.Stop();
                    _seekBar.SetProgress(0, 0);
                    _timeLeft.Text = "0:00";
                    _pendingNextPlaylistIdx = targetPl;
                    _pendingNextTrackIdx = nextIdx;
                    _delayEndUtc = DateTime.UtcNow.AddSeconds(waitSec);
                    _delayActive = true;
                    UpdateTransportUi();
                    UpdateDelayPill();
                    UpdateStatusTech();
                    _statusBanner.Text = "Paused after track  •  Next in " + TrackDelaySettings.FormatCountdown(waitSec);
                    return;
                }
            }
            PlayFromPlaylist(targetPl, nextIdx);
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

            string rgText;
            Color rgColor;
            if (_settings.ReplayGain.Mode == ReplayGainMode.Off)
            {
                rgText = "RG Off";
                rgColor = UiPalette.TextMuted;
            }
            else
            {
                string clip = _currentAppliedGain.ClippingPrevented ? " !" : "";
                string src = _currentAppliedGain.SourceLabel == "No RG" ? "RG" : ("RG " + _currentAppliedGain.SourceLabel);
                float displayDb = _currentAppliedGain.EffectiveGainDb;
                if (_playingTrack != null &&
                    !string.IsNullOrEmpty(_playingTrack.FilePath) &&
                    _playingTrack.FilePath.EndsWith(".opus", StringComparison.OrdinalIgnoreCase) &&
                    _playingTrack.ReplayGain != null &&
                    string.Equals(_playingTrack.ReplayGain.Source, "r128", StringComparison.OrdinalIgnoreCase))
                {
                    // Display Opus R128 gain relative to +0.0 dB while background DSP keeps the full -23 -> -18 LUFS normalization.
                    displayDb -= 5.0f;
                }
                rgText = string.Format("{0}: {1:+0.0;-0.0;+0.0} dB{2}",
                    src, displayDb, clip);
                rgColor = UiPalette.AccentBright;
            }
            if (rgText != _lastRgText)
            {
                _lastRgText = rgText;
                _rgPillBtn.Text = rgText;
            }
            if (rgColor != _lastRgColor)
            {
                _lastRgColor = rgColor;
                _rgPillBtn.ForeColor = rgColor;
            }
        }

        private void OpenUpdaterDialog()
        {
            using (var dlg = new UpdaterDialog((name, folder) => AddSyncedFolderPlaylist(name, folder)))
            {
                dlg.ShowDialog(this);
            }
        }

        private void AddSyncedFolderPlaylist(string name, string folder)
        {
            var pl = new Playlist { Id = Guid.NewGuid().ToString("N"), Name = name };
            _playlists.Add(pl);
            _activePlaylistIdx = _playlists.Count - 1;
            _settings.ActivePlaylistIndex = _activePlaylistIdx;
            if (!_settings.LibraryFolders.Contains(folder)) _settings.LibraryFolders.Add(folder);
            RefreshPlaylistLists();
            RefreshPlaylistView();
            AddPathsToCurrentPlaylist(new[] { folder });
            AppStore.SaveSettings(_settings);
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
            var asset = installed ? release.FindSetup() : release.FindPortable();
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

        private void BuildTrayIcon()
        {
            _trayMenu.Renderer = _menuRenderer;
            var miShow = new ToolStripMenuItem("Show BarkBark Music") { ForeColor = UiPalette.TextHeading };
            miShow.Click += (s, e) => ShowFromBackground();
            var miPlay = new ToolStripMenuItem("Play / Pause") { ForeColor = UiPalette.TextPrimary };
            miPlay.Click += (s, e) => HandlePipeCommand("toggle", 0);
            var miPrev = new ToolStripMenuItem("Previous") { ForeColor = UiPalette.TextPrimary };
            miPrev.Click += (s, e) => HandlePipeCommand("prev", 0);
            var miNext = new ToolStripMenuItem("Next") { ForeColor = UiPalette.TextPrimary };
            miNext.Click += (s, e) => HandlePipeCommand("next", 0);
            var miStop = new ToolStripMenuItem("Stop") { ForeColor = UiPalette.TextPrimary };
            miStop.Click += (s, e) => HandlePipeCommand("stop", 0);
            var miExit = new ToolStripMenuItem("Exit") { ForeColor = UiPalette.TextPrimary };
            miExit.Click += (s, e) => Close();
            _trayMenu.Items.AddRange(new ToolStripItem[]
            {
                miShow,
                new ToolStripSeparator(),
                miPlay, miPrev, miNext, miStop,
                new ToolStripSeparator(),
                miExit,
            });

            _trayIcon = new NotifyIcon
            {
                Text = App.Name,
                Icon = Icon,
                ContextMenuStrip = _trayMenu,
                Visible = false,
            };
            _trayIcon.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left) ShowFromBackground();
            };
            _trayIcon.DoubleClick += (s, e) => ShowFromBackground();
        }

        private void SyncTaskbarAndTrayState()
        {
            bool embedded = _settings.EmbedInTaskbar && _pipeServer != null && _pipeServer.HasEmbeddedClient;
            bool wantShowInTaskbar = !_hiddenToBackground && !embedded;
            bool wantTray = _hiddenToBackground && !embedded && !PipeControlServer.DisableInTests;
            if (_trayIcon != null && _trayIcon.Visible != wantTray)
                _trayIcon.Visible = wantTray;
            if (!_syncingTaskbar && ShowInTaskbar != wantShowInTaskbar)
            {
                _syncingTaskbar = true;
                try { ShowInTaskbar = wantShowInTaskbar; }
                finally { _syncingTaskbar = false; }
            }
        }

        private void HideToBackground()
        {
            _hiddenToBackground = true;
            Hide();
            SyncTaskbarAndTrayState();
            PushPipeState(true);
        }

        private bool IsWindowForeground()
        {
            if (PipeControlServer.DisableInTests || !IsHandleCreated) return true;
            try { return GetForegroundWindow() == Handle; }
            catch { return false; }
        }

        private void ForceForegroundWindow()
        {
            if (PipeControlServer.DisableInTests || !IsHandleCreated) return;
            const int SW_SHOW = 5, SW_RESTORE = 9;
            const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002;
            const byte VK_MENU = 0x12;
            const uint KEYEVENTF_EXTENDEDKEY = 0x0001, KEYEVENTF_KEYUP = 0x0002;
            IntPtr HWND_TOP = IntPtr.Zero;

            try
            {
                if (IsIconic(Handle)) ShowWindow(Handle, SW_RESTORE);
                else ShowWindow(Handle, SW_SHOW);

                IntPtr fg = GetForegroundWindow();
                uint curTid = GetCurrentThreadId();
                int fgPid;
                uint fgTid = (fg != IntPtr.Zero && fg != Handle && !IsHungAppWindow(fg))
                    ? GetWindowThreadProcessId(fg, out fgPid)
                    : 0;
                bool attached = false;
                try
                {
                    if (fgTid != 0 && fgTid != curTid)
                        attached = AttachThreadInput(curTid, fgTid, true);
                    SetWindowPos(Handle, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE);
                    BringWindowToTop(Handle);
                    SetForegroundWindow(Handle);
                }
                finally
                {
                    if (attached) AttachThreadInput(curTid, fgTid, false);
                }

                if (GetForegroundWindow() != Handle)
                {
                    // Alt tap clears Windows' foreground lock timeout when invoked from a background pipe command.
                    keybd_event(VK_MENU, 0, KEYEVENTF_EXTENDEDKEY, UIntPtr.Zero);
                    keybd_event(VK_MENU, 0, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP, UIntPtr.Zero);
                    SetWindowPos(Handle, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE);
                    BringWindowToTop(Handle);
                    SetForegroundWindow(Handle);
                }
            }
            catch { }
        }

        private void ShowFromBackground()
        {
            _hiddenToBackground = false;
            SyncTaskbarAndTrayState();
            _syncingTaskbar = true;
            try
            {
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                if (!Visible) Show();
            }
            finally { _syncingTaskbar = false; }
            ForceForegroundWindow();
            Activate();
            BringToFront();
            PushPipeState(true);
        }

        private void HandlePipeCommand(string cmd, double value)
        {
            switch ((cmd ?? "").ToLowerInvariant())
            {
                case "toggle":
                    if (_engine.IsActive) TogglePause(); else PlayOrResume();
                    break;
                case "play":
                    if (_engine.IsActive && _engine.IsPaused) TogglePause();
                    else if (!_engine.IsActive) PlayOrResume();
                    break;
                case "pause":
                    if (_engine.IsActive && !_engine.IsPaused) TogglePause();
                    break;
                case "stop": StopPlayback(); break;
                case "prev": PlayPrevious(); break;
                case "next": PlayNext(false); break;
                case "play_now": PlayPendingNextNow(); break;
                case "delay_stop": CancelTrackDelay(); break;
                case "vol_set":
                {
                    float v = Math.Max(0f, Math.Min(1f, (float)value));
                    _isMuted = v <= 0.0005f;
                    if (v > 0.01f) _preMuteVolume = v;
                    _settings.Volume = v;
                    _volumeCtrl.Value = v;
                    UpdateVolumeUi();
                    _engine.SetVolume(v);
                    break;
                }
                case "vol_delta": AdjustVolume((float)value); break;
                case "set_vol_step":
                {
                    int pct = Math.Max(1, Math.Min(25, (int)Math.Round(value)));
                    _settings.VolumeStepPercent = pct;
                    _volumeCtrl.WheelStep = pct / 100f;
                    AppStore.SaveSettings(_settings);
                    PushPipeState(true);
                    break;
                }
                case "set_embed":
                    _settings.EmbedInTaskbar = value >= 0.5;
                    AppStore.SaveSettings(_settings);
                    SyncTaskbarAndTrayState();
                    PushPipeState(true);
                    break;
                case "mute_toggle": ToggleMute(); break;
                case "seek":
                    if (_playingTrack != null)
                    {
                        long posMs = (long)Math.Max(0.0, value);
                        if (_playingTrack.DurationMs > 0 && posMs > _playingTrack.DurationMs) posMs = _playingTrack.DurationMs;
                        try { _engine.Play(_playingTrack.FilePath, posMs); UpdateTransportUi(); } catch { }
                    }
                    break;
                case "show": ShowFromBackground(); break;
                case "hide": HideToBackground(); break;
                case "toggle_window":
                    if (Visible && !_hiddenToBackground && WindowState != FormWindowState.Minimized && IsWindowForeground())
                        HideToBackground();
                    else
                        ShowFromBackground();
                    break;
                case "exit": Close(); return;
            }
            PushPipeState(true);
        }

        private void PushPipeState(bool force)
        {
            var snap = new MusicPipeState
            {
                pid = System.Diagnostics.Process.GetCurrentProcess().Id,
                exe = Application.ExecutablePath ?? "",
                visible = Visible && !_hiddenToBackground && WindowState != FormWindowState.Minimized,
                playing = _engine.IsActive && !_engine.IsPaused,
                paused = _engine.IsActive && _engine.IsPaused,
                title = _playingTrack != null ? (_playingTrack.DisplayTitle ?? "") : "",
                artist = _playingTrack != null ? (_playingTrack.Artist ?? "") : "",
                posMs = _engine.IsActive ? _engine.PositionMs : 0,
                durMs = _playingTrack != null ? _playingTrack.DurationMs : 0,
                volume = _settings.Volume,
                volumeStepPercent = Math.Max(1, Math.Min(25, _settings.VolumeStepPercent)),
                muted = _isMuted,
                delayActive = _delayActive,
                delayRemainingSec = _delayActive ? Math.Max(0.0, (_delayEndUtc - DateTime.UtcNow).TotalSeconds) : 0.0,
                delayEnabled = _settings.TrackDelay != null && _settings.TrackDelay.Enabled,
                embedInTaskbar = _settings.EmbedInTaskbar,
            };
            _pipeSnapshot = snap;

            if (_pipeServer == null) return;
            string key = string.Format("{0}|{1}|{2}|{3}|{4}|{5:0.00}|{6}|{7}|{8}|{9}",
                snap.visible, snap.playing, snap.paused, snap.title, snap.artist,
                snap.volume, snap.muted, snap.delayActive, snap.delayEnabled, snap.embedInTaskbar);
            DateTime now = DateTime.UtcNow;
            bool changed = key != _lastPipeKey;
            bool timedPush = (snap.playing || snap.delayActive) && (now - _lastPipePushUtc).TotalMilliseconds >= 400;
            if (!force && !changed && !timedPush) return;

            _lastPipeKey = key;
            _lastPipePushUtc = now;
            _pipeServer.BroadcastState(snap, force || changed);
        }

        private void RemoveMouseNavFilter()
        {
            if (_mouseNavFilterInstalled)
            {
                _mouseNavFilterInstalled = false;
                try { Application.RemoveMessageFilter(_mouseNavFilter); } catch { }
            }
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            _scanCancel = true;
            _uiTimer.Stop();
            RemoveMouseNavFilter();
            _hotkeys.Dispose();
            if (_pipeServer != null) _pipeServer.Dispose();
            if (_trayIcon != null) { _trayIcon.Visible = false; }
            SavePlaybackPosition();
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
            if (!SkipSaveOnCloseForTest)
            {
                AppStore.SaveSettings(_settings);
                AppStore.SavePlaylists(_playlists);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _uiTimer.Dispose();
                RemoveMouseNavFilter();
                _hotkeys.Dispose();
                _engine.Dispose();
                _trackMenu.Dispose();
                _orderMenu.Dispose();
                _delayMenu.Dispose();
                _trayMenu.Dispose();
                if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); }
                if (_pipeServer != null) _pipeServer.Dispose();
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
