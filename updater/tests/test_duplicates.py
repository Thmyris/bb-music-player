"""Duplicate finder: name matching, grouping, the review screen and moving files out."""

import contextlib
import io
import json
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path

import config
import duplicates
import sync_core
from duplicates import Track


def track(name, length=200.0, kbps=130, video_id=None, in_file_map=False):
    return Track(name, Path(name).suffix.lower(), 1000, 0.0, length, kbps, video_id, in_file_map)


def quiet(func, *args, **kwargs):
    out = io.StringIO()
    with contextlib.redirect_stdout(out):
        result = func(*args, **kwargs)
    return result, out.getvalue()


class NormTitleTest(unittest.TestCase):
    def test_copies_of_one_name_match(self):
        names = [
            "Lemon Tree (Official HD Video).opus",
            "Lemon Tree (Official HD Video) (152kbit_Opus).opus",
            "Lemon Tree (Official HD Video) (128kbit_AAC).m4a",
            "Lemon Tree (Official HD Video) (2).opus",
            "Lemon Tree (Official HD Video) - Copy.opus",
            "lemon tree (official hd video) (192kbit_AAC) - Copy (2).m4a",
        ]
        self.assertEqual({duplicates.norm_title(Path(n).stem) for n in names},
                         {"lemon tree (official hd video)"})

    def test_replaced_characters_match(self):
        a = duplicates.norm_title("Where Is My Mind？")      # yt-dlp's fullwidth "?"
        b = duplicates.norm_title("Where Is My Mind_")       # an older tool's "_"
        c = duplicates.norm_title("Team Fortress 2 ¦ Right Behind You")
        d = duplicates.norm_title("Team Fortress 2 ｜ Right Behind You")
        self.assertEqual(a, b)
        self.assertEqual(c, d)
        # This program's "-" names match the older ones.
        self.assertEqual(duplicates.norm_title("Where Is My Mind-"), a)
        self.assertEqual(duplicates.norm_title("Skyrim- The Song (128kbit_AAC)"),
                         duplicates.norm_title("Skyrim： The Song"))
        self.assertEqual(duplicates.norm_title("Team Fortress 2 - Right Behind You"), c)

    def test_years_and_brackets_stay(self):
        self.assertEqual(duplicates.norm_title("Song (1980)"), "song (1980)")
        self.assertEqual(duplicates.norm_title("[Don't Fear] The Reaper"), "[don't fear] the reaper")


class LinkTest(unittest.TestCase):
    def test_same_video_id(self):
        tracks = [track("A (128kbit_AAC).m4a", video_id="abcdefghijk"), track("B.opus", video_id="abcdefghijk")]
        links = duplicates.find_links(tracks)
        self.assertEqual(list(links), [(0, 1)])
        self.assertIn("same YouTube video", links[(0, 1)][0])
        self.assertIn("watch?v=abcdefghijk", links[(0, 1)][0])

    def test_same_title_needs_same_length(self):
        tracks = [track("Song.opus", 200), track("Song (2).opus", 201.5), track("Song (152kbit_Opus).opus", 260)]
        links = duplicates.find_links(tracks)
        self.assertEqual(list(links), [(0, 1)])
        self.assertIn('same title and length: both are "song"', links[(0, 1)][0])
        self.assertIn("3:20 vs 3:22", links[(0, 1)][0])

    def test_different_songs_not_linked(self):
        tracks = [track("Song A.opus"), track("Song B.opus")]
        self.assertEqual(duplicates.find_links(tracks), {})


