# Changelog

All notable changes to **dGPU2iGPU** are documented in this file.

## [0.2.7] - 2026-12-26

### Added
- **5-row overlay layout (`dGPU`, `VRAM`, `iGPU`, `iMEM`, `RAM`)** — Added live **System RAM** row (`/proc/meminfo` on Linux, `GlobalMemoryStatusEx` on Windows) alongside `iMEM` (iGPU memory), with 60-second sparklines on all 5 rows.
- **Top RAM processes tooltip** — Hovering the `RAM` bar or readout shows the top 5 system RAM consumers.

### Fixed
- **Show Desktop / `Ctrl+D` persistence** — Added `_NET_WM_STATE_STICKY` + `_NET_WM_STATE_ABOVE` on Linux and auto-restore on minimize so the overlay stays visible when showing desktop.
- **Clean VRAM tooltip** — Strips Linux `nvidia-smi` full paths/CLI flags to clean app names, groups duplicate processes, and formats `M`/`G`.
- **Cleaner minimal styling** — Removed the header divider at all opacity levels and removed redundant gray background tracks behind the 5 bars.

## [0.2.6] - 2026-12-26

### Added
- **Responsive Resize Window mode** — Right-click → **Resize Window** enables free resizing with a bottom-right drag grip, proportional downscaling down to 55% for ultra-compact layouts, fluid bar/sparkline stretching when widened, and automatic short-strip collapse.
- **Live Background Opacity slider (0%–95%)** — Smoothly adjust overlay transparency directly in the context menu with automatic drop-shadow contrast at `≤ 30%`.
- **Per-GPU overlay position memory** — Remembers separate overlay positions for `dG` and `iG` display modes.
- **Monochrome (OLED) theme** — Right-click toggle to render all overlay bars, dots, and badges in minimal grayscale/white.

### Fixed
- Collapsed the invisible `MeterDivider` in transparent mode to remove the extra gap between the header and `dGPU` row.

## [0.2.5] - 2026-12-26

### Added
- **In-app Check for Updates & Self-Updater** — Tray menu and Settings footer check GitHub Releases and can download, replace, and restart in place while preserving all config and overlay settings, plus a silent startup update check.
- **One-click KDE Global Shortcut** — Button in Linux Settings to register `Ctrl+Shift+G` → `dGPU2iGPU.Desktop --toggle` in KDE Shortcuts.
- **Overlay Click-Through toggle in Settings** — Toggle Click-Through mode directly from the GPU Status Overlay card in Settings.
- **Flatpak Steam scanning** — Added `~/.var/app/com.valvesoftware.Steam/.local/share/Steam` to Linux Steam game discovery.

## [0.2.4] - 2026-12-26

### Fixed
- **Linux display topology switching** — Replaced the no-op `LinuxDisplayTopologyBackend` stub with `kscreen-doctor` (KDE/Wayland) and `xrandr` (X11) switching using automatic `/sys/class/drm` connector detection.
- **Linux active GPU detection** — Fixed `DetectLinuxGpu()` to read `/sys/class/drm/card*/device/vendor` instead of the connector directory.
- **Overlay hidden from Alt+Tab** — Sends `_NET_WM_STATE_SKIP_TASKBAR` + `_NET_WM_STATE_SKIP_PAGER` on Linux (`libX11.so.6`) and sets `WS_EX_TOOLWINDOW` on Windows.

### Added
- **OLED Burn-In Protection** — Automatic **OLED Pixel Shift** (±4 px orbit every 3 minutes), **Transparent (0%)** background mode with high-contrast text + drop shadow, and **Idle Auto-Dim** (45% opacity at rest).
- **Overlay UX upgrades** — Smooth 350 ms animated bar transitions, hover-to-reveal header buttons, size presets (`Small 85%` / `Default 100%` / `Large 120%`), **Snap to Corner** presets, live `dG`/`iG` badge (double-click to toggle display), 60-second dGPU utilization sparkline, top VRAM processes tooltip on hover, and on-screen pre-switch VRAM warning banner.
- **CLI `--toggle` IPC** — `dGPU2iGPU.Desktop --toggle` signals the running instance over named pipe / Unix socket for binding global hotkeys in KDE/Linux DEs.

## [0.2.3] - 2026-12-25

