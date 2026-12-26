"""Thin wrapper around the YouTube playlist calls the Updater needs.

Supports two backends with the same interface:
  - YouTube: official YouTube Data API v3 via Google OAuth (client_secret.json).
    Quota (default 10,000 units/day): reads cost 1 unit per page of 50, writes 50.
  - BrowserYouTube: borrows the YouTube login of the browser chosen in signin.json
    (e.g. Opera or Firefox) via YouTube's web InnerTube endpoints, needing no
    Google Cloud project or daily API quota.
"""

import hashlib
import json
import time
import urllib.error
import urllib.request

import config
import signin

SCOPES = ["https://www.googleapis.com/auth/youtube"]
QUOTA_REASONS = {"quotaExceeded", "dailyLimitExceeded"}
_UA = (
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) "
    "AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36"
)


class QuotaExceeded(Exception):
    """The project's daily API quota is used up; it resets at midnight Pacific time."""


def error_reason(err):
    """The 'reason' field of an API error, e.g. 'quotaExceeded' or 'videoNotFound'."""
    try:
        return json.loads(err.content)["error"]["errors"][0]["reason"]
    except (ValueError, KeyError, IndexError, TypeError, AttributeError):
        return ""


def _http_error(status, reason, message=""):
    import httplib2
    from googleapiclient.errors import HttpError

    body = {"error": {"errors": [{"reason": reason, "message": message or reason}]}}
    return HttpError(httplib2.Response({"status": str(status)}), json.dumps(body).encode("utf-8"))


def _find_key(obj, key):
    if isinstance(obj, dict):
        if key in obj:
            yield obj[key]
        for v in obj.values():
            yield from _find_key(v, key)
    elif isinstance(obj, list):
        for v in obj:
            yield from _find_key(v, key)


def _text_of(node):
    if not isinstance(node, dict):
        return ""
    if "simpleText" in node:
        return node["simpleText"]
    if "runs" in node:
        return "".join(r.get("text", "") for r in node["runs"] if isinstance(r, dict))
    return ""


def _login_oauth():
    """Return an OAuth YouTube client, opening the browser for consent if needed."""
    from google.auth.exceptions import RefreshError
    from google.auth.transport.requests import Request
    from google.oauth2.credentials import Credentials
    from google_auth_oauthlib.flow import InstalledAppFlow
    from googleapiclient.discovery import build

    creds = None
    if config.TOKEN_FILE.exists():
        creds = Credentials.from_authorized_user_file(str(config.TOKEN_FILE), SCOPES)
    if creds and creds.expired and creds.refresh_token:
        try:
            creds.refresh(Request())
        except RefreshError:
            # Refresh tokens of apps in "Testing" status expire after 7 days.
            creds = None
    if not creds or not creds.valid:
        flow = InstalledAppFlow.from_client_secrets_file(str(config.CLIENT_SECRET_FILE), SCOPES)
        print("Opening your browser to sign in to YouTube...")
        creds = flow.run_local_server(port=0)
    config.ensure_data_dir()
    config.TOKEN_FILE.write_text(creds.to_json(), encoding="utf-8")
    return YouTube(build("youtube", "v3", credentials=creds, cache_discovery=False))


def login(playlist_id=None):
    """Return a YouTube playlist client via OAuth (client_secret.json) or the browser in signin.json."""
    if config.CLIENT_SECRET_FILE.exists():
        return _login_oauth()

    choice = signin.load()
    if choice:
        label = choice["label"]
        api = BrowserYouTube(choice["browser"], choice.get("profile"), playlist_id=playlist_id, label=label)
        print(f"Using {label}'s YouTube login.")
        return api

    raise SystemExit(
        f"No YouTube login configured. Either:\n"
        f"  - sign in through a browser in Updater -> YouTube Login (or python updater\\signin.py), or\n"
        f"  - save a Google OAuth client as {config.CLIENT_SECRET_FILE}."
    )