class GroupTest(unittest.TestCase):
    def test_keeps_best_copy(self):
        tracks = [
            track("Song (128kbit_AAC).m4a", kbps=128, video_id="abcdefghijk"),
            track("Song (152kbit_Opus).opus", kbps=140),
            track("Song.opus", kbps=140, video_id="abcdefghijk", in_file_map=True),
            track("Song (2).opus", kbps=140),
        ]
        groups = duplicates.build_groups(tracks, duplicates.find_links(tracks))
        self.assertEqual(len(groups), 1)
        self.assertEqual(groups[0].members, [0, 1, 2, 3])
        self.assertEqual(tracks[groups[0].keep].name, "Song.opus")

    def test_review_shows_how_each_group_was_found(self):
        tracks = [track("A.opus", video_id="abcdefghijk"), track("A (128kbit_AAC).m4a", video_id="abcdefghijk"),
                  track("B.opus"), track("B (2).opus")]
        groups = duplicates.build_groups(tracks, duplicates.find_links(tracks))
        text = "\n".join(duplicates.describe(tracks, groups, set()))
        self.assertEqual(text.count("How it was found:"), 2)
        self.assertIn("- same YouTube video: both files belong to", text)
        self.assertIn('- same title and length: both are "b"', text)
        self.assertIn("keep   1  A.opus", text)
        self.assertIn("remove 2  A (128kbit_AAC).m4a", text)

    def test_big_group_names_the_pair(self):
        tracks = [track("S.opus"), track("S (2).opus"), track("S (3).opus")]
        groups = duplicates.build_groups(tracks, duplicates.find_links(tracks))
        text = "\n".join(duplicates.describe(tracks, groups, set()))
        self.assertIn("- files 1 and 2: same title and length", text)
        self.assertIn("- files 2 and 3: same title and length", text)

    def test_groups_listed_by_certainty(self):
        audio = "same audio: 95% of the audio fingerprint matches over 1:58"
        tracks = [
            track("Parody.opus"), track("No Money.opus", 100),                       # 0-1: sound only
            track("Name.opus"), track("Name (2).opus"),                               # 2-3: name only
            track("V1.opus", video_id="abcdefghijk"), track("V2.opus", video_id="abcdefghijk"),  # 4-5: video only
            track("Both.opus", video_id="bbbbbbbbbbb"), track("Both (2).m4a", video_id="bbbbbbbbbbb"),  # 6-7
            track("Heard.opus", 120), track("Heard (2).opus", 120.5),                # 8-9: name + audio
        ]
        links = duplicates.find_links(tracks)
        links[(0, 1)].append(audio)
        links[(8, 9)].append(audio)
        groups = duplicates.build_groups(tracks, links)
        self.assertEqual([(g.members, g.level) for g in groups], [
            ([6, 7], duplicates.CERTAIN), ([8, 9], duplicates.CERTAIN), ([4, 5], duplicates.SAME_VIDEO),
            ([2, 3], duplicates.SAME_NAME), ([0, 1], duplicates.SAME_SOUND)])

        text = "\n".join(duplicates.describe(tracks, groups, set()))
        for heading in ["CERTAIN  (2 group(s)): at least two independent checks agree",
                        "SAME VIDEO ONLY  (1 group(s)): both came from one YouTube video",
                        "SAME NAME ONLY  (1 group(s)): same title and length, not checked any other way",
                        "SAME SOUND ONLY  (1 group(s)): only the audio matches"]:
            self.assertIn(heading, text)
        self.assertIn("Group 5: 2 files   [same sound only]", text)

    def test_weakest_link_decides(self):
        # 0-1 same video and name; 1-2 only the same sound: the group is only as sure as 1-2.
        tracks = [track("No Money.opus", video_id="abcdefghijk"), track("No Money (2).opus", video_id="abcdefghijk"),
                  track("Parody.opus", 50)]
        links = duplicates.find_links(tracks)
        links[(1, 2)].append("same audio: 95% of the audio fingerprint matches over 1:58")
        [group] = duplicates.build_groups(tracks, links)
        self.assertEqual(group.level, duplicates.SAME_SOUND)

    def test_warns_when_the_last_file_of_a_video_goes(self):
        tracks = [track("Song.opus", kbps=140), track("Song (2).m4a", kbps=128, video_id="abcdefghijk")]
        groups = duplicates.build_groups(tracks, duplicates.find_links(tracks))
        text = "\n".join(duplicates.describe(tracks, groups, {"abcdefghijk"}))
        self.assertIn("! the last file of https://www.youtube.com/watch?v=abcdefghijk", text)
        self.assertNotIn("! the last file", "\n".join(duplicates.describe(tracks, groups, set())))


