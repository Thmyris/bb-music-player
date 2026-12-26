"""Shared sync logic: download every playlist video that has never been downloaded.

Used by download_playlist.py (in a terminal) and logon_check.pyw (hidden,
logs to a file). Both print one line per video and an error report at the end.
"""

import datetime
import json
import msvcrt
import re
import sys
from contextlib import contextmanager
from pathlib import Path
from urllib.parse import parse_qs, urlparse

import yt_dlp
from yt_dlp.postprocessor import PostProcessor

import config
import recycle
import replaygain
import signin

# Extensions of a finished file. A leftover .webm/.part means an earlier run
# was interrupted; that video is not in the archive yet, so it is downloaded
# again.
AUDIO_EXTS = {".opus", ".m4a", ".mp3", ".ogg", ".aac", ".flac", ".wav", ".mka"}

# A YouTube video URL inside a file's tags (FFmpegMetadata writes the watch URL).
_ID_IN_TAGS = re.compile(r"(?:watch\?v=|youtu\.be/|/shorts/)([A-Za-z0-9_-]{11})")

# One or more short extensions: "opus", "opus.part", "temp.opus".
_EXTS_ONLY = re.compile(r"^(?:[a-z0-9]{1,5}\.)*[a-z0-9]{1,5}$")


class SyncBusy(Exception):
    """Another sync (manual run or logon checker) holds the lock."""


_ANSI = re.compile(r"\x1b\[[0-9;]*m")
# "ERROR: [youtube] dQw4w9WgXcQ: Sign in to confirm your age..."
_ERROR_PREFIX = re.compile(r"^ERROR:\s*(?:\[[^\]]+\]\s*)?(?:([A-Za-z0-9_-]{11}):\s*)?")
# yt-dlp's advice about its own command-line flags; it means nothing here.
_CLI_ADVICE = re.compile(r"\s*(?:Use --|See {1,2}https?://|Also see |Please report this issue).*", re.S)

# What a reason means for this program, for the end-of-run summary.
REASON_NOTES = {
    "Sign in to confirm your age": "age-restricted; YouTube only serves it to a signed-in adult account",
    "Private video": "the uploader made it private",
    "This video is not available": "removed by the uploader, or blocked in your country",
    "members-only": "only for channel members",
    "Sign in to confirm you're not a bot": "YouTube rate-limited this IP; try again later",
}


# Errors that won't go away by retrying: the video is gone, removed (ToS or
# copyright), or private. Age restriction, bot checks and network errors are
# not in here; those are retried.
PERMANENT_ERRORS = ("Video unavailable", "Private video", "This video has been removed")

# Playlist titles YouTube substitutes when a video is deleted, copyright-removed, or private.
_BROKEN_TITLES = {None, "", "[Deleted video]", "[Private video]"}


def load_dead():
    try:
        return json.loads(config.DEAD_FILE.read_text(encoding="utf-8"))
    except FileNotFoundError:
        return {}


def save_dead(dead):
    text = json.dumps(dead, indent=1, ensure_ascii=False, sort_keys=True)
    config.DEAD_FILE.write_text(text, encoding="utf-8")


def load_parent_notes():
    try:
        return json.loads(config.PARENT_NOTES_FILE.read_text(encoding="utf-8"))
    except FileNotFoundError:
        return {}


def save_parent_notes(notes):
    text = json.dumps(notes, indent=1, ensure_ascii=False, sort_keys=True)
    config.PARENT_NOTES_FILE.write_text(text, encoding="utf-8")


def is_never_delete_video(video_id, notes=None):
    """True when `video_id` was marked never-to-delete due to an outside YouTube removal/block."""
    notes = load_parent_notes() if notes is None else notes
    entry = notes.get(video_id)
    return bool(entry and entry.get("never_delete", True))


def never_delete_filenames(notes=None):
    """Set of local filenames protected from automatic deletion."""
    notes = load_parent_notes() if notes is None else notes
    protected = set()
    for entry in notes.values():
        if not isinstance(entry, dict) or not entry.get("never_delete", True):
            continue
        if entry.get("file"):
            protected.add(entry["file"])
        for fname in entry.get("files") or ():
            if fname:
                protected.add(fname)
    return protected


_TRANSIENT_PROBE_KEYWORDS = (
    "timed out",
    "timeout",
    "getaddrinfo",
    "connection",
    "network",
    "unable to download webpage",
    "http error 429",
    "http error 5",
    "not a bot",
    "try again later",
    "could not copy",
    "cookie",
    "ip is likely being blocked",
    "incomplete data",
    "failed to extract any player response",
)

_AGE_GATE_KEYWORDS = (
    "sign in to confirm your age",
    "inappropriate for some users",
    "age-restricted",
    "age_verification_required",
    "age_check_required",
)

_TAB_TRUNCATION_WARNINGS = (
    "incomplete data",
    "incomplete yt initial data",
    "giving up after",
    "unable to download",
    "http error",
    "timed out",
    "failed to resolve",
    "does not exist",
    "youtube said: error",
)


def _probe_video_once(video_id, cookie_opt=None):
    errors = []

    class _Capture:
        def debug(self, msg):
            pass

        info = warning = debug

        def error(self, msg):
            _, reason = clean_error(msg)
            errors.append(reason)

    opts = {
        "quiet": True,
        "no_warnings": True,
        "skip_download": True,
        "noplaylist": True,
        "ignoreerrors": True,
        "extract_flat": False,
        "logger": _Capture(),
    }
    if cookie_opt is not None:
        opts["cookiesfrombrowser"] = cookie_opt
    try:
        with yt_dlp.YoutubeDL(opts) as ydl:
            # process=False checks playabilityStatus directly without running
            # format selection (so format quirks never cause false negatives).
            info = ydl.extract_info(watch_url(video_id), download=False, process=False)
    except Exception as exc:
        return None, [str(exc)]
    return info, errors


def _is_valid_video_info(info, video_id):
    return (
        isinstance(info, dict)
        and info.get("_type", "video") == "video"
        and info.get("id") == video_id
        and info.get("title") not in _BROKEN_TITLES
    )


def check_video_status(video_id):
    """Check whether a YouTube video still exists on YouTube or was lost for an outside reason.

    Returns one of:
      - ("exists", title_or_note): the original video still exists on YouTube
        (meaning its absence from the playlist was a user removal).
      - ("unavailable", reason): the video was removed/deleted/terminated/blocked
        or made private on YouTube (outside reason -> keep local file forever).
      - ("unknown", reason): transient network/rate-limit/bot-check/cookie-lock
        error -> do nothing on this run and retry on a future sync.
    """
    info, errors = _probe_video_once(video_id)
    if _is_valid_video_info(info, video_id) and not errors:
        return "exists", info.get("title") or video_id

    reason = errors[-1] if errors else ""
    low = reason.lower()

    # YouTube only returns an age-gate message for active, existing videos.
    if any(k in low for k in _AGE_GATE_KEYWORDS):
        return "exists", reason

    # If private, check with the user's signed-in browser session in case it is their own private upload.
    if reason.startswith("Private video"):
        choice = signin.load()
        if choice:
            info2, errors2 = _probe_video_once(video_id, cookie_opt=signin.cookie_option(choice))
            if _is_valid_video_info(info2, video_id) and not errors2:
                return "exists", info2.get("title") or video_id
            reason2 = errors2[-1] if errors2 else ""
            low2 = reason2.lower()
            if any(k in low2 for k in _TRANSIENT_PROBE_KEYWORDS):
                return "unknown", reason2 or "browser cookies locked while checking private video"

    # Transient network, cookie-lock, HTTP 429/5xx, or anti-bot rate-limit errors: inconclusive.
    if any(k in low for k in _TRANSIENT_PROBE_KEYWORDS):
        return "unknown", reason or "transient network error"

    if (
        reason.startswith(PERMANENT_ERRORS)
        or "members-only" in low
        or "join this channel" in low
        or "copyright" in low
        or "blocked it" in low
        or "not available in your country" in low
        or "closed their youtube account" in low
        or "account associated with this video has been terminated" in low
        or "live stream recording is not available" in low
    ):
        return "unavailable", reason

    if info is None and not errors:
        return "unavailable", "Video unavailable"

    return "unknown", reason or "inconclusive video check"


