r"""Manage the Updater's hidden background service (at logon + every 10 minutes).

Usage:
    python updater\setup_logon.py install     add Startup shortcut + 10-min Scheduled Task
    python updater\setup_logon.py uninstall   remove both
    python updater\setup_logon.py status      print current installation state (supports --json)

Both run pythonw.exe, so no window appears. No admin rights needed.
"""

import argparse
import base64
import json
import os
import subprocess
import sys
from pathlib import Path

import config

SHORTCUT_NAME = "BBMusicPlayer Updater.lnk"
TASK_NAME = "BBMusicPlayer Updater"
INTERVAL_MINUTES = 10
SCRIPT = config.SCRIPTS_DIR / "logon_check.pyw"


def _startup_dir():
    appdata = os.environ.get("APPDATA", "")
    return Path(appdata) / "Microsoft" / "Windows" / "Start Menu" / "Programs" / "Startup"


STARTUP_DIR = _startup_dir()


def _ps_quote(text):
    return "'" + str(text).replace("'", "''") + "'"


def _run_ps(script, capture=False):
    # -EncodedCommand avoids every command-line quoting problem.
    encoded = base64.b64encode(script.encode("utf-16-le")).decode()
    kwargs = {
        "check": not capture,
        "timeout": 30,
        "stdin": subprocess.DEVNULL,
    }
    if sys.platform == "win32":
        kwargs["creationflags"] = subprocess.CREATE_NO_WINDOW
    if capture:
        kwargs["stdout"] = subprocess.PIPE
        kwargs["stderr"] = subprocess.PIPE
        kwargs["text"] = True
    return subprocess.run(
        ["powershell", "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded],
        **kwargs,
    )


def status(startup_dir=None, check_task=True):
    """Return {"installed": bool, "shortcut": bool, "task": bool, "task_state": str}."""
    sdir = Path(startup_dir) if startup_dir is not None else _startup_dir()
    shortcut_ok = (sdir / SHORTCUT_NAME).exists()
    task_ok = False
    task_state = ""
    if check_task and sys.platform == "win32":
        ps = (
            f"$t = Get-ScheduledTask -TaskName {_ps_quote(TASK_NAME)} -ErrorAction SilentlyContinue; "
            "if ($t) { Write-Output $t.State }"
        )
        try:
            res = _run_ps(ps, capture=True)
            task_state = (res.stdout or "").strip()
            task_ok = bool(task_state)
        except Exception:
            task_ok = False
            task_state = ""
    return {
        "installed": bool(shortcut_ok or task_ok),
        "shortcut": bool(shortcut_ok),
        "task": bool(task_ok),
        "task_state": task_state,
        "task_name": TASK_NAME,
        "interval_minutes": INTERVAL_MINUTES,
        "log_file": str(config.LOG_DIR / "logon_check.log"),
    }


def install(startup_dir=None, install_task=True):
    if sys.platform != "win32":
        sys.exit("Background logon/scheduled task installer currently supports Windows only.")
    sdir = Path(startup_dir) if startup_dir is not None else _startup_dir()
    sdir.mkdir(parents=True, exist_ok=True)
    pythonw = Path(sys.executable).with_name("pythonw.exe")
    if not pythonw.exists():
        sys.exit(f"pythonw.exe not found next to {sys.executable}")
    shortcut = sdir / SHORTCUT_NAME
    script = f"""
        $s = (New-Object -ComObject WScript.Shell).CreateShortcut({_ps_quote(shortcut)})
        $s.TargetPath = {_ps_quote(pythonw)}
        $s.Arguments = {_ps_quote(f'"{SCRIPT}"')}
        $s.WorkingDirectory = {_ps_quote(config.SCRIPTS_DIR)}
        $s.Description = 'Sync BarkBark Music Player playlists in the background'
        $s.Save()
    """
    if install_task:
        script += f"""
        $action = New-ScheduledTaskAction -Execute {_ps_quote(pythonw)} -Argument {_ps_quote(f'"{SCRIPT}"')} -WorkingDirectory {_ps_quote(config.SCRIPTS_DIR)}
        $trigger = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes {INTERVAL_MINUTES})
        $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -MultipleInstances IgnoreNew -Hidden -ExecutionTimeLimit (New-TimeSpan -Hours 2)
        Register-ScheduledTask -TaskName {_ps_quote(TASK_NAME)} -Action $action -Trigger $trigger -Settings $settings -Description 'Sync BarkBark Music Player playlists every {INTERVAL_MINUTES} minutes' -Force | Out-Null
        """
    _run_ps(script)
    print(f"Installed: {shortcut}")
    if install_task:
        print(f"Scheduled task: {TASK_NAME} (every {INTERVAL_MINUTES} minutes, hidden)")
    print(
        f"It runs {SCRIPT.name} at logon and every {INTERVAL_MINUTES} minutes; "
        f"output goes to {config.LOG_DIR / 'logon_check.log'}"
    )


def uninstall(startup_dir=None, remove_task=True):
    sdir = Path(startup_dir) if startup_dir is not None else _startup_dir()
    shortcut = sdir / SHORTCUT_NAME
    removed_any = False
    if shortcut.exists():
        shortcut.unlink()
        print(f"Removed: {shortcut}")
        removed_any = True
    if remove_task and sys.platform == "win32":
        _run_ps(
            f"Unregister-ScheduledTask -TaskName {_ps_quote(TASK_NAME)} "
            "-Confirm:$false -ErrorAction SilentlyContinue"
        )
        print(f"Removed scheduled task: {TASK_NAME} (if present)")
        removed_any = True
    if not removed_any:
        print(f"Not installed (no {shortcut}).")


def main():
    parser = argparse.ArgumentParser(
        description="Run BarkBark Music Player Updater at logon and every 10 minutes."
    )
    parser.add_argument("action", choices=["install", "uninstall", "status"])
    parser.add_argument("--json", action="store_true", help="output status as JSON")
    args = parser.parse_args()
    if args.action == "install":
        install()
    elif args.action == "uninstall":
        uninstall()
    else:
        st = status()
        if args.json:
            print(json.dumps(st))
        else:
            state = "ON" if st["installed"] else "OFF"
            print(f"Background service: {state} (shortcut={st['shortcut']}, task={st['task']})")


if __name__ == "__main__":
    main()