class ReviewTest(unittest.TestCase):
    def setUp(self):
        self.tracks = [track("A.opus"), track("A (2).opus"), track("B.opus"), track("B (2).opus")]
        self.groups = duplicates.build_groups(self.tracks, duplicates.find_links(self.tracks))

    def answer(self, *answers):
        it = iter(answers)
        result, _ = quiet(duplicates.review, self.tracks, self.groups, set(), ask=lambda _: next(it))
        return result

    def test_enter_cancels(self):
        self.assertFalse(self.answer(""))

    def test_remove_must_be_typed_out(self):
        self.assertFalse(self.answer("remove", "y", ""))
        self.assertTrue(self.answer("REMOVE"))

    def test_skip_and_keep(self):
        self.assertTrue(self.answer("skip 2", "keep 1 2", "REMOVE"))
        self.assertTrue(self.groups[1].skip)
        self.assertEqual(self.tracks[self.groups[0].keep].name, "A (2).opus")

    def test_keep_reprints_that_group_with_its_number(self):
        it = iter(["keep 2 1", ""])
        _, out = quiet(duplicates.review, self.tracks, self.groups, set(), ask=lambda _: next(it))
        after = out.split("Press Enter to cancel.", 1)[1]   # what "keep" printed
        self.assertIn("Group 2: 2 files   [same name only]\n", after)
        self.assertNotIn("Group 1", after)
        self.assertIn("keep   1  B.opus", after)

    def test_bad_numbers(self):
        self.assertTrue(self.answer("skip 9", "keep 1 5", "keep x y", "REMOVE"))
        self.assertFalse(any(g.skip for g in self.groups))


