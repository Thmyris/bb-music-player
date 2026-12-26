using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using BarkBark;

namespace BBMusicPlayer
{
    public static class UpdaterRunner
    {
        public static bool DisableAutoRefreshInTests;
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer
        {
            MaxJsonLength = 8 * 1024 * 1024,
        };

        public static string FindUpdaterDir()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] candidates = new string[]
            {
                Path.Combine(baseDir, "updater"),
                Path.GetFullPath(Path.Combine(baseDir, "..", "updater")),
                Path.GetFullPath(Path.Combine(baseDir, "..", "..", "updater")),
            };
            foreach (string c in candidates)
            {
                if (File.Exists(Path.Combine(c, "updater.py"))) return c;
            }
            return null;
        }

        public static string QuoteArg(string arg)
        {
            if (arg == null) return "\"\"";
            if (arg.Length > 0 && arg.IndexOfAny(new char[] { ' ', '\t', '\"' }) < 0) return arg;
            var sb = new StringBuilder();
            sb.Append('\"');
            int backslashes = 0;
            foreach (char ch in arg)
            {
                if (ch == '\\')
                {
                    backslashes++;
                }
                else if (ch == '\"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('\"');
                    backslashes = 0;
                }
                else
                {
                    sb.Append('\\', backslashes);
                    sb.Append(ch);
                    backslashes = 0;
                }
            }
            sb.Append('\\', backslashes * 2);
            sb.Append('\"');
            return sb.ToString();
        }

        public static string BuildArgs(string scriptPath, params string[] extraArgs)
        {
            var sb = new StringBuilder();
            sb.Append(QuoteArg(scriptPath));
            if (extraArgs != null)
            {
                foreach (string a in extraArgs)
                {
                    sb.Append(' ');
                    sb.Append(QuoteArg(a));
                }
            }
            return sb.ToString();
        }

        public static bool TryFindPython(out string exe, out string prefixArgs)
        {
            string[][] candidates = new string[][]
            {
                new string[] { "python", "" },
                new string[] { "py", "-3" },
            };
            foreach (string[] c in candidates)
            {
                try
                {
                    string args = string.IsNullOrEmpty(c[1]) ? "--version" : (c[1] + " --version");
                    int code;
                    string stdout, stderr;
                    if (RunProcess(c[0], args, null, 4000, out code, out stdout, out stderr) && code == 0)
                    {
                        exe = c[0];
                        prefixArgs = c[1];
                        return true;
                    }
                }
                catch { }
            }
            exe = null;
            prefixArgs = "";
            return false;
        }

        public static bool RunProcess(
            string fileName,
            string arguments,
            string workDir,
            int timeoutMs,
            out int exitCode,
            out string stdout,
            out string stderr)
        {
            exitCode = -1;
            stdout = "";
            stderr = "";
            try
            {
                var psi = new ProcessStartInfo(fileName, arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    RedirectStandardInput = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                };
                if (!string.IsNullOrEmpty(workDir) && Directory.Exists(workDir))
                    psi.WorkingDirectory = workDir;
                using (var p = Process.Start(psi))
                {
                    try { p.StandardInput.Close(); } catch { }
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    var errTask = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        try { p.WaitForExit(2000); } catch { }
                        stderr = "Timed out after " + (timeoutMs / 1000) + "s.";
                        return false;
                    }
                    if (outTask.Wait(2000)) stdout = outTask.Result ?? "";
                    if (errTask.Wait(2000)) stderr = errTask.Result ?? "";
                    exitCode = p.ExitCode;
                    return true;
                }
            }
            catch (Exception ex)
            {
                stderr = ex.Message;
                return false;
            }
        }

        public static Dictionary<string, object> RunScriptJson(
            string scriptName,
            string[] scriptArgs,
            int timeoutMs,
            out int exitCode,
            out string error)
        {
            exitCode = -1;
            error = "";
            string updaterDir = FindUpdaterDir();
            if (updaterDir == null)
            {
                error = "Updater scripts folder was not found next to the app.";
                return null;
            }
            string pyExe, pyPrefix;
            if (!TryFindPython(out pyExe, out pyPrefix))
            {
                error = "Python 3 was not found on PATH.";
                return null;
            }
            string scriptPath = Path.Combine(updaterDir, scriptName);
            string fullArgs = (string.IsNullOrEmpty(pyPrefix) ? "" : (pyPrefix + " ")) + BuildArgs(scriptPath, scriptArgs);
            string stdout, stderr;
            if (!RunProcess(pyExe, fullArgs, updaterDir, timeoutMs, out exitCode, out stdout, out stderr))
            {
                error = string.IsNullOrWhiteSpace(stderr) ? "Failed to run " + scriptName : stderr.Trim();
                return null;
            }
            string trimmed = (stdout ?? "").Trim();
            if (trimmed.Length == 0)
            {
                error = string.IsNullOrWhiteSpace(stderr) ? "" : stderr.Trim();
                return null;
            }
            try
            {
                var obj = Json.DeserializeObject(trimmed) as Dictionary<string, object>;
                if (obj != null) return obj;
            }
            catch
            {
                // Fallback: try last line in case a library printed a notice first.
                string[] lines = trimmed.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length > 0)
                {
                    try
                    {
                        var last = Json.DeserializeObject(lines[lines.Length - 1]) as Dictionary<string, object>;
                        if (last != null) return last;
                    }
                    catch { }
                }
            }
            error = string.IsNullOrWhiteSpace(stderr) ? trimmed : stderr.Trim();
            return null;
        }

        public static List<Dictionary<string, object>> RunScriptJsonList(
            string scriptName,
            string[] scriptArgs,
            int timeoutMs,
            out string error)
        {
            error = "";
            string updaterDir = FindUpdaterDir();
            if (updaterDir == null) { error = "Updater folder not found."; return null; }
            string pyExe, pyPrefix;
            if (!TryFindPython(out pyExe, out pyPrefix)) { error = "Python 3 not found on PATH."; return null; }
            string scriptPath = Path.Combine(updaterDir, scriptName);
            string fullArgs = (string.IsNullOrEmpty(pyPrefix) ? "" : (pyPrefix + " ")) + BuildArgs(scriptPath, scriptArgs);
            int code;
            string stdout, stderr;
            if (!RunProcess(pyExe, fullArgs, updaterDir, timeoutMs, out code, out stdout, out stderr))
            {
                error = stderr;
                return null;
            }
            try
            {
                var raw = Json.DeserializeObject((stdout ?? "").Trim()) as object[];
                var list = new List<Dictionary<string, object>>();
                if (raw != null)
                {
                    foreach (object item in raw)
                    {
                        var d = item as Dictionary<string, object>;
                        if (d != null) list.Add(d);
                    }
                }
                return list;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        public static void OpenInteractiveTerminal(string scriptName, string[] scriptArgs)
        {
            string updaterDir = FindUpdaterDir();
            if (updaterDir == null) return;
            string pyExe, pyPrefix;
            if (!TryFindPython(out pyExe, out pyPrefix)) return;
            string scriptPath = Path.Combine(updaterDir, scriptName);
            string cmd = (string.IsNullOrEmpty(pyPrefix) ? pyExe : (pyExe + " " + pyPrefix)) + " " + BuildArgs(scriptPath, scriptArgs);
            var psi = new ProcessStartInfo("cmd.exe", "/k " + QuoteArg(cmd))
            {
                WorkingDirectory = updaterDir,
                UseShellExecute = true,
            };
            Process.Start(psi);
        }

        internal static bool GetBool(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v is bool) return (bool)v;
            return false;
        }

        internal static string GetString(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null) return v.ToString();
            return "";
        }

        internal static Dictionary<string, object> GetDict(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v)) return v as Dictionary<string, object>;
            return null;
        }
    }

    /// <summary>
    /// Dark BarkBark Updater dialog for 2-way syncing YouTube and Spotify playlists,
    /// managing logins, and toggling the hidden background service.
    /// </summary>
    public sealed class UpdaterDialog : Form
    {
        private readonly Action<string, string> _addFolderToPlayer;
        private readonly Label _depsLabel;
        private readonly Button _installDepsBtn;
        private readonly ListView _playlistList;
        private readonly Label _ytStatusLbl;
        private readonly Label _spStatusLbl;
        private readonly Label _svcStatusLbl;
        private readonly Button _svcToggleBtn;
        private readonly Button _syncBtn;
        private readonly Button _cancelBtn;
        private readonly TextBox _logBox;

        private Process _activeProc;
        private bool _serviceInstalled;
        private string _spotifyClientId = "";
        private string _spotifyRedirectUri = "http://127.0.0.1:8888/callback";

        public UpdaterDialog(Action<string, string> addFolderToPlayer)
        {
            _addFolderToPlayer = addFolderToPlayer;

            Text = "Updater — YouTube & Spotify 2-Way Sync";
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimumSize = new Size(S(740), S(580));
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = true;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(S(780), S(620));
            BackColor = UiPalette.BgWindow;
            ForeColor = UiPalette.TextPrimary;
            Font = new Font("Segoe UI", 9f);
            HandleCreated += (s, e) =>
            {
                Theme.Current.ApplyTitleBar(Handle);
                Theme.Current.ApplyControl(_playlistList);
                Theme.Current.ApplyControl(_logBox);
            };
            FormClosing += (s, e) => StopActiveProcess();

            int pad = S(16);
            int innerW = ClientSize.Width - pad * 2;
            int y = S(14);

            Controls.Add(DialogUi.SectionLabel("ENVIRONMENT", pad, y, innerW));
            y += S(20);

            var envBox = MakeCard(pad, y, innerW, S(42));
            _depsLabel = new Label
            {
                Text = "Checking Python, yt-dlp, mutagen, and ffmpeg...",
                Location = new Point(S(12), S(12)),
                Size = new Size(innerW - S(150), S(20)),
                ForeColor = UiPalette.TextSecondary,
                BackColor = UiPalette.BgSurface,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };
            _installDepsBtn = DialogUi.MakeButton("Install Deps", new Point(innerW - S(122), S(7)), new Size(S(110), S(28)), false);
            _installDepsBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _installDepsBtn.Enabled = false;
            _installDepsBtn.Click += (s, e) => RunStreamingCommand("updater.py", new string[] { "--install-deps" }, "Install Dependencies");
            envBox.Controls.Add(_depsLabel);
            envBox.Controls.Add(_installDepsBtn);
            Controls.Add(envBox);
            y += envBox.Height + S(12);

            Controls.Add(DialogUi.SectionLabel("SYNCED PLAYLISTS (YOUTUBE & SPOTIFY)", pad, y, innerW));
            y += S(20);

            _playlistList = new ListView
            {
                Location = new Point(pad, y),
                Size = new Size(innerW, S(160)),
                View = View.Details,
                FullRowSelect = true,
                HideSelection = false,
                MultiSelect = false,
                OwnerDraw = true,
                BackColor = UiPalette.BgSurface,
                ForeColor = UiPalette.TextHeading,
                BorderStyle = BorderStyle.FixedSingle,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };
            _playlistList.Columns.Add("Source", S(74));
            _playlistList.Columns.Add("Name", S(130));
            _playlistList.Columns.Add("Folder", S(236));
            _playlistList.Columns.Add("URL", Math.Max(S(240), innerW - S(444)));
            _playlistList.DrawColumnHeader += (s, e) =>
            {
                using (var bg = new SolidBrush(UiPalette.BgSurfaceAlt))
                    e.Graphics.FillRectangle(bg, e.Bounds);
                using (var pen = new Pen(UiPalette.Border))
                {
                    e.Graphics.DrawLine(pen, e.Bounds.Right - 1, e.Bounds.Top + 2, e.Bounds.Right - 1, e.Bounds.Bottom - 2);
                    e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                }
                TextRenderer.DrawText(
                    e.Graphics,
                    e.Header.Text,
                    new Font("Segoe UI Semibold", 8.5f),
                    new Rectangle(e.Bounds.X + S(6), e.Bounds.Y, e.Bounds.Width - S(8), e.Bounds.Height),
                    UiPalette.TextSecondary,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            };
            _playlistList.DrawItem += (s, e) => { e.DrawDefault = false; };
            _playlistList.DrawSubItem += (s, e) =>
            {
                bool sel = e.Item.Selected;
                using (var bg = new SolidBrush(sel ? UiPalette.BgHover : UiPalette.BgSurface))
                    e.Graphics.FillRectangle(bg, e.Bounds);
                Color fg = (e.ColumnIndex == 0) ? UiPalette.AccentBright : UiPalette.TextHeading;
                TextRenderer.DrawText(
                    e.Graphics,
                    e.SubItem.Text,
                    _playlistList.Font,
                    new Rectangle(e.Bounds.X + S(6), e.Bounds.Y, e.Bounds.Width - S(8), e.Bounds.Height),
                    fg,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            };
            Controls.Add(_playlistList);
            y += _playlistList.Height + S(8);

            var addPlBtn = DialogUi.MakeButton("Add...", new Point(pad, y), new Size(S(82), S(28)), true);
            addPlBtn.Click += (s, e) => AddPlaylist();
            var editPlBtn = DialogUi.MakeButton("Edit...", new Point(pad + S(90), y), new Size(S(82), S(28)), false);
            editPlBtn.Click += (s, e) => EditSelectedPlaylist();
            var rmPlBtn = DialogUi.MakeButton("Remove", new Point(pad + S(180), y), new Size(S(82), S(28)), false);
            rmPlBtn.Click += (s, e) => RemoveSelectedPlaylist();
            var openPlBtn = DialogUi.MakeButton("Add Folder to Player", new Point(pad + S(270), y), new Size(S(156), S(28)), false);
            openPlBtn.Click += (s, e) => OpenSelectedInPlayer();
            var refreshBtn = DialogUi.MakeButton("Refresh", new Point(pad + innerW - S(86), y), new Size(S(86), S(28)), false);
            refreshBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            refreshBtn.Click += (s, e) => RefreshStatusAsync();
            Controls.AddRange(new Control[] { addPlBtn, editPlBtn, rmPlBtn, openPlBtn, refreshBtn });
            y += S(40);

            Controls.Add(DialogUi.SectionLabel("ACCOUNTS & BACKGROUND SERVICE", pad, y, innerW));
            y += S(20);

            var acctBox = MakeCard(pad, y, innerW, S(96));
            int colMid = innerW / 2;

            _ytStatusLbl = new Label
            {
                Text = "YouTube: checking...",
                Location = new Point(S(12), S(14)),
                Size = new Size(colMid - S(142), S(20)),
                ForeColor = UiPalette.TextPrimary,
                BackColor = UiPalette.BgSurface,
            };
            var ytBtn = DialogUi.MakeButton("YouTube Login...", new Point(colMid - S(128), S(9)), new Size(S(116), S(28)), false);
            ytBtn.Click += (s, e) => OpenYouTubeLogin();

            _spStatusLbl = new Label
            {
                Text = "Spotify: checking...",
                Location = new Point(S(12), S(54)),
                Size = new Size(colMid - S(142), S(20)),
                ForeColor = UiPalette.TextPrimary,
                BackColor = UiPalette.BgSurface,
            };
            var spBtn = DialogUi.MakeButton("Spotify Login...", new Point(colMid - S(128), S(49)), new Size(S(116), S(28)), false);
            spBtn.Click += (s, e) => OpenSpotifyLogin();

            _svcStatusLbl = new Label
            {
                Text = "Background Service (logon + every 10 min): ...",
                Location = new Point(colMid + S(12), S(22)),
                Size = new Size(colMid - S(28), S(20)),
                ForeColor = UiPalette.TextPrimary,
                BackColor = UiPalette.BgSurface,
            };
            _svcToggleBtn = DialogUi.MakeButton("Turn ON", new Point(colMid + S(12), S(49)), new Size(S(128), S(28)), false);
            _svcToggleBtn.Click += (s, e) => ToggleBackgroundService();

            acctBox.Controls.AddRange(new Control[] { _ytStatusLbl, ytBtn, _spStatusLbl, spBtn, _svcStatusLbl, _svcToggleBtn });
            Controls.Add(acctBox);
            y += acctBox.Height + S(12);

            _syncBtn = DialogUi.MakeButton("Sync All Now", new Point(pad, y), new Size(S(118), S(30)), true);
            _syncBtn.Click += (s, e) => RunStreamingCommand("updater.py", new string[0], "Sync All Playlists");
            _cancelBtn = DialogUi.MakeButton("Cancel", new Point(pad + S(126), y), new Size(S(80), S(30)), false);
            _cancelBtn.Enabled = false;
            _cancelBtn.Click += (s, e) => StopActiveProcess();

            var pruneBtn = DialogUi.MakeButton("Prune Only", new Point(pad + S(218), y), new Size(S(92), S(30)), false);
            pruneBtn.Click += (s, e) => UpdaterRunner.OpenInteractiveTerminal("updater.py", SelectedPlaylistArgs("--prune"));
            var retrackBtn = DialogUi.MakeButton("Retrack", new Point(pad + S(316), y), new Size(S(80), S(30)), false);
            retrackBtn.Click += (s, e) => UpdaterRunner.OpenInteractiveTerminal("updater.py", SelectedPlaylistArgs("--retrack"));
            var dupBtn = DialogUi.MakeButton("Duplicates", new Point(pad + S(402), y), new Size(S(92), S(30)), false);
            dupBtn.Click += (s, e) => UpdaterRunner.OpenInteractiveTerminal("duplicates.py", SelectedPlaylistArgs());

            var closeBtn = DialogUi.MakeButton("Close", new Point(pad + innerW - S(86), y), new Size(S(86), S(30)), false);
            closeBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            closeBtn.DialogResult = DialogResult.Cancel;
            closeBtn.Click += (s, e) => Close();

            Controls.AddRange(new Control[] { _syncBtn, _cancelBtn, pruneBtn, retrackBtn, dupBtn, closeBtn });
            y += S(40);

            _logBox = new TextBox
            {
                Location = new Point(pad, y),
                Size = new Size(innerW, ClientSize.Height - y - pad),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.FromArgb(14, 14, 18),
                ForeColor = UiPalette.TextPrimary,
                Font = new Font("Consolas", 8.5f),
                BorderStyle = BorderStyle.FixedSingle,
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            };
            Controls.Add(_logBox);

            Shown += (s, e) =>
            {
                if (!UpdaterRunner.DisableAutoRefreshInTests) RefreshStatusAsync();
            };
        }

        private static int S(float px) { return Dpi.Px(px); }

        private Panel MakeCard(int x, int y, int w, int h)
        {
            var p = new Panel
            {
                Location = new Point(x, y),
                Size = new Size(w, h),
                BackColor = UiPalette.BgSurface,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };
            p.Paint += (s, e) =>
            {
                using (var pen = new Pen(UiPalette.Border))
                    e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
            };
            return p;
        }

        private string[] SelectedPlaylistArgs(string flag = null)
        {
            var args = new List<string>();
            if (!string.IsNullOrEmpty(flag)) args.Add(flag);
            if (_playlistList.SelectedItems.Count > 0)
            {
                args.Add("--playlist");
                args.Add(_playlistList.SelectedItems[0].SubItems[1].Text);
            }
            return args.ToArray();
        }

        private void AppendLog(string line)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<string>(AppendLog), line); } catch { }
                return;
            }
            _logBox.AppendText(line + Environment.NewLine);
        }

        private void RefreshStatusAsync()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                int code;
                string err;
                var status = UpdaterRunner.RunScriptJson("updater.py", new string[] { "--status", "--json" }, 15000, out code, out err);
                if (IsDisposed) return;
                try { BeginInvoke(new Action(() => ApplyStatus(status, err))); } catch { }
            });
        }

        private void ApplyStatus(Dictionary<string, object> status, string err)
        {
            if (status == null)
            {
                _depsLabel.Text = string.IsNullOrEmpty(err) ? "Updater status unavailable." : err;
                _depsLabel.ForeColor = Color.FromArgb(245, 160, 110);
                _installDepsBtn.Enabled = false;
                return;
            }

            var deps = UpdaterRunner.GetDict(status, "deps");
            bool ytDlp = UpdaterRunner.GetBool(deps, "yt_dlp");
            bool mutagen = UpdaterRunner.GetBool(deps, "mutagen");
            bool ffmpeg = UpdaterRunner.GetBool(deps, "ffmpeg");
            bool ready = ytDlp && mutagen && ffmpeg;
            _depsLabel.Text = string.Format(
                "Python {0}   |   yt-dlp: {1}   |   mutagen: {2}   |   ffmpeg: {3}",
                UpdaterRunner.GetString(deps, "python_version"),
                ytDlp ? "OK" : "MISSING",
                mutagen ? "OK" : "MISSING",
                ffmpeg ? "OK" : "MISSING");
            _depsLabel.ForeColor = ready ? Color.FromArgb(120, 220, 150) : Color.FromArgb(245, 160, 110);
            _installDepsBtn.Enabled = !(ytDlp && mutagen);

            var yt = UpdaterRunner.GetDict(status, "youtube");
            bool ytSigned = UpdaterRunner.GetBool(yt, "signed_in");
            string ytLabel = UpdaterRunner.GetString(yt, "label");
            _ytStatusLbl.Text = ytSigned ? ("YouTube: " + ytLabel) : "YouTube: Not signed in";
            _ytStatusLbl.ForeColor = ytSigned ? Color.FromArgb(120, 220, 150) : UiPalette.TextSecondary;

            var sp = UpdaterRunner.GetDict(status, "spotify");
            bool spSigned = UpdaterRunner.GetBool(sp, "signed_in");
            string spName = UpdaterRunner.GetString(sp, "display_name");
            _spotifyClientId = UpdaterRunner.GetString(sp, "client_id");
            string redir = UpdaterRunner.GetString(sp, "redirect_uri");
            if (!string.IsNullOrEmpty(redir)) _spotifyRedirectUri = redir;
            _spStatusLbl.Text = spSigned
                ? ("Spotify: " + (string.IsNullOrEmpty(spName) ? "Signed in" : spName))
                : "Spotify: Not signed in";
            _spStatusLbl.ForeColor = spSigned ? Color.FromArgb(120, 220, 150) : UiPalette.TextSecondary;

            var svc = UpdaterRunner.GetDict(status, "service");
            _serviceInstalled = UpdaterRunner.GetBool(svc, "installed");
            _svcStatusLbl.Text = _serviceInstalled
                ? "Background Service: ON (logon + every 10 min)"
                : "Background Service: OFF";
            _svcStatusLbl.ForeColor = _serviceInstalled ? Color.FromArgb(120, 220, 150) : UiPalette.TextSecondary;
            _svcToggleBtn.Text = _serviceInstalled ? "Turn OFF" : "Turn ON";

            _playlistList.BeginUpdate();
            _playlistList.Items.Clear();
            object rawPlaylists;
            if (status.TryGetValue("playlists", out rawPlaylists) && rawPlaylists is object[])
            {
                foreach (object obj in (object[])rawPlaylists)
                {
                    var pl = obj as Dictionary<string, object>;
                    if (pl == null) continue;
                    string prov = UpdaterRunner.GetString(pl, "provider").ToUpperInvariant();
                    string name = UpdaterRunner.GetString(pl, "name");
                    string folder = UpdaterRunner.GetString(pl, "folder");
                    string url = UpdaterRunner.GetString(pl, "url");
                    var item = new ListViewItem(new string[] { prov, name, folder, url });
                    _playlistList.Items.Add(item);
                }
            }
            _playlistList.EndUpdate();
        }

        private void AddPlaylist()
        {
            using (var dlg = new UpdaterPlaylistEditDialog("Add Playlist", "", "", "", false))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                int code;
                string err;
                var res = UpdaterRunner.RunScriptJson(
                    "playlists.py",
                    new string[] { "add", dlg.PlaylistName, dlg.PlaylistUrl, dlg.FolderPath, "--json" },
                    15000,
                    out code,
                    out err);
                if (res == null || !UpdaterRunner.GetBool(res, "ok"))
                {
                    string msg = res != null ? UpdaterRunner.GetString(res, "message") : err;
                    MessageBox.Show(this, string.IsNullOrEmpty(msg) ? "Could not add playlist." : msg, "Add Playlist", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                AppendLog("Added playlist '" + dlg.PlaylistName + "' -> " + dlg.FolderPath);
                RefreshStatusAsync();
            }
        }

        private void EditSelectedPlaylist()
        {
            if (_playlistList.SelectedItems.Count == 0) return;
            var sel = _playlistList.SelectedItems[0];
            string name = sel.SubItems[1].Text;
            string folder = sel.SubItems[2].Text;
            string url = sel.SubItems[3].Text;
            using (var dlg = new UpdaterPlaylistEditDialog("Edit Playlist", name, url, folder, true))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                int code;
                string err;
                var res = UpdaterRunner.RunScriptJson(
                    "playlists.py",
                    new string[] { "edit", name, "--url", dlg.PlaylistUrl, "--folder", dlg.FolderPath, "--json" },
                    15000,
                    out code,
                    out err);
                if (res == null || !UpdaterRunner.GetBool(res, "ok"))
                {
                    string msg = res != null ? UpdaterRunner.GetString(res, "message") : err;
                    MessageBox.Show(this, string.IsNullOrEmpty(msg) ? "Could not edit playlist." : msg, "Edit Playlist", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                AppendLog("Updated playlist '" + name + "'.");
                RefreshStatusAsync();
            }
        }

        private void RemoveSelectedPlaylist()
        {
            if (_playlistList.SelectedItems.Count == 0) return;
            string name = _playlistList.SelectedItems[0].SubItems[1].Text;
            if (MessageBox.Show(
                this,
                "Remove '" + name + "' from Updater sync?\n\nLocal audio files will NOT be deleted.",
                "Remove Playlist",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes) return;
            int code;
            string err;
            var res = UpdaterRunner.RunScriptJson(
                "playlists.py",
                new string[] { "remove", name, "--json" },
                15000,
                out code,
                out err);
            if (res == null || !UpdaterRunner.GetBool(res, "ok"))
            {
                string msg = res != null ? UpdaterRunner.GetString(res, "message") : err;
                MessageBox.Show(this, string.IsNullOrEmpty(msg) ? "Could not remove playlist." : msg, "Remove Playlist", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            AppendLog("Removed '" + name + "' from sync (local files kept).");
            RefreshStatusAsync();
        }

        private void OpenSelectedInPlayer()
        {
            if (_playlistList.SelectedItems.Count == 0) return;
            string name = _playlistList.SelectedItems[0].SubItems[1].Text;
            string folder = _playlistList.SelectedItems[0].SubItems[2].Text;
            if (!Directory.Exists(folder))
            {
                MessageBox.Show(this, "Folder does not exist yet: " + folder, "Add Folder", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (_addFolderToPlayer != null) _addFolderToPlayer(name, folder);
            AppendLog("Added folder '" + folder + "' to player playlist '" + name + "'.");
        }

        private void OpenYouTubeLogin()
        {
            string err;
            var browsers = UpdaterRunner.RunScriptJsonList("signin.py", new string[] { "--list-browsers", "--json" }, 10000, out err);
            if (browsers == null || browsers.Count == 0)
            {
                MessageBox.Show(this, "No supported browser found (Firefox works best on Windows).\n" + err, "YouTube Login", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (var dlg = new YouTubeLoginDialog(browsers))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                if (dlg.SignOutRequested)
                {
                    int c;
                    string e2;
                    UpdaterRunner.RunScriptJson("signin.py", new string[] { "--signout", "--json" }, 10000, out c, out e2);
                    AppendLog("Signed out from YouTube.");
                }
                else
                {
                    AppendLog("Checking " + dlg.SelectedBrowser + "'s YouTube cookies...");
                    int c;
                    string e2;
                    var res = UpdaterRunner.RunScriptJson("signin.py", new string[] { "--set-browser", dlg.SelectedBrowser, "--json" }, 30000, out c, out e2);
                    string msg = res != null ? UpdaterRunner.GetString(res, "message") : e2;
                    AppendLog(msg);
                    if (res == null || !UpdaterRunner.GetBool(res, "ok"))
                        MessageBox.Show(this, msg, "YouTube Login", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                RefreshStatusAsync();
            }
        }

        private void OpenSpotifyLogin()
        {
            using (var dlg = new SpotifyLoginDialog(_spotifyClientId, _spotifyRedirectUri))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                if (dlg.SignOutRequested)
                {
                    int c;
                    string e2;
                    UpdaterRunner.RunScriptJson("spotify_auth.py", new string[] { "--signout", "--json" }, 10000, out c, out e2);
                    AppendLog("Signed out from Spotify.");
                    RefreshStatusAsync();
                    return;
                }
                RunStreamingCommand("spotify_auth.py", new string[] { "--client-id", dlg.ClientId }, "Spotify Login");
            }
        }

        private void ToggleBackgroundService()
        {
            string action = _serviceInstalled ? "uninstall" : "install";
            RunStreamingCommand("setup_logon.py", new string[] { action }, "Background Service (" + action + ")");
        }

        private void RunStreamingCommand(string scriptName, string[] args, string label)
        {
            if (_activeProc != null)
            {
                MessageBox.Show(this, "Another Updater task is already running.", "Updater", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string updaterDir = UpdaterRunner.FindUpdaterDir();
            if (updaterDir == null)
            {
                AppendLog("Error: updater folder not found.");
                return;
            }
            string pyExe, pyPrefix;
            if (!UpdaterRunner.TryFindPython(out pyExe, out pyPrefix))
            {
                AppendLog("Error: Python 3 not found on PATH.");
                return;
            }
            string scriptPath = Path.Combine(updaterDir, scriptName);
            string fullArgs = (string.IsNullOrEmpty(pyPrefix) ? "" : (pyPrefix + " ")) + UpdaterRunner.BuildArgs(scriptPath, args);
            AppendLog("=== " + label + " ===");
            _syncBtn.Enabled = false;
            _cancelBtn.Enabled = true;

            try
            {
                var psi = new ProcessStartInfo(pyExe, fullArgs)
                {
                    WorkingDirectory = updaterDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    RedirectStandardInput = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                };
                var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                proc.OutputDataReceived += (s, e) => { if (e.Data != null) AppendLog(e.Data); };
                proc.ErrorDataReceived += (s, e) => { if (e.Data != null) AppendLog(e.Data); };
                proc.Exited += (s, e) =>
                {
                    int exitCode = -1;
                    try { exitCode = proc.ExitCode; } catch { }
                    try { proc.Dispose(); } catch { }
                    _activeProc = null;
                    if (!IsDisposed)
                    {
                        try
                        {
                            BeginInvoke(new Action(() =>
                            {
                                _syncBtn.Enabled = true;
                                _cancelBtn.Enabled = false;
                                AppendLog("=== Finished (exit " + exitCode + ") ===");
                                RefreshStatusAsync();
                            }));
                        }
                        catch { }
                    }
                };
                _activeProc = proc;
                proc.Start();
                try { proc.StandardInput.Close(); } catch { }
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
            }
            catch (Exception ex)
            {
                _activeProc = null;
                _syncBtn.Enabled = true;
                _cancelBtn.Enabled = false;
                AppendLog("Failed to start: " + ex.Message);
            }
        }

        private void StopActiveProcess()
        {
            var p = _activeProc;
            if (p == null) return;
            try
            {
                if (!p.HasExited) p.Kill();
            }
            catch { }
        }
    }

    internal sealed class UpdaterPlaylistEditDialog : Form
    {
        private readonly TextBox _nameBox;
        private readonly TextBox _urlBox;
        private readonly TextBox _folderBox;

        public string PlaylistName { get { return _nameBox.Text.Trim(); } }
        public string PlaylistUrl { get { return _urlBox.Text.Trim(); } }
        public string FolderPath { get { return _folderBox.Text.Trim(); } }

        public UpdaterPlaylistEditDialog(string title, string name, string url, string folder, bool lockName)
        {
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(Dpi.Px(520), Dpi.Px(216));
            BackColor = UiPalette.BgWindow;
            ForeColor = UiPalette.TextPrimary;
            Font = new Font("Segoe UI", 9f);
            HandleCreated += (s, e) => Theme.Current.ApplyTitleBar(Handle);

            int pad = Dpi.Px(16);
            int w = ClientSize.Width - pad * 2;
            int y = Dpi.Px(14);

            Controls.Add(new Label { Text = "Name:", Location = new Point(pad, y), AutoSize = true, ForeColor = UiPalette.TextSecondary });
            y += Dpi.Px(19);
            _nameBox = MakeInput(pad, y, w, name);
            _nameBox.ReadOnly = lockName;
            y += Dpi.Px(34);

            Controls.Add(new Label { Text = "YouTube or Spotify Playlist URL (or YouTube ID):", Location = new Point(pad, y), AutoSize = true, ForeColor = UiPalette.TextSecondary });
            y += Dpi.Px(19);
            _urlBox = MakeInput(pad, y, w, url);
            y += Dpi.Px(34);

            Controls.Add(new Label { Text = "Local Audio Folder:", Location = new Point(pad, y), AutoSize = true, ForeColor = UiPalette.TextSecondary });
            y += Dpi.Px(19);
            _folderBox = MakeInput(pad, y, w - Dpi.Px(88), folder);
            var browseBtn = DialogUi.MakeButton("Browse...", new Point(pad + w - Dpi.Px(80), y - 1), new Size(Dpi.Px(80), Dpi.Px(26)), false);
            browseBtn.Click += (s, e) =>
            {
                using (var fb = new FolderBrowserDialog())
                {
                    if (Directory.Exists(_folderBox.Text)) fb.SelectedPath = _folderBox.Text;
                    if (fb.ShowDialog(this) == DialogResult.OK) _folderBox.Text = fb.SelectedPath;
                }
            };
            Controls.Add(browseBtn);
            y += Dpi.Px(40);

            var cancelBtn = DialogUi.MakeButton("Cancel", new Point(ClientSize.Width - pad - Dpi.Px(84), y), new Size(Dpi.Px(84), Dpi.Px(30)), false);
            cancelBtn.DialogResult = DialogResult.Cancel;
            var saveBtn = DialogUi.MakeButton("Save", new Point(cancelBtn.Left - Dpi.Px(92), y), new Size(Dpi.Px(84), Dpi.Px(30)), true);
            saveBtn.Click += (s, e) =>
            {
                if (string.IsNullOrEmpty(PlaylistName) || string.IsNullOrEmpty(PlaylistUrl) || string.IsNullOrEmpty(FolderPath))
                {
                    MessageBox.Show(this, "Name, URL, and folder are all required.", title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                DialogResult = DialogResult.OK;
                Close();
            };

            AcceptButton = saveBtn;
            CancelButton = cancelBtn;
            Controls.AddRange(new Control[] { _nameBox, _urlBox, _folderBox, saveBtn, cancelBtn });
        }

        private static TextBox MakeInput(int x, int y, int w, string value)
        {
            return new TextBox
            {
                Location = new Point(x, y),
                Width = w,
                Text = value ?? "",
                BackColor = UiPalette.BgSurfaceAlt,
                ForeColor = UiPalette.TextHeading,
                BorderStyle = BorderStyle.FixedSingle,
            };
        }
    }

    internal sealed class YouTubeLoginDialog : Form
    {
        private readonly ComboBox _combo;
        public string SelectedBrowser { get { return _combo.SelectedItem != null ? _combo.SelectedItem.ToString() : ""; } }
        public bool SignOutRequested { get; private set; }

        public YouTubeLoginDialog(List<Dictionary<string, object>> browsers)
        {
            Text = "YouTube Login";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(Dpi.Px(430), Dpi.Px(182));
            BackColor = UiPalette.BgWindow;
            ForeColor = UiPalette.TextPrimary;
            Font = new Font("Segoe UI", 9f);
            HandleCreated += (s, e) => { Theme.Current.ApplyTitleBar(Handle); Theme.Current.ApplyControl(_combo); };

            int pad = Dpi.Px(16);
            int w = ClientSize.Width - pad * 2;
            var info = new Label
            {
                Text = "Borrow your YouTube login from a signed-in browser.\nFirefox works best on Windows (Chrome/Edge encrypt cookies).",
                Location = new Point(pad, Dpi.Px(14)),
                Size = new Size(w, Dpi.Px(40)),
                ForeColor = UiPalette.TextSecondary,
            };
            _combo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(pad, Dpi.Px(64)),
                Width = w,
                BackColor = UiPalette.BgSurfaceAlt,
                ForeColor = UiPalette.TextHeading,
                FlatStyle = FlatStyle.Flat,
            };
            foreach (var b in browsers) _combo.Items.Add(UpdaterRunner.GetString(b, "label"));
            if (_combo.Items.Count > 0) _combo.SelectedIndex = 0;

            int y = Dpi.Px(120);
            var signOutBtn = DialogUi.MakeButton("Sign Out", new Point(pad, y), new Size(Dpi.Px(88), Dpi.Px(30)), false);
            signOutBtn.Click += (s, e) => { SignOutRequested = true; DialogResult = DialogResult.OK; Close(); };
            var cancelBtn = DialogUi.MakeButton("Cancel", new Point(ClientSize.Width - pad - Dpi.Px(84), y), new Size(Dpi.Px(84), Dpi.Px(30)), false);
            cancelBtn.DialogResult = DialogResult.Cancel;
            var okBtn = DialogUi.MakeButton("Sign In", new Point(cancelBtn.Left - Dpi.Px(92), y), new Size(Dpi.Px(84), Dpi.Px(30)), true);
            okBtn.DialogResult = DialogResult.OK;

            AcceptButton = okBtn;
            CancelButton = cancelBtn;
            Controls.AddRange(new Control[] { info, _combo, signOutBtn, okBtn, cancelBtn });
        }
    }

    internal sealed class SpotifyLoginDialog : Form
    {
        private readonly TextBox _clientIdBox;
        public string ClientId { get { return _clientIdBox.Text.Trim(); } }
        public bool SignOutRequested { get; private set; }

        public SpotifyLoginDialog(string currentClientId, string redirectUri)
        {
            Text = "Spotify Login (OAuth PKCE)";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(Dpi.Px(490), Dpi.Px(220));
            BackColor = UiPalette.BgWindow;
            ForeColor = UiPalette.TextPrimary;
            Font = new Font("Segoe UI", 9f);
            HandleCreated += (s, e) => Theme.Current.ApplyTitleBar(Handle);

            int pad = Dpi.Px(16);
            int w = ClientSize.Width - pad * 2;
            var info = new Label
            {
                Text = "Create a free app at developer.spotify.com/dashboard, add Redirect URI:\n" + redirectUri + "\nthen paste your Client ID below (no Client Secret needed).",
                Location = new Point(pad, Dpi.Px(14)),
                Size = new Size(w, Dpi.Px(58)),
                ForeColor = UiPalette.TextSecondary,
            };
            var lbl = new Label { Text = "Spotify Client ID:", Location = new Point(pad, Dpi.Px(82)), AutoSize = true, ForeColor = UiPalette.TextSecondary };
            _clientIdBox = new TextBox
            {
                Location = new Point(pad, Dpi.Px(104)),
                Width = w,
                Text = currentClientId ?? "",
                BackColor = UiPalette.BgSurfaceAlt,
                ForeColor = UiPalette.TextHeading,
                BorderStyle = BorderStyle.FixedSingle,
            };

            int y = Dpi.Px(160);
            var signOutBtn = DialogUi.MakeButton("Sign Out", new Point(pad, y), new Size(Dpi.Px(88), Dpi.Px(30)), false);
            signOutBtn.Click += (s, e) => { SignOutRequested = true; DialogResult = DialogResult.OK; Close(); };
            var cancelBtn = DialogUi.MakeButton("Cancel", new Point(ClientSize.Width - pad - Dpi.Px(84), y), new Size(Dpi.Px(84), Dpi.Px(30)), false);
            cancelBtn.DialogResult = DialogResult.Cancel;
            var okBtn = DialogUi.MakeButton("Sign In", new Point(cancelBtn.Left - Dpi.Px(92), y), new Size(Dpi.Px(84), Dpi.Px(30)), true);
            okBtn.Click += (s, e) =>
            {
                if (string.IsNullOrEmpty(ClientId))
                {
                    MessageBox.Show(this, "Enter your Spotify Client ID first.", "Spotify Login", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                DialogResult = DialogResult.OK;
                Close();
            };

            AcceptButton = okBtn;
            CancelButton = cancelBtn;
            Controls.AddRange(new Control[] { info, lbl, _clientIdBox, signOutBtn, okBtn, cancelBtn });
        }
    }
}
