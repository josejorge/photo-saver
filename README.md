# PhotoSaver

A Windows screensaver that tosses your JPG photos onto the screen like printed polaroids being thrown one by one.

Each photo flies in from a random screen edge, tumbles through the air with a natural spin, and settles at a slight angle — building up like a scattered pile of prints. After all photos are shown the screen fades out and the cycle restarts in a new random order.

## Features

- Polaroid-style cards with warm white border, asymmetric bottom margin, and drop shadow
- Smooth physics-inspired animation: `EaseOutExpo` for flight path, `EaseOutBack` for rotation snap
- Configurable photo folder, launch interval, and max photos on screen
- Reads all `.jpg` / `.jpeg` files in the selected folder (shuffled each cycle)
- Preview mode works inside the Windows Screen Saver Settings dialog
- Mouse move, click, or any key exits the screensaver

## Requirements

- Windows 10 / 11
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) — **or** use the self-contained publish below (no runtime required on the target machine)

## Building

```powershell
dotnet build -c Release
```

The compiled `PhotoSaver.exe` lives in `bin\Release\net8.0-windows\`.

## Installing as a Screensaver

### Option A — Self-contained (recommended, no .NET runtime needed)

```powershell
dotnet publish -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -o .\publish
```

Then:

1. Rename `publish\PhotoSaver.exe` → `PhotoSaver.scr`
2. Copy `PhotoSaver.scr` to `C:\Windows\System32\`
3. Right-click the file → **Install**

### Option B — Requires .NET 8 Desktop Runtime installed

```powershell
dotnet build -c Release -o .\bin\out
```

1. Rename `bin\out\PhotoSaver.exe` → `PhotoSaver.scr`
2. Copy to `C:\Windows\System32\`
3. Right-click → **Install**

### Activating

Open **Settings → Personalization → Lock screen → Screen saver settings** and select **PhotoSaver** from the dropdown.

## Configuration

Click **Settings** inside the Screen Saver Settings dialog, or run:

```
PhotoSaver.scr /c
```

| Setting | Description | Default |
|---------|-------------|---------|
| Photos folder | Folder containing your `.jpg` files | My Pictures |
| Seconds per photo | Gap between each photo being thrown | 3 s |
| Max photos on screen | How many cards accumulate before the screen resets | 8 |

Settings are stored in the Windows registry under `HKCU\SOFTWARE\PhotoSaver`.

## Screensaver Arguments

Windows passes one of these arguments to the screensaver executable:

| Argument | Behaviour |
|----------|-----------|
| `/s` | Start fullscreen screensaver |
| `/c` | Open the configuration dialog |
| `/p HWND` | Render into the preview thumbnail |

## Project Structure

```
PhotoSaver/
├── Program.cs          — Entry point; routes /s /c /p arguments
├── ScreenSaverForm.cs  — Animation engine and rendering
├── ConfigForm.cs       — Settings dialog
├── AppSettings.cs      — Registry-backed settings
├── PhotoCard.cs        — Per-photo animation state model
├── PhotoSaver.csproj   — .NET 8 WinForms project
└── app.manifest        — DPI awareness declaration
```

## License

MIT — see [LICENSE](LICENSE).
