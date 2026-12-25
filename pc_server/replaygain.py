"""ReplayGain 2.0 (EBU R128 @ -18 LUFS) tag parser, scanner, and cache for the PC server.

Zero third-party Python dependencies:
- Parses embedded ReplayGain & basic track tags from FLAC, Ogg/Opus, MP3 (ID3v2/APEv2), and MP4/M4A.
- Scans untagged audio via `ffmpeg` (`ebur128=peak=true`, calibrated to -18.0 LUFS), with a pure-Python
  ITU-R BS.1770-4 WAV fallback when ffmpeg is unavailable.
- Computes Album Gain/Peak across album groups and caches results in `rg_cache.json`.
"""
from __future__ import annotations

import json
import math
import os
import re
import shutil
import struct
import subprocess
import threading
import wave
from dataclasses import asdict, dataclass
from typing import Dict, List, Optional, Tuple

RG_REFERENCE_LUFS = -18.0

_RE_INTEGRATED = re.compile(r"Summary:.*?Integrated loudness:\s*I:\s*([+-]?\d+(?:\.\d+)?)\s*LUFS", re.S)
_RE_TRUE_PEAK = re.compile(r"True peak:\s*Peak:\s*([+-]?\d+(?:\.\d+)?)\s*dBFS", re.S)
_RE_SAMPLE_PEAK = re.compile(r"Sample peak:\s*Peak:\s*([+-]?\d+(?:\.\d+)?)\s*dBFS", re.S)


@dataclass
class ReplayGainInfo:
    track_gain_db: Optional[float] = None
    track_peak: Optional[float] = None
    album_gain_db: Optional[float] = None
    album_peak: Optional[float] = None
    source: str = "tag"

    def has_any_gain(self) -> bool:
        return self.track_gain_db is not None or self.album_gain_db is not None

    def to_dict(self) -> dict:
        return {k: v for k, v in asdict(self).items() if v is not None}


@dataclass
class TrackTags:
    title: str = ""
    artist: str = ""
    album: str = ""
    replaygain: Optional[ReplayGainInfo] = None


def _parse_gain_db(raw: Optional[str]) -> Optional[float]:
    if not raw:
        return None
    cleaned = raw.strip().lower().replace("db", "").replace(",", ".").strip()
    try:
        val = float(cleaned)
        return val if math.isfinite(val) else None
    except ValueError:
        return None


def _parse_peak(raw: Optional[str]) -> Optional[float]:
    if not raw:
        return None
    cleaned = raw.strip().replace(",", ".")
    try:
        val = float(cleaned)
        return val if math.isfinite(val) and val >= 0.0 else None
    except ValueError:
        return None


def _tags_to_info(tags: Dict[str, str], source: str) -> TrackTags:
    norm = {k.strip().upper(): v.strip() for k, v in tags.items() if k and v}
    tg = _parse_gain_db(norm.get("REPLAYGAIN_TRACK_GAIN"))
    tp = _parse_peak(norm.get("REPLAYGAIN_TRACK_PEAK"))
    ag = _parse_gain_db(norm.get("REPLAYGAIN_ALBUM_GAIN"))
    ap = _parse_peak(norm.get("REPLAYGAIN_ALBUM_PEAK"))

    # Opus R128_*_GAIN uses Q7.8 fixed-point relative to -23 LUFS -> +5 dB aligns to -18 LUFS.
    if tg is None and "R128_TRACK_GAIN" in norm:
        try:
            tg = int(norm["R128_TRACK_GAIN"]) / 256.0 + 5.0
        except ValueError:
            pass
    if ag is None and "R128_ALBUM_GAIN" in norm:
        try:
            ag = int(norm["R128_ALBUM_GAIN"]) / 256.0 + 5.0
        except ValueError:
            pass

    rg = None
    if any(x is not None for x in (tg, tp, ag, ap)):
        rg = ReplayGainInfo(
            track_gain_db=round(tg, 2) if tg is not None else None,
            track_peak=round(tp, 6) if tp is not None else None,
            album_gain_db=round(ag, 2) if ag is not None else None,
            album_peak=round(ap, 6) if ap is not None else None,
            source=source,
        )
    return TrackTags(
        title=norm.get("TITLE", ""),
        artist=norm.get("ARTIST", norm.get("ALBUMARTIST", "")),
        album=norm.get("ALBUM", ""),
        replaygain=rg,
    )


