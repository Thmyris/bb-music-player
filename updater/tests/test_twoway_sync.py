"""Unit tests for 2-way playlist <-> folder tracking and never_delete protection."""

import contextlib
import datetime
import io
import json
import shutil
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import config
import fix_filenames
import prune
import sync_core
from tests.test_prune import FakeYouTube, make_tagged_opus, vid

TODAY = "2026-12-25"


class TwoWaySyncTest(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        keys = (
            "OUTPUT_DIR",
            "ARCHIVE_FILE",
            "FILE_MAP_FILE",
            "TRACKED_FILE",
            "PARENT_NOTES_FILE",
            "REMOVED_FILE",
            "FINGERPRINT_FILE",
            "BACKUP_DIR",
            "PLAYLIST_URL",
            "SIGNIN_FILE",
        )
        self.saved = {k: getattr(config, k) for k in keys}
        config.OUTPUT_DIR = self.tmp / "pt2"
        config.ARCHIVE_FILE = self.tmp / "downloaded.txt"
        config.FILE_MAP_FILE = self.tmp / "files.json"
        config.TRACKED_FILE = self.tmp / "tracked.json"
        config.PARENT_NOTES_FILE = self.tmp / "parent_link_notes.json"
        config.REMOVED_FILE = self.tmp / "removed_duplicates.json"
        config.FINGERPRINT_FILE = self.tmp / "fingerprints.json"
        config.BACKUP_DIR = self.tmp / "backups"
        config.SIGNIN_FILE = self.tmp / "signin.json"
        config.PLAYLIST_URL = "https://www.youtube.com/playlist?list=SRC"
        config.OUTPUT_DIR.mkdir()
        self.recycled_paths = []

    def tearDown(self):
        for key, value in self.saved.items():
            setattr(config, key, value)
        shutil.rmtree(self.tmp)

    def fake_recycle(self, path: Path):
        self.recycled_paths.append(path.name)
        path.unlink()
        return True, ""

    def make_files(self, *numbers):
        file_map = sync_core.load_file_map()
        for n in numbers:
            fname = f"song {n}.opus"
            (config.OUTPUT_DIR / fname).write_bytes(b"audio")
            file_map[vid(n)] = fname
        sync_core.save_file_map(file_map)
        sync_core.seed_archive()
        with contextlib.redirect_stdout(io.StringIO()):
            sync_core.ensure_tracked()
        tracked = sync_core.load_tracked()
        for n in numbers:
            fname = f"song {n}.opus"
            if fname not in tracked.setdefault(vid(n), []):
                tracked[vid(n)].append(fname)
        sync_core.save_tracked(tracked)

    def run_remote_sync(self, live_ids, probe_map=None, pruned_ids=(), recycle_fn=None):
        probe_map = probe_map or {}

        def fake_probe(v):
            return probe_map.get(v, ("exists", f"Title {v}"))

        with contextlib.redirect_stdout(io.StringIO()):
            return sync_core.sync_remote_removals(
                live_ids,
                pruned_ids=pruned_ids,
                today=TODAY,
                probe_status=fake_probe,
                recycle_fn=self.fake_recycle if recycle_fn is None else recycle_fn,
            )

    def test_first_run_seeds_only_and_never_deletes_unlisted_local_files(self):
        # Songs 1, 2 are in the playlist; song 99 is a local-only bonus track never in the playlist.
        self.make_files(1, 2, 99)
        res = self.run_remote_sync({vid(1), vid(2)})

        self.assertEqual(res["recycled"], [])
        self.assertEqual(self.recycled_paths, [])
        self.assertTrue((config.OUTPUT_DIR / "song 99.opus").exists())
        self.assertEqual(sync_core.load_playlist_tracked(), {vid(1), vid(2)})

        # Subsequent sync still never touches song 99 because vid(99) was never in playlist_videos.
        res2 = self.run_remote_sync({vid(1), vid(2)})
        self.assertEqual(res2["recycled"], [])
        self.assertTrue((config.OUTPUT_DIR / "song 99.opus").exists())

    def test_user_playlist_removal_recycles_local_file_when_video_still_exists(self):
        self.make_files(1, 2, 3)
        self.run_remote_sync({vid(1), vid(2), vid(3)})  # seed

        # User removes vid(2) from the YouTube playlist; vid(2) still exists on YouTube.
        res = self.run_remote_sync(
            {vid(1), vid(3)},
            probe_map={vid(2): ("exists", "Song 2 Official Audio")},
        )

        self.assertEqual(res["recycled"], [("song 2.opus", vid(2))])
        self.assertEqual(self.recycled_paths, ["song 2.opus"])
        self.assertFalse((config.OUTPUT_DIR / "song 2.opus").exists())
        self.assertTrue((config.OUTPUT_DIR / "song 1.opus").exists())
        self.assertTrue((config.OUTPUT_DIR / "song 3.opus").exists())

        # State files cleaned so next sync won't trigger reverse prune and re-adding downloads fresh.
        self.assertNotIn(vid(2), sync_core.load_tracked())
        self.assertNotIn(vid(2), sync_core.load_playlist_tracked())
        self.assertNotIn(vid(2), sync_core.load_file_map())
        self.assertNotIn(vid(2), sync_core.archived_ids())
        self.assertFalse(prune.has_deleted_tracked())

    def test_outside_removal_keeps_local_file_and_marks_never_delete(self):
        self.make_files(1, 2, 3)
        self.run_remote_sync({vid(1), vid(2), vid(3)})  # seed

        # vid(2) disappeared because uploader closed account; vid(3) went private.
        res = self.run_remote_sync(
            {vid(1)},
            probe_map={
                vid(2): (
                    "unavailable",
                    "Video unavailable. This video is no longer available because the uploader has closed their YouTube account.",
                ),
                vid(3): ("unavailable", "Private video. Sign in if you've been granted access."),
            },
        )

        self.assertEqual(res["recycled"], [])
        self.assertEqual(self.recycled_paths, [])
        self.assertTrue((config.OUTPUT_DIR / "song 2.opus").exists())
        self.assertTrue((config.OUTPUT_DIR / "song 3.opus").exists())

        notes = sync_core.load_parent_notes()
        self.assertTrue(notes[vid(2)]["never_delete"])
        self.assertEqual(notes[vid(2)]["file"], "song 2.opus")
        self.assertTrue(notes[vid(3)]["never_delete"])
        self.assertEqual(notes[vid(3)]["file"], "song 3.opus")

        # Even on later syncs, they are never probed or deleted again.
        probed = []
        self.run_remote_sync({vid(1)}, probe_map={})
        with contextlib.redirect_stdout(io.StringIO()):
            sync_core.sync_remote_removals(
                {vid(1)},
                today=TODAY,
                probe_status=lambda v: (probed.append(v), ("exists", "X"))[1],
                recycle_fn=self.fake_recycle,
            )
        self.assertEqual(probed, [])
        self.assertTrue((config.OUTPUT_DIR / "song 2.opus").exists())
        self.assertTrue((config.OUTPUT_DIR / "song 3.opus").exists())

    def test_already_noted_broken_video_removed_from_playlist_is_kept_without_probing(self):
        self.make_files(1, 2)
        self.run_remote_sync({vid(1), vid(2)})  # seed

        # Earlier run noted vid(2) while [Deleted video] stub was still in the playlist.
        sync_core.note_broken_parent_links(
            {vid(2): "[Deleted video]"},
            today=TODAY,
            fetch_reason=lambda _: "This video has been removed for violating YouTube's Terms of Service",
        )

        # User later removes the [Deleted video] stub from their YouTube playlist.
        probed = []
        with contextlib.redirect_stdout(io.StringIO()):
            res = sync_core.sync_remote_removals(
                {vid(1)},
                today=TODAY,
                probe_status=lambda v: (probed.append(v), ("exists", "Should not be called"))[1],
                recycle_fn=self.fake_recycle,
            )

        self.assertEqual(probed, [])
        self.assertEqual(res["recycled"], [])
        self.assertTrue((config.OUTPUT_DIR / "song 2.opus").exists())
        self.assertEqual(sync_core.load_playlist_tracked(), {vid(1)})

    def test_transient_network_error_keeps_file_and_retries_later(self):
        self.make_files(1, 2)
        self.run_remote_sync({vid(1), vid(2)})  # seed

        # Probe fails due to transient timeout / 429 rate-limit.
        res = self.run_remote_sync(
            {vid(1)},
            probe_map={vid(2): ("unknown", "Unable to download webpage: timed out")},
        )

        self.assertEqual(res["recycled"], [])
        self.assertEqual(res["protected"], {})
        self.assertTrue((config.OUTPUT_DIR / "song 2.opus").exists())
        # Stays in playlist_videos so the next sync retries cleanly.
        self.assertIn(vid(2), sync_core.load_playlist_tracked())

        # Next sync succeeds and sees video was actually removed by uploader -> marks never_delete.
        res2 = self.run_remote_sync(
            {vid(1)},
            probe_map={vid(2): ("unavailable", "Video unavailable")},
        )
        self.assertEqual(res2["recycled"], [])
        self.assertTrue(sync_core.load_parent_notes()[vid(2)]["never_delete"])
        self.assertTrue((config.OUTPUT_DIR / "song 2.opus").exists())

    def test_shared_file_kept_when_old_video_swapped_for_new_video(self):
        # Better upload vid(2) replaced vid(1), sharing "song 1.opus".
        self.make_files(1)
        sync_core.save_file_map({vid(1): "song 1.opus", vid(2): "song 1.opus"})
        sync_core.track(vid(2), "song 1.opus")
        sync_core.add_to_archive([vid(2)])
        self.run_remote_sync({vid(1), vid(2)})  # seed

        # User removes old vid(1) from playlist (old vid(1) still exists on YouTube!), keeps vid(2).
        res = self.run_remote_sync(
            {vid(2)},
            probe_map={vid(1): ("exists", "Old low-quality upload")},
        )

        self.assertEqual(res["recycled"], [])
        self.assertTrue((config.OUTPUT_DIR / "song 1.opus").exists())
        self.assertEqual(sync_core.load_playlist_tracked(), {vid(2)})
        self.assertEqual(sync_core.load_file_map(), {vid(2): "song 1.opus"})

    def test_refuses_mass_delete_on_empty_playlist_response(self):
        self.make_files(1, 2)
        self.run_remote_sync({vid(1), vid(2)})  # seed

        res = self.run_remote_sync(set())
        self.assertEqual(res["recycled"], [])
        self.assertTrue((config.OUTPUT_DIR / "song 1.opus").exists())
        self.assertTrue((config.OUTPUT_DIR / "song 2.opus").exists())
        self.assertEqual(sync_core.load_playlist_tracked(), {vid(1), vid(2)})

    def test_failed_recycle_keeps_tracking_for_retry(self):
        self.make_files(1, 2)
        self.run_remote_sync({vid(1), vid(2)})  # seed

        res = self.run_remote_sync(
            {vid(1)},
            probe_map={vid(2): ("exists", "Song 2")},
            recycle_fn=lambda _: (False, "file is open in music player"),
        )
        self.assertEqual(res["recycled"], [])
        self.assertEqual(len(res["failed_recycle"]), 1)
        self.assertIn(vid(2), sync_core.load_playlist_tracked())
        self.assertIn(vid(2), sync_core.load_tracked())

    def test_local_delete_auto_prunes_online_playlist_fast_and_updates_both_trackers(self):
        api = FakeYouTube([vid(1), vid(2), vid(3)])
        self.make_files(1, 2, 3)
        self.run_remote_sync({vid(1), vid(2), vid(3)})  # seed 2-way tracker

        # User deletes song 2 locally.
        (config.OUTPUT_DIR / "song 2.opus").unlink()
        removed_out = set()
        with contextlib.redirect_stdout(io.StringIO()):
            rc = prune.run_auto_under_lock(
                api_factory=lambda _: api,
                today=datetime.date(2026, 12, 25),
                removed_out=removed_out,
            )

        self.assertEqual(rc, 0)
        self.assertEqual(removed_out, {vid(2)})
        self.assertEqual(api.src_videos(), [vid(1), vid(3)])
        # Auto-prune saves a fast local JSON backup without rebuilding an online backup playlist.
        self.assertEqual([c[0] for c in api.calls], ["delete"])
        self.assertEqual(len(list(config.BACKUP_DIR.glob("SRC_*.json"))), 1)
        self.assertEqual(sync_core.load_playlist_tracked(), {vid(1), vid(3)})

        # Progress skips just_pruned IDs so YouTube CDN lag can never re-download song 2.
        prog = sync_core.Progress(just_pruned=removed_out)
        self.assertEqual(prog({"id": vid(2), "playlist_index": 2}, incomplete=True), "just pruned from playlist")

    @unittest.skipUnless(shutil.which("ffmpeg"), "needs ffmpeg")
    def test_hand_renamed_file_recycled_when_removed_from_playlist(self):
        self.make_files(1, 2)
        self.run_remote_sync({vid(1), vid(2)})  # seed
        (config.OUTPUT_DIR / "song 2.opus").unlink()
        make_tagged_opus(config.OUTPUT_DIR / "custom title.opus", vid(2))

        res = self.run_remote_sync(
            {vid(1)},
            probe_map={vid(2): ("exists", "Song 2")},
        )
        self.assertEqual(res["recycled"], [("custom title.opus", vid(2))])
        self.assertFalse((config.OUTPUT_DIR / "custom title.opus").exists())

    def test_fix_filenames_updates_parent_notes_and_removed_duplicates(self):
        sync_core.save_parent_notes({
            vid(1): {
                "file": "Old:Name.opus",
                "never_delete": True,
                "noted": TODAY,
                "reason": "Account closed",
                "url": sync_core.watch_url(vid(1)),
            }
        })
        config.REMOVED_FILE.write_text(
            json.dumps([{"name": "dup.opus", "kept": "Old:Name.opus", "length": 100, "date": TODAY}]),
            encoding="utf-8",
        )
        fix_filenames.follow({"Old:Name.opus": "Old-Name.opus"})
        self.assertEqual(sync_core.load_parent_notes()[vid(1)]["file"], "Old-Name.opus")
        rem = json.loads(config.REMOVED_FILE.read_text(encoding="utf-8"))
        self.assertEqual(rem[0]["kept"], "Old-Name.opus")

    def test_check_video_status_classifications(self):
        with mock.patch.object(sync_core, "_probe_video_once") as m_probe:
            # 1. Normal live video -> exists
            m_probe.return_value = ({"id": vid(1), "title": "Real Song"}, [])
            self.assertEqual(sync_core.check_video_status(vid(1)), ("exists", "Real Song"))

            # 2. Age-restricted live video -> exists
            m_probe.return_value = (None, ["Sign in to confirm your age. This video may be inappropriate for some users."])
            self.assertEqual(sync_core.check_video_status(vid(1))[0], "exists")

            # 3. Account closed / ToS / copyright / members-only -> unavailable
            for reason in (
                "Video unavailable. This video is no longer available because the uploader has closed their YouTube account.",
                "This video has been removed for violating YouTube's Terms of Service",
                "Video unavailable. This video contains content from SME, who has blocked it in your country on copyright grounds",
                "Join this channel to get access to members-only content",
            ):
                m_probe.return_value = (None, [reason])
                self.assertEqual(sync_core.check_video_status(vid(1)), ("unavailable", reason))

            # 4. Network timeout / HTTP 429 / anti-bot check -> unknown
            for transient in (
                "Unable to download webpage: The read operation timed out",
                "HTTP Error 429: Too Many Requests",
                "Sign in to confirm you're not a bot",
                "All player responses are invalid. Your IP is likely being blocked by Youtube",
            ):
                m_probe.return_value = (None, [transient])
                self.assertEqual(sync_core.check_video_status(vid(1))[0], "unknown")

            # 5. Paid/rental trailer redirect (id != video_id or _type == 'url') -> not falsely 'exists'
            m_probe.return_value = ({"_type": "url", "id": vid(99), "title": "Trailer"}, [])
            self.assertNotEqual(sync_core.check_video_status(vid(1))[0], "exists")

    def test_private_video_cookie_lock_returns_unknown_while_valid_login_resolves(self):
        config.SIGNIN_FILE.write_text(
            json.dumps({"label": "Opera", "browser": "opera", "profile": None}),
            encoding="utf-8",
        )
        # Browser cookie DB locked -> returns "unknown" (retries next sync) instead of false classification.
        with mock.patch.object(
            sync_core,
            "_probe_video_once",
            side_effect=[
                (None, ["Private video. Sign in if you've been granted access."]),
                (None, ["Could not copy Chrome cookie database"]),
            ],
        ):
            self.assertEqual(sync_core.check_video_status(vid(1))[0], "unknown")

        # Browser cookies readable and user owns the private video -> "exists".
        with mock.patch.object(
            sync_core,
            "_probe_video_once",
            side_effect=[
                (None, ["Private video. Sign in if you've been granted access."]),
                ({"id": vid(1), "title": "My Own Private Track"}, []),
            ],
        ):
            self.assertEqual(sync_core.check_video_status(vid(1)), ("exists", "My Own Private Track"))

        # Browser cookies readable and still private (someone else's video) -> "unavailable" (never_delete).
        with mock.patch.object(
            sync_core,
            "_probe_video_once",
            side_effect=[
                (None, ["Private video. Sign in if you've been granted access."]),
                (None, ["Private video. Sign in if you've been granted access."]),
            ],
        ):
            self.assertEqual(sync_core.check_video_status(vid(1))[0], "unavailable")

    def test_tab_pagination_warning_marks_playlist_incomplete(self):
        prog = sync_core.Progress()
        self.assertFalse(prog.playlist_incomplete)
        # Ordinary video warnings must not flag playlist truncation.
        prog.warning("[youtube] aaaaaaaaaaa: nsig extraction failed")
        prog.warning("[youtube:tab] PL123: YouTube Music is not directly supported")
        self.assertFalse(prog.playlist_incomplete)
        # Continuation page failure warning flags playlist_incomplete.
        prog.warning("[youtube:tab] PL123: Incomplete data received. Giving up after 3 retries")
        self.assertTrue(prog.playlist_incomplete)

    def test_confirm_playlist_ids_rescues_hidden_entry_and_aborts_on_api_error(self):
        self.make_files(1, 2)
        self.run_remote_sync({vid(1), vid(2)})  # seed

        # yt-dlp missed vid(2), but authenticated playlist confirmation sees vid(2) is still there -> kept!
        with contextlib.redirect_stdout(io.StringIO()):
            res = sync_core.sync_remote_removals(
                {vid(1)},
                today=TODAY,
                probe_status=lambda v: ("exists", "Song 2"),
                recycle_fn=self.fake_recycle,
                confirm_playlist_ids=lambda: {vid(1), vid(2)},
            )
        self.assertEqual(res["recycled"], [])
        self.assertTrue((config.OUTPUT_DIR / "song 2.opus").exists())

        # If confirmation raises a network error, abort safely without deleting anything.
        def broken_confirm():
            raise OSError("network unreachable")

        with contextlib.redirect_stdout(io.StringIO()):
            res2 = sync_core.sync_remote_removals(
                {vid(1)},
                today=TODAY,
                probe_status=lambda v: ("exists", "Song 2"),
                recycle_fn=self.fake_recycle,
                confirm_playlist_ids=broken_confirm,
            )
        self.assertEqual(res2["recycled"], [])
        self.assertTrue((config.OUTPUT_DIR / "song 2.opus").exists())

    def test_case_changed_filename_on_windows_preserves_protection_and_prune_detection(self):
        # State files say "song 1.opus" / "song 2.opus", disk has "SONG 1.opus" / "SONG 2.opus".
        (config.OUTPUT_DIR / "SONG 1.opus").write_bytes(b"audio")
        (config.OUTPUT_DIR / "SONG 2.opus").write_bytes(b"audio")
        sync_core.save_file_map({vid(1): "song 1.opus", vid(2): "song 2.opus"})
        sync_core.save_tracked({vid(1): ["song 1.opus"], vid(2): ["song 2.opus"]})
        sync_core.save_parent_notes({
            vid(2): {
                "file": "song 2.opus",
                "never_delete": True,
                "noted": TODAY,
                "reason": "Account closed",
                "url": sync_core.watch_url(vid(2)),
            }
        })
        self.assertFalse(prune.has_deleted_tracked())
        self.assertEqual(sync_core.local_ids(), {vid(1), vid(2)})

        # Even if vid(3) shared "song 2.opus" and vid(3) was removed from playlist while vid(2) is never_delete:
        sync_core.save_file_map({vid(1): "song 1.opus", vid(2): "song 2.opus", vid(3): "song 2.opus"})
        sync_core.track(vid(3), "song 2.opus")
        self.run_remote_sync({vid(1), vid(3)})  # seed
        res = self.run_remote_sync({vid(1)}, probe_map={vid(3): ("exists", "Song 3")})
        self.assertEqual(res["recycled"], [])
        self.assertTrue((config.OUTPUT_DIR / "SONG 2.opus").exists())

    @unittest.skipUnless(shutil.which("ffmpeg"), "needs ffmpeg")
    def test_first_time_ensure_tracked_seeds_archive_for_existing_tagged_folder(self):
        # Attaching an already-populated music folder (no files.json or downloaded.txt yet).
        make_tagged_opus(config.OUTPUT_DIR / "Existing Track.opus", vid(7))
        with contextlib.redirect_stdout(io.StringIO()):
            tracked = sync_core.ensure_tracked()
        self.assertEqual(tracked, {vid(7): ["Existing Track.opus"]})
        self.assertIn(vid(7), sync_core.archived_ids())


if __name__ == "__main__":
    unittest.main()
