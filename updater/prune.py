"""--prune: remove from the YouTube playlist the videos whose files you deleted from the folder.

A video is removed only if it is in tracked.json (it had a file in the folder when
tracking started, or was downloaded since), is still in the playlist, and none
of its files are in the folder anymore. Files that were already missing when tracking
started never count. A file counts as present if files.json names it or its
tags contain the video's URL, so renaming a file by hand doesn't mark it for
removal. Videos that never downloaded (private, removed, failed) are left
alone.

Order of work:
  1. list what would be removed and ask you to type DELETE
  2. save the playlist contents to backups/<playlist id>_<time>.json
  3. copy the whole playlist into a new private playlist on YouTube, then
     re-read that copy to check every video made it
  4. only then remove the videos from the original playlist

If the daily API quota runs out during step 3, nothing is deleted; the next
--prune run continues the same backup playlist. If it runs out during step 4,
the next run reuses the finished backup and removes the rest.
"""

import datetime
import json
from collections import Counter

try:
    from googleapiclient.errors import HttpError
except ImportError:
    class HttpError(Exception):
        pass

import config
import sync_core
from youtube_api import QuotaExceeded, error_reason

STATE_FILE_NAME = "backup_state.json"
UNITS_PER_WRITE = 50
DAILY_QUOTA = 10_000


def find_targets(items, gone):
    """Playlist entries whose video is in `gone` (tracked, file disappeared)."""
    return [i for i in items if i["video_id"] in gone]


def load_state():
    try:
        return json.loads((config.BACKUP_DIR / STATE_FILE_NAME).read_text(encoding="utf-8"))
    except FileNotFoundError:
        return {}


def save_state(state):
    config.BACKUP_DIR.mkdir(parents=True, exist_ok=True)
    (config.BACKUP_DIR / STATE_FILE_NAME).write_text(json.dumps(state, indent=2), encoding="utf-8")


