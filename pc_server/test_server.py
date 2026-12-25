"""Unit & integration tests for BarkBark Music PC Sync Server (Tailscale/LAN + ReplayGain 2.0)."""
from __future__ import annotations

import json
import math
import os
import struct
import sys
import tempfile
import threading
import unittest
import urllib.error
import urllib.request
import wave

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from library import MusicLibrary  # noqa: E402
from replaygain import parse_audio_tags, scan_track, scan_wav_pure_python  # noqa: E402
from server import create_server  # noqa: E402


def _write_sine_wav(path: str, amplitude: float, seconds: float = 1.5, sr: int = 48000) -> None:
    frames = int(sr * seconds)
    samples = []
    for i in range(frames):
        s = int(max(-32768, min(32767, round(math.sin(2.0 * math.pi * 1000.0 * i / sr) * amplitude * 32767.0))))
        samples.append(s)
        samples.append(s)
    with wave.open(path, "wb") as w:
        w.setnchannels(2)
        w.setsampwidth(2)
        w.setframerate(sr)
        w.writeframes(struct.pack(f"<{len(samples)}h", *samples))


def _write_fake_flac(path: str, entries: list[str]) -> None:
    vendor = b"TestVendor"
    vc = bytearray(struct.pack("<I", len(vendor)) + vendor + struct.pack("<I", len(entries)))
    for e in entries:
        b = e.encode("utf-8")
        vc.extend(struct.pack("<I", len(b)) + b)
    hdr = struct.pack(">I", (0x84 << 24) | len(vc))
    with open(path, "wb") as f:
        f.write(b"fLaC" + hdr + bytes(vc))


class TestReplayGainAndTags(unittest.TestCase):
    def test_pure_python_and_ffmpeg_scanner_accuracy(self):
        with tempfile.TemporaryDirectory() as tmp:
            loud = os.path.join(tmp, "loud.wav")
            quiet = os.path.join(tmp, "quiet.wav")
            _write_sine_wav(loud, 0.5)
            _write_sine_wav(quiet, 0.0625)

            r_loud = scan_wav_pure_python(loud)
            r_quiet = scan_wav_pure_python(quiet)
            self.assertIsNotNone(r_loud)
            self.assertIsNotNone(r_quiet)
            # 0.5 vs 0.0625 is exactly -18.06 dB difference
            self.assertAlmostEqual(r_quiet.track_gain_db - r_loud.track_gain_db, 18.06, delta=0.35)
            self.assertAlmostEqual(r_loud.track_peak, 0.5, delta=0.01)

            # Full scan_track (uses ffmpeg if installed, else pure Python) matches closely
            f_loud = scan_track(loud)
            self.assertIsNotNone(f_loud)
            self.assertAlmostEqual(f_loud.track_gain_db, r_loud.track_gain_db, delta=0.6)

    def test_parses_flac_vorbis_comments(self):
        with tempfile.TemporaryDirectory() as tmp:
            fp = os.path.join(tmp, "tagged.flac")
            _write_fake_flac(
                fp,
                [
                    "TITLE=Midnight Drive",
                    "ARTIST=BarkBark",
                    "ALBUM=Night Tape",
                    "REPLAYGAIN_TRACK_GAIN=-6.50 dB",
                    "REPLAYGAIN_TRACK_PEAK=0.920000",
                ],
            )
            tags = parse_audio_tags(fp)
            self.assertEqual(tags.title, "Midnight Drive")
            self.assertEqual(tags.artist, "BarkBark")
            self.assertEqual(tags.album, "Night Tape")
            self.assertIsNotNone(tags.replaygain)
            self.assertAlmostEqual(tags.replaygain.track_gain_db, -6.50, places=2)
            self.assertAlmostEqual(tags.replaygain.track_peak, 0.92, places=3)


