"""Sign-in through browser cookies, with yt-dlp's browser reader replaced by a fake (no real browser is read)."""

import contextlib
import http.cookiejar
import io
import json
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import yt_dlp.cookies

import config
import sync_core
import signin


def cookie(name, domain=".youtube.com"):
    return http.cookiejar.Cookie(0, name, "x", None, False, domain, True, True, "/", True, True,
                                 None, False, None, None, {})


def fake_browser(*names, error=None):
    """Patch yt-dlp's browser reader to return cookies with these names, or raise."""
    def extract(browser_name, profile=None, logger=None, **_):
        if error:
            logger.error(error)
            raise PermissionError(error)
        jar = yt_dlp.cookies.YoutubeDLCookieJar()
        for name in names:
            jar.set_cookie(cookie(name))
        return jar
    return mock.patch.object(yt_dlp.cookies, "extract_cookies_from_browser", extract)


class SigninTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.saved = config.SIGNIN_FILE
        config.SIGNIN_FILE = Path(self.tmp.name) / "signin.json"

    def tearDown(self):
        config.SIGNIN_FILE = self.saved
        self.tmp.cleanup()

    def test_check_finds_login(self):
        with fake_browser("LOGIN_INFO", "__Secure-3PAPISID", "PREF"):
            self.assertEqual(signin.check("firefox"), (True, "Signed in to YouTube."))

    def test_check_no_login(self):
        with fake_browser("PREF", "VISITOR_INFO1_LIVE"):
            ok, message = signin.check("firefox")
        self.assertFalse(ok)
        self.assertIn("No YouTube login found", message)

    def test_check_locked_database(self):
        with fake_browser(error="Could not copy Chrome cookie database. See  https://x  for more info"):
            ok, message = signin.check("chrome")
        self.assertFalse(ok)
        self.assertIn("Close it completely", message)

    def test_sync_uses_saved_login(self):
        config.SIGNIN_FILE.write_text(json.dumps({"label": "Firefox", "browser": "firefox", "profile": None}))
        progress = sync_core.Progress()
        out = io.StringIO()
        with fake_browser("LOGIN_INFO", "SAPISID"), contextlib.redirect_stdout(out):
            ydl = sync_core.open_signed_in({"logger": progress}, progress)
        self.assertEqual(ydl.params["cookiesfrombrowser"], ("firefox", None, None, None))
        self.assertEqual(progress.signed_in, "Firefox")
        self.assertIn("Signed in to YouTube through Firefox.", out.getvalue())
        ydl.close()

    def test_sync_goes_on_without_login_when_cookies_unreadable(self):
        config.SIGNIN_FILE.write_text(json.dumps({"label": "Chrome", "browser": "chrome", "profile": None}))
        progress = sync_core.Progress()
        out = io.StringIO()
        with fake_browser(error="Could not copy Chrome cookie database."), contextlib.redirect_stdout(out):
            ydl = sync_core.open_signed_in({"logger": progress}, progress)
        self.assertNotIn("cookiesfrombrowser", ydl.params)
        self.assertEqual(progress.errors, [])  # not reported as a failed video
        self.assertIsNone(progress.signed_in)
        self.assertIn("Couldn't read Chrome's cookies", out.getvalue())
        ydl.close()

    def test_not_signed_in(self):
        progress = sync_core.Progress()
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            ydl = sync_core.open_signed_in({"logger": progress}, progress)
        self.assertNotIn("cookiesfrombrowser", ydl.params)
        self.assertIn("Not signed in", out.getvalue())
        ydl.close()

    def test_menu_saves_and_signs_out(self):
        firefox = ("Firefox", "firefox", None, Path("."))
        with mock.patch.object(signin, "installed_browsers", return_value=[firefox]), \
                fake_browser("LOGIN_INFO", "SAPISID"), contextlib.redirect_stdout(io.StringIO()):
            with mock.patch("builtins.input", return_value="1"):
                self.assertEqual(signin.main([]), 0)
            self.assertEqual(signin.load(), {"label": "Firefox", "browser": "firefox", "profile": None})
            with mock.patch("builtins.input", return_value="0"):
                self.assertEqual(signin.main([]), 0)
            self.assertIsNone(signin.load())


if __name__ == "__main__":
    unittest.main()
