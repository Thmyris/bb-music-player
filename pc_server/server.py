"""BarkBark Music Player — PC Sync Server (Tailscale & LAN).

Serves your local music library, playlists (.m3u/.m3u8 and folders), and ReplayGain 2.0 metadata
over HTTP so BarkBark Music Player on Android can passively sync files over Tailscale.

Usage:
    python pc_server/server.py --music "D:\\Music" [--playlists "D:\\Playlists"] [--port 8765] [--token SECRET]
"""
from __future__ import annotations

import argparse
import hmac
import json
import os
import re
import socket
import subprocess
import sys
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from typing import Optional
from urllib.parse import parse_qs, unquote, urlparse

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from library import MusicLibrary  # noqa: E402

CONTENT_TYPES = {
    ".mp3": "audio/mpeg",
    ".flac": "audio/flac",
    ".ogg": "audio/ogg",
    ".oga": "audio/ogg",
    ".opus": "audio/opus",
    ".m4a": "audio/mp4",
    ".mp4": "audio/mp4",
    ".aac": "audio/aac",
    ".wav": "audio/wav",
}


def detect_tailscale_ip() -> Optional[str]:
    """Returns this PC's Tailscale IPv4 (100.64.0.0/10) if Tailscale is running."""
    try:
        proc = subprocess.run(
            ["tailscale", "ip", "-4"],
            stdin=subprocess.DEVNULL,
            stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL,
            text=True,
            timeout=3,
        )
        if proc.returncode == 0:
            for line in proc.stdout.splitlines():
                ip = line.strip()
                if re.match(r"^100\.\d+\.\d+\.\d+$", ip):
                    return ip
    except (OSError, subprocess.TimeoutExpired):
        pass
    return None


def detect_lan_ip() -> Optional[str]:
    try:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
            s.connect(("8.8.8.8", 80))
            return s.getsockname()[0]
    except OSError:
        return None


