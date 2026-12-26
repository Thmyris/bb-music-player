"""ReplayGain 2.0 (EBU R128 @ -18 LUFS) scanner and in-place tag writer.

Adapted from BB Jarvis's ReplayGain implementation:
- Scans audio via ffmpeg's `ebur128=peak=true` filter calibrated to -18.0 LUFS.
- Writes Track + Album ReplayGain tags in-place with mutagen (preserving audio,
  cover art, and existing metadata), including Opus R128_TRACK_GAIN / R128_ALBUM_GAIN.
"""

from __future__ import annotations

import math
import os
import re
import shutil
import subprocess
from dataclasses import dataclass
from pathlib import Path
from typing import Iterable, List, Optional, Tuple

RG_REFERENCE_LUFS = -18.0

SUPPORTED_WRITE_EXTS = {".opus", ".ogg", ".oga", ".flac", ".mp3", ".m4a", ".mp4"}

_RE_INTEGRATED = re.compile(r"Summary:.*?Integrated loudness:\s*I:\s*([+-]?\d+(?:\.\d+)?)\s*LUFS", re.S)
_RE_TRUE_PEAK = re.compile(r"True peak:\s*Peak:\s*([+-]?\d+(?:\.\d+)?)\s*dBFS", re.S)
_RE_SAMPLE_PEAK = re.compile(r"Sample peak:\s*Peak:\s*([+-]?\d+(?:\.\d+)?)\s*dBFS", re.S)


@dataclass
class ReplayGainInfo:
    track_gain_db: Optional[float] = None
    track_peak: Optional[float] = None
    album_gain_db: Optional[float] = None
    album_peak: Optional[float] = None
    source: str = "ffmpeg-ebur128"


def scan_file_ffmpeg(path: str | Path, timeout: int = 120) -> Optional[ReplayGainInfo]:
    """Scan a track with ffmpeg's EBU R128 filter calibrated to -18.0 LUFS + True Peak."""
    ffmpeg = shutil.which("ffmpeg")
    if not ffmpeg:
        return None
    cmd = [
        ffmpeg,
        "-nostdin",
        "-hide_banner",
        "-i",
        str(path),
        "-filter_complex",
        "ebur128=peak=true",
        "-f",
        "null",
        "-",
    ]
    try:
        proc = subprocess.run(
            cmd,
            stdin=subprocess.DEVNULL,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.PIPE,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=timeout,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
        )
    except (subprocess.TimeoutExpired, OSError):
        return None

    out = proc.stderr or ""
    m_i = _RE_INTEGRATED.search(out)
    if not m_i:
        return None
    integrated_lufs = float(m_i.group(1))
    gain_db = max(-30.0, min(30.0, RG_REFERENCE_LUFS - integrated_lufs))

    m_peak = _RE_TRUE_PEAK.search(out) or _RE_SAMPLE_PEAK.search(out)
    peak_linear = None
    if m_peak:
        peak_dbfs = float(m_peak.group(1))
        peak_linear = round(10.0 ** (peak_dbfs / 20.0), 6)

    return ReplayGainInfo(
        track_gain_db=round(gain_db, 2),
        track_peak=peak_linear,
        source="ffmpeg-ebur128",
    )


def compute_album_gain(infos: Iterable[ReplayGainInfo]) -> Tuple[Optional[float], Optional[float]]:
    """Compute energy-mean album gain (dB) and max album peak across tracks."""
    items = list(infos)
    gains = [rg.track_gain_db for rg in items if rg.track_gain_db is not None]
    peaks = [rg.track_peak for rg in items if rg.track_peak is not None]

    album_gain = None
    if len(gains) > 1:
        mean_lin = sum(10.0 ** (-g / 10.0) for g in gains) / len(gains)
        album_gain = round(-10.0 * math.log10(max(mean_lin, 1e-12)), 2)
    elif len(gains) == 1:
        album_gain = gains[0]

    album_peak = max(peaks) if peaks else None
    return album_gain, album_peak


