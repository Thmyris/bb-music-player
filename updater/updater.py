r"""BarkBark Music Player Updater: 2-way sync for YouTube and Spotify playlists.

Usage:
    python updater\updater.py                           2-way sync all playlists
    python updater\updater.py --playlist NAME           2-way sync only one playlist
    python updater\updater.py --prune [--yes]           prune deleted files' items from playlist
    python updater\updater.py --retrack                 reset tracked files list from folder contents
    python updater\updater.py --status [--json]         show deps, logins, playlists, background task
    python updater\updater.py --check-deps [--json]     check Python packages and ffmpeg
    python updater\updater.py --install-deps            pip install updater requirements
    python updater\updater.py --data-dir DIR            override state directory
"""

import argparse
import importlib.util
import json
import shutil
import subprocess
import sys

import config


def check_deps():
    """Return dependency status dictionary without raising if packages are missing."""
    has_ytdlp = importlib.util.find_spec("yt_dlp") is not None
    has_mutagen = importlib.util.find_spec("mutagen") is not None
    has_ffmpeg = shutil.which("ffmpeg") is not None
    has_google_api = importlib.util.find_spec("googleapiclient") is not None
    return {
        "python": sys.executable,
        "python_version": f"{sys.version_info.major}.{sys.version_info.minor}.{sys.version_info.micro}",
        "yt_dlp": has_ytdlp,
        "mutagen": has_mutagen,
        "ffmpeg": has_ffmpeg,
        "google_api": has_google_api,
        "ready": bool(has_ytdlp and has_mutagen and has_ffmpeg),
    }


def install_deps():
    req = config.SCRIPTS_DIR / "requirements.txt"
    print(f"Installing Updater dependencies from {req}...", flush=True)
    proc = subprocess.run(
        [sys.executable, "-m", "pip", "install", "-r", str(req)],
        stdin=subprocess.DEVNULL,
        timeout=600,
    )
    return proc.returncode


def gather_status():
    import playlists
    import setup_logon
    import signin
    import spotify_auth

    yt_choice = signin.load()
    yt_oauth = config.CLIENT_SECRET_FILE.exists()
    sp_info = spotify_auth.status_info()
    entries = playlists.load_playlists()
    return {
        "data_dir": str(config.DATA_DIR),
        "deps": check_deps(),
        "youtube": {
            "signed_in": bool(yt_choice or yt_oauth),
            "method": "oauth" if yt_oauth else ("browser" if yt_choice else "none"),
            "label": yt_choice["label"] if yt_choice else ("Google OAuth" if yt_oauth else ""),
        },
        "spotify": sp_info,
        "service": setup_logon.status(check_task=True),
        "playlists": [
            {"name": e.name, "url": e.url, "folder": e.folder, "slug": e.slug, "provider": e.provider}
            for e in entries
        ],
    }


