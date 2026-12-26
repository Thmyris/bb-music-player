using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using BarkBark;

namespace BBMusicPlayer
{
    public static class RecycleBinHelper
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

        public static bool SendToRecycleBin(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return false;
            var op = new SHFILEOPSTRUCT
            {
                wFunc = 0x0003, // FO_DELETE
                pFrom = filePath + "\0\0",
                fFlags = 0x0040 | 0x0010 | 0x0004, // FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT
            };
            return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
        }
    }

    /// <summary>
    /// Safe 3-second cooldown Recycle Bin delete confirmation dialog:
    /// No on the far left, fixed-width Yes (3s) -> Yes on the far right.
    /// </summary>
    public sealed class SafeDeleteConfirmDialog : Form
    {
        private readonly Button _yesBtn;
        private readonly Timer _timer;
        private int _remainingTenths = 30;

        public SafeDeleteConfirmDialog(Track track)
        {
            Text = "Delete file to Recycle Bin?";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(420, 165);
            BackColor = UiPalette.BgWindow;
            ForeColor = UiPalette.TextPrimary;
            HandleCreated += (s, e) => Theme.Current.ApplyTitleBar(Handle);

            var titleLbl = new Label
            {
                Text = track != null ? track.DisplayTitle : "",
                Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                ForeColor = Color.White,
                Location = new Point(16, 16),
                Size = new Size(388, 24),
                AutoEllipsis = true,
            };

            var infoLbl = new Label
            {
                Text = "Moves this audio file to the Windows Recycle Bin and removes it from the current playlist.",
                Font = new Font("Segoe UI", 9f),
                ForeColor = Color.FromArgb(170, 170, 180),
                Location = new Point(16, 46),
                Size = new Size(388, 44),
            };

            var noBtn = new Button
            {
                Text = "No",
                DialogResult = DialogResult.Cancel,
                Location = new Point(16, 114),
                Size = new Size(92, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(42, 42, 48),
                ForeColor = Color.White,
                UseVisualStyleBackColor = false,
            };
            noBtn.FlatAppearance.BorderColor = Color.FromArgb(80, 80, 90);

            _yesBtn = new Button
            {
                Text = "Yes (3s)",
                DialogResult = DialogResult.OK,
                Enabled = false,
                Location = new Point(288, 114),
                Size = new Size(116, 34),
                TextAlign = ContentAlignment.MiddleCenter,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(185, 38, 48),
                ForeColor = Color.White,
                UseVisualStyleBackColor = false,
            };
            _yesBtn.FlatAppearance.BorderColor = Color.FromArgb(210, 60, 70);

            CancelButton = noBtn;
            Controls.Add(titleLbl);
            Controls.Add(infoLbl);
            Controls.Add(noBtn);
            Controls.Add(_yesBtn);

            _timer = new Timer { Interval = 100 };
            _timer.Tick += (s, e) =>
            {
                _remainingTenths--;
                if (_remainingTenths <= 0)
                {
                    _timer.Stop();
                    _yesBtn.Text = "Yes";
                    _yesBtn.Enabled = true;
                }
                else
                {
                    int sec = (_remainingTenths + 9) / 10;
                    _yesBtn.Text = "Yes (" + sec + "s)";
                }
            };
            Shown += (s, e) => _timer.Start();
            FormClosed += (s, e) => _timer.Stop();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _timer.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// ReplayGain 2.0 settings & PC ffmpeg scanner dialog matching the BarkBark ReplayGain UX:
    /// Track (recommended) default, +0.0 dB without-RG default, Auto ? help, segmented Track/Album scan toggle.
    /// </summary>
    public sealed class ReplayGainSettingsDialog : Form
    {
        private readonly ReplayGainSettings _settings;
        private readonly Action _onChanged;
        private readonly Action<bool> _onScan; // forceRescan
        private readonly Label _autoHelpLabel;

        public ReplayGainSettingsDialog(ReplayGainSettings settings, Action onChanged, Action<bool> onScan)
        {
            _settings = settings;
            _onChanged = onChanged;
            _onScan = onScan;

            Text = "ReplayGain Settings";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            int dlgW = 500;
            ClientSize = new Size(dlgW, 440);
            BackColor = UiPalette.BgWindow;
            ForeColor = UiPalette.TextPrimary;
            Font = new Font("Segoe UI", 9f);
            HandleCreated += (s, e) => Theme.Current.ApplyTitleBar(Handle);

            int y = 14;
            var modeRow = new FlowLayoutPanel
            {
                Location = new Point(14, y),
                Size = new Size(dlgW - 28, 34),
                WrapContents = false,
                BackColor = UiPalette.BgWindow,
            };

            var rbOff = MakeModeRadio("Off", ReplayGainMode.Off);
            var rbTrack = MakeModeRadio("Track (recommended)", ReplayGainMode.Track);
            var rbAlbum = MakeModeRadio("Album", ReplayGainMode.Album);
            var rbAuto = MakeModeRadio("Auto", ReplayGainMode.Auto);

            var helpBtn = new Button
            {
                Text = "?",
                Size = new Size(26, 26),
                FlatStyle = FlatStyle.Flat,
                BackColor = UiPalette.BgSurfaceAlt,
                ForeColor = UiPalette.TextPrimary,
                Margin = new Padding(4, 2, 0, 0),
                UseVisualStyleBackColor = false,
            };
            helpBtn.FlatAppearance.BorderColor = UiPalette.Border;

            modeRow.Controls.AddRange(new Control[] { rbOff, rbTrack, rbAlbum, rbAuto, helpBtn });
            Controls.Add(modeRow);
            y += 38;

            _autoHelpLabel = new Label
            {
                Text = "Auto uses Album gain when playing in order and switches to Track gain when Shuffle/Random is on (falling back to whichever tag the file has).",
                Location = new Point(16, y),
                Size = new Size(448, 38),
                ForeColor = UiPalette.TextSecondary,
                BackColor = UiPalette.BgSurface,
                Padding = new Padding(6, 4, 6, 4),
                Visible = false,
            };
            Controls.Add(_autoHelpLabel);
            y += 44;

            y = AddPreampRow("Preamp (with RG):", _settings.PreampWithRgDb, v => { _settings.PreampWithRgDb = v; _onChanged(); }, y);
            y = AddPreampRow("Preamp (without RG):", _settings.PreampWithoutRgDb, v => { _settings.PreampWithoutRgDb = v; _onChanged(); }, y);

            var clipCheck = new CheckBox
            {
                Text = "Prevent clipping (peak limit)",
                Checked = _settings.PreventClipping,
                Location = new Point(16, y + 2),
                AutoSize = true,
                ForeColor = UiPalette.TextPrimary,
                BackColor = UiPalette.BgWindow,
            };
            clipCheck.CheckedChanged += (s, e) => { _settings.PreventClipping = clipCheck.Checked; _onChanged(); };
            Controls.Add(clipCheck);
            y += 30;

            var noteLbl = new Label
            {
                Text = "ReplayGain works by looking at the tags inside file metadata. If you want it to work, you have to scan for the type you want to use and apply the tags.\r\nNote: Scanning runs locally on PC via ffmpeg EBU R128.",
                Location = new Point(16, y),
                Size = new Size(dlgW - 32, 80),
                ForeColor = UiPalette.TextMuted,
                BackColor = UiPalette.BgWindow,
            };
            Controls.Add(noteLbl);
            y += 86;

            // Grouped scan panel
            var scanPanel = new Panel
            {
                Location = new Point(16, y),
                Size = new Size(dlgW - 32, 92),
                BackColor = UiPalette.BgSurface,
            };
            scanPanel.Paint += (s, e) =>
            {
                using (var p = new Pen(UiPalette.Border))
                    e.Graphics.DrawRectangle(p, 0, 0, scanPanel.Width - 1, scanPanel.Height - 1);
            };

            var scanTypeLbl = new Label
            {
                Text = "Scan type:",
                Location = new Point(10, 14),
                AutoSize = true,
                ForeColor = UiPalette.TextSecondary,
                BackColor = UiPalette.BgSurface,
            };
            int segW = (scanPanel.Width - 106) / 2;
            var segTrack = new Button { Text = "Track scan", Location = new Point(92, 9), Size = new Size(segW, 28), FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false };
            var segAlbum = new Button { Text = "Album scan", Location = new Point(92 + segW + 4, 9), Size = new Size(segW, 28), FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false };

            Action refreshSeg = () =>
            {
                bool isTrack = !_settings.ScanAlbumGain;
                segTrack.BackColor = isTrack ? UiPalette.Accent : UiPalette.BgSurfaceAlt;
                segTrack.ForeColor = isTrack ? Color.White : UiPalette.TextSecondary;
                segTrack.FlatAppearance.BorderColor = isTrack ? UiPalette.Accent : UiPalette.Border;
                segAlbum.BackColor = !isTrack ? UiPalette.Accent : UiPalette.BgSurfaceAlt;
                segAlbum.ForeColor = !isTrack ? Color.White : UiPalette.TextSecondary;
                segAlbum.FlatAppearance.BorderColor = !isTrack ? UiPalette.Accent : UiPalette.Border;
            };
            segTrack.Click += (s, e) => { _settings.ScanAlbumGain = false; refreshSeg(); _onChanged(); };
            segAlbum.Click += (s, e) => { _settings.ScanAlbumGain = true; refreshSeg(); _onChanged(); };
            refreshSeg();

            int actW = (scanPanel.Width - 30) / 2;
            var btnScanMissing = new Button
            {
                Text = "Scan Missing",
                Location = new Point(10, 48),
                Size = new Size(actW, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = UiPalette.Accent,
                ForeColor = Color.White,
                UseVisualStyleBackColor = false,
            };
            btnScanMissing.FlatAppearance.BorderColor = UiPalette.Accent;
            btnScanMissing.Click += (s, e) => { _onScan(false); Close(); };

            var btnRescanAll = new Button
            {
                Text = "Rescan All",
                Location = new Point(10 + actW + 10, 48),
                Size = new Size(actW, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = UiPalette.BgSurfaceAlt,
                ForeColor = Color.White,
                UseVisualStyleBackColor = false,
            };
            btnRescanAll.FlatAppearance.BorderColor = UiPalette.Border;
            btnRescanAll.Click += (s, e) => { _onScan(true); Close(); };

            scanPanel.Controls.AddRange(new Control[] { scanTypeLbl, segTrack, segAlbum, btnScanMissing, btnRescanAll });
            Controls.Add(scanPanel);

            y += scanPanel.Height + 14;
            var closeBtn = new Button
            {
                Text = "Close",
                DialogResult = DialogResult.OK,
                Location = new Point(dlgW - 16 - 92, y),
                Size = new Size(92, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = UiPalette.BgSurfaceAlt,
                ForeColor = Color.White,
                UseVisualStyleBackColor = false,
            };
            closeBtn.FlatAppearance.BorderColor = UiPalette.Border;
            AcceptButton = closeBtn;
            CancelButton = closeBtn;
            Controls.Add(closeBtn);
            ClientSize = new Size(dlgW, y + 44);

            helpBtn.Click += (s, e) => { _autoHelpLabel.Visible = !_autoHelpLabel.Visible; };
        }

        private RadioButton MakeModeRadio(string text, ReplayGainMode mode)
        {
            var rb = new RadioButton
            {
                Text = text,
                Checked = _settings.Mode == mode,
                AutoSize = true,
                ForeColor = Color.FromArgb(238, 238, 242),
                Margin = new Padding(2, 5, 8, 2),
            };
            rb.CheckedChanged += (s, e) =>
            {
                if (rb.Checked)
                {
                    _settings.Mode = mode;
                    _onChanged();
                }
            };
            return rb;
        }

        private int AddPreampRow(string label, float initialDb, Action<float> onValue, int y)
        {
            var lbl = new Label
            {
                Text = label,
                Location = new Point(16, y + 3),
                Size = new Size(166, 20),
                ForeColor = UiPalette.TextPrimary,
                BackColor = UiPalette.BgWindow,
            };
            var valLbl = new Label
            {
                Text = string.Format("{0:+0.0;-0.0;+0.0} dB", initialDb),
                Location = new Point(414, y + 3),
                Size = new Size(70, 20),
                TextAlign = ContentAlignment.MiddleRight,
                ForeColor = UiPalette.AccentBright,
                BackColor = UiPalette.BgWindow,
            };
            var slider = new DarkPreampSlider(initialDb)
            {
                Location = new Point(184, y + 1),
                Size = new Size(224, 24),
            };
            slider.DbChanged += db =>
            {
                valLbl.Text = string.Format("{0:+0.0;-0.0;+0.0} dB", db);
                onValue(db);
            };
            Controls.Add(lbl);
            Controls.Add(slider);
            Controls.Add(valLbl);
            return y + 34;
        }

        private sealed class DarkPreampSlider : Control
        {
            private float _db;
            private bool _dragging;
            private bool _hover;

            public event Action<float> DbChanged;

            public DarkPreampSlider(float initialDb)
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                         ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                _db = Math.Max(-15f, Math.Min(15f, initialDb));
                BackColor = UiPalette.BgWindow;
                Cursor = Cursors.Hand;
            }

            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button == MouseButtons.Left) { _dragging = true; UpdateFromX(e.X); }
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (_dragging) UpdateFromX(e.X);
            }

            protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _dragging = false; Invalidate(); }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                base.OnMouseWheel(e);
                SetDb(_db + (e.Delta > 0 ? 0.5f : -0.5f));
            }

            private void UpdateFromX(int x)
            {
                int pad = 6;
                int span = Math.Max(1, ClientSize.Width - pad * 2);
                float frac = Math.Max(0f, Math.Min(1f, (x - pad) / (float)span));
                float raw = -15f + frac * 30f;
                SetDb((float)(Math.Round(raw * 2f) / 2.0));
            }

            private void SetDb(float db)
            {
                float clamped = Math.Max(-15f, Math.Min(15f, db));
                if (Math.Abs(clamped - _db) > 0.01f)
                {
                    _db = clamped;
                    Invalidate();
                    var h = DbChanged;
                    if (h != null) h(_db);
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(BackColor);
                int pad = 6;
                int span = Math.Max(1, ClientSize.Width - pad * 2);
                float trackH = 4f;
                float trackY = (ClientSize.Height - trackH) / 2f;
                float centerX = pad + span * 0.5f;
                float knobX = pad + ((_db + 15f) / 30f) * span;

                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var bg = new SolidBrush(Color.FromArgb(46, 46, 62)))
                    Gfx.FillRound(g, bg, new RectangleF(pad, trackY, span, trackH), 2f);

                float fillL = Math.Min(centerX, knobX);
                float fillW = Math.Abs(knobX - centerX);
                if (fillW > 1f)
                {
                    using (var ab = new SolidBrush(UiPalette.Accent))
                        Gfx.FillRound(g, ab, new RectangleF(fillL, trackY, fillW, trackH), 2f);
                }

                // Ticks at -15, -10, -5, 0, +5, +10, +15 dB
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
                using (var tp = new Pen(Color.FromArgb(80, 82, 102)))
                {
                    for (int i = 0; i <= 6; i++)
                    {
                        int tx = pad + (int)Math.Round(span * (i / 6.0));
                        int th = (i == 3) ? 4 : 2;
                        int y0 = (int)Math.Ceiling(trackY + trackH) + 2;
                        g.DrawLine(tp, tx, y0, tx, Math.Min(ClientSize.Height - 1, y0 + th));
                    }
                }

                // Vertical line handle
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                float bw = (_hover || _dragging) ? 4f : 3f;
                float bh = 16f;
                using (var hb = new SolidBrush((_hover || _dragging) ? UiPalette.AccentBright : Color.White))
                    Gfx.FillRound(g, hb, new RectangleF(knobX - bw / 2f, (ClientSize.Height - bh) / 2f, bw, bh), bw / 2f);
            }
        }
    }
}
