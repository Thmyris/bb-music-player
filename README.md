<p align="center">
  <img src="docs/logo.png" alt="BarkBark Music Player" width="128">
</p>

# BarkBark Music Player (Desktop)

A snappy, native Windows foobar2000-style music player for the BarkBark Suite — zero Electron bloat, deterministic resource cleanup, real-time dB-scaled FFT spectrum analyzer, tabbed virtual playlists, and full ReplayGain 2.0 DSP.

## Features

- **Classic foobar2000 layout:** menu + transport toolbar, mini spectrum visualizer, wedge volume slider, playback order selector, full-width seek bar, large `0dB..-60dB` spectrum analyzer, orange-accented `Metadata` inspector, tabbed playlists, and codec/bitrate status bar.
- **Snappy & leak-free:** native `.NET Framework 4.x` WinForms x64 executable (~200 KB), virtual O(1) playlist rendering, reusable pinned WinMM `waveOut` PCM buffer pool, Windows Job Object child-process lifetime guarantee (no orphan `ffmpeg` processes), and cached GDI resources.
- **Every audio format:** Opus, FLAC, MP3, M4A/AAC, Ogg Vorbis, WAV, WMA, WebM via `ffmpeg`/`ffprobe`.
- **ReplayGain 2.0 (EBU R128 @ -18 LUFS):** `Track (recommended)` default, `Album`, `Auto`, `Off`, dual preamps (`+0.0 dB` default without RG), peak clipping prevention, embedded tag reading, and built-in PC `ffmpeg` EBU R128 scanner.
- **Safe deletion:** Recycle Bin delete with a 3-second cooldown guard (`No` on the left, fixed-width `Yes` on the right).
- **BarkBark self-updater:** `Help -> Check for updates...`.

## Build & Test

```powershell
# Build bin\BBMusicPlayer.exe
powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1

# Run unit + hidden GUI tests
powershell -NoProfile -ExecutionPolicy Bypass -File tests\run_tests.ps1
```
