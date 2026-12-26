using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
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
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            Run("ReplayGain defaults (Track mode, +0.0 dB without RG)", TestReplayGainDefaults);
            Run("ReplayGain Auto mode & clipping guard", TestReplayGainModesAndClipGuard);
            Run("AudioTagReader extensions & track IDs", TestTagReaderHelpers);
            Run("MainForm hidden GUI smoke & zero focus steal", () => TestMainFormHidden(outDir));
            Run("ReplayGainSettingsDialog & SafeDeleteConfirmDialog hidden smoke", TestDialogsHidden);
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

    private static void TestTagReaderHelpers()
    {
        Assert(AudioTagReader.IsAudioFile("song.opus"), ".opus should be supported");
        Assert(AudioTagReader.IsAudioFile("track.FLAC"), ".FLAC should be supported");
        Assert(!AudioTagReader.IsAudioFile("notes.txt"), ".txt should not be supported");
        string id1 = AudioTagReader.ComputeTrackId(@"C:\Music\Song.opus");
        string id2 = AudioTagReader.ComputeTrackId(@"c:/music/song.opus");
        Assert(id1 == id2 && id1.Length == 16, "Track IDs should be normalized and deterministic");
    }

    private static void TestMainFormHidden(string outDir)
    {
        var sw = Stopwatch.StartNew();
        using (var form = new MainForm())
        {
            form.Show();
            Application.DoEvents();
            sw.Stop();
            Assert(sw.ElapsedMilliseconds < 1500, "MainForm startup exceeded budget: " + sw.ElapsedMilliseconds + "ms");
            Assert(form.Width >= 760 && form.Height >= 480, "MainForm size invalid");
            using (var bmp = QuietWindows.GrabWindow(form.Handle))
            {
                if (bmp != null) bmp.Save(Path.Combine(outDir, "main_window.png"));
            }
            form.Close();
            Application.DoEvents();
        }
    }

    private static void TestDialogsHidden()
    {
        var rg = new ReplayGainSettings();
        using (var dlg = new ReplayGainSettingsDialog(rg, () => { }, _ => { }))
        {
            dlg.Show();
            Application.DoEvents();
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
}
