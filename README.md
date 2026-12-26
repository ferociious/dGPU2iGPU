# dGPU2iGPU

Switch your desktop between your **discrete GPU (dGPU)** and **integrated GPU (iGPU)** in one hotkey — freeing 100% of your dGPU's VRAM for local AI / LLM workloads, then switching back for gaming without touching a cable or remote.

**100% free & portable** (single-file executable, no installer or .NET runtime required) for **Windows 11** and **Linux**.

---

## Features

- **One-hotkey & quick switching (`Ctrl+Shift+G` / tray triple-click / overlay `dG`/`iG` badge)** — Switches both the OS display output (`DisplaySwitch` on Windows, `kscreen-doctor` on KDE/Wayland, `xrandr` on X11) and your monitor or TV's HDMI/DisplayPort input. Includes `--toggle` CLI IPC and a one-click **Register KDE Global Shortcut** button on Linux.
- **Live monochrome system tray (`dG` / `iG`)** — Always shows which GPU is driving your desktop using live OS display detection (`EnumDisplayDevices` on Windows, `/sys/class/drm` on Linux).
- **Monitors & OLED TVs supported:**
  - **Monitors (DDC/CI):** `HDMI1–4`, `DP1–2`, `USB-C` via Windows `dxva2.dll` or Linux `ddcutil` *(beta — feedback welcome)*.
  - **LG webOS TVs (C1/C2/C3/C4/C5):** Non-rooted LAN switching over SSAP WebSocket (`wss://:3001` / `ws://:3000`) with built-in SSDP **Find TV** and one-click **Pair TV**.
  - **Samsung Tizen TVs & Odyssey OLED Smart Monitors:** Local WebSocket (`wss://:8002`) pairing + `KEY_HDMI1`–`KEY_HDMI4`.
  - **Sony Bravia TVs (A90K, etc.):** Local HTTP JSON-RPC (`/sony/avContent` with Pre-Shared Key).
- **Game Auto-Switcher:** Auto-switches to your dGPU when a watched game launches and reverts to your iGPU when you exit. Includes one-click **Scan Games** (Steam on Windows/Linux/Flatpak & Epic Games) + **Add `.exe`...** picker.
- **Native GPU Status Overlay *(Windows 11 & Linux)*:** Built-in, always-on-top, Alt+Tab-hidden overlay with zero external dependencies:
  - **5-row live telemetry with 60-second sparklines:** **dGPU** (`nvidia-smi` util, watts, °C), **VRAM** (with top GPU processes tooltip on hover), **iGPU** (AMD Radeon util), **iMEM** (iGPU memory), and **RAM** (System RAM with top RAM processes tooltip on hover).
  - **OLED Burn-In Protection:** Automatic **OLED Pixel Shift** (±4 px orbit every 3 min), **Idle Auto-Dim**, **Monochrome (OLED)** theme, and a live **0%–95% Background Opacity slider** with auto drop-shadow readability.
  - **Flexible layout:** **Resize Window** mode with corner drag grip (scales down proportionally to 55% or stretches bars fluidly when widened), **Compact Mode**, **Snap to Corner** presets, **Per-GPU position memory** (`dG` vs `iG`), **Lock Position**, **Click-Through**, and **Auto-Hide in Fullscreen**.
  - **Active workload & Pause/Resume:** Detects active GPU workloads, warns before switching off dGPU while VRAM is busy, and suspends/resumes GPU compute (`NtSuspendProcess` on Windows, `SIGSTOP`/`SIGCONT` on Linux) while holding VRAM warm.
  - **Collapsible Pending Queue drawer:** Monitors optional sources in `sources.json` (`http_json`, `http_health`, `ssh_sqlite`) with drag & `↑`/`↓` reordering.
- **In-app Check for Updates & Self-Updater:** Checks GitHub Releases (silently on startup or on demand from the tray/Settings) and downloads, swaps, and restarts in place while preserving your config.
- **Portable & private:** Zero telemetry, no account required. Settings are stored locally in `%LOCALAPPDATA%\dGPU2iGPU\config.json` (Windows) or `~/.local/share/dGPU2iGPU/config.json` (Linux).

---

## Quick Start

1. Connect **one cable** from your motherboard (iGPU) to your monitor/TV, and **one cable** from your discrete GPU (dGPU) to another input on the same monitor/TV.
2. Download the latest release from [GitHub Releases](https://github.com/ferociious/dGPU2iGPU/releases):
   - **Windows:** Extract and run `dGPU2iGPU.Desktop.exe` *(no installer needed)*.
   - **Linux:** Extract, run `chmod +x dGPU2iGPU.Desktop && ./dGPU2iGPU.Desktop`.
3. On first launch, the **Settings** window opens automatically:
   - Choose **Monitor (DDC/CI)** or **TV (LAN)** (select brand, click **Find TV** and **Pair TV**).
   - Pick your **dGPU Input** and **iGPU Input** (e.g. `HDMI1` and `HDMI4`).
   - Click **Save Settings**.
4. Press **`Ctrl+Shift+G`** anytime (or right-click the `dG` / `iG` tray icon → **Toggle Display**).

> **Windows Tip:** Drag the `dG` / `iG` icon out of the `^` overflow menu onto your taskbar next to the clock so you can always see your active GPU at a glance.

---

## Building from Source

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```bash
# Run unit tests
dotnet test dGPU2iGPU.sln

# Publish standalone Windows x64 single-file exe
dotnet publish src/dGPU2iGPU.Desktop/dGPU2iGPU.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish/win-x64-desktop

# Publish standalone Linux x64 single-file binary
dotnet publish src/dGPU2iGPU.Desktop/dGPU2iGPU.Desktop.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o publish/linux-x64-desktop
```

---

## Support

dGPU2iGPU is free and open source. If it saves you time or frees up your VRAM, you can leave a tip at **[tips.ferociious.com](https://tips.ferociious.com)** (Card/Apple Pay, PayPal, Venmo, Ko-fi, or Bitcoin).

## License

MIT — see [LICENSE](LICENSE).
