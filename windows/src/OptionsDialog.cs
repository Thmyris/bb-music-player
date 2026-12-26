using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using BarkBark;

namespace BBMusicPlayer
{
    /// <summary>
    /// Dark Options dialog for appearance, layout switching, and spectrum bar count.
    /// Global hotkeys live in the separate GlobalHotkeysDialog.
    /// </summary>
    public sealed class OptionsDialog : Form
    {
        private readonly AppSettings _settings;
        private readonly Action _onApplied;
        private readonly Func<FolderStats> _statsProvider;
        private readonly Action _onChangeFolder;
        private readonly Action _onRescanFolder;
        private readonly Action _onOpenFolder;
        private readonly RadioButton _rbFoobar;
        private readonly RadioButton _rbModern;
        private readonly ComboBox _barCombo;
        private readonly CheckBox _chkEmbedTaskbar;
        private Label _folderPathLbl;
        private Label _folderStatsLbl;
        private Button _folderRescanBtn;
        private Button _folderOpenBtn;

        public OptionsDialog(AppSettings settings, Action onApplied)
            : this(settings, onApplied, null, null, null, null) { }

        public OptionsDialog(
            AppSettings settings,
            Action onApplied,
            Func<FolderStats> statsProvider,
            Action onChangeFolder,
            Action onRescanFolder,
            Action onOpenFolder)
        {
            _settings = settings;
            _onApplied = onApplied;
            _statsProvider = statsProvider;
            _onChangeFolder = onChangeFolder;
            _onRescanFolder = onRescanFolder;
            _onOpenFolder = onOpenFolder;

            Text = "Options";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(S(540), S(384));
            BackColor = UiPalette.BgWindow;
            ForeColor = UiPalette.TextPrimary;
            Font = new Font("Segoe UI", 9f);
            HandleCreated += (s, e) =>
            {
                Theme.Current.ApplyTitleBar(Handle);
                Theme.Current.ApplyControl(_barCombo);
            };

            int pad = S(18);
            int innerW = ClientSize.Width - pad * 2;
            int y = S(16);

            Controls.Add(DialogUi.SectionLabel("MUSIC FOLDER", pad, y, innerW));
            y += S(24);

            var folderBox = new Panel
            {
                Location = new Point(pad, y),
                Size = new Size(innerW, S(94)),
                BackColor = UiPalette.BgSurface,
            };
            folderBox.Paint += (s, e) =>
            {
                using (var p = new Pen(UiPalette.Border))
                    e.Graphics.DrawRectangle(p, 0, 0, folderBox.Width - 1, folderBox.Height - 1);
            };

            _folderPathLbl = new Label
            {
                Location = new Point(S(14), S(12)),
                Size = new Size(innerW - S(28), S(20)),
                ForeColor = UiPalette.TextHeading,
                BackColor = UiPalette.BgSurface,
                Font = new Font("Segoe UI Semibold", 9f),
                AutoEllipsis = true,
                UseMnemonic = false,
            };
            _folderStatsLbl = new Label
            {
                Location = new Point(S(14), S(33)),
                Size = new Size(innerW - S(28), S(18)),
                ForeColor = UiPalette.TextMuted,
                BackColor = UiPalette.BgSurface,
                Font = new Font("Segoe UI", 8.25f),
                UseMnemonic = false,
            };

            var changeFolderBtn = DialogUi.MakeButton("Change Music Folder\u2026", new Point(S(14), S(56)), new Size(S(172), S(28)), true);
            changeFolderBtn.Click += (s, e) =>
            {
                if (_onChangeFolder != null)
                {
                    _onChangeFolder();
                    RefreshFolderSummary();
                }
            };

            _folderRescanBtn = DialogUi.MakeButton("Rescan", new Point(changeFolderBtn.Right + S(8), S(56)), new Size(S(78), S(28)), false);
            _folderRescanBtn.Click += (s, e) =>
            {
                if (_onRescanFolder != null) _onRescanFolder();
            };

            _folderOpenBtn = DialogUi.MakeButton("Open", new Point(_folderRescanBtn.Right + S(8), S(56)), new Size(S(70), S(28)), false);
            _folderOpenBtn.Click += (s, e) =>
            {
                if (_onOpenFolder != null) _onOpenFolder();
            };

            folderBox.Controls.AddRange(new Control[] { _folderPathLbl, _folderStatsLbl, changeFolderBtn, _folderRescanBtn, _folderOpenBtn });
            Controls.Add(folderBox);
            RefreshFolderSummary();
            y += folderBox.Height + S(18);

            Controls.Add(DialogUi.SectionLabel("APPEARANCE & LAYOUT", pad, y, innerW));
            y += S(24);

            var layoutBox = new Panel
            {
                Location = new Point(pad, y),
                Size = new Size(innerW, S(134)),
                BackColor = UiPalette.BgSurface,
            };
            layoutBox.Paint += (s, e) =>
            {
                using (var p = new Pen(UiPalette.Border))
                    e.Graphics.DrawRectangle(p, 0, 0, layoutBox.Width - 1, layoutBox.Height - 1);
            };

            _rbFoobar = new RadioButton
            {
                Text = "Foobar Dense  (separate playback & volume lines, tabs, compact rows)",
                Checked = _settings.Layout == UiLayout.FoobarDense,
                Location = new Point(S(14), S(14)),
                Size = new Size(innerW - S(28), S(22)),
                ForeColor = UiPalette.TextHeading,
                BackColor = UiPalette.BgSurface,
                UseMnemonic = false,
            };
            _rbModern = new RadioButton
            {
                Text = "Modern Sidebar  (sidebar playlists, hero header, album art dock)",
                Checked = _settings.Layout == UiLayout.ModernSidebar,
                Location = new Point(S(14), S(40)),
                Size = new Size(innerW - S(28), S(22)),
                ForeColor = UiPalette.TextHeading,
                BackColor = UiPalette.BgSurface,
            };

            var barLbl = new Label
            {
                Text = "Spectrum visualizer bars:",
                Location = new Point(S(14), S(72)),
                AutoSize = true,
                ForeColor = UiPalette.TextSecondary,
                BackColor = UiPalette.BgSurface,
            };
            _barCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(S(172), S(68)),
                Width = S(96),
                BackColor = UiPalette.BgSurfaceAlt,
                ForeColor = UiPalette.TextHeading,
                FlatStyle = FlatStyle.Flat,
            };
            foreach (int n in SpectrumAnalyzerControl.BarCountChoices) _barCombo.Items.Add(n);
            int curIdx = Array.IndexOf(SpectrumAnalyzerControl.BarCountChoices, _settings.SpectrumBarCount);
            _barCombo.SelectedIndex = curIdx >= 0 ? curIdx : 4;