class TestPcSyncServer(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.music = os.path.join(self.tmp.name, "music")
        self.album_dir = os.path.join(self.music, "RoadTrip")
        os.makedirs(self.album_dir)

        self.wav1 = os.path.join(self.album_dir, "01_loud.wav")
        self.wav2 = os.path.join(self.album_dir, "02_quiet.wav")
        _write_sine_wav(self.wav1, 0.5, seconds=1.0)
        _write_sine_wav(self.wav2, 0.125, seconds=1.0)

        self.m3u = os.path.join(self.music, "Chill.m3u8")
        with open(self.m3u, "w", encoding="utf-8") as f:
            f.write("#EXTM3U\nRoadTrip/02_quiet.wav\nRoadTrip/01_loud.wav\n")

        self.token = "test-secret-123"
        cache_path = os.path.join(self.tmp.name, "rg_cache.json")
        self.httpd, self.library = create_server(
            music_dir=self.music,
            host="127.0.0.1",
            port=0,
            token=self.token,
            cache_path=cache_path,
        )
        self.port = self.httpd.server_address[1]
        self.thread = threading.Thread(target=self.httpd.serve_forever, daemon=True)
        self.thread.start()

    def tearDown(self):
        self.httpd.shutdown()
        self.httpd.server_close()
        self.tmp.cleanup()

    def _request(self, path: str, method: str = "GET", token: str | None = None, headers: dict | None = None):
        hdrs = dict(headers or {})
        if token is not None:
            hdrs["X-Sync-Token"] = token
        req = urllib.request.Request(f"http://127.0.0.1:{self.port}{path}", method=method, headers=hdrs)
        return urllib.request.urlopen(req, timeout=10)

    def test_auth_manifest_range_download_and_replaygain_scan(self):
        # 1. Missing token -> 401
        with self.assertRaises(urllib.error.HTTPError) as ctx:
            self._request("/api/health", token=None)
        self.assertEqual(ctx.exception.code, 401)

        # 2. Valid token -> health + manifest with m3u8 & folder playlists
        with self._request("/api/health", token=self.token) as resp:
            health = json.loads(resp.read().decode("utf-8"))
        self.assertEqual(health["track_count"], 2)
        self.assertEqual(health["playlist_count"], 2)  # Chill.m3u8 + RoadTrip folder

        # 3a. Default ReplayGain scan is Track scan only (track_gain_db populated, album_gain_db omitted)
        scanned_track_only = self.library.scan_missing_replaygain_sync()
        self.assertEqual(scanned_track_only, 2)
        with self._request("/api/manifest", token=self.token) as resp:
            manifest_track = json.loads(resp.read().decode("utf-8"))
        for tr in manifest_track["tracks"]:
            self.assertIn("replaygain", tr)
            self.assertIsNotNone(tr["replaygain"]["track_gain_db"])
            self.assertNotIn("album_gain_db", tr["replaygain"])

        # 3b. Opt-in Album scan computes Album Gain & Album Peak across the album
        scanned = self.library.scan_missing_replaygain_sync(album_gain=True)
        self.assertEqual(scanned, 2)

        with self._request("/api/manifest", token=self.token) as resp:
            manifest = json.loads(resp.read().decode("utf-8"))
        self.assertEqual(len(manifest["tracks"]), 2)
        for tr in manifest["tracks"]:
            self.assertIn("replaygain", tr)
            self.assertIsNotNone(tr["replaygain"]["track_gain_db"])
            self.assertIsNotNone(tr["replaygain"]["album_gain_db"])

        # 4. Full download & Range request
        tid = manifest["tracks"][0]["id"]
        with self._request(f"/api/file/{tid}", token=self.token) as resp:
            full = resp.read()
        self.assertGreater(len(full), 100)

        with self._request(f"/api/file/{tid}", token=self.token, headers={"Range": "bytes=0-43"}) as resp:
            self.assertEqual(resp.status, 206)
            partial = resp.read()
        self.assertEqual(partial, full[:44])

        # 5. Remote delete endpoint moves track via recycler and drops it from manifest
        recycled = []

        def fake_recycler(abs_path: str):
            recycled.append(abs_path)
            os.unlink(abs_path)
            return True, "Sent to Recycle Bin"

        orig_delete = self.library.delete_track
        self.library.delete_track = lambda track_id: orig_delete(track_id, recycler=fake_recycler)
        with self._request(f"/api/delete/{tid}", method="POST", token=self.token) as resp:
            del_res = json.loads(resp.read().decode("utf-8"))
        self.assertTrue(del_res["ok"])
        self.assertEqual(len(recycled), 1)
        with self._request("/api/manifest", token=self.token) as resp:
            after_del = json.loads(resp.read().decode("utf-8"))
        self.assertEqual(len(after_del["tracks"]), 1)


if __name__ == "__main__":
    unittest.main()
