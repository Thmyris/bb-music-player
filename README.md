<div align="center">

<h1><img src="docs/logo.png" width="44" align="absmiddle" alt=""> BarkBark Music Player</h1>

A fast, zero-bloat music player for **Windows** and **Android** with ReplayGain 2.0, **2-way YouTube & Spotify playlist sync** (cloud playlist and files on devices are fully synced, with duplicate detection & background sync), Tailscale PC sync, pause-after-track delay.

[![Latest release](https://img.shields.io/github/v/release/Thmyris/bb-music-player?style=for-the-badge&color=2ea043)](https://github.com/Thmyris/bb-music-player/releases/latest)
[![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/Thmyris/bb-music-player/releases/latest)
[![Android](https://img.shields.io/badge/Android-8.0%2B-3DDC84?style=for-the-badge&logo=android&logoColor=black)](https://github.com/Thmyris/bb-music-player/releases/latest)
[![GitHub stars](https://img.shields.io/github/stars/Thmyris/bb-music-player?style=for-the-badge&logo=github&color=e3b341)](https://github.com/Thmyris/bb-music-player/stargazers)

<img src="docs/screenshots/foobar-dense-v2.png" height="240" alt="BarkBark Music Player for Windows: Foobar Dense layout">&nbsp;&nbsp;<img src="docs/screenshots/modern-sidebar-v2.png" height="240" alt="BarkBark Music Player for Windows: Modern Sidebar layout">&nbsp;&nbsp;<img src="docs/screenshots/android-player.png" height="240" alt="BarkBark Music Player for Android: Player screen">

</div>

## Features

**Windows Desktop (`windows/`):** Native `.NET Framework 4.x` WinForms x64 executable (~300 KB, zero Electron bloat) with two switchable layouts (**Foobar Dense** and **Modern Sidebar**), real-time dB-scaled FFT spectrum analyzer, metadata inspector, tabbed virtual playlists with multi-select and drag reordering, instant `waveOut` volume control, global keyboard/mouse hotkeys, hover Back/Forward track switching, pause-after-track cooldown delay, resume-from-last-position, [BarkBark Taskbar (`bb-taskbar`)](https://github.com/Thmyris/bb-taskbar) embedding over named pipe, safe Recycle Bin delete with a 3-second cooldown, integrated **Updater** (**Library → Updater...**) for 2-way YouTube & Spotify playlist sync with an optional hidden 10-minute background service, and every audio format via `ffmpeg`/`ffprobe`.

**Android (`android/app/`):** Lightweight Kotlin + Jetpack Compose player with Android Auto, MediaStyle lockscreen/notification controls, Bluetooth auto-play, independent in-app volume slider, YouTube-style quick-star playlists, pause-after-track cooldown delay, movable music folder (internal or SD card), and passive Tailscale/LAN PC sync.

**ReplayGain 2.0 (EBU R128 @ -18 LUFS):** Shared across both platforms — `Track (recommended)` default, `Album`, `Auto`, and `Off` modes, dual preamps (`+0.0 dB` default without RG), peak clipping guard, embedded tag parsing (FLAC, Ogg Vorbis, Opus `R128_*_GAIN`, MP3 ID3v2/APEv2, M4A), and built-in **on-device** (`MediaCodec`) and **PC** (`ffmpeg ebur128`) scanners.

**Embedded Taskbar Controls (Windows):** Works with **[BarkBark Taskbar (`bb-taskbar`)](https://github.com/Thmyris/bb-taskbar)** *(repository is currently private)* to dock a compact control capsule right next to your system tray instead of taking up a taskbar button. Over a local named pipe (`\\.\pipe\BBMusicPlayer_Control_v1`), it shows **Previous / Play-Pause / Next** controls with the live track title (or pause-after-track countdown), lets you click the track name to show/raise/hide the player, middle-click to play/pause, scroll to adjust volume with an inline bar (synced to your configured volume step), and right-click for quick actions. Toggle it anytime in **Options → Embed controls in BB Taskbar** (or via **Hide embedded player from taskbar** in the capsule's right-click menu).

<p align="center"><img src="docs/screenshots/taskbar-embed.png" width="100%" alt="BarkBark Music Player embedded in BarkBark Taskbar showing now playing, pause-after-track countdown, and scroll-wheel volume overlay"></p>

**Self-updates:** Both apps check GitHub Releases from this repository — `BBMusicPlayer-android.apk` on Android, `BBMusicPlayer-Setup-win.exe` / `BBMusicPlayer-Portable-win.zip` on Windows.

<table>
  <tr>
    <td align="center" width="50%"><img src="docs/screenshots/modern-sidebar-v2.png" alt="Modern Sidebar layout"><br><b>Modern Sidebar (Windows)</b></td>
    <td align="center" width="50%"><img src="docs/screenshots/replaygain.png" alt="ReplayGain Settings and scanner"><br><b>ReplayGain 2.0 &amp; Scanner (Windows)</b></td>
  </tr>
  <tr>
    <td align="center" width="50%"><img src="docs/screenshots/pause-delay.png" alt="Pause after track dialog"><br><b>Pause After Track (Windows)</b></td>
    <td align="center" width="50%"><img src="docs/screenshots/hotkeys.png" alt="Global Hotkeys dialog"><br><b>Global Hotkeys (Windows)</b></td>
  </tr>
</table>

<table align="center">
  <tr>
    <td align="center" width="33%"><img src="docs/screenshots/android-player.png" width="240" alt="Android Player screen playing Midnight Drive"><br><b>Android Player (Playing)</b></td>
    <td align="center" width="33%"><img src="docs/screenshots/android-library.png" width="240" alt="Android Library screen with ReplayGain tags"><br><b>Android Library</b></td>
    <td align="center" width="33%"><img src="docs/screenshots/android-settings.png" width="240" alt="Android Settings screen with sync, ReplayGain, and Pause after track"><br><b>Android Settings</b></td>
  </tr>
</table>

## Download

Go to the [latest release](https://github.com/Thmyris/bb-music-player/releases/latest) page — every release ships both platforms side by side:

- **Windows:** `BBMusicPlayer-Setup-win.exe` (installer) or `BBMusicPlayer-Portable-win.zip`
- **Android:** `BBMusicPlayer-android.apk`

## Syncing Android with your PC

1. **With BarkBark Jarvis (recommended — no extra server or token):**
   - Enable **Voice server** and **File hosting & music sync** in BarkBark Jarvis (`Ctrl+Alt+R`), and set your `music` folder.
   - In Android **Settings → BarkBark Jarvis / PC Sync Server**, enter your PC's Tailscale Serve address (`pc-name.tailnet.ts.net`), leave the Sync Token blank, and tap **Test** or **Sync Now**.

2. **With the standalone PC Sync Server (Tailscale / LAN):**

Zero third-party Python dependencies (Python 3.10+; `ffmpeg` on `PATH` enables fast PC-side ReplayGain scanning across all formats):

```powershell
python pc_server/server.py --music "D:\Music" --port 8765 --token "your-secret" --scan-on-start
```

Or double-click `Start PC Server.bat` on Windows for guided first-time setup.

## Building it yourself

### Windows

No SDK or NuGet packages needed (uses the Windows-bundled `.NET Framework 4.x` `csc.exe`):

```powershell
# Build windows\bin\BBMusicPlayer.exe
powershell -NoProfile -ExecutionPolicy Bypass -File windows\build.ps1

# Run unit + hidden GUI tests
powershell -NoProfile -ExecutionPolicy Bypass -File windows\tests\run_tests.ps1

# Build installer + portable zip into windows\release\out\
powershell -NoProfile -ExecutionPolicy Bypass -File windows\release\make_release.ps1 -NoPublish
```

### Android

```powershell
# Unit tests (ReplayGain DSP, tag parser, EBU R128 analyzer, sync client, Bluetooth, updater)
.\android\gradlew.bat -p android testDebugUnitTest

# PC server unit & integration tests
python -m unittest pc_server/test_server.py -v

# Build release APK
.\android\gradlew.bat -p android assembleRelease
```

### Combined release (APK + Windows installer + portable zip)

```powershell
# Build all three artifacts locally into release\out\ and windows\release\out\
.\release\make_release.ps1 -NoPublish

# Build, commit version bump, push, and publish side by side on GitHub Releases
.\release\make_release.ps1 -Publish
```