def fetch_parent_reason(video_id):
    """Ask YouTube once why a video is unavailable.

    Returns the short error reason string if unavailable, or None if the video
    is actually available or couldn't be checked due to a network error.
    """
    status, detail = check_video_status(video_id)
    return detail if status == "unavailable" else None


def note_broken_parent_links(broken_entries, file_map=None, today=None, fetch_reason=None, tracked=None):
    """Record already-downloaded videos whose YouTube parent link became unavailable.

    Local files are never deleted and are permanently marked `never_delete: True`.
    Each newly broken parent link is probed once for the exact YouTube reason
    (e.g. copyright/ToS/account deletion/private) and saved in
    parent_link_notes.json. Returns {video_id: note} for newly noted entries.
    """
    if not broken_entries:
        return {}
    file_map = load_file_map() if file_map is None else file_map
    tracked = (load_tracked() or {}) if tracked is None else tracked
    notes = load_parent_notes()
    today = today or datetime.date.today().isoformat()
    probe = fetch_parent_reason if fetch_reason is None else fetch_reason
    added = {}
    migrated = False
    for existing in notes.values():
        if isinstance(existing, dict) and "never_delete" not in existing:
            existing["never_delete"] = True
            migrated = True
    for video_id, placeholder in broken_entries.items():
        if video_id in notes:
            continue
        fname = file_map.get(video_id)
        if not fname:
            t_files = tracked.get(video_id) or []
            fname = t_files[0] if t_files else None
        if not fname:
            continue
        reason = probe(video_id)
        if not reason:
            continue
        note = {
            "file": fname,
            "never_delete": True,
            "noted": today,
            "reason": reason,
            "url": watch_url(video_id),
        }
        notes[video_id] = note
        added[video_id] = note
    if added or migrated:
        save_parent_notes(notes)
    return added


def clean_error(message):
    """Split a yt-dlp error line into (video id or None, short reason)."""
    message = _ANSI.sub("", message).strip()
    m = _ERROR_PREFIX.match(message)
    video_id = m.group(1)
    reason = message[m.end():]
    reason = _CLI_ADVICE.sub("", reason).strip()
    return video_id, reason or message


class Progress:
    """Prints one line per video yt-dlp starts on, and collects every error.

    Plugged into yt-dlp twice: as its logger (all its own output arrives here
    and is dropped, except errors) and as its match_filter (called for each
    playlist entry that is not in the download archive, just before yt-dlp
    starts on it).
    """

    def __init__(self, dead=None, guard=None, just_pruned=None):
        self.videos = {}      # id -> (playlist position, total, title)
        self.current = None   # id of the video being processed
        self.errors = []      # (id or None, reason)
        self.dead = dead or {}  # load_dead(): skipped without a line
        self.skipped_dead = set()
        self.just_pruned = set(just_pruned or ())  # pruned moments ago; don't re-download on CDN lag
        self.guard = guard      # duplicates.DownloadGuard: skips songs pt2 already has
        self.duplicates = {}    # id -> (position, total, title, how it was found)
        self.signed_in = None   # browser label when downloading with a YouTube login
        self.playlist_incomplete = False  # True if [youtube:tab] warned of a failed continuation page

    # match_filter. yt-dlp calls it up to three times per video: a silent
    # pre-check without the playlist position, the per-entry check that comes
    # right before "Downloading item X of N", and again once the video page is
    # read. Only the first call with a position prints. Returning a string
    # makes yt-dlp skip the video.
    def __call__(self, info, incomplete=False):
        video_id = info.get("id")
        if video_id in self.just_pruned:
            return "just pruned from playlist"
        if video_id in self.dead:
            if info.get("playlist_index"):
                self.skipped_dead.add(video_id)
            return "permanently unavailable (dead.json)"
        if self.guard and video_id:
            found = self.guard.same_as(info.get("title"), info.get("duration"), video_id)
            if found:
                if info.get("playlist_index"):
                    total = info.get("playlist_count") or info.get("n_entries")
                    self.duplicates[video_id] = (info["playlist_index"], total, info.get("title"), found[1])
                return f"already in the folder as {found[0]}"
        if incomplete and video_id and info.get("playlist_index") and video_id != self.current:
            pos = info["playlist_index"]
            # n_entries is only the number of requested items (--playlist-items).
            total = info.get("playlist_count") or info.get("n_entries")
            title = info.get("title") or video_id
            self.videos[video_id] = (pos, total, title)
            self.current = video_id
            print(f"[{pos}/{total}] {title}  {watch_url(video_id)}", flush=True)
        return None

    # logger
    def debug(self, msg):
        pass

    info = debug

    def warning(self, msg):
        low = _ANSI.sub("", msg).lower()
        if "[youtube:tab]" in low and any(w in low for w in _TAB_TRUNCATION_WARNINGS):
            self.playlist_incomplete = True

    def error(self, msg):
        video_id, reason = clean_error(msg)
        if video_id is None and msg.lstrip().startswith("ERROR:"):
            # Download and post-processing errors don't name the video.
            video_id = self.current
        self.errors.append((video_id, reason))

    def new_dead(self, today):
        """{id: entry} for the videos that failed this run with a permanent error."""
        found = {}
        for video_id, reason in self.errors:
            if video_id and reason.startswith(PERMANENT_ERRORS):
                title = self.videos.get(video_id, (None, None, video_id))[2]
                found[video_id] = {"title": title, "reason": reason, "since": today}
        return found

    def summary(self):
        """The error report printed at the end of a run, or "" if nothing failed."""
        if not self.errors:
            return ""
        # "Video unavailable. <cause>" -> group "Video unavailable", sub-group <cause>.
        groups = {}
        for video_id, reason in self.errors:
            head, _, detail = reason.partition(". ")
            ids = groups.setdefault(head, {}).setdefault(reason, [])
            if video_id not in ids:
                ids.append(video_id)

        def count(subgroups):
            return len({v for ids in subgroups.values() for v in ids})

        def entries(reason, ids, indent):
            note = next((n for key, n in REASON_NOTES.items() if key.lower() in reason.lower()), None)
            out = [f"{indent}why: {note}"] if note else []
            for video_id in ids:
                if video_id is not None:
                    pos, total, title = self.videos.get(video_id, ("?", "?", video_id))
                    out.append(f"{indent}[{pos}/{total}] {title}  {watch_url(video_id)}")
            return out

        failed = {v for v, _ in self.errors if v}
        lines = [f"{len(failed)} video(s) failed:"]
        for head, subgroups in sorted(groups.items(), key=lambda g: -count(g[1])):
            lines.append("")
            if len(subgroups) == 1:
                [(reason, ids)] = subgroups.items()
                lines.append(f"{reason}  ({len(ids)})")
                lines += entries(reason, ids, "  ")
                continue
            lines.append(f"{head}  ({count(subgroups)})")
            for reason, ids in sorted(subgroups.items(), key=lambda s: -len(s[1])):
                lines.append(f"  {reason.partition('. ')[2] or reason}  ({len(ids)})")
                lines += entries(reason, ids, "    ")
        return "\n".join(lines)


