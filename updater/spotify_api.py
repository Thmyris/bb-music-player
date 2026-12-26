"""Spotify Web API client using OAuth 2.0 Authorization Code + PKCE (zero secrets).

Uses Spotify's current `/v1/playlists/{id}/items` routes and explicit loopback
redirect URI `http://127.0.0.1:8888/callback` (Spotify no longer allows
`localhost`). Zero third-party Python dependencies are required beyond stdlib.

Audio for Spotify tracks is DRM-protected, so the Updater resolves each track
via YouTube search (`yt-dlp`) matching artist + title + duration, then writes
Spotify's metadata, cover art, and `spotify:track:<id>` tag into the local file.
That enables identical 2-way sync semantics to YouTube playlists:
  - delete local file -> removed from Spotify playlist (with local JSON backup)
  - remove from Spotify playlist -> recycled locally if the track still exists
    on Spotify, or kept with `never_delete: true` if removed/unavailable
"""

from __future__ import annotations

import base64
import hashlib
import json
import re
import secrets
import time
import urllib.error
import urllib.parse
import urllib.request
from typing import Dict, List, Optional, Tuple

import config

AUTH_URL = "https://accounts.spotify.com/authorize"
TOKEN_URL = "https://accounts.spotify.com/api/token"
API_BASE = "https://api.spotify.com/v1"
DEFAULT_REDIRECT_URI = "http://127.0.0.1:8888/callback"
SCOPES = [
    "playlist-read-private",
    "playlist-read-collaborative",
    "playlist-modify-public",
    "playlist-modify-private",
]

_SPOTIFY_ID_RE = re.compile(r"^[A-Za-z0-9]{22}$")
_SPOTIFY_PLAYLIST_URL_RE = re.compile(
    r"(?:https?://open\.spotify\.com/(?:intl-[a-z]{2}/)?playlist/|spotify:playlist:)([A-Za-z0-9]{22})"
)
_SPOTIFY_TRACK_URL_RE = re.compile(
    r"(?:https?://open\.spotify\.com/(?:intl-[a-z]{2}/)?track/|spotify:track:)([A-Za-z0-9]{22})"
)


class SpotifyError(RuntimeError):
    """Error raised when communicating with the Spotify Web API."""

    def __init__(self, status: int, message: str):
        super().__init__(f"Spotify API error ({status}): {message}")
        self.status = status
        self.message = message


def parse_playlist_id(raw: str) -> Optional[str]:
    """Extract a 22-character Spotify playlist ID from URL or URI, or None."""
    text = (raw or "").strip().strip("\"'")
    m = _SPOTIFY_PLAYLIST_URL_RE.search(text)
    return m.group(1) if m else None


def normalize_playlist_url(playlist_id: str) -> str:
    return f"https://open.spotify.com/playlist/{playlist_id}"


def canonical_track_id(raw_id: str) -> str:
    """Prefix a raw 22-char Spotify track ID as `sp:<id>` for collision-free state keys."""
    raw_id = (raw_id or "").strip()
    if raw_id.startswith("sp:"):
        return raw_id
    return f"sp:{raw_id}"


def raw_spotify_id(track_key: str) -> str:
    return track_key[3:] if track_key.startswith("sp:") else track_key


def track_url(track_key: str) -> str:
    return f"https://open.spotify.com/track/{raw_spotify_id(track_key)}"


def is_spotify_key(key: str) -> bool:
    return isinstance(key, str) and key.startswith("sp:") and bool(_SPOTIFY_ID_RE.fullmatch(key[3:]))


def extract_track_key_from_text(text: str) -> Optional[str]:
    if not text:
        return None
    m = _SPOTIFY_TRACK_URL_RE.search(text)
    return canonical_track_id(m.group(1)) if m else None


def load_auth_config() -> dict:
    try:
        data = json.loads(config.SPOTIFY_AUTH_FILE.read_text(encoding="utf-8"))
        return data if isinstance(data, dict) else {}
    except (FileNotFoundError, ValueError):
        return {}


def save_auth_config(client_id: str, redirect_uri: str = DEFAULT_REDIRECT_URI) -> None:
    config.ensure_data_dir()
    config.SPOTIFY_AUTH_FILE.write_text(
        json.dumps(
            {"client_id": client_id.strip(), "redirect_uri": redirect_uri.strip() or DEFAULT_REDIRECT_URI},
            indent=2,
        )
        + "\n",
        encoding="utf-8",
    )


def load_token() -> Optional[dict]:
    try:
        data = json.loads(config.SPOTIFY_TOKEN_FILE.read_text(encoding="utf-8"))
        return data if isinstance(data, dict) and data.get("access_token") else None
    except (FileNotFoundError, ValueError):
        return None