def write_replaygain_tags(path: str | Path, info: ReplayGainInfo) -> bool:
    """Write ReplayGain 2.0 tags in-place using mutagen (preserves audio & cover art).

    Returns True if written to the file, False for unsupported formats or on error.
    """
    path_str = str(path)
    ext = os.path.splitext(path_str)[1].lower()
    if ext not in SUPPORTED_WRITE_EXTS:
        return False
    try:
        import mutagen
        from mutagen.id3 import ID3, ID3NoHeaderError, TXXX
        from mutagen.mp4 import MP4, AtomDataType, MP4FreeForm
    except ImportError:
        return False

    rg_pairs: List[Tuple[str, str]] = []
    if info.track_gain_db is not None:
        rg_pairs.append(("REPLAYGAIN_TRACK_GAIN", f"{info.track_gain_db:+.2f} dB"))
    if info.track_peak is not None:
        rg_pairs.append(("REPLAYGAIN_TRACK_PEAK", f"{info.track_peak:.6f}"))
    if info.album_gain_db is not None:
        rg_pairs.append(("REPLAYGAIN_ALBUM_GAIN", f"{info.album_gain_db:+.2f} dB"))
    if info.album_peak is not None:
        rg_pairs.append(("REPLAYGAIN_ALBUM_PEAK", f"{info.album_peak:.6f}"))
    if not rg_pairs:
        return False

    try:
        if ext == ".mp3":
            try:
                id3 = ID3(path_str)
            except ID3NoHeaderError:
                id3 = ID3()
            target_keys = {k.upper() for k, _ in rg_pairs}
            for frame_key in list(id3.keys()):
                if frame_key.startswith("TXXX:"):
                    desc = frame_key.split(":", 1)[1].strip().upper()
                    if desc in target_keys:
                        del id3[frame_key]
            for k, v in rg_pairs:
                id3.add(TXXX(encoding=3, desc=k, text=[v]))
            id3.save(path_str, v2_version=3)
            return True

        if ext in (".m4a", ".mp4"):
            mp4 = MP4(path_str)
            if mp4.tags is None:
                mp4.add_tags()
            for k, v in rg_pairs:
                lname = k.lower()
                full_lower = f"----:com.apple.itunes:{lname}"
                for existing in list(mp4.tags.keys()):
                    if existing.lower() == full_lower:
                        del mp4.tags[existing]
                mp4.tags[f"----:com.apple.iTunes:{lname}"] = [
                    MP4FreeForm(v.encode("utf-8"), dataformat=AtomDataType.UTF8)
                ]
            mp4.save()
            return True

        # Opus / Ogg Vorbis / FLAC
        audio = mutagen.File(path_str)
        if audio is None:
            return False
        if audio.tags is None:
            audio.add_tags()
        if ext == ".opus":
            if info.track_gain_db is not None:
                q78 = max(-32768, min(32767, int(round((info.track_gain_db - 5.0) * 256.0))))
                audio["R128_TRACK_GAIN"] = [str(q78)]
            if info.album_gain_db is not None:
                aq78 = max(-32768, min(32767, int(round((info.album_gain_db - 5.0) * 256.0))))
                audio["R128_ALBUM_GAIN"] = [str(aq78)]
        for k, v in rg_pairs:
            audio[k] = [v]
        audio.save()
        return True
    except Exception:
        return False


def read_album_tag(path: str | Path) -> str:
    """Return the embedded ALBUM tag of an audio file, or empty string if absent."""
    try:
        import mutagen
    except ImportError:
        return ""
    try:
        audio = mutagen.File(str(path))
    except Exception:
        return ""
    if audio is None or audio.tags is None:
        return ""
    tags = audio.tags
    for key in ("album", "ALBUM", "\xa9alb", "TALB"):
        try:
            val = tags.get(key)
        except (KeyError, ValueError, TypeError):
            continue
        if not val:
            continue
        if isinstance(val, list):
            first = val[0]
            text = str(first).strip()
        else:
            text = str(val).strip()
        if text:
            return text
    return ""


def tag_file(path: str | Path, timeout: int = 120) -> Optional[ReplayGainInfo]:
    """Scan a newly downloaded file and write both Track and Album ReplayGain tags."""
    scanned = scan_file_ffmpeg(path, timeout=timeout)
    if scanned is None or scanned.track_gain_db is None:
        return None
    final_rg = ReplayGainInfo(
        track_gain_db=scanned.track_gain_db,
        track_peak=scanned.track_peak,
        album_gain_db=scanned.track_gain_db,
        album_peak=scanned.track_peak,
        source=scanned.source,
    )
    if not write_replaygain_tags(path, final_rg):
        return None
    return final_rg


def apply_batch_album_gain(tagged: List[Tuple[Path, ReplayGainInfo]]) -> int:
    """Recompute and rewrite album ReplayGain for multi-track albums in a sync batch.

    Tracks with no ALBUM tag or only 1 track in the batch keep their single-track
    album gain written by tag_file(). Returns the number of files rewritten.
    """
    if len(tagged) < 2:
        return 0
    groups: dict[str, List[Tuple[Path, ReplayGainInfo]]] = {}
    for path, info in tagged:
        album = read_album_tag(path)
        if album:
            groups.setdefault(album.lower(), []).append((path, info))

    updated = 0
    for items in groups.values():
        if len(items) < 2:
            continue
        album_gain, album_peak = compute_album_gain(info for _, info in items)
        for path, info in items:
            final_rg = ReplayGainInfo(
                track_gain_db=info.track_gain_db,
                track_peak=info.track_peak,
                album_gain_db=album_gain if album_gain is not None else info.track_gain_db,
                album_peak=album_peak if album_peak is not None else info.track_peak,
                source=info.source,
            )
            if write_replaygain_tags(path, final_rg):
                updated += 1
    return updated
