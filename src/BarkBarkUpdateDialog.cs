// Drop-in update offer and "up to date" dialogs for C# (.NET Framework WinForms) BarkBark apps.
// Pairs with BarkBarkUpdater.cs and BarkBarkTheme.cs; copy unchanged into <app>\src\.
//
// Standard (apps/README.md):
//   - Offer: version, "You have version X.", "What's new" (every version since X), Update now,
//     Later, Skip this version, and "Check for updates automatically" (saved immediately on click).
//   - Nothing newer (manual check): "You have the latest version (X)." + "What's new in X" when
//     that release has notes, with OK (Enter and Esc close it too).
using System;
using System.Drawing;
using System.Windows.Forms;

namespace BarkBark
{
    public sealed class UpdateDialog : Form
    {
        public string Choice = "later";   // "update", "later", or "skip"
        readonly CheckBox auto = new CheckBox();

        public bool AutoCheck { get { return auto.Checked; } }

        public UpdateDialog(Updater.Release release, bool autoCheck, string notes = null,
                            Action<bool> onAutoCheckChanged = null, Theme theme = null)
        {
            Theme t = theme ?? Theme.Current;
            Text = "Update available";
            InitShell(t);
            int w = Dpi.Px(460), pad = Dpi.Px(16), y = pad;

            Label title = new Label
            {
                Text = "Version " + release.Version + " is available",
                AutoSize = false,
                ForeColor = t.Text,
                Font = new Font(Font.FontFamily, Font.SizeInPoints + 3, FontStyle.Bold),
            };
            title.SetBounds(pad, y, w - 2 * pad, title.Font.Height + Dpi.Px(4));
            y = title.Bottom + Dpi.Px(2);

            Label have = new Label
            {
                Text = "You have version " + Updater.Version + ".",
                AutoSize = false,
                ForeColor = t.SubText,
            };
            have.SetBounds(pad, y, w - 2 * pad, Font.Height + Dpi.Px(2));
            y = have.Bottom + Dpi.Px(10);
            Controls.Add(title);
            Controls.Add(have);

            string body = (notes ?? release.Notes ?? "").Trim();
            if (body.Length > 0)
                y = AddNotesBox(t, "What's new", body, pad, y, w - 2 * pad);

            auto.Text = "Check for updates automatically";
            auto.Checked = autoCheck;
            auto.ForeColor = t.Text;
            auto.AutoSize = true;
            auto.Location = new Point(pad, y);
            if (onAutoCheckChanged != null)
                auto.CheckedChanged += delegate { onAutoCheckChanged(auto.Checked); };
            Controls.Add(auto);
            y += auto.PreferredSize.Height + Dpi.Px(12);

            Button now = MakeButton("Update now", t, "update");
            Button later = MakeButton("Later", t, "later");
            Button skip = MakeButton("Skip this version", t, "skip");
            later.Location = new Point(w - pad - later.Width, y);
            now.Location = new Point(later.Left - Dpi.Px(8) - now.Width, y);
            skip.Location = new Point(pad, y);
            Controls.Add(now);
            Controls.Add(later);
            Controls.Add(skip);

            AcceptButton = now;
            CancelButton = later;
            ClientSize = new Size(w, y + now.Height + pad);
        }

        // Manual "Check for updates" when already on the latest version.
        UpdateDialog(Updater.Release release, Theme theme)
        {
            Theme t = theme ?? Theme.Current;
            Text = "Check for updates";
            InitShell(t);
            int w = Dpi.Px(460), pad = Dpi.Px(16), y = pad;

            Label title = new Label
            {
                Text = "You have the latest version (" + Updater.Version + ").",
                AutoSize = false,
                ForeColor = t.Text,
                Font = new Font(Font, FontStyle.Bold),
            };
            title.SetBounds(pad, y, w - 2 * pad, title.Font.Height + Dpi.Px(4));
            y = title.Bottom + Dpi.Px(10);
            Controls.Add(title);

            string body = release != null ? (release.Notes ?? "").Trim() : "";
            if (body.Length > 0)
                y = AddNotesBox(t, "What's new in " + release.Version, body, pad, y, w - 2 * pad);

            Button ok = MakeButton("OK", t, "ok");
            ok.Location = new Point(w - pad - ok.Width, y);
            Controls.Add(ok);
            AcceptButton = ok;
            CancelButton = ok;
            ClientSize = new Size(w, y + ok.Height + pad);
        }

        public static UpdateDialog CreateLatest(Updater.Release release, Theme theme = null)
        {
            return new UpdateDialog(release, theme);
        }

        public static void ShowLatest(IWin32Window owner, Updater.Release release, Theme theme = null)
        {
            using (UpdateDialog dlg = CreateLatest(release, theme))
            {
                if (owner != null)
                {
                    dlg.StartPosition = FormStartPosition.CenterParent;
                    dlg.ShowDialog(owner);
                }
                else
                {
                    dlg.ShowDialog();
                }
            }
        }

        void InitShell(Theme t)
        {
            Font = SystemFonts.MessageBoxFont;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = t.Surface;
            ForeColor = t.Text;
            HandleCreated += delegate { t.ApplyTitleBar(Handle); };
        }

        int AddNotesBox(Theme t, string heading, string body, int x, int y, int width)
        {
            Label head = new Label
            {
                Text = heading,
                AutoSize = false,
                ForeColor = t.Text,
                Font = new Font(Font, FontStyle.Bold),
            };
            head.SetBounds(x, y, width, Font.Height + Dpi.Px(2));
            y = head.Bottom + Dpi.Px(4);

            TextBox box = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = t.Back,
                ForeColor = t.Text,
                Text = body.Replace("\r\n", "\n").Replace("\n", "\r\n"),
                TabStop = false,
            };
            box.HandleCreated += delegate { t.ApplyControl(box); };
            int lines = Math.Min(12, Math.Max(3, box.Text.Split('\n').Length + 1));
            box.SetBounds(x, y, width, lines * Font.Height + Dpi.Px(8));
            Controls.Add(head);
            Controls.Add(box);
            return box.Bottom + Dpi.Px(10);
        }

        Button MakeButton(string text, Theme t, string choice)
        {
            Button b = new Button
            {
                Text = text,
                FlatStyle = FlatStyle.Flat,
                BackColor = t.Hover,
                ForeColor = t.Text,
                AutoSize = true,
                Padding = new Padding(Dpi.Px(8), Dpi.Px(2), Dpi.Px(8), Dpi.Px(2)),
            };
            b.FlatAppearance.BorderColor = t.Separator;
            b.Size = b.PreferredSize;
            b.Click += delegate { Choice = choice; Close(); };
            return b;
        }
    }
}
