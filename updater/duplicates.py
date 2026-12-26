r"""Find songs that are in the folder more than once and move the extra copies out.

Three ways a pair of files is recognised as the same song:
  1. same YouTube video: both carry the same video ID (files.json or the URL
     in their tags), e.g. an old "(128kbit_AAC)" copy and a new download
  2. same title and length: the names match once "(128kbit_AAC)", " (2)",
     case and the characters Windows doesn't allow in names are ignored, and
     the lengths are within LENGTH_TOLERANCE seconds
  3. same audio (deep scan, optional): the audio fingerprints match, which
     also finds the same recording uploaded under another title. Sped-up,
     pitched, live and remixed versions don't match.

Every group is listed with how it was found and which file is kept (best
format and quality first) before anything happens. Nothing is deleted: the
extra copies are moved to duplicates, with a log of what was moved and why.

Usage:
    python updater\duplicates.py           asks whether to do the deep scan
    python updater\duplicates.py --deep    with the deep scan
    python updater\duplicates.py --quick   without it
"""

import argparse
import base64
import datetime
import json
import os
import re
import shutil
import struct
import subprocess
import sys
import unicodedata
from collections import Counter, defaultdict
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass
from pathlib import Path

import config
import sync_core

LENGTH_TOLERANCE = 2.0  # seconds, for "same title and length"

# Deep scan. Chromaprint makes about 8 values per second of audio.
FINGERPRINT_SECONDS = 120
# Measured on a large music folder: the same upload in two formats differs by 0.02-0.05, the same
# song uploaded twice by 0.03-0.08, an instrumental or mashup of it by 0.12-0.20,
# unrelated audio by ~0.5.
MAX_BIT_ERROR = 0.10
MIN_OVERLAP = 80          # values, about 10 seconds
MIN_LENGTH_RATIO = 0.75   # a 3-minute song doesn't match the start of a 1-hour mix
COMMON_VALUE_LIMIT = 30   # fingerprint values found in more files than this (silence) are ignored

# Better first: lossless, Opus (what YouTube serves best), AAC, MP3.
FORMAT_RANK = {".flac": 5, ".wav": 4, ".opus": 3, ".m4a": 2, ".aac": 2, ".ogg": 2, ".mka": 2, ".mp3": 1}
# Quality tags your older downloads have in their names: "(128kbit_AAC)", "(160kbit_Opus)"...
_OLD_MARKER = re.compile(r"\s*\(\d+kbit_[a-z0-9]+\)", re.I)
# " (2)" from this program, " - Copy" / " - Copy (2)" from Windows; not " (1980)".
_COPY_SUFFIX = re.compile(r"(?:\s\(\d{1,2}\)|\s-\sCopy(?:\s\(\d{1,2}\))?)$", re.I)
# What Windows-safe renaming replaces (this program: -, yt-dlp: fullwidth forms,
# older tools: _ ¦ ;), so "A: B", "A- B", "A： B" and "A_ B" match.
_NAME_JUNK = re.compile(r"[-_:;/\\|¦?*\"<>⧸⧹]+")
_EDGE_PUNCT = re.compile(r"^[\s.\-]+|[\s.\-]+$")


@dataclass
class Track:
    name: str
    ext: str
    size: int
    mtime: float
    length: float      # seconds, 0 if unreadable
    kbps: int
    video_id: str = None
    in_file_map: bool = False


def norm_title(stem):
    """The name with the things that differ between copies of one song removed."""
    s = unicodedata.normalize("NFKC", stem).lower()   # "：" -> ":", fullwidth -> ASCII
    s = _COPY_SUFFIX.sub("", s.strip())
    s = _OLD_MARKER.sub("", s)
    s = _COPY_SUFFIX.sub("", s.strip())  # "Song (2) (128kbit_AAC) - Copy"
    s = _NAME_JUNK.sub(" ", s)
    s = re.sub(r"\s+", " ", s)
    return _EDGE_PUNCT.sub("", s)


def mmss(seconds):
    seconds = int(round(seconds))
    return f"{seconds // 60}:{seconds % 60:02d}"


