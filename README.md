# Lyrics Simulator

Zero-cost, zero-subscription Windows 11 desktop lyrics overlay inspired by Verci Lyrics, built with **.NET 10**, **Avalonia 12**, and **SkiaSharp**.

## Features
- **Windows Media Session Tracking (GSMTC):** Automatically follows Spotify, Apple Music, or active browser sessions with `PlaybackRate`-aware `Stopwatch` slew/snap synchronization.
- **Free Synced Lyrics + Local Cache:** Queries `lrclib.net` (with optional `NetEase .yrc` fallback behind a 15-minute circuit breaker) and stores atomic `.lrc` + `.meta.json` caches in `%LocalAppData%\LyricsSimulator\cache\`.
- **6 Skia Visual Styles:** `Fisheye`, `Wall 3D`, `Messages`, `Codestyle`, `Branches`, and `Constellation` — with CJK/Emoji glyph fallback, width auto-fitting, and shared preview in the Studio window.
- **Click-Through Overlay & Power Discipline:** `WS_EX_TRANSPARENT` click-through, `Ctrl+Alt+L` drag/resize/nudge mode, `Ctrl+Alt+H` show/hide (active even when starting hidden), exclusive + borderless fullscreen auto-pause, and `0 FPS` when idle.

## Build, Test & Clean Single-File Publish (Windows 11)
```powershell
dotnet restore
dotnet build -c Release
dotnet test -c Release
dotnet publish src/LyricsSimulator.App/LyricsSimulator.App.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o publish/
```
*(If sharing with a PC that does not have `.NET 10 Desktop Runtime` installed, pass `--self-contained true` instead.)*
