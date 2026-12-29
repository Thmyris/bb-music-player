# Changelog

Items under **Unreleased** become the next release's notes.

## Unreleased (since v1.0)

- **Windows — Fix mouse Back/Forward buttons inside the app:** moved low-level mouse/keyboard hooks onto a dedicated background message-pump thread (so UI-thread stalls can no longer cause Windows to silently drop the hook), and added direct in-app handling for `WM_XBUTTONDOWN`/`WM_XBUTTONDBLCLK`/`WM_NCXBUTTONDOWN`, `WM_APPCOMMAND` (`BrowserBackward`/`BrowserForward`), and `BrowserBack`/`BrowserForward` keys (covering mouse software like Logi Options+ and G HUB as well as rapid double-clicks and title-bar clicks without double-firing).

- **Windows — Prevent spectrum bars from blending together:** guaranteed at least a 1 px gap between adjacent spectrum bars across all widths and bar counts (including 160 and 240), capping drawn columns with max-pooling when the panel is narrower than 2 px per bar so bars never merge into thick blocks.

- **Windows — More visualizer bar options:** added **160** and **240** bar choices to the spectrum analyzer right-click menu and **Options**.

- **Windows — Full-height seek bar grab area:** expanded the playback seek bar hit area to span the entire vertical bar height with no top or bottom dead gaps in both Foobar Dense and Modern Sidebar layouts (preserving the visual track position and bottom separator line).

- **Windows — Clear button in search bar:** added an inline cross (`×`) button on the right side of the search box whenever text is entered so you can clear the current search in one click.

## v1.0 (2026-12-28)

- **Windows — Fix UI freeze when dragging the volume bar:** moved `waveOutSetVolume` off the UI thread onto a wait-free coalescing background writer (latest value wins, zero queued backlog, near-0 ms audio latency), added smooth per-sample linear gain ramping for the software fallback, and skipped redundant tooltip/label/ReplayGain updates during drags.

- **Windows — Reliable first-click restore from embedded taskbar capsule:** updated `ShowFromBackground()` to force foreground focus (attaching to the foreground input queue with an Alt-tap foreground-lock fallback) and guarded `toggle_window` so clicking while the player is behind another window raises it instead of hiding it.

- **Windows — Cleaner Track Info format readout:** removed the sample-rate suffix (`kHz`) from the Modern Sidebar **Track Info** card so **Format** shows codec and bitrate only (Properties metadata is unchanged).

## v0.26 (2026-12-27)

- **Android — Swipe album cover to change track:** added an option (enabled by default in **Settings → Album Covers**) to swipe the album cover left or right on the **Player** tab to skip to the next or previous track with smooth slide feedback.
- **Android — Scrape album covers from the internet:** added a collapsible **Album Covers** section in **Settings** with a toggle to look up missing album covers online (iTunes Search with MusicBrainz Cover Art Archive fallback, no API key), embedded-art priority, private app caching, **Fetch Missing** / **Rescrape All** buttons with progress and cancel, and **Clear cached covers**.

## v0.25 (2026-12-27)

- **Windows — Cleaner status bar readout:** removed sample rate (`Hz`) and channel count (`stereo`/`mono`) from the bottom-left status bar so it shows codec, bitrate, and playback time cleanly.

## v0.24 (2026-12-27)

- **Windows — Embed controls in BB Taskbar option:** added an **Embed controls in BB Taskbar** checkbox (default on) in **Options** synced over the control pipe (`embedInTaskbar` / `set_embed`). Turning it off removes the embed pill from BB Taskbar immediately and shows the player normally in the taskbar/tray.

## v0.23 (2026-12-27)

- **Windows — Configurable Music Folder:** added a single **Music Folder** in `Options` and `Library → Music Folder...` showing path, track count, and total size. Choose an existing folder to index audio files, `.m3u`/`.m3u8` playlists, and subfolder playlists (preserving manual playlists and cached ReplayGain tags on rescan), or safely **move** your current music to a new folder with byte-size verification, collision disambiguation, rollback on cancel/error, and crash-recovery journaling on startup.
- **Platform-tagged release assets & `android/` layout:** moved the Android Gradle project into `android/` (matching `windows/`) and renamed release artifacts to the new BarkBark suite standard: `BBMusicPlayer-Portable-win.zip`, `BBMusicPlayer-Setup-win.exe`, and `BBMusicPlayer-android.apk`. Both self-updaters check the new names first and fall back to legacy filenames for older releases.

## v0.22 (2026-12-27)

- **Integrated Updater (YouTube & Spotify 2-way sync):** added `updater/` and **Library → Updater (YouTube / Spotify Sync)...** to BarkBark Music Player for Windows. Supports multiple YouTube and Spotify playlists with isolated state under `%LOCALAPPDATA%\BBMusicPlayer\updater`, browser-cookie YouTube login (plus optional Google OAuth), Spotify OAuth 2.0 PKCE login (`127.0.0.1`), full 2-way sync (local deletes remove online items with local JSON backup; online removals recycle local files while keeping outside removals marked `never_delete`), ReplayGain 2.0 tagging, duplicate detection, filename normalization, dependency status/install, and a toggleable hidden background service (at logon and every 10 minutes).

## v0.21 (2026-12-27)

