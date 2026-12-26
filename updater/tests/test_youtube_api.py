"""Tests for BrowserYouTube and login() fallback in youtube_api.py (no network)."""

import contextlib
import datetime
import io
import json
import shutil
import tempfile
import unittest
import urllib.error
from pathlib import Path
from unittest import mock

from googleapiclient.errors import HttpError

import config
import prune
import sync_core
import youtube_api


class _FakeResp:
    def __init__(self, data):
        self._raw = json.dumps(data).encode("utf-8")

    def read(self):
        return self._raw

    def __enter__(self):
        return self

    def __exit__(self, *args):
        return False


class _FakeOpener:
    """Routes InnerTube POSTs to a handler function and records every request."""

    def __init__(self, handler):
        self.handler = handler
        self.calls = []

    def open(self, req, timeout=None):
        endpoint = req.full_url.split("/youtubei/v1/", 1)[1].split("?", 1)[0]
        body = json.loads(req.data.decode("utf-8"))
        headers = dict(req.header_items())
        self.calls.append((endpoint, body, headers))
        result = self.handler(endpoint, body, headers)
        if isinstance(result, Exception):
            raise result
        return _FakeResp(result)


class BrowserYouTubeTest(unittest.TestCase):
    COOKIES = {"SAPISID": "sapi-val", "__Secure-1PAPISID": "1p-val", "__Secure-3PAPISID": "3p-val"}

    def _make_client(self, handler, playlist_id="PLSRC"):
        opener = _FakeOpener(handler)
        client = youtube_api.BrowserYouTube(
            "opera", playlist_id=playlist_id, label="Opera", _cookies=self.COOKIES, _opener=opener
        )
        return client, opener

    def test_auth_header_includes_all_sapisid_hashes(self):
        client, _ = self._make_client(lambda *a: {}, playlist_id=None)
        hdr = client._auth_header(now=1700000000)
        self.assertIn("SAPISIDHASH 1700000000_", hdr)
        self.assertIn("SAPISID1PHASH 1700000000_", hdr)
        self.assertIn("SAPISID3PHASH 1700000000_", hdr)

    def test_discovers_brand_channel_owner_page_id(self):
        def handler(endpoint, body, headers):
            if endpoint == "account/accounts_list":
                return {"accounts": [{"pageId": "111"}, {"pageId": "222"}]}
            if endpoint == "playlist/get_add_to_playlist":
                if headers.get("X-goog-pageid") == "222":
                    return {"playlists": [{"playlistId": "PLSRC"}]}
                return {"playlists": [{"playlistId": "WL"}]}
            raise AssertionError(endpoint)

        client, _ = self._make_client(handler, playlist_id="PLSRC")
        self.assertEqual(client.page_id, "222")

    def test_playlist_items_paginates_and_remembers_playlist_for_delete(self):
        def handler(endpoint, body, headers):
            if endpoint == "account/accounts_list":
                return {}
            if endpoint == "playlist/get_add_to_playlist":
                return {"playlists": [{"playlistId": "PLSRC"}]}
            if endpoint == "browse":
                if body.get("browseId") == "VLPLSRC":
                    self.assertEqual(body.get("params"), "wgYCCAA%3D")
                    return {
                        "contents": [
                            {"playlistVideoRenderer": {"videoId": "vid11111111", "setVideoId": "SET1", "title": {"runs": [{"text": "One"}]}}},
                            {"continuationCommand": {"request": "CONTINUATION_REQUEST_TYPE_BROWSE", "token": "TOK2"}},
                        ]
                    }
                if body.get("continuation") == "TOK2":
                    return {
                        "contents": [
                            {"playlistVideoRenderer": {"videoId": "vid22222222", "setVideoId": "SET2", "title": {"simpleText": "Two"}}},
                        ]
                    }
            if endpoint == "browse/edit_playlist":
                return {"status": "STATUS_SUCCEEDED"}
            raise AssertionError((endpoint, body))

        client, opener = self._make_client(handler, playlist_id="PLSRC")
        items = client.playlist_items("PLSRC")
        self.assertEqual(items, [
            {"item_id": "SET1", "video_id": "vid11111111", "title": "One", "position": 0},
            {"item_id": "SET2", "video_id": "vid22222222", "title": "Two", "position": 1},
        ])
        # delete_item works with just item_id (same signature as YouTube.delete_item).
        client.delete_item("SET2")
        ep, body, _ = opener.calls[-1]
        self.assertEqual(ep, "browse/edit_playlist")
        self.assertEqual(body["playlistId"], "PLSRC")
        self.assertEqual(body["actions"], [{"setVideoId": "SET2", "action": "ACTION_REMOVE_VIDEO"}])

    def test_missing_playlist_and_unavailable_video_raise_http_404(self):
        def handler(endpoint, body, headers):
            if endpoint == "browse":
                return {"alerts": [{"alertRenderer": {"type": "ERROR", "text": {"runs": [{"text": "The playlist does not exist."}]}}}]}
            if endpoint == "browse/edit_playlist":
                raise urllib.error.HTTPError("https://www.youtube.com/youtubei/v1/browse/edit_playlist", 400, "Bad Request", {}, None)
            raise AssertionError(endpoint)

        client, _ = self._make_client(handler, playlist_id=None)
        with self.assertRaises(HttpError) as ctx:
            client.playlist_items("PLMISSING")
        self.assertEqual(ctx.exception.resp.status, 404)

        with self.assertRaises(HttpError) as ctx2:
            client.add_video("PLBK", "aaaaaaaaaaa")
        self.assertEqual(ctx2.exception.resp.status, 404)

    def test_prune_end_to_end_with_browser_youtube(self):
        playlists = {
            "PLSRC": {
                "title": "My List",
                "items": [
                    {"videoId": "video000001", "setVideoId": "S1", "title": "Song 1"},
                    {"videoId": "video000002", "setVideoId": "S2", "title": "Deleted on YT"},
                    {"videoId": "video000003", "setVideoId": "S3", "title": "Song 3"},
                ],
            }
        }

        def handler(endpoint, body, headers):
            if endpoint == "account/accounts_list":
                return {}
            if endpoint == "playlist/get_add_to_playlist":
                return {"playlists": [{"playlistId": "PLSRC"}]}
            if endpoint == "playlist/create":
                playlists["PLBK1"] = {"title": body["title"], "items": []}
                return {"playlistId": "PLBK1"}
            if endpoint == "browse":
                pl_id = body["browseId"][2:]
                if pl_id not in playlists:
                    return {"alerts": [{"alertRenderer": {"type": "ERROR"}}]}
                pl = playlists[pl_id]
                return {
                    "playlistHeaderRenderer": {"title": {"simpleText": pl["title"]}},
                    "contents": [
                        {"playlistVideoRenderer": {"videoId": it["videoId"], "setVideoId": it["setVideoId"], "title": {"simpleText": it["title"]}}}
                        for it in pl["items"]
                    ],
                }
            if endpoint == "browse/edit_playlist":
                pl = playlists[body["playlistId"]]
                act = body["actions"][0]
                if act["action"] == "ACTION_ADD_VIDEO":
                    if act["addedVideoId"] == "video000002":
                        raise urllib.error.HTTPError("https://www.youtube.com", 400, "Bad Request", {}, None)
                    pl["items"].append({"videoId": act["addedVideoId"], "setVideoId": f"BK{len(pl['items'])}", "title": act["addedVideoId"]})
                    return {"status": "STATUS_SUCCEEDED"}
                if act["action"] == "ACTION_REMOVE_VIDEO":
                    pl["items"] = [it for it in pl["items"] if it["setVideoId"] != act["setVideoId"]]
                    return {"status": "STATUS_SUCCEEDED"}
            raise AssertionError((endpoint, body))

        tmp = Path(tempfile.mkdtemp())
        keys = ("OUTPUT_DIR", "ARCHIVE_FILE", "FILE_MAP_FILE", "TRACKED_FILE", "BACKUP_DIR", "PLAYLIST_URL")
        saved = {k: getattr(config, k) for k in keys}
        try:
            config.OUTPUT_DIR = tmp / "pt2"
            config.ARCHIVE_FILE = tmp / "downloaded.txt"
            config.FILE_MAP_FILE = tmp / "files.json"
            config.TRACKED_FILE = tmp / "tracked.json"
            config.BACKUP_DIR = tmp / "backups"
            config.PLAYLIST_URL = "https://www.youtube.com/playlist?list=PLSRC"
            config.OUTPUT_DIR.mkdir()

            (config.OUTPUT_DIR / "song 1.opus").write_bytes(b"")
            (config.OUTPUT_DIR / "song 3.opus").write_bytes(b"")
            sync_core.save_file_map({"video000001": "song 1.opus", "video000003": "song 3.opus"})
            with contextlib.redirect_stdout(io.StringIO()):
                sync_core.seed_archive()
                sync_core.ensure_tracked()
            (config.OUTPUT_DIR / "song 3.opus").unlink()

            client, _ = self._make_client(handler, playlist_id="PLSRC")
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                rc = prune.run(client, "PLSRC", confirm=lambda _: "DELETE", today=datetime.date(2026, 12, 25))
            self.assertEqual(rc, 0)
            self.assertIn("no Google Cloud daily API quota limit", out.getvalue())
            self.assertEqual([it["videoId"] for it in playlists["PLBK1"]["items"]], ["video000001", "video000003"])
            self.assertEqual([it["videoId"] for it in playlists["PLSRC"]["items"]], ["video000001", "video000002"])
        finally:
            for k, v in saved.items():
                setattr(config, k, v)
            shutil.rmtree(tmp)