class YouTube:
    daily_quota = True

    def __init__(self, service):
        self.service = service

    def _execute(self, request):
        from googleapiclient.errors import HttpError

        for attempt in range(4):
            try:
                # num_retries covers 5xx and rate-limit responses.
                return request.execute(num_retries=3)
            except HttpError as err:
                if error_reason(err) in QUOTA_REASONS:
                    raise QuotaExceeded(str(err)) from err
                # Rapid playlist inserts sometimes fail with 409 Conflict and
                # succeed when retried.
                if err.resp.status == 409 and attempt < 3:
                    time.sleep(2**attempt)
                    continue
                raise

    def playlist_title(self, playlist_id):
        response = self._execute(self.service.playlists().list(part="snippet", id=playlist_id))
        if not response.get("items"):
            raise SystemExit(f"Playlist {playlist_id} not found, or not visible to this account.")
        return response["items"][0]["snippet"]["title"]

    def playlist_items(self, playlist_id):
        """All entries in playlist order: dicts with item_id, video_id, title, position."""
        items = []
        page_token = None
        while True:
            response = self._execute(
                self.service.playlistItems().list(
                    part="snippet", playlistId=playlist_id, maxResults=50, pageToken=page_token
                )
            )
            for entry in response.get("items", []):
                snippet = entry["snippet"]
                items.append(
                    {
                        "item_id": entry["id"],
                        "video_id": snippet["resourceId"]["videoId"],
                        "title": snippet.get("title", ""),
                        "position": snippet.get("position", len(items)),
                    }
                )
            page_token = response.get("nextPageToken")
            if not page_token:
                return items

    def create_playlist(self, title, description):
        body = {
            "snippet": {"title": title, "description": description},
            "status": {"privacyStatus": "private"},
        }
        response = self._execute(self.service.playlists().insert(part="snippet,status", body=body))
        return response["id"]

    def add_video(self, playlist_id, video_id):
        body = {
            "snippet": {
                "playlistId": playlist_id,
                "resourceId": {"kind": "youtube#video", "videoId": video_id},
            }
        }
        self._execute(self.service.playlistItems().insert(part="snippet", body=body))

    def delete_item(self, item_id):
        self._execute(self.service.playlistItems().delete(id=item_id))