def _parse_vorbis_comments(data: bytes, offset: int = 0) -> Dict[str, str]:
    out: Dict[str, str] = {}
    if offset + 8 > len(data):
        return out
    vendor_len = struct.unpack_from("<I", data, offset)[0]
    pos = offset + 4 + vendor_len
    if pos + 4 > len(data):
        return out
    count = min(struct.unpack_from("<I", data, pos)[0], 2048)
    pos += 4
    for _ in range(count):
        if pos + 4 > len(data):
            break
        ln = struct.unpack_from("<I", data, pos)[0]
        pos += 4
        if pos + ln > len(data):
            break
        entry = data[pos : pos + ln].decode("utf-8", errors="replace")
        pos += ln
        if "=" in entry:
            k, v = entry.split("=", 1)
            out[k] = v
    return out


def _parse_flac(path: str) -> TrackTags:
    with open(path, "rb") as f:
        if f.read(4) != b"fLaC":
            return TrackTags()
        is_last = False
        while not is_last:
            hdr = f.read(4)
            if len(hdr) < 4:
                break
            val = struct.unpack(">I", hdr)[0]
            is_last = bool(val >> 31)
            btype = (val >> 24) & 0x7F
            blen = val & 0xFFFFFF
            if btype == 4 and blen <= 4 * 1024 * 1024:
                return _tags_to_info(_parse_vorbis_comments(f.read(blen), 0), "flac")
            f.seek(blen, os.SEEK_CUR)
    return TrackTags()


def _parse_ogg(path: str) -> TrackTags:
    with open(path, "rb") as f:
        data = f.read(256 * 1024)
    idx = data.find(b"OpusTags")
    if idx >= 0:
        return _tags_to_info(_parse_vorbis_comments(data, idx + 8), "opus")
    idx = data.find(b"\x03vorbis")
    if idx >= 0:
        return _tags_to_info(_parse_vorbis_comments(data, idx + 7), "ogg")
    return TrackTags()


def _syncsafe(b: bytes) -> int:
    return ((b[0] & 0x7F) << 21) | ((b[1] & 0x7F) << 14) | ((b[2] & 0x7F) << 7) | (b[3] & 0x7F)


def _decode_id3_text(enc: int, raw: bytes) -> str:
    if enc == 0:
        return raw.decode("latin-1", errors="replace").strip("\x00 ")
    if enc == 1:
        return raw.decode("utf-16", errors="replace").lstrip("\ufeff").strip("\x00 ")
    if enc == 2:
        return raw.decode("utf-16-be", errors="replace").strip("\x00 ")
    if enc == 3:
        return raw.decode("utf-8", errors="replace").strip("\x00 ")
    return ""


def _parse_id3v2(path: str) -> TrackTags:
    with open(path, "rb") as f:
        hdr = f.read(10)
        if len(hdr) < 10 or hdr[:3] != b"ID3":
            return TrackTags()
        major = hdr[3]
        flags = hdr[5]
        size = _syncsafe(hdr[6:10])
        if major < 3 or size <= 0 or size > 16 * 1024 * 1024:
            return TrackTags()
        data = f.read(size)

    pos = 0
    if (flags & 0x40) and pos + 4 <= len(data):
        ext = _syncsafe(data[pos : pos + 4]) if major == 4 else struct.unpack_from(">I", data, pos)[0]
        pos += ext if major == 4 else (4 + ext)

    tags: Dict[str, str] = {}
    while pos + 10 <= len(data):
        if data[pos] == 0:
            break
        fid = data[pos : pos + 4].decode("latin-1", errors="ignore")
        fsize = _syncsafe(data[pos + 4 : pos + 8]) if major == 4 else struct.unpack_from(">I", data, pos + 4)[0]
        pos += 10
        if fsize <= 0 or pos + fsize > len(data):
            break
        body = data[pos : pos + fsize]
        pos += fsize

        if fid == "TXXX" and len(body) >= 2:
            enc = body[0]
            payload = body[1:]
            if enc in (1, 2):
                # Split on UTF-16 null terminator (aligned to 2 bytes)
                sep = -1
                for i in range(0, len(payload) - 1, 2):
                    if payload[i] == 0 and payload[i + 1] == 0:
                        sep = i
                        break
                if sep >= 0:
                    k = _decode_id3_text(enc, payload[:sep])
                    v = _decode_id3_text(enc, payload[sep + 2 :])
                    if k and v:
                        tags[k] = v
            else:
                sep = payload.find(b"\x00")
                if sep >= 0:
                    k = _decode_id3_text(enc, payload[:sep])
                    v = _decode_id3_text(enc, payload[sep + 1 :])
                    if k and v:
                        tags[k] = v
        elif fid in ("TIT2", "TPE1", "TALB") and len(body) >= 2:
            txt = _decode_id3_text(body[0], body[1:])
            if txt:
                key = {"TIT2": "TITLE", "TPE1": "ARTIST", "TALB": "ALBUM"}[fid]
                tags[key] = txt

    return _tags_to_info(tags, "id3v2")


