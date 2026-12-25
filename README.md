<p align="center">
  <img src="docs/logo.png" width="128" alt="BarkBark Music Player">
</p>

# BarkBark Music Player

A lightweight, focused BarkBark Suite Android music player with passive Tailscale PC syncing, full ReplayGain 2.0 (playback + scanning on both phone and PC), Android Auto, MediaStyle notification controls, Bluetooth auto-play, an independent in-app volume slider, and GitHub Releases self-updates.

## Features

- **Core playback & starred playlists:** Play/Pause, Next, Previous, Seek bar, Shuffle, Repeat (Off / All / One), **★ Starred** filter, YouTube-style quick-star playlists (tap star to add to latest used playlist / **Favorites**, hold star to pick, create, or rename playlists), and a 2-second-cooldown **Yes / No** delete button on **Player** to remove the playing track from your PC music folder via BarkBark Jarvis (Recycle Bin).
- **Independent in-app volume slider:** Adjust playback volume inside the app independently from Android's system media volume.
- **ReplayGain 2.0 (EBU R128 @ -18 LUFS):**
  - Real-time ExoPlayer PCM `AudioProcessor` with `Off`, `Track`, `Album`, and `Auto` (Album sequentially / Track on shuffle) modes, separate preamps for tagged vs. untagged tracks, and peak clipping prevention.
  - Parses embedded tags from FLAC, Ogg Vorbis, Opus (`R128_*_GAIN` with +5 dB offset), MP3 (ID3v2 `TXXX`/`RVA2` & APEv2), and MP4/M4A.
  - Built-in **on-device** EBU R128 scanner (`MediaCodec` + ITU-R BS.1770-4) and **PC-side** scanner (`ffmpeg ebur128` with pure-Python WAV fallback) — **Track scan** by default with an optional **Album scan** mode.
- **Passive Tailscale / LAN PC sync:** Background WorkManager differential sync pulls new/changed tracks and `.m3u`/`.m3u8` + folder playlists from your PC server for offline playback.
- **Custom & movable music folder:** Displays the exact download location in-app, lets you choose any phone or SD-card folder, or moves your current music folder (with all music inside and automatic rollback/recovery fallback if interrupted) to a new location while preserving playlists and ReplayGain metadata.
- **Android Auto & Media Notification:** Powered by Jetpack Media3 `MediaLibraryService` for system media notifications, lockscreen controls, and Android Auto browsing/playback.
- **Bluetooth Auto-Play:** Automatically resumes playback when a Bluetooth audio device connects (with optional comma-separated device name filter).
- **BarkBark Self-Updater:** In-app update checks from GitHub Releases (supports both public and private repos via guided read-only token setup in Settings).

## Syncing with BarkBark Jarvis (recommended) or Standalone PC Server

1. **With BarkBark Jarvis (no extra server or token needed):**
   - Enable **Voice server** and **File hosting & music sync** in BarkBark Jarvis (`Ctrl+Alt+R`), and set your `music` folder.
   - In BarkBark Music Player **Settings → BarkBark Jarvis / PC Sync Server**, enter your PC's Tailscale Serve address (`pc-name.tailnet.ts.net`), leave the Sync Token blank, and tap **Test** or **Sync Now**.

2. **With the standalone PC Sync Server (Tailscale / LAN):**

Zero third-party Python dependencies (Python 3.10+; `ffmpeg` on PATH enables fast PC-side ReplayGain scanning across all formats):

```powershell
python pc_server/server.py --music "D:\Music" --port 8765 --token "your-secret" --scan-on-start
```

Or double-click `Start PC Server.bat` on Windows for guided first-time setup. The server automatically prints your Tailscale IP (`http://100.x.y.z:8765`) and LAN IP to enter in the app's **Settings → BarkBark Jarvis / PC Sync Server**.

## Build & Tests

```powershell
# Android unit tests (ReplayGain DSP, tag parser, EBU R128 analyzer, sync client, Bluetooth, updater)
.\gradlew.bat testDebugUnitTest

# PC server unit & integration tests
python -m unittest pc_server/test_server.py -v

# Build release APK
.\gradlew.bat assembleRelease
```

To regenerate icons (requires `BARKBARK_ASSETS` pointing to the BarkBark suite assets directory):

```powershell
python tools/make_icon.py
```
