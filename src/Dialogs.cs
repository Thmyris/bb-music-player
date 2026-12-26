using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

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
            BackColor = Color.FromArgb(24, 24, 28);
            ForeColor = Color.FromArgb(238, 238, 242);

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
            ClientSize = new Size(470, 420);
            BackColor = Color.FromArgb(24, 24, 28);
            ForeColor = Color.FromArgb(238, 238, 242);
            Font = new Font("Segoe UI", 9f);

            int y = 14;
            var modeRow = new FlowLayoutPanel
            {
                Location = new Point(14, y),
                Size = new Size(442, 34),
                WrapContents = false,
                BackColor = Color.Transparent,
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
                BackColor = Color.FromArgb(38, 38, 44),
                ForeColor = Color.FromArgb(200, 200, 210),
                Margin = new Padding(4, 2, 0, 0),
            };
            helpBtn.FlatAppearance.BorderColor = Color.FromArgb(80, 80, 92);

            modeRow.Controls.AddRange(new Control[] { rbOff, rbTrack, rbAlbum, rbAuto, helpBtn });
            Controls.Add(modeRow);
            y += 36;

            _autoHelpLabel = new Label
            {
                Text = "Auto uses Album gain when playing in order and switches to Track gain when Shuffle/Random is on (falling back to whichever tag the file has).",
                Location = new Point(16, y),
                Size = new Size(438, 36),
                ForeColor = Color.FromArgb(185, 185, 200),
                BackColor = Color.FromArgb(32, 32, 38),
                Padding = new Padding(6, 4, 6, 4),
                Visible = false,
            };
            Controls.Add(_autoHelpLabel);
            helpBtn.Click += (s, e) => { _autoHelpLabel.Visible = !_autoHelpLabel.Visible; };
            y += 42;

            y = AddPreampRow("Preamp (with RG):", _settings.PreampWithRgDb, v => { _settings.PreampWithRgDb = v; _onChanged(); }, y);
            y = AddPreampRow("Preamp (without RG):", _settings.PreampWithoutRgDb, v => { _settings.PreampWithoutRgDb = v; _onChanged(); }, y);

            var clipCheck = new CheckBox
            {
                Text = "Prevent clipping (peak limit)",
                Checked = _settings.PreventClipping,
                Location = new Point(16, y),
                AutoSize = true,
                ForeColor = Color.FromArgb(238, 238, 242),
            };
            clipCheck.CheckedChanged += (s, e) => { _settings.PreventClipping = clipCheck.Checked; _onChanged(); };
            Controls.Add(clipCheck);
            y += 30;

            var noteLbl = new Label
            {
                Text = "ReplayGain works by looking at the tags inside file metadata. If you want it to work, you have to scan for the type you want to use and apply the tags.\r\nNote: Scanning runs locally on PC via ffmpeg EBU R128.",
                Location = new Point(16, y),
                Size = new Size(438, 52),
                ForeColor = Color.FromArgb(175, 175, 188),
            };
            Controls.Add(noteLbl);
            y += 58;

            // Grouped scan panel
            var scanPanel = new Panel
            {
                Location = new Point(16, y),
                Size = new Size(438, 92),
                BackColor = Color.FromArgb(30, 30, 36),
                BorderStyle = BorderStyle.FixedSingle,
            };

            var scanTypeLbl = new Label
            {
                Text = "Scan type:",
                Location = new Point(10, 14),
                AutoSize = true,
                ForeColor = Color.FromArgb(225, 225, 235),
            };
            var segTrack = new Button { Text = "Track scan", Location = new Point(90, 9), Size = new Size(165, 28), FlatStyle = FlatStyle.Flat };
            var segAlbum = new Button { Text = "Album scan", Location = new Point(255, 9), Size = new Size(165, 28), FlatStyle = FlatStyle.Flat };

            Action refreshSeg = () =>
            {
                bool isTrack = !_settings.ScanAlbumGain;
                segTrack.BackColor = isTrack ? Color.FromArgb(192, 38, 211) : Color.FromArgb(42, 42, 48);
                segTrack.ForeColor = isTrack ? Color.White : Color.FromArgb(180, 180, 190);
                segAlbum.BackColor = !isTrack ? Color.FromArgb(192, 38, 211) : Color.FromArgb(42, 42, 48);
                segAlbum.ForeColor = !isTrack ? Color.White : Color.FromArgb(180, 180, 190);
            };
            segTrack.Click += (s, e) => { _settings.ScanAlbumGain = false; refreshSeg(); _onChanged(); };
            segAlbum.Click += (s, e) => { _settings.ScanAlbumGain = true; refreshSeg(); _onChanged(); };
            refreshSeg();

            var btnScanMissing = new Button
            {
                Text = "Scan Missing",
                Location = new Point(10, 48),
                Size = new Size(202, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(192, 38, 211),
                ForeColor = Color.White,
            };
            btnScanMissing.Click += (s, e) => { _onScan(false); Close(); };

            var btnRescanAll = new Button
            {
                Text = "Rescan All",
                Location = new Point(222, 48),
                Size = new Size(202, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(44, 44, 52),
                ForeColor = Color.White,
            };
            btnRescanAll.Click += (s, e) => { _onScan(true); Close(); };

            scanPanel.Controls.AddRange(new Control[] { scanTypeLbl, segTrack, segAlbum, btnScanMissing, btnRescanAll });
            Controls.Add(scanPanel);

            var closeBtn = new Button
            {
                Text = "Close",
                DialogResult = DialogResult.OK,
                Location = new Point(362, 376),
                Size = new Size(92, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(44, 44, 52),
                ForeColor = Color.White,
            };
            AcceptButton = closeBtn;
            CancelButton = closeBtn;
            Controls.Add(closeBtn);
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
                Location = new Point(16, y + 6),
                Size = new Size(140, 20),
                ForeColor = Color.FromArgb(225, 225, 235),
            };
            var valLbl = new Label
            {
                Text = string.Format("{0:+0.0;-0.0;+0.0} dB", initialDb),
                Location = new Point(386, y + 6),
                Size = new Size(68, 20),
                TextAlign = ContentAlignment.MiddleRight,
                ForeColor = Color.FromArgb(215, 130, 235),
            };
            var tb = new TrackBar
            {
                Minimum = -150,
                Maximum = 150,
                TickFrequency = 30,
                Value = Math.Max(-150, Math.Min(150, (int)Math.Round(initialDb * 10f))),
                Location = new Point(158, y),
                Size = new Size(224, 32),
            };
            tb.ValueChanged += (s, e) =>
            {
                float db = tb.Value / 10f;
                valLbl.Text = string.Format("{0:+0.0;-0.0;+0.0} dB", db);
                onValue(db);
            };
            Controls.Add(lbl);
            Controls.Add(tb);
            Controls.Add(valLbl);
            return y + 36;
        }
    }
}
