# Lyrics Simulator

Zero-cost, zero-subscription Windows 11 desktop lyrics overlay inspired by Verci Lyrics, built with **.NET 10**, **Avalonia 12**, and **SkiaSharp**.

## Architecture & Two-Developer Split

| Project | Target | Runs On | Owner |
|---|---|---|---|
| `src/LyricsSimulator.Core` | `net10.0` | **macOS (M5) + Windows 11** | Shared contracts; Brother owns `Engine/` (`LrcParser`, `LyricsService`, `PlaybackClock`, `AlbumPalette`) + 3 styles (`Codestyle`, `Branches`, `Constellation`) |
| `tests/LyricsSimulator.Tests` | `net10.0` | **macOS (M5) + Windows 11** | Shared xUnit suite (`LrcAndClockTests`, `PaletteAndCacheTests`, `RendererSmokeTests`) |
| `src/LyricsSimulator.App` | `net10.0-windows10.0.22621.0` | **Windows 11 x64** | Priyanshu owns `Platform/` (WinRT GSMTC, Win32 click-through/hotkeys/fullscreen), `UI/` (Overlay, Studio Settings, Tray), + 3 styles (`Fisheye`, `Wall3D`, `Messages`) |

## Quickstart

### On MacBook Air M5 (Brother + Codex)
```bash
# Install .NET 10 SDK (arm64) if needed: https://dotnet.microsoft.com/download/dotnet/10.0
git pull origin main
dotnet test tests/LyricsSimulator.Tests/LyricsSimulator.Tests.csproj
```

### On Windows 11
```powershell
git pull origin main
dotnet test
dotnet run --project src/LyricsSimulator.App -c Release
```

## Git Sync Rules
1. Always run `git fetch origin` and check `git log HEAD..origin/main --oneline` before editing or pushing.
2. Work on `feat/*` branches (or rebase cleanly onto `origin/main` before pushing).
3. Never edit frozen `Models/` or `ILyricRenderer.cs` without coordinating.
