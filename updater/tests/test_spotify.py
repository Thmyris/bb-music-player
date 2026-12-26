import io
import json
import sys
import tempfile
import unittest
import urllib.error
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
import config
import setup_logon
import spotify_api
import sync_core
import updater


class _FakeResp:
    def __init__(self, payload, status=200):
        self._data = json.dumps(payload).encode("utf-8")
        self.status = status
        self.headers = {}

    def read(self):
        return self._data

    def __enter__(self):
        return self

    def __exit__(self, *args):
        return False


class _FakeOpener:
    def __init__(self, handler):
        self.handler = handler
        self.calls = []

    def open(self, req, timeout=30):
        body = json.loads(req.data.decode("utf-8")) if req.data else None
        self.calls.append((req.get_method(), req.full_url, body))
        return self.handler(req.get_method(), req.full_url, body)


class SpotifyTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.root = Path(self.tmp.name)
        config.set_data_dir(self.root / "data")
        config.OUTPUT_DIR = self.root / "music"
        config.OUTPUT_DIR.mkdir(parents=True, exist_ok=True)

    def tearDown(self):
        self.tmp.cleanup()

    def test_pkce_uses_127_0_0_1(self):
        verifier, challenge = spotify_api.generate_pkce_pair()
        self.assertGreaterEqual(len(verifier), 43)
        self.assertNotIn("=", challenge)
        url = spotify_api.build_authorize_url("my-client-id", challenge, "state123")
        self.assertIn("127.0.0.1", url)
        self.assertNotIn("localhost", url)
        self.assertIn("code_challenge_method=S256", url)
        self.assertIn("playlist-modify-private", url)

    def test_track_key_and_url_helpers(self):
        tid = "4iV5W9uYEdYUVa79Axb7Rh"
        key = spotify_api.canonical_track_id(tid)
        self.assertEqual(key, f"sp:{tid}")
        self.assertTrue(spotify_api.is_spotify_key(key))
        self.assertEqual(
            spotify_api.extract_track_key_from_text(f"comment: https://open.spotify.com/track/{tid}"),
            key,
        )
        self.assertEqual(sync_core.watch_url(key), f"https://open.spotify.com/track/{tid}")

    def test_api_items_pagination_and_mutations(self):
        pl_id = "37i9dQZF1DXcBWIGoYBM5M"
        t1 = "4iV5W9uYEdYUVa79Axb7Rh"
        t2 = "1301WleyT98MSxVHPZCA6M"

        def handler(method, url, body):
            if method == "GET" and url.endswith(f"/playlists/{pl_id}?fields=name,snapshot_id"):
                return _FakeResp({"name": "My Mix", "snapshot_id": "snap-1"})
            if method == "GET" and "offset=0" in url:
                return _FakeResp({
                    "snapshot_id": "snap-1",
                    "items": [
                        {"is_local": True, "item": {"id": "local", "name": "Local"}},
                        {
                            "is_local": False,
                            "item": {
                                "id": t1,
                                "name": "Track One",
                                "artists": [{"name": "Artist A"}],
                                "album": {"name": "Album 1", "release_date": "2024-01-01", "images": [{"url": "https://img/1.jpg"}]},
                                "duration_ms": 180000,
                                "uri": f"spotify:track:{t1}",
                            },
                        },
                    ],
                    "next": f"https://api.spotify.com/v1/playlists/{pl_id}/items?offset=100",
                })
            if method == "GET" and "offset=100" in url:
                return _FakeResp({
                    "items": [
                        {
                            "is_local": False,
                            "track": {
                                "id": t2,
                                "name": "Track Two",
                                "artists": [{"name": "Artist B"}],
                                "album": {"name": "Album 2", "release_date": "2025-05-05", "images": []},
                                "duration_ms": 210000,
                            },
                        }
                    ],
                    "next": None,
                })
            if method == "POST" and url.endswith("/me/playlists"):
                return _FakeResp({"id": "backup1234567890123456"})
            if method == "POST" and url.endswith("/items"):
                return _FakeResp({"snapshot_id": "snap-2"})
            if method == "DELETE" and url.endswith("/items"):
                return _FakeResp({"snapshot_id": "snap-3"})
            if method == "GET" and url.endswith(f"/tracks/{t1}"):
                return _FakeResp({"id": t1, "is_playable": True})
            if method == "GET" and url.endswith(f"/tracks/{t2}"):
                raise urllib.error.HTTPError(url, 404, "Not Found", {}, io.BytesIO(b'{"error":{"message":"not found"}}'))
            raise AssertionError(f"Unexpected request: {method} {url}")

        opener = _FakeOpener(handler)
        api = spotify_api.SpotifyAPI("tok", playlist_id=pl_id, _opener=opener)
        self.assertEqual(api.playlist_title(pl_id), "My Mix")
        items = api.playlist_items(pl_id)
        self.assertEqual(len(items), 2)
        self.assertEqual(items[0]["video_id"], f"sp:{t1}")
        self.assertEqual(items[1]["video_id"], f"sp:{t2}")

        backup_id = api.create_playlist("My Mix (backup)", "desc")
        api.add_video(backup_id, f"sp:{t1}")
        api.delete_item(items[0]["item_id"])
        del_call = [c for c in opener.calls if c[0] == "DELETE"][0]
        self.assertEqual(del_call[2]["items"], [{"uri": f"spotify:track:{t1}"}])
        self.assertEqual(del_call[2]["snapshot_id"], "snap-1")

        self.assertEqual(api.probe_track_status(f"sp:{t1}"), ("live", ""))
        status, reason = api.probe_track_status(f"sp:{t2}")
        self.assertEqual(status, "gone")
        self.assertTrue(reason)

    def test_pick_best_youtube_match(self):
        track = {"title": "Midnight Drive", "artists": ["Neon"], "artist": "Neon", "duration": 200}
        candidates = [
            {"id": "bad1", "title": "Midnight Drive (Karaoke Version)", "uploader": "Karaoke", "duration": 200},
            {"id": "bad2", "title": "Midnight Drive (Live)", "uploader": "Neon", "duration": 260},
            {"id": "good", "title": "Midnight Drive", "uploader": "Neon - Topic", "duration": 201},
        ]
        best = spotify_api.pick_best_youtube_match(track, candidates)
        self.assertEqual(best["id"], "good")

    def test_deps_and_setup_status_shape(self):
        deps = updater.check_deps()
        for key in ("python", "yt_dlp", "mutagen", "ffmpeg", "ready"):
            self.assertIn(key, deps)
        st = setup_logon.status(startup_dir=self.root / "startup", check_task=False)
        self.assertFalse(st["installed"])
        self.assertEqual(st["task_name"], "BBMusicPlayer Updater")

    def test_archive_supports_spotify_prefix(self):
        sp_key = "sp:4iV5W9uYEdYUVa79Axb7Rh"
        yt_key = "dQw4w9WgXcQ"
        sync_core.add_to_archive([sp_key, yt_key])
        text = config.ARCHIVE_FILE.read_text(encoding="utf-8")
        self.assertIn(f"spotify {sp_key}", text)
        self.assertIn(f"youtube {yt_key}", text)
        self.assertEqual(sync_core.archived_ids(), {sp_key, yt_key})
        sync_core.remove_from_archive({sp_key})
        self.assertEqual(sync_core.archived_ids(), {yt_key})


if __name__ == "__main__":
    unittest.main()
