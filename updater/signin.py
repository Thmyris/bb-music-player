r"""Sign the Updater in to YouTube through a local browser.

yt-dlp can't log in to YouTube itself (YouTube blocks password and OAuth
logins for it). It borrows the login of a browser you are signed in to
YouTube with, by reading that browser's cookies on each run. This picks the
browser, checks that the login is there, and saves the choice in signin.json.

YouTube 2-way sync and --prune use the same browser login automatically when
client_secret.json is not present, so no Google Cloud OAuth project is needed.

Usage:
    python updater\signin.py                        interactive browser picker
    python updater\signin.py --status [--json]      show current sign-in status
    python updater\signin.py --list-browsers [--json]
    python updater\signin.py --set-browser LABEL    verify and save browser
    python updater\signin.py --signout              remove saved browser login
"""

import argparse
import json
import os
import sys
from pathlib import Path

import config

_LOCAL = Path(os.environ.get("LOCALAPPDATA", ""))
_ROAMING = Path(os.environ.get("APPDATA", ""))
_HOME = Path.home()


def _default_browsers():
    if sys.platform == "win32":
        return [
            ("Firefox", "firefox", None, _ROAMING / "Mozilla/Firefox/Profiles"),
            ("Chrome", "chrome", None, _LOCAL / "Google/Chrome/User Data"),
            ("Edge", "edge", None, _LOCAL / "Microsoft/Edge/User Data"),
            ("Brave", "brave", None, _LOCAL / "BraveSoftware/Brave-Browser/User Data"),
            ("Opera", "opera", None, _ROAMING / "Opera Software/Opera Stable"),
            ("Opera GX", "opera", str(_ROAMING / "Opera Software/Opera GX Stable"),
             _ROAMING / "Opera Software/Opera GX Stable"),
            ("Vivaldi", "vivaldi", None, _LOCAL / "Vivaldi/User Data"),
        ]
    if sys.platform == "darwin":
        support = _HOME / "Library/Application Support"
        return [
            ("Firefox", "firefox", None, support / "Firefox/Profiles"),
            ("Chrome", "chrome", None, support / "Google/Chrome"),
            ("Edge", "edge", None, support / "Microsoft Edge"),
            ("Brave", "brave", None, support / "BraveSoftware/Brave-Browser"),
            ("Opera", "opera", None, support / "com.operasoftware.Opera"),
            ("Vivaldi", "vivaldi", None, support / "Vivaldi"),
        ]
    cfg = _HOME / ".config"
    return [
        ("Firefox", "firefox", None, _HOME / ".mozilla/firefox"),
        ("Chrome", "chrome", None, cfg / "google-chrome"),
        ("Brave", "brave", None, cfg / "BraveSoftware/Brave-Browser"),
        ("Opera", "opera", None, cfg / "opera"),
        ("Vivaldi", "vivaldi", None, cfg / "vivaldi"),
    ]


# (label, yt-dlp browser name, profile, folder that shows it is installed).
# A profile path makes yt-dlp read that folder instead of the browser's default.
BROWSERS = _default_browsers()

# yt-dlp counts a YouTube login as LOGIN_INFO plus one of the SAPISID cookies.
_SAPISID = {"SAPISID", "__Secure-1PAPISID", "__Secure-3PAPISID"}


def installed_browsers():
    return [b for b in BROWSERS if b[3] and b[3].is_dir()]


def load():
    """The saved choice {"label", "browser", "profile"}, or None."""
    try:
        data = json.loads(config.SIGNIN_FILE.read_text(encoding="utf-8"))
        return data if isinstance(data, dict) and data.get("browser") else None
    except (FileNotFoundError, ValueError):
        return None


def save_choice(label, browser, profile=None):
    config.ensure_data_dir()
    config.SIGNIN_FILE.write_text(
        json.dumps({"label": label, "browser": browser, "profile": profile}, indent=1),
        encoding="utf-8",
    )


def sign_out():
    config.SIGNIN_FILE.unlink(missing_ok=True)


def cookie_option(signin_choice):
    """yt-dlp's cookiesfrombrowser value for a saved choice."""
    return (signin_choice["browser"], signin_choice.get("profile"), None, None)


def has_login(jar):
    names = {c.name for c in jar if c.domain.endswith("youtube.com")}
    return "LOGIN_INFO" in names and bool(names & _SAPISID)


class _Log:
    def __init__(self):
        self.lines = []

    # yt-dlp sends its screen messages ("Extracted N cookies ...") to debug.
    def debug(self, msg):
        self.lines.append(msg)

    info = warning = error = debug