class LoginSelectionTest(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        self.saved = (config.CLIENT_SECRET_FILE, config.SIGNIN_FILE)
        config.CLIENT_SECRET_FILE = self.tmp / "client_secret.json"
        config.SIGNIN_FILE = self.tmp / "signin.json"

    def tearDown(self):
        config.CLIENT_SECRET_FILE, config.SIGNIN_FILE = self.saved
        shutil.rmtree(self.tmp)

    def test_prefers_oauth_when_client_secret_exists(self):
        config.CLIENT_SECRET_FILE.write_text("{}", encoding="utf-8")
        sentinel = object()
        with mock.patch.object(youtube_api, "_login_oauth", return_value=sentinel) as m_oauth:
            self.assertIs(youtube_api.login("PLSRC"), sentinel)
            m_oauth.assert_called_once()

    def test_uses_browser_signin_when_no_client_secret(self):
        config.SIGNIN_FILE.write_text(json.dumps({"label": "Opera", "browser": "opera", "profile": None}), encoding="utf-8")
        sentinel = object()
        with mock.patch.object(youtube_api, "BrowserYouTube", return_value=sentinel) as m_browser:
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertIs(youtube_api.login("PLSRC"), sentinel)
            m_browser.assert_called_once_with("opera", None, playlist_id="PLSRC", label="Opera")

    def test_error_when_neither_oauth_nor_browser_configured(self):
        with self.assertRaises(SystemExit) as ctx:
            youtube_api.login("PLSRC")
        self.assertIn("Updater -> YouTube Login", str(ctx.exception))


if __name__ == "__main__":
    unittest.main()
