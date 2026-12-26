r"""Manage synced YouTube and Spotify playlists and their attached local folders.

Each entry in playlists.json maps a playlist URL to a local folder:
    [{"name": "gym", "url": "https://...", "folder": "D:\\Music\\gym", "provider": "youtube", ...}]

Every playlist gets its own isolated state directory under
`<DATA_DIR>/playlists/<slug>/` (unless `root_state: true` is explicitly set
for a migrated legacy entry).

Usage:
    python updater\playlists.py                                 interactive menu
    python updater\playlists.py list [--json]                   list configured playlists
    python updater\playlists.py add <name> <url> <dir>          add a YouTube or Spotify playlist
    python updater\playlists.py remove <name>                   remove a playlist from sync
    python updater\playlists.py edit <name> [--url U] [--folder D]
"""

from __future__ import annotations

import argparse
import json
import os
import re
import sys
from contextlib import contextmanager
from dataclasses import asdict, dataclass
from pathlib import Path
from typing import List, Optional, Tuple
from urllib.parse import parse_qs, urlparse

import config
import spotify_api
import sync_core

_BARE_YT_LIST_ID = re.compile(r"^[A-Za-z0-9_-]{10,}$")
_SLUG_BAD = re.compile(r"[^a-z0-9._-]+")

_CONFIG_ATTRS = (
    "PLAYLIST_URL",
    "OUTPUT_DIR",
    "ARCHIVE_FILE",
    "FILE_MAP_FILE",
    "TRACKED_FILE",
    "DEAD_FILE",
    "PARENT_NOTES_FILE",
    "DUPLICATES_DIR",
    "FINGERPRINT_FILE",
    "REMOVED_FILE",
    "BACKUP_DIR",
)


@dataclass
class PlaylistEntry:
    name: str
    url: str
    folder: str
    slug: str = ""
    provider: str = ""
    root_state: bool = False

    def __post_init__(self):
        self.name = self.name.strip()
        if not self.slug:
            self.slug = slugify_name(self.name)
        if not self.provider:
            self.provider = detect_provider(self.url)


def slugify_name(name: str) -> str:
    slug = _SLUG_BAD.sub("-", name.strip().lower()).strip(".-")
    return slug or "playlist"


def detect_provider(url: str) -> str:
    """Return 'spotify' or 'youtube' based on the playlist URL/URI."""
    if spotify_api.parse_playlist_id(url):
        return "spotify"
    return "youtube"


def validate_playlist_url(raw: str) -> Tuple[str, str]:
    """Validate and normalize a YouTube or Spotify playlist URL (or bare YouTube ID).

    Returns (provider, normalized_url).
    """
    text = raw.strip()
    if len(text) >= 2 and text[0] == text[-1] and text[0] in "\"'":
        text = text[1:-1].strip()
    if not text:
        raise ValueError("Playlist URL can't be empty.")

    sp_id = spotify_api.parse_playlist_id(text)
    if sp_id:
        return "spotify", spotify_api.normalize_playlist_url(sp_id)

    if _BARE_YT_LIST_ID.fullmatch(text) and not text.lower().startswith("http"):
        return "youtube", f"https://www.youtube.com/playlist?list={text}"

    parsed = urlparse(text)
    ids = parse_qs(parsed.query).get("list")
    if not ids or not ids[0].strip():
        raise ValueError(
            "Enter a YouTube playlist URL (containing list=...), a YouTube playlist ID, "
            f"or a Spotify playlist URL/URI (got: {text})"
        )
    return "youtube", f"https://www.youtube.com/playlist?list={ids[0].strip()}"