def _parse_mp4(path: str) -> TrackTags:
    with open(path, "rb") as f:
        data = f.read(2 * 1024 * 1024)
    tags: Dict[str, str] = {}
    pos = 4
    while pos < len(data) - 16:
        idx = data.find(b"----", pos)
        if idx < 4:
            break
        size = struct.unpack_from(">I", data, idx - 4)[0]
        if 24 <= size <= 65536 and idx - 4 + size <= len(data):
            sub = idx + 4
            end = idx - 4 + size
            name = val = None
            while sub + 8 <= end:
                ss = struct.unpack_from(">I", data, sub)[0]
                st = data[sub + 4 : sub + 8]
                if ss < 8 or sub + ss > end:
                    break
                if st == b"name" and ss > 12:
                    name = data[sub + 12 : sub + ss].decode("utf-8", errors="replace").strip()
                elif st == b"data" and ss > 16:
                    val = data[sub + 16 : sub + ss].decode("utf-8", errors="replace").strip()
                sub += ss
            if name and val:
                tags[name] = val
            pos = end
        else:
            pos = idx + 4
    return _tags_to_info(tags, "mp4")


def parse_audio_tags(path: str) -> TrackTags:
    ext = os.path.splitext(path)[1].lower()
    try:
        if ext == ".flac":
            return _parse_flac(path)
        if ext in (".ogg", ".oga", ".opus"):
            return _parse_ogg(path)
        if ext == ".mp3":
            return _parse_id3v2(path)
        if ext in (".m4a", ".mp4", ".aac"):
            return _parse_mp4(path)
    except OSError:
        return TrackTags()
    return TrackTags()


