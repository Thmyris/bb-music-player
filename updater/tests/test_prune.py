"""Prune and archive logic against a fake YouTube API (no network, no Google account)."""

import contextlib
import datetime
import io
import json
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path

import httplib2
from googleapiclient.errors import HttpError

import config
import prune
import sync_core
from youtube_api import QuotaExceeded

TODAY = datetime.date(2026, 10, 25)


def http_error(status, reason):
    content = json.dumps({"error": {"errors": [{"reason": reason}]}}).encode()
    return HttpError(httplib2.Response({"status": status}), content)


class FakeYouTube:
    """In-memory playlists. Records every write call in self.calls."""

    def __init__(self, videos, unavailable=(), quota=None):
        self.playlists = {"SRC": {"title": "Source", "items": []}}
        self.unavailable = set(unavailable)
        self.quota = quota  # number of writes allowed, None = unlimited
        self.calls = []
        self._next = 0
        for video_id in videos:
            self._insert("SRC", video_id)

    def _insert(self, playlist_id, video_id):
        self._next += 1
        items = self.playlists[playlist_id]["items"]
        items.append({"item_id": f"item{self._next}", "video_id": video_id, "title": f"title {video_id}"})

    def _write(self, call):
        if self.quota is not None:
            if self.quota == 0:
                raise QuotaExceeded("quota")
            self.quota -= 1
        self.calls.append(call)

    def playlist_title(self, playlist_id):
        return self.playlists[playlist_id]["title"]

    def playlist_items(self, playlist_id):
        if playlist_id not in self.playlists:
            raise http_error(404, "playlistNotFound")
        items = self.playlists[playlist_id]["items"]
        return [dict(item, position=n) for n, item in enumerate(items)]

    def create_playlist(self, title, description):
        self._write(("create", title))
        playlist_id = f"BK{len(self.playlists)}"
        self.playlists[playlist_id] = {"title": title, "items": []}
        return playlist_id

    def add_video(self, playlist_id, video_id):
        if video_id in self.unavailable:
            raise http_error(404, "videoNotFound")
        self._write(("add", playlist_id, video_id))
        self._insert(playlist_id, video_id)

    def delete_item(self, item_id):
        self._write(("delete", item_id))
        items = self.playlists["SRC"]["items"]
        items[:] = [i for i in items if i["item_id"] != item_id]

    def src_videos(self):
        return [i["video_id"] for i in self.playlists["SRC"]["items"]]


def vid(n):
    return f"video{n:06d}"  # 11 characters, like a real ID