            var barHint = new Label
            {
                Text = "(also right-click visualizer)",
                Location = new Point(S(278), S(72)),
                AutoSize = true,
                ForeColor = UiPalette.TextMuted,
                BackColor = UiPalette.BgSurface,
                Font = new Font("Segoe UI", 8.25f),
            };

            _chkEmbedTaskbar = new CheckBox
            {
                Text = "Embed controls in BB Taskbar",
                Checked = _settings.EmbedInTaskbar,
                Location = new Point(S(14), S(100)),
                Size = new Size(innerW - S(28), S(22)),
                ForeColor = UiPalette.TextHeading,
                BackColor = UiPalette.BgSurface,
                UseMnemonic = false,
            };

            layoutBox.Controls.AddRange(new Control[] { _rbFoobar, _rbModern, barLbl, _barCombo, barHint, _chkEmbedTaskbar });
            Controls.Add(layoutBox);
            y += layoutBox.Height + S(18);

            var cancelBtn = DialogUi.MakeButton("Cancel", new Point(ClientSize.Width - pad - S(86), y), new Size(S(86), S(32)), false);
            cancelBtn.DialogResult = DialogResult.Cancel;

            var saveBtn = DialogUi.MakeButton("Save", new Point(cancelBtn.Left - S(96), y), new Size(S(86), S(32)), true);
            saveBtn.Click += (s, e) =>
            {
                _settings.Layout = _rbModern.Checked ? UiLayout.ModernSidebar : UiLayout.FoobarDense;
                if (_barCombo.SelectedItem is int) _settings.SpectrumBarCount = (int)_barCombo.SelectedItem;
                _settings.EmbedInTaskbar = _chkEmbedTaskbar.Checked;
                if (_onApplied != null) _onApplied();
                DialogResult = DialogResult.OK;
                Close();
            };