def watch_url(video_id):
    if isinstance(video_id, str) and video_id.startswith("sp:"):
        return f"https://open.spotify.com/track/{video_id[3:]}"
    return f"https://www.youtube.com/watch?v={video_id}"


def playlist_url():
    if not config.PLAYLIST_URL:
        sys.exit("No playlist URL configured. Add a YouTube or Spotify playlist in Updater first.")
    return config.PLAYLIST_URL


def playlist_id(provider=None):
    url = playlist_url()
    if provider == "spotify" or "open.spotify.com" in url or url.startswith("spotify:playlist:"):
        import spotify_api

        sp_id = spotify_api.parse_playlist_id(url)
        if not sp_id:
            sys.exit(f"Invalid Spotify playlist URL: {url}")
        return sp_id
    ids = parse_qs(urlparse(url).query).get("list")
    if not ids:
        sys.exit(f"Playlist URL has no list=... part: {url}")
    return ids[0]


def load_file_map():
    try:
        return json.loads(config.FILE_MAP_FILE.read_text(encoding="utf-8"))
    except FileNotFoundError:
        return {}


def save_file_map(file_map):
    text = json.dumps(file_map, indent=1, ensure_ascii=False, sort_keys=True)
    config.FILE_MAP_FILE.write_text(text, encoding="utf-8")


def tagged_id(path):
    """The YouTube video ID or Spotify track key (`sp:<id>`) found in a file's tags, or None."""
    import mutagen
    import spotify_api

    try:
        audio = mutagen.File(path)
    except Exception:
        return None
    if audio is None or audio.tags is None:
        return None
    text = audio.tags.pprint()
    sp_key = spotify_api.extract_track_key_from_text(text)
    if sp_key:
        return sp_key
    match = _ID_IN_TAGS.search(text)
    return match.group(1) if match else None


def write_spotify_tags(path, track):
    """Write Spotify title/artist/album/date/cover/track URL tags into a downloaded audio file."""
    try:
        import urllib.request
        import mutagen
        from mutagen.id3 import APIC, COMM, ID3, ID3NoHeaderError, TALB, TDRC, TIT2, TPE1
        from mutagen.mp4 import MP4, MP4Cover

        sp_url = f"https://open.spotify.com/track/{track['raw_id']}"
        audio = mutagen.File(str(path))
        if audio is None:
            return
        cover_bytes = None
        cover_url = track.get("cover_url") or ""
        if cover_url:
            try:
                with urllib.request.urlopen(cover_url, timeout=15) as resp:
                    cover_bytes = resp.read()
            except Exception:
                cover_bytes = None
        is_png = cover_url.lower().endswith(".png")
        if isinstance(audio, MP4):
            audio["\xa9nam"] = [track.get("title", "")]
            if track.get("artist"):
                audio["\xa9ART"] = [track["artist"]]
            if track.get("album"):
                audio["\xa9alb"] = [track["album"]]
            if track.get("date"):
                audio["\xa9day"] = [track["date"][:10]]
            audio["\xa9cmt"] = [sp_url]
            if cover_bytes:
                fmt = MP4Cover.FORMAT_PNG if is_png else MP4Cover.FORMAT_JPEG
                audio["covr"] = [MP4Cover(cover_bytes, imageformat=fmt)]
            audio.save()
        elif Path(path).suffix.lower() == ".mp3":
            try:
                tags = ID3(str(path))
            except ID3NoHeaderError:
                tags = ID3()
            tags.add(TIT2(encoding=3, text=track.get("title", "")))
            if track.get("artist"):
                tags.add(TPE1(encoding=3, text=track["artist"]))
            if track.get("album"):
                tags.add(TALB(encoding=3, text=track["album"]))
            if track.get("date"):
                tags.add(TDRC(encoding=3, text=track["date"][:10]))
            tags.add(COMM(encoding=3, lang="eng", desc="", text=sp_url))
            if cover_bytes:
                mime = "image/png" if is_png else "image/jpeg"
                tags.add(APIC(encoding=3, mime=mime, type=3, desc="Cover", data=cover_bytes))
            tags.save(str(path))
        else:
            if audio.tags is None:
                try:
                    audio.add_tags()
                except Exception:
                    pass
            if audio.tags is not None:
                audio.tags["title"] = [track.get("title", "")]
                if track.get("artist"):
                    audio.tags["artist"] = [track["artist"]]
                if track.get("album"):
                    audio.tags["album"] = [track["album"]]
                if track.get("date"):
                    audio.tags["date"] = [track["date"][:10]]
                audio.tags["comment"] = [sp_url]
                audio.tags["purl"] = [sp_url]
                audio.save()
    except Exception:
        pass


def local_ids(deep=False):
    """Video IDs that still have an audio file in OUTPUT_DIR.

    Uses files.json (case-insensitively, matching Windows filesystems). With
    deep=True, also reads the tags of every audio file, so files you renamed by
    hand still count (slower; used by --prune).
    """
    if not config.OUTPUT_DIR.is_dir():
        return set()
    files = [p for p in config.OUTPUT_DIR.iterdir() if p.is_file() and p.suffix.lower() in AUDIO_EXTS]
    names_lower = {p.name.lower() for p in files}
    ids = {video_id for video_id, name in load_file_map().items() if name.lower() in names_lower}
    if deep:
        for p in files:
            video_id = tagged_id(p)
            if video_id:
                ids.add(video_id)
    return ids


def scan_folder():
    """{video id: [filenames]} for every audio file in OUTPUT_DIR whose video is known.

    A file's video comes from files.json (matched case-insensitively), or from
    the URL in its tags (so a file you renamed by hand still counts). One file
    can stand for several videos (files.json names it for each, e.g. a removed
    duplicate's video or a better upload that replaced the old one). Reads every
    file's tags when not in files.json, so it takes a few seconds on a big folder.
    """
    found = {}
    if not config.OUTPUT_DIR.is_dir():
        return found
    by_name_lower = {}
    for video_id, name in load_file_map().items():
        by_name_lower.setdefault(name.lower(), []).append(video_id)
    for path in sorted(config.OUTPUT_DIR.iterdir()):
        if not path.is_file() or path.suffix.lower() not in AUDIO_EXTS:
            continue
        video_ids = by_name_lower.get(path.name.lower()) or [tagged_id(path)]
        for video_id in filter(None, video_ids):
            found.setdefault(video_id, []).append(path.name)
    return found


def _load_tracked_doc():
    try:
        data = json.loads(config.TRACKED_FILE.read_text(encoding="utf-8"))
        return data if isinstance(data, dict) else {}
    except (FileNotFoundError, ValueError):
        return None


def load_tracked():
    """{video id: [filenames]} from tracked.json, or None if tracking hasn't started."""
    doc = _load_tracked_doc()
    if not doc or "videos" not in doc:
        return None
    return doc["videos"]