def read_track(path, by_name):
    import mutagen

    stat = path.stat()
    length, kbps, video_id = 0.0, 0, None
    try:
        audio = mutagen.File(path)
    except Exception:
        audio = None
    if audio is not None:
        length = float(getattr(audio.info, "length", 0) or 0)
        kbps = int((getattr(audio.info, "bitrate", 0) or 0) / 1000)
        if not kbps and length:
            kbps = int(stat.st_size * 8 / length / 1000)
        if audio.tags is not None:
            import spotify_api

            text = audio.tags.pprint()
            sp_key = spotify_api.extract_track_key_from_text(text)
            if sp_key:
                video_id = sp_key
            else:
                match = sync_core._ID_IN_TAGS.search(text)
                video_id = match.group(1) if match else None
    mapped = by_name.get(path.name)
    return Track(path.name, path.suffix.lower(), stat.st_size, stat.st_mtime, length, kbps,
                 mapped or video_id, mapped is not None)


def load_tracks():
    by_name = {name: video_id for video_id, name in sync_core.load_file_map().items()}
    paths = sorted(p for p in config.OUTPUT_DIR.iterdir() if p.suffix.lower() in sync_core.AUDIO_EXTS)
    return [read_track(p, by_name) for p in paths]


# ---- fingerprints (deep scan) ----

