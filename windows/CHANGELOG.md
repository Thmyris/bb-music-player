# Changelog

Items under **Unreleased** become the next release's notes.

## Unreleased (since v0.2)

- **Shared global volume step (3% default):** unified the mouse-wheel volume slider and `VolUp`/`VolDown` global hotkeys on `Settings.VolumeStepPercent` (default **3%**, synced over the control pipe with BB Taskbar via `volumeStepPercent` / `set_vol_step`).

- **Opus R128 display offset in Gain column & Properties:** applied the same `-5.0 dB` display offset for Opus `r128`-tagged tracks in the playlist `Gain` column (both layouts), sorting, and Track/Album properties while keeping the backend DSP unchanged.

- **Volume right of playback buttons & seek bar below in Foobar Dense:** kept playback buttons + volume bar on the upper control row (without the `VOLUME` text label) and moved the full-width seek bar to the lower row.

- **Resume from last played position:** pressing Play after stopping or restarting now resumes the last track at the exact position where playback left off (saved on track change, pause, stop, close, and every 10 seconds while playing).

- **Fixed Opus `R128_TRACK_GAIN=0` `+5.0 dB` boost:** ignored placeholder `R128_TRACK_GAIN=0` / `R128_ALBUM_GAIN=0` headers so un-normalized Opus files stay at `+0.0 dB`, while non-zero Opus R128 tags keep full background loudness normalization and display relative to `+0.0 dB` in the ReplayGain pill.

- **Delay button always visible in Modern Sidebar:** swapped the bottom-dock priority so the **Pause after track** (`Delay`) pill stays visible right next to the volume control even on narrower windows, with the ReplayGain pill beside it when space allows (and always accessible via `Options → ReplayGain Settings & Scanner...`).

- **Fixed taskbar named-pipe handshake deadlock:** switched the control pipe server to full-duplex async I/O with a non-blocking per-client write queue so clients that send `hello` before reading the initial snapshot never stall or time out.

- **Mouse Back / Forward while hovering over the app:** clicking mouse Back (`Mouse4`) or Forward (`Mouse5`) while hovering over any part of the player window switches to the previous or next track—even if the window isn't focused or global hotkeys are turned off. Any global hotkey bound to those buttons still takes priority without double-firing.

- **Modern Sidebar status banner no longer overlaps playlist title:** fixed a bug where switching from Foobar Dense to Modern Sidebar left the status banner (such as "Paused after track" countdown text) stretched across the playlist header behind the playlist name.

- **Embedded taskbar control & minimize to tray:** added a direct named-pipe server for BB Taskbar integration and single-instance launching; minimizing hides to the system tray when standalone, or exclusively to the BB Taskbar music pill (no tray icon, no separate taskbar window button) when embedded mode is active.

- **Header Order button no longer clipped on launch:** fixed a layout bug where the Search box overlapped the Order dropdown when the app first opened in Foobar Dense mode.

- **Pause after track:** configurable fixed (seconds or `15s` / `3m` / `10m` / `15m` presets) or random min–max delay between tracks with a live countdown, `Play Now` / `Stop` controls, and auto-saving settings (accessible from the status bar `Delay` pill or Options).
- **Separate playback & audio lines:** in Foobar Dense, transport + seek sit on their own row above a full-width volume bar row, while Order and an expanding Search box stay in the top header.
- **Instant volume & mute response:** volume changes now apply directly to the audio stream via `waveOutSetVolume` with zero buffer delay (plus smaller PCM buffers for snappier seeking).
- **Cleaner menus & separate Options / Global Hotkeys:** removed top-level `View` and `Playback` menus and moved their items into `Options`, with separate `Options...` and `Global Hotkeys...` dialogs.
- **Consistent dark dialogs:** fixed the white title bar and native sliders on ReplayGain Settings (and dark title bar on Safe Delete confirmation).
- **Switchable layouts:** choose between **Foobar Dense** and **Modern Sidebar** from Options.
- **Improved spectrum visualizer:** higher-resolution FFT removes flat bass plateaus, and right-clicking lets you pick the bar count (16–128).
- **Dark context menus & calmer hover:** fixed unreadable dark-on-dark right-click menus and softened bright hover flashes on top-bar buttons.
- **Global hotkeys (keyboard & mouse):** configurable system-wide shortcuts including Mouse4, Mouse5, Middle Click, and Scroll Wheel.
- **Multi-select & drag reordering:** Ctrl+A, Ctrl+Click, Shift+Click range selection, drag-and-drop reordering with a ghost preview, and right-click Shuffle Selected / Shuffle Playlist.
- **foobar2000-style layout:** transport buttons and playback order in the top bar, a full-width seek bar with volume, a spectrum with a dB grid next to a Name / Value properties panel, playlist tabs, and a dense one-line track list with resizable, sortable columns and a status bar.
- **Built-in title bar:** the Windows title bar is gone; the dark header now holds the window buttons and drags the window, while snapping, resizing and the shadow still work.

## v0.2 (2026-12-26)

- **Modern dark BarkBark UI redesign:** replaced the retro light-gray toolbar layout with a cohesive obsidian dark interface featuring a dark titlebar, always-visible header search bar, left playlist sidebar with compact Track Info card, collapsible magenta-to-violet gradient FFT visualizer, custom dark virtual track table with dedicated RG column and custom dark scrollbar, and a pinned bottom player dock with circular magenta Play/Pause, Order toggle, ReplayGain pill, and modern horizontal volume slider.

## v0.1 (2026-12-26)

- **Initial desktop release of BarkBark Music Player:** native Windows foobar2000-style music player with tabbed virtual playlists, real-time dB-scaled FFT spectrum analyzer, metadata inspector, wedge volume slider, ReplayGain 2.0 DSP (Track/Album/Auto/Off + PC `ffmpeg` EBU R128 scanner), safe Recycle Bin deletion with 3-second cooldown, and BarkBark self-updater.