def save_token(token_data: dict) -> dict:
    config.ensure_data_dir()
    now = int(time.time())
    saved = dict(token_data)
    if "expires_in" in saved and "expires_at" not in saved:
        saved["expires_at"] = now + int(saved["expires_in"])
    elif "expires_in" in saved:
        saved["expires_at"] = now + int(saved["expires_in"])
    config.SPOTIFY_TOKEN_FILE.write_text(json.dumps(saved, indent=2) + "\n", encoding="utf-8")
    return saved


def sign_out() -> None:
    config.SPOTIFY_TOKEN_FILE.unlink(missing_ok=True)


def generate_pkce_pair() -> Tuple[str, str]:
    """Return (code_verifier, code_challenge) for OAuth 2.0 PKCE (S256)."""
    verifier = secrets.token_urlsafe(64)[:96]
    digest = hashlib.sha256(verifier.encode("ascii")).digest()
    challenge = base64.urlsafe_b64encode(digest).rstrip(b"=").decode("ascii")
    return verifier, challenge


def build_authorize_url(
    client_id: str,
    code_challenge: str,
    state: str,
    redirect_uri: str = DEFAULT_REDIRECT_URI,
) -> str:
    params = {
        "client_id": client_id.strip(),
        "response_type": "code",
        "redirect_uri": redirect_uri,
        "code_challenge_method": "S256",
        "code_challenge": code_challenge,
        "state": state,
        "scope": " ".join(SCOPES),
    }
    return f"{AUTH_URL}?{urllib.parse.urlencode(params)}"


def _post_form(url: str, fields: dict, opener=None) -> dict:
    body = urllib.parse.urlencode(fields).encode("utf-8")
    req = urllib.request.Request(
        url,
        data=body,
        headers={"Content-Type": "application/x-www-form-urlencoded"},
        method="POST",
    )
    open_fn = opener.open if opener is not None else urllib.request.urlopen
    try:
        with open_fn(req, timeout=30) as resp:
            return json.loads(resp.read().decode("utf-8"))
    except urllib.error.HTTPError as err:
        detail = err.read().decode("utf-8", errors="replace")
        try:
            parsed = json.loads(detail)
            detail = parsed.get("error_description") or parsed.get("error") or detail
        except ValueError:
            pass
        raise SpotifyError(err.code, str(detail)) from None


def exchange_code(
    client_id: str,
    code: str,
    code_verifier: str,
    redirect_uri: str = DEFAULT_REDIRECT_URI,
    opener=None,
) -> dict:
    token = _post_form(
        TOKEN_URL,
        {
            "client_id": client_id.strip(),
            "grant_type": "authorization_code",
            "code": code,
            "redirect_uri": redirect_uri,
            "code_verifier": code_verifier,
        },
        opener=opener,
    )
    return save_token(token)


def refresh_access_token(client_id: str, refresh_token: str, opener=None) -> dict:
    token = _post_form(
        TOKEN_URL,
        {
            "client_id": client_id.strip(),
            "grant_type": "refresh_token",
            "refresh_token": refresh_token,
        },
        opener=opener,
    )
    if "refresh_token" not in token:
        token["refresh_token"] = refresh_token
    return save_token(token)


def get_valid_access_token(client_id: Optional[str] = None, opener=None) -> str:
    cfg = load_auth_config()
    cid = (client_id or cfg.get("client_id") or "").strip()
    tok = load_token()
    if not tok:
        raise SystemExit(
            "Not signed in to Spotify. Open Updater -> Spotify Login (or run python updater\\spotify_auth.py)."
        )
    now = int(time.time())
    if tok.get("expires_at", 0) > now + 60:
        return tok["access_token"]
    rt = tok.get("refresh_token")
    if rt and cid:
        refreshed = refresh_access_token(cid, rt, opener=opener)
        return refreshed["access_token"]
    raise SystemExit(
        "Spotify login expired and cannot be refreshed. Sign in again via Updater -> Spotify Login."
    )


def login(playlist_id: Optional[str] = None) -> "SpotifyAPI":
    token = get_valid_access_token()
    return SpotifyAPI(token, playlist_id=playlist_id)


def _extract_item_track(entry: dict) -> Optional[dict]:
    """Handle both `item` (Spotify /items) and legacy `track` payload shapes."""
    if not isinstance(entry, dict):
        return None
    if entry.get("is_local"):
        return None
    obj = entry.get("item") if "item" in entry else entry.get("track")
    if not isinstance(obj, dict):
        return None
    return obj