def save_tracked(videos):
    doc = _load_tracked_doc() or {}
    since = doc.get("since") or datetime.date.today().isoformat()
    payload = {"since": since, "videos": videos}
    if "playlist_since" in doc:
        payload["playlist_since"] = doc["playlist_since"]
    if "playlist_videos" in doc:
        payload["playlist_videos"] = sorted(set(doc["playlist_videos"]))
    text = json.dumps(payload, indent=1, ensure_ascii=False, sort_keys=True)
    config.TRACKED_FILE.write_text(text, encoding="utf-8")


def load_playlist_tracked():
    """Set of video IDs seen in the online playlist for 2-way sync, or None if unseeded."""
    doc = _load_tracked_doc()
    if not doc or "playlist_videos" not in doc:
        return None
    raw = doc.get("playlist_videos")
    return set(raw) if isinstance(raw, list) else None


def save_playlist_tracked(video_ids, today=None):
    """Persist the set of online-playlist video IDs tracked for remote->local deletion sync."""
    doc = _load_tracked_doc() or {}
    today = today or datetime.date.today().isoformat()
    payload = {
        "since": doc.get("since") or today,
        "videos": doc.get("videos") if isinstance(doc.get("videos"), dict) else {},
        "playlist_since": doc.get("playlist_since") or today,
        "playlist_videos": sorted(set(video_ids)),
    }
    text = json.dumps(payload, indent=1, ensure_ascii=False, sort_keys=True)
    config.TRACKED_FILE.write_text(text, encoding="utf-8")


def remove_playlist_tracked(ids):
    """Drop `ids` from `playlist_videos` in tracked.json if 2-way playlist tracking is active."""
    ids = set(ids)
    if not ids:
        return
    current = load_playlist_tracked()
    if current is not None and (current & ids):
        save_playlist_tracked(current - ids)


def ensure_tracked():
    """Start tracking from what is in the folder now, if tracking hasn't started. Returns the tracked videos."""
    videos = load_tracked()
    if videos is None:
        print("Making the list of videos that have a file in the folder (once)...", flush=True)
        videos = scan_folder()
        save_tracked(videos)
        missing = sorted(set(videos) - archived_ids())
        if missing:
            add_to_archive(missing)
            print(f"Recorded {len(missing)} existing file(s) in {config.ARCHIVE_FILE.name}")
        print(f"Tracking {len(videos)} videos. --prune only removes these (and later downloads) "
              "when their files disappear from now on.")
    return videos


def retrack(ask=input):
    """Start the tracked list over from what is in the folder now, after asking. Returns True if it did."""
    old = load_tracked()
    present = scan_folder()
    if old is not None:
        since = json.loads(config.TRACKED_FILE.read_text(encoding="utf-8"))["since"]
        gone = sorted(set(old) - set(present))
        print(f"Tracking since {since}: {len(old)} videos, {len(gone)} of them have no file in the folder any more.")
        if gone:
            print("Starting over forgets those, so --prune won't remove them from the playlist:")
            for video_id in gone[:20]:
                print(f"  {', '.join(old[video_id]) or video_id}  {watch_url(video_id)}")
            if len(gone) > 20:
                print(f"  ... and {len(gone) - 20} more")
    print(f"The new list will have the {len(present)} videos that have a file in the folder now.")
    if ask("Start over? (y/N): ").strip().lower() != "y":
        print("Nothing changed.")
        return False
    config.TRACKED_FILE.unlink(missing_ok=True)   # so save_tracked dates it today
    save_tracked(present)
    print(f"Tracking {len(present)} videos from today.")
    return True


def track(video_id, name):
    """Add a newly downloaded file to the tracked list."""
    videos = load_tracked()
    if videos is None:
        return  # ensure_tracked() picks it up from the folder later
    names = videos.setdefault(video_id, [])
    if name not in names:
        names.append(name)
    save_tracked(videos)


def archived_ids():
    """Video/track IDs recorded in the download archive (`youtube <id>` or `spotify <id>`)."""
    try:
        text = config.ARCHIVE_FILE.read_text(encoding="utf-8")
    except FileNotFoundError:
        return set()
    ids = set()
    for line in text.splitlines():
        parts = line.split()
        if len(parts) == 2 and parts[0] in ("youtube", "spotify"):
            ids.add(parts[1])
    return ids


def add_to_archive(ids):
    config.ARCHIVE_FILE.parent.mkdir(parents=True, exist_ok=True)
    with open(config.ARCHIVE_FILE, "a", encoding="utf-8") as f:
        for video_id in ids:
            prefix = "spotify" if isinstance(video_id, str) and video_id.startswith("sp:") else "youtube"
            f.write(f"{prefix} {video_id}\n")


def remove_from_archive(ids):
    """Forget these videos, so they download again if they are re-added to the playlist."""
    ids = set(ids)
    try:
        lines = config.ARCHIVE_FILE.read_text(encoding="utf-8").splitlines()
    except FileNotFoundError:
        lines = []
    kept = [line for line in lines if not (len(line.split()) == 2 and line.split()[1] in ids)]
    config.ARCHIVE_FILE.write_text("".join(f"{line}\n" for line in kept), encoding="utf-8")
    file_map = load_file_map()
    if ids & file_map.keys():
        save_file_map({k: v for k, v in file_map.items() if k not in ids})


def seed_archive():
    """Record files from files.json that the archive doesn't know (e.g. a lost archive file)."""
    missing = sorted(local_ids() - archived_ids())
    if missing:
        add_to_archive(missing)
        print(f"Recorded {len(missing)} existing file(s) in {config.ARCHIVE_FILE.name}")


# Characters that only look like plain ASCII become it: fullwidth forms
# (！ （ ） － ＂ ...), odd dashes, curly quotes and odd spaces. Double quotes
# become ' since " is forbidden on Windows.
_LOOKALIKES = {chr(0xFF01 + i): chr(0x21 + i) for i in range(94)}   # ！ .. ～
_LOOKALIKES.update({c: "-" for c in "‐‑‒–—―−"})
_LOOKALIKES.update({c: "'" for c in "‘’‚‛“”„‟\"＂"})
_LOOKALIKES.update({c: " " for c in "        "
                                    "      　"})
_LOOKALIKES = str.maketrans(_LOOKALIKES)
# Invisible direction marks and zero-width characters (not the joiner U+200D,
# which holds emoji like 👨‍👩‍👧 together).
_INVISIBLE = re.compile("[­؜᠎​‌‎‏‪-‮⁠-⁤⁦-⁯﻿]")
# Characters Windows forbids in names (Android's FAT/exFAT cards too; "/" is
# the only one Linux and macOS forbid), plus control characters, plus the
# slash and bar lookalikes yt-dlp and older tools put in their place (⧸ ⁄ ¦ ...).
_UNSAFE_CHARS = re.compile(r'[<>:/\\|?*\x00-\x1f\x7f⧸⧹⁄∕¦]+')
# Two or more dashes in a row, with or without spaces between them.
_DASH_RUN = re.compile(r" *-(?: *-)+ *")
# Names Windows reserves, with or without an extension.
_RESERVED = re.compile(r"^(?:con|prn|aux|nul|com[1-9]|lpt[1-9])(?:\..*)?$", re.I)
# ext4 (Linux, Android) allows 255 bytes per name; leave room for " (2)" and ".opus".
_MAX_STEM_BYTES = 200


