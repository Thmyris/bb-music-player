r"""Spotify OAuth 2.0 PKCE login helper for BarkBark Music Player Updater.

Users supply their own Spotify Developer Client ID (free at developer.spotify.com)
with redirect URI set to: http://127.0.0.1:8888/callback

Usage:
    python updater\spotify_auth.py                          interactive sign-in
    python updater\spotify_auth.py --client-id ID           save client ID & sign in via browser
    python updater\spotify_auth.py --status [--json]        show current sign-in status
    python updater\spotify_auth.py --signout [--json]       remove saved Spotify token
"""

from __future__ import annotations

import argparse
import http.server
import json
import secrets
import sys
import threading
import urllib.parse
import webbrowser
from typing import Optional

import spotify_api


def _parse_redirect(uri: str):
    parsed = urllib.parse.urlparse(uri)
    host = parsed.hostname or "127.0.0.1"
    port = parsed.port or 8888
    path = parsed.path or "/callback"
    return host, port, path


def run_pkce_login(
    client_id: str,
    redirect_uri: str = spotify_api.DEFAULT_REDIRECT_URI,
    timeout: int = 180,
    open_browser: bool = True,
) -> dict:
    """Run local HTTP loopback callback server and complete OAuth 2.0 PKCE flow."""
    client_id = client_id.strip()
    if not client_id:
        raise ValueError("Spotify Client ID is required.")
    host, port, expected_path = _parse_redirect(redirect_uri)
    verifier, challenge = spotify_api.generate_pkce_pair()
    expected_state = secrets.token_urlsafe(24)
    result: dict = {}
    done = threading.Event()

    class CallbackHandler(http.server.BaseHTTPRequestHandler):
        def do_GET(self):
            parsed = urllib.parse.urlparse(self.path)
            if parsed.path != expected_path:
                self.send_response(404)
                self.end_headers()
                return
            qs = urllib.parse.parse_qs(parsed.query)
            error = (qs.get("error") or [""])[0]
            state = (qs.get("state") or [""])[0]
            code = (qs.get("code") or [""])[0]
            if error:
                result["error"] = error
                html = f"<h2>Spotify sign-in failed: {error}</h2><p>You can close this tab.</p>"
            elif state != expected_state:
                result["error"] = "State mismatch in OAuth callback."
                html = "<h2>Sign-in verification failed.</h2><p>You can close this tab.</p>"
            elif not code:
                result["error"] = "Missing authorization code."
                html = "<h2>Missing authorization code.</h2><p>You can close this tab.</p>"
            else:
                result["code"] = code
                html = (
                    "<h2>Signed in to Spotify!</h2>"
                    "<p>You can close this tab and return to BarkBark Music Player.</p>"
                )
            body = f"<html><body style='font-family:sans-serif;background:#121216;color:#eee;padding:2rem'>{html}</body></html>"
            self.send_response(200)
            self.send_header("Content-Type", "text/html; charset=utf-8")
            self.end_headers()
            self.wfile.write(body.encode("utf-8"))
            done.set()

        def log_message(self, format, *args):
            return

    server = http.server.HTTPServer((host, port), CallbackHandler)
    server.timeout = 1.0
    auth_url = spotify_api.build_authorize_url(client_id, challenge, expected_state, redirect_uri)
    print(f"Opening browser for Spotify login...\nIf it does not open, visit:\n  {auth_url}", flush=True)

    if open_browser:
        try:
            webbrowser.open(auth_url)
        except Exception:
            pass

    def serve():
        while not done.is_set():
            server.handle_request()

    thread = threading.Thread(target=serve, daemon=True)
    thread.start()
    finished = done.wait(timeout=timeout)
    server.server_close()

    if not finished:
        raise TimeoutError(f"Spotify sign-in timed out after {timeout}s.")
    if "error" in result:
        raise RuntimeError(result["error"])

    spotify_api.save_auth_config(client_id, redirect_uri)
    token = spotify_api.exchange_code(client_id, result["code"], verifier, redirect_uri)
    api = spotify_api.SpotifyAPI(token["access_token"])
    user = {}
    try:
        user = api.current_user()
    except Exception:
        pass
    display_name = user.get("display_name") or user.get("id") or "Spotify account"
    saved_auth = spotify_api.load_auth_config()
    saved_auth["display_name"] = display_name
    import config

    config.SPOTIFY_AUTH_FILE.write_text(json.dumps(saved_auth, indent=2) + "\n", encoding="utf-8")
    return {"ok": True, "display_name": display_name, "client_id": client_id}


def status_info() -> dict:
    auth = spotify_api.load_auth_config()
    tok = spotify_api.load_token()
    return {
        "signed_in": bool(tok),
        "client_id": auth.get("client_id", ""),
        "redirect_uri": auth.get("redirect_uri", spotify_api.DEFAULT_REDIRECT_URI),
        "display_name": auth.get("display_name", "") if tok else "",
    }


def main(argv: Optional[list] = None) -> int:
    parser = argparse.ArgumentParser(description="Sign in to Spotify using OAuth 2.0 PKCE.")
    parser.add_argument("--client-id", help="Spotify Developer App Client ID")
    parser.add_argument("--redirect-uri", default=spotify_api.DEFAULT_REDIRECT_URI)
    parser.add_argument("--status", action="store_true", help="show current Spotify login status")
    parser.add_argument("--signout", action="store_true", help="sign out from Spotify")
    parser.add_argument("--json", action="store_true", help="emit JSON output")
    args = parser.parse_args(argv)

    if args.status:
        info = status_info()
        if args.json:
            print(json.dumps(info))
        else:
            state = f"signed in as {info['display_name'] or 'Spotify user'}" if info["signed_in"] else "not signed in"
            print(f"Spotify sign-in: {state}")
        return 0

    if args.signout:
        spotify_api.sign_out()
        if args.json:
            print(json.dumps({"ok": True, "message": "Signed out from Spotify."}))
        else:
            print("Signed out from Spotify.")
        return 0

    cfg = spotify_api.load_auth_config()
    client_id = (args.client_id or cfg.get("client_id") or "").strip()
    if not client_id:
        print("Spotify Sign-In (OAuth 2.0 PKCE)")
        print("--------------------------------")
        print("1. Go to https://developer.spotify.com/dashboard and create an app.")
        print(f"2. Add Redirect URI: {args.redirect_uri}")
        print("3. Paste the app's Client ID below (no Client Secret needed).")
        client_id = input("\nSpotify Client ID: ").strip()
    if not client_id:
        msg = "Cancelled (no Client ID provided)."
        print(json.dumps({"ok": False, "message": msg}) if args.json else msg)
        return 1

    try:
        res = run_pkce_login(client_id, args.redirect_uri)
    except Exception as err:
        if args.json:
            print(json.dumps({"ok": False, "message": str(err)}))
        else:
            print(f"Spotify sign-in failed: {err}")
        return 1

    if args.json:
        print(json.dumps(res))
    else:
        print(f"Signed in to Spotify as {res['display_name']}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