class SpotifyAPI:
    """Spotify Web API playlist client matching youtube_api's interface."""

    daily_quota = False

    def __init__(self, access_token: str, playlist_id: Optional[str] = None, _opener=None):
        self.access_token = access_token
        self.playlist_id = playlist_id
        self._opener = _opener
        self._item_playlists: Dict[str, str] = {}
        self._snapshots: Dict[str, str] = {}

    def _request(self, method: str, path_or_url: str, body: Optional[dict] = None) -> Optional[dict]:
        url = path_or_url if path_or_url.startswith("http") else f"{API_BASE}{path_or_url}"
        data = json.dumps(body).encode("utf-8") if body is not None else None
        headers = {
            "Authorization": f"Bearer {self.access_token}",
            "Accept": "application/json",
        }
        if data is not None:
            headers["Content-Type"] = "application/json"
        req = urllib.request.Request(url, data=data, headers=headers, method=method)
        open_fn = self._opener.open if self._opener is not None else urllib.request.urlopen

        for attempt in range(4):
            try:
                with open_fn(req, timeout=30) as resp:
                    raw = resp.read().decode("utf-8")
                    return json.loads(raw) if raw.strip() else {}
            except urllib.error.HTTPError as err:
                if err.code == 429 and attempt < 3:
                    retry_after = err.headers.get("Retry-After") if err.headers else None
                    wait = int(retry_after) if (retry_after and retry_after.isdigit()) else (2**attempt)
                    time.sleep(min(wait, 15))
                    continue
                if err.code in (500, 502, 503, 504) and attempt < 3:
                    time.sleep(2**attempt)
                    continue
                detail = err.read().decode("utf-8", errors="replace")
                try:
                    detail = json.loads(detail).get("error", {}).get("message", detail)
                except ValueError:
                    pass
                raise SpotifyError(err.code, str(detail)) from None

    def current_user(self) -> dict:
        return self._request("GET", "/me") or {}

    def playlist_title(self, playlist_id: str) -> str:
        pl_id = parse_playlist_id(playlist_id) or playlist_id
        try:
            res = self._request("GET", f"/playlists/{pl_id}?fields=name,snapshot_id")
        except SpotifyError as err:
            if err.status in (403, 404):
                raise SystemExit(f"Spotify playlist {pl_id} not found or not visible to this account.") from None
            raise
        if res and res.get("snapshot_id"):
            self._snapshots[pl_id] = res["snapshot_id"]
        return (res or {}).get("name") or pl_id

    def playlist_items(self, playlist_id: str) -> List[dict]:
        """All tracks in playlist order with normalized metadata dicts."""
        pl_id = parse_playlist_id(playlist_id) or playlist_id
        items: List[dict] = []
        url: Optional[str] = f"/playlists/{pl_id}/items?limit=100&offset=0"
        while url:
            res = self._request("GET", url) or {}
            if res.get("snapshot_id"):
                self._snapshots[pl_id] = res["snapshot_id"]
            for entry in res.get("items") or []:
                track = _extract_item_track(entry)
                if not track:
                    continue
                raw_id = track.get("id")
                if not raw_id:
                    continue
                key = canonical_track_id(raw_id)
                artists = [
                    a.get("name", "").strip()
                    for a in (track.get("artists") or [])
                    if isinstance(a, dict) and a.get("name")
                ]
                album = track.get("album") if isinstance(track.get("album"), dict) else {}
                images = album.get("images") or []
                cover_url = images[0].get("url", "") if images and isinstance(images[0], dict) else ""
                dur_ms = int(track.get("duration_ms") or 0)
                item_id = f"{pl_id}:{raw_id}:{len(items)}"
                self._item_playlists[item_id] = pl_id
                items.append(
                    {
                        "item_id": item_id,
                        "video_id": key,
                        "raw_id": raw_id,
                        "uri": track.get("uri") or f"spotify:track:{raw_id}",
                        "title": (track.get("name") or "").strip(),
                        "artists": artists,
                        "artist": ", ".join(artists),
                        "album": (album.get("name") or "").strip(),
                        "date": (album.get("release_date") or "").strip(),
                        "cover_url": cover_url,
                        "duration": dur_ms / 1000.0 if dur_ms else 0.0,
                        "duration_ms": dur_ms,
                        "position": len(items),
                    }
                )
            url = res.get("next")
        return items

    def create_playlist(self, title: str, description: str) -> str:
        res = self._request(
            "POST",
            "/me/playlists",
            {"name": title, "public": False, "description": description},
        )
        pl_id = (res or {}).get("id")
        if not pl_id:
            raise RuntimeError("Spotify refused to create backup playlist.")
        return pl_id

    def add_video(self, playlist_id: str, video_id: str) -> None:
        pl_id = parse_playlist_id(playlist_id) or playlist_id
        raw_id = raw_spotify_id(video_id)
        uri = video_id if video_id.startswith("spotify:") else f"spotify:track:{raw_id}"
        res = self._request("POST", f"/playlists/{pl_id}/items", {"uris": [uri]})
        if res and res.get("snapshot_id"):
            self._snapshots[pl_id] = res["snapshot_id"]

    def delete_item(self, item_id: str, playlist_id: Optional[str] = None, track_uri: Optional[str] = None) -> None:
        parts = item_id.split(":")
        pl_id = playlist_id or self._item_playlists.get(item_id) or self.playlist_id
        if not pl_id and len(parts) >= 2:
            pl_id = parts[0]
        raw_id = parts[1] if len(parts) >= 2 else raw_spotify_id(item_id)
        uri = track_uri or f"spotify:track:{raw_id}"
        if not pl_id:
            raise RuntimeError(f"Don't know which Spotify playlist holds item {item_id}.")
        payload: dict = {"items": [{"uri": uri}]}
        snap = self._snapshots.get(pl_id)
        if snap:
            payload["snapshot_id"] = snap
        res = self._request("DELETE", f"/playlists/{pl_id}/items", payload)
        if res and res.get("snapshot_id"):
            self._snapshots[pl_id] = res["snapshot_id"]

    def probe_track_status(self, track_key: str) -> Tuple[str, str]:
        """Return ('live', '') if the track still exists on Spotify, else ('gone'|'unknown', reason)."""
        raw_id = raw_spotify_id(track_key)
        try:
            res = self._request("GET", f"/tracks/{raw_id}")
        except SpotifyError as err:
            if err.status == 404:
                return "gone", "Spotify track was removed"
            if err.status in (401, 403, 429) or err.status >= 500:
                return "unknown", err.message
            return "unknown", err.message
        except Exception as err:
            return "unknown", str(err)
        if not res or not res.get("id"):
            return "gone", "Spotify track unavailable"
        if res.get("is_playable") is False:
            return "gone", "Spotify track is no longer playable"
        return "live", ""


