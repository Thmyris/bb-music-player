"""ReplayGain 2.0 EBU R128 scanning and in-place Track + Album tag writing."""

import math
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path

import mutagen

import sync_core
import replaygain


def _make_audio(dest: Path, freq: int = 440, volume: float = 0.25, album: str = "", comment: str = ""):
    ffmpeg = shutil.which("ffmpeg")
    if not ffmpeg:
        raise unittest.SkipTest("ffmpeg not on PATH")
    cmd = [
        ffmpeg,
        "-nostdin",
        "-y",
        "-hide_banner",
        "-loglevel",
        "error",
        "-f",
        "lavfi",
        "-i",
        f"sine=frequency={freq}:sample_rate=48000:duration=2",
        "-filter:a",
        f"volume={volume}",
    ]
    if album:
        cmd += ["-metadata", f"album={album}"]
    if comment:
        cmd += ["-metadata", f"comment={comment}"]
    ext = dest.suffix.lower()
    if ext == ".opus":
        cmd += ["-c:a", "libopus", "-b:a", "96k"]
    elif ext == ".m4a":
        cmd += ["-c:a", "aac", "-b:a", "128k"]
    elif ext == ".mp3":
        cmd += ["-c:a", "libmp3lame", "-b:a", "128k"]
    cmd.append(str(dest))
    subprocess.run(
        cmd,
        check=True,
        stdin=subprocess.DEVNULL,
        stdout=subprocess.DEVNULL,
        stderr=subprocess.PIPE,
        timeout=30,
        creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
    )


class ReplayGainTest(unittest.TestCase):
    def test_compute_album_gain_single_and_multi(self):
        single = [replaygain.ReplayGainInfo(track_gain_db=-6.5, track_peak=0.85)]
        self.assertEqual(replaygain.compute_album_gain(single), (-6.5, 0.85))

        multi = [
            replaygain.ReplayGainInfo(track_gain_db=-10.0, track_peak=0.95),
            replaygain.ReplayGainInfo(track_gain_db=-4.0, track_peak=0.72),
        ]
        expected_mean = (10.0 ** (10.0 / 10.0) + 10.0 ** (4.0 / 10.0)) / 2.0
        expected_gain = round(-10.0 * math.log10(expected_mean), 2)
        self.assertEqual(replaygain.compute_album_gain(multi), (expected_gain, 0.95))

    def test_tag_file_opus_m4a_mp3_preserves_youtube_id(self):
        url = "https://www.youtube.com/watch?v=dQw4w9WgXcQ"
        with tempfile.TemporaryDirectory() as tmp:
            tmp_dir = Path(tmp)
            for ext in (".opus", ".m4a", ".mp3"):
                path = tmp_dir / f"sample{ext}"
                _make_audio(path, freq=440, volume=0.25, album="Test Album", comment=url)

                info = replaygain.tag_file(path)
                self.assertIsNotNone(info, f"tag_file returned None for {ext}")
                self.assertIsNotNone(info.track_gain_db)
                self.assertEqual(info.album_gain_db, info.track_gain_db)
                self.assertEqual(info.album_peak, info.track_peak)

                # Re-writing must not duplicate tags and must preserve YouTube URL tag.
                self.assertTrue(replaygain.write_replaygain_tags(path, info))
                self.assertEqual(sync_core.tagged_id(path), "dQw4w9WgXcQ")
                self.assertEqual(replaygain.read_album_tag(path), "Test Album")

                audio = mutagen.File(str(path))
                self.assertIsNotNone(audio)
                if ext == ".opus":
                    self.assertIn("replaygain_track_gain", audio.tags)
                    self.assertIn("replaygain_album_gain", audio.tags)
                    self.assertIn("r128_track_gain", audio.tags)
                    self.assertIn("r128_album_gain", audio.tags)
                    expected_q78 = str(int(round((info.album_gain_db - 5.0) * 256.0)))
                    self.assertEqual(audio.tags["r128_album_gain"], [expected_q78])
                elif ext == ".m4a":
                    keys_lower = [k.lower() for k in audio.tags.keys()]
                    self.assertEqual(keys_lower.count("----:com.apple.itunes:replaygain_album_gain"), 1)
                    self.assertEqual(keys_lower.count("----:com.apple.itunes:replaygain_track_gain"), 1)
                elif ext == ".mp3":
                    txxx = [k for k in audio.tags.keys() if k.startswith("TXXX:")]
                    self.assertIn("TXXX:REPLAYGAIN_TRACK_GAIN", txxx)
                    self.assertIn("TXXX:REPLAYGAIN_ALBUM_GAIN", txxx)

    def test_apply_batch_album_gain_updates_shared_album_only(self):
        with tempfile.TemporaryDirectory() as tmp:
            tmp_dir = Path(tmp)
            a1 = tmp_dir / "track1.opus"
            a2 = tmp_dir / "track2.opus"
            solo = tmp_dir / "solo.opus"
            _make_audio(a1, freq=440, volume=0.6, album="Shared Album")
            _make_audio(a2, freq=440, volume=0.1, album="shared album")
            _make_audio(solo, freq=440, volume=0.3, album="")

            rg1 = replaygain.tag_file(a1)
            rg2 = replaygain.tag_file(a2)
            rgs = replaygain.tag_file(solo)
            self.assertIsNotNone(rg1)
            self.assertIsNotNone(rg2)
            self.assertIsNotNone(rgs)
            self.assertNotEqual(rg1.track_gain_db, rg2.track_gain_db)

            updated = replaygain.apply_batch_album_gain([(a1, rg1), (a2, rg2), (solo, rgs)])
            self.assertEqual(updated, 2)

            expected_ag, expected_ap = replaygain.compute_album_gain([rg1, rg2])
            for p in (a1, a2):
                tags = mutagen.File(str(p)).tags
                self.assertEqual(tags["replaygain_album_gain"], [f"{expected_ag:+.2f} dB"])
                self.assertEqual(tags["replaygain_album_peak"], [f"{expected_ap:.6f}"])

            solo_tags = mutagen.File(str(solo)).tags
            self.assertEqual(solo_tags["replaygain_album_gain"], [f"{rgs.track_gain_db:+.2f} dB"])

    def test_write_replaygain_postprocessor(self):
        called = []
        fake_rg = replaygain.ReplayGainInfo(track_gain_db=-5.0, track_peak=0.9, album_gain_db=-5.0, album_peak=0.9)

        def fake_tagger(path):
            called.append(path)
            return fake_rg if path.name == "ok.opus" else None

        pp = sync_core.WriteReplayGain(tagger=fake_tagger)
        pp.run({"filepath": r"C:\tmp\ok.opus"})
        pp.run({"filepath": r"C:\tmp\fail.wav"})
        pp.run({})
        self.assertEqual(len(called), 2)
        self.assertEqual(len(pp.tagged), 1)
        self.assertEqual(pp.tagged[0][0].name, "ok.opus")


if __name__ == "__main__":
    unittest.main()
