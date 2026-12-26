"""The one-line-per-video output and the end-of-run error report (no network)."""

import contextlib
import io
import tempfile
import unittest
from pathlib import Path

import config
import sync_core

AGE = ("ERROR: [youtube] {}: Sign in to confirm your age. This video may be inappropriate for some users. "
       "Use --cookies-from-browser or --cookies for the authentication. See  "
       "https://github.com/yt-dlp/yt-dlp/wiki/FAQ#how-do-i-pass-cookies-to-yt-dlp  for how to manually pass cookies.")


def entry(video_id, pos, title):
    return {"id": video_id, "playlist_index": pos, "n_entries": 1204, "title": title}


class ProgressTest(unittest.TestCase):
    def run_entries(self, progress, *entries):
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            for e in entries:
                self.assertIsNone(progress(e, incomplete=True))
        return out.getvalue()

    def test_clean_error(self):
        video_id, reason = sync_core.clean_error("\x1b[0;31mERROR:\x1b[0m " + AGE.format("aaaaaaaaaaa")[7:])
        self.assertEqual(video_id, "aaaaaaaaaaa")
        self.assertEqual(reason, "Sign in to confirm your age. This video may be inappropriate for some users.")
        self.assertEqual(sync_core.clean_error("ERROR: unable to download video data: HTTP Error 403: Forbidden"),
                         (None, "unable to download video data: HTTP Error 403: Forbidden"))

    def test_one_line_per_video(self):
        progress = sync_core.Progress()
        out = self.run_entries(progress, entry("aaaaaaaaaaa", 7, "Song A"))
        self.assertEqual(out, "[7/1204] Song A  https://www.youtube.com/watch?v=aaaaaaaaaaa\n")
        # Later checks of the same video print nothing.
        out = self.run_entries(progress, entry("aaaaaaaaaaa", 7, "Song A"))
        out += self.run_entries(progress, {"id": "aaaaaaaaaaa", "title": "Song A"})
        self.assertEqual(out, "")

    def test_precheck_without_position_prints_nothing(self):
        out = self.run_entries(sync_core.Progress(), {"id": "aaaaaaaaaaa", "title": "Song A"})
        self.assertEqual(out, "")

    def test_same_first_sentence_is_one_group(self):
        progress = sync_core.Progress()
        self.run_entries(progress, entry("aaaaaaaaaaa", 1, "A"), entry("bbbbbbbbbbb", 2, "B"),
                         entry("ccccccccccc", 3, "C"))
        progress.error("ERROR: [youtube] aaaaaaaaaaa: Video unavailable. This video is not available")
        progress.error("ERROR: [youtube] bbbbbbbbbbb: Video unavailable. This video is not available")
        progress.error("ERROR: [youtube] ccccccccccc: Video unavailable. It was removed following a "
                       "copyright removal request by Someone")
        self.assertEqual(progress.summary().splitlines(), [
            "3 video(s) failed:",
            "",
            "Video unavailable  (3)",
            "  This video is not available  (2)",
            "    why: removed by the uploader, or blocked in your country",
            "    [1/1204] A  https://www.youtube.com/watch?v=aaaaaaaaaaa",
            "    [2/1204] B  https://www.youtube.com/watch?v=bbbbbbbbbbb",
            "  It was removed following a copyright removal request by Someone  (1)",
            "    [3/1204] C  https://www.youtube.com/watch?v=ccccccccccc",
        ])

    def test_logger_drops_everything_but_errors(self):
        progress = sync_core.Progress()
        out = io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(out):
            progress.debug("[download] Downloading item 7 of 1204")
            progress.info("something")
            progress.warning("nsig extraction failed")
        self.assertEqual(out.getvalue(), "")
        self.assertEqual(progress.errors, [])

    def test_summary_groups_by_reason(self):
        progress = sync_core.Progress()
        self.run_entries(progress, entry("aaaaaaaaaaa", 3, "Song A"), entry("bbbbbbbbbbb", 9, "Song B"),
                         entry("ccccccccccc", 12, "Song C"))
        progress.error(AGE.format("aaaaaaaaaaa"))
        progress.error(AGE.format("bbbbbbbbbbb"))
        # A download error names no video: it belongs to the one in progress (C).
        progress.error("ERROR: unable to download video data: HTTP Error 403: Forbidden")
        summary = progress.summary()
        self.assertEqual(summary.splitlines(), [
            "3 video(s) failed:",
            "",
            "Sign in to confirm your age. This video may be inappropriate for some users.  (2)",
            "  why: age-restricted; YouTube only serves it to a signed-in adult account",
            "  [3/1204] Song A  https://www.youtube.com/watch?v=aaaaaaaaaaa",
            "  [9/1204] Song B  https://www.youtube.com/watch?v=bbbbbbbbbbb",
            "",
            "unable to download video data: HTTP Error 403: Forbidden  (1)",
            "  [12/1204] Song C  https://www.youtube.com/watch?v=ccccccccccc",
        ])

    def test_unfinished_download_leftovers_deleted(self):
        saved = config.OUTPUT_DIR
        with tempfile.TemporaryDirectory() as tmp:
            config.OUTPUT_DIR = Path(tmp)
            try:
                keep = ["Song.opus", "Song (2) remix.opus", "Other.opus"]
                for name in keep:
                    (config.OUTPUT_DIR / name).touch()
                picker = sync_core.PickFilename()
                picker.run({"title": "Song", "id": "aaaaaaaaaaa"})
                self.assertEqual(picker.pending, "Song (2)")
                # What a cancelled download leaves behind.
                for name in ["Song (2).opus", "Song (2).webp", "Song (2).webm.part"]:
                    (config.OUTPUT_DIR / name).touch()
                picker.discard_pending()
                self.assertEqual(sorted(p.name for p in config.OUTPUT_DIR.iterdir()), sorted(keep))
                self.assertIsNone(picker.pending)
            finally:
                config.OUTPUT_DIR = saved

    def test_dead_videos_skipped_without_a_line(self):
        progress = sync_core.Progress({"aaaaaaaaaaa": {"title": "A", "reason": "Private video", "since": "x"}})
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertEqual(progress({"id": "aaaaaaaaaaa"}, incomplete=True), "permanently unavailable (dead.json)")
            self.assertIsNotNone(progress(entry("aaaaaaaaaaa", 4, "A"), incomplete=True))
            self.assertIsNone(progress(entry("bbbbbbbbbbb", 5, "B"), incomplete=True))
        self.assertEqual(out.getvalue(), "[5/1204] B  https://www.youtube.com/watch?v=bbbbbbbbbbb\n")
        self.assertEqual(progress.skipped_dead, {"aaaaaaaaaaa"})

    def test_only_permanent_errors_become_dead(self):
        saved = config.DEAD_FILE
        with tempfile.TemporaryDirectory() as tmp:
            config.DEAD_FILE = Path(tmp) / "dead.json"
            try:
                progress = sync_core.Progress({"zzzzzzzzzzz": {"title": "Z", "reason": "Private video", "since": "x"}})
                self.run_entries(progress, entry("aaaaaaaaaaa", 1, "A"), entry("bbbbbbbbbbb", 2, "B"),
                                 entry("ccccccccccc", 3, "C"), entry("ddddddddddd", 4, "D"),
                                 entry("eeeeeeeeeee", 5, "E"))
                progress.error("ERROR: [youtube] aaaaaaaaaaa: Video unavailable. This video is not available")
                progress.error("ERROR: [youtube] bbbbbbbbbbb: Private video. If the owner of this video has "
                               "granted you access, please sign in.")
                progress.error(AGE.format("ccccccccccc"))
                progress.error("ERROR: unable to download video data: HTTP Error 403: Forbidden")
                progress.error("ERROR: [youtube] eeeeeeeeeee: This video has been removed for violating YouTube's Terms of Service")
                with contextlib.redirect_stdout(io.StringIO()):
                    sync_core.report([], progress, today="2026-10-25")
                dead = sync_core.load_dead()
                self.assertEqual(sorted(dead), ["aaaaaaaaaaa", "bbbbbbbbbbb", "eeeeeeeeeee", "zzzzzzzzzzz"])
                self.assertEqual(dead["aaaaaaaaaaa"], {"title": "A", "since": "2026-10-25",
                                                       "reason": "Video unavailable. This video is not available"})
                self.assertIn("Terms of Service", dead["eeeeeeeeeee"]["reason"])
            finally:
                config.DEAD_FILE = saved

    def test_broken_parent_links_noted_and_local_files_kept(self):
        saved = config.PARENT_NOTES_FILE
        with tempfile.TemporaryDirectory() as tmp:
            config.PARENT_NOTES_FILE = Path(tmp) / "parent_link_notes.json"
            try:
                file_map = {"aaaaaaaaaaa": "Song A.opus", "bbbbbbbbbbb": "Song B.opus"}
                probed = []

                def fake_probe(vid):
                    probed.append(vid)
                    return "Video unavailable. It was removed following a copyright removal request"

                added = sync_core.note_broken_parent_links(
                    {"aaaaaaaaaaa": "[Deleted video]", "untracked11": "[Deleted video]"},
                    file_map=file_map,
                    today="2026-12-25",
                    fetch_reason=fake_probe,
                )
                self.assertEqual(list(added), ["aaaaaaaaaaa"])
                self.assertEqual(probed, ["aaaaaaaaaaa"])
                notes = sync_core.load_parent_notes()
                self.assertEqual(notes["aaaaaaaaaaa"], {
                    "file": "Song A.opus",
                    "never_delete": True,
                    "url": "https://www.youtube.com/watch?v=aaaaaaaaaaa",
                    "reason": "Video unavailable. It was removed following a copyright removal request",
                    "noted": "2026-12-25",
                })
                # Second run does not re-probe already noted links.
                added2 = sync_core.note_broken_parent_links(
                    {"aaaaaaaaaaa": "[Deleted video]"},
                    file_map=file_map,
                    today="2026-12-26",
                    fetch_reason=fake_probe,
                )
                self.assertEqual(added2, {})
                self.assertEqual(probed, ["aaaaaaaaaaa"])

                # If a probe finds the video is actually available (None), don't falsely note it.
                added3 = sync_core.note_broken_parent_links(
                    {"bbbbbbbbbbb": None},
                    file_map=file_map,
                    today="2026-12-26",
                    fetch_reason=lambda vid: None,
                )
                self.assertEqual(added3, {})
                self.assertNotIn("bbbbbbbbbbb", sync_core.load_parent_notes())
            finally:
                config.PARENT_NOTES_FILE = saved

    def test_no_errors_no_summary(self):
        self.assertEqual(sync_core.Progress().summary(), "")

    def test_format_selector_skips_eac3_streams(self):
        import yt_dlp

        fmt = sync_core.build_options()["format"]
        ydl = yt_dlp.YoutubeDL({"quiet": True})
        selector = ydl.build_format_selector(fmt)

        def pick(formats):
            info = {"formats": [{"url": "https://example.com", **f} for f in formats]}
            ydl.sort_formats(info)
            return [f["format_id"] for f in selector(info)]

        # Skips higher-bitrate E-AC-3 (ec-3 / eac3) in favor of the best compatible stream.
        self.assertEqual(pick([
            {"format_id": "251", "ext": "webm", "vcodec": "none", "acodec": "opus", "abr": 124.5},
            {"format_id": "140", "ext": "m4a", "vcodec": "none", "acodec": "mp4a.40.2", "abr": 129.5},
            {"format_id": "328", "ext": "m4a", "vcodec": "none", "acodec": "ec-3", "abr": 384.1},
        ]), ["251"])

        self.assertEqual(pick([
            {"format_id": "140", "ext": "m4a", "vcodec": "none", "acodec": "mp4a.40.2", "abr": 129.5},
            {"format_id": "328", "ext": "m4a", "vcodec": "none", "acodec": "eac3", "abr": 384.1},
        ]), ["140"])

        # Falls back cleanly if only E-AC-3 or only a combined stream exists.
        self.assertEqual(pick([
            {"format_id": "328", "ext": "m4a", "vcodec": "none", "acodec": "ec-3", "abr": 384.1},
        ]), ["328"])

        self.assertEqual(pick([
            {"format_id": "18", "ext": "mp4", "vcodec": "avc1", "acodec": "mp4a.40.2", "abr": 96.0},
        ]), ["18"])


if __name__ == "__main__":
    unittest.main()
