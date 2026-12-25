"""Windows-safe music library & playlist indexer for BarkBark Music Server.

- Walks music folders with os.scandir(), skipping symlinks and NTFS directory junctions.
- Indexes audio files (.mp3, .flac, .ogg, .oga, .opus, .m4a, .mp4, .aac, .wav).
- Discovers .m3u / .m3u8 playlists (and optional top-level folder playlists).
- Integrates embedded tag reading, ReplayGain cache lookup, and background ReplayGain 2.0 scanning.
"""
from __future__ import annotations

import hashlib
import math
import os
import threading
from dataclasses import dataclass
from typing import Dict, List, Optional, Tuple

from replaygain import ReplayGainCache, ReplayGainInfo, parse_audio_tags, scan_track

AUDIO_EXTENSIONS = {".mp3", ".flac", ".ogg", ".oga", ".opus", ".m4a", ".mp4", ".aac", ".wav"}
PLAYLIST_EXTENSIONS = {".m3u", ".m3u8"}


def _is_reparse_or_link(entry: os.DirEntry) -> bool:
    if entry.is_symlink():
        return True
    is_junction = getattr(entry, "is_junction", None)
    if callable(is_junction) and is_junction():
        return True
    try:
        st = entry.stat(follow_symlinks=False)
        tag = getattr(st, "st_reparse_tag", 0)
        if tag in (0xA000000C, 0xA0000003):
            return True
    except OSError:
        return True
    return False


def _track_id(rel_path: str) -> str:
    return hashlib.sha256(rel_path.replace("\\", "/").lower().encode("utf-8")).hexdigest()[:16]


def _playlist_id(name: str) -> str:
    return hashlib.sha256(name.strip().lower().encode("utf-8")).hexdigest()[:12]


@dataclass
class IndexedTrack:
    id: str
    title: str
    artist: str
    album: str
    relative_path: str
    abs_path: str
    size: int
    mtime: float
    replaygain: Optional[ReplayGainInfo] = None

    def to_manifest_dict(self) -> dict:
        d = {
            "id": self.id,
            "title": self.title,
            "artist": self.artist,
            "album": self.album,
            "relative_path": self.relative_path,
            "size": self.size,
            "mtime": self.mtime,
            "duration_ms": 0,
        }
        if self.replaygain is not None:
            d["replaygain"] = self.replaygain.to_dict()
        return d


@dataclass
class IndexedPlaylist:
    id: str
    name: str
    track_ids: List[str]

    def to_manifest_dict(self) -> dict:
        return {
            "id": self.id,
            "name": self.name,
            "track_ids": list(self.track_ids),
        }


