using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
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
            Run("AudioEngine async coalescing volume writer & smooth PCM gain ramp", TestAsyncVolumeCoalescingAndRamp);
            Run("Playlist multi-select, drag reorder, and shuffle", TestPlaylistMultiSelectAndReorder);
            Run("Hover mouse Back/Forward navigation & global hotkey precedence", TestHoverMouseNavigation);
            Run("In-app mouse Back/Forward (XButton, DblClk, NC, AppCommand, BrowserKeys & hook thread)", TestInAppMouseBackForward);
            Run("PipeControlServer loopback handles write-first and read-first clients", TestPipeLoopback);
            Run("UpdaterRunner quoting & locator + UpdaterDialog hidden smoke", () => TestUpdaterHidden(outDir));
            Run("MusicFolderManager scan, cache reuse, .m3u8 & subfolder playlists", TestMusicFolderScan);
            Run("MusicFolderManager safe move, collision guard, rollback & journal recovery", TestMusicFolderMoveAndRecovery);
            Run("MainForm hidden GUI smoke (both layouts) & zero focus steal", () => TestMainFormHidden(outDir));
            Run("OptionsDialog, MusicFolderDialog, GlobalHotkeysDialog, TrackDelayDialog, ReplayGainSettingsDialog & SafeDeleteConfirmDialog hidden smoke", () => TestDialogsHidden(outDir));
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

        foreach (int barCount in new[] { 32, 64, 96, 160, 240 })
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

        // Verify adjacent drawn spectrum bars always have at least a 1 px gap across narrow & wide widths.
        foreach (int plotW in new[] { 200, 320, 454, 479, 600, 720, 1000 })
        {
            foreach (int barCount in SpectrumAnalyzerControl.BarCountChoices)
            {
                int barW, gap;
                int drawCount = SpectrumAnalyzerControl.ComputeBarLayout(plotW, barCount, out barW, out gap);
                Assert(drawCount >= 1 && drawCount <= barCount, "Invalid drawCount=" + drawCount + " for plotW=" + plotW + " count=" + barCount);
                Assert(barW >= 1 && gap >= 1, "Invalid barW/gap for plotW=" + plotW + " count=" + barCount);
                int prevRight = -1;
                for (int i = 0; i < drawCount; i++)
                {
                    int x = SpectrumAnalyzerControl.GetBarX(i, drawCount, plotW, barW);
                    Assert(x >= 0 && x + barW <= plotW, "Bar out of bounds for plotW=" + plotW + " count=" + barCount + " i=" + i);
                    if (i > 0)
                        Assert(x - prevRight >= gap, "Adjacent spectrum bars touched/blended: plotW=" + plotW + " count=" + barCount + " i=" + i + " gap=" + (x - prevRight));
                    prevRight = x + barW;
                }
            }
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

            // Keyboard hover fallback for mice/drivers that emit VK_BROWSER_BACK / VK_BROWSER_FORWARD
            mgr.Configure(new List<HotkeyBinding>(), true);
            act = mgr.ProcessKeyMessage(GlobalHotkeyManager.VK_BROWSER_BACK, () => true, noKeys, out sup);
            Assert(act == "Prev" && sup, "Hover VK_BROWSER_BACK should dispatch Prev and suppress");
            act = mgr.ProcessKeyMessage(GlobalHotkeyManager.VK_BROWSER_FORWARD, () => true, noKeys, out sup);
            Assert(act == "Next" && sup, "Hover VK_BROWSER_FORWARD should dispatch Next and suppress");
            act = mgr.ProcessKeyMessage(GlobalHotkeyManager.VK_BROWSER_BACK, () => false, noKeys, out sup);
            Assert(act == null && !sup, "VK_BROWSER_BACK outside app should be ignored");
            act = mgr.ProcessKeyMessage(GlobalHotkeyManager.VK_BROWSER_BACK, () => true, ctrlDown, out sup);
            Assert(act == null && !sup, "Ctrl+VK_BROWSER_BACK should not trigger plain hover prev");

            var kbBindings = new List<HotkeyBinding>
            {
                new HotkeyBinding { ActionId = "Mute", KeyCode = GlobalHotkeyManager.VK_BROWSER_BACK, Suppress = false },
            };
            mgr.Configure(kbBindings, true);
            act = mgr.ProcessKeyMessage(GlobalHotkeyManager.VK_BROWSER_BACK, () => true, noKeys, out sup);
            Assert(act == "Mute" && !sup, "Global VK_BROWSER_BACK binding should win without falling back to hover Prev");
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

    private static void TestInAppMouseBackForward()
    {
        const int WM_NCXBUTTONDOWN = 0x00AB;
        const int WM_XBUTTONDOWN = 0x020B;
        const int WM_XBUTTONUP = 0x020C;
        const int WM_XBUTTONDBLCLK = 0x020D;
        const int WM_APPCOMMAND = 0x0319;
        IntPtr X1 = new IntPtr(1 << 16);
        IntPtr X2 = new IntPtr(2 << 16);
        IntPtr APP_BACK_MOUSE = new IntPtr((0x8000 | 1) << 16);
        IntPtr APP_FWD_MOUSE = new IntPtr((0x8000 | 2) << 16);
        IntPtr APP_BACK_OEM = new IntPtr((0x1000 | 1) << 16);
        IntPtr APP_FWD_OEM = new IntPtr((0x1000 | 2) << 16);

        var actions = new List<string>();
        using (var form = new MainForm())
        {
            form.SkipSaveOnCloseForTest = true;
            form.ActionObserverForTest = act => actions.Add(act);
            form.Show();
            Application.DoEvents();
            form.HotkeysForTest.Configure(new List<HotkeyBinding>(), false);

            // 1. Posted WM_XBUTTONDOWN/UP on form & child controls via IMessageFilter (must fire once, no APPCOMMAND double-fire)
            actions.Clear();
            PostMessage(form.Handle, WM_XBUTTONDOWN, X1, IntPtr.Zero);
            PostMessage(form.Handle, WM_XBUTTONUP, X1, IntPtr.Zero);
            PostMessage(form.PlaylistViewForTest.Handle, WM_XBUTTONDOWN, X2, IntPtr.Zero);
            PostMessage(form.PlaylistViewForTest.Handle, WM_XBUTTONUP, X2, IntPtr.Zero);
            PostMessage(form.SpectrumForTest.Handle, WM_XBUTTONDOWN, X1, IntPtr.Zero);
            PostMessage(form.SpectrumForTest.Handle, WM_XBUTTONUP, X1, IntPtr.Zero);
            Application.DoEvents();
            Assert(string.Join(",", actions.ToArray()) == "Prev,Next,Prev",
                "Posted WM_XBUTTONDOWN to form/children expected Prev,Next,Prev, got: " + string.Join(",", actions.ToArray()));

            // 2. Rapid double-click (WM_XBUTTONDBLCLK) must still advance/rewind track
            actions.Clear();
            PostMessage(form.PlaylistViewForTest.Handle, WM_XBUTTONDBLCLK, X2, IntPtr.Zero);
            PostMessage(form.PlaylistViewForTest.Handle, WM_XBUTTONUP, X2, IntPtr.Zero);
            PostMessage(form.PlaylistViewForTest.Handle, WM_XBUTTONDBLCLK, X1, IntPtr.Zero);
            PostMessage(form.PlaylistViewForTest.Handle, WM_XBUTTONUP, X1, IntPtr.Zero);
            Application.DoEvents();
            Assert(string.Join(",", actions.ToArray()) == "Next,Prev",
                "WM_XBUTTONDBLCLK expected Next,Prev, got: " + string.Join(",", actions.ToArray()));

            // 3. Non-client title-bar XButton click (WM_NCXBUTTONDOWN) via SendMessage
            actions.Clear();
            IntPtr r1 = SendMessage(form.Handle, WM_NCXBUTTONDOWN, new IntPtr((1 << 16) | 2), IntPtr.Zero);
            IntPtr r2 = SendMessage(form.Handle, WM_NCXBUTTONDOWN, new IntPtr((2 << 16) | 2), IntPtr.Zero);
            Assert(r1 == (IntPtr)1 && r2 == (IntPtr)1, "WM_NCXBUTTONDOWN should return 1 (handled)");
            Assert(string.Join(",", actions.ToArray()) == "Prev,Next",
                "WM_NCXBUTTONDOWN expected Prev,Next, got: " + string.Join(",", actions.ToArray()));

            // 4. Direct SendMessage WM_XBUTTONDOWN on MainForm and WM_APPCOMMAND bubbling from child controls
            actions.Clear();
            Assert(SendMessage(form.Handle, WM_XBUTTONDOWN, X1, IntPtr.Zero) == (IntPtr)1, "Direct WM_XBUTTONDOWN X1 on form should be handled");
            Assert(SendMessage(form.Handle, WM_XBUTTONDOWN, X2, IntPtr.Zero) == (IntPtr)1, "Direct WM_XBUTTONDOWN X2 on form should be handled");
            Assert(SendMessage(form.PlaylistViewForTest.Handle, WM_APPCOMMAND, form.PlaylistViewForTest.Handle, APP_BACK_MOUSE) == (IntPtr)1,
                "Child PlaylistView WM_APPCOMMAND back should bubble to MainForm");
            Assert(SendMessage(form.SpectrumForTest.Handle, WM_APPCOMMAND, form.SpectrumForTest.Handle, APP_FWD_MOUSE) == (IntPtr)1,
                "Child Spectrum WM_APPCOMMAND forward should bubble to MainForm");
            Assert(string.Join(",", actions.ToArray()) == "Prev,Next,Prev,Next",
                "Direct WM_XBUTTONDOWN & child WM_APPCOMMAND bubble expected Prev,Next,Prev,Next, got: " + string.Join(",", actions.ToArray()));

            // 5. Direct WM_APPCOMMAND (e.g. Logi Options+ / G HUB / multimedia drivers)
            actions.Clear();
            Assert(SendMessage(form.Handle, WM_APPCOMMAND, form.Handle, APP_BACK_MOUSE) == (IntPtr)1, "WM_APPCOMMAND back mouse should be handled");
            Assert(SendMessage(form.Handle, WM_APPCOMMAND, form.Handle, APP_FWD_MOUSE) == (IntPtr)1, "WM_APPCOMMAND fwd mouse should be handled");
            Assert(SendMessage(form.Handle, WM_APPCOMMAND, form.Handle, APP_BACK_OEM) == (IntPtr)1, "WM_APPCOMMAND back oem should be handled");
            Assert(SendMessage(form.Handle, WM_APPCOMMAND, form.Handle, APP_FWD_OEM) == (IntPtr)1, "WM_APPCOMMAND fwd oem should be handled");
            Assert(string.Join(",", actions.ToArray()) == "Prev,Next,Prev,Next",
                "WM_APPCOMMAND expected Prev,Next,Prev,Next, got: " + string.Join(",", actions.ToArray()));

            // 6. BrowserBack / BrowserForward via ProcessCmdKey (e.g. mouse drivers mapping to VK_BROWSER_*)
            actions.Clear();
            var procCmdKey = typeof(MainForm).GetMethod("ProcessCmdKey", BindingFlags.NonPublic | BindingFlags.Instance);
            var dummyMsg = new Message();
            object[] argsBack = new object[] { dummyMsg, Keys.BrowserBack };
            object[] argsFwd = new object[] { dummyMsg, Keys.BrowserForward };
            Assert((bool)procCmdKey.Invoke(form, argsBack), "ProcessCmdKey should handle Keys.BrowserBack");
            Assert((bool)procCmdKey.Invoke(form, argsFwd), "ProcessCmdKey should handle Keys.BrowserForward");
            Assert(string.Join(",", actions.ToArray()) == "Prev,Next",
                "ProcessCmdKey BrowserBack/Forward expected Prev,Next, got: " + string.Join(",", actions.ToArray()));

            // 7. Suspended manager (capturing a hotkey in GlobalHotkeysDialog) must suppress in-app nav
            actions.Clear();
            form.HotkeysForTest.Suspended = true;
            PostMessage(form.Handle, WM_XBUTTONDOWN, X1, IntPtr.Zero);
            Application.DoEvents();
            SendMessage(form.Handle, WM_APPCOMMAND, form.Handle, APP_FWD_MOUSE);
            Assert(!(bool)procCmdKey.Invoke(form, argsBack), "ProcessCmdKey must not steal BrowserBack when suspended");
            Assert(actions.Count == 0, "Suspended manager must not fire in-app mouse nav (got " + actions.Count + ")");
            form.HotkeysForTest.Suspended = false;

            // 8. Global unsuppressed XButton1 binding must not double-fire in-app Prev
            actions.Clear();
            form.HotkeysForTest.Configure(new List<HotkeyBinding>
            {
                new HotkeyBinding { ActionId = "Mute", MouseButton = "XButton1", Suppress = false },
            }, true);
            PostMessage(form.Handle, WM_XBUTTONDOWN, X1, IntPtr.Zero);
            Application.DoEvents();
            SendMessage(form.Handle, WM_APPCOMMAND, form.Handle, APP_BACK_MOUSE);
            Assert(actions.Count == 0, "Unmodified global XButton1 binding must prevent in-app Prev double-fire (got " + actions.Count + ")");
            form.HotkeysForTest.Configure(new List<HotkeyBinding>(), false);
        }

        // 9. Verify real WH_MOUSE_LL runs on a dedicated background thread (never the UI thread) and shuts down cleanly
        uint uiTid = GetCurrentThreadId();
        GlobalHotkeyManager.DisableInTests = false;
        try
        {
            using (var host = new Form())
            using (var mgr = new GlobalHotkeyManager(host, _ => { }))
            {
                host.Show();
                Application.DoEvents();
                mgr.Configure(new List<HotkeyBinding>(), false);
                Assert(mgr.HookThreadIdForTest != 0, "Dedicated hook thread should start when hover mouse nav is enabled");
                Assert(mgr.HookThreadIdForTest != uiTid, "Hook thread must be separate from UI thread so UI stalls cannot drop WH_MOUSE_LL");
                Assert(mgr.HasMouseHookForTest, "WH_MOUSE_LL should be installed on the dedicated hook thread");
            }
        }
        finally
        {
            GlobalHotkeyManager.DisableInTests = true;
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

        using (var mfDlg = new MusicFolderDialog(@"C:\Music\Library", new FolderStats { TrackCount = 42, TotalBytes = 128L * 1024 * 1024 }))
        {
            mfDlg.Show();
            Application.DoEvents();
            using (var bmp = QuietWindows.GrabWindow(mfDlg.Handle))
            {
                if (bmp != null) bmp.Save(Path.Combine(outDir, "music_folder_dialog.png"));
            }
            mfDlg.Close();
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
                Assert(text.Contains("\"embedInTaskbar\":true"), "Expected embedInTaskbar flag in snapshot, got: " + text);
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

    private static void TestMusicFolderScan()
    {
        string root = Path.Combine(Path.GetTempPath(), "bb_mf_scan_" + Guid.NewGuid().ToString("N"));
        try
        {
            string synthDir = Path.Combine(root, "Synthwave");
            string jazzDir = Path.Combine(root, "Jazz");
            Directory.CreateDirectory(synthDir);
            Directory.CreateDirectory(jazzDir);
            string s1 = Path.Combine(synthDir, "01 - Dawn.flac");
            string s2 = Path.Combine(synthDir, "02 - Dusk.mp3");
            string j1 = Path.Combine(jazzDir, "Blue.opus");
            string tmpFile = Path.Combine(root, "ignore.mp3.tmp");
            string dotFile = Path.Combine(root, ".hidden.mp3");
            File.WriteAllBytes(s1, new byte[] { 1, 2, 3, 4 });
            File.WriteAllBytes(s2, new byte[] { 5, 6, 7, 8 });
            File.WriteAllBytes(j1, new byte[] { 9, 10, 11, 12 });
            File.WriteAllBytes(tmpFile, new byte[] { 1, 1 });
            File.WriteAllBytes(dotFile, new byte[] { 2, 2 });
            File.WriteAllText(Path.Combine(root, "NightDrive.m3u8"), "#EXTM3U\nSynthwave/02 - Dusk.mp3\nSynthwave/01 - Dawn.flac\n");

            var manualPl = new Playlist
            {
                Id = "manual-1",
                Name = "My Manual List",
                Tracks = new List<Track> { new Track { Id = "m1", Title = "Manual", FilePath = @"X:\elsewhere\song.mp3" } },
            };
            var existing = new List<Playlist> { new Playlist { Id = "default", Name = "Default" }, manualPl };

            var sw = Stopwatch.StartNew();
            var res = MusicFolderManager.ScanFolder(root, existing, false);
            sw.Stop();
            Assert(sw.ElapsedMilliseconds < 250, "ScanFolder was unexpectedly slow: " + sw.ElapsedMilliseconds + "ms");
            Assert(res.TrackCount == 3, "Expected 3 audio files (ignoring .tmp and dotfiles), got " + res.TrackCount);
            Assert(res.Playlists.Exists(p => p.Id == MusicFolderManager.AllMusicPlaylistId && p.Tracks.Count == 3), "Expected All Music playlist with 3 tracks");
            Assert(res.Playlists.Exists(p => p.Name == "NightDrive" && p.Tracks.Count == 2), "Expected NightDrive m3u8 playlist");
            Assert(res.Playlists.Exists(p => p.Name == "Synthwave" && p.Tracks.Count == 2), "Expected Synthwave folder playlist");
            Assert(res.Playlists.Exists(p => p.Name == "Jazz" && p.Tracks.Count == 1), "Expected Jazz folder playlist");
            Assert(res.Playlists.Exists(p => p.Id == "manual-1"), "Manual playlist must be preserved");
            Assert(!res.Playlists.Exists(p => p.Id == "default"), "Empty Default playlist should be dropped after scanning folder");

            // Attach ReplayGain override and confirm rescan reuses cached track
            var allPl = res.Playlists.Find(p => p.Id == MusicFolderManager.AllMusicPlaylistId);
            allPl.Tracks[0].ReplayGain = new ReplayGainInfo { TrackGainDb = -6.5f, TrackPeak = 0.9f, Source = "test" };
            var res2 = MusicFolderManager.ScanFolder(root, res.Playlists, false);
            Assert(res2.ReusedCount == 3, "Expected all 3 unchanged files reused from cache, got " + res2.ReusedCount);
            var reusedAll = res2.Playlists.Find(p => p.Id == MusicFolderManager.AllMusicPlaylistId);
            Assert(reusedAll.Tracks[0].ReplayGain != null && Math.Abs(reusedAll.Tracks[0].ReplayGain.TrackGainDb.Value - (-6.5f)) < 0.01f, "Cached ReplayGain must persist across rescans");
        }
        finally
        {
            TryCleanupTestTemp(root);
        }
    }

    private static void TestMusicFolderMoveAndRecovery()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "bb_mf_move_" + Guid.NewGuid().ToString("N"));
        string srcDir = Path.Combine(baseDir, "src");
        string dstDir = Path.Combine(baseDir, "dst");
        string journal = Path.Combine(baseDir, "move_journal.json");
        try
        {
            string sub = Path.Combine(srcDir, "Album A");
            Directory.CreateDirectory(sub);
            Directory.CreateDirectory(dstDir);
            byte[] bytesA = new byte[4096];
            byte[] bytesB = new byte[2048];
            for (int i = 0; i < bytesA.Length; i++) bytesA[i] = (byte)(i % 251);
            for (int i = 0; i < bytesB.Length; i++) bytesB[i] = (byte)((i * 3) % 251);

            string fA = Path.Combine(sub, "track1.flac");
            string fExtra = Path.Combine(sub, "bonus.mp3");
            File.WriteAllBytes(fA, bytesA);
            File.WriteAllBytes(fExtra, bytesB);

            // Pre-existing different-size file in destination must NOT be overwritten
            string preExistingSub = Path.Combine(dstDir, "Album A");
            Directory.CreateDirectory(preExistingSub);
            string preExisting = Path.Combine(preExistingSub, "track1.flac");
            File.WriteAllText(preExisting, "PRE-EXISTING-USER-DATA");

            var playlists = new List<Playlist>
            {
                new Playlist
                {
                    Id = "fav",
                    Name = "Favorites",
                    Tracks = new List<Track> { new Track { Id = "t1", Title = "Track 1", FilePath = fA, FileSize = bytesA.Length } },
                },
            };

            // 1. Rejects same and nested folders
            bool threwSame = false;
            try { MusicFolderManager.MoveMusicFolder(srcDir, srcDir, playlists, fA, null, null, journal); }
            catch (MusicFolderException) { threwSame = true; }
            Assert(threwSame, "Expected same-folder exception");

            bool threwNested = false;
            try { MusicFolderManager.MoveMusicFolder(srcDir, Path.Combine(srcDir, "nested"), playlists, fA, null, null, journal); }
            catch (MusicFolderException) { threwNested = true; }
            Assert(threwNested, "Expected nested-folder exception");

            // 2. Cancel mid-move rolls back cleanly and keeps original files & pre-existing dest file
            int progCount = 0;
            bool threwCancel = false;
            try
            {
                MusicFolderManager.MoveMusicFolder(
                    srcDir, dstDir, playlists, fA,
                    (i, tot, name) => progCount++,
                    () => progCount >= 2,
                    journal);
            }
            catch (MusicFolderException) { threwCancel = true; }
            Assert(threwCancel, "Expected cancellation exception");
            Assert(File.Exists(fA), "Source track must remain intact after cancel");
            Assert(File.Exists(fExtra), "Extra source file must remain intact after cancel");
            Assert(File.ReadAllText(preExisting) == "PRE-EXISTING-USER-DATA", "Pre-existing destination file must not be touched on cancel");
            Assert(!File.Exists(journal), "Journal must be deleted after rollback");

            // 3. Full move disambiguates colliding file, updates playlist & lastTrackPath, cleans source
            var moved = MusicFolderManager.MoveMusicFolder(srcDir, dstDir, playlists, fA, null, null, journal);
            Assert(moved.MovedTracks == 1, "Expected 1 moved track");
            Assert(moved.MovedExtraFiles == 1, "Expected 1 moved extra file");
            Assert(!File.Exists(fA), "Old source track should be removed after verified move");
            Assert(!File.Exists(fExtra), "Old extra file should be removed after verified move");
            Assert(!Directory.Exists(sub), "Empty source subfolder should be pruned");
            Assert(File.ReadAllText(preExisting) == "PRE-EXISTING-USER-DATA", "Pre-existing different-size file must remain untouched");
            string newPath = playlists[0].Tracks[0].FilePath;
            Assert(newPath != preExisting && File.Exists(newPath), "Moved track should have disambiguated path in destination");
            Assert(moved.UpdatedLastTrackPath == newPath, "LastTrackFilePath must follow moved track");
            Assert(File.ReadAllBytes(newPath).Length == bytesA.Length, "Moved track size mismatch");
            Assert(File.Exists(Path.Combine(dstDir, "Album A", "bonus.mp3")), "Extra audio file should be moved preserving relative path");
            Assert(!File.Exists(journal), "Journal must be deleted after commit");

            // 4. Startup recovery cleans partial orphan on COPYING phase
            string orphan = Path.Combine(dstDir, "orphan_partial.mp3");
            File.WriteAllText(orphan, "PARTIAL");
            string escapedOrphan = orphan.Replace("\\", "\\\\");
            string escapedSrc = srcDir.Replace("\\", "\\\\");
            string escapedDst = dstDir.Replace("\\", "\\\\");
            File.WriteAllText(journal, "{\"Phase\":\"COPYING\",\"SourceFolder\":\"" + escapedSrc + "\",\"DestFolder\":\"" + escapedDst + "\",\"CreatedDestPaths\":[\"" + escapedOrphan + "\"],\"SourcePaths\":[]}");
            string restored = null;
            string msg = MusicFolderManager.RecoverInterruptedMove(journal, p => restored = p);
            Assert(msg != null && msg.Contains("Recovered"), "Expected recovery message, got: " + msg);
            Assert(!File.Exists(orphan), "Orphan partial file should be deleted on COPYING recovery");
            Assert(MusicFolderManager.IsSameFolder(restored, srcDir), "Source folder should be restored on COPYING recovery");
            Assert(!File.Exists(journal), "Journal should be removed after recovery");
        }
        finally
        {
            TryCleanupTestTemp(baseDir);
        }
    }

    private static void TestAsyncVolumeCoalescingAndRamp()
    {
        using (var engine = new AudioEngine())
        {
            var received = new List<uint>();
            var firstEntered = new ManualResetEventSlim(false);
            var releaseFirst = new ManualResetEventSlim(false);
            var allDone = new ManualResetEventSlim(false);
            int expectedFinal = 0;

            engine.SetVolumeSinkForTest(packed =>
            {
                int idx;
                lock (received)
                {
                    received.Add(packed);
                    idx = received.Count;
                }
                if (idx == 1)
                {
                    firstEntered.Set();
                    releaseFirst.Wait(3000);
                }
                else
                {
                    uint low = packed & 0xFFFF;
                    if (Math.Abs((int)low - expectedFinal) <= 1) allDone.Set();
                }
                return 0;
            });

            // 1. Rapid burst of 200 updates must return immediately without blocking on a stalled sink.
            var sw = Stopwatch.StartNew();
            engine.SetVolume(0.10f);
            Assert(firstEntered.Wait(1000), "Volume worker should invoke sink for first update");

            for (int i = 1; i <= 200; i++)
            {
                engine.SetVolume(i / 200f);
            }
            sw.Stop();
            Assert(sw.ElapsedMilliseconds < 50, "SetVolume burst should be non-blocking, took " + sw.ElapsedMilliseconds + " ms");

            // Expected final packed value for slider=1.0 -> linear=1.0 -> 65535
            expectedFinal = 65535;
            releaseFirst.Set();
            Assert(allDone.Wait(2000), "Volume worker should apply coalesced final value");

            lock (received)
            {
                Assert(received.Count == 2, "Expected 201 rapid updates to coalesce to 2 calls (1 in-flight + 1 latest), got " + received.Count);
                Assert((received[1] & 0xFFFF) == 65535, "Final applied volume should be 65535, got " + (received[1] & 0xFFFF));
            }
        }

        // 2. Software fallback gain ramp transitions smoothly instead of stepping instantaneously.
        int frames = 512;
        byte[] pcm = new byte[frames * 4];
        short sampleVal = 10000;
        for (int f = 0; f < frames; f++)
        {
            pcm[f * 4] = (byte)(sampleVal & 0xFF);
            pcm[f * 4 + 1] = (byte)((sampleVal >> 8) & 0xFF);
            pcm[f * 4 + 2] = (byte)(sampleVal & 0xFF);
            pcm[f * 4 + 3] = (byte)((sampleVal >> 8) & 0xFF);
        }
        float finalGain = AudioEngine.ApplyPcmGainRamp(pcm, pcm.Length, 0.0f, 1.0f);
        Assert(Math.Abs(finalGain - 1.0f) < 0.0001f, "Final gain should equal target gain");
        short firstOut = (short)(pcm[0] | (pcm[1] << 8));
        short midOut = (short)(pcm[127 * 4] | (pcm[127 * 4 + 1] << 8));
        short lastOut = (short)(pcm[511 * 4] | (pcm[511 * 4 + 1] << 8));
        Assert(firstOut > 0 && firstOut < 100, "Ramp should start smoothly near 0, got " + firstOut);
        Assert(midOut > 4800 && midOut < 5200, "Ramp midpoint should be ~5000, got " + midOut);
        Assert(lastOut == 10000, "Post-ramp samples should reach full target gain, got " + lastOut);
    }

    private static void TryCleanupTestTemp(string dir)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
        try
        {
            var psi = new ProcessStartInfo("python", "\"" + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "tools", "to_recycle_bin.py") + "\" \"" + dir + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using (var p = Process.Start(psi))
            {
                if (p != null) p.WaitForExit(10000);
            }
        }
        catch { }
    }
}
