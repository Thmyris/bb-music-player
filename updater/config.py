"""Shared paths and settings for the BarkBark Music Player Updater.

Runtime state (configured playlists, download archive, file map, auth tokens,
logs, and backups) lives in the per-user data directory
`%LOCALAPPDATA%\\BBMusicPlayer\\updater` (or `$XDG_DATA_HOME/BBMusicPlayer/updater`
on non-Windows systems) so installed copies stay clean across app updates and
nothing personal is written inside the program folder.

Override the data directory with the `BB_UPDATER_DATA_DIR` environment variable
or `--data-dir` on the CLI.
"""

import json
import os
import sys
from pathlib import Path

# The updater scripts directory (updater/).
SCRIPTS_DIR = Path(__file__).resolve().parent
PROJECT_DIR = SCRIPTS_DIR


def default_data_dir() -> Path:
    """Per-user writable state directory for the Updater."""
    env_override = os.environ.get("BB_UPDATER_DATA_DIR", "").strip()
    if env_override:
        return Path(env_override)
    if sys.platform == "win32":
        base = os.environ.get("LOCALAPPDATA", "").strip()
        if base:
            return Path(base) / "BBMusicPlayer" / "updater"
        return Path.home() / "AppData" / "Local" / "BBMusicPlayer" / "updater"
    xdg = os.environ.get("XDG_DATA_HOME", "").strip()
    base_path = Path(xdg) if xdg else (Path.home() / ".local" / "share")
    return base_path / "BBMusicPlayer" / "updater"


DATA_DIR = default_data_dir()

# Optional fallback URL for single-playlist CLI usage (left blank by default;
# playlists are configured in playlists.json via the Updater UI or CLI).
PLAYLIST_URL = ""

# Default audio folder if a user picks no custom folder.
DEFAULT_OUTPUT_DIR = Path.home() / "Music" / "BBMusicPlayer"

# Multi-playlist configuration (managed by playlists.py / Updater UI).
PLAYLISTS_FILE = DATA_DIR / "playlists.json"
PLAYLISTS_STATE_DIR = DATA_DIR / "playlists"
FOLDER_FILE = DATA_DIR / "folder.json"


def _chosen_folder():
    try:
        data = json.loads(FOLDER_FILE.read_text(encoding="utf-8"))
        folder = data.get("folder") or data.get("pt2")
    except (FileNotFoundError, ValueError, KeyError, TypeError, AttributeError):
        return DEFAULT_OUTPUT_DIR
    return Path(folder) if isinstance(folder, str) and folder else DEFAULT_OUTPUT_DIR


OUTPUT_DIR = _chosen_folder()

# Per-playlist state files (retargeted by playlists.activate() for each playlist).
ARCHIVE_FILE = DATA_DIR / "downloaded.txt"
FILE_MAP_FILE = DATA_DIR / "files.json"
TRACKED_FILE = DATA_DIR / "tracked.json"
DEAD_FILE = DATA_DIR / "dead.json"
PARENT_NOTES_FILE = DATA_DIR / "parent_link_notes.json"
DUPLICATES_DIR = DATA_DIR / "duplicates"
FINGERPRINT_FILE = DATA_DIR / "fingerprints.json"
REMOVED_FILE = DATA_DIR / "removed_duplicates.json"
BACKUP_DIR = DATA_DIR / "backups"

# Shared lock, logs, and account credentials.
LOCK_FILE = DATA_DIR / "sync.lock"
CLIENT_SECRET_FILE = DATA_DIR / "client_secret.json"
TOKEN_FILE = DATA_DIR / "token.json"
SIGNIN_FILE = DATA_DIR / "signin.json"
SPOTIFY_AUTH_FILE = DATA_DIR / "spotify_auth.json"
SPOTIFY_TOKEN_FILE = DATA_DIR / "spotify_token.json"
LOG_DIR = DATA_DIR / "logs"


def set_data_dir(path) -> Path:
    """Point all shared Updater state files at `path`."""
    global DATA_DIR, PLAYLISTS_FILE, PLAYLISTS_STATE_DIR, FOLDER_FILE
    global ARCHIVE_FILE, FILE_MAP_FILE, TRACKED_FILE, DEAD_FILE
    global PARENT_NOTES_FILE, DUPLICATES_DIR, FINGERPRINT_FILE, REMOVED_FILE
    global BACKUP_DIR, LOCK_FILE, CLIENT_SECRET_FILE, TOKEN_FILE, SIGNIN_FILE
    global SPOTIFY_AUTH_FILE, SPOTIFY_TOKEN_FILE, LOG_DIR

    DATA_DIR = Path(path)
    PLAYLISTS_FILE = DATA_DIR / "playlists.json"
    PLAYLISTS_STATE_DIR = DATA_DIR / "playlists"
    FOLDER_FILE = DATA_DIR / "folder.json"
    ARCHIVE_FILE = DATA_DIR / "downloaded.txt"
    FILE_MAP_FILE = DATA_DIR / "files.json"
    TRACKED_FILE = DATA_DIR / "tracked.json"
    DEAD_FILE = DATA_DIR / "dead.json"
    PARENT_NOTES_FILE = DATA_DIR / "parent_link_notes.json"
    DUPLICATES_DIR = DATA_DIR / "duplicates"
    FINGERPRINT_FILE = DATA_DIR / "fingerprints.json"
    REMOVED_FILE = DATA_DIR / "removed_duplicates.json"
    BACKUP_DIR = DATA_DIR / "backups"
    LOCK_FILE = DATA_DIR / "sync.lock"
    CLIENT_SECRET_FILE = DATA_DIR / "client_secret.json"
    TOKEN_FILE = DATA_DIR / "token.json"
    SIGNIN_FILE = DATA_DIR / "signin.json"
    SPOTIFY_AUTH_FILE = DATA_DIR / "spotify_auth.json"
    SPOTIFY_TOKEN_FILE = DATA_DIR / "spotify_token.json"
    LOG_DIR = DATA_DIR / "logs"
    return DATA_DIR


def ensure_data_dir() -> Path:
    """Create DATA_DIR if it doesn't exist yet."""
    DATA_DIR.mkdir(parents=True, exist_ok=True)
    return DATA_DIR
