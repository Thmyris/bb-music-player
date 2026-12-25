# Changelog

Items under **Unreleased** become the next release's notes.

## Unreleased (since v0.12)

- **Choose & move music folder:** pick any phone or SD-card folder via Settings → **Music Folder** (**Choose Folder** to switch folders and index existing music/playlists inside, or **Move Music…** / **Move to Default** to move your current music folder and all tracks inside with non-destructive verification and preserved playlists/ReplayGain).

## v0.12 (2026-12-25)

- **Fixed startup crash in release APK:** preserved Room, AndroidX Startup, and WorkManager constructors under R8 minification so `WorkDatabase_Impl` and `SyncWorker` initialize cleanly on launch.
- **Hardened playback, ReplayGain, sync, and Bluetooth edge cases:** added 24-bit and 32-bit PCM support in `ReplayGainAudioProcessor`, main-thread `MediaController` reconnection and UI progress updates, empty-library foreground-service protection for Bluetooth auto-play, Android Auto pagination overflow protection, and fault-tolerant on-device ReplayGain scanning.

## v0.11 (2026-12-25)

- **Direct BarkBark Jarvis sync over Tailscale Serve:** enter your BarkBark Jarvis Tailscale address (e.g. `pc-name.tailnet.ts.net`, no sync token needed) to auto-connect to Jarvis's `/v1/music/*` file-hosting endpoints for differential music & playlist sync and PC-side ReplayGain scanning, while keeping automatic fallback to the standalone `pc_server/server.py` (`/api/*`).

## v0.10 (2026-12-25)

- **Initial release of BarkBark Music Player** with dark BarkBark Material 3 UI, paw-badge adaptive icon, and GitHub Releases self-updater (including guided private-repo token setup).
- **Passive PC sync over Tailscale/LAN** via WorkManager and a zero-dependency Python PC sync server (`pc_server/server.py`) supporting `.m3u`/`.m3u8` and folder playlists.
- **Full ReplayGain 2.0 (EBU R128 @ -18 LUFS)** playback DSP (`Track`, `Album`, `Auto`, `Off`, dual preamps, peak clipping prevention), embedded tag parsing (FLAC/Ogg/Opus/MP3/MP4/APEv2), plus both on-device and PC-side ReplayGain scanning.
- **Android media notification, Android Auto browse/playback, Bluetooth auto-play**, and an independent in-app volume slider.