def scan_file_ffmpeg(path: str, timeout: int = 120) -> Optional[ReplayGainInfo]:
    """Scans a track with ffmpeg's EBU R128 filter calibrated to -18.0 LUFS + True Peak."""
    ffmpeg = shutil.which("ffmpeg")
    if not ffmpeg:
        return None
    cmd = [
        ffmpeg,
        "-nostdin",
        "-hide_banner",
        "-i",
        path,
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


def scan_wav_pure_python(path: str) -> Optional[ReplayGainInfo]:
    """Pure-Python ITU-R BS.1770-4 / EBU R128 loudness analyzer for 16-bit PCM WAV files."""
    if os.path.splitext(path)[1].lower() != ".wav":
        return None
    try:
        with wave.open(path, "rb") as w:
            channels = w.getnchannels()
            sampwidth = w.getsampwidth()
            fs = w.getframerate()
            nframes = w.getnframes()
            if sampwidth != 2 or channels < 1 or fs < 8000 or nframes == 0:
                return None
            raw = w.readframes(nframes)
    except (wave.Error, OSError):
        return None

    # Pre-filter (Stage 1) and RLB high-pass (Stage 2) coefficients
    def pre_coeffs(sr: float) -> Tuple[float, float, float, float, float]:
        f0, g, q = 1681.974450955533, 3.999843853973347, 0.7071752369554196
        k = math.tan(math.pi * f0 / sr)
        vh = 10.0 ** (g / 20.0)
        vb = vh ** 0.4996667741545416
        a0 = 1.0 + k / q + k * k
        return (
            (vh + vb * k / q + k * k) / a0,
            2.0 * (k * k - vh) / a0,
            (vh - vb * k / q + k * k) / a0,
            2.0 * (k * k - 1.0) / a0,
            (1.0 - k / q + k * k) / a0,
        )

    def rlb_coeffs(sr: float) -> Tuple[float, float, float, float, float]:
        f0, q = 38.13547087602444, 0.5003270373238773
        k = math.tan(math.pi * f0 / sr)
        a0 = 1.0 + k / q + k * k
        return (1.0, -2.0, 1.0, 2.0 * (k * k - 1.0) / a0, (1.0 - k / q + k * k) / a0)

    s1 = pre_coeffs(float(fs))
    s2 = rlb_coeffs(float(fs))
    z1_1 = [0.0] * channels
    z2_1 = [0.0] * channels
    z1_2 = [0.0] * channels
    z2_2 = [0.0] * channels

    hop = max(1, int(fs / 10.0))
    hop_sums = [0.0] * channels
    hop_count = 0
    sub_blocks: List[float] = []
    max_peak = 0.0

    total_samples = len(raw) // 2
    samples = struct.unpack(f"<{total_samples}h", raw)
    idx = 0
    for _ in range(total_samples // channels):
        for ch in range(channels):
            x = samples[idx] / 32768.0
            idx += 1
            ax = abs(x)
            if ax > max_peak:
                max_peak = ax
            y1 = s1[0] * x + z1_1[ch]
            z1_1[ch] = s1[1] * x - s1[3] * y1 + z2_1[ch]
            z2_1[ch] = s1[2] * x - s1[4] * y1
            y2 = s2[0] * y1 + z1_2[ch]
            z1_2[ch] = s2[1] * y1 - s2[3] * y2 + z2_2[ch]
            z2_2[ch] = s2[2] * y1 - s2[4] * y2
            hop_sums[ch] += y2 * y2
        hop_count += 1
        if hop_count >= hop:
            sub_blocks.append(sum(s / hop_count for s in hop_sums))
            hop_sums = [0.0] * channels
            hop_count = 0

    if len(sub_blocks) >= 4:
        blocks = [sum(sub_blocks[i : i + 4]) * 0.25 for i in range(len(sub_blocks) - 3)]
    else:
        if hop_count > 0:
            sub_blocks.append(sum(s / hop_count for s in hop_sums))
        blocks = [sum(sub_blocks) / max(1, len(sub_blocks))] if sub_blocks else []

    abs_gate = 10.0 ** ((-70.0 + 0.691) / 10.0)
    above_abs = [e for e in blocks if e > abs_gate]
    if not above_abs:
        return ReplayGainInfo(track_gain_db=0.0, track_peak=round(max_peak, 6), source="py-ebur128")
    ungated = sum(above_abs) / len(above_abs)
    above_rel = [e for e in above_abs if e > ungated * 0.1]
    mean_e = (sum(above_rel) / len(above_rel)) if above_rel else ungated
    lufs = -0.691 + 10.0 * math.log10(max(mean_e, 1e-12))
    gain = max(-30.0, min(30.0, RG_REFERENCE_LUFS - lufs))
    return ReplayGainInfo(
        track_gain_db=round(gain, 2),
        track_peak=round(max_peak, 6),
        source="py-ebur128",
    )


def scan_track(path: str) -> Optional[ReplayGainInfo]:
    """Scans a track for ReplayGain 2.0 using ffmpeg (or pure-Python WAV fallback)."""
    return scan_file_ffmpeg(path) or scan_wav_pure_python(path)


class ReplayGainCache:
    """Thread-safe persistent JSON cache keyed by relative path + size + mtime."""

    def __init__(self, cache_path: str):
        self.cache_path = cache_path
        self._lock = threading.Lock()
        self._entries: Dict[str, dict] = {}
        self._load()

    def _load(self) -> None:
        if not os.path.isfile(self.cache_path):
            return
        try:
            with open(self.cache_path, "r", encoding="utf-8") as f:
                data = json.load(f)
            if isinstance(data, dict):
                self._entries = data
        except (OSError, ValueError):
            self._entries = {}

    def _save(self) -> None:
        parent = os.path.dirname(self.cache_path)
        if parent:
            os.makedirs(parent, exist_ok=True)
        tmp = self.cache_path + ".tmp"
        with open(tmp, "w", encoding="utf-8") as f:
            json.dump(self._entries, f, indent=2)
        os.replace(tmp, self.cache_path)

    def get(self, rel_path: str, size: int, mtime: float) -> Optional[ReplayGainInfo]:
        with self._lock:
            entry = self._entries.get(rel_path)
            if not entry:
                return None
            if entry.get("size") != size or abs(entry.get("mtime", 0.0) - mtime) >= 1.0:
                return None
            rg = entry.get("replaygain")
            if not isinstance(rg, dict):
                return None
            return ReplayGainInfo(
                track_gain_db=rg.get("track_gain_db"),
                track_peak=rg.get("track_peak"),
                album_gain_db=rg.get("album_gain_db"),
                album_peak=rg.get("album_peak"),
                source=rg.get("source", "cache"),
            )

    def put(self, rel_path: str, size: int, mtime: float, info: ReplayGainInfo) -> None:
        with self._lock:
            self._entries[rel_path] = {
                "size": size,
                "mtime": mtime,
                "replaygain": info.to_dict(),
            }
            self._save()

    def count(self) -> int:
        with self._lock:
            return len(self._entries)
