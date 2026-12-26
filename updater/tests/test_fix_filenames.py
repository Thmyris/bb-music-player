"""Renaming the files already in pt2 to names every OS accepts."""

import contextlib
import io
import json
import shutil
import tempfile
import unittest
from pathlib import Path

import config
import fix_filenames
import sync_core


class FixFilenamesTest(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        keys = ("OUTPUT_DIR", "FILE_MAP_FILE", "TRACKED_FILE", "FINGERPRINT_FILE", "LOG_DIR")
        self.saved = {k: getattr(config, k) for k in keys}
        config.OUTPUT_DIR = self.tmp / "pt2"
        config.FILE_MAP_FILE = self.tmp / "files.json"
        config.TRACKED_FILE = self.tmp / "tracked.json"
        config.FINGERPRINT_FILE = self.tmp / "fingerprints.json"
        config.LOG_DIR = self.tmp / "logs"
        config.OUTPUT_DIR.mkdir()

    def tearDown(self):
        for key, value in self.saved.items():
            setattr(config, key, value)
        shutil.rmtree(self.tmp, ignore_errors=True)

    def names(self):
        return sorted(p.name for p in config.OUTPUT_DIR.iterdir())

    def run_fix(self, dry=False):
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            code = fix_filenames.run(dry)
        return code, out.getvalue()

    def test_renames_and_follows(self):
        for name in ["007 ： James Bond ： Theme.opus", "AC⧸DC ｜ Live.m4a", "AC-DC - Live.m4a",
                     'OP - ＂Thesis＂ - Yoko.opus', "i am..opus", "Fine name.opus"]:
            (config.OUTPUT_DIR / name).write_bytes(b"x")
        sync_core.save_file_map({"aaaaaaaaaaa": "007 ： James Bond ： Theme.opus", "bbbbbbbbbbb": "Fine name.opus"})
        sync_core.save_tracked({"aaaaaaaaaaa": ["007 ： James Bond ： Theme.opus"], "ccccccccccc": ["AC⧸DC ｜ Live.m4a"]})
        config.FINGERPRINT_FILE.write_text(json.dumps({"AC⧸DC ｜ Live.m4a": {"fp": "x"}}), encoding="utf-8")

        code, out = self.run_fix(dry=True)
        self.assertIn("3 file(s) would be renamed", out)
        self.assertIn("007 ： James Bond ： Theme.opus", self.names())

        code, out = self.run_fix()
        self.assertEqual(code, 0)
        self.assertEqual(self.names(), ["007 - James Bond - Theme.opus", "AC-DC - Live (2).m4a", "AC-DC - Live.m4a",
                                        "Fine name.opus", "OP - 'Thesis' - Yoko.opus", "i am..opus"])
        self.assertEqual(sync_core.load_file_map(), {"aaaaaaaaaaa": "007 - James Bond - Theme.opus",
                                                    "bbbbbbbbbbb": "Fine name.opus"})
        self.assertEqual(sync_core.load_tracked(), {"aaaaaaaaaaa": ["007 - James Bond - Theme.opus"],
                                                   "ccccccccccc": ["AC-DC - Live (2).m4a"]})
        self.assertEqual(list(json.loads(config.FINGERPRINT_FILE.read_text(encoding="utf-8"))),
                         ["AC-DC - Live (2).m4a"])
        [log] = config.LOG_DIR.iterdir()
        self.assertIn("AC⧸DC ｜ Live.m4a -> AC-DC - Live (2).m4a", log.read_text(encoding="utf-8"))

        self.assertIn("Every file name in the folder is fine.", self.run_fix()[1])

    def test_starts_from_the_original_name(self):
        # An older rule made '-Fight!-' of '＂Fight!＂'; the log still has the original.
        for name in ["Sun Tzu said -Fight!-.opus", "Song- x (2).opus", "Song- x.opus", "Untouched -a-.opus"]:
            (config.OUTPUT_DIR / name).write_bytes(b"x")
        config.LOG_DIR.mkdir()
        (config.LOG_DIR / "renamed_2026-01-01_000000.txt").write_text(
            "Renamed in pt2 on 2026-01-01_000000 (old name -> new name).\n"
            "Sun Tzu said ＂Fight!＂.opus -> Sun Tzu said -Fight!-.opus\n"
            "Song： x.opus -> Song- x (2).opus\n"
            "NOT renamed: Busy ＂x＂.opus (in use)\n", encoding="utf-8")
        sync_core.save_file_map({"aaaaaaaaaaa": "Sun Tzu said -Fight!-.opus"})

        code, out = self.run_fix()
        self.assertEqual(code, 0)
        self.assertEqual(self.names(), ["Song- x (2).opus", "Song- x.opus", "Sun Tzu said 'Fight!'.opus",
                                        "Untouched -a-.opus"])
        self.assertEqual(sync_core.load_file_map(), {"aaaaaaaaaaa": "Sun Tzu said 'Fight!'.opus"})
        self.assertIn("Every file name in the folder is fine.", self.run_fix()[1])


if __name__ == "__main__":
    unittest.main()
