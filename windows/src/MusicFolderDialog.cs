using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using BarkBark;

namespace BBMusicPlayer
{
    public enum MusicFolderAction
    {
        None = 0,
        MoveToFolder = 1,
        OpenFolder = 2,
        Rescan = 3,
        OpenInExplorer = 4,
        Clear = 5,
    }

    /// <summary>
    /// Dark Change Music Folder dialog mirroring the Android app's option cards:
    /// move current music safely to a new folder, or switch to an existing folder without moving files.
    /// </summary>
    public sealed class MusicFolderDialog : Form
    {
        public MusicFolderAction SelectedAction { get; private set; }
        public string SelectedPath { get; private set; }

        private readonly string _currentFolder;

        public MusicFolderDialog(string currentFolder, FolderStats stats)
        {
            _currentFolder = currentFolder ?? "";
            SelectedAction = MusicFolderAction.None;
            SelectedPath = "";

            int trackCount = stats != null ? stats.TrackCount : 0;
            long totalBytes = stats != null ? stats.TotalBytes : 0;
            bool hasFolder = !string.IsNullOrWhiteSpace(_currentFolder);

            Text = "Music Folder";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(S(540), S(hasFolder ? 314 : 276));
            BackColor = UiPalette.BgWindow;
            ForeColor = UiPalette.TextPrimary;
            Font = new Font("Segoe UI", 9f);
            HandleCreated += (s, e) => Theme.Current.ApplyTitleBar(Handle);

            int pad = S(18);
            int innerW = ClientSize.Width - pad * 2;
            int y = S(16);

            Controls.Add(DialogUi.SectionLabel("MUSIC FOLDER", pad, y, innerW));
            y += S(22);

            string folderLine = hasFolder ? _currentFolder : "Not set (using manually added playlists)";
            var currentLbl = new Label
            {
                Text = "Current: " + folderLine,
                Location = new Point(pad, y),
                Size = new Size(innerW, S(20)),
                ForeColor = hasFolder ? UiPalette.TextHeading : UiPalette.TextMuted,
                AutoEllipsis = true,
                UseMnemonic = false,
            };
            Controls.Add(currentLbl);
            y += S(20);

            var statsLbl = new Label
            {
                Text = string.Format("{0} track{1}  \u2022  {2}", trackCount, trackCount == 1 ? "" : "s", MusicFolderManager.FormatBytes(totalBytes)),
                Location = new Point(pad, y),
                Size = new Size(innerW, S(18)),
                ForeColor = UiPalette.TextMuted,
                Font = new Font("Segoe UI", 8.25f),
            };
            Controls.Add(statsLbl);
            y += S(28);

            var moveCard = MakeOptionCard(
                "Move current music to a folder\u2026",
                string.Format("Pick a folder and safely move your {0} song{1} there (verified copy with rollback).", trackCount, trackCount == 1 ? "" : "s"),
                pad, y, innerW, true,
                () => PickAndFinish(MusicFolderAction.MoveToFolder, "Choose destination folder to move your music into"));
            Controls.Add(moveCard);
            y += moveCard.Height + S(10);

            var openCard = MakeOptionCard(
                "Open another folder (don't move files)\u2026",
                "Pick a folder that already has music. Leaves current files untouched.",
                pad, y, innerW, false,
                () => PickAndFinish(MusicFolderAction.OpenFolder, "Select your music folder"));
            Controls.Add(openCard);
            y += openCard.Height + S(16);

            if (hasFolder)
            {
                var rescanBtn = DialogUi.MakeButton("Rescan", new Point(pad, y), new Size(S(82), S(30)), false);
                rescanBtn.Click += (s, e) =>
                {
                    SelectedAction = MusicFolderAction.Rescan;
                    DialogResult = DialogResult.OK;
                    Close();
                };

                var exploreBtn = DialogUi.MakeButton("Open Folder", new Point(rescanBtn.Right + S(8), y), new Size(S(98), S(30)), false);
                exploreBtn.Click += (s, e) =>
                {
                    SelectedAction = MusicFolderAction.OpenInExplorer;
                    DialogResult = DialogResult.OK;
                    Close();
                };

                var clearBtn = DialogUi.MakeButton("Unset", new Point(exploreBtn.Right + S(8), y), new Size(S(68), S(30)), false);
                clearBtn.Click += (s, e) =>
                {
                    SelectedAction = MusicFolderAction.Clear;
                    DialogResult = DialogResult.OK;
                    Close();
                };

                Controls.AddRange(new Control[] { rescanBtn, exploreBtn, clearBtn });
                y += S(40);
            }

            var cancelBtn = DialogUi.MakeButton("Cancel", new Point(ClientSize.Width - pad - S(86), ClientSize.Height - pad - S(32)), new Size(S(86), S(32)), false);
            cancelBtn.DialogResult = DialogResult.Cancel;
            CancelButton = cancelBtn;
            Controls.Add(cancelBtn);
        }

