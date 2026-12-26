using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using BarkBark;

namespace BBMusicPlayer
{
    /// <summary>
    /// Modern dark rounded toggle switch matching the BarkBark Track Delay UX.
    /// </summary>
    internal sealed class DarkToggleSwitch : Control
    {
        private bool _checked;
        private bool _hover;

        public event Action<bool> CheckedChanged;

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                Invalidate();
            }
        }

        public DarkToggleSwitch()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Size = new Size(Gfx.S(46), Gfx.S(25));
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (!Enabled) return;
            _checked = !_checked;
            Invalidate();
            var h = CheckedChanged;
            if (h != null) h(_checked);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            var track = new RectangleF(0.5f, 0.5f, w - 1.5f, h - 1.5f);
            Color onCol = _hover ? Color.FromArgb(212, 58, 232) : UiPalette.Accent;
            Color offCol = _hover ? Color.FromArgb(88, 88, 102) : Color.FromArgb(66, 66, 78);
            Color fill = Enabled ? (_checked ? onCol : offCol) : Color.FromArgb(44, 44, 52);

            using (var b = new SolidBrush(fill))
                Gfx.FillRound(g, b, track, track.Height / 2f);

            float pad = Math.Max(3f, Gfx.S(3));
            float knob = h - pad * 2f;
            float kx = _checked ? (w - pad - knob) : pad;
            using (var kb = new SolidBrush(Enabled ? Color.White : Color.FromArgb(140, 140, 150)))
                g.FillEllipse(kb, kx, pad, knob, knob);
        }
    }

    /// <summary>
    /// Rounded preset pill button (15s, 3m, 10m, 15m) for TrackDelayDialog.
    /// </summary>
    internal sealed class PresetPill : Control
    {
        private bool _active;
        private bool _hover;

        public int Seconds { get; set; }

        public bool Active
        {
            get { return _active; }
            set { if (_active != value) { _active = value; Invalidate(); } }
        }

        public PresetPill(string text, int seconds)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Text = text;
            Seconds = seconds;
            Font = new Font("Segoe UI Semibold", 8.75f);
            Height = Gfx.S(32);
            Cursor = Cursors.Hand;
            BackColor = UiPalette.BgSurface;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, ClientSize.Width - 1.5f, ClientSize.Height - 1.5f);
            Color fill;
            Color fg;
            if (!Enabled)
            {
                fill = Color.FromArgb(34, 34, 42);
                fg = UiPalette.TextMuted;
            }
            else if (_active)
            {
                fill = Color.FromArgb(240, 240, 246);
                fg = Color.FromArgb(18, 18, 22);
            }
            else
            {
                fill = _hover ? Color.FromArgb(58, 58, 72) : Color.FromArgb(44, 44, 55);
                fg = UiPalette.TextHeading;
            }
            using (var b = new SolidBrush(fill))
                Gfx.FillRound(g, b, r, r.Height / 2f);
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    /// <summary>
    /// Dark "Pause after track" dialog modeled after the BarkBark YouTube Track Delay extension:
    /// master toggle, fixed delay in seconds + quick presets (15s / 3m / 10m / 15m),
    /// random delay min..max toggle, live countdown banner when waiting, and auto-save.
    /// </summary>
    public sealed class TrackDelayDialog : Form
    {
        private static readonly int[] Presets = { 15, 180, 600, 900 };
        private static readonly string[] PresetLabels = { "15s", "3m", "10m", "15m" };

        private readonly TrackDelaySettings _settings;
        private readonly Action _onChanged;
        private readonly Func<double?> _getRemainingSec;
        private readonly Action _onPlayNow;
        private readonly Action _onCancelWait;

        private readonly DarkToggleSwitch _enabledToggle;
        private readonly DarkToggleSwitch _randomToggle;
        private readonly Label _summaryLbl;
        private readonly Panel _fixedCard;
        private readonly Panel _randomCard;
        private readonly TextBox _delayBox;
        private readonly TextBox _minBox;
        private readonly TextBox _maxBox;
        private readonly PresetPill[] _presetPills = new PresetPill[Presets.Length];
        private readonly Label _statusLbl;
        private readonly Button _closeBtn;
        private readonly Panel _countdownCard;
        private readonly Label _countdownLbl;
        private readonly Timer _refreshTimer;
        private bool _updatingUi;
        private bool _savedFlash;
        private int _savedTicks;

        public TrackDelayDialog(
            TrackDelaySettings settings,
            Action onChanged,
            Func<double?> getRemainingSec,
            Action onPlayNow,
            Action onCancelWait)
        {
            _settings = settings ?? new TrackDelaySettings();
            _settings.Normalize();
            _onChanged = onChanged;
            _getRemainingSec = getRemainingSec;
            _onPlayNow = onPlayNow;
            _onCancelWait = onCancelWait;

            Text = "Pause after track";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = UiPalette.BgWindow;
            ForeColor = UiPalette.TextPrimary;
            Font = new Font("Segoe UI", 9f);
            HandleCreated += (s, e) => Theme.Current.ApplyTitleBar(Handle);

            int pad = S(18);
            int w = S(390);
            int innerW = w - pad * 2;
            int y = S(16);

            // Header row: Title + Summary + Master toggle
            var titleLbl = new Label
            {
                Text = "Pause after track",
                Location = new Point(pad, y),
                Size = new Size(innerW - S(60), S(24)),
                ForeColor = UiPalette.TextHeading,
                Font = new Font("Segoe UI Semibold", 11.5f),
            };
            _summaryLbl = new Label
            {
                Text = "",
                Location = new Point(pad, y + S(24)),
                Size = new Size(innerW - S(60), S(18)),
                ForeColor = UiPalette.TextSecondary,
                Font = new Font("Segoe UI", 8.5f),
            };
            _enabledToggle = new DarkToggleSwitch
            {
                Location = new Point(w - pad - S(46), y + S(9)),
            };
            _enabledToggle.CheckedChanged += v => SaveFromUi();
            Controls.AddRange(new Control[] { titleLbl, _summaryLbl, _enabledToggle });
            y += S(54);

            // Countdown card (visible when waiting between tracks)
            _countdownCard = MakeCard(pad, y, innerW, S(48));
            _countdownLbl = new Label
            {
                Text = "",
                Location = new Point(S(14), S(12)),
                Size = new Size(innerW - S(168), S(24)),
                ForeColor = UiPalette.AccentBright,
                Font = new Font("Segoe UI Semibold", 9.5f),
                TextAlign = ContentAlignment.MiddleLeft,
                BackColor = UiPalette.BgSurface,
            };
            var playNowBtn = DialogUi.MakeButton("Play Now", new Point(innerW - S(150), S(10)), new Size(S(74), S(28)), true);
            playNowBtn.Click += (s, e) => { if (_onPlayNow != null) _onPlayNow(); UpdateCountdownBanner(); };
            var cancelWaitBtn = DialogUi.MakeButton("Stop", new Point(innerW - S(70), S(10)), new Size(S(58), S(28)), false);
            cancelWaitBtn.Click += (s, e) => { if (_onCancelWait != null) _onCancelWait(); UpdateCountdownBanner(); };
            _countdownCard.Controls.AddRange(new Control[] { _countdownLbl, playNowBtn, cancelWaitBtn });
            Controls.Add(_countdownCard);

            bool hasCountdown = _getRemainingSec != null && _getRemainingSec().HasValue;
            _countdownCard.Visible = hasCountdown;
            if (hasCountdown) y += _countdownCard.Height + S(12);

            // Fixed delay card
            _fixedCard = MakeCard(pad, y, innerW, S(126));
            var fixedTitle = new Label
            {
                Text = "Fixed delay",
                Location = new Point(S(14), S(12)),
                AutoSize = true,
                ForeColor = UiPalette.TextHeading,
                Font = new Font("Segoe UI Semibold", 9.5f),
                BackColor = UiPalette.BgSurface,
            };
            var delayWrap = MakeInputBox(S(14), S(38), innerW - S(28), S(36), "seconds", out _delayBox);
            _delayBox.TextChanged += (s, e) => { if (!_updatingUi) TryAutoSave(); };
            _delayBox.Leave += (s, e) => SaveFromUi();

            int pillGap = S(8);
            int pillW = (innerW - S(28) - pillGap * (Presets.Length - 1)) / Presets.Length;
            for (int i = 0; i < Presets.Length; i++)
            {
                int sec = Presets[i];
                var pill = new PresetPill(PresetLabels[i], sec)
                {
                    Location = new Point(S(14) + i * (pillW + pillGap), S(82)),
                    Width = pillW,
                };
                pill.Click += (s, e) =>
                {
                    if (!_fixedCard.Enabled) return;
                    _updatingUi = true;
                    _delayBox.Text = sec.ToString();
                    _updatingUi = false;
                    SaveFromUi();
                };
                _presetPills[i] = pill;
                _fixedCard.Controls.Add(pill);
            }
            _fixedCard.Controls.AddRange(new Control[] { fixedTitle, delayWrap });
            Controls.Add(_fixedCard);
            y += _fixedCard.Height + S(12);

            // Random delay card
            _randomCard = MakeCard(pad, y, innerW, S(104));
            var randTitle = new Label
            {
                Text = "Random delay",
                Location = new Point(S(14), S(12)),
                AutoSize = true,
                ForeColor = UiPalette.TextHeading,
                Font = new Font("Segoe UI Semibold", 9.5f),
                BackColor = UiPalette.BgSurface,
            };
            var randSub = new Label
            {
                Text = "New pick for every track",
                Location = new Point(S(14), S(32)),
                AutoSize = true,
                ForeColor = UiPalette.TextMuted,
                Font = new Font("Segoe UI", 8.25f),
                BackColor = UiPalette.BgSurface,
            };
            _randomToggle = new DarkToggleSwitch
            {
                Location = new Point(innerW - S(14) - S(46), S(14)),
            };
            _randomToggle.CheckedChanged += v => SaveFromUi();

            int boxW = S(98);
            var minWrap = MakeInputBox(S(14), S(56), boxW, S(34), "", out _minBox);
            var toLbl = new Label
            {
                Text = "to",
                Location = new Point(S(14) + boxW + S(8), S(62)),
                Size = new Size(S(24), S(20)),
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = UiPalette.TextMuted,
                BackColor = UiPalette.BgSurface,
            };
            var maxWrap = MakeInputBox(S(14) + boxW + S(40), S(56), boxW, S(34), "", out _maxBox);
            var secLbl = new Label
            {
                Text = "seconds",
                Location = new Point(S(14) + boxW * 2 + S(48), S(62)),
                Size = new Size(S(64), S(20)),
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = UiPalette.TextSecondary,
                BackColor = UiPalette.BgSurface,
            };
            _minBox.TextChanged += (s, e) => { if (!_updatingUi) TryAutoSave(); };
            _maxBox.TextChanged += (s, e) => { if (!_updatingUi) TryAutoSave(); };
            _minBox.Leave += (s, e) => SaveFromUi();
            _maxBox.Leave += (s, e) => SaveFromUi();

            _randomCard.Controls.AddRange(new Control[] { randTitle, randSub, _randomToggle, minWrap, toLbl, maxWrap, secLbl });
            Controls.Add(_randomCard);
            y += _randomCard.Height + S(14);

            // Footer: auto-save hint + Close button
            _statusLbl = new Label
            {
                Text = "Changes save automatically.",
                Location = new Point(pad, y + S(6)),
                Size = new Size(innerW - S(90), S(20)),
                ForeColor = UiPalette.TextMuted,
                Font = new Font("Segoe UI", 8.25f),
            };
            _closeBtn = DialogUi.MakeButton("Close", new Point(w - pad - S(78), y), new Size(S(78), S(30)), false);
            _closeBtn.DialogResult = DialogResult.OK;
            AcceptButton = _closeBtn;
            CancelButton = _closeBtn;
            Controls.AddRange(new Control[] { _statusLbl, _closeBtn });

            ClientSize = new Size(w, y + S(30) + S(16));

            RenderFromSettings();
            UpdateCountdownBanner();

            _refreshTimer = new Timer { Interval = 250 };
            _refreshTimer.Tick += (s, e) =>
            {
                UpdateCountdownBanner();
                if (_savedFlash)
                {
                    _savedTicks++;
                    if (_savedTicks >= 4)
                    {
                        _savedFlash = false;
                        _statusLbl.Text = "Changes save automatically.";
                        _statusLbl.ForeColor = UiPalette.TextMuted;
                    }
                }
            };
            Shown += (s, e) => _refreshTimer.Start();
            FormClosed += (s, e) => _refreshTimer.Stop();
        }

        private static int S(float px) { return Dpi.Px(px); }

        private static Panel MakeCard(int x, int y, int w, int h)
        {
            var p = new Panel
            {
                Location = new Point(x, y),
                Size = new Size(w, h),
                BackColor = UiPalette.BgSurface,
            };
            p.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var r = new RectangleF(0.5f, 0.5f, p.Width - 1.5f, p.Height - 1.5f);
                using (var pen = new Pen(UiPalette.Border))
                    Gfx.DrawRound(e.Graphics, pen, r, Gfx.S(8));
            };
            return p;
        }

        private static Panel MakeInputBox(int x, int y, int w, int h, string suffix, out TextBox tb)
        {
            var wrap = new Panel
            {
                Location = new Point(x, y),
                Size = new Size(w, h),
                BackColor = UiPalette.BgWindow,
            };
            wrap.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var r = new RectangleF(0.5f, 0.5f, wrap.Width - 1.5f, wrap.Height - 1.5f);
                using (var pen = new Pen(UiPalette.Border))
                    Gfx.DrawRound(e.Graphics, pen, r, Gfx.S(6));
            };
            int suffixW = string.IsNullOrEmpty(suffix) ? 0 : S(62);
            var box = new TextBox
            {
                BorderStyle = BorderStyle.None,
                BackColor = UiPalette.BgWindow,
                ForeColor = UiPalette.TextHeading,
                Font = new Font("Segoe UI Semibold", 10.5f),
                Location = new Point(S(10), (h - S(19)) / 2),
                Width = Math.Max(S(30), w - S(20) - suffixW),
            };
            box.KeyPress += (s, e) =>
            {
                if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar)) e.Handled = true;
            };
            wrap.Controls.Add(box);
            if (!string.IsNullOrEmpty(suffix))
            {
                var lbl = new Label
                {
                    Text = suffix,
                    Location = new Point(w - suffixW - S(8), (h - S(18)) / 2),
                    Size = new Size(suffixW, S(18)),
                    TextAlign = ContentAlignment.MiddleRight,
                    ForeColor = UiPalette.TextMuted,
                    BackColor = UiPalette.BgWindow,
                    Font = new Font("Segoe UI", 8.5f),
                };
                wrap.Controls.Add(lbl);
            }
            tb = box;
            return wrap;
        }

        private void RenderFromSettings()
        {
            _updatingUi = true;
            _enabledToggle.Checked = _settings.Enabled;
            _randomToggle.Checked = _settings.RandomEnabled;
            _delayBox.Text = _settings.DelaySeconds.ToString();
            _minBox.Text = _settings.RandomMinSeconds.ToString();
            _maxBox.Text = _settings.RandomMaxSeconds.ToString();

            bool fixedActive = !_settings.RandomEnabled;
            _delayBox.Enabled = fixedActive;
            _delayBox.ForeColor = fixedActive ? UiPalette.TextHeading : UiPalette.TextMuted;
            foreach (var p in _presetPills)
            {
                p.Enabled = fixedActive;
                p.Active = p.Seconds == _settings.DelaySeconds;
            }
            _minBox.Enabled = _settings.RandomEnabled;
            _maxBox.Enabled = _settings.RandomEnabled;
            _minBox.ForeColor = _settings.RandomEnabled ? UiPalette.TextHeading : UiPalette.TextMuted;
            _maxBox.ForeColor = _settings.RandomEnabled ? UiPalette.TextHeading : UiPalette.TextMuted;

            _summaryLbl.Text = _settings.Summary();
            _summaryLbl.ForeColor = _settings.Enabled ? UiPalette.AccentBright : UiPalette.TextMuted;
            _updatingUi = false;
        }

        private static int ParseSeconds(string text, int fallback)
        {
            int v;
            if (int.TryParse((text ?? "").Trim(), out v)) return TrackDelaySettings.ClampSeconds(v);
            return fallback;
        }

        private void TryAutoSave()
        {
            int d, mn, mx;
            if (!int.TryParse((_delayBox.Text ?? "").Trim(), out d)) return;
            if (!int.TryParse((_minBox.Text ?? "").Trim(), out mn)) return;
            if (!int.TryParse((_maxBox.Text ?? "").Trim(), out mx)) return;
            _settings.Enabled = _enabledToggle.Checked;
            _settings.RandomEnabled = _randomToggle.Checked;
            _settings.DelaySeconds = TrackDelaySettings.ClampSeconds(d);
            _settings.RandomMinSeconds = TrackDelaySettings.ClampSeconds(mn);
            _settings.RandomMaxSeconds = TrackDelaySettings.ClampSeconds(mx);
            if (_settings.RandomMinSeconds <= _settings.RandomMaxSeconds)
            {
                NotifySaved(false);
            }
        }

        private void SaveFromUi()
        {
            _settings.Enabled = _enabledToggle.Checked;
            _settings.RandomEnabled = _randomToggle.Checked;
            _settings.DelaySeconds = ParseSeconds(_delayBox.Text, _settings.DelaySeconds);
            _settings.RandomMinSeconds = ParseSeconds(_minBox.Text, _settings.RandomMinSeconds);
            _settings.RandomMaxSeconds = ParseSeconds(_maxBox.Text, _settings.RandomMaxSeconds);
            _settings.Normalize();
            NotifySaved(true);
        }

        private void NotifySaved(bool rerenderInputs)
        {
            if (rerenderInputs) RenderFromSettings();
            else
            {
                _summaryLbl.Text = _settings.Summary();
                _summaryLbl.ForeColor = _settings.Enabled ? UiPalette.AccentBright : UiPalette.TextMuted;
                foreach (var p in _presetPills) p.Active = p.Seconds == _settings.DelaySeconds;
            }
            if (_onChanged != null) _onChanged();
            _statusLbl.Text = "Saved";
            _statusLbl.ForeColor = UiPalette.AccentBright;
            _savedFlash = true;
            _savedTicks = 0;
        }

        private void UpdateCountdownBanner()
        {
            if (_getRemainingSec == null) return;
            var rem = _getRemainingSec();
            bool show = rem.HasValue && rem.Value > 0;
            if (show) _countdownLbl.Text = "Next track in " + TrackDelaySettings.FormatCountdown(rem.Value);
            if (_countdownCard.Visible != show)
            {
                _countdownCard.Visible = show;
                int y = S(16) + S(54);
                if (show)
                {
                    _countdownCard.Top = y;
                    y += _countdownCard.Height + S(12);
                }
                _fixedCard.Top = y;
                y += _fixedCard.Height + S(12);
                _randomCard.Top = y;
                y += _randomCard.Height + S(14);
                _statusLbl.Top = y + S(6);
                _closeBtn.Top = y;
                ClientSize = new Size(ClientSize.Width, y + S(30) + S(16));
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _refreshTimer.Dispose();
            base.Dispose(disposing);
        }
    }
}