def make_handler(library: MusicLibrary, token: str):
    expected_token = token.strip()

    class Handler(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"

        def log_message(self, fmt: str, *args) -> None:
            sys.stdout.write(f"[BBMusic] {self.address_string()} - {fmt % args}\n")
            sys.stdout.flush()

        def _authorized(self) -> bool:
            if not expected_token:
                return True
            hdr = self.headers.get("X-Sync-Token", "").strip()
            if not hdr:
                auth = self.headers.get("Authorization", "").strip()
                if auth.lower().startswith("bearer "):
                    hdr = auth[7:].strip()
            return bool(hdr) and hmac.compare_digest(hdr, expected_token)

        def _send_json(self, status: int, payload: dict) -> None:
            body = json.dumps(payload).encode("utf-8")
            self.send_response(status)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Connection", "close")
            self.end_headers()
            self.wfile.write(body)

        def do_GET(self) -> None:
            if not self._authorized():
                self._send_json(HTTPStatus.UNAUTHORIZED, {"error": "Unauthorized"})
                return

            path = urlparse(self.path).path
            if path == "/api/health":
                self._send_json(HTTPStatus.OK, library.health())
                return

            if path == "/api/manifest":
                self._send_json(HTTPStatus.OK, library.manifest())
                return

            if path.startswith("/api/file/"):
                track_id = path[len("/api/file/") :].strip("/")
                track = library.get_track(track_id)
                if not track or not os.path.isfile(track.abs_path):
                    self._send_json(HTTPStatus.NOT_FOUND, {"error": "Track not found"})
                    return
                self._stream_file(track.abs_path)
                return

            self._send_json(HTTPStatus.NOT_FOUND, {"error": "Not found"})

        def do_POST(self) -> None:
            if not self._authorized():
                self._send_json(HTTPStatus.UNAUTHORIZED, {"error": "Unauthorized"})
                return

            parsed = urlparse(self.path)
            path = parsed.path
            if path == "/api/scan-replaygain":
                qs = parse_qs(parsed.query)
                mode = (qs.get("mode", ["track"])[0] or "track").strip().lower()
                status_msg = library.start_background_scan(album_gain=(mode == "album"))
                self._send_json(HTTPStatus.OK, {"status": status_msg})
                return

            if path.startswith("/api/delete/"):
                track_id = unquote(path[len("/api/delete/") :]).strip("/")
                res, status_code, err = library.delete_track(track_id)
                if res is None:
                    self._send_json(status_code, {"ok": False, "error": err})
                else:
                    self._send_json(HTTPStatus.OK, res)
                return

            self._send_json(HTTPStatus.NOT_FOUND, {"error": "Not found"})

        def _stream_file(self, abs_path: str) -> None:
            size = os.path.getsize(abs_path)
            ext = os.path.splitext(abs_path)[1].lower()
            ctype = CONTENT_TYPES.get(ext, "application/octet-stream")

            start = 0
            end = size - 1
            status = HTTPStatus.OK

            range_hdr = self.headers.get("Range")
            if range_hdr and range_hdr.startswith("bytes="):
                spec = range_hdr[6:].split(",")[0].strip()
                parts = spec.split("-", 1)
                try:
                    if parts[0]:
                        start = int(parts[0])
                        end = int(parts[1]) if len(parts) > 1 and parts[1] else size - 1
                    elif len(parts) > 1 and parts[1]:
                        suffix = int(parts[1])
                        start = max(0, size - suffix)
                        end = size - 1
                    if start < 0 or start > end or end >= size:
                        self.send_response(HTTPStatus.REQUESTED_RANGE_NOT_SATISFIABLE)
                        self.send_header("Content-Range", f"bytes */{size}")
                        self.send_header("Content-Length", "0")
                        self.end_headers()
                        return
                    status = HTTPStatus.PARTIAL_CONTENT
                except ValueError:
                    start, end, status = 0, size - 1, HTTPStatus.OK

            length = max(0, end - start + 1)
            self.send_response(status)
            self.send_header("Content-Type", ctype)
            self.send_header("Accept-Ranges", "bytes")
            self.send_header("Content-Length", str(length))
            if status == HTTPStatus.PARTIAL_CONTENT:
                self.send_header("Content-Range", f"bytes {start}-{end}/{size}")
            self.send_header("Connection", "close")
            self.end_headers()

            try:
                with open(abs_path, "rb") as f:
                    f.seek(start)
                    remaining = length
                    while remaining > 0:
                        chunk = f.read(min(65536, remaining))
                        if not chunk:
                            break
                        self.wfile.write(chunk)
                        remaining -= len(chunk)
            except (BrokenPipeError, ConnectionResetError):
                pass

    return Handler


def create_server(
    music_dir: str,
    host: str = "0.0.0.0",
    port: int = 8765,
    playlists_dir: Optional[str] = None,
    token: str = "",
    cache_path: Optional[str] = None,
) -> tuple[ThreadingHTTPServer, MusicLibrary]:
    library = MusicLibrary(music_dir=music_dir, playlists_dir=playlists_dir, cache_path=cache_path)
    httpd = ThreadingHTTPServer((host, port), make_handler(library, token))
    return httpd, library


def main(argv: Optional[list[str]] = None) -> None:
    parser = argparse.ArgumentParser(description="BarkBark Music Player PC Sync Server")
    parser.add_argument("--music", required=True, help="Path to your PC music directory")
    parser.add_argument("--playlists", default=None, help="Optional directory containing .m3u/.m3u8 playlists")
    parser.add_argument("--host", default="0.0.0.0", help="Bind address (default 0.0.0.0 for Tailscale + LAN)")
    parser.add_argument("--port", type=int, default=8765, help="HTTP port (default 8765)")
    parser.add_argument("--token", default="", help="Optional shared sync token (recommended)")
    parser.add_argument("--scan-on-start", action="store_true", help="Scan missing ReplayGain on startup")
    parser.add_argument("--album-scan", action="store_true", help="Include Album Gain when scanning on startup")
    args = parser.parse_args(argv)

    if not os.path.isdir(args.music):
        sys.exit(f"Music folder does not exist: {args.music}")

    httpd, library = create_server(
        music_dir=args.music,
        host=args.host,
        port=args.port,
        playlists_dir=args.playlists,
        token=args.token,
    )

    if args.scan_on_start:
        library.start_background_scan(album_gain=args.album_scan)

    health = library.health()
    ts_ip = detect_tailscale_ip()
    lan_ip = detect_lan_ip()

    print("=" * 60)
    print("BarkBark Music Server running")
    print(f"  Music dir : {library.music_dir}")
    print(f"  Tracks    : {health['track_count']} ({health['rg_scanned_count']} with ReplayGain)")
    print(f"  Playlists : {health['playlist_count']}")
    print(f"  Auth token: {'ENABLED' if args.token else 'none (open on tailnet/LAN)'}")
    if ts_ip:
        print(f"  Tailscale : http://{ts_ip}:{args.port}")
    else:
        print("  Tailscale : not detected (check `tailscale status`)")
    if lan_ip:
        print(f"  Local LAN : http://{lan_ip}:{args.port}")
    print("=" * 60)
    print("Press Ctrl+C to stop.")

    try:
        httpd.serve_forever()
    except KeyboardInterrupt:
        print("\nStopping BarkBark Music Server...")
    finally:
        httpd.server_close()


if __name__ == "__main__":
    main()