def parse_folder(text: str) -> Optional[Path]:
    """Parse a typed or pasted folder path literally, rejecting invalid Windows chars."""
    text = text.strip()
    if len(text) >= 2 and text[0] == text[-1] and text[0] in "\"'":
        text = text[1:-1].strip()
    if not text:
        return None
    bad = sorted(set('<>"|?*') & set(text))
    if sys.platform == "win32":
        if ":" in text[2:]:
            bad.append(": (except after the drive letter)")
        if any(ord(c) < 32 for c in text):
            bad.append("control characters")
        if bad:
            raise ValueError(f"A Windows path can't contain {' '.join(bad)}.")
        if re.fullmatch(r"[A-Za-z]:", text):
            text += "\\"
    path = Path(text)
    if not path.is_absolute():
        path = config.DATA_DIR / path
    return Path(os.path.abspath(path))


def same_folder(a, b) -> bool:
    return os.path.normcase(os.path.abspath(a)) == os.path.normcase(os.path.abspath(b))


def load_playlists() -> List[PlaylistEntry]:
    """Return all configured playlists. Returns [] if none have been added yet."""
    if not config.PLAYLISTS_FILE.exists():
        if config.PLAYLIST_URL.strip():
            provider, norm_url = validate_playlist_url(config.PLAYLIST_URL)
            return [
                PlaylistEntry(
                    name="default",
                    url=norm_url,
                    folder=str(config._chosen_folder()),
                    slug="default",
                    provider=provider,
                    root_state=True,
                )
            ]
        return []
    try:
        raw = json.loads(config.PLAYLISTS_FILE.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return []
    if not isinstance(raw, list):
        return []
    entries: List[PlaylistEntry] = []
    for item in raw:
        if not isinstance(item, dict):
            continue
        name = str(item.get("name", "")).strip()
        url = str(item.get("url", "")).strip()
        folder = str(item.get("folder", "")).strip()
        if not (name and url and folder):
            continue
        provider = str(item.get("provider", "")).strip().lower() or detect_provider(url)
        entries.append(
            PlaylistEntry(
                name=name,
                url=url,
                folder=folder,
                slug=str(item.get("slug", "")).strip() or slugify_name(name),
                provider=provider,
                root_state=bool(item.get("root_state", False)),
            )
        )
    return entries


def save_playlists(entries: List[PlaylistEntry]) -> None:
    config.ensure_data_dir()
    payload = [asdict(e) for e in entries]
    config.PLAYLISTS_FILE.write_text(
        json.dumps(payload, indent=2, ensure_ascii=False) + "\n",
        encoding="utf-8",
    )


def state_dir_for(entry: PlaylistEntry) -> Path:
    if entry.root_state:
        return config.DATA_DIR
    return config.PLAYLISTS_STATE_DIR / entry.slug


@contextmanager
def activate(entry: PlaylistEntry):
    """Temporarily point config.* at this playlist's URL, output folder, and state files."""
    saved = {attr: getattr(config, attr) for attr in _CONFIG_ATTRS}
    sdir = state_dir_for(entry)
    sdir.mkdir(parents=True, exist_ok=True)
    config.PLAYLIST_URL = entry.url
    config.OUTPUT_DIR = Path(entry.folder)
    config.ARCHIVE_FILE = sdir / "downloaded.txt"
    config.FILE_MAP_FILE = sdir / "files.json"
    config.TRACKED_FILE = sdir / "tracked.json"
    config.DEAD_FILE = sdir / "dead.json"
    config.PARENT_NOTES_FILE = sdir / "parent_link_notes.json"
    config.DUPLICATES_DIR = sdir / "duplicates"
    config.FINGERPRINT_FILE = sdir / "fingerprints.json"
    config.REMOVED_FILE = sdir / "removed_duplicates.json"
    config.BACKUP_DIR = sdir / "backups"
    try:
        yield entry
    finally:
        for attr, val in saved.items():
            setattr(config, attr, val)


def find_playlist(entries: List[PlaylistEntry], selector: str) -> PlaylistEntry:
    """Find a playlist by name (case-insensitive) or 1-based number."""
    sel = selector.strip()
    if sel.isdigit():
        idx = int(sel) - 1
        if 0 <= idx < len(entries):
            return entries[idx]
    low = sel.lower()
    for entry in entries:
        if entry.name.lower() == low or entry.slug.lower() == low:
            return entry
    names = ", ".join(e.name for e in entries) or "(none)"
    raise ValueError(f"Unknown playlist {selector!r}. Configured playlists: {names}")


def choose_playlist(selector: Optional[str] = None, ask=input, action: str = "use") -> Optional[PlaylistEntry]:
    """Return the selected playlist: auto-selects when only 1 is configured, else prompts."""
    entries = load_playlists()
    if not entries:
        print("No playlists configured yet. Add a YouTube or Spotify playlist first.")
        return None
    if selector:
        return find_playlist(entries, selector)
    if len(entries) == 1:
        return entries[0]
    print(f"Which playlist do you want to {action}?")
    for i, e in enumerate(entries, 1):
        print(f"  {i}  [{e.provider.upper()}] {e.name}  ->  {e.folder}")
    raw = ask("Number or name (Enter to cancel): ").strip()
    if not raw:
        print("Cancelled.")
        return None
    try:
        return find_playlist(entries, raw)
    except ValueError as err:
        print(err)
        return None


def _unique_slug(base: str, entries: List[PlaylistEntry]) -> str:
    taken = {e.slug.lower() for e in entries}
    slug = slugify_name(base)
    if slug.lower() not in taken:
        return slug
    n = 2
    while f"{slug}-{n}".lower() in taken:
        n += 1
    return f"{slug}-{n}"


def add_playlist(name: str, url: str, folder: str, create_folder: bool = True) -> PlaylistEntry:
    """Add a new (name, YouTube/Spotify URL, local folder) entry and save playlists.json."""
    name = name.strip()
    if not name:
        raise ValueError("Playlist name can't be empty.")
    provider, norm_url = validate_playlist_url(url)
    path = parse_folder(folder)
    if path is None:
        raise ValueError("Folder path can't be empty.")
    if path.exists() and not path.is_dir():
        raise ValueError(f"{path} is a file, not a folder.")

    entries = load_playlists()
    if any(e.name.lower() == name.lower() for e in entries):
        raise ValueError(f"A playlist named {name!r} already exists.")
    for existing in entries:
        if same_folder(existing.folder, path):
            raise ValueError(f"Folder {path} is already attached to playlist {existing.name!r}.")

    if create_folder:
        path.mkdir(parents=True, exist_ok=True)

    entry = PlaylistEntry(
        name=name,
        url=norm_url,
        folder=str(path),
        slug=_unique_slug(name, entries),
        provider=provider,
        root_state=False,
    )
    entries.append(entry)
    save_playlists(entries)
    return entry


def edit_playlist(selector: str, new_url: Optional[str] = None, new_folder: Optional[str] = None) -> PlaylistEntry:
    """Edit a playlist's URL and/or local folder."""
    entries = load_playlists()
    target = find_playlist(entries, selector)
    folder_changed = False
    if new_url:
        provider, norm_url = validate_playlist_url(new_url)
        target.provider = provider
        target.url = norm_url
    if new_folder:
        path = parse_folder(new_folder)
        if path is None:
            raise ValueError("Folder path can't be empty.")
        if path.exists() and not path.is_dir():
            raise ValueError(f"{path} is a file, not a folder.")
        for other in entries:
            if other is not target and same_folder(other.folder, path):
                raise ValueError(f"Folder {path} is already attached to playlist {other.name!r}.")
        if not same_folder(target.folder, path):
            path.mkdir(parents=True, exist_ok=True)
            target.folder = str(path)
            folder_changed = True
    save_playlists(entries)
    if folder_changed:
        with activate(target):
            config.TRACKED_FILE.unlink(missing_ok=True)
            present = sync_core.scan_folder()
            sync_core.save_tracked(present)
    return target


def remove_playlist(selector: str) -> PlaylistEntry:
    """Remove a playlist from playlists.json (never deletes local audio files)."""
    entries = load_playlists()
    if not entries:
        raise ValueError("No playlists are configured.")
    target = find_playlist(entries, selector)
    remaining = [e for e in entries if e is not target]
    save_playlists(remaining)
    return target


def print_list(entries: Optional[List[PlaylistEntry]] = None) -> None:
    entries = load_playlists() if entries is None else entries
    if not entries:
        print("No playlists configured yet.")
        return
    print(f"Configured playlists ({len(entries)}):")
    for i, e in enumerate(entries, 1):
        print(f"  {i}  [{e.provider.upper()}] {e.name}")
        print(f"       Folder: {e.folder}")
        print(f"       URL:    {e.url}")


def interactive_menu(ask=input) -> int:
    while True:
        entries = load_playlists()
        print()
        print_list(entries)
        print()
        print("  A  Add a YouTube or Spotify playlist + folder")
        print("  E  Edit a playlist's URL or folder")
        print("  R  Remove a playlist from sync (keeps local files)")
        print("  Q  Back")
        pick = ask("Choose A, E, R or Q: ").strip().lower()
        if pick in ("", "q"):
            return 0
        if pick == "a":
            _interactive_add(ask)
        elif pick == "e":
            _interactive_edit(ask)
        elif pick == "r":
            _interactive_remove(ask)
        else:
            print(f"{pick!r} isn't one of the options.")


def _interactive_add(ask=input) -> bool:
    name = ask("Short name for this playlist (e.g. gym, lofi): ").strip()
    if not name:
        print("Cancelled.")
        return False
    raw_url = ask("YouTube or Spotify playlist URL (or YouTube playlist ID): ").strip()
    if not raw_url:
        print("Cancelled.")
        return False
    try:
        provider, norm_url = validate_playlist_url(raw_url)
    except ValueError as err:
        print(err)
        return False
    raw_folder = ask("Local folder for its audio files: ").strip()
    if not raw_folder:
        print("Cancelled.")
        return False
    try:
        path = parse_folder(raw_folder)
    except ValueError as err:
        print(err)
        return False

    print(f"\nName:     {name}")
    print(f"Provider: {provider.upper()}")
    print(f"URL:      {norm_url}")
    print(f"Folder:   {path}" + (" (will be created)" if not path.exists() else ""))
    if ask("Add this playlist? (y/N): ").strip().lower() != "y":
        print("Nothing changed.")
        return False
    try:
        entry = add_playlist(name, norm_url, str(path))
    except (ValueError, OSError) as err:
        print(f"Couldn't add playlist: {err}")
        return False
    print(f"Added {entry.provider.upper()} playlist '{entry.name}' -> {entry.folder}.")
    return True


def _interactive_edit(ask=input) -> bool:
    entry = choose_playlist(ask=ask, action="edit")
    if entry is None:
        return False
    print(f"\nEditing '{entry.name}':")
    print(f"  Current URL:    {entry.url}")
    print(f"  Current folder: {entry.folder}")
    new_url = ask("New URL (Enter to keep current): ").strip()
    new_folder_raw = ask("New folder (Enter to keep current): ").strip()
    if not new_url and not new_folder_raw:
        print("Nothing changed.")
        return False
    try:
        updated = edit_playlist(entry.name, new_url=new_url or None, new_folder=new_folder_raw or None)
    except (ValueError, OSError) as err:
        print(err)
        return False
    print(f"Updated '{updated.name}' -> {updated.folder} ({updated.provider.upper()}: {updated.url}).")
    return True


def _interactive_remove(ask=input) -> bool:
    entry = choose_playlist(ask=ask, action="remove from sync")
    if entry is None:
        return False
    print(f"\nRemove '{entry.name}' ({entry.folder}) from sync?")
    print("Your local audio files in that folder will NOT be touched.")
    if ask("Remove? (y/N): ").strip().lower() != "y":
        print("Nothing changed.")
        return False
    try:
        remove_playlist(entry.name)
    except ValueError as err:
        print(err)
        return False
    print(f"Removed '{entry.name}' from sync. Local files in {entry.folder} were kept.")
    return True


def main():
    parser = argparse.ArgumentParser(description="Manage synced YouTube and Spotify playlists and their folders.")
    parser.add_argument("--data-dir", help="override Updater data directory")
    sub = parser.add_subparsers(dest="cmd")

    p_list = sub.add_parser("list", help="list configured playlists")
    p_list.add_argument("--json", action="store_true", help="output JSON")

    p_add = sub.add_parser("add", help="add a YouTube or Spotify playlist and folder")
    p_add.add_argument("name", help="short name for the playlist")
    p_add.add_argument("url", help="YouTube/Spotify playlist URL or YouTube ID")
    p_add.add_argument("folder", help="local folder path for downloaded audio")
    p_add.add_argument("--json", action="store_true", help="output JSON")

    p_edit = sub.add_parser("edit", help="edit a playlist's URL or folder")
    p_edit.add_argument("name", help="playlist name or number")
    p_edit.add_argument("--url", help="new playlist URL")
    p_edit.add_argument("--folder", help="new local folder path")
    p_edit.add_argument("--json", action="store_true", help="output JSON")

    p_rm = sub.add_parser("remove", help="remove a playlist from sync (keeps local files)")
    p_rm.add_argument("name", help="playlist name or number")
    p_rm.add_argument("--json", action="store_true", help="output JSON")

    args = parser.parse_args()
    if args.data_dir:
        config.set_data_dir(args.data_dir)

    if args.cmd == "list":
        entries = load_playlists()
        if args.json:
            print(json.dumps([asdict(e) for e in entries], ensure_ascii=False))
        else:
            print_list(entries)
        return 0
    if args.cmd == "add":
        try:
            with sync_core.sync_lock():
                entry = add_playlist(args.name, args.url, args.folder)
        except sync_core.SyncBusy:
            msg = "A sync is currently running. Try again when it finishes."
            print(json.dumps({"ok": False, "message": msg}) if args.json else msg)
            return 1
        except (ValueError, OSError) as err:
            print(json.dumps({"ok": False, "message": str(err)}) if args.json else f"Couldn't add playlist: {err}")
            return 1
        if args.json:
            print(json.dumps({"ok": True, "entry": asdict(entry)}, ensure_ascii=False))
        else:
            print(f"Added {entry.provider.upper()} playlist '{entry.name}' -> {entry.folder} ({entry.url})")
        return 0
    if args.cmd == "edit":
        try:
            with sync_core.sync_lock():
                updated = edit_playlist(args.name, new_url=args.url, new_folder=args.folder)
        except sync_core.SyncBusy:
            msg = "A sync is currently running. Try again when it finishes."
            print(json.dumps({"ok": False, "message": msg}) if args.json else msg)
            return 1
        except (ValueError, OSError) as err:
            print(json.dumps({"ok": False, "message": str(err)}) if args.json else str(err))
            return 1
        if args.json:
            print(json.dumps({"ok": True, "entry": asdict(updated)}, ensure_ascii=False))
        else:
            print(f"Updated '{updated.name}' -> {updated.folder} ({updated.url})")
        return 0
    if args.cmd == "remove":
        try:
            with sync_core.sync_lock():
                removed = remove_playlist(args.name)
        except sync_core.SyncBusy:
            msg = "A sync is currently running. Try again when it finishes."
            print(json.dumps({"ok": False, "message": msg}) if args.json else msg)
            return 1
        except ValueError as err:
            print(json.dumps({"ok": False, "message": str(err)}) if args.json else str(err))
            return 1
        if args.json:
            print(json.dumps({"ok": True, "removed": asdict(removed)}, ensure_ascii=False))
        else:
            print(f"Removed '{removed.name}' from sync. Local files in {removed.folder} were kept.")
        return 0

    try:
        with sync_core.sync_lock():
            return interactive_menu()
    except sync_core.SyncBusy:
        print("A sync is currently running. Try again when it finishes.")
        return 1


if __name__ == "__main__":
    sys.exit(main())
