"""Send local audio files to the Windows Recycle Bin silently (never permanent delete).

Validates before calling SHFileOperationW that:
  - the path is absolute, exists, and is shorter than MAX_PATH (260 chars),
  - the drive is a fixed drive with an active Recycle Bin (not set to nuke on delete),
  - the file fits inside the drive's Recycle Bin capacity.

If any check fails, refuses without touching the file so Windows can never
silently fall back to a permanent delete. Uses FOF_SILENT | FOF_NOERRORUI |
FOF_NOCONFIRMATION so background runs never open a dialog or steal focus.
"""

from __future__ import annotations

import ctypes
import os
import sys
from pathlib import Path
from typing import Tuple

MAX_PATH = 260
FO_DELETE = 0x0003
FLAGS = (
    0x0040   # FOF_ALLOWUNDO: move to Recycle Bin
    | 0x0010  # FOF_NOCONFIRMATION: no confirmation prompt
    | 0x0200  # FOF_NOCONFIRMMKDIR
    | 0x0004  # FOF_SILENT: no progress dialog
    | 0x0400  # FOF_NOERRORUI: return error code instead of UI popup
)
DRIVE_FIXED = 3

if sys.platform == "win32":
    import winreg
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

    class _SHQUERYRBINFO(ctypes.Structure):
        _pack_ = 8 if _64 else 1
        _fields_ = [
            ("cbSize", wintypes.DWORD),
            ("i64Size", ctypes.c_longlong),
            ("i64NumItems", ctypes.c_longlong),
        ]

    _shell32 = ctypes.WinDLL("shell32", use_last_error=True)
    _kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    _shell32.SHFileOperationW.argtypes = [ctypes.POINTER(_SHFILEOPSTRUCTW)]
    _shell32.SHFileOperationW.restype = ctypes.c_int
    _shell32.SHQueryRecycleBinW.argtypes = [wintypes.LPCWSTR, ctypes.POINTER(_SHQUERYRBINFO)]
    _shell32.SHQueryRecycleBinW.restype = ctypes.c_long
    _kernel32.GetVolumePathNameW.argtypes = [wintypes.LPCWSTR, wintypes.LPWSTR, wintypes.DWORD]
    _kernel32.GetVolumePathNameW.restype = wintypes.BOOL
    _kernel32.GetDriveTypeW.argtypes = [wintypes.LPCWSTR]
    _kernel32.GetDriveTypeW.restype = wintypes.UINT
    _kernel32.GetVolumeNameForVolumeMountPointW.argtypes = [wintypes.LPCWSTR, wintypes.LPWSTR, wintypes.DWORD]
    _kernel32.GetVolumeNameForVolumeMountPointW.restype = wintypes.BOOL


def _reg_dword(hive, key: str, name: str):
    try:
        with winreg.OpenKey(hive, key) as handle:
            val, kind = winreg.QueryValueEx(handle, name)
    except OSError:
        return None
    return int(val) if kind == winreg.REG_DWORD else None


def _bin_room(path_str: str) -> Tuple[int | None, str]:
    buf = ctypes.create_unicode_buffer(1024)
    if not _kernel32.GetVolumePathNameW(path_str, buf, len(buf)):
        return None, "Windows couldn't determine which drive holds the file"
    root = buf.value
    if _kernel32.GetDriveTypeW(root) != DRIVE_FIXED:
        return None, f"{root} is not a fixed drive, so it has no Recycle Bin"
    info = _SHQUERYRBINFO()
    info.cbSize = ctypes.sizeof(info)
    if _shell32.SHQueryRecycleBinW(root, ctypes.byref(info)) != 0:
        return None, f"Windows has no Recycle Bin for {root}"
    policy_key = r"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer"
    for hive in (winreg.HKEY_CURRENT_USER, winreg.HKEY_LOCAL_MACHINE):
        if _reg_dword(hive, policy_key, "NoRecycleFiles") == 1:
            return None, "Windows policy NoRecycleFiles disables the Recycle Bin"
    vol = ctypes.create_unicode_buffer(64)
    if _kernel32.GetVolumeNameForVolumeMountPointW(root, vol, len(vol)):
        start, end = vol.value.find("{"), vol.value.find("}")
        if 0 <= start < end:
            guid = vol.value[start : end + 1]
            vol_key = rf"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{guid}"
            if _reg_dword(winreg.HKEY_CURRENT_USER, vol_key, "NukeOnDelete") == 1:
                return None, f"the Recycle Bin on {root} is set to delete files permanently"
            mb = _reg_dword(winreg.HKEY_CURRENT_USER, vol_key, "MaxCapacity")
            if mb:
                return mb * 1024 * 1024, ""
    return None, ""


def recycle_file(path: Path) -> Tuple[bool, str]:
    """Move `path` to the Windows Recycle Bin. Returns (ok, reason_if_failed)."""
    if sys.platform != "win32":
        return False, "Recycle Bin helper is only supported on Windows"
    norm = os.path.normpath(str(path))
    if not os.path.isabs(norm):
        return False, f"not an absolute path: {norm}"
    if norm.startswith("\\\\?\\"):
        return False, "extended \\\\?\\ paths are not supported by the Recycle Bin"
    if not os.path.lexists(norm):
        return True, ""
    if os.path.isdir(norm):
        return False, f"expected a file, got a directory: {norm}"
    if len(norm) >= MAX_PATH:
        return False, f"path is {len(norm)} characters (>= {MAX_PATH}; Windows would bypass the Recycle Bin)"
    room, why = _bin_room(norm)
    if why:
        return False, why
    try:
        size = os.lstat(norm).st_size
    except OSError:
        size = 0
    if room is not None and size > room:
        return False, f"file ({size >> 20} MB) is larger than the Recycle Bin ({room >> 20} MB)"

    buf = ctypes.create_unicode_buffer(norm + "\0\0")
    op = _SHFILEOPSTRUCTW()
    op.wFunc = FO_DELETE
    op.pFrom = ctypes.cast(buf, wintypes.LPCWSTR)
    op.fFlags = FLAGS
    code = _shell32.SHFileOperationW(ctypes.byref(op))
    if op.fAnyOperationsAborted:
        return False, "Recycle Bin operation was aborted"
    if code != 0:
        return False, f"SHFileOperationW failed with code 0x{code:X}"
    if os.path.lexists(norm):
        return False, "file is still present after SHFileOperationW (in use by another program?)"
    return True, ""
