# PhotoSaver

A Windows screensaver that tosses your JPG photos onto the screen like printed polaroids being thrown one by one.

Each photo flies in from a random screen edge, tumbles gently through the air, and settles at a slight angle — building up like a scattered pile of prints on a dark surface. After all photos are shown the screen fades and the cycle restarts in a new random order.

---

## Features

- **Polaroid cards** — warm white border, asymmetric bottom margin, drop shadow
- **Smooth GPU animation** — powered by SkiaSharp + OpenGL (60 fps); rotation, scale, and position all eased via `EaseOutCubic` / `EaseOutSine`
- **EXIF-aware loading** — portrait and rotated photos are corrected automatically; no upside-down surprises
- **Multi-monitor support** — choose "All monitors" or "Primary only"; any input on any screen closes all of them cleanly
- **Rolling / continuous mode** — new photos replace the oldest card with a smooth fade; no full-screen reset
- **Configurable border** — full Polaroid frame, thin white border, or no border at all
- **Configurable** — photo folder, interval, max photos, monitor mode, display cycle, border style
- **Self-contained** — ships as a single `.scr` file with no external runtime requirement

---

## Requirements

- Windows 10 / 11
- A GPU that supports OpenGL (every PC from the last 10+ years qualifies)
- The published `.scr` already includes the .NET 8 runtime and Skia native library — nothing to install

---

## Building from source

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
# Development build (not installable, but fast to iterate)
dotnet build -c Release

# Self-contained publish → the actual installable .scr
dotnet publish -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -o .\publish

# Rename to .scr
Copy-Item .\publish\PhotoSaver.exe .\PhotoSaver.scr
```

---

## Installing the screensaver

### Quick install

1. Right-click `PhotoSaver.scr` → **Install**  
2. It will appear in **Settings → Personalization → Lock screen → Screen saver settings**

### Manual install (system-wide)

```powershell
Copy-Item .\PhotoSaver.scr C:\Windows\System32\PhotoSaver.scr
```

Then select it in Screen Saver Settings.

---

## Configuration

Open the settings dialog via:

```
PhotoSaver.scr /c
```

Or click **Settings** in the Windows Screen Saver Settings dialog.

| Setting | Description | Default |
|---|---|---|
| Photos folder | Directory containing `.jpg` / `.jpeg` files | My Pictures |
| Seconds between photos | Pause before the next photo flies in | 3 s |
| Max photos on screen | Cards accumulate until this limit, then the screen fades and resets | 8 |
| Display monitors | All active monitors, or primary only | All |
| Display cycle | Continuous (rolling) or batch reset | Batch |
| Card border | Polaroid / Thin white / None | Polaroid |

Settings are stored in the Windows registry under `HKCU\SOFTWARE\PhotoSaver`.

---

## Screensaver arguments

| Argument | Behaviour |
|---|---|
| `/s` | Start fullscreen screensaver |
| `/c` | Open configuration dialog |
| `/p HWND` | Render into the preview thumbnail |

---

## Project structure

```
PhotoSaver/
├── Program.cs            — Entry point; routes /s /c /p; RunScreensaver() handles multi-monitor
├── ScreenSaverForm.cs    — Animation engine, SkiaSharp/OpenGL rendering, photo loading
├── ConfigForm.cs         — Settings dialog (dark-themed, live photo count)
├── AppSettings.cs        — Registry-backed settings; MonitorMode enum
├── PhotoCard.cs          — Per-photo animation state model
├── PhotoSaver.csproj     — .NET 8 WinForms; SkiaSharp.Views.WindowsForms 2.88.7
└── app.manifest          — PerMonitorV2 DPI awareness
```

---

## Technical notes

**Rendering:** GDI+ was replaced with SkiaSharp + `SKGLControl` (OpenGL) because software bitmap rotation in GDI+ capped the frame rate at 3–4 fps with multiple cards on screen. GPU rendering brings this to a stable 60 fps.

**EXIF orientation:** `SKBitmap.Decode` does not auto-rotate images. Each file is loaded via `SKData` + `SKCodec` to read the `EncodedOrigin` tag, then an affine matrix transform corrects the bitmap before it enters the animation pipeline.

**Multi-monitor exit:** Each screen runs its own `ScreenSaverForm`. Exit input on any screen fires `RequestExit()` which uses `BeginInvoke` to defer to the next message-loop tick, then calls `Application.Exit()`. This avoids WinForms re-entrancy bugs that occur when closing forms synchronously from within another form's event handler.

---

## License

MIT — see [LICENSE](LICENSE).

---

*by Jose-Jorge HERNANDEZ*