class BrowserYouTube:
    """YouTube playlist client using a signed-in local browser's cookies (InnerTube API)."""

    daily_quota = False
    ORIGIN = "https://www.youtube.com"
    CLIENT_VERSION = "2.20261222.00.00"

    def __init__(self, browser, profile=None, playlist_id=None, label=None, _cookies=None, _opener=None):
        self.label = label or browser
        self.playlist_id = playlist_id
        self._item_playlists = {}
        if _cookies is not None and _opener is not None:
            self.cookies = dict(_cookies)
            self.opener = _opener
        else:
            self.cookies, self.opener = self._load_browser_session(browser, profile)
        self.page_id = self._find_owner_page_id(playlist_id) if playlist_id else None

    def _load_browser_session(self, browser, profile):
        import yt_dlp

        log = signin._Log()
        with yt_dlp.YoutubeDL({"cookiesfrombrowser": (browser, profile, None, None), "logger": log}) as ydl:
            try:
                jar = ydl.cookiejar
            except Exception as err:
                detail = next((l for l in reversed(log.lines) if "ERROR" in l or "Could not" in l), str(err))
                if "Could not copy" in detail:
                    raise SystemExit(
                        f"{self.label} has its cookie file locked while running. "
                        f"Close {self.label} completely and try again."
                    ) from None
                raise SystemExit(f"Couldn't read {self.label}'s cookies: {detail}") from None

        if not signin.has_login(jar):
            raise SystemExit(
                f"{self.label} is not signed in to YouTube. Sign in there, pick another browser "
                f"in Updater -> YouTube Login, or set up {config.CLIENT_SECRET_FILE.name}."
            )
        cookies = {c.name: c.value for c in jar if "youtube.com" in c.domain}
        opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(jar))
        return cookies, opener

    def _auth_header(self, now=None):
        ts = str(int(time.time() if now is None else now))
        parts = []
        for name, prefix in (
            ("SAPISID", "SAPISIDHASH"),
            ("__Secure-1PAPISID", "SAPISID1PHASH"),
            ("__Secure-3PAPISID", "SAPISID3PHASH"),
        ):
            if name in self.cookies:
                digest = hashlib.sha1(f"{ts} {self.cookies[name]} {self.ORIGIN}".encode()).hexdigest()
                parts.append(f"{prefix} {ts}_{digest}")
        return " ".join(parts)

    def _call(self, endpoint, body, page_id=None):
        context = {
            "client": {"clientName": "WEB", "clientVersion": self.CLIENT_VERSION, "hl": "en", "gl": "US"}
        }
        headers = {
            "Content-Type": "application/json",
            "Origin": self.ORIGIN,
            "Referer": self.ORIGIN + "/",
            "Authorization": self._auth_header(),
            "X-Origin": self.ORIGIN,
            "X-Goog-AuthUser": "0",
            "User-Agent": _UA,
        }
        if page_id:
            context["user"] = {"onBehalfOfUser": page_id}
            headers["X-Goog-PageId"] = page_id
        payload = json.dumps({"context": context, **body}).encode("utf-8")
        req = urllib.request.Request(
            f"{self.ORIGIN}/youtubei/v1/{endpoint}?prettyPrint=false",
            data=payload,
            headers=headers,
        )
        for attempt in range(4):
            try:
                with self.opener.open(req, timeout=30) as resp:
                    return json.loads(resp.read().decode("utf-8"))
            except urllib.error.HTTPError as err:
                if err.code in (409, 429, 500, 502, 503, 504) and attempt < 3:
                    time.sleep(2**attempt)
                    continue
                raise

    def _find_owner_page_id(self, playlist_id):
        # Check the default Google account first, then each brand channel.
        candidates = [None]
        try:
            acct_list = self._call("account/accounts_list", {})
            for pid in _find_key(acct_list, "pageId"):
                if isinstance(pid, str) and pid not in candidates:
                    candidates.append(pid)
        except Exception:
            pass
        for pid in candidates:
            res = self._call("playlist/get_add_to_playlist", {"videoIds": ["dQw4w9WgXcQ"]}, page_id=pid)
            if playlist_id in json.dumps(res):
                return pid
        raise SystemExit(
            f"None of the YouTube channels signed in to {self.label} own playlist {playlist_id}. "
            f"Sign in to the account that owns it, or pick another browser in Updater -> YouTube Login."
        )

    @staticmethod
    def _browse_not_found(resp):
        if list(_find_key(resp, "playlistHeaderRenderer")) or list(_find_key(resp, "playlistVideoRenderer")):
            return False
        for alert in (*_find_key(resp, "alertRenderer"), *_find_key(resp, "alertWithButtonRenderer")):
            if alert.get("type") == "ERROR":
                return True
        return False

    def playlist_title(self, playlist_id):
        try:
            br = self._call("browse", {"browseId": f"VL{playlist_id}"}, page_id=self.page_id)
        except urllib.error.HTTPError as err:
            if err.code == 404:
                raise SystemExit(f"Playlist {playlist_id} not found, or not visible to this account.") from None
            raise
        if self._browse_not_found(br):
            raise SystemExit(f"Playlist {playlist_id} not found, or not visible to this account.")
        for hdr in _find_key(br, "playlistHeaderRenderer"):
            title = _text_of(hdr.get("title"))
            if title:
                return title
        for hdr in _find_key(br, "pageHeaderViewModel"):
            title = (hdr.get("title") or {}).get("dynamicTextViewModel", {}).get("text", {}).get("content")
            if title:
                return title
        return playlist_id

    def playlist_items(self, playlist_id):
        """All entries in playlist order, including unavailable/hidden entries."""
        items = []
        seen_tokens = set()
        try:
            # params="wgYCCAA%3D" enables "Show unavailable videos" so backups and removals see every entry.
            resp = self._call(
                "browse",
                {"browseId": f"VL{playlist_id}", "params": "wgYCCAA%3D"},
                page_id=self.page_id,
            )
        except urllib.error.HTTPError as err:
            if err.code == 404:
                raise _http_error(404, "playlistNotFound") from None
            raise
        if self._browse_not_found(resp):
            raise _http_error(404, "playlistNotFound")

        while True:
            for r in _find_key(resp, "playlistVideoRenderer"):
                vid = r.get("videoId")
                svid = r.get("setVideoId")
                if not vid or not svid:
                    continue
                self._item_playlists[svid] = playlist_id
                items.append(
                    {
                        "item_id": svid,
                        "video_id": vid,
                        "title": _text_of(r.get("title")),
                        "position": len(items),
                    }
                )
            next_token = None
            for cmd in _find_key(resp, "continuationCommand"):
                if cmd.get("request") == "CONTINUATION_REQUEST_TYPE_BROWSE":
                    tok = cmd.get("token")
                    if tok and tok not in seen_tokens:
                        next_token = tok
                        break
            if not next_token:
                return items
            seen_tokens.add(next_token)
            resp = self._call("browse", {"continuation": next_token}, page_id=self.page_id)

    def create_playlist(self, title, description):
        res = self._call(
            "playlist/create",
            {"title": title, "privacyStatus": "PRIVATE", "description": description},
            page_id=self.page_id,
        )
        playlist_id = res.get("playlistId")
        if not playlist_id:
            raise RuntimeError(f"YouTube refused to create backup playlist: {str(res)[:200]}")
        return playlist_id

    def add_video(self, playlist_id, video_id):
        try:
            res = self._call(
                "browse/edit_playlist",
                {
                    "playlistId": playlist_id,
                    "actions": [{"addedVideoId": video_id, "action": "ACTION_ADD_VIDEO"}],
                },
                page_id=self.page_id,
            )
        except urllib.error.HTTPError as err:
            if err.code in (400, 403, 404):
                raise _http_error(404 if err.code != 403 else 403, "videoNotFound") from None
            raise
        if res.get("status") != "STATUS_SUCCEEDED":
            raise _http_error(404, "videoNotFound", str(res.get("status") or "failed"))

    def delete_item(self, item_id, playlist_id=None):
        pl_id = playlist_id or self._item_playlists.get(item_id) or self.playlist_id
        if not pl_id:
            raise RuntimeError(f"Don't know which playlist holds item {item_id}.")
        try:
            res = self._call(
                "browse/edit_playlist",
                {
                    "playlistId": pl_id,
                    "actions": [{"setVideoId": item_id, "action": "ACTION_REMOVE_VIDEO"}],
                    "params": "CAFAAQ%3D%3D",
                },
                page_id=self.page_id,
            )
        except urllib.error.HTTPError as err:
            if err.code in (400, 404):
                raise _http_error(404, "playlistItemNotFound") from None
            raise
        if res.get("status") != "STATUS_SUCCEEDED":
            raise _http_error(404, "playlistItemNotFound", str(res.get("status") or "failed"))
