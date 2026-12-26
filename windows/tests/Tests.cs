using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using BBMusicPlayer;

internal static class TestRunner
{
    private static readonly List<string> Lines = new List<string>();
    private static int _passed;
    private static int _failed;

    [STAThread]
    private static int Main(string[] args)
    {
        string outDir = args.Length > 0 ? args[0] : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test_out");
        Directory.CreateDirectory(outDir);

        QuietWindows.Install();
        GlobalHotkeyManager.DisableInTests = true;
        PipeControlServer.DisableInTests = true;
        UpdaterRunner.DisableAutoRefreshInTests = true;
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            Run("ReplayGain defaults (Track mode, +0.0 dB without RG)", TestReplayGainDefaults);
            Run("ReplayGain Auto mode & clipping guard", TestReplayGainModesAndClipGuard);
            Run("TrackDelay settings normalization, random range & formatting", TestTrackDelay);
            Run("AudioTagReader extensions & track IDs", TestTagReaderHelpers);
            Run("Spectrum FFT interpolation (no flat bass plateaus, variable bar counts)", TestSpectrumFft);
            Run("Playlist multi-select, drag reorder, and shuffle", TestPlaylistMultiSelectAndReorder);
            Run("Hover mouse Back/Forward navigation & global hotkey precedence", TestHoverMouseNavigation);
            Run("PipeControlServer loopback handles write-first and read-first clients", TestPipeLoopback);
            Run("UpdaterRunner quoting & locator + UpdaterDialog hidden smoke", () => TestUpdaterHidden(outDir));
            Run("MainForm hidden GUI smoke (both layouts) & zero focus steal", () => TestMainFormHidden(outDir));
            Run("OptionsDialog, GlobalHotkeysDialog, TrackDelayDialog, ReplayGainSettingsDialog & SafeDeleteConfirmDialog hidden smoke", () => TestDialogsHidden(outDir));
            Run("Zero foreground hits during entire hidden test run", () =>
            {
                Assert(QuietWindows.ForegroundHits == 0, "ForegroundHits was " + QuietWindows.ForegroundHits);
            });
        }
        finally
        {
            QuietWindows.Uninstall();
        }