def safe_filename(title):
    """The title as a name every OS accepts: each run of forbidden characters becomes "-".

    yt-dlp's own sanitize_filename swaps them for lookalikes (／ ： ？ ｜ ＂), which
    some players and file managers show as boxes; those are turned back into
    ASCII first, so they become "-" too. Quotes become '.
    """
    name = re.sub(r"[\t\r\n\v\f]", " ", title)   # tabs and line breaks are spaces
    name = _INVISIBLE.sub("", name).translate(_LOOKALIKES)
    # Trailing dots are fine: the name goes on with ".opus".
    name = _UNSAFE_CHARS.sub("-", name)
    # No double dashes: 'OP - "Thesis" - Yoko' -> 'OP - -Thesis- - Yoko' -> 'OP - Thesis - Yoko'.
    name = _DASH_RUN.sub(lambda m: " - " if " " in m.group() else "-", name)
    name = name.strip()
    if _RESERVED.match(name):
        name += "-"
    while len(name.encode("utf-8")) > _MAX_STEM_BYTES:
        name = name[:-1].rstrip()
    return name or "untitled"


def unique_stem(title, video_id=""):
    """The title as a filename, with " (2)", " (3)"... if another file already has that name.

    pt2 also holds files that didn't come from the playlist; without this, a
    video with the same title would overwrite one of them.
    """
    base = safe_filename(title or video_id or "untitled")
    names = [p.name.lower() for p in config.OUTPUT_DIR.iterdir()] if config.OUTPUT_DIR.is_dir() else []

    def taken(stem):
        # "Song.opus", and yt-dlp's "Song.webm", "Song.opus.part", "Song.temp.opus",
        # but not "Song. Remix.opus".
        prefix = stem.lower() + "."
        return any(name.startswith(prefix) and _EXTS_ONLY.match(name[len(prefix):]) for name in names)

    stem, n = base, 1
    while taken(stem):
        n += 1
        stem = f"{base} ({n})"
    return stem


class PickFilename(PostProcessor):
    """Runs just before yt-dlp builds the filename: sets %(pt2_name)s.

    Remembers the name until RecordFile confirms the video finished. If it
    never does (download failed or cancelled), discard_pending() deletes what
    the attempt left behind (.part, a half-tagged .opus, the thumbnail), so the
    retry gets the same name instead of " (2)".
    """

    def __init__(self):
        super().__init__()
        self.pending = None

    def run(self, info):
        self.discard_pending()
        info["pt2_name"] = self.pending = unique_stem(info.get("title"), info.get("id", ""))
        return [], info

    def discard_pending(self):
        if self.pending is None:
            return
        # The name was free when picked, so every file with it is from this attempt.
        prefix = self.pending.lower() + "."
        for path in config.OUTPUT_DIR.iterdir():
            name = path.name.lower()
            if name.startswith(prefix) and _EXTS_ONLY.match(name[len(prefix):]):
                try:
                    path.unlink(missing_ok=True)
                except OSError:
                    pass  # still open by an ffmpeg that hasn't exited yet
        self.pending = None


class WriteReplayGain(PostProcessor):
    """Runs after a file finishes downloading: scans EBU R128 and writes Track + Album ReplayGain tags."""

    def __init__(self, tagger=None):
        super().__init__()
        self.tagger = replaygain.tag_file if tagger is None else tagger
        self.tagged = []  # [(Path, ReplayGainInfo), ...]

    def run(self, info):
        filepath = info.get("filepath")
        if filepath:
            path = Path(filepath)
            rg = self.tagger(path)
            if rg is not None:
                self.tagged.append((path, rg))
        return [], info


class RecordFile(PostProcessor):
    """Runs after the finished file is in place: remembers which file belongs to which video."""

    def __init__(self, downloaded, picker, guard=None, progress=None):
        super().__init__()
        self.downloaded = downloaded
        self.picker = picker
        self.guard = guard
        self.progress = progress

    def run(self, info):
        name = Path(info["filepath"]).name
        file_map = load_file_map()
        file_map[info["id"]] = name
        save_file_map(file_map)
        track(info["id"], name)
        self.downloaded.append(name)
        self.picker.pending = None
        if self.progress is not None:
            self.progress.current = None
        if self.guard:
            self.guard.downloaded(name)
        return [], info


@contextmanager
def sync_lock():
    config.LOCK_FILE.parent.mkdir(parents=True, exist_ok=True)
    with open(config.LOCK_FILE, "a+") as f:
        f.seek(0)
        try:
            msvcrt.locking(f.fileno(), msvcrt.LK_NBLCK, 1)
        except OSError:
            raise SyncBusy("Another sync is already running.") from None
        try:
            yield
        finally:
            f.seek(0)
            msvcrt.locking(f.fileno(), msvcrt.LK_UNLCK, 1)


def build_options(**overrides):
    options = {
        # Best audio-only stream, skipping E-AC-3 (ec-3) streams that ffmpeg's
        # .m4a (ipod) metadata remuxer rejects; fall back to any audio stream
        # or the best combined stream if needed.
        "format": "bestaudio[acodec!*=ec-3][acodec!*=eac3]/bestaudio/best",
        "postprocessors": [
            # Strip the container down to the bare audio track. "best" keeps
            # the original codec (copy, no transcoding).
            {"key": "FFmpegExtractAudio", "preferredcodec": "best"},
            # Tags (title, artist, date, description, URL, album/track where
            # YouTube has them) and chapter markers.
            {"key": "FFmpegMetadata", "add_metadata": True, "add_chapters": True},
            # Video thumbnail as cover art.
            {"key": "EmbedThumbnail"},
        ],
        "writethumbnail": True,
        "outtmpl": {
            # pt2_name is the title, made unique by PickFilename.
            "default": str(config.OUTPUT_DIR / "%(pt2_name)s.%(ext)s"),
            # writethumbnail would otherwise also save the playlist's own
            # cover as a loose image file.
            "pl_thumbnail": "",
        },
        # Skip every video downloaded before, including ones whose file you
        # deleted. yt-dlp checks this before fetching the video page.
        "download_archive": str(config.ARCHIVE_FILE),
        # A watch?v=...&list=... link downloads the whole playlist, not one video.
        "noplaylist": False,
        # Skip private/removed videos instead of stopping the whole playlist.
        "ignoreerrors": True,
        # sync() replaces yt-dlp's own output with one line per video (Progress).
        "noprogress": True,
    }
    options.update(overrides)
    return options


class _PlaylistComplete(PostProcessor):
    """Marks that yt-dlp finished iterating every entry of the playlist without aborting."""

    def __init__(self):
        super().__init__()
        self.completed = False
        self.playlist_count = None

    def run(self, info):
        self.completed = True
        self.playlist_count = info.get("playlist_count")
        return [], info


def _present_files_by_video(disk_by_lower, file_map, tracked):
    """Map {video_id: [actual_on_disk_filenames]} case-insensitively without tag I/O."""
    by_vid = {}
    for vid, names in (tracked or {}).items():
        present = []
        for n in names:
            actual = disk_by_lower.get(n.lower())
            if actual and actual not in present:
                present.append(actual)
        if present:
            by_vid[vid] = present
    for vid, name in (file_map or {}).items():
        actual = disk_by_lower.get(name.lower())
        if actual:
            lst = by_vid.setdefault(vid, [])
            if actual not in lst:
                lst.append(actual)
    return by_vid