### Added
- **Click-Through overlay mode** — Right-click menu and **Overlay Click-Through** system tray toggle using `WS_EX_LAYERED | WS_EX_TRANSPARENT` on Windows so mouse clicks pass through the pill while gaming, persisted in overlay state.
- **Pre-switch VRAM warning** — Logs a warning and updates the tray tooltip when toggling off `dGPU` while an active workload exceeds `vram_busy_gb`.

## [0.2.2] - 2026-12-25

### Added
- **dGPU temperature readout** — Displays live temperature next to power draw (e.g. `42W · 54°C`) from the same `nvidia-smi` query, highlighted amber (`≥75°C`) and rose (`≥85°C`).
- **Linux telemetry & pause parity** — Added sysfs AMD iGPU polling (`/sys/class/drm/card*/device/gpu_busy_percent`, `mem_info_vram_used`, `mem_info_vram_total`) and `SIGSTOP`/`SIGCONT` process pause/resume on Linux.
- **Lock Position mode** — Right-click toggle to prevent accidental dragging, persisted in overlay state.
- **Compact Mode** — Right-click toggle to collapse the 4-bar meter grid to a slim header strip, persisted in overlay state.
- **Auto-Hide in Fullscreen** — Right-click toggle to automatically hide the overlay when a fullscreen app or game is active on Windows, persisted in overlay state.

### Fixed
- Resolved the `AVLN3001` build warning in `GpuOverlayWindow` by adding a public designer/XAML loader constructor (clean 0-warning build).

## [0.2.1] - 2026-12-25

### Changed
- **4-bar GPU Status Overlay layout:** Split memory usage out from inline text into dedicated utilization bars underneath each GPU's utilization bar — **dGPU** (utilization + **VRAM** bar) and **iGPU** (utilization + **RAM** bar).

### Added
- Enabled the native Avalonia GPU Status Overlay and **GPU STATUS OVERLAY** settings card on **Linux**.

## [0.2.0] - 2026-12-24

### Added
- **Native GPU Status Overlay (Windows 11)** built directly into `dGPU2iGPU.Desktop` (zero Python dependency, single process, single `dG` / `iG` tray icon):
  - Always-on-top frosted **Acrylic** glass pill with native Win11 rounded corners (`DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND`).
  - Live **dGPU** utilization, VRAM, and power draw (`nvidia-smi`) plus **AMD Radeon iGPU** utilization and dedicated memory via Windows GPU Engine performance counters.
  - **Per-PID active workload detection** — titles itself after whichever app is actually computing on the GPU (using configurable `workloads` rules, or auto-formatted executable name).
  - **Real Pause / Resume** — suspends/resumes active non-system GPU compute processes via `NtSuspendProcess` / `NtResumeProcess` while keeping VRAM warm, toggling `~/.local/state/gpu-pause.flag`.
  - **Collapsible Pending Queue drawer** — displays pending items from optional user-configured sources (`http_json`, `http_health`, `ssh_sqlite`) with drag-and-drop and `↑`/`↓` reordering persisted across restarts.
  - **Crisp Fluent vector icons** (Pause/Play, Minimize, Expand/Collapse) with borderless hover states, bundled `Inter` font, and right-click context menu (opacity presets, reload config, open config folder, reset position, hide).
- **Generic `sources.json` configuration** (`%LOCALAPPDATA%\dGPU2iGPU\sources.json`) — clicking **Edit sources.json** in Settings now generates a clean, ready-to-edit starter template.
- **Standalone Python fallback overlay** in `overlay/gpu-overlay.pyw` with matching `sources.json` support and `--no-tray` flag.
- **Settings & tray integration:** New **GPU STATUS OVERLAY** card in Settings (`Show`/`Hide`, `Edit sources.json`, startup toggle) and **`GPU Overlay`** toggle in the system tray menu.

## [0.1.1] - 2026-12-19

### Added
- GitHub Actions release workflow building self-contained `win-x64` and `linux-x64` single-file executables.

### Fixed
- Reliable **Start with Windows** toggle (Registry API, `StartupApproved\Run`-aware) and visible tray check state.

## [0.1.0] - 2026-12-17

### Added
- Initial release with `Ctrl+Shift+G` hotkey toggle, live `dG` / `iG` tray icon, DDC/CI monitor switching, LG webOS / Samsung Tizen / Sony Bravia LAN TV switching, and Game Auto-Switcher (Steam & Epic Games scanner).
