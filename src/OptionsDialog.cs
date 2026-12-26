using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using BarkBark;

namespace BBMusicPlayer
{
    /// <summary>
    /// Dark Options dialog: layout switcher (Foobar Dense vs Modern Sidebar), spectrum bar count,
    /// global hotkey toggle, and interactive keyboard + mouse button binding capture.
    /// </summary>
    public sealed class OptionsDialog : Form
    {
        private readonly AppSettings _settings;
        private readonly GlobalHotkeyManager _hotkeyMgr;
        private readonly Action _onApplied;
        private readonly List<HotkeyBinding> _workingBindings = new List<HotkeyBinding>();
        private readonly Dictionary<string, Label> _bindingLabels = new Dictionary<string, Label>();
        private readonly RadioButton _rbFoobar;
        private readonly RadioButton _rbModern;
        private readonly ComboBox _barCombo;
        private readonly CheckBox _hkEnabled;

        public OptionsDialog(AppSettings settings, GlobalHotkeyManager hotkeyMgr, Action onApplied)
        {
            _settings = settings;
            _hotkeyMgr = hotkeyMgr;
            _onApplied = onApplied;

            _settings.EnsureHotkeyDefaults();
            foreach (var h in _settings.Hotkeys) _workingBindings.Add(h.Clone());

            Text = "Options";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(S(560), S(620));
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

            // --- Appearance / Layout ---
            Controls.Add(SectionLabel("APPEARANCE & LAYOUT", pad, y, innerW));
            y += S(24);

            var layoutBox = new Panel
            {
                Location = new Point(pad, y),
                Size = new Size(innerW, S(94)),
                BackColor = UiPalette.BgSurface,
            };
            layoutBox.Paint += (s, e) => { using (var p = new Pen(UiPalette.Border)) e.Graphics.DrawRectangle(p, 0, 0, layoutBox.Width - 1, layoutBox.Height - 1); };

            _rbFoobar = new RadioButton
            {
                Text = "Foobar Dense  (single toolbar, large volume bar, tabs, compact rows)",
                Checked = _settings.Layout == UiLayout.FoobarDense,
                Location = new Point(S(14), S(12)),
                Size = new Size(innerW - S(28), S(22)),
                ForeColor = UiPalette.TextHeading,
                BackColor = UiPalette.BgSurface,
            };
            _rbModern = new RadioButton
            {
                Text = "Modern Sidebar  (sidebar playlists, hero header, album art dock)",
                Checked = _settings.Layout == UiLayout.ModernSidebar,
                Location = new Point(S(14), S(36)),
                Size = new Size(innerW - S(28), S(22)),
                ForeColor = UiPalette.TextHeading,
                BackColor = UiPalette.BgSurface,
            };

            var barLbl = new Label
            {
                Text = "Spectrum visualizer bars:",
                Location = new Point(S(14), S(66)),
                AutoSize = true,
                ForeColor = UiPalette.TextSecondary,
                BackColor = UiPalette.BgSurface,
            };
            _barCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(S(172), S(62)),
                Width = S(104),
                BackColor = UiPalette.BgSurfaceAlt,
                ForeColor = UiPalette.TextHeading,
                FlatStyle = FlatStyle.Flat,
            };
            foreach (int n in SpectrumAnalyzerControl.BarCountChoices) _barCombo.Items.Add(n);
            int curIdx = Array.IndexOf(SpectrumAnalyzerControl.BarCountChoices, _settings.SpectrumBarCount);
            _barCombo.SelectedIndex = curIdx >= 0 ? curIdx : 4;

            var barHint = new Label
            {
                Text = "(also available via right-click on the visualizer)",
                Location = new Point(S(286), S(66)),
                AutoSize = true,
                ForeColor = UiPalette.TextMuted,
                BackColor = UiPalette.BgSurface,
                Font = new Font("Segoe UI", 8.25f),
            };

            layoutBox.Controls.AddRange(new Control[] { _rbFoobar, _rbModern, barLbl, _barCombo, barHint });
            Controls.Add(layoutBox);
            y += layoutBox.Height + S(18);

            // --- Global Hotkeys ---
            Controls.Add(SectionLabel("GLOBAL HOTKEYS (KEYBOARD & MOUSE)", pad, y, innerW));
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
            y += S(26);

            var hkPanel = new Panel
            {
                Location = new Point(pad, y),
                Size = new Size(innerW, S(316)),
                BackColor = UiPalette.BgSurface,
                AutoScroll = true,
            };
            hkPanel.Paint += (s, e) => { using (var p = new Pen(UiPalette.Border)) e.Graphics.DrawRectangle(p, 0, 0, hkPanel.Width - 1, hkPanel.Height - 1); };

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

                var bindBtn = MakeButton("Bind...", new Point(S(374), ry + S(2)), new Size(S(70), S(26)), false);
                var capturedDef = def;
                bindBtn.Click += (s, e) => CaptureBinding(capturedDef);

                var clearBtn = MakeButton("Clear", new Point(S(450), ry + S(2)), new Size(S(58), S(26)), false);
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
                Text = "Tip: Click Bind... to capture any key combo or Mouse4 / Mouse5 / Middle Click / Wheel.",
                Location = new Point(pad, y),
                Size = new Size(innerW, S(18)),
                ForeColor = UiPalette.TextMuted,
                Font = new Font("Segoe UI", 8.25f),
            };
            Controls.Add(hintLbl);
            y += S(28);

            // --- Bottom buttons ---
            var resetBtn = MakeButton("Reset Hotkeys", new Point(pad, y), new Size(S(112), S(32)), false);
            resetBtn.Click += (s, e) =>
            {
                _workingBindings.Clear();
                foreach (var d in AppSettings.CreateDefaultHotkeys())
                {
                    _workingBindings.Add(d);
                    UpdateBindingLabel(d.ActionId);
                }
            };

            var cancelBtn = MakeButton("Cancel", new Point(ClientSize.Width - pad - S(86), y), new Size(S(86), S(32)), false);
            cancelBtn.DialogResult = DialogResult.Cancel;

            var saveBtn = MakeButton("Save", new Point(cancelBtn.Left - S(96), y), new Size(S(86), S(32)), true);
            saveBtn.Click += (s, e) =>
            {
                _settings.Layout = _rbModern.Checked ? UiLayout.ModernSidebar : UiLayout.FoobarDense;
                if (_barCombo.SelectedItem is int) _settings.SpectrumBarCount = (int)_barCombo.SelectedItem;
                _settings.GlobalHotkeysEnabled = _hkEnabled.Checked;
                _settings.Hotkeys = new List<HotkeyBinding>();
                foreach (var b in _workingBindings) _settings.Hotkeys.Add(b.Clone());
                if (_onApplied != null) _onApplied();
                DialogResult = DialogResult.OK;
                Close();
            };

            CancelButton = cancelBtn;
            Controls.AddRange(new Control[] { resetBtn, saveBtn, cancelBtn });
        }

        private static int S(float px) { return Dpi.Px(px); }

        private static Label SectionLabel(string text, int x, int y, int w)
        {
            return new Label
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(w, S(18)),
                ForeColor = UiPalette.AccentBright,
                Font = new Font("Segoe UI Semibold", 8f),
                UseMnemonic = false,
            };
        }

        private static Button MakeButton(string text, Point loc, Size size, bool primary)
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
            return b;
        }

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

        /// <summary>Compact modal prompt that captures a keyboard combo OR mouse button + modifiers.</summary>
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
}