class PruneTest(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        keys = ("OUTPUT_DIR", "ARCHIVE_FILE", "FILE_MAP_FILE", "TRACKED_FILE", "BACKUP_DIR", "PLAYLIST_URL")
        self.saved = {k: getattr(config, k) for k in keys}
        config.OUTPUT_DIR = self.tmp / "pt2"
        config.ARCHIVE_FILE = self.tmp / "downloaded.txt"
        config.FILE_MAP_FILE = self.tmp / "files.json"
        config.TRACKED_FILE = self.tmp / "tracked.json"
        config.BACKUP_DIR = self.tmp / "backups"
        config.PLAYLIST_URL = "https://www.youtube.com/playlist?list=SRC"
        config.OUTPUT_DIR.mkdir()

    def tearDown(self):
        for key, value in self.saved.items():
            setattr(config, key, value)
        shutil.rmtree(self.tmp)

    def make_files(self, *numbers):
        """Downloaded files, named by title and recorded in files.json and the archive."""
        file_map = sync_core.load_file_map()
        for n in numbers:
            (config.OUTPUT_DIR / f"song {n}.opus").write_bytes(b"")
            file_map[vid(n)] = f"song {n}.opus"
        sync_core.save_file_map(file_map)
        sync_core.seed_archive()

    def start_tracking(self, *numbers):
        """Files for these videos exist when tracking starts."""
        self.make_files(*numbers)
        sync_core.ensure_tracked()

    def delete_files(self, *numbers):
        for n in numbers:
            (config.OUTPUT_DIR / f"song {n}.opus").unlink()

    def run_prune(self, api, answer="DELETE"):
        return prune.run(api, "SRC", confirm=lambda prompt: answer, today=TODAY)

    def test_removes_only_tracked_then_deleted(self):
        # 1, 2 kept; 3 deleted after tracking started; 4 never downloaded;
        # 5 downloaded, but its file was already gone when tracking started.
        api = FakeYouTube([vid(1), vid(2), vid(3), vid(4), vid(5)])
        self.make_files(5)
        self.delete_files(5)
        self.start_tracking(1, 2, 3)
        self.delete_files(3)

        self.assertEqual(self.run_prune(api), 0)

        self.assertEqual(api.src_videos(), [vid(1), vid(2), vid(4), vid(5)])
        self.assertEqual(sync_core.archived_ids(), {vid(1), vid(2), vid(5)})
        self.assertEqual(sorted(sync_core.load_tracked()), [vid(1), vid(2)])

    def test_retrack_starts_over_after_asking(self):
        api = FakeYouTube([vid(1), vid(2), vid(3)])
        with contextlib.redirect_stdout(io.StringIO()):
            self.start_tracking(1, 2)
        self.delete_files(2)
        self.make_files(3)   # added by hand, not tracked yet
        old = config.TRACKED_FILE.read_text(encoding="utf-8")

        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertFalse(sync_core.retrack(ask=lambda _: ""))
        self.assertEqual(config.TRACKED_FILE.read_text(encoding="utf-8"), old)
        self.assertIn("2 videos, 1 of them have no file in the folder any more", out.getvalue())
        self.assertIn(f"song 2.opus  https://www.youtube.com/watch?v={vid(2)}", out.getvalue())

        with contextlib.redirect_stdout(io.StringIO()):
            self.assertTrue(sync_core.retrack(ask=lambda _: "y"))
        self.assertEqual(sorted(sync_core.load_tracked()), [vid(1), vid(3)])
        # 2 is forgotten, so prune has nothing to remove.
        with contextlib.redirect_stdout(io.StringIO()):
            self.run_prune(api)
        self.assertEqual(api.calls, [])

    def test_first_run_only_starts_tracking(self):
        # Downloaded 1-3 earlier, deleted 2 and 3 before this version existed.
        api = FakeYouTube([vid(1), vid(2), vid(3)])
        self.make_files(1, 2, 3)
        self.delete_files(2, 3)

        self.assertEqual(self.run_prune(api), 0)

        self.assertEqual(api.calls, [])
        self.assertEqual(sync_core.load_tracked(), {vid(1): ["song 1.opus"]})

    def test_download_is_tracked(self):
        api = FakeYouTube([vid(1), vid(2)])
        self.start_tracking(1)
        self.make_files(2)
        sync_core.track(vid(2), "song 2.opus")  # what RecordFile does after a download
        self.delete_files(2)

        self.assertEqual(self.run_prune(api), 0)
        self.assertEqual(api.src_videos(), [vid(1)])

    def test_file_added_by_hand_is_tracked_from_next_prune(self):
        api = FakeYouTube([vid(1), vid(2)])
        self.start_tracking(1)
        self.make_files(2)  # e.g. copied back in, not downloaded by this program
        self.assertEqual(self.run_prune(api), 0)
        self.assertEqual(api.calls, [])

        self.delete_files(2)
        self.assertEqual(self.run_prune(api), 0)
        self.assertEqual(api.src_videos(), [vid(1)])

    def test_backup_finished_before_first_delete(self):
        api = FakeYouTube([vid(1), vid(2), vid(3)])
        self.start_tracking(1, 2, 3)
        self.delete_files(2, 3)

        self.assertEqual(self.run_prune(api), 0)

        kinds = [c[0] for c in api.calls]
        self.assertEqual(kinds, ["create", "add", "add", "add", "delete", "delete"])
        backup = api.playlists["BK1"]
        self.assertEqual(backup["title"], "Source (backup 2026-10-25)")
        self.assertEqual([i["video_id"] for i in backup["items"]], [vid(1), vid(2), vid(3)])
        self.assertEqual(len(list(config.BACKUP_DIR.glob("SRC_*.json"))), 1)

    def test_cancel_changes_nothing(self):
        api = FakeYouTube([vid(1), vid(2)])
        self.start_tracking(1, 2)
        self.delete_files(2)

        self.assertEqual(self.run_prune(api, answer="no"), 1)

        self.assertEqual(api.calls, [])
        self.assertEqual(api.src_videos(), [vid(1), vid(2)])
        self.assertIn(vid(2), sync_core.load_tracked())  # still a target next time

    def test_refuses_when_folder_empty(self):
        api = FakeYouTube([vid(1), vid(2)])
        self.start_tracking(1, 2)
        self.delete_files(1, 2)

        self.assertEqual(self.run_prune(api), 1)
        self.assertEqual(api.calls, [])

    def test_unavailable_video_skipped_in_backup(self):
        api = FakeYouTube([vid(1), vid(2), vid(3)], unavailable={vid(2)})
        self.start_tracking(1, 3)
        self.delete_files(3)

        self.assertEqual(self.run_prune(api), 0)

        self.assertEqual(api.src_videos(), [vid(1), vid(2)])
        self.assertEqual(prune.load_state()["SRC"]["unavailable"], [vid(2)])

    def test_quota_during_backup_resumes_without_duplicates(self):
        api = FakeYouTube([vid(n) for n in range(1, 6)], quota=3)  # create + 2 adds
        self.start_tracking(1, 2, 3, 4, 5)
        self.delete_files(5)

        self.assertEqual(self.run_prune(api), 1)
        self.assertEqual(len(api.src_videos()), 5)  # nothing deleted
        self.assertFalse(prune.load_state()["SRC"]["complete"])

        api.quota = None
        self.assertEqual(self.run_prune(api), 0)

        backup = [i["video_id"] for i in api.playlists["BK1"]["items"]]
        self.assertEqual(backup, [vid(n) for n in range(1, 6)])
        self.assertEqual(len(api.playlists), 2)  # no second backup playlist
        self.assertEqual(api.src_videos(), [vid(n) for n in range(1, 5)])

    def test_quota_during_delete_reuses_backup(self):
        api = FakeYouTube([vid(1), vid(2), vid(3)], quota=5)  # create + 3 adds + 1 delete
        self.start_tracking(1, 2, 3)
        self.delete_files(2, 3)

        self.assertEqual(self.run_prune(api), 1)
        self.assertEqual(api.src_videos(), [vid(1), vid(3)])
        self.assertEqual(sync_core.archived_ids(), {vid(1), vid(3)})

        api.quota = None
        api.calls.clear()
        self.assertEqual(self.run_prune(api), 0)

        self.assertEqual([c[0] for c in api.calls], ["delete"])  # backup reused
        self.assertEqual(api.src_videos(), [vid(1)])
        self.assertEqual(sorted(sync_core.load_tracked()), [vid(1)])

    def test_duplicate_entries_all_removed(self):
        api = FakeYouTube([vid(1), vid(2), vid(2)])
        self.start_tracking(1, 2)
        self.delete_files(2)

        self.assertEqual(self.run_prune(api), 0)

        backup = [i["video_id"] for i in api.playlists["BK1"]["items"]]
        self.assertEqual(backup, [vid(1), vid(2), vid(2)])
        self.assertEqual(api.src_videos(), [vid(1)])
        self.assertEqual(sync_core.archived_ids(), {vid(1)})

    def test_nothing_to_remove(self):
        api = FakeYouTube([vid(1), vid(2)])
        self.start_tracking(1)

        self.assertEqual(self.run_prune(api), 0)
        self.assertEqual(api.calls, [])

    def test_one_of_two_files_deleted_keeps_video(self):
        # An old copy and a new download of the same video; you delete the old one.
        api = FakeYouTube([vid(1)])
        self.make_files(1)
        (config.OUTPUT_DIR / "old copy.m4a").write_bytes(b"")
        sync_core.save_tracked({vid(1): ["song 1.opus", "old copy.m4a"]})
        (config.OUTPUT_DIR / "old copy.m4a").unlink()

        self.assertEqual(self.run_prune(api), 0)
        self.assertEqual(api.calls, [])

    def test_file_shared_by_two_videos_keeps_both(self):
        # A better upload (2) replaced video 1's file; files.json names the file for both.
        api = FakeYouTube([vid(1), vid(2)])
        self.start_tracking(1)
        sync_core.save_file_map({vid(1): "song 1.opus", vid(2): "song 1.opus"})
        sync_core.track(vid(2), "song 1.opus")

        self.assertEqual(self.run_prune(api), 0)
        self.assertEqual(api.calls, [])
        self.assertEqual(sync_core.scan_folder(), {vid(1): ["song 1.opus"], vid(2): ["song 1.opus"]})

    def test_auto_prune_detects_deleted_tracked_and_removes_from_online_playlist(self):
        api = FakeYouTube([vid(1), vid(2), vid(3)])
        self.start_tracking(1, 2, 3)

        # When nothing was deleted, has_deleted_tracked is False and zero API calls run
        self.assertFalse(prune.has_deleted_tracked())
        called = []
        self.assertEqual(prune.run_auto_under_lock(api_factory=lambda pl: (called.append(pl), api)[1], today=TODAY), 0)
        self.assertEqual(called, [])
        self.assertEqual(api.calls, [])

        # Delete song 2 from Z:\pt2 -> has_deleted_tracked becomes True and auto-prune backs up + removes vid(2) online
        self.delete_files(2)
        self.assertTrue(prune.has_deleted_tracked())
        with contextlib.redirect_stdout(io.StringIO()):
            rc = prune.run_auto_under_lock(api_factory=lambda _: api, today=TODAY)
        self.assertEqual(rc, 0)
        self.assertEqual(api.src_videos(), [vid(1), vid(3)])
        self.assertFalse(prune.has_deleted_tracked())

    @unittest.skipUnless(shutil.which("ffmpeg"), "needs ffmpeg")
    def test_file_renamed_by_hand_is_kept(self):
        # files.json still has the old name, but the tags carry the video URL.
        api = FakeYouTube([vid(1), vid(2)])
        self.start_tracking(1, 2)
        self.delete_files(2)
        make_tagged_opus(config.OUTPUT_DIR / "my own name.opus", vid(2))

        self.assertEqual(self.run_prune(api), 0)
        self.assertEqual(api.calls, [])
        self.assertEqual(sync_core.load_tracked()[vid(2)], ["my own name.opus"])


def make_tagged_opus(path, video_id):
    """A 0.1 s silent Opus file tagged the way FFmpegMetadata tags downloads."""
    subprocess.run(
        ["ffmpeg", "-v", "error", "-y", "-f", "lavfi", "-i", "anullsrc=r=48000:cl=mono", "-t", "0.1",
         "-c:a", "libopus", "-metadata", f"purl=https://www.youtube.com/watch?v={video_id}", str(path)],
        check=True,
        creationflags=subprocess.CREATE_NO_WINDOW,
    )


class ArchiveTest(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        self.saved = (config.OUTPUT_DIR, config.ARCHIVE_FILE, config.FILE_MAP_FILE)
        config.OUTPUT_DIR = self.tmp / "pt2"
        config.ARCHIVE_FILE = self.tmp / "downloaded.txt"
        config.FILE_MAP_FILE = self.tmp / "files.json"
        config.OUTPUT_DIR.mkdir()

    def tearDown(self):
        config.OUTPUT_DIR, config.ARCHIVE_FILE, config.FILE_MAP_FILE = self.saved
        shutil.rmtree(self.tmp)

    def test_local_ids_from_file_map(self):
        for name in ["a.opus", "b.m4a", "c.webm", "d.opus.part", "unrelated.mp3"]:
            (config.OUTPUT_DIR / name).write_bytes(b"")
        sync_core.save_file_map({
            "aaaaaaaaaaa": "a.opus",
            "bbbbbbbbbbb": "b.m4a",
            "ccccccccccc": "c.webm",  # interrupted run, not a finished file
            "ddddddddddd": "d.opus.part",
            "eeeeeeeeeee": "deleted.opus",
        })
        self.assertEqual(sync_core.local_ids(), {"aaaaaaaaaaa", "bbbbbbbbbbb"})

    @unittest.skipUnless(shutil.which("ffmpeg"), "needs ffmpeg")
    def test_deep_reads_tags(self):
        make_tagged_opus(config.OUTPUT_DIR / "renamed.opus", "aaaaaaaaaaa")
        (config.OUTPUT_DIR / "not audio really.opus").write_bytes(b"junk")
        self.assertEqual(sync_core.local_ids(), set())
        self.assertEqual(sync_core.local_ids(deep=True), {"aaaaaaaaaaa"})

    def test_seed_and_remove(self):
        (config.OUTPUT_DIR / "a.opus").write_bytes(b"")
        sync_core.save_file_map({"aaaaaaaaaaa": "a.opus", "zzzzzzzzzzz": "z.opus"})
        sync_core.add_to_archive(["zzzzzzzzzzz"])
        sync_core.seed_archive()
        sync_core.seed_archive()  # idempotent
        self.assertEqual(config.ARCHIVE_FILE.read_text().count("aaaaaaaaaaa"), 1)
        sync_core.remove_from_archive({"zzzzzzzzzzz"})
        self.assertEqual(sync_core.archived_ids(), {"aaaaaaaaaaa"})
        self.assertEqual(sync_core.load_file_map(), {"aaaaaaaaaaa": "a.opus"})

    def test_unique_stem(self):
        for name in ["Song.opus", "Song (2).m4a", "Other.webm", "Mr. Brightside.opus"]:
            (config.OUTPUT_DIR / name).write_bytes(b"")
        self.assertEqual(sync_core.unique_stem("Song"), "Song (3)")
        self.assertEqual(sync_core.unique_stem("song"), "song (3)")  # Windows names ignore case
        self.assertEqual(sync_core.unique_stem("Other"), "Other (2)")  # leftover temp file
        self.assertEqual(sync_core.unique_stem("Mr. Brightside"), "Mr. Brightside (2)")
        self.assertEqual(sync_core.unique_stem("Mr"), "Mr")
        self.assertEqual(sync_core.unique_stem("New"), "New")
        self.assertEqual(sync_core.unique_stem("AC/DC: Live"), "AC-DC- Live")

    def test_safe_filename(self):
        safe = sync_core.safe_filename
        self.assertEqual(safe('Concert - "Hopes and Dreams," and "His Theme."'),
                         "Concert - 'Hopes and Dreams,' and 'His Theme.'")
        self.assertEqual(safe("Sun Tzu said ＂Fight!＂ “x” ‘y’"), "Sun Tzu said 'Fight!' 'x' 'y'")
        # No double dashes, from the title or from replacing.
        self.assertEqual(safe("OP - ¦ Thesis ¦ - Yoko"), "OP - Thesis - Yoko")
        self.assertEqual(safe("OP 1 FULL --Hacking to the Gate-- by"), "OP 1 FULL - Hacking to the Gate - by")
        self.assertEqual(safe("a--b ⧸⧸ c -- d"), "a-b - c - d")
        self.assertEqual(safe("Where Is My Mind?"), "Where Is My Mind-")
        self.assertEqual(safe("a <b> c*d\\e|f"), "a -b- c-d-e-f")
        self.assertEqual(safe("a\tb\nc\x07d"), "a b c-d")       # tabs and line breaks are spaces
        self.assertEqual(safe("i am. "), "i am.")               # "i am..opus" is fine everywhere
        self.assertEqual(safe("  "), "untitled")
        self.assertEqual(safe("a  b"), "a  b")                  # spacing is left alone
        self.assertEqual(safe("Rosa ¦ Walton ｜ Music： x？ ＂y＂ ⧸⧸ z"), "Rosa - Walton - Music- x- 'y' - z")
        # Lookalikes become plain ASCII; invisible marks go.
        self.assertEqual(safe("AC⁄DC – Live — Naruto！ （Mix） a b c"), "AC-DC - Live - Naruto! (Mix) a b c")
        self.assertEqual(safe("‪The Dragonborn‬​"), "The Dragonborn")
        self.assertEqual(safe("Norway 🇳🇴 ♪ ™ 👨‍👩‍👧"), "Norway 🇳🇴 ♪ ™ 👨‍👩‍👧")   # real symbols stay
        self.assertEqual(safe("con"), "con-")                    # reserved on Windows
        self.assertEqual(safe("Console"), "Console")
        self.assertEqual(safe("100% hit ~ 'x' & {y} #1 【原曲】"), "100% hit ~ 'x' & {y} #1 【原曲】")
        long = safe("月まで届け" * 30)
        self.assertLessEqual(len(long.encode("utf-8")), 200)
        self.assertTrue(long.startswith("月まで届け"))

    def test_lock_blocks_second_sync(self):
        saved = config.LOCK_FILE
        config.LOCK_FILE = self.tmp / "sync.lock"
        try:
            with sync_core.sync_lock():
                with self.assertRaises(sync_core.SyncBusy):
                    with sync_core.sync_lock():
                        pass
            with sync_core.sync_lock():  # released again
                pass
        finally:
            config.LOCK_FILE = saved


if __name__ == "__main__":
    unittest.main()