def sync_remote_removals(
    live_playlist_ids,
    pruned_ids=(),
    today=None,
    probe_status=None,
    recycle_fn=None,
    confirm_playlist_ids=None,
):
    """2-way sync (Playlist -> Local): handle tracked playlist videos removed from YouTube.

    Rules:
      1. First run only seeds `playlist_videos` in tracked.json from videos currently
         present in BOTH the online playlist and the local folder (deletes nothing).
      2. For each video previously in `playlist_videos` that is no longer in
         `live_playlist_ids`:
           - If already marked `never_delete` in parent_link_notes.json: keep local file.
           - Probe YouTube (`check_video_status`):
             * ("unavailable", reason): video was removed for an outside reason
               (account deletion, copyright, ToS, uploader deleted, private, etc.) ->
               keep local file and permanently mark `never_delete: True` in
               parent_link_notes.json.
             * ("unknown", reason): transient network/rate-limit error -> do nothing
               and retry on a later sync.
             * ("exists", _): original video STILL EXISTS on YouTube (meaning the
               user removed it from the playlist) -> move local file to the Windows
               Recycle Bin (unless shared with another active playlist video or
               protected by `never_delete`), and drop the video from tracked.json /
               files.json / downloaded.txt so re-adding it later downloads fresh.
    """
    today = today or datetime.date.today().isoformat()
    probe = check_video_status if probe_status is None else probe_status
    recycle_call = recycle.recycle_file if recycle_fn is None else recycle_fn

    live_set = set(live_playlist_ids)
    pruned_set = set(pruned_ids or ())

    disk_by_lower = (
        {p.name.lower(): p.name for p in config.OUTPUT_DIR.iterdir() if p.is_file() and p.suffix.lower() in AUDIO_EXTS}
        if config.OUTPUT_DIR.is_dir()
        else {}
    )
    file_map = load_file_map()
    tracked = load_tracked() or {}
    present_by_vid = _present_files_by_video(disk_by_lower, file_map, tracked)

    pl_tracked = load_playlist_tracked()
    if pl_tracked is None:
        seeded = live_set & set(present_by_vid)
        save_playlist_tracked(seeded, today=today)
        print(
            f"Tracking {len(seeded)} playlist video(s) for 2-way sync "
            "(user removals on YouTube will recycle their local file if the video still exists)."
        )
        return {"recycled": [], "protected": {}, "failed_recycle": []}

    if pl_tracked and not live_set:
        print("Playlist returned 0 videos; refusing to recycle local files in case of an empty/partial response.")
        return {"recycled": [], "protected": {}, "failed_recycle": []}

    disappeared = sorted((pl_tracked - live_set) - pruned_set)
    if disappeared and confirm_playlist_ids is not None:
        try:
            confirmed = confirm_playlist_ids()
        except Exception as exc:
            print(f"Skipping local deletion check because full playlist confirmation failed: {exc}")
            return {"recycled": [], "protected": {}, "failed_recycle": []}
        if confirmed is not None:
            live_set |= set(confirmed)
            disappeared = sorted((pl_tracked - live_set) - pruned_set)

    notes = load_parent_notes()
    notes_dirty = False
    for entry in notes.values():
        if isinstance(entry, dict) and "never_delete" not in entry:
            entry["never_delete"] = True
            notes_dirty = True

    recycled = []
    newly_protected = {}
    failed_recycle = []
    resolved = set()
    tracked_dirty = False
    deep_scanned = None

    def get_local_files(vid):
        nonlocal deep_scanned
        files = []
        for n in present_by_vid.get(vid, ()):
            actual = disk_by_lower.get(n.lower())
            if actual and actual not in files:
                files.append(actual)
        if files:
            return files
        # Lazy tag scan in case the user renamed the file by hand in Explorer.
        if deep_scanned is None:
            deep_scanned = scan_folder()
        for n in deep_scanned.get(vid, ()):
            actual = disk_by_lower.get(n.lower())
            if actual and actual not in files:
                files.append(actual)
        return files

    def active_shared_lower_names(exclude_vid):
        shared = set()
        sources = [present_by_vid]
        if deep_scanned is not None:
            sources.append(deep_scanned)
        for src in sources:
            for other_vid, names in src.items():
                if other_vid == exclude_vid:
                    continue
                if other_vid in live_set or is_never_delete_video(other_vid, notes):
                    for n in names:
                        if n.lower() in disk_by_lower:
                            shared.add(n.lower())
        return shared

    for vid in disappeared:
        local_files = get_local_files(vid)
        if is_never_delete_video(vid, notes):
            resolved.add(vid)
            continue

        if not local_files:
            resolved.add(vid)
            if vid in tracked:
                tracked.pop(vid, None)
                tracked_dirty = True
            remove_from_archive({vid})
            continue

        status, detail = probe(vid)
        if status == "unavailable":
            note = {
                "file": local_files[0],
                "never_delete": True,
                "noted": today,
                "reason": detail,
                "url": watch_url(vid),
            }
            if len(local_files) > 1:
                note["files"] = list(local_files)
            notes[vid] = note
            newly_protected[vid] = note
            notes_dirty = True
            resolved.add(vid)
            continue

        if status != "exists":
            # Transient network / rate-limit / inconclusive probe: leave untouched and retry next sync.
            continue

        # Original video still exists on YouTube -> user removed it from the playlist.
        keep_lower = {n.lower() for n in never_delete_filenames(notes)} | active_shared_lower_names(vid)
        all_ok = True
        for fname in local_files:
            if fname.lower() in keep_lower:
                continue
            target = config.OUTPUT_DIR / fname
            if not target.exists():
                continue
            ok, why = recycle_call(target)
            if ok:
                recycled.append((fname, vid))
                disk_by_lower.pop(fname.lower(), None)
                for v_list in present_by_vid.values():
                    v_list[:] = [x for x in v_list if x.lower() != fname.lower()]
                if deep_scanned is not None:
                    for v_list in deep_scanned.values():
                        v_list[:] = [x for x in v_list if x.lower() != fname.lower()]
            else:
                all_ok = False
                failed_recycle.append((fname, vid, why))

        if all_ok:
            resolved.add(vid)
            if vid in tracked:
                tracked.pop(vid, None)
                tracked_dirty = True
            remove_from_archive({vid})

    if notes_dirty:
        save_parent_notes(notes)
    if tracked_dirty:
        save_tracked(tracked)

    # Refresh map after archive/tracked updates so newly downloaded files join playlist_videos too.
    final_present = _present_files_by_video(disk_by_lower, load_file_map(), load_tracked() or {})
    if deep_scanned is not None:
        for vid, names in deep_scanned.items():
            rem = [disk_by_lower[n.lower()] for n in names if n.lower() in disk_by_lower]
            if rem:
                final_present.setdefault(vid, rem)
    updated_pl_tracked = (pl_tracked - resolved) | (live_set & set(final_present))
    if updated_pl_tracked != pl_tracked:
        save_playlist_tracked(updated_pl_tracked, today=today)

    return {"recycled": recycled, "protected": newly_protected, "failed_recycle": failed_recycle}


_SLICE_OVERRIDE_KEYS = {"playlist_items", "playliststart", "playlistend", "max_downloads"}


