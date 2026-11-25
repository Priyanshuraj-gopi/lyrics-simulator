# Lyrics Simulator

Zero-cost, zero-subscription Windows 11 desktop lyrics overlay inspired by Verci Lyrics, built with **.NET 10**, **Avalonia 12**, and **SkiaSharp**.

## Features
- **Windows Media Session Tracking (GSMTC):** Automatically follows Spotify, Apple Music, or active browser media sessions with monotonic `Stopwatch` slew/snap sync.
- **Free Synced Lyrics + Local Cache:** Queries `lrclib.net` (with optional `NetEase .yrc` fallback) and caches editable `.lrc` sidecar files in `%LocalAppData%\LyricsSimulator\cache\`.
- **6 Skia Visual Styles:** `Fisheye`, `Wall 3D`, `Messages`, `Codestyle`, `Branches`, and `Constellation` — all sharing the same zero-allocation `ILyricRenderer` between the overlay and the Studio live preview.
- **Click-Through Overlay & Hardware Discipline:** `WS_EX_TRANSPARENT` click-through, `Ctrl+Alt+L` drag/calibrate mode, `Ctrl+Alt+H` show/hide, `SHQueryUserNotificationState` fullscreen auto-pause, and **0 FPS / 0% iGPU** when idle or paused.

## Build & Run (Windows 11)
```powershell
dotnet restore
dotnet build -c Release
dotnet test -c Release
dotnet run --project src/LyricsSimulator.App -c Release
```