def fingerprint(path):
    """Chromaprint of the first FINGERPRINT_SECONDS, as a tuple of 32-bit ints."""
    out = subprocess.run(
        ["ffmpeg", "-v", "error", "-t", str(FINGERPRINT_SECONDS), "-i", str(path), "-vn", "-ac", "1",
         "-f", "chromaprint", "-fp_format", "raw", "-"],
        capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW).stdout
    return struct.unpack(f"<{len(out) // 4}I", out[: len(out) // 4 * 4])


def fingerprints(tracks):
    """{index: fingerprint} for every track, from the cache where the file hasn't changed."""
    try:
        cache = json.loads(config.FINGERPRINT_FILE.read_text(encoding="utf-8"))
    except (FileNotFoundError, ValueError):
        cache = {}
    result, todo = {}, []
    for i, t in enumerate(tracks):
        entry = cache.get(t.name)
        if entry and entry["size"] == t.size and entry["mtime"] == t.mtime:
            raw = base64.b64decode(entry["fp"])
            result[i] = struct.unpack(f"<{len(raw) // 4}I", raw)
        else:
            todo.append(i)

    if todo:
        print(f"Fingerprinting {len(todo)} file(s) (cached for next time)...", flush=True)
        workers = min(8, os.cpu_count() or 4)
        with ThreadPoolExecutor(workers) as pool:
            paths = [config.OUTPUT_DIR / tracks[i].name for i in todo]
            for n, (i, fp) in enumerate(zip(todo, pool.map(fingerprint, paths)), 1):
                result[i] = fp
                if n % 200 == 0:
                    print(f"  {n}/{len(todo)}", flush=True)

    new_cache = {}
    for i, t in enumerate(tracks):
        raw = struct.pack(f"<{len(result[i])}I", *result[i])
        new_cache[t.name] = {"size": t.size, "mtime": t.mtime, "fp": base64.b64encode(raw).decode()}
    config.FINGERPRINT_FILE.write_text(json.dumps(new_cache), encoding="utf-8")
    return result


def bit_error(a, b, offset):
    """(share of differing bits, number of values compared) with b shifted by offset."""
    if offset < 0:
        a, b, offset = b, a, -offset
    n = min(len(a) - offset, len(b))
    if n <= 0:
        return 1.0, 0
    diff = sum((a[k + offset] ^ b[k]).bit_count() for k in range(n))
    return diff / (32 * n), n


def audio_matches(tracks, fps):
    """[(i, j, bit error, overlap in values)] for pairs whose audio matches."""
    index = defaultdict(list)
    for i, fp in fps.items():
        for pos, value in enumerate(fp):
            index[value].append((i, pos))

    votes = Counter()
    for entries in index.values():
        if len(entries) > 4 * COMMON_VALUE_LIMIT or len({i for i, _ in entries}) > COMMON_VALUE_LIMIT:
            continue
        for x in range(len(entries)):
            i, pi = entries[x]
            for j, pj in entries[x + 1:]:
                if i != j:
                    a, b, off = (i, j, pi - pj) if i < j else (j, i, pj - pi)
                    votes[(a, b, off)] += 1

    best = {}
    for (i, j, off), count in votes.items():
        if count >= 5 and count > best.get((i, j), (0, 0))[0]:
            best[(i, j)] = (count, off)

    found = []
    for (i, j), (_, off) in best.items():
        li, lj = tracks[i].length, tracks[j].length
        if li and lj and min(li, lj) / max(li, lj) < MIN_LENGTH_RATIO:
            continue
        err, overlap = bit_error(fps[i], fps[j], off)
        if overlap >= MIN_OVERLAP and err <= MAX_BIT_ERROR:
            found.append((i, j, err, overlap))
    return found


# ---- grouping ----

def find_links(tracks, deep=False):
    """{(i, j): [how it was found, ...]} for every pair recognised as the same song."""
    links = defaultdict(list)

    by_id = defaultdict(list)
    for i, t in enumerate(tracks):
        if t.video_id:
            by_id[t.video_id].append(i)
    for video_id, members in by_id.items():
        for j in members[1:]:
            links[(members[0], j)].append(
                f"same YouTube video: both files belong to {sync_core.watch_url(video_id)}")

    by_title = defaultdict(list)
    for i, t in enumerate(tracks):
        by_title[norm_title(Path(t.name).stem)].append(i)
    for title, members in by_title.items():
        for x, i in enumerate(members):
            for j in members[x + 1:]:
                li, lj = tracks[i].length, tracks[j].length
                if title and li and lj and abs(li - lj) <= LENGTH_TOLERANCE:
                    links[(i, j)].append(
                        f'same title and length: both are "{title}" once the names are cleaned up, '
                        f"{mmss(li)} vs {mmss(lj)}")

    if deep:
        for i, j, err, overlap in audio_matches(tracks, fingerprints(tracks)):
            links[(i, j)].append(
                f"same audio: {100 * (1 - err):.0f}% of the audio fingerprint matches "
                f"over {mmss(overlap / 8)}")
    return links


def groups_from(links):
    """Lists of track indexes that belong together, biggest first."""
    parent = {}

    def root(x):
        parent.setdefault(x, x)
        while parent[x] != x:
            parent[x] = parent[parent[x]]
            x = parent[x]
        return x

    for i, j in links:
        parent[root(i)] = root(j)
    members = defaultdict(list)
    for x in parent:
        members[root(x)].append(x)
    return sorted((sorted(g) for g in members.values()), key=lambda g: (-len(g), g[0]))


def rank(t):
    """Higher is better to keep."""
    stem = Path(t.name).stem
    return (FORMAT_RANK.get(t.ext, 0), not _OLD_MARKER.search(stem), t.kbps, t.in_file_map,
            not _COPY_SUFFIX.search(stem), t.length)


# How sure a group is, best first: (label, what it means).
CERTAIN, SAME_VIDEO, SAME_NAME, SAME_SOUND = 1, 2, 3, 4
LEVELS = {
    CERTAIN: ("certain", "at least two independent checks agree, e.g. the same video and the same "
                         "title and length, or the audio matches as well"),
    SAME_VIDEO: ("same video only", "both came from one YouTube video, but nothing else agrees: the "
                                    "uploader may have swapped in another edit (a remaster, a shorter cut) "
                                    "between the two downloads"),
    SAME_NAME: ("same name only", "same title and length, not checked any other way: two different songs "
                                  "with a common title (\"Intro\", \"Theme\") and the same length match too; "
                                  "a deep scan confirms or rules it out"),
    SAME_SOUND: ("same sound only", "only the audio matches: a parody or cover over the same backing "
                                    "track matches too. Listen before you remove"),
}


@dataclass
class Group:
    members: list       # track indexes
    keep: int           # track index
    reasons: list       # (i, j, how)
    skip: bool = False
    level: int = CERTAIN


def pair_level(hows):
    kinds = {how.split(":")[0] for how in hows}
    if len(kinds) > 1:
        return CERTAIN
    return {"same YouTube video": SAME_VIDEO, "same title and length": SAME_NAME}.get(kinds.pop(), SAME_SOUND)


def group_level(members, links):
    """The best level whose links alone still join every file of the group."""
    inside = {pair: hows for pair, hows in links.items() if pair[0] in members}
    for level in (CERTAIN, SAME_VIDEO, SAME_NAME):
        strong = {pair: hows for pair, hows in inside.items() if pair_level(hows) <= level}
        if len(groups_from(strong)) == 1 and len(groups_from(strong)[0]) == len(members):
            return level
    return SAME_SOUND


def build_groups(tracks, links):
    """Groups sorted by how sure they are (LEVELS), then by size."""
    result = []
    for members in groups_from(links):
        keep = max(members, key=lambda i: rank(tracks[i]))
        reasons = [(i, j, how) for (i, j), hows in sorted(links.items()) if i in members for how in hows]
        result.append(Group(members, keep, reasons, level=group_level(set(members), links)))
    return sorted(result, key=lambda g: (g.level, -len(g.members), g.members[0]))


def orphaned(tracks, groups, tracked):
    """{track index: video id} for removed files that are the last file of a tracked video."""
    removed = {i for g in groups if not g.skip for i in g.members if i != g.keep}
    left = {t.video_id for i, t in enumerate(tracks) if i not in removed and t.video_id}
    return {i: tracks[i].video_id for i in removed
            if tracks[i].video_id and tracks[i].video_id not in left and tracks[i].video_id in tracked}


def describe(tracks, groups, tracked, only=None):
    """The review listing: every group under its certainty heading, or just the group `only`."""
    lost = orphaned(tracks, groups, tracked)
    lines = []
    level = None
    for n, g in enumerate(groups, 1):
        if only is not None and g is not only:
            continue
        numbers = {i: k for k, i in enumerate(g.members, 1)}
        if g.level != level and only is None:
            level = g.level
            label, meaning = LEVELS[level]
            count = sum(1 for x in groups if x.level == level)
            lines += ["", "=" * 78, f"{label.upper()}  ({count} group(s)): {meaning}.", "=" * 78]
        lines.append("")
        lines.append(f"Group {n}: {len(g.members)} files   [{LEVELS[g.level][0]}]"
                     + ("   [SKIPPED]" if g.skip else ""))
        lines.append("  How it was found:")
        for i, j, how in g.reasons:
            pair = f"files {numbers[i]} and {numbers[j]}: " if len(g.members) > 2 else ""
            lines.append(f"    - {pair}{how}")
        for i in g.members:
            t = tracks[i]
            action = "keep  " if i == g.keep or g.skip else "remove"
            lines.append(f"  {action} {numbers[i]}  {t.name}   ({t.ext[1:]}, {mmss(t.length)}, {t.kbps} kbps)")
            if i in lost and not g.skip:
                lines.append(f"           ! the last file of {sync_core.watch_url(lost[i])}; "
                             "the next --prune removes that video from the playlist")
    return lines


# ---- while downloading ----

class DownloadGuard:
    """Tells the downloader which new playlist videos are already in the folder under another link.

    Rule 2 (same title and length) needs only what the playlist page already
    says, so those videos are skipped before anything is downloaded. pt2 is
    read the first time a video gets this far, so a run with nothing new
    costs nothing.
    """

    def __init__(self):
        self.index = None     # cleaned-up title -> [(file name, length)]
        self.removed_ids = {}     # video id of a removed copy -> its entry in REMOVED_FILE
        self.removed_names = {}   # cleaned-up title of a removed copy -> [entry]

    def _add(self, name, length):
        self.index.setdefault(norm_title(Path(name).stem), []).append((name, length))

    def _load(self):
        self.index = {}
        for t in load_tracks():
            self._add(t.name, t.length)
        present = {name for names in self.index.values() for name, _ in names}
        # A removed copy only stands for its kept file while that file is there.
        for entry in load_removed():
            if entry["kept"] not in present:
                continue
            if entry.get("video_id"):
                self.removed_ids[entry["video_id"]] = entry
            self.removed_names.setdefault(norm_title(Path(entry["name"]).stem), []).append(entry)

    def same_as(self, title, duration, video_id=None):
        """(file name, how it was found) if pt2 has this song already, else None."""
        if self.index is None:
            if not (title and duration) and video_id not in {e.get("video_id") for e in load_removed()}:
                return None   # nothing to compare: don't read pt2 for it
            self._load()
        entry = self.removed_ids.get(video_id)
        if entry:
            return entry["kept"], (f'this video was "{entry["name"]}", removed on {entry["date"]} '
                                   f'as a duplicate of "{entry["kept"]}"')
        if not title or not duration:
            return None
        # The name yt-dlp would save it under, so it is cleaned up like the files.
        key = norm_title(sync_core.safe_filename(title))
        for name, length in self.index.get(key, ()):
            if length and abs(length - duration) <= LENGTH_TOLERANCE:
                return name, (f'same title and length as "{name}": both are "{key}" once the names are '
                              f"cleaned up, {mmss(duration)} vs {mmss(length)}")
        for entry in self.removed_names.get(key, ()):
            if entry["length"] and abs(entry["length"] - duration) <= LENGTH_TOLERANCE:
                return entry["kept"], (f'same title and length as "{entry["name"]}", removed on {entry["date"]} '
                                       f'as a duplicate of "{entry["kept"]}"')
        return None

    def downloaded(self, name):
        """A file this run added, so a second copy later in the playlist is caught too."""
        if self.index is not None:
            self._add(name, read_track(config.OUTPUT_DIR / name, {}).length)


def sounds_like(new_names):
    """[(new file, file already in the folder, how)] for downloads whose audio matches another file.

    Rule 3, after the download (it needs the audio). Only runs once the deep
    scan has made the fingerprint cache, so only the new files are decoded.
    """
    if not new_names or not config.FINGERPRINT_FILE.exists():
        return []
    tracks = load_tracks()
    new = {i for i, t in enumerate(tracks) if t.name in set(new_names)}
    found = []
    for i, j, err, overlap in audio_matches(tracks, fingerprints(tracks)):
        if i in new or j in new:
            a, b = (i, j) if i in new else (j, i)
            found.append((tracks[a].name, tracks[b].name,
                          f"{100 * (1 - err):.0f}% of the audio fingerprint matches over {mmss(overlap / 8)}"))
    return found


# ---- moving ----

def load_removed():
    try:
        entries = json.loads(config.REMOVED_FILE.read_text(encoding="utf-8"))
    except (FileNotFoundError, ValueError):
        return []
    if not isinstance(entries, list):
        return []
    return [e for e in entries if isinstance(e, dict) and e.get("name") and e.get("kept")]


def remember_removed(pairs, video_ids=None):
    """Record removed copies, so the downloader doesn't fetch them again.

    pairs: [(removed Track, kept Track)]. video_ids: {removed name: video id}
    for copies whose video was found another way (its own tag wins).
    """
    entries = load_removed()
    today = datetime.date.today().isoformat()
    for removed, kept in pairs:
        entries.append({"name": removed.name, "length": round(removed.length, 1),
                        "video_id": removed.video_id or (video_ids or {}).get(removed.name),
                        "kept": kept.name, "date": today})
    config.REMOVED_FILE.write_text(json.dumps(entries, indent=1, ensure_ascii=False), encoding="utf-8")


def move_out(tracks, groups):
    """Move every file marked remove to DUPLICATES_DIR. Returns the log path."""
    config.DUPLICATES_DIR.mkdir(parents=True, exist_ok=True)
    stamp = datetime.datetime.now().strftime("%Y-%m-%d_%H%M%S")
    log = config.DUPLICATES_DIR / f"moved_{stamp}.txt"
    file_map = sync_core.load_file_map()
    lines = [f"Moved from {config.OUTPUT_DIR} on {stamp}. Move a file back to undo."]
    moved = 0
    pairs = []
    for n, g in enumerate(groups, 1):
        if g.skip:
            continue
        kept = tracks[g.keep]
        lines.append("")
        lines.append(f"Group {n} ({LEVELS[g.level][0]}): kept {kept.name}")
        lines += [f"  found by: {how}" for _, _, how in g.reasons]
        for i in g.members:
            if i == g.keep:
                continue
            t = tracks[i]
            target = config.DUPLICATES_DIR / t.name
            k = 2
            while target.exists():
                target = config.DUPLICATES_DIR / f"{Path(t.name).stem} ({k}){t.ext}"
                k += 1
            shutil.move(str(config.OUTPUT_DIR / t.name), str(target))
            moved += 1
            pairs.append((t, kept))
            lines.append(f"  moved {t.name} -> {target.name}")
            # files.json follows the download to the copy that stays.
            if t.video_id and file_map.get(t.video_id) == t.name and kept.video_id == t.video_id:
                file_map[t.video_id] = kept.name
    sync_core.save_file_map(file_map)
    remember_removed(pairs)
    log.write_text("\n".join(lines) + "\n", encoding="utf-8")
    print(f"\nMoved {moved} file(s) to {config.DUPLICATES_DIR}. What was moved and why: {log.name}")
    return log


HELP = """
Type REMOVE to move every file marked "remove" to duplicates.
  skip 3 7     leave groups 3 and 7 alone
  keep 3 2     in group 3, keep file 2 instead
  list         show the groups again
Press Enter to cancel."""


def review(tracks, groups, tracked, ask=input):
    """Show the groups and let the user adjust them. Returns True to go ahead."""
    print("\n".join(describe(tracks, groups, tracked)))
    while True:
        active = [g for g in groups if not g.skip]
        removing = sum(len(g.members) - 1 for g in active)
        counts = ", ".join(f"{sum(1 for g in active if g.level == level)} {label}"
                           for level, (label, _) in LEVELS.items() if any(g.level == level for g in active))
        print(f"\n{len(active)} group(s), {removing} file(s) to move out." + (f" ({counts})" if counts else "")
              + HELP)
        words = ask("> ").strip().split()
        if not words:
            return False
        cmd, args = words[0].lower(), words[1:]
        if words == ["REMOVE"]:
            return True
        try:
            if cmd == "skip" and args:
                for a in args:
                    groups[int(a) - 1].skip = True
                continue
            if cmd == "keep" and len(args) == 2:
                g = groups[int(args[0]) - 1]
                g.keep = g.members[int(args[1]) - 1]
                g.skip = False
                print("\n".join(describe(tracks, groups, tracked, only=g)))
                continue
        except (ValueError, IndexError):
            print("No such group or file.")
            continue
        if cmd == "list":
            print("\n".join(describe(tracks, groups, tracked)))
            continue
        print("Not understood.")


def run(deep, ask=input):
    tracks = load_tracks()
    print(f"Reading {len(tracks)} audio files in {config.OUTPUT_DIR}...")
    groups = build_groups(tracks, find_links(tracks, deep))
    if not groups:
        print("No duplicates found.")
        return 0
    tracked = set(sync_core.load_tracked() or ())
    if not review(tracks, groups, tracked, ask):
        print("Cancelled. Nothing was moved.")
        return 1
    if not any(not g.skip for g in groups):
        print("Every group is skipped. Nothing was moved.")
        return 0
    move_out(tracks, groups)
    return 0


def main():
    import playlists

    parser = argparse.ArgumentParser(description="Find duplicate songs in a playlist folder.")
    parser.add_argument("--playlist", metavar="NAME", help="playlist name or number")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--deep", action="store_true", help="also compare the audio itself")
    mode.add_argument("--quick", action="store_true", help="only video IDs, titles and lengths")
    args = parser.parse_args()

    try:
        entry = playlists.choose_playlist(args.playlist, action="scan for duplicates")
    except ValueError as err:
        print(err)
        return 1
    if entry is None:
        return 0

    deep = args.deep
    if not args.deep and not args.quick:
        print(f"Find duplicate songs in {entry.name} ({entry.folder})")
        print("---------------------------")
        print("A quick scan matches files of the same YouTube video and files with the same")
        print("title and length. A deep scan also compares the audio itself, which finds the")
        print("same song under other titles; the first one takes a minute or two.")
        deep = input("Deep scan? (y/N): ").strip().lower() == "y"
    try:
        with sync_core.sync_lock():
            with playlists.activate(entry):
                return run(deep)
    except sync_core.SyncBusy:
        print("A download is running (the logon checker?). Try again when it finishes.")
        return 1


if __name__ == "__main__":
    sys.exit(main())