def _sync_spotify(auto_prune=True, api_factory=None, probe_status=None, recycle_fn=None, ydl_factory=None):
    """2-way sync between a Spotify playlist and its local folder.

    Tracks are matched and downloaded from YouTube via yt-dlp (`ytsearch5:`),
    then tagged with Spotify's title, artist, album, cover art, track URL,
    and Track + Album ReplayGain 2.0 tags.
    """
    import duplicates
    import prune
    import spotify_api

    pl_id = playlist_id(provider="spotify")
    config.OUTPUT_DIR.mkdir(parents=True, exist_ok=True)
    downloaded = []
    errors = []

    with sync_lock():
        seed_archive()
        tracked = ensure_tracked()
        pruned_this_run = set()
        if auto_prune and prune.has_deleted_tracked(tracked):
            prune.run_auto_under_lock(
                api_factory=api_factory,
                playlist_id=pl_id,
                removed_out=pruned_this_run,
                provider="spotify",
            )
            tracked = load_tracked() or {}

        api = api_factory(pl_id) if api_factory is not None else spotify_api.login(pl_id)
        title = api.playlist_title(pl_id)
        print(f"Syncing Spotify playlist \"{title}\" -> {config.OUTPUT_DIR}", flush=True)
        items = api.playlist_items(pl_id)
        online_ids = {i["video_id"] for i in items}
        archived = archived_ids()
        dead = load_dead()
        guard = duplicates.DownloadGuard()
        tagged_paths = []
        skipped_dead = []
        skipped_dup = []

        total = len(items)
        for pos, item in enumerate(items, 1):
            sp_key = item["video_id"]
            display = spotify_api.display_name_for_track(item)
            if sp_key in archived or sp_key in pruned_this_run:
                continue
            if sp_key in dead:
                skipped_dead.append(sp_key)
                continue
            dup = guard.same_as(display, item.get("duration"), sp_key)
            if dup:
                skipped_dup.append((pos, total, display, sp_key, f"{dup[1]} -> {dup[0]}"))
                continue

            print(f"[{pos}/{total}] {display}  {watch_url(sp_key)}", flush=True)
            query = spotify_api.search_query_for_track(item)
            try:
                search_opts = {"quiet": True, "no_warnings": True, "extract_flat": True, "noplaylist": True}
                mk_ydl = ydl_factory or yt_dlp.YoutubeDL
                with mk_ydl(search_opts) as s_ydl:
                    info = s_ydl.extract_info(f"ytsearch5:{query}", download=False)
                candidates = (info or {}).get("entries") or []
                best = spotify_api.pick_best_youtube_match(item, candidates)
                if not best or not best.get("id"):
                    errors.append((sp_key, display, "No matching audio found on YouTube"))
                    continue
                yt_url = f"https://www.youtube.com/watch?v={best['id']}"
                stem = unique_stem(display, sp_key)
                dl_opts = {
                    "format": "bestaudio[acodec!*=ec-3][acodec!*=eac3]/bestaudio/best",
                    "postprocessors": [
                        {"key": "FFmpegExtractAudio", "preferredcodec": "best"},
                        {"key": "FFmpegMetadata", "add_metadata": True},
                    ],
                    "outtmpl": {"default": str(config.OUTPUT_DIR / f"{stem}.%(ext)s")},
                    "quiet": True,
                    "no_warnings": True,
                    "noprogress": True,
                    "noplaylist": True,
                }
                with mk_ydl(dl_opts) as d_ydl:
                    dl_info = d_ydl.extract_info(yt_url, download=True)
                    final_path = Path(d_ydl.prepare_filename(dl_info))
                # Find the extracted audio file if extension changed during postprocessing.
                if not final_path.exists():
                    matches = [p for p in config.OUTPUT_DIR.glob(f"{stem}.*") if p.suffix.lower() in AUDIO_EXTS]
                    final_path = matches[0] if matches else None
                if final_path is None or not final_path.exists():
                    errors.append((sp_key, display, "Downloaded audio file not found"))
                    continue

                write_spotify_tags(final_path, item)
                if replaygain.tag_track(final_path):
                    tagged_paths.append(final_path)

                file_map = load_file_map()
                file_map[sp_key] = final_path.name
                save_file_map(file_map)
                tracked = load_tracked() or {}
                tracked.setdefault(sp_key, [])
                if final_path.name not in tracked[sp_key]:
                    tracked[sp_key].append(final_path.name)
                save_tracked(tracked)
                add_to_archive([sp_key])
                archived.add(sp_key)
                guard.downloaded(final_path.name)
                downloaded.append(final_path.name)
            except KeyboardInterrupt:
                print("\nCancelled.")
                replaygain.apply_batch_album_gain(tagged_paths)
                raise
            except Exception as err:
                errors.append((sp_key, display, str(err)))

        replaygain.apply_batch_album_gain(tagged_paths)

        remote_result = {"recycled": [], "protected": {}, "failed_recycle": []}
        if auto_prune:
            sp_probe = probe_status or api.probe_track_status
            remote_result = sync_remote_removals(
                online_ids,
                pruned_ids=pruned_this_run,
                probe_status=sp_probe,
                recycle_fn=recycle_fn,
                confirm_playlist_ids=lambda: online_ids,
            )

        print(f"\n{len(downloaded)} new file(s) downloaded." if downloaded else "\nNo new file downloaded.")
        if remote_result["recycled"]:
            print(f"Recycled {len(remote_result['recycled'])} local file(s) removed from the Spotify playlist.")
        if remote_result["failed_recycle"]:
            print(f"Couldn't recycle {len(remote_result['failed_recycle'])} local file(s).")
        if remote_result["protected"]:
            print(f"Protected {len(remote_result['protected'])} local file(s) marked never_delete.")
        if skipped_dead:
            print(f"Skipped {len(skipped_dead)} unavailable track(s) listed in {config.DEAD_FILE.name}.")
        if skipped_dup:
            print(f"Skipped {len(skipped_dup)} duplicate track(s) already in the folder.")
        if errors:
            print(f"\nFailed ({len(errors)}):")
            for sp_key, display, why in errors:
                print(f"  {display}  {watch_url(sp_key)}\n    {why}")
        sys.stdout.flush()

    return len(downloaded), not (errors or remote_result["failed_recycle"])


