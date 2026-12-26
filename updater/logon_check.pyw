"""Runs at logon and every 10 minutes with no window to sync configured playlists.

Started by pythonw.exe from the Startup shortcut / Scheduled Task managed by
setup_logon.py. All output goes to <DATA_DIR>/logs/logon_check.log.
"""

import datetime
import socket
import sys
import time
import traceback

import config
import playlists
import sync_core

MAX_LOG_BYTES = 5_000_000
# Wi-Fi often isn't up yet right after logon.
NETWORK_WAIT_SECONDS = 300


def wait_for_network():
    deadline = time.monotonic() + NETWORK_WAIT_SECONDS
    while True:
        for host in ("www.youtube.com", "api.spotify.com"):
            try:
                socket.create_connection((host, 443), timeout=5).close()
                return True
            except OSError:
                continue
        if time.monotonic() > deadline:
            return False
        time.sleep(10)


def open_log():
    config.LOG_DIR.mkdir(parents=True, exist_ok=True)
    path = config.LOG_DIR / "logon_check.log"
    if path.exists() and path.stat().st_size > MAX_LOG_BYTES:
        path.replace(path.with_suffix(".old.log"))
    return open(path, "a", encoding="utf-8", errors="replace", buffering=1)


def main():
    log = open_log()
    # pythonw has no console; sys.stdout is None until redirected.
    sys.stdout = sys.stderr = log
    print(f"\n===== Updater check {datetime.datetime.now():%Y-%m-%d %H:%M:%S} =====")
    try:
        entries = playlists.load_playlists()
        if not entries:
            print("No playlists configured yet; nothing to sync.")
            return
        if not wait_for_network():
            print(f"No network connection after {NETWORK_WAIT_SECONDS}s; giving up until next check.")
            return
        multi = len(entries) > 1
        for i, entry in enumerate(entries, 1):
            if multi:
                print(f"\n--- [{i}/{len(entries)}] [{entry.provider.upper()}] {entry.name} ({entry.folder}) ---")
            try:
                with playlists.activate(entry):
                    sync_core.sync(provider=entry.provider)
            except sync_core.SyncBusy as err:
                print(f"{err} Skipping this check.")
                break
            except SystemExit as err:
                print(err)
            except Exception:
                traceback.print_exc()
    except sync_core.SyncBusy as err:
        print(f"{err} Skipping this check.")
    except SystemExit as err:
        print(err)
    except Exception:
        traceback.print_exc()
    finally:
        print(f"===== Finished {datetime.datetime.now():%H:%M:%S} =====")
        log.close()


if __name__ == "__main__":
    main()
