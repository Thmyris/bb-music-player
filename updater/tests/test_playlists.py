import json
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
import config
import playlists


class PlaylistsTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.root = Path(self.tmp.name)
        config.set_data_dir(self.root / "data")
        self._orig_url = config.PLAYLIST_URL
        config.PLAYLIST_URL = ""

    def tearDown(self):
        config.PLAYLIST_URL = self._orig_url
        self.tmp.cleanup()

    def test_empty_by_default(self):
        self.assertEqual(playlists.load_playlists(), [])

    def test_validate_youtube_and_spotify_urls(self):
        prov, url = playlists.validate_playlist_url("https://www.youtube.com/watch?v=abc&list=PL1234567890")
        self.assertEqual(prov, "youtube")
        self.assertEqual(url, "https://www.youtube.com/playlist?list=PL1234567890")

        prov, url = playlists.validate_playlist_url("PL1234567890")
        self.assertEqual(prov, "youtube")
        self.assertEqual(url, "https://www.youtube.com/playlist?list=PL1234567890")

        sp_id = "37i9dQZF1DXcBWIGoYBM5M"
        prov, url = playlists.validate_playlist_url(f"https://open.spotify.com/playlist/{sp_id}?si=xyz")
        self.assertEqual(prov, "spotify")
        self.assertEqual(url, f"https://open.spotify.com/playlist/{sp_id}")

        prov, url = playlists.validate_playlist_url(f"spotify:playlist:{sp_id}")
        self.assertEqual(prov, "spotify")
        self.assertEqual(url, f"https://open.spotify.com/playlist/{sp_id}")

        with self.assertRaises(ValueError):
            playlists.validate_playlist_url("https://example.com/not-a-playlist")

    def test_add_edit_remove_multiple_providers(self):
        yt_dir = self.root / "yt"
        sp_dir = self.root / "sp"
        sp_id = "37i9dQZF1DXcBWIGoYBM5M"

        e1 = playlists.add_playlist("Rock", "https://www.youtube.com/playlist?list=PL1234567890", str(yt_dir))
        e2 = playlists.add_playlist("Chill", f"https://open.spotify.com/playlist/{sp_id}", str(sp_dir))
        self.assertEqual(e1.provider, "youtube")
        self.assertEqual(e2.provider, "spotify")
        self.assertTrue(yt_dir.is_dir())
        self.assertTrue(sp_dir.is_dir())

        loaded = playlists.load_playlists()
        self.assertEqual(len(loaded), 2)

        with self.assertRaises(ValueError):
            playlists.add_playlist("DupFolder", "PL9999999999", str(yt_dir))

        yt_dir2 = self.root / "yt2"
        updated = playlists.edit_playlist("Rock", new_folder=str(yt_dir2))
        self.assertEqual(Path(updated.folder), yt_dir2)

        removed = playlists.remove_playlist("Chill")
        self.assertEqual(removed.name, "Chill")
        self.assertTrue(sp_dir.is_dir())
        self.assertEqual([e.name for e in playlists.load_playlists()], ["Rock"])

    def test_activate_isolates_state_dirs(self):
        e1 = playlists.add_playlist("One", "PL1111111111", str(self.root / "one"))
        e2 = playlists.add_playlist("Two", "PL2222222222", str(self.root / "two"))
        with playlists.activate(e1):
            d1 = config.TRACKED_FILE.parent
        with playlists.activate(e2):
            d2 = config.TRACKED_FILE.parent
        self.assertNotEqual(d1, d2)
        self.assertTrue(d1.is_dir())
        self.assertTrue(d2.is_dir())

    def test_parse_folder_rejects_bad_chars(self):
        with self.assertRaises(ValueError):
            playlists.parse_folder("bad|folder*name")
        p = playlists.parse_folder(f'"{self.root / "quoted"}"')
        self.assertEqual(p, (self.root / "quoted").resolve())


if __name__ == "__main__":
    unittest.main()