def check(browser, profile=None):
    """Read the browser's cookies. Returns (signed in?, explanation)."""
    import yt_dlp

    log = _Log()
    ydl = yt_dlp.YoutubeDL({"cookiesfrombrowser": (browser, profile, None, None), "logger": log})
    try:
        jar = ydl.cookiejar
    except Exception as err:
        detail = next((l for l in reversed(log.lines) if "ERROR" in l or "Could not" in l), str(err))
        if "Could not copy" in detail:
            return False, (
                "The browser has its cookie file locked while it is running. "
                "Close it completely (also from the tray) and try again."
            )
        return False, f"Couldn't read the browser's cookies: {detail}"

    if has_login(jar):
        return True, "Signed in to YouTube."
    undecrypted = next((l for l in log.lines if "could not be decrypted" in l), None)
    if undecrypted:
        return False, (
            f"{undecrypted}. This browser encrypts its cookies in a way yt-dlp can't read "
            "(Chrome and Edge on Windows do this). Use Firefox instead."
        )
    return False, "No YouTube login found. Open youtube.com in that browser, sign in, then try again."


def find_browser(selector):
    low = selector.strip().lower()
    for entry in BROWSERS:
        if entry[0].lower() == low or entry[1].lower() == low:
            return entry
    return None


def main(argv=None):
    parser = argparse.ArgumentParser(description="Configure YouTube browser sign-in for the Updater.")
    parser.add_argument("--status", action="store_true", help="show current sign-in status")
    parser.add_argument("--list-browsers", action="store_true", help="list detected browsers")
    parser.add_argument("--set-browser", metavar="NAME", help="verify and save a browser login")
    parser.add_argument("--signout", action="store_true", help="remove saved browser login")
    parser.add_argument("--json", action="store_true", help="emit JSON output for non-interactive flags")
    args = parser.parse_args(argv)

    if args.status:
        current = load()
        oauth = config.CLIENT_SECRET_FILE.exists()
        payload = {
            "signed_in": bool(current or oauth),
            "method": "oauth" if oauth else ("browser" if current else "none"),
            "label": current["label"] if current else ("Google OAuth" if oauth else ""),
            "browser": current["browser"] if current else "",
        }
        if args.json:
            print(json.dumps(payload))
        else:
            print(f"YouTube sign-in: {payload['label'] or 'not signed in'}")
        return 0

    if args.list_browsers:
        found = [{"label": b[0], "browser": b[1]} for b in installed_browsers()]
        if args.json:
            print(json.dumps(found))
        else:
            for item in found:
                print(item["label"])
        return 0

    if args.signout:
        sign_out()
        if args.json:
            print(json.dumps({"ok": True, "message": "Signed out from YouTube."}))
        else:
            print("Signed out from YouTube. Age-restricted videos and browser-based playlist edits will be unavailable.")
        return 0

    if args.set_browser:
        entry = find_browser(args.set_browser)
        if not entry:
            msg = f"Unknown browser: {args.set_browser}"
            print(json.dumps({"ok": False, "message": msg}) if args.json else msg)
            return 1
        label, browser, profile, _ = entry
        ok, message = check(browser, profile)
        if ok:
            save_choice(label, browser, profile)
        if args.json:
            print(json.dumps({"ok": ok, "label": label, "message": message}))
        else:
            print(message)
            if ok:
                print(f"Saved. Updater now uses your {label} login; stay signed in to YouTube there.")
        return 0 if ok else 1

    current = load()
    print("YouTube sign-in")
    print("---------------")
    print(f"Now: {'signed in through ' + current['label'] if current else 'not signed in'}")
    print()
    print("The Updater borrows the YouTube login of one of your browsers.")
    print("Pick the browser you are signed in to YouTube with. Firefox works best;")
    print("Chrome and Edge on Windows usually can't be read.")
    print()
    browsers = installed_browsers()
    for i, (label, *_rest) in enumerate(browsers, 1):
        print(f"  {i}  {label}")
    if current:
        print("  0  Sign out (sync without a YouTube login)")
    choice = input("\nNumber (Enter to leave it as it is): ").strip()

    if not choice:
        return 0
    if choice == "0" and current:
        sign_out()
        print("Signed out. Age-restricted videos will fail again.")
        return 0
    if not choice.isdigit() or not 1 <= int(choice) <= len(browsers):
        print("No such option; nothing changed.")
        return 1

    label, browser, profile, _ = browsers[int(choice) - 1]
    print(f"Reading {label}'s cookies...")
    ok, message = check(browser, profile)
    print(message)
    if not ok:
        print("Nothing changed.")
        return 1
    save_choice(label, browser, profile)
    print(f"Saved. Updater now uses your {label} login; stay signed in to YouTube there.")
    print("Age-restricted videos that failed before are retried on the next sync.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