- **Unified Windows & Android repository:** merged BarkBark Music Player for Windows into `windows/` so every release ships `BBMusicPlayer.apk`, `BBMusicPlayer-Setup.exe`, and `BBMusicPlayer-Portable.zip` side by side on the same GitHub release.
- **README screenshots & suite layout:** redesigned the README with logo, badges, hero screenshot, and a feature screenshot grid modeled on BarkBark Lossless Video Cutter.
- **Windows — Foobar Dense layout polish:** kept the playback buttons and volume bar on the upper control row (without the `VOLUME` label) with the full-width seek bar on the lower row, and restored `%` / `RG` pill visibility when switching back from a narrow Modern Sidebar.
- **Windows — Shared volume step (3% default):** unified the mouse-wheel volume slider and `VolUp`/`VolDown` global hotkeys on `VolumeStepPercent`, synced over the control pipe with BB Taskbar.
- **Windows — Opus R128 loudness display fix:** ignored placeholder `R128_TRACK_GAIN=0` / `R128_ALBUM_GAIN=0` headers and displayed Opus `r128`-tagged tracks relative to `+0.0 dB` in the ReplayGain pill, `Gain` column, sorting, and Properties while keeping background DSP intact.
- **Windows — Resume from last played position:** pressing Play after stopping or restarting resumes the last track and position (saved on track change, pause, stop, close, and every 10 seconds while playing).
- **Windows — Delay pill, mouse Back/Forward & pipe fixes:** kept the **Pause after track** (`Delay`) pill always visible in Modern Sidebar, added hover mouse Back/Forward track switching, fixed the BB Taskbar named-pipe handshake deadlock, and fixed the Modern Sidebar status banner overlap.
- **Windows — Playback, layouts & dark UI updates since v0.2:** added pause-after-track delay with countdown, separate playback and seek rows, instant `waveOut` volume/mute, switchable Foobar Dense and Modern Sidebar layouts, global keyboard/mouse hotkeys, higher-resolution FFT spectrum analyzer, multi-select drag reordering, and consistent dark dialogs/menus. (Full earlier desktop history is in `windows/CHANGELOG.md`.)

## v0.20 (2026-12-26)

- **Pause after track with countdown & random delay:** added a configurable delay between tracks (seconds input, `15s` / `3m` / `10m` / `15m` quick presets, optional random min–max range per track, and auto-saving). Available from the **Delay** pill on **Player** and the collapsible **Pause after track** card in **Settings**, with a live countdown banner (**Play Now** / **Stop**) while waiting between tracks.

## v0.19 (2026-12-26)

- **Collapsible ReplayGain settings & cleaner scan UI:** made the **ReplayGain** section collapsible (`▾`/`▴`), defaulted mode to **Track (recommended)** and without-RG preamp to **+0.0 dB**, added a `?` help toggle explaining **Auto** mode, added metadata-tagging guidance notes, and redesigned the scan type selector as a segmented toggle grouped with equal-width **Scan Missing** / **Rescan All** buttons.

## v0.18 (2026-12-26)

- **Pinned player transport controls:** pinned the seek bar, Play/Pause/Prev/Next/Shuffle/Repeat buttons, and volume slider to the bottom of the **Player** tab so long track titles or status messages never shift the playback controls.

## v0.17 (2026-12-26)

- **3-second delete cooldown with fixed-width Yes and left-aligned No:** updated the PC delete confirmation dialog to a 3-second countdown, moved **No** to the far left opposite **Yes**, and locked the **Yes** button width so only its centered label changes during the countdown.
- **Tag & ReplayGain metadata sync:** sync now detects and applies changed track tags (title, artist, album, duration) and ReplayGain values from the PC server without re-downloading unchanged audio files, and reports how many tracks had their tags updated.

## v0.16 (2026-12-25)

- **Clearer Music Folder selector:** replaced the four separate folder buttons (`Choose Folder`, `Move Music…`, `Use Default`, `Move to Default`) with one **Change Music Folder…** dialog where every option states in plain words whether it **moves your current songs** or **opens another folder without moving files** (including hiding your music back inside private app storage).

## v0.15 (2026-12-25)

- **Delete track from PC (`pt2`) with 2s-cooldown Yes/No guard:** added a delete button next to the playing track on **Player** that opens a **Yes / No** confirmation dialog with a 2-second safety cooldown on **Yes**, asks BarkBark Jarvis (`/v1/music/delete/<id>`) to move the track out of your PC `pt2` folder into the Recycle Bin (so `pt2 updater` automatically prunes it from the online YouTube playlist too), removes the local phone copy, and advances playback cleanly.

## v0.14 (2026-12-25)

- **Star tracks & YouTube-style playlists:** tap the star next to any track (in **Library** or on **Player**) to save it to your latest used playlist (**Favorites** by default), or hold the star to pick a different playlist, create a new one, or rename **Favorites** into custom playlists. Filter by **★ Starred** or any custom playlist in **Library** and Android Auto.
- **Explicit default download path & mid-move fallback:** **Library** and **Settings → Music Folder** now display the exact default download folder (`App-private storage (/data/user/0/com.barkbark.musicplayer/files/music)`), and **Move Music…** adds crash-journal recovery and mid-move error rollback so your original music folder stays intact if a move is interrupted.
- **Track scan by default with Album scan option:** ReplayGain scanning now runs fast **Track scan** by default, with a **Scan type: Track scan / Album scan** toggle in **Settings → ReplayGain** (used by both on-device and PC server scans).

## v0.13 (2026-12-25)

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