def main(argv=None):
    parser = argparse.ArgumentParser(
        description="2-way sync YouTube and Spotify playlists with local music folders."
    )
    parser.add_argument("--data-dir", help="override Updater state directory")
    parser.add_argument(
        "--playlist",
        metavar="NAME",
        help="only act on this playlist (name or number); default syncs all",
    )
    parser.add_argument(
        "--prune",
        action="store_true",
        help="remove from the online playlist the items you deleted locally (backs up first)",
    )
    parser.add_argument(
        "-y",
        "--yes",
        action="store_true",
        help="skip interactive DELETE prompt when running --prune",
    )
    parser.add_argument(
        "--retrack",
        action="store_true",
        help="start the tracked files list over from what is in the folder now",
    )
    parser.add_argument("--check-deps", action="store_true", help="check yt-dlp, mutagen, and ffmpeg")
    parser.add_argument("--install-deps", action="store_true", help="install requirements.txt packages")
    parser.add_argument("--status", action="store_true", help="show full Updater status")
    parser.add_argument("--json", action="store_true", help="output JSON for --status / --check-deps")
    args = parser.parse_args(argv)

    if args.data_dir:
        config.set_data_dir(args.data_dir)

    if args.check_deps:
        info = check_deps()
        if args.json:
            print(json.dumps(info))
        else:
            for k in ("yt_dlp", "mutagen", "ffmpeg"):
                print(f"{k}: {'OK' if info[k] else 'MISSING'}")
        return 0 if info["ready"] else 1

    if args.install_deps:
        return install_deps()

    if args.status:
        info = gather_status()
        if args.json:
            print(json.dumps(info, ensure_ascii=False))
        else:
            d = info["deps"]
            print(f"Data dir:   {info['data_dir']}")
            print(f"Deps:       yt-dlp={'OK' if d['yt_dlp'] else 'MISSING'}, mutagen={'OK' if d['mutagen'] else 'MISSING'}, ffmpeg={'OK' if d['ffmpeg'] else 'MISSING'}")
            print(f"YouTube:    {info['youtube']['label'] or 'not signed in'}")
            print(f"Spotify:    {info['spotify']['display_name'] or ('signed in' if info['spotify']['signed_in'] else 'not signed in')}")
            print(f"Service:    {'ON' if info['service']['installed'] else 'OFF'}")
            print(f"Playlists:  {len(info['playlists'])}")
        return 0

    deps = check_deps()
    if not deps["yt_dlp"] or not deps["mutagen"]:
        missing = [name for name, ok in (("yt-dlp", deps["yt_dlp"]), ("mutagen", deps["mutagen"])) if not ok]
        sys.exit(
            f"Missing required Python packages: {', '.join(missing)}. "
            "Run: python updater\\updater.py --install-deps"
        )

    import playlists
    import sync_core

    if args.retrack:
        try:
            entry = playlists.choose_playlist(args.playlist, action="retrack")
        except ValueError as err:
            sys.exit(str(err))
        if entry is None:
            return 0
        try:
            with sync_core.sync_lock():
                with playlists.activate(entry):
                    sync_core.retrack()
        except sync_core.SyncBusy as err:
            sys.exit(f"{err} (the background service?) Try again when it finishes.")
        return 0

    if args.prune:
        try:
            entry = playlists.choose_playlist(args.playlist, action="prune")
        except ValueError as err:
            sys.exit(str(err))
        if entry is None:
            return 0
        import prune

        try:
            with playlists.activate(entry):
                prune.main(skip_confirm=args.yes, provider=entry.provider)
        except sync_core.SyncBusy as err:
            sys.exit(f"{err} (the background service?) Try again when it finishes.")
        return 0

    if args.playlist:
        try:
            entry = playlists.choose_playlist(args.playlist, action="sync")
        except ValueError as err:
            sys.exit(str(err))
        if entry is None:
            return 0
        targets = [entry]
    else:
        targets = playlists.load_playlists()
        if not targets:
            print("No playlists configured yet. Add a YouTube or Spotify playlist in Updater.")
            return 0

    all_ok = True
    total_new = 0
    for i, entry in enumerate(targets, 1):
        if len(targets) > 1:
            print(f"\n=== [{i}/{len(targets)}] [{entry.provider.upper()}] {entry.name} ({entry.folder}) ===", flush=True)
        try:
            with playlists.activate(entry):
                count, ok = sync_core.sync(provider=entry.provider)
            total_new += count
            if not ok:
                all_ok = False
        except sync_core.SyncBusy as err:
            sys.exit(f"{err} (the background service?) Try again when it finishes.")
        except SystemExit as err:
            print(err, flush=True)
            all_ok = False
            if len(targets) == 1:
                raise
    if len(targets) > 1:
        print(f"\nAll playlists done: {total_new} new file(s) downloaded across {len(targets)} playlist(s).")
    return 0 if all_ok else 1


if __name__ == "__main__":
    sys.exit(main())