def sync(auto_prune=True, api_factory=None, probe_status=None, recycle_fn=None, provider=None, **overrides):
    """2-way sync between a YouTube or Spotify playlist and its local folder:
      1. Local -> Playlist: if tracked local files were deleted, remove them from
         the online playlist automatically (backing up to backups/ first).
      2. Playlist -> Local (add): download every playlist item not in the archive.
      3. Playlist -> Local (remove): if a previously tracked item was removed from
         the online playlist, check whether it still exists online. If still live,
         send the local file to the Recycle Bin; if removed/blocked for an outside
         reason, keep the local file and mark it `never_delete: True`.

    Returns (number of new files, True if no item failed).
    Raises SyncBusy if another sync is running.
    """
    url = playlist_url()
    if provider == "spotify" or "open.spotify.com" in url or url.startswith("spotify:playlist:"):
        return _sync_spotify(
            auto_prune=auto_prune,
            api_factory=api_factory,
            probe_status=probe_status,
            recycle_fn=recycle_fn,
        )
    config.OUTPUT_DIR.mkdir(parents=True, exist_ok=True)
    downloaded = []

    import duplicates  # it imports this module

    with sync_lock():
        seed_archive()
        tracked = ensure_tracked()
        pruned_this_run = set()
        if auto_prune:
            import prune

            if prune.has_deleted_tracked(tracked):
                prune.run_auto_under_lock(api_factory=api_factory, removed_out=pruned_this_run)
                tracked = load_tracked() or {}
        guard = duplicates.DownloadGuard()
        progress = Progress(load_dead(), guard, just_pruned=pruned_this_run)
        options = {"logger": progress, "match_filter": progress, **build_options(**overrides)}
        print(f"Saving audio to: {config.OUTPUT_DIR}")
        ydl = open_signed_in(options, progress)
        print("Reading the playlist; already downloaded videos are skipped silently...", flush=True)
        picker = PickFilename()
        rg_writer = WriteReplayGain()
        pl_complete = _PlaylistComplete()
        file_map = load_file_map()
        broken_parents = {}
        seen_playlist_ids = set()
        seen_playlist_slots = set()
        orig_in_archive = ydl.in_download_archive

        def _watch_archive(info_dict):
            vid = info_dict.get("id")
            pos = info_dict.get("playlist_index")
            if vid and pos is not None:
                seen_playlist_ids.add(vid)
                seen_playlist_slots.add((pos, vid))
                title = info_dict.get("title")
                if (vid in file_map or vid in tracked) and title in _BROKEN_TITLES and vid not in broken_parents:
                    broken_parents[vid] = title
            return orig_in_archive(info_dict)

        ydl.in_download_archive = _watch_archive
        try:
            with ydl:
                ydl.add_post_processor(picker, when="video")
                ydl.add_post_processor(rg_writer, when="after_move")
                ydl.add_post_processor(RecordFile(downloaded, picker, guard, progress=progress), when="after_move")
                ydl.add_post_processor(pl_complete, when="playlist")
                failed = ydl.download([url])
        except KeyboardInterrupt:
            print("\nCancelled.")
            replaygain.apply_batch_album_gain(rg_writer.tagged)
            report(downloaded, progress)
            raise
        finally:
            picker.discard_pending()
        replaygain.apply_batch_album_gain(rg_writer.tagged)
        noted_parents = note_broken_parent_links(broken_parents, file_map=load_file_map(), tracked=load_tracked() or {})

        remote_result = {"recycled": [], "protected": {}, "failed_recycle": []}
        is_sliced = bool(_SLICE_OVERRIDE_KEYS & overrides.keys())
        playlist_level_error = any(vid is None for vid, _ in progress.errors)
        full_count_ok = (
            pl_complete.completed
            and not is_sliced
            and not playlist_level_error
            and not progress.playlist_incomplete
            and (not pl_complete.playlist_count or len(seen_playlist_slots) >= pl_complete.playlist_count)
        )
        if auto_prune and full_count_ok:
            def _confirm_online_ids():
                pl_id = playlist_id()
                if api_factory is not None:
                    api = api_factory(pl_id)
                else:
                    import youtube_api

                    try:
                        api = youtube_api.login(pl_id)
                    except SystemExit:
                        # No browser login configured or browser cookies currently locked;
                        # fall back to yt-dlp's complete playlist pass + per-video probe.
                        return None
                return {item["video_id"] for item in api.playlist_items(pl_id)}

            remote_result = sync_remote_removals(
                seen_playlist_ids,
                pruned_ids=pruned_this_run,
                probe_status=probe_status,
                recycle_fn=recycle_fn,
                confirm_playlist_ids=_confirm_online_ids,
            )

        all_broken = {**noted_parents, **remote_result["protected"]}
        report(
            downloaded,
            progress,
            sounds_alike=duplicates.sounds_like(downloaded),
            broken_parents=all_broken,
            recycled_local=remote_result["recycled"],
            failed_recycle=remote_result["failed_recycle"],
        )

    return len(downloaded), not (failed or progress.errors or remote_result["failed_recycle"])


def open_signed_in(options, progress):
    """A YoutubeDL that uses the browser login chosen in signin.py, if any.

    If that browser's cookies can't be read (a Chromium browser that is
    running locks them), it goes on without the login instead of failing.
    """
    choice = signin.load()
    if not choice:
        print("Not signed in to YouTube; age-restricted videos will fail (Updater -> YouTube Login).")
        return yt_dlp.YoutubeDL(options)

    label = choice["label"]
    ydl = yt_dlp.YoutubeDL({**options, "cookiesfrombrowser": signin.cookie_option(choice)})
    try:
        jar = ydl.cookiejar
    except Exception as err:
        reason = progress.errors[-1][1] if progress.errors else str(err)
        progress.errors.clear()
        ydl.close()
        print(f"Couldn't read {label}'s cookies ({reason}). Downloading without the login; "
              f"if {label} is open, close it and run again.")
        return yt_dlp.YoutubeDL(options)

    if signin.has_login(jar):
        progress.signed_in = label
        print(f"Signed in to YouTube through {label}.")
    else:
        print(f"{label} is no longer signed in to YouTube; age-restricted videos will fail. "
              f"Sign in there, or pick another browser (Updater -> YouTube Login).")
    return ydl


def report(
    downloaded,
    progress,
    today=None,
    sounds_alike=(),
    broken_parents=None,
    recycled_local=(),
    failed_recycle=(),
):
    """Print the end-of-run report and add this run's permanent failures to dead.json."""
    if downloaded:
        print(f"\n{len(downloaded)} new file(s) downloaded.")
    elif not progress.videos:
        print("\nNo new videos in the playlist.")
    else:
        print("\nNo new file downloaded.")
    if recycled_local:
        print(f"\nRecycled {len(recycled_local)} local file(s) removed from the YouTube playlist "
              "(original video still exists; sent to Recycle Bin):")
        for fname, vid in recycled_local:
            print(f"  {fname}  {watch_url(vid)}")
    if failed_recycle:
        print(f"\nCouldn't recycle {len(failed_recycle)} local file(s) removed from the playlist "
              "(kept in place; will retry next sync):")
        for fname, vid, why in failed_recycle:
            print(f"  {fname}  {watch_url(vid)}\n    {why}")
    if progress.skipped_dead:
        print(f"Skipped {len(progress.skipped_dead)} permanently unavailable video(s) listed in "
              f"{config.DEAD_FILE.name}.")
    if progress.duplicates:
        print(f"\nSkipped {len(progress.duplicates)} video(s) whose song is already in the folder "
              "(they download once that file is gone):")
        for video_id, (pos, total, title, how) in progress.duplicates.items():
            print(f"  [{pos}/{total}] {title}  {watch_url(video_id)}")
            print(f"    {how}")
    if sounds_alike:
        print(f"\n{len(sounds_alike)} new file(s) sound the same as a file already in the folder. Both are "
              "kept; Updater -> Find Duplicates (deep scan) shows them and lets you move one out:")
        for new, old, how in sounds_alike:
            print(f"  {new}\n    sounds like {old}: {how}")
    if broken_parents:
        print(f"\nNoted {len(broken_parents)} local file(s) whose YouTube link broke "
              f"(kept & marked never_delete in {config.PARENT_NOTES_FILE.name}):")
        for note in broken_parents.values():
            print(f"  {note['file']}  {note['url']}")
            print(f"    {note['reason']}")
    summary = progress.summary()
    if summary:
        print("\n" + summary)
    if any("confirm your age" in reason for _, reason in progress.errors):
        if progress.signed_in:
            print(f"\nYouTube refused the age-restricted videos even with the {progress.signed_in} login: "
                  "that account may not be age-verified.")
        else:
            print("\nTo download the age-restricted videos, sign in: Updater -> YouTube Login.")
    new = progress.new_dead(today or datetime.date.today().isoformat())
    if new:
        save_dead({**progress.dead, **new})
        print(f"\n{len(new)} of these are gone for good (removed or private) and won't be tried "
              f"again. To retry one, delete its entry from {config.DEAD_FILE}.")
    sys.stdout.flush()