class MusicLibrary:
    def __init__(
        self,
        music_dir: str,
        playlists_dir: Optional[str] = None,
        cache_path: Optional[str] = None,
        include_folder_playlists: bool = True,
    ):
        self.music_dir = os.path.abspath(music_dir)
        self.playlists_dir = os.path.abspath(playlists_dir) if playlists_dir else None
        self.include_folder_playlists = include_folder_playlists
        default_cache = os.path.join(os.path.dirname(os.path.abspath(__file__)), "rg_cache.json")
        self.rg_cache = ReplayGainCache(cache_path or default_cache)

        self._lock = threading.RLock()
        self._tracks: List[IndexedTrack] = []
        self._tracks_by_id: Dict[str, IndexedTrack] = {}
        self._playlists: List[IndexedPlaylist] = []
        self._scanning = False
        self._scan_thread: Optional[threading.Thread] = None

        self.refresh()

    @property
    def is_scanning(self) -> bool:
        with self._lock:
            return self._scanning

    def refresh(self) -> None:
        tracks: List[IndexedTrack] = []
        by_norm_abs: Dict[str, IndexedTrack] = {}
        by_norm_rel: Dict[str, IndexedTrack] = {}
        m3u_files: List[str] = []

        def walk(directory: str) -> None:
            try:
                with os.scandir(directory) as it:
                    entries = sorted(it, key=lambda e: e.name.lower())
            except OSError:
                return
            for entry in entries:
                if _is_reparse_or_link(entry):
                    continue
                if entry.is_dir(follow_symlinks=False):
                    if entry.name.startswith("."):
                        continue
                    walk(entry.path)
                elif entry.is_file(follow_symlinks=False):
                    ext = os.path.splitext(entry.name)[1].lower()
                    if ext in AUDIO_EXTENSIONS:
                        try:
                            st = entry.stat(follow_symlinks=False)
                        except OSError:
                            continue
                        rel = os.path.relpath(entry.path, self.music_dir).replace("\\", "/")
                        tid = _track_id(rel)
                        cached_rg = self.rg_cache.get(rel, st.st_size, st.st_mtime)
                        tags = parse_audio_tags(entry.path)
                        rg = cached_rg or tags.replaygain
                        title = tags.title or os.path.splitext(entry.name)[0]
                        track = IndexedTrack(
                            id=tid,
                            title=title,
                            artist=tags.artist,
                            album=tags.album,
                            relative_path=rel,
                            abs_path=os.path.abspath(entry.path),
                            size=st.st_size,
                            mtime=st.st_mtime,
                            replaygain=rg,
                        )
                        tracks.append(track)
                        by_norm_abs[os.path.normcase(track.abs_path)] = track
                        by_norm_rel[rel.lower()] = track
                    elif ext in PLAYLIST_EXTENSIONS:
                        m3u_files.append(entry.path)

        if os.path.isdir(self.music_dir):
            walk(self.music_dir)

        if self.playlists_dir and os.path.isdir(self.playlists_dir):
            try:
                with os.scandir(self.playlists_dir) as it:
                    for entry in sorted(it, key=lambda e: e.name.lower()):
                        if _is_reparse_or_link(entry) or not entry.is_file(follow_symlinks=False):
                            continue
                        if os.path.splitext(entry.name)[1].lower() in PLAYLIST_EXTENSIONS:
                            if entry.path not in m3u_files:
                                m3u_files.append(entry.path)
            except OSError:
                pass

        playlists: List[IndexedPlaylist] = []
        seen_pl_names = set()

        for m3u_path in m3u_files:
            pl_name = os.path.splitext(os.path.basename(m3u_path))[0]
            ids = self._parse_m3u(m3u_path, by_norm_abs, by_norm_rel)
            if ids:
                playlists.append(IndexedPlaylist(id=_playlist_id(pl_name), name=pl_name, track_ids=ids))
                seen_pl_names.add(pl_name.lower())

        if self.include_folder_playlists:
            folder_groups: Dict[str, List[str]] = {}
            for t in tracks:
                parts = t.relative_path.split("/")
                if len(parts) > 1:
                    top = parts[0]
                    folder_groups.setdefault(top, []).append(t.id)
            for folder_name, tids in sorted(folder_groups.items()):
                if folder_name.lower() not in seen_pl_names and tids:
                    playlists.append(
                        IndexedPlaylist(
                            id=_playlist_id("folder:" + folder_name),
                            name=folder_name,
                            track_ids=tids,
                        )
                    )

        with self._lock:
            self._tracks = tracks
            self._tracks_by_id = {t.id: t for t in tracks}
            self._playlists = playlists

    def _parse_m3u(
        self,
        m3u_path: str,
        by_norm_abs: Dict[str, IndexedTrack],
        by_norm_rel: Dict[str, IndexedTrack],
    ) -> List[str]:
        m3u_dir = os.path.dirname(os.path.abspath(m3u_path))
        result: List[str] = []
        try:
            with open(m3u_path, "r", encoding="utf-8-sig", errors="replace") as f:
                lines = f.readlines()
        except OSError:
            return result

        for raw in lines:
            line = raw.strip()
            if not line or line.startswith("#"):
                continue
            posix = line.replace("\\", "/")
            # 1. Exact relative match to music_dir
            t = by_norm_rel.get(posix.lstrip("./").lower())
            if t is None:
                # 2. Resolved relative to the m3u file's folder or absolute path
                cand = line if os.path.isabs(line) else os.path.join(m3u_dir, line)
                t = by_norm_abs.get(os.path.normcase(os.path.abspath(cand)))
            if t is not None:
                result.append(t.id)
        return result

    def get_track(self, track_id: str) -> Optional[IndexedTrack]:
        with self._lock:
            return self._tracks_by_id.get(track_id)

    @staticmethod
    def _send_to_recycle_bin(abs_path: str) -> Tuple[bool, str]:
        norm = os.path.normpath(os.path.abspath(abs_path))
        if not os.path.isfile(norm):
            return False, "Track file does not exist on PC."
        if os.name != "nt":
            return False, "Recycle Bin deletion is only supported on Windows."
        if len(norm) >= 260:
            return False, "Track path is 260+ characters (refused permanent delete)."
        import ctypes
        from ctypes import wintypes

        _64 = ctypes.sizeof(ctypes.c_void_p) == 8

        class _SHFILEOPSTRUCTW(ctypes.Structure):
            _pack_ = 8 if _64 else 1
            _fields_ = [
                ("hwnd", wintypes.HWND),
                ("wFunc", wintypes.UINT),
                ("pFrom", wintypes.LPCWSTR),
                ("pTo", wintypes.LPCWSTR),
                ("fFlags", wintypes.WORD),
                ("fAnyOperationsAborted", wintypes.BOOL),
                ("hNameMappings", ctypes.c_void_p),
                ("lpszProgressTitle", wintypes.LPCWSTR),
            ]

        shell32 = ctypes.WinDLL("shell32", use_last_error=True)
        shell32.SHFileOperationW.argtypes = [ctypes.POINTER(_SHFILEOPSTRUCTW)]
        shell32.SHFileOperationW.restype = ctypes.c_int
        p_buf = ctypes.create_unicode_buffer(norm + "\0")
        op = _SHFILEOPSTRUCTW()
        op.wFunc = 0x0003
        op.pFrom = ctypes.cast(p_buf, wintypes.LPCWSTR)
        op.fFlags = 0x0040 | 0x0010 | 0x0200 | 0x0004 | 0x0400 | 0x4000
        code = shell32.SHFileOperationW(ctypes.byref(op))
        if op.fAnyOperationsAborted or code != 0 or os.path.lexists(norm):
            return False, f"Recycle Bin move failed (code 0x{code:X})."
        return True, "Sent to Recycle Bin"

    def delete_track(self, track_id: str, recycler=None) -> Tuple[Optional[dict], int, str]:
        clean_id = (track_id or "").strip()
        if not clean_id:
            return None, 400, "Missing track ID."
        with self._lock:
            track = self._tracks_by_id.get(clean_id)
        if track is None:
            self.refresh()
            with self._lock:
                track = self._tracks_by_id.get(clean_id)
        if track is None:
            return None, 404, "Track not found in PC music library."
        root_real = os.path.realpath(self.music_dir)
        target_real = os.path.realpath(track.abs_path)
        try:
            if os.path.commonpath([root_real, target_real]) != root_real or not os.path.isfile(target_real):
                return None, 404, "Track file not found inside music folder."
        except ValueError:
            return None, 400, "Invalid track path."

        do_recycle = self._send_to_recycle_bin if recycler is None else recycler
        ok, detail = do_recycle(target_real)
        if not ok:
            return None, 500, detail

        with self._lock:
            self._tracks = [t for t in self._tracks if t.id != clean_id]
            self._tracks_by_id.pop(clean_id, None)
            self._playlists = [
                IndexedPlaylist(
                    id=pl.id,
                    name=pl.name,
                    track_ids=[tid for tid in pl.track_ids if tid != clean_id],
                )
                for pl in self._playlists
            ]
        return (
            {
                "ok": True,
                "deleted_id": clean_id,
                "title": track.title,
                "relative_path": track.relative_path,
                "status": f"Deleted '{track.title}' from PC music folder ({detail}).",
            },
            200,
            "",
        )

    def health(self) -> dict:
        with self._lock:
            rg_count = sum(1 for t in self._tracks if t.replaygain and t.replaygain.has_any_gain())
            return {
                "server": "BarkBark Music Server",
                "version": "0.10",
                "track_count": len(self._tracks),
                "playlist_count": len(self._playlists),
                "scanning_replaygain": self._scanning,
                "rg_scanned_count": rg_count,
            }

    def manifest(self) -> dict:
        self.refresh()
        with self._lock:
            return {
                "tracks": [t.to_manifest_dict() for t in self._tracks],
                "playlists": [p.to_manifest_dict() for p in self._playlists],
            }

    def scan_missing_replaygain_sync(self, album_gain: bool = False) -> int:
        """Synchronously scans tracks missing ReplayGain (track scan by default; optional album scan)."""
        with self._lock:
            if album_gain:
                albums_needing = {
                    (t.album.strip() or os.path.dirname(t.relative_path)).lower()
                    for t in self._tracks
                    if not (
                        t.replaygain
                        and t.replaygain.track_gain_db is not None
                        and t.replaygain.album_gain_db is not None
                    )
                }
                candidates = [
                    t
                    for t in self._tracks
                    if (
                        ((t.album.strip() or os.path.dirname(t.relative_path)).lower() in albums_needing)
                        if (t.album.strip() or os.path.dirname(t.relative_path))
                        else not (t.replaygain and t.replaygain.has_any_gain())
                    )
                ]
            else:
                candidates = [
                    t for t in self._tracks if not (t.replaygain and t.replaygain.track_gain_db is not None)
                ]
        scanned_tracks: List[Tuple[IndexedTrack, ReplayGainInfo]] = []
        for t in candidates:
            info = scan_track(t.abs_path)
            if info and info.has_any_gain():
                scanned_tracks.append((t, info))

        if not album_gain:
            updated = 0
            for t, info in scanned_tracks:
                prev_ag = t.replaygain.album_gain_db if t.replaygain else None
                prev_ap = t.replaygain.album_peak if t.replaygain else None
                final_rg = ReplayGainInfo(
                    track_gain_db=info.track_gain_db,
                    track_peak=info.track_peak,
                    album_gain_db=prev_ag,
                    album_peak=prev_ap,
                    source=info.source,
                )
                self.rg_cache.put(t.relative_path, t.size, t.mtime, final_rg)
                with self._lock:
                    if t.id in self._tracks_by_id:
                        self._tracks_by_id[t.id].replaygain = final_rg
                updated += 1
            return updated

        # Group by album (or parent folder) to compute Album Gain (energy-averaged) & Album Peak
        by_album: Dict[str, List[Tuple[IndexedTrack, ReplayGainInfo]]] = {}
        for t, info in scanned_tracks:
            key = (t.album.strip() or os.path.dirname(t.relative_path)).lower()
            by_album.setdefault(key, []).append((t, info))

        updated = 0
        for key, items in by_album.items():
            computed_ag = None
            computed_ap = None
            if key and len(items) > 1:
                gains = [it[1].track_gain_db for it in items if it[1].track_gain_db is not None]
                peaks = [it[1].track_peak for it in items if it[1].track_peak is not None]
                if gains:
                    # Energy-domain mean of track loudness -> album loudness
                    mean_lin = sum(10.0 ** (-g / 10.0) for g in gains) / len(gains)
                    computed_ag = round(-10.0 * math.log10(max(mean_lin, 1e-12)), 2)
                if peaks:
                    computed_ap = max(peaks)

            for t, info in items:
                final_rg = ReplayGainInfo(
                    track_gain_db=info.track_gain_db,
                    track_peak=info.track_peak,
                    album_gain_db=computed_ag if computed_ag is not None else info.track_gain_db,
                    album_peak=computed_ap if computed_ap is not None else info.track_peak,
                    source=info.source,
                )
                self.rg_cache.put(t.relative_path, t.size, t.mtime, final_rg)
                with self._lock:
                    if t.id in self._tracks_by_id:
                        self._tracks_by_id[t.id].replaygain = final_rg
                updated += 1
        return updated

    def start_background_scan(self, album_gain: bool = False) -> str:
        with self._lock:
            if self._scanning:
                return "ReplayGain scan already running"
            self._scanning = True

        def worker() -> None:
            try:
                self.refresh()
                self.scan_missing_replaygain_sync(album_gain=album_gain)
            finally:
                with self._lock:
                    self._scanning = False

        t = threading.Thread(target=worker, daemon=True, name="rg-scanner")
        self._scan_thread = t
        t.start()
        mode_label = "album + track" if album_gain else "track"
        return f"ReplayGain {mode_label} scan started"
