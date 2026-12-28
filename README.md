<h1 align="center">
  <img src="docs/icon.png" alt="ViperDesktop Icon" width="112">
  <br>
  ViperDesktop
</h1>

<p align="center">
  An <a href="https://github.com/SpriteOvO/AirPodsDesktop">AirPodsDesktop</a>-inspired desktop widget and system tray controller for the <strong>Razer Viper V4 Pro</strong> on Windows.
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Windows-10%20%2F%2011%20(x64)-0078D4?style=flat-square" alt="Windows 10/11 x64"/>
  <img src="https://img.shields.io/badge/.NET-10%20WPF-512BD4?style=flat-square" alt=".NET 10 WPF"/>
  <img src="https://img.shields.io/badge/Razer%20Synapse-Not%20Required-34C759?style=flat-square" alt="No Synapse Required"/>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-yellow?style=flat-square" alt="MIT License"/></a>
</p>

## Preview

| Light theme (White Edition) | Dark theme (Black Edition) |
| :---: | :---: |
| <img src="docs/preview-light.png" alt="Light theme popup" width="320"> | <img src="docs/preview-dark.png" alt="Dark theme popup" width="320"> |

## Features

- **AirPodsDesktop-Style Animated Popup**: Rounded `32px` card with Light, Dark, and System-synced themes, smooth slide-up animation, and both **Black** and **White** Razer Viper V4 Pro visuals.
- **Direct USB HID (No Synapse, No Admin)**: Communicates straight over Windows HID feature reports for both **Wired (`1532:00E5`)** and **Wireless (`1532:00E6`)** modes.
- **Live Battery & Connection Status**: Real-time battery percentage, charging indicator, and Wired / Wireless / Sleeping state.
- **Instant DPI Switching & Custom DPI**:
  - One-click segmented stage switcher synced with your mouse's onboard DPI stages.
  - `−` / `+` fine stepper buttons (hold `Shift` for 2× step), mouse-wheel adjustment over the DPI section, and click-to-type custom DPI (`100` – `50,000`).
  - Full 1–5 onboard DPI stage editor in Settings.
- **Instant Polling Rate Switcher**: One-click switching across `125`, `500`, `1K`, `2K`, `4K`, and `8K Hz`.
- **System Tray Badge & Quick Menus**: Live battery percentage, battery bar, or mouse icon in the notification area with right-click quick menus for DPI stage, polling rate, theme, and colorway.
- **Game-Safe & Lightweight**: Auto-popups on connect/mode change open without stealing focus (`WS_EX_NOACTIVATE`), and gentle background polling avoids USB micro-stutters at 8000 Hz.
- **Hardware Power Settings**: Configure wireless sleep timeout (`1`–`15 min`) and low-battery warning threshold (`5%`–`30%`) directly on the mouse.

## Download & Install

1. Download the latest release from the **Releases** page:
   - **`ViperDesktop-vX.Y.Z-win-x64-standalone.zip`** — Ready to run on any Windows 10/11 64-bit PC (no extra runtime needed).
   - **`ViperDesktop-vX.Y.Z-win-x64-portable.zip`** — Lightweight ~2.7 MB executable if you already have the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) installed.
2. Extract `ViperDesktop.exe` and run it.
3. Optional: Open **Settings** (gear icon in the top-left corner of the popup) and enable **Launch at Windows startup**.

## Controls & Shortcuts

| Action | Behavior |
| :--- | :--- |
| **Left-click tray icon** | Show / hide the popup widget |
| **Right-click tray icon** | Quick menus for DPI stage, Polling Rate, Theme, Colorway, Settings |
| **`Ctrl + Alt + M`** | Global shortcut to toggle the widget from anywhere (configurable) |
| **Click DPI number** | Type any exact DPI (`100` – `50,000`) and press `Enter` |
| **Scroll on DPI card** | Step DPI up / down |
| **Click mouse image** | Force an immediate live hardware refresh |
| **`Esc`** | Dismiss the popup |

### Command-Line Arguments

- `--minimized` — Start silently in the system tray.
- `--theme=light` / `--theme=dark` — Override the theme for the current session.

## Supported Hardware

| Mode | USB VID:PID | Status |
| :--- | :--- | :--- |
| Razer Viper V4 Pro (Wired USB-C) | `1532:00E5` | Supported |
| Razer Viper V4 Pro (Wireless 2.4 GHz Dongle) | `1532:00E6` | Supported |

## Build from Source

Requires Windows 10/11 (x64) and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
# Build Release
dotnet build ViperDesktop.csproj -c Release

# Publish lightweight single-file executable (requires .NET 10 Desktop Runtime)
dotnet publish ViperDesktop.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o publish

# Publish standalone executable (no runtime required)
dotnet publish ViperDesktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o publish-standalone
```

## Credits & Disclaimer

- UI/UX inspired by [SpriteOvO/AirPodsDesktop](https://github.com/SpriteOvO/AirPodsDesktop).
- Razer Viper V4 Pro HID protocol documented by [OpenRazer](https://github.com/openrazer/openrazer).
- Typography uses the [Inter](https://rsms.me/inter/) font family licensed under the [SIL Open Font License 1.1](Assets/Fonts/OFL.txt).
- This project is an independent open-source utility and is **not affiliated with, endorsed by, or sponsored by Razer Inc.** Razer and Viper are trademarks of Razer Inc.