def save_local_backup(playlist_id, title, items):
    config.BACKUP_DIR.mkdir(parents=True, exist_ok=True)
    stamp = datetime.datetime.now().strftime("%Y-%m-%d_%H%M%S")
    path = config.BACKUP_DIR / f"{playlist_id}_{stamp}.json"
    data = {"playlist_id": playlist_id, "title": title, "saved": stamp, "items": items}
    path.write_text(json.dumps(data, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"Saved the playlist contents to {path}")


def backup_online(api, playlist_id, title, items, today):
    """Copy every video into a private backup playlist and return its ID.

    Raises QuotaExceeded if the quota runs out (the backup is resumed next run),
    or RuntimeError if the finished copy is missing videos.
    """
    state = load_state()
    entry = state.get(playlist_id)
    existing = []
    if entry:
        try:
            existing = [i["video_id"] for i in api.playlist_items(entry["backup_id"])]
        except HttpError as err:
            if err.resp.status != 404:
                raise
            print(f'Backup playlist "{entry["name"]}" no longer exists on YouTube.')
            entry = None

    if entry:
        unavailable = set(entry["unavailable"])
        needed = Counter(i["video_id"] for i in items if i["video_id"] not in unavailable)
        if entry["complete"]:
            if not needed - Counter(existing):
                print(f'Backup "{entry["name"]}" already holds every video; reusing it.')
                return entry["backup_id"]
            entry = None  # Playlist gained videos since; make a fresh dated copy.
        else:
            print(f'Continuing unfinished backup "{entry["name"]}" ({len(existing)} videos so far).')

    if not entry:
        name = f"{title} (backup {today.isoformat()})"
        description = (
            f"Copy of {config.PLAYLIST_URL} made by BarkBark Music Player Updater on {today.isoformat()} "
            "before removing videos from it."
        )
        backup_id = api.create_playlist(name, description)
        entry = {"backup_id": backup_id, "name": name, "complete": False, "unavailable": []}
        state[playlist_id] = entry
        save_state(state)
        existing = []
        print(f'Created private playlist "{name}".')

    have = Counter(existing)
    seen = Counter()
    for n, item in enumerate(items, 1):
        video_id = item["video_id"]
        seen[video_id] += 1
        if seen[video_id] <= have[video_id] or video_id in entry["unavailable"]:
            continue
        try:
            api.add_video(entry["backup_id"], video_id)
        except HttpError as err:
            if err.resp.status not in (403, 404):
                raise
            print(f"  Can't copy {video_id} ({item['title']}): {error_reason(err) or err.resp.status}; skipped.")
            entry["unavailable"].append(video_id)
            save_state(state)
            continue
        print(f"  Backed up {n}/{len(items)}: {item['title']}")

    unavailable = set(entry["unavailable"])
    needed = Counter(i["video_id"] for i in items if i["video_id"] not in unavailable)
    copied = Counter(i["video_id"] for i in api.playlist_items(entry["backup_id"]))
    missing = needed - copied
    if missing:
        raise RuntimeError(f"The backup playlist is missing {sum(missing.values())} video(s): {sorted(missing)}")
    entry["complete"] = True
    save_state(state)
    print(f'Backup "{entry["name"]}" is complete and checked ({sum(copied.values())} videos).')
    return entry["backup_id"]


def run(api, playlist_id, confirm=input, today=None, online_backup=True, removed_out=None):
    today = today or datetime.date.today()
    tracked = sync_core.ensure_tracked()
    print("Checking which tracked videos still have a file in the folder...")
    present = sync_core.scan_folder()
    gone = set(tracked) - set(present)
    if tracked and not present:
        print(
            f"{config.OUTPUT_DIR} has none of the {len(tracked)} tracked videos' files. "
            "Refusing to prune, since that would empty the playlist. Check the folder."
        )
        return 1

    try:
        title = api.playlist_title(playlist_id)
        items = api.playlist_items(playlist_id)
    except QuotaExceeded:
        print("The daily YouTube API quota is used up. Try again after midnight Pacific time.")
        return 1
    print(f'Playlist "{title}": {len(items)} videos.')

    in_playlist = {i["video_id"] for i in items}
    targets = find_targets(items, gone)
    # From here on the list is what pt2 holds now (files added or renamed by
    # hand included), plus the gone videos still waiting to be removed.
    # Gone videos that aren't in the playlist anymore need nothing; drop them.
    pending = gone & in_playlist
    sync_core.save_tracked({**present, **{v: tracked[v] for v in pending}})
    already_gone_online = gone - in_playlist
    if already_gone_online:
        sync_core.remove_playlist_tracked(already_gone_online)

    if not targets:
        print("No tracked video's file is missing from the folder. Nothing to remove.")
        return 0

    print(f"\nThese {len(targets)} videos had a file in the folder and it is gone:")
    for item in targets:
        print(f"  #{item['position'] + 1}  {item['title']}  [{item['video_id']}]")
    if online_backup:
        if getattr(api, "daily_quota", True):
            units = (len(items) + len(targets) + 1) * UNITS_PER_WRITE
            print(
                f"\nBackup + removal costs up to {units} API units (daily quota {DAILY_QUOTA}). "
                "If it runs out, run --prune again tomorrow to continue."
            )
        else:
            print("\nUsing your browser's YouTube login (no Google Cloud daily API quota limit).")
    if confirm(f"Type DELETE to back up the playlist and remove these {len(targets)} videos: ").strip() != "DELETE":
        print("Cancelled. Nothing was changed.")
        return 1

    save_local_backup(playlist_id, title, items)
    if online_backup:
        try:
            backup_online(api, playlist_id, title, items, today)
        except QuotaExceeded:
            print(
                "\nThe daily API quota ran out during the backup. Nothing was removed. "
                "Run --prune again after midnight Pacific time; it continues the same backup."
            )
            return 1
        except RuntimeError as err:
            print(f"\n{err}\nNothing was removed.")
            return 1

    deleted = []
    quota_hit = False
    for item in targets:
        try:
            api.delete_item(item["item_id"])
        except QuotaExceeded:
            quota_hit = True
            break
        except HttpError as err:
            if err.resp.status != 404:
                raise
            # Already removed (e.g. by hand on YouTube since we listed it).
        deleted.append(item)
        print(f"  Removed: {item['title']}")

    # Forget removed videos, so they download again if you re-add them later.
    # A video listed twice is forgotten only once all its entries are gone.
    still_listed = {i["video_id"] for i in targets if i not in deleted}
    removed = {i["video_id"] for i in deleted} - still_listed
    sync_core.remove_from_archive(removed)
    videos = sync_core.load_tracked()
    sync_core.save_tracked({k: v for k, v in videos.items() if k not in removed})
    sync_core.remove_playlist_tracked(removed)
    if removed_out is not None:
        removed_out.update(removed)

    if quota_hit:
        print(
            f"\nThe daily API quota ran out after removing {len(deleted)} of {len(targets)}. "
            "Run --prune again after midnight Pacific time to remove the rest."
        )
        return 1
    print(f"\nRemoved {len(deleted)} videos from \"{title}\".")
    return 0


def has_deleted_tracked(tracked=None):
    """Fast check whether any file recorded in tracked.json is missing from OUTPUT_DIR.

    Compares filenames case-insensitively (Windows NTFS/exFAT semantics). Also
    returns False when OUTPUT_DIR is completely empty/unmounted so we don't
    waste a YouTube API call or risk pruning when a drive is disconnected.
    """
    tracked = sync_core.load_tracked() if tracked is None else tracked
    if not tracked or not config.OUTPUT_DIR.is_dir():
        return False
    names_lower = {
        p.name.lower()
        for p in config.OUTPUT_DIR.iterdir()
        if p.is_file() and p.suffix.lower() in sync_core.AUDIO_EXTS
    }
    if not names_lower:
        return False
    return any(not ({f.lower() for f in files} & names_lower) for files in tracked.values())


def _login_for_provider(playlist_id, provider=None):
    url = config.PLAYLIST_URL or ""
    if provider == "spotify" or "open.spotify.com" in url or url.startswith("spotify:playlist:"):
        import spotify_api

        return spotify_api.login(playlist_id), "Spotify"
    from youtube_api import login

    return login(playlist_id), "YouTube"


def run_auto_under_lock(api_factory=None, playlist_id=None, today=None, removed_out=None, provider=None):
    """Automatically prune any tracked items whose local files were deleted from the folder.

    Must be called while holding sync_core.sync_lock(). Does nothing (zero network
    calls) when every tracked item still has its local file in OUTPUT_DIR.
    Saves a timestamped local JSON backup of the playlist to backups/ and removes
    the deleted tracks from the online YouTube or Spotify playlist automatically
    without prompting.
    """
    tracked = sync_core.ensure_tracked()
    if not has_deleted_tracked(tracked):
        return 0
    pl_id = playlist_id or sync_core.playlist_id(provider=provider)
    service_name = "Spotify" if provider == "spotify" else "YouTube"
    if api_factory is None:
        try:
            api, service_name = _login_for_provider(pl_id, provider=provider)
        except SystemExit as err:
            print(f"\nNote: tracked file(s) were deleted from {config.OUTPUT_DIR}, "
                  f"but online {service_name} playlist removal was skipped:\n  {err}")
            return 1
    else:
        api = api_factory(pl_id)
    print(f"\nDetected tracked file(s) deleted from the folder; updating online {service_name} playlist...")
    return run(
        api,
        pl_id,
        confirm=lambda _: "DELETE",
        today=today,
        online_backup=False,
        removed_out=removed_out,
    )


def main(yes=False, skip_confirm=False, provider=None):
    playlist_id = sync_core.playlist_id(provider=provider)
    api, _ = _login_for_provider(playlist_id, provider=provider)
    confirm = (lambda _: "DELETE") if (yes or skip_confirm) else input
    try:
        # Both change tracked.json and downloaded.txt.
        with sync_core.sync_lock():
            return run(api, playlist_id, confirm=confirm)
    except sync_core.SyncBusy:
        print("A sync is already running (the background service?). Try again when it finishes.")
        return 1