        string summary = string.Format("Passed: {0}, Failed: {1}", _passed, _failed);
        Lines.Add(summary);
        File.WriteAllLines(Path.Combine(outDir, "results.txt"), Lines.ToArray());
        return _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action body)
    {
        try
        {
            body();
            _passed++;
            Lines.Add("[PASS] " + name);
        }
        catch (Exception ex)
        {
            _failed++;
            Lines.Add("[FAIL] " + name + " -> " + ex.Message);
        }
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    private static void TestReplayGainDefaults()
    {
        var s = new ReplayGainSettings();
        Assert(s.Mode == ReplayGainMode.Track, "Default mode should be Track");
        Assert(Math.Abs(s.PreampWithRgDb) < 1e-4f, "Default PreampWithRgDb should be 0");
        Assert(Math.Abs(s.PreampWithoutRgDb) < 1e-4f, "Default PreampWithoutRgDb should be 0");
        Assert(s.PreventClipping, "Default PreventClipping should be true");
        Assert(!s.ScanAlbumGain, "Default ScanAlbumGain should be false (Track scan)");

        var untagged = ReplayGainCalculator.Compute(null, s, false);
        Assert(Math.Abs(untagged.EffectiveGainDb) < 1e-4f, "Untagged track should be +0.0 dB");
        Assert(Math.Abs(untagged.LinearMultiplier - 1f) < 1e-4f, "Untagged multiplier should be 1.0");
    }

    private static void TestReplayGainModesAndClipGuard()
    {
        var info = new ReplayGainInfo
        {
            TrackGainDb = -6.0f,
            TrackPeak = 0.95f,
            AlbumGainDb = -3.5f,
            AlbumPeak = 0.99f,
        };
        var auto = new ReplayGainSettings { Mode = ReplayGainMode.Auto, PreventClipping = false };
        var seq = ReplayGainCalculator.Compute(info, auto, false);
        Assert(seq.SourceLabel == "Album", "Auto sequential should use Album");
        Assert(Math.Abs(seq.EffectiveGainDb - (-3.5f)) < 0.01f, "Album gain mismatch");

        var shuf = ReplayGainCalculator.Compute(info, auto, true);
        Assert(shuf.SourceLabel == "Track", "Auto shuffle should use Track");
        Assert(Math.Abs(shuf.EffectiveGainDb - (-6.0f)) < 0.01f, "Track gain mismatch");

        var hot = new ReplayGainInfo { TrackGainDb = +6.0f, TrackPeak = 0.8f };
        var clipSettings = new ReplayGainSettings { Mode = ReplayGainMode.Track, PreampWithRgDb = 3.0f, PreventClipping = true };
        var res = ReplayGainCalculator.Compute(hot, clipSettings, false);
        Assert(res.ClippingPrevented, "Clipping should be prevented");
        Assert(Math.Abs(res.LinearMultiplier - 1.25f) < 0.001f, "Clamped multiplier should be 1/0.8 = 1.25");
    }

    private static void TestTrackDelay()
    {
        var d = new TrackDelaySettings { Enabled = true, DelaySeconds = 180 };
        Assert(d.PickDelaySeconds(new Random(1)) == 180, "Fixed delay should return 180");
        Assert(TrackDelaySettings.FormatSeconds(15) == "15s", "15s format");
        Assert(TrackDelaySettings.FormatSeconds(180) == "3m", "3m format");
        Assert(TrackDelaySettings.FormatSeconds(95) == "1m 35s", "1m 35s format");
        Assert(TrackDelaySettings.FormatCountdown(167.2) == "2:48", "Countdown ceiling format");
        Assert(TrackDelaySettings.FormatCountdown(3665) == "1:01:05", "Countdown hour format");

        d.RandomEnabled = true;
        d.RandomMinSeconds = 120;
        d.RandomMaxSeconds = 60; // swapped intentionally
        d.Normalize();
        Assert(d.RandomMinSeconds == 60 && d.RandomMaxSeconds == 120, "Normalize should swap min/max");
        var rng = new Random(7);
        for (int i = 0; i < 40; i++)
        {
            int picked = d.PickDelaySeconds(rng);
            Assert(picked >= 60 && picked <= 120, "Random delay out of range: " + picked);
        }
        d.Enabled = false;
        Assert(d.PickDelaySeconds(rng) == 0, "Disabled delay should return 0");
    }

    private static void TestTagReaderHelpers()
    {
        Assert(AudioTagReader.IsAudioFile("song.opus"), ".opus should be supported");
        Assert(AudioTagReader.IsAudioFile("track.FLAC"), ".FLAC should be supported");
        Assert(!AudioTagReader.IsAudioFile("notes.txt"), ".txt should not be supported");
        string id1 = AudioTagReader.ComputeTrackId(@"C:\Music\Song.opus");
        string id2 = AudioTagReader.ComputeTrackId(@"c:/music/song.opus");
        Assert(id1 == id2 && id1.Length == 16, "Track IDs should be normalized and deterministic");
    }

    private static void TestSpectrumFft()
    {
        var samples = new float[AudioEngine.FftSize];
        double sr = 48000.0;
        for (int i = 0; i < samples.Length; i++)
        {
            double t = i / sr;
            samples[i] = (float)(
                0.35 * Math.Sin(2.0 * Math.PI * 80.0 * t) +
                0.25 * Math.Sin(2.0 * Math.PI * 440.0 * t) +
                0.20 * Math.Sin(2.0 * Math.PI * 1800.0 * t) +
                0.15 * Math.Sin(2.0 * Math.PI * 7000.0 * t));
        }

        foreach (int barCount in new[] { 32, 64, 96 })
        {
            var bins = new float[barCount];
            AudioEngine.ComputeSpectrumFromSamples(samples, bins);

            // Count longest run of non-zero identical adjacent bars (old bug had 7-8 identical bass bars)
            int maxRun = 1, curRun = 1;
            int nonZero = 0;
            for (int i = 0; i < barCount; i++)
            {
                if (bins[i] > 0.05f) nonZero++;
                if (i > 0 && bins[i] > 0.05f && Math.Abs(bins[i] - bins[i - 1]) < 1e-4f)
                {
                    curRun++;
                    if (curRun > maxRun) maxRun = curRun;
                }
                else
                {
                    curRun = 1;
                }
            }
            Assert(nonZero >= barCount / 6, "Expected active spectrum bars for count " + barCount + ", got " + nonZero);
            Assert(maxRun <= 2, "Adjacent spectrum bars plateaued identically (run=" + maxRun + ") for count " + barCount);
        }
    }

    private static void TestPlaylistMultiSelectAndReorder()
    {
        using (var pv = new VirtualPlaylistView())
        {
            var tracks = new List<Track>();
            for (int i = 0; i < 10; i++)
                tracks.Add(new Track { Id = "id" + i, Title = "Track " + i, DurationMs = 10000 + i * 1000 });
            pv.SetTracks(tracks);

            pv.SelectAll();
            Assert(pv.SelectedCount == 10, "SelectAll should select all 10 tracks");

            pv.SelectedIndex = 2;
            Assert(pv.SelectedCount == 1, "Single select should have count 1");
            Assert(pv.MoveSelectedTo(8), "Moving index 2 to 8 should report change");
            Assert(tracks[7].Id == "id2", "Moved track should land at index 7 (got " + tracks[7].Id + ")");
            Assert(tracks.Count == 10, "Reorder must preserve track count");

            pv.SelectAll();
            Assert(pv.ShuffleSelected(new Random(42)), "ShuffleSelected on 10 tracks should report change");
            var ids = new HashSet<string>();
            foreach (var t in tracks) ids.Add(t.Id);
            Assert(ids.Count == 10, "Shuffle must keep all 10 unique tracks");
        }
    }

    private static void TestHoverMouseNavigation()
    {
        const uint X1 = 1u << 16;
        const uint X2 = 2u << 16;
        Func<int, bool> noKeys = vk => false;
        Func<int, bool> ctrlDown = vk => vk == GlobalHotkeyManager.VK_CONTROL;
        Func<int, int, bool> overApp = (x, y) => true;
        Func<int, int, bool> outsideApp = (x, y) => false;

        using (var mgr = new GlobalHotkeyManager(null, _ => { }))
        {
            // Works while hovering even when global hotkeys are disabled
            mgr.Configure(new List<HotkeyBinding>(), false);
            bool sup;
            string act = mgr.ProcessMouseMessage(GlobalHotkeyManager.WM_XBUTTONDOWN, X1, 100, 100, overApp, noKeys, out sup);
            Assert(act == "Prev" && sup, "Hover XButton1 should dispatch Prev and suppress when global hotkeys are off");
            act = mgr.ProcessMouseMessage(GlobalHotkeyManager.WM_XBUTTONUP, X1, 100, 100, outsideApp, noKeys, out sup);
            Assert(act == null && sup, "Matching XButton1 UP should be suppressed even if cursor moved away");
            act = mgr.ProcessMouseMessage(GlobalHotkeyManager.WM_XBUTTONUP, X1, 100, 100, outsideApp, noKeys, out sup);
            Assert(act == null && !sup, "Stray XButton1 UP must not be suppressed");

            act = mgr.ProcessMouseMessage(GlobalHotkeyManager.WM_XBUTTONDOWN, X2, 100, 100, overApp, noKeys, out sup);
            Assert(act == "Next" && sup, "Hover XButton2 should dispatch Next and suppress");
            mgr.ProcessMouseMessage(GlobalHotkeyManager.WM_XBUTTONUP, X2, 100, 100, overApp, noKeys, out sup);
            Assert(sup, "Matching XButton2 UP should be suppressed");

            // Outside the window -> ignored
            act = mgr.ProcessMouseMessage(GlobalHotkeyManager.WM_XBUTTONDOWN, X1, 10, 10, outsideApp, noKeys, out sup);
            Assert(act == null && !sup, "XButton1 outside app should be ignored");

            // Modifier held with no matching global binding -> ignored
            act = mgr.ProcessMouseMessage(GlobalHotkeyManager.WM_XBUTTONDOWN, X1, 100, 100, overApp, ctrlDown, out sup);
            Assert(act == null && !sup, "Ctrl+XButton1 should not trigger plain hover prev");

            // Suspended (e.g. capturing a hotkey binding) -> ignored
            mgr.Suspended = true;
            act = mgr.ProcessMouseMessage(GlobalHotkeyManager.WM_XBUTTONDOWN, X2, 100, 100, overApp, noKeys, out sup);
            Assert(act == null && !sup, "Suspended manager must ignore hover mouse clicks");
            mgr.Suspended = false;

            // Global binding takes precedence (no double-fire)
            var bindings = new List<HotkeyBinding>
            {
                new HotkeyBinding { ActionId = "Mute", MouseButton = "XButton1", Suppress = true },
                new HotkeyBinding { ActionId = "PlayPause", MouseButton = "XButton2", Suppress = false },
            };
            mgr.Configure(bindings, true);
            act = mgr.ProcessMouseMessage(GlobalHotkeyManager.WM_XBUTTONDOWN, X1, 100, 100, overApp, noKeys, out sup);
            Assert(act == "Mute" && sup, "Global suppressed XButton1 binding should win over hover Prev");
            mgr.ProcessMouseMessage(GlobalHotkeyManager.WM_XBUTTONUP, X1, 100, 100, overApp, noKeys, out sup);

            act = mgr.ProcessMouseMessage(GlobalHotkeyManager.WM_XBUTTONDOWN, X2, 100, 100, overApp, noKeys, out sup);
            Assert(act == "PlayPause" && !sup, "Global unsuppressed XButton2 binding should win without falling back to hover Next");
        }
    }

    private static void TestMainFormHidden(string outDir)
    {
        var sw = Stopwatch.StartNew();
        using (var form = new MainForm())
        {
            form.SkipSaveOnCloseForTest = true;
            form.Show();
            Application.DoEvents();
            sw.Stop();
            Assert(sw.ElapsedMilliseconds < 2000, "MainForm startup exceeded budget: " + sw.ElapsedMilliseconds + "ms");
            Assert(form.Width >= 760 && form.Height >= 480, "MainForm size invalid");
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var initOrderWrap = typeof(MainForm).GetField("_headerOrderWrap", flags).GetValue(form) as Control;
            var initOrderBtn = typeof(MainForm).GetField("_orderBtn", flags).GetValue(form) as Control;
            var initSearchWrap = typeof(MainForm).GetField("_searchWrap", flags).GetValue(form) as Control;
            if (initOrderWrap != null && initOrderWrap.Visible)
            {
                Assert(initOrderWrap.Width >= initOrderBtn.Width + 4,
                    "Header Order button clipped on startup: wrap=" + initOrderWrap.Width + " btn=" + initOrderBtn.Width);
                if (initSearchWrap != null && initSearchWrap.Visible)
                    Assert(!initOrderWrap.Bounds.IntersectsWith(initSearchWrap.Bounds),
                        "Header Search overlaps Order on startup");
            }
            form.SetLayoutForTest(UiLayout.FoobarDense);
            Application.DoEvents();
            using (var bmp = QuietWindows.GrabWindow(form.Handle))
            {
                if (bmp != null) bmp.Save(Path.Combine(outDir, "main_window.png"));
            }
            form.SetLayoutForTest(UiLayout.ModernSidebar);
            Application.DoEvents();
            var modernHero = typeof(MainForm).GetField("_hero", flags).GetValue(form) as Control;
            var modernBanner = typeof(MainForm).GetField("_statusBanner", flags).GetValue(form) as Label;
            Assert(modernBanner != null && modernHero != null, "Expected hero and statusBanner in Modern Sidebar");
            Assert(modernBanner.Dock == DockStyle.None,
                "Modern Sidebar statusBanner must not stay docked after switching from Foobar Dense (got " + modernBanner.Dock + ")");
            Assert(modernBanner.Top >= Gfx.S(94),
                "Modern Sidebar statusBanner overlaps hero playlist title/subtitle: top=" + modernBanner.Top + " expected>=" + Gfx.S(94));
            Assert(modernBanner.Bottom <= modernHero.ClientSize.Height,
                "Modern Sidebar statusBanner clips past hero bottom: bottom=" + modernBanner.Bottom + " heroH=" + modernHero.ClientSize.Height);
            modernBanner.Text = "Paused after track  \u2022  Next in 0:15";
            Application.DoEvents();
            using (var bmp = QuietWindows.GrabWindow(form.Handle))
            {
                if (bmp != null) bmp.Save(Path.Combine(outDir, "main_window_modern.png"));
            }
            form.Close();
            Application.DoEvents();
        }
    }

    private static void TestDialogsHidden(string outDir)
    {
        var settings = new AppSettings();
        using (var opt = new OptionsDialog(settings, () => { }))
        {
            opt.Show();
            Application.DoEvents();
            using (var bmp = QuietWindows.GrabWindow(opt.Handle))
            {
                if (bmp != null) bmp.Save(Path.Combine(outDir, "options_dialog.png"));
            }
            opt.Close();
            Application.DoEvents();
        }

        using (var hk = new GlobalHotkeysDialog(settings, null, () => { }))
        {
            hk.Show();
            Application.DoEvents();
            using (var bmp = QuietWindows.GrabWindow(hk.Handle))
            {
                if (bmp != null) bmp.Save(Path.Combine(outDir, "hotkeys_dialog.png"));
            }
            hk.Close();
            Application.DoEvents();
        }

        var delay = new TrackDelaySettings { Enabled = true, DelaySeconds = 180 };
        using (var delayDlg = new TrackDelayDialog(delay, () => { }, () => 167.2, () => { }, () => { }))
        {
            delayDlg.Show();
            Application.DoEvents();
            using (var bmp = QuietWindows.GrabWindow(delayDlg.Handle))
            {
                if (bmp != null) bmp.Save(Path.Combine(outDir, "delay_dialog.png"));
            }
            delayDlg.Close();
            Application.DoEvents();
        }

        var rg = new ReplayGainSettings();
        using (var dlg = new ReplayGainSettingsDialog(rg, () => { }, _ => { }))
        {
            dlg.Show();
            Application.DoEvents();
            using (var bmp = QuietWindows.GrabWindow(dlg.Handle))
            {
                if (bmp != null) bmp.Save(Path.Combine(outDir, "replaygain_dialog.png"));
            }
            dlg.Close();
            Application.DoEvents();
        }

        var dummy = new Track { Id = "t1", Title = "Test Track", FilePath = "test.opus" };
        using (var delDlg = new SafeDeleteConfirmDialog(dummy))
        {
            delDlg.Show();
            Application.DoEvents();
            Button noBtn = null, yesBtn = null;
            foreach (Control c in delDlg.Controls)
            {
                var b = c as Button;
                if (b == null) continue;
                if (b.Text == "No") noBtn = b;
                if (b.Text.StartsWith("Yes")) yesBtn = b;
            }
            Assert(noBtn != null && yesBtn != null, "Expected No and Yes buttons");
            Assert(noBtn.Left < yesBtn.Left - 100, "No button should be on the left, separated from Yes");
            Assert(!yesBtn.Enabled && yesBtn.Text == "Yes (3s)", "Yes button should start disabled at 3s");
            delDlg.Close();
            Application.DoEvents();
        }
    }

    private static void TestUpdaterHidden(string outDir)
    {
        Assert(UpdaterRunner.QuoteArg("simple") == "simple", "Simple arg should stay unquoted");
        Assert(UpdaterRunner.QuoteArg("two words") == "\"two words\"", "Spaces should be quoted");
        Assert(UpdaterRunner.QuoteArg("C:\\path with spaces\\") == "\"C:\\path with spaces\\\\\"", "Trailing backslash before quote must be escaped");
        string built = UpdaterRunner.BuildArgs("updater.py", "--playlist", "my list");
        Assert(built == "updater.py --playlist \"my list\"", "Unexpected BuildArgs: " + built);

        using (var dlg = new UpdaterDialog(null))
        {
            dlg.Show();
            Application.DoEvents();
            using (var bmp = new Bitmap(dlg.Width, dlg.Height))
            {
                dlg.DrawToBitmap(bmp, new Rectangle(0, 0, dlg.Width, dlg.Height));
                bmp.Save(Path.Combine(outDir, "updater_dialog.png"));
            }
            dlg.Close();
            Application.DoEvents();
        }
    }

    private static void TestPipeLoopback()
    {
        string pipeName = "BBMusicPlayer_Test_" + Guid.NewGuid().ToString("N");
        var gotCmd = new ManualResetEventSlim(false);
        var gotEmbedded = new ManualResetEventSlim(false);
        string receivedCmd = "";
        var state = new MusicPipeState { title = "Loopback Song", playing = true, pid = 1234 };

        using (var server = new PipeControlServer(
            pipeName,
            () => state,
            (cmd, val) => { receivedCmd = cmd; gotCmd.Set(); },
            emb => { if (emb) gotEmbedded.Set(); },
            true))
        {
            // Write-first client (mirrors old MusicPipeClient order that used to deadlock)
            using (var c1 = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                c1.Connect(2000);
                byte[] hello = Encoding.UTF8.GetBytes("{\"cmd\":\"hello\",\"embedded\":true}\n");
                Assert(c1.WriteAsync(hello, 0, hello.Length).Wait(1500), "Write-first hello timed out");
                byte[] buf = new byte[2048];
                Task<int> readTask = c1.ReadAsync(buf, 0, buf.Length);
                Assert(readTask.Wait(1500), "Write-first read snapshot timed out");
                string text = Encoding.UTF8.GetString(buf, 0, readTask.Result);
                Assert(text.Contains("Loopback Song"), "Expected snapshot payload, got: " + text);
                Assert(gotEmbedded.Wait(1500), "Server did not mark client embedded");

                byte[] cmdBytes = Encoding.UTF8.GetBytes("{\"cmd\":\"next\"}\n");
                Assert(c1.WriteAsync(cmdBytes, 0, cmdBytes.Length).Wait(1500), "Command write timed out");
                Assert(gotCmd.Wait(1500) && receivedCmd == "next", "Expected command 'next', got: " + receivedCmd);
            }

            // Read-first client
            using (var c2 = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                c2.Connect(2000);
                byte[] buf = new byte[2048];
                Task<int> readTask = c2.ReadAsync(buf, 0, buf.Length);
                Assert(readTask.Wait(1500), "Read-first initial snapshot timed out");
                string text = Encoding.UTF8.GetString(buf, 0, readTask.Result);
                Assert(text.Contains("Loopback Song"), "Read-first snapshot mismatch: " + text);
            }
        }
    }
}
