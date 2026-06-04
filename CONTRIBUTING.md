# Contributing to PhotoSaver

## Prerequisites

- Windows 10 / 11
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- A GPU with OpenGL support (for `SKGLControl`; virtually any modern GPU qualifies)

## Getting started

```powershell
git clone <repo-url>
cd photo-saver
dotnet build -c Release
```

Test the settings dialog immediately:
```powershell
dotnet run -- /c
```

Test the screensaver (press any key to exit):
```powershell
dotnet run -- /s
```

## Project structure

```
photo-saver/
├── Program.cs          — Entry point and multi-monitor orchestration
├── ScreenSaverForm.cs  — Animation engine + SkiaSharp rendering (the big one)
├── ConfigForm.cs       — Settings dialog
├── AppSettings.cs      — Registry-backed settings
├── PhotoCard.cs        — Per-card animation state
├── PhotoSaver.csproj   — Project file
├── app.manifest        — DPI-awareness declaration
├── README.md           — User-facing documentation
├── CLAUDE.md           — AI assistant context (architecture, decisions, gotchas)
└── CONTRIBUTING.md     — This file
```

## Architecture overview

```
Program.cs
  └─ RunScreensaver()
       └─ ScreenSaverForm(screen)  [one per target monitor]
            ├─ SKGLControl         → GPU render surface
            ├─ Timer (16 ms)       → animation tick
            ├─ Timer (interval)    → launch next photo
            └─ LoadPhotosAsync()   → incremental per-file load on background threads

ConfigForm.cs
  └─ AppSettings                  → reads/writes HKCU\SOFTWARE\PhotoSaver
```

### Animation state machine

Each `PhotoCard` transitions: `Flying → Resting`. The screen transitions: `Loading → Running → Clearing → Running (cycle)`.

Flying cards are updated every tick using:
- **Position / Scale:** `EaseOutCubic`
- **Rotation:** `EaseOutSine` (no overshoot — intentional)

### Rendering pipeline

1. `Timer.Tick` → update all `PhotoCard` state → `_gl.Invalidate()`
2. `SKGLControl.PaintSurface` fires on UI thread → `OnPaintSurface`
3. `canvas.Clear(BgColor)` → draw all cards in `ZOrder` → GPU present

Each card: `canvas.Save()` → `Translate` → `RotateDegrees` → `Scale` → draw shadow rect → draw polaroid rect → `DrawBitmap` (photo) → `canvas.Restore()`.

## Adding a new setting

1. Add a property to `AppSettings.cs` using the existing `GetInt` / `GetString` / `Set` helpers
2. Add the corresponding UI control in `ConfigForm.cs` (follow the existing section/label/divider pattern)
3. Load in `LoadSettings()`, save in `OnSave()`

## Rebuilding the .scr file

```powershell
dotnet publish -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -o .\publish

Copy-Item .\publish\PhotoSaver.exe .\PhotoSaver.scr -Force
```

The published file is self-contained (~169 MB). On first run, the Skia native library (~15 MB) is extracted to a temp folder; subsequent runs reuse it.

## Known gotchas

See `CLAUDE.md` for the full list. Short version:

- **Never use GDI+ for rendering** — it caps fps at 3–4 with multiple rotating bitmaps
- **Always apply EXIF orientation** — `SKBitmap.Decode` ignores it
- **Never close forms synchronously from event handlers** — use `BeginInvoke`
- **Don't shorten the 1-second grace period** — it absorbs the launch double-click
- **NuGet NU1701 warnings** are expected and benign (OpenTK targeting old TFM)

## Code style

- No comments unless the WHY is genuinely non-obvious
- No docstrings
- Prefer `var` for local variables when the type is clear
- Use file-scoped namespaces (`namespace PhotoSaver;`)
- Dispose GDI+/SkiaSharp resources with `using` — they hold native handles

## Commit format

```
Short imperative summary (≤ 72 chars)

Longer explanation if needed — focus on WHY, not WHAT.
The diff already shows what changed.
```
