r"""Rename the files in the folder whose names have characters some OS can't show or store.

Each run of them (/ \ : * ? < > |, control characters, and the lookalikes
yt-dlp and older tools put in their place: ／ ： ？ ｜ ⧸ ¦ ...) becomes "-",
quotes become ', and the same rule new downloads follow (sync_core.safe_filename).
files.json, the tracked list and the fingerprint cache follow the new names.
Every rename is written to logs/renamed_<date>.txt, so it can be undone by
hand; a later run reads those logs and starts from the original names, so a
changed rule is applied to the real title.

Usage:
    python updater\fix_filenames.py          rename
    python updater\fix_filenames.py --dry    only list what would be renamed
"""

import argparse
import datetime
import json
import sys
from pathlib import Path

import config
import sync_core


def originals():
    """{current name: name before any earlier run of this script renamed it}, from its logs.

    So a rule that changed since (quotes became ' instead of -) is applied to
    the original title, not to the name the old rule already made.
    """
    found = {}
    for log in sorted(config.LOG_DIR.glob("renamed_*.txt")):
        for line in log.read_text(encoding="utf-8").splitlines()[1:]:
            parts = line.split(" -> ")
            if len(parts) == 2 and not line.startswith("NOT renamed: "):
                old, new = parts
                found[new] = found.pop(old, old)
    return found


def new_names():
    """{old name: new name} for every file in the folder whose name isn't safe."""
    renames = {}
    before = originals()
    taken = {p.name.lower() for p in config.OUTPUT_DIR.iterdir()}
    for path in sorted(config.OUTPUT_DIR.iterdir()):
        if not path.is_file():
            continue
        # The extension is ".opus" etc.; only the part before it is a title.
        source = Path(before.get(path.name, path.name))
        stem, ext = (source.stem, source.suffix) if source.suffix else (source.name, "")
        safe = sync_core.safe_filename(stem)
        if safe + ext == path.name:
            continue
        # Its own name isn't taken: an earlier run may have given it this " (2)".
        taken.discard(path.name.lower())
        candidate, n = safe + ext, 1
        while candidate.lower() in taken:
            n += 1
            candidate = f"{safe} ({n}){ext}"
        taken.add(candidate.lower())
        if candidate != path.name:
            renames[path.name] = candidate
    return renames


def follow(renames):
    """Point files.json, tracked.json, parent_link_notes.json, removed_duplicates.json and fingerprints.json at the new names."""
    file_map = sync_core.load_file_map()
    if any(name in renames for name in file_map.values()):
        sync_core.save_file_map({vid: renames.get(name, name) for vid, name in file_map.items()})

    tracked = sync_core.load_tracked()
    if tracked and any(name in renames for names in tracked.values() for name in names):
        sync_core.save_tracked({vid: [renames.get(n, n) for n in names] for vid, names in tracked.items()})

    notes = sync_core.load_parent_notes()
    if notes:
        notes_changed = False
        for note in notes.values():
            if not isinstance(note, dict):
                continue
            if note.get("file") in renames:
                note["file"] = renames[note["file"]]
                notes_changed = True
            if isinstance(note.get("files"), list) and any(n in renames for n in note["files"]):
                note["files"] = [renames.get(n, n) for n in note["files"]]
                notes_changed = True
        if notes_changed:
            sync_core.save_parent_notes(notes)

    try:
        removed = json.loads(config.REMOVED_FILE.read_text(encoding="utf-8"))
    except (FileNotFoundError, ValueError):
        removed = None
    if isinstance(removed, list) and any(isinstance(e, dict) and e.get("kept") in renames for e in removed):
        for entry in removed:
            if isinstance(entry, dict) and entry.get("kept") in renames:
                entry["kept"] = renames[entry["kept"]]
        config.REMOVED_FILE.write_text(json.dumps(removed, indent=1, ensure_ascii=False), encoding="utf-8")

    try:
        cache = json.loads(config.FINGERPRINT_FILE.read_text(encoding="utf-8"))
    except (FileNotFoundError, ValueError):
        cache = None
    if cache and any(name in renames for name in cache):
        # The rename keeps size and mtime, so the cached fingerprints stay valid.
        cache = {renames.get(name, name): entry for name, entry in cache.items()}
        config.FINGERPRINT_FILE.write_text(json.dumps(cache), encoding="utf-8")


def run(dry=False):
    renames = new_names()
    if not renames:
        print("Every file name in the folder is fine.")
        return 0
    for old, new in renames.items():
        print(f"{old}\n  -> {new}")
    if dry:
        print(f"\n{len(renames)} file(s) would be renamed.")
        return 0

    done, failed = {}, []
    for old, new in renames.items():
        try:
            (config.OUTPUT_DIR / old).rename(config.OUTPUT_DIR / new)
            done[old] = new
        except OSError as err:   # open in a player, for example
            failed.append((old, err.strerror or str(err)))
    follow(done)

    config.LOG_DIR.mkdir(parents=True, exist_ok=True)
    stamp = datetime.datetime.now().strftime("%Y-%m-%d_%H%M%S")
    log = config.LOG_DIR / f"renamed_{stamp}.txt"
    lines = [f"Renamed in {config.OUTPUT_DIR} on {stamp} (old name -> new name)."]
    lines += [f"{old} -> {new}" for old, new in done.items()]
    lines += [f"NOT renamed: {old} ({why})" for old, why in failed]
    log.write_text("\n".join(lines) + "\n", encoding="utf-8")

    print(f"\nRenamed {len(done)} file(s). The list is in {log}.")
    if failed:
        print(f"{len(failed)} couldn't be renamed (open in another program?); run this again later:")
        for old, why in failed:
            print(f"  {old}: {why}")
        return 1
    return 0


def main():
    import playlists

    parser = argparse.ArgumentParser(description="Rename files with characters some OS can't handle.")
    parser.add_argument("--playlist", metavar="NAME", help="playlist name or number")
    parser.add_argument("--dry", action="store_true", help="only list what would be renamed")
    args = parser.parse_args()
    try:
        entry = playlists.choose_playlist(args.playlist, action="fix filenames in")
    except ValueError as err:
        print(err)
        return 1
    if entry is None:
        return 0
    try:
        with sync_core.sync_lock():
            with playlists.activate(entry):
                return run(args.dry)
    except sync_core.SyncBusy:
        print("A download is running (the logon checker?). Try again when it finishes.")
        return 1


if __name__ == "__main__":
    sys.exit(main())