            AcceptButton = saveBtn;
            CancelButton = cancelBtn;
            Controls.AddRange(new Control[] { saveBtn, cancelBtn });
        }

        private void RefreshFolderSummary()
        {
            string cur = _settings.MusicFolderPath ?? "";
            bool hasFolder = !string.IsNullOrWhiteSpace(cur);
            _folderPathLbl.Text = hasFolder ? cur : "Not set (using manually added playlists)";
            _folderPathLbl.ForeColor = hasFolder ? UiPalette.TextHeading : UiPalette.TextMuted;
            var stats = _statsProvider != null ? _statsProvider() : null;
            if (stats != null)
                _folderStatsLbl.Text = string.Format("{0} track{1}  \u2022  {2}", stats.TrackCount, stats.TrackCount == 1 ? "" : "s", MusicFolderManager.FormatBytes(stats.TotalBytes));
            else
                _folderStatsLbl.Text = hasFolder ? "Indexed folder for playlists & library" : "Pick or move your music into a single folder";
            _folderRescanBtn.Enabled = hasFolder && _onRescanFolder != null;
            _folderOpenBtn.Enabled = hasFolder && _onOpenFolder != null;
        }

        private static int S(float px) { return Dpi.Px(px); }
    }

    /// <summary>
    /// Separate dark Global Hotkeys dialog supporting keyboard combos and mouse buttons
    /// (Mouse4 / XButton1, Mouse5 / XButton2, Middle Click, Scroll Wheel).
    /// </summary>
    public sealed class GlobalHotkeysDialog : Form
    {
        private readonly AppSettings _settings;
        private readonly GlobalHotkeyManager _hotkeyMgr;
        private readonly Action _onApplied;
        private readonly List<HotkeyBinding> _workingBindings = new List<HotkeyBinding>();
        private readonly Dictionary<string, Label> _bindingLabels = new Dictionary<string, Label>();
        private readonly CheckBox _hkEnabled;

        public GlobalHotkeysDialog(AppSettings settings, GlobalHotkeyManager hotkeyMgr, Action onApplied)
        {
            _settings = settings;
            _hotkeyMgr = hotkeyMgr;
            _onApplied = onApplied;

            _settings.EnsureHotkeyDefaults();
            foreach (var h in _settings.Hotkeys) _workingBindings.Add(h.Clone());

            Text = "Global Hotkeys";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(S(560), S(492));
            BackColor = UiPalette.BgWindow;
            ForeColor = UiPalette.TextPrimary;
            Font = new Font("Segoe UI", 9f);
            HandleCreated += (s, e) => Theme.Current.ApplyTitleBar(Handle);

            int pad = S(18);
            int innerW = ClientSize.Width - pad * 2;
            int y = S(16);

            Controls.Add(DialogUi.SectionLabel("GLOBAL HOTKEYS (KEYBOARD & MOUSE)", pad, y, innerW));
            y += S(24);

            _hkEnabled = new CheckBox
            {
                Text = "Enable global hotkeys (works when minimized or unfocused)",
                Checked = _settings.GlobalHotkeysEnabled,
                Location = new Point(pad, y),
                AutoSize = true,
                ForeColor = UiPalette.TextPrimary,
                BackColor = UiPalette.BgWindow,
            };
            Controls.Add(_hkEnabled);
            y += S(28);

            var hkPanel = new Panel
            {
                Location = new Point(pad, y),
                Size = new Size(innerW, S(316)),
                BackColor = UiPalette.BgSurface,
                AutoScroll = true,
            };
            hkPanel.Paint += (s, e) =>
            {
                using (var p = new Pen(UiPalette.Border))
                    e.Graphics.DrawRectangle(p, 0, 0, hkPanel.Width - 1, hkPanel.Height - 1);
            };

            int ry = S(8);
            foreach (var def in GlobalHotkeyManager.Actions)
            {
                var binding = FindOrCreate(def.Id);
                var nameLbl = new Label
                {
                    Text = def.Label,
                    Location = new Point(S(14), ry + S(5)),
                    Size = new Size(S(148), S(20)),
                    ForeColor = UiPalette.TextPrimary,
                    BackColor = UiPalette.BgSurface,
                };
                var keyLbl = new Label
                {
                    Text = binding.DisplayText(),
                    Location = new Point(S(166), ry + S(3)),
                    Size = new Size(S(200), S(24)),
                    TextAlign = ContentAlignment.MiddleCenter,
                    ForeColor = binding.IsBound ? UiPalette.AccentBright : UiPalette.TextMuted,
                    BackColor = UiPalette.BgSurfaceAlt,
                    BorderStyle = BorderStyle.FixedSingle,
                };
                _bindingLabels[def.Id] = keyLbl;

                var capturedDef = def;
                var bindBtn = DialogUi.MakeButton("Bind...", new Point(S(374), ry + S(2)), new Size(S(70), S(26)), false);
                bindBtn.Click += (s, e) => CaptureBinding(capturedDef);

                var clearBtn = DialogUi.MakeButton("Clear", new Point(S(450), ry + S(2)), new Size(S(58), S(26)), false);
                clearBtn.Click += (s, e) =>
                {
                    var b = FindOrCreate(capturedDef.Id);
                    b.Ctrl = b.Alt = b.Shift = b.Win = false;
                    b.KeyCode = 0;
                    b.MouseButton = "";
                    UpdateBindingLabel(capturedDef.Id);
                };

                hkPanel.Controls.AddRange(new Control[] { nameLbl, keyLbl, bindBtn, clearBtn });
                ry += S(30);
            }
            Controls.Add(hkPanel);
            y += hkPanel.Height + S(12);

            var hintLbl = new Label
            {
                Text = "Tip: Click Bind... to capture any key combo or Mouse4 / Mouse5 / Middle Click / Wheel.\nMouse Back / Forward always switch tracks when hovering over the app window.",
                Location = new Point(pad, y),
                Size = new Size(innerW, S(34)),
                ForeColor = UiPalette.TextMuted,
                Font = new Font("Segoe UI", 8.25f),
            };
            Controls.Add(hintLbl);
            y += S(44);

            var resetBtn = DialogUi.MakeButton("Reset Hotkeys", new Point(pad, y), new Size(S(112), S(32)), false);
            resetBtn.Click += (s, e) =>
            {
                _workingBindings.Clear();
                foreach (var d in AppSettings.CreateDefaultHotkeys())
                {
                    _workingBindings.Add(d);
                    UpdateBindingLabel(d.ActionId);
                }
            };

            var cancelBtn = DialogUi.MakeButton("Cancel", new Point(ClientSize.Width - pad - S(86), y), new Size(S(86), S(32)), false);
            cancelBtn.DialogResult = DialogResult.Cancel;

            var saveBtn = DialogUi.MakeButton("Save", new Point(cancelBtn.Left - S(96), y), new Size(S(86), S(32)), true);
            saveBtn.Click += (s, e) =>
            {
                _settings.GlobalHotkeysEnabled = _hkEnabled.Checked;
                _settings.Hotkeys = new List<HotkeyBinding>();
                foreach (var b in _workingBindings) _settings.Hotkeys.Add(b.Clone());
                if (_onApplied != null) _onApplied();
                DialogResult = DialogResult.OK;
                Close();
            };

            AcceptButton = saveBtn;
            CancelButton = cancelBtn;
            Controls.AddRange(new Control[] { resetBtn, saveBtn, cancelBtn });
        }

        private static int S(float px) { return Dpi.Px(px); }

        private HotkeyBinding FindOrCreate(string actionId)
        {
            foreach (var b in _workingBindings)
                if (string.Equals(b.ActionId, actionId, StringComparison.OrdinalIgnoreCase)) return b;
            var created = new HotkeyBinding { ActionId = actionId };
            _workingBindings.Add(created);
            return created;
        }

        private void UpdateBindingLabel(string actionId)
        {
            Label lbl;
            if (!_bindingLabels.TryGetValue(actionId, out lbl)) return;
            var b = FindOrCreate(actionId);
            lbl.Text = b.DisplayText();
            lbl.ForeColor = b.IsBound ? UiPalette.AccentBright : UiPalette.TextMuted;
        }

        private void CaptureBinding(HotkeyActionDef def)
        {
            if (_hotkeyMgr != null) _hotkeyMgr.Suspended = true;
            try
            {
                using (var cap = new HotkeyCaptureDialog(def.Label))
                {
                    if (cap.ShowDialog(this) == DialogResult.OK && cap.Captured != null)
                    {
                        var b = FindOrCreate(def.Id);
                        b.Ctrl = cap.Captured.Ctrl;
                        b.Alt = cap.Captured.Alt;
                        b.Shift = cap.Captured.Shift;
                        b.Win = cap.Captured.Win;
                        b.KeyCode = cap.Captured.KeyCode;
                        b.MouseButton = cap.Captured.MouseButton ?? "";
                        b.Suppress = true;
                        UpdateBindingLabel(def.Id);
                    }
                }
            }
            finally
            {
                if (_hotkeyMgr != null) _hotkeyMgr.Suspended = false;
            }
        }

        private sealed class HotkeyCaptureDialog : Form
        {
            public HotkeyBinding Captured { get; private set; }

            public HotkeyCaptureDialog(string actionLabel)
            {
                Text = "Bind Hotkey";
                FormBorderStyle = FormBorderStyle.FixedDialog;
                StartPosition = FormStartPosition.CenterParent;
                MaximizeBox = false;
                MinimizeBox = false;
                ShowInTaskbar = false;
                KeyPreview = true;
                ClientSize = new Size(S(380), S(148));
                BackColor = UiPalette.BgSurface;
                ForeColor = UiPalette.TextPrimary;
                Font = new Font("Segoe UI", 9.5f);
                HandleCreated += (s, e) => Theme.Current.ApplyTitleBar(Handle);

                var title = new Label
                {
                    Text = "Press a key or mouse button for:\n" + actionLabel,
                    Location = new Point(S(20), S(18)),
                    Size = new Size(S(340), S(54)),
                    TextAlign = ContentAlignment.MiddleCenter,
                    ForeColor = UiPalette.TextHeading,
                };
                var box = new Label
                {
                    Text = "Supports Ctrl / Alt / Shift + Key, Mouse4, Mouse5, Middle Click, Scroll Wheel\n(Press Escape to cancel)",
                    Location = new Point(S(20), S(82)),
                    Size = new Size(S(340), S(48)),
                    TextAlign = ContentAlignment.MiddleCenter,
                    ForeColor = UiPalette.TextMuted,
                    BackColor = UiPalette.BgWindow,
                    BorderStyle = BorderStyle.FixedSingle,
                    Font = new Font("Segoe UI", 8.25f),
                };
                box.MouseDown += OnCaptureMouseDown;
                box.MouseWheel += OnCaptureWheel;
                title.MouseDown += OnCaptureMouseDown;
                title.MouseWheel += OnCaptureWheel;
                MouseDown += OnCaptureMouseDown;
                MouseWheel += OnCaptureWheel;

                Controls.Add(title);
                Controls.Add(box);
            }

            protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
            {
                Keys key = keyData & Keys.KeyCode;
                if (key == Keys.Escape)
                {
                    DialogResult = DialogResult.Cancel;
                    Close();
                    return true;
                }
                if (key == Keys.ControlKey || key == Keys.Menu || key == Keys.ShiftKey ||
                    key == Keys.LControlKey || key == Keys.RControlKey ||
                    key == Keys.LMenu || key == Keys.RMenu ||
                    key == Keys.LShiftKey || key == Keys.RShiftKey ||
                    key == Keys.LWin || key == Keys.RWin)
                {
                    return true;
                }
                Captured = new HotkeyBinding
                {
                    Ctrl = (keyData & Keys.Control) != 0,
                    Alt = (keyData & Keys.Alt) != 0,
                    Shift = (keyData & Keys.Shift) != 0,
                    KeyCode = (int)key,
                    MouseButton = "",
                    Suppress = true,
                };
                DialogResult = DialogResult.OK;
                Close();
                return true;
            }

            private void OnCaptureMouseDown(object sender, MouseEventArgs e)
            {
                string btn = null;
                if (e.Button == MouseButtons.XButton1) btn = "XButton1";
                else if (e.Button == MouseButtons.XButton2) btn = "XButton2";
                else if (e.Button == MouseButtons.Middle) btn = "Middle";
                if (btn == null) return;

                var mods = Control.ModifierKeys;
                Captured = new HotkeyBinding
                {
                    Ctrl = (mods & Keys.Control) != 0,
                    Alt = (mods & Keys.Alt) != 0,
                    Shift = (mods & Keys.Shift) != 0,
                    KeyCode = 0,
                    MouseButton = btn,
                    Suppress = true,
                };
                DialogResult = DialogResult.OK;
                Close();
            }

            private void OnCaptureWheel(object sender, MouseEventArgs e)
            {
                if (e.Delta == 0) return;
                var mods = Control.ModifierKeys;
                Captured = new HotkeyBinding
                {
                    Ctrl = (mods & Keys.Control) != 0,
                    Alt = (mods & Keys.Alt) != 0,
                    Shift = (mods & Keys.Shift) != 0,
                    KeyCode = 0,
                    MouseButton = e.Delta > 0 ? "WheelUp" : "WheelDown",
                    Suppress = true,
                };
                DialogResult = DialogResult.OK;
                Close();
            }
        }
    }

    internal static class DialogUi
    {
        public static Label SectionLabel(string text, int x, int y, int w)
        {
            return new Label
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(w, Dpi.Px(18)),
                ForeColor = UiPalette.AccentBright,
                Font = new Font("Segoe UI Semibold", 8f),
                UseMnemonic = false,
            };
        }

        public static Button MakeButton(string text, Point loc, Size size, bool primary)
        {
            var b = new Button
            {
                Text = text,
                Location = loc,
                Size = size,
                FlatStyle = FlatStyle.Flat,
                BackColor = primary ? UiPalette.Accent : UiPalette.BgSurfaceAlt,
                ForeColor = primary ? Color.White : UiPalette.TextPrimary,
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false,
            };
            b.FlatAppearance.BorderColor = primary ? UiPalette.Accent : UiPalette.Border;
            b.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(208, 56, 226) : UiPalette.BgHover;
            b.Paint += (s, e) =>
            {
                if (b.Enabled) return;
                using (var bg = new SolidBrush(UiPalette.BgSurfaceAlt))
                    e.Graphics.FillRectangle(bg, 1, 1, b.Width - 2, b.Height - 2);
                TextRenderer.DrawText(
                    e.Graphics,
                    b.Text,
                    b.Font,
                    new Rectangle(0, 0, b.Width, b.Height),
                    Color.FromArgb(115, 118, 134),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            };
            return b;
        }
    }
}
