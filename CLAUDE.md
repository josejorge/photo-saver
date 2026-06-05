# CLAUDE.md — PhotoSaver

Context and guidance for AI assistants working on this codebase.

---

## What this project is

A Windows screensaver (`.scr` file) built in C# / .NET 8 WinForms. Photos are displayed as animated polaroid cards that fly in from the screen edges, rotate gently, and land at slight angles — like printed photos being tossed onto a dark table.

The owner is Jose-Jorge HERNANDEZ. Design and animation quality matter as much as correctness.

---

## Architecture in one paragraph

`Program.cs` parses the screensaver's `/s`, `/c`, `/p` arguments and launches either `ScreenSaverForm` (one per active monitor) or `ConfigForm`. Each `ScreenSaverForm` hosts a `SKGLControl` (SkiaSharp OpenGL surface) that fills the screen. A 16 ms `System.Windows.Forms.Timer` drives animation state updates; `SKGLControl.Invalidate()` triggers a GPU-accelerated repaint via `OnPaintSurface`. Photos are loaded incrementally on background threads (`Task.Run`), decoded with EXIF correction, and fed into a `List<PhotoCard>` that the render loop reads. Settings persist in the Windows registry via `AppSettings`.

---

## Key files

| File | Responsibility |
|---|---|
| `Program.cs` | Arg routing; `RunScreensaver()` creates one `ScreenSaverForm` per target screen |
| `ScreenSaverForm.cs` | Animation state machine, SkiaSharp rendering, EXIF-aware photo loading |
| `ConfigForm.cs` | Dark-themed settings dialog; live photo count; monitor selector |
| `AppSettings.cs` | Registry wrapper (`HKCU\SOFTWARE\PhotoSaver`); `MonitorMode` enum |
| `PhotoCard.cs` | Data model for one animated card (position, rotation, alpha, flight phase) |

---

## Build commands

```powershell
# Build (fast, for testing)
dotnet build -c Release

# Publish self-contained .scr (what the user actually runs)
dotnet publish -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -o .\.publish
Copy-Item ".\.publish\PhotoSaver.exe" ".\PhotoSaver.scr" -Force

# Test screensaver mode
.\PhotoSaver.scr /s

# Test settings dialog
.\PhotoSaver.scr /c
```

---

## Critical decisions — do not change without reading this

### 1. GPU rendering via SkiaSharp SKGLControl
`System.Drawing` (GDI+) software-rotates bitmaps and caps the frame rate at 3–4 fps with 8 cards. `SKGLControl` (OpenGL) makes rotation essentially free. **Never revert to GDI+ for the main render path.**

If `SKGLControl` (OpenGL) has issues on a machine, `SKControl` (CPU Skia) is a fallback — still 5–10× faster than GDI+.

### 2. EXIF orientation must be applied on every load
`SKBitmap.Decode` ignores the EXIF `Orientation` tag. `ApplyExifOrientation()` in `ScreenSaverForm.cs` corrects all 8 EXIF cases via verified affine matrices. Removing this will cause portrait/rotated photos to appear sideways.

### 3. Multi-monitor exit uses BeginInvoke + Application.Exit
`RequestExit()` uses `BeginInvoke(new MethodInvoker(...))` so the close fires after the current event handler returns — not from inside it. The `ExitRequested` handler in `Program.cs` is `Application.Exit`, which is idempotent and closes all forms cleanly.

**Do not change this to a direct `Close()` or a synchronous event call.** The previous implementation caused WinForms re-entrancy: the first form's `FormClosed` triggered `closeAll()` again while the second form was still inside its own mouse event handler, leaving the first form as a TopMost zombie.

### 4. 1-second input grace period in ReadyToExit
Double-clicking a `.scr` in Explorer runs it with `/S`. The double-click event propagates into the new fullscreen form and would immediately close it. `ReadyToExit` ignores all input for 1 second after `OnLoad`. Do not shorten this.

---

## Animation parameters

Defined in `ScreenSaverForm.MakeCard()`:

| Parameter | Value | Notes |
|---|---|---|
| `FlightDuration` | 2.2–3.8 s | Slow and cinematic — do not shorten |
| `startRot` | ±60° | Visible tumble during flight |
| `targetRot` | ±10° | Near-upright landing — never sideways |
| `Scale` start | 0.65 | Grows to 1.0 during flight |
| Position easing | `EaseOutCubic` | Natural deceleration |
| Rotation easing | `EaseOutSine` | Smooth settle, no overshoot |

**Do not use `EaseOutBack` for rotation.** Even though it mathematically settles at the correct angle, its overshoot during flight looks wrong for this use case.

---

## Settings registry layout

```
HKEY_CURRENT_USER\SOFTWARE\PhotoSaver
  PhotoFolder    REG_SZ    (path to JPG folder, default = My Pictures)
  LaunchInterval REG_DWORD (seconds between photos, default = 3)
  MaxPhotos      REG_DWORD (max cards on screen, default = 8)
  MonitorMode    REG_DWORD (0 = All monitors, 1 = Primary only)
  RollingMode    REG_DWORD (0 = batch reset, 1 = continuous rolling)
  CardBorder     REG_DWORD (0 = Polaroid, 1 = Thin white, 2 = None)
```

---

## NuGet warnings (expected, benign)

`SkiaSharp.Views.WindowsForms` 2.88.7 depends on `OpenTK 3.1.0`, which is packaged for .NET Framework targets. NuGet warns (NU1701) that it was restored for an older TFM. This warning is expected and the package works correctly on .NET 8 at runtime.

---

## Screensaver conventions

- `.scr` files are just renamed `.exe` files
- Windows passes `/S` (not `/s`) when activating; the code normalises with `.ToLower()`
- Preview mode (`/p HWND`) embeds the form as a child of Windows' preview thumbnail control via Win32 `SetParent` + `SetWindowLong(WS_CHILD)`
- `Cursor.Hide()` / `Cursor.Show()` are reference-counted by Windows; each form that hides must show exactly once

---

## What the owner cares about

1. **Visual quality** — animation must feel elegant and cinematic, not fast or snappy
2. **Photo correctness** — EXIF rotation, no upside-down or sideways landing
3. **Reliability** — screensaver must not leave zombie windows (TopMost forms that can't be dismissed)
4. **Settings UX** — the config dialog uses a custom dark theme; do not regress to system colours