def pick_best_youtube_match(track: dict, candidates: List[dict]) -> Optional[dict]:
    """Score yt-dlp search candidates against a Spotify track's artist, title, and duration."""
    if not candidates:
        return None
    target_title = (track.get("title") or "").lower()
    target_artist = (track.get("artists") or [""])[0].lower() if track.get("artists") else (track.get("artist") or "").lower()
    target_dur = float(track.get("duration") or 0.0)
    target_words = set(re.findall(r"[a-z0-9]+", f"{target_artist} {target_title}"))

    best = None
    best_score = -1e9
    for cand in candidates:
        if not isinstance(cand, dict):
            continue
        vid = cand.get("id")
        if not vid:
            continue
        ctitle = (cand.get("title") or "").lower()
        cchan = (cand.get("uploader") or cand.get("channel") or "").lower()
        cdur = float(cand.get("duration") or 0.0)
        cand_words = set(re.findall(r"[a-z0-9]+", f"{cchan} {ctitle}"))

        score = 0.0
        if target_words:
            overlap = len(target_words & cand_words) / len(target_words)
            score += overlap * 50.0
        if target_title and target_title in ctitle:
            score += 20.0
        if target_artist and (target_artist in cchan or target_artist in ctitle):
            score += 15.0
        if "topic" in cchan or "official audio" in ctitle:
            score += 8.0
        if "live" in ctitle and "live" not in target_title:
            score -= 12.0
        if "cover" in ctitle and "cover" not in target_title:
            score -= 15.0
        if "karaoke" in ctitle and "karaoke" not in target_title:
            score -= 20.0
        if target_dur > 0 and cdur > 0:
            diff = abs(cdur - target_dur)
            if diff <= 3:
                score += 25.0
            elif diff <= 8:
                score += 12.0
            elif diff <= 20:
                score += 2.0
            else:
                score -= min(diff, 60.0)
        if score > best_score:
            best_score = score
            best = cand
    return best


def search_query_for_track(track: dict) -> str:
    artist = (track.get("artist") or "").strip()
    title = (track.get("title") or "").strip()
    if artist and title:
        return f"{artist} - {title} audio"
    return title or artist


def display_name_for_track(track: dict) -> str:
    artist = (track.get("artist") or "").strip()
    title = (track.get("title") or "").strip()
    if artist and title:
        return f"{artist} - {title}"
    return title or artist or track.get("video_id", "Spotify track")