class MoveTest(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        keys = ("OUTPUT_DIR", "FILE_MAP_FILE", "TRACKED_FILE", "DUPLICATES_DIR", "FINGERPRINT_FILE", "REMOVED_FILE")
        self.saved = {k: getattr(config, k) for k in keys}
        config.OUTPUT_DIR = self.tmp / "pt2"
        config.FILE_MAP_FILE = self.tmp / "files.json"
        config.TRACKED_FILE = self.tmp / "tracked.json"
        config.DUPLICATES_DIR = self.tmp / "duplicates"
        config.FINGERPRINT_FILE = self.tmp / "fingerprints.json"
        config.REMOVED_FILE = self.tmp / "removed_duplicates.json"
        config.OUTPUT_DIR.mkdir()

    def tearDown(self):
        for key, value in self.saved.items():
            setattr(config, key, value)
        shutil.rmtree(self.tmp, ignore_errors=True)

    def files(self, folder):
        return sorted(p.name for p in folder.iterdir()) if folder.exists() else []

    def test_moves_and_logs(self):
        for name in ("Song.opus", "Song (128kbit_AAC).m4a"):
            (config.OUTPUT_DIR / name).write_bytes(b"x")
        config.DUPLICATES_DIR.mkdir()
        (config.DUPLICATES_DIR / "Song (128kbit_AAC).m4a").write_bytes(b"moved earlier")
        sync_core.save_file_map({"abcdefghijk": "Song (128kbit_AAC).m4a", "otherxxxxxx": "Other.opus"})
        tracks = [track("Song (128kbit_AAC).m4a", video_id="abcdefghijk", in_file_map=True),
                  track("Song.opus", video_id="abcdefghijk")]
        groups = duplicates.build_groups(tracks, duplicates.find_links(tracks))

        log, _ = quiet(duplicates.move_out, tracks, groups)

        self.assertEqual(self.files(config.OUTPUT_DIR), ["Song.opus"])
        self.assertIn("Song (128kbit_AAC) (2).m4a", self.files(config.DUPLICATES_DIR))
        self.assertEqual((config.DUPLICATES_DIR / "Song (128kbit_AAC).m4a").read_bytes(), b"moved earlier")
        self.assertEqual(sync_core.load_file_map(), {"abcdefghijk": "Song.opus", "otherxxxxxx": "Other.opus"})
        text = log.read_text(encoding="utf-8")
        self.assertIn("kept Song.opus", text)
        self.assertIn("found by: same YouTube video", text)
        self.assertIn("moved Song (128kbit_AAC).m4a -> Song (128kbit_AAC) (2).m4a", text)
        [entry] = duplicates.load_removed()
        self.assertEqual((entry["name"], entry["video_id"], entry["kept"]),
                         ("Song (128kbit_AAC).m4a", "abcdefghijk", "Song.opus"))

    @unittest.skipUnless(shutil.which("ffmpeg"), "needs ffmpeg")
    def test_removed_copy_is_not_downloaded_again(self):
        self.make_audio("Song.opus", 1, "libopus")   # the kept file, 30 seconds
        kept = duplicates.read_track(config.OUTPUT_DIR / "Song.opus", {})
        old = duplicates.Track("Old title (152kbit_Opus).opus", ".opus", 1, 0, 30.0, 128)
        other = duplicates.Track("Other upload.m4a", ".m4a", 1, 0, 30.0, 128, video_id="otherupload")
        duplicates.remember_removed([(old, kept), (other, kept)], video_ids={"Old title (152kbit_Opus).opus": None})

        guard = duplicates.DownloadGuard()
        found = guard.same_as("Old title", 31, "newvideoid1")              # its title and length
        self.assertEqual(found[0], "Song.opus")
        self.assertIn('same title and length as "Old title (152kbit_Opus).opus", removed on', found[1])
        found = guard.same_as("Renamed on YouTube", 99, "otherupload")    # its video
        self.assertEqual(found[0], "Song.opus")
        self.assertIn('this video was "Other upload.m4a"', found[1])
        self.assertIsNone(guard.same_as("Old title", 60, "newvideoid2"))   # other length
        self.assertIsNone(guard.same_as("Something new", 30, "newvideoid3"))

        # Once the kept file is gone, the removed copies stand for nothing.
        (config.OUTPUT_DIR / "Song.opus").unlink()
        guard = duplicates.DownloadGuard()
        self.assertIsNone(guard.same_as("Old title", 31, "newvideoid1"))
        self.assertIsNone(guard.same_as("Renamed on YouTube", 99, "otherupload"))

    def test_skipped_group_stays(self):
        for name in ("A.opus", "A (2).opus"):
            (config.OUTPUT_DIR / name).write_bytes(b"x")
        tracks = [track("A.opus"), track("A (2).opus")]
        groups = duplicates.build_groups(tracks, duplicates.find_links(tracks))
        groups[0].skip = True
        quiet(duplicates.move_out, tracks, groups)
        self.assertEqual(self.files(config.OUTPUT_DIR), ["A (2).opus", "A.opus"])

    def make_audio(self, name, seed, codec):
        # Pink noise with a beat, different per seed, so chromaprint sees structure.
        src = (f"anoisesrc=d=30:c=pink:seed={seed},lowpass=3000,volume=0.5,"
               f"volume='0.3+0.7*gt(sin(2*PI*t*{1 + seed % 3}),0)':eval=frame")
        subprocess.run(["ffmpeg", "-v", "error", "-y", "-f", "lavfi", "-i", src, "-c:a", codec,
                        str(config.OUTPUT_DIR / name)], check=True, creationflags=subprocess.CREATE_NO_WINDOW)

    @unittest.skipUnless(shutil.which("ffmpeg"), "needs ffmpeg")
    def test_deep_scan_finds_same_audio_under_another_name(self):
        self.make_audio("Song.opus", 1, "libopus")
        self.make_audio("Totally different title.m4a", 1, "aac")
        self.make_audio("Another song.opus", 2, "libopus")

        code, out = quiet(duplicates.run, False, ask=lambda _: "REMOVE")
        self.assertEqual(code, 0)
        self.assertIn("No duplicates found.", out)

        code, out = quiet(duplicates.run, True, ask=lambda _: "REMOVE")
        self.assertEqual(code, 0)
        self.assertIn("- same audio: ", out)
        self.assertIn("SAME SOUND ONLY", out)
        self.assertEqual(self.files(config.OUTPUT_DIR), ["Another song.opus", "Song.opus"])
        self.assertEqual(len(json.loads(config.FINGERPRINT_FILE.read_text(encoding="utf-8"))), 3)

        # Second run reads the fingerprints from the cache.
        code, out = quiet(duplicates.run, True, ask=lambda _: "")
        self.assertNotIn("Fingerprinting", out)
        self.assertIn("No duplicates found.", out)

    @unittest.skipUnless(shutil.which("ffmpeg"), "needs ffmpeg")
    def test_download_skips_song_already_in_pt2(self):
        self.make_audio("Song ： Live (128kbit_AAC).m4a", 1, "aac")   # 30 seconds
        guard = duplicates.DownloadGuard()
        progress = sync_core.Progress(guard=guard)

        def entry(video_id, pos, title, duration):
            return {"id": video_id, "playlist_index": pos, "playlist_count": 9, "title": title,
                    "duration": duration}

        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertIsNone(progress({"id": None, "_type": "playlist"}, incomplete=True))
            self.assertIsNone(guard.index)   # pt2 is only read once a video gets this far
            # The silent pre-check skips it too, but only the per-entry check records it.
            pre = progress({"id": "aaaaaaaaaaa", "title": "Song: Live", "duration": 31}, incomplete=True)
            self.assertEqual(pre, "already in the folder as Song ： Live (128kbit_AAC).m4a")
            self.assertEqual(progress.duplicates, {})
            self.assertIsNotNone(progress(entry("aaaaaaaaaaa", 1, "Song: Live", 31), incomplete=True))
            self.assertIsNone(progress(entry("bbbbbbbbbbb", 2, "Song: Live", 95), incomplete=True))  # other length
            self.assertIsNone(progress(entry("ccccccccccc", 3, "New song", 200), incomplete=True))
            # New song downloads; a second upload of it later in the playlist is skipped.
            self.make_audio("New song.opus", 2, "libopus")
            guard.downloaded("New song.opus")
            self.assertIsNotNone(progress(entry("ddddddddddd", 4, "New Song", 30), incomplete=True))
            sync_core.report(["New song.opus"], progress, today="2026-10-25")

        text = out.getvalue()
        self.assertIn("[2/9] Song: Live", text)
        self.assertIn("[3/9] New song", text)
        self.assertNotIn("[1/9] Song: Live  https", text.split("Skipped")[0])
        self.assertIn("Skipped 2 video(s) whose song is already in the folder", text)
        self.assertIn("  [1/9] Song: Live  https://www.youtube.com/watch?v=aaaaaaaaaaa\n"
                      '    same title and length as "Song ： Live (128kbit_AAC).m4a": both are "song live" '
                      "once the names are cleaned up, 0:31 vs 0:30", text)
        self.assertIn("  [4/9] New Song  https://www.youtube.com/watch?v=ddddddddddd", text)

    @unittest.skipUnless(shutil.which("ffmpeg"), "needs ffmpeg")
    def test_new_download_that_sounds_like_a_file(self):
        self.make_audio("Song.opus", 1, "libopus")
        self.make_audio("Other.opus", 2, "libopus")
        self.make_audio("Same song, other title.m4a", 1, "aac")
        # Without the deep scan's cache nothing is decoded.
        self.assertEqual(duplicates.sounds_like(["Same song, other title.m4a"]), [])
        quiet(duplicates.fingerprints, duplicates.load_tracks())

        found, _ = quiet(duplicates.sounds_like, ["Same song, other title.m4a"])
        self.assertEqual([(a, b) for a, b, _ in found], [("Same song, other title.m4a", "Song.opus")])
        self.assertIn("% of the audio fingerprint matches", found[0][2])
        self.assertEqual(quiet(duplicates.sounds_like, ["Other.opus"])[0], [])

        progress = sync_core.Progress()
        _, out = quiet(sync_core.report, ["Same song, other title.m4a"], progress, sounds_alike=found)
        self.assertIn("1 new file(s) sound the same as a file already in the folder", out)
        self.assertIn("  Same song, other title.m4a\n    sounds like Song.opus: ", out)

    @unittest.skipUnless(shutil.which("ffmpeg"), "needs ffmpeg")
    def test_cancel_moves_nothing(self):
        for name in ("A.opus", "A (2).opus"):
            self.make_audio(name, 1, "libopus")
        code, out = quiet(duplicates.run, False, ask=lambda _: "")
        self.assertIn('same title and length: both are "a"', out)
        self.assertEqual(code, 1)
        self.assertIn("Nothing was moved", out)
        self.assertEqual(self.files(config.OUTPUT_DIR), ["A (2).opus", "A.opus"])
        self.assertFalse(config.DUPLICATES_DIR.exists())


if __name__ == "__main__":
    unittest.main()