        private void PickAndFinish(MusicFolderAction action, string description)
        {
            using (var fbd = new FolderBrowserDialog())
            {
                fbd.Description = description;
                fbd.ShowNewFolderButton = true;
                string start = !string.IsNullOrWhiteSpace(_currentFolder) && Directory.Exists(_currentFolder)
                    ? _currentFolder
                    : MusicFolderManager.SuggestedDefaultFolder;
                if (!string.IsNullOrWhiteSpace(start) && Directory.Exists(start))
                    fbd.SelectedPath = start;

                if (fbd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(fbd.SelectedPath))
                {
                    SelectedAction = action;
                    SelectedPath = fbd.SelectedPath;
                    DialogResult = DialogResult.OK;
                    Close();
                }
            }
        }

        private static Panel MakeOptionCard(string title, string subtitle, int x, int y, int width, bool primary, Action onClick)
        {
            Color bgNormal = primary ? Color.FromArgb(46, 26, 52) : UiPalette.BgSurface;
            Color bgHover = primary ? Color.FromArgb(62, 34, 70) : UiPalette.BgHover;
            Color borderColor = primary ? UiPalette.Accent : UiPalette.Border;

            var card = new Panel
            {
                Location = new Point(x, y),
                Size = new Size(width, S(68)),
                BackColor = bgNormal,
                Cursor = Cursors.Hand,
            };
            card.Paint += (s, e) =>
            {
                using (var p = new Pen(borderColor))
                    e.Graphics.DrawRectangle(p, 0, 0, card.Width - 1, card.Height - 1);
            };

            var titleLbl = new Label
            {
                Text = title,
                Location = new Point(S(14), S(11)),
                Size = new Size(width - S(28), S(20)),
                ForeColor = UiPalette.TextHeading,
                Font = new Font("Segoe UI Semibold", 9.5f),
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                UseMnemonic = false,
            };
            var subLbl = new Label
            {
                Text = subtitle,
                Location = new Point(S(14), S(33)),
                Size = new Size(width - S(28), S(28)),
                ForeColor = UiPalette.TextMuted,
                Font = new Font("Segoe UI", 8.25f),
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                UseMnemonic = false,
            };

            EventHandler enter = (s, e) => card.BackColor = bgHover;
            EventHandler leave = (s, e) => card.BackColor = bgNormal;
            EventHandler click = (s, e) => { if (onClick != null) onClick(); };

            card.MouseEnter += enter;
            card.MouseLeave += leave;
            card.Click += click;
            titleLbl.MouseEnter += enter;
            titleLbl.MouseLeave += leave;
            titleLbl.Click += click;
            subLbl.MouseEnter += enter;
            subLbl.MouseLeave += leave;
            subLbl.Click += click;

            card.Controls.Add(titleLbl);
            card.Controls.Add(subLbl);
            return card;
        }

        private static int S(float px) { return Dpi.Px(px); }
    }
}
