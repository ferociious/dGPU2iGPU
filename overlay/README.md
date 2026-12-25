# dGPU2iGPU Overlay

Standalone, zero-dependency Windows 11 glass status pill (`gpu-overlay.pyw`) for monitoring **any** dGPU + iGPU workload, pausing/resuming active GPU compute processes, and viewing an active-only queue drawer.

## Features
- **Generic workload detection:** Automatically detects the GPU short name from `nvidia-smi` and labels whichever program is using the GPU (matches optional `workloads` rules first, otherwise derives a clean label from the executable name).
- **Generic Pause / Resume (`⏸` / `▶`):** Suspends active GPU compute processes via `NtSuspendProcess` (skipping Windows shell/compositor processes) and toggles the shared `gpu-pause.flag` IPC files.
- **Native Win32 System Tray:** Header `—` button (or right-click `Minimize to Tray`) hides the pill to the tray. Left-click restores; right-click offers Show/Hide, Pause/Resume, Reload Config, Open Config Folder, and Quit. Live hover tooltip shows `<workload> · dGPU X% · iGPU Y%`.
- **Single-instance guard:** Named Win32 mutex prevents duplicate pills.
- **Active-only queue drawer (`▾` / `▴`):** Shows live GPU compute processes plus any optional configured `sources` (`http_json`, `http_health`, `ssh_sqlite`, `local_sqlite`, `command`). Hides idle/healthy entries automatically.

## Configuration (`sources.json`)
No config file is required — the overlay works out of the box with any GPU and any application.

To customize workload labels, pause rules, or queue sources, copy [sources.example.json](sources.example.json) to one of:
1. `%LOCALAPPDATA%\dGPU2iGPU\sources.json` (recommended — same folder as `dGPU2iGPU`'s `config.json`)
2. `overlay\sources.json` (next to `gpu-overlay.pyw`)
3. `%USERPROFILE%\.local\state\gpu-overlay-sources.json`
4. Or pass `--config <path>` / set `DGPU2IGPU_OVERLAY_CONFIG`.

Right-click the pill or tray icon and click **Reload Config** to apply edits without restarting.

### Source Types
| Type | Purpose |
|---|---|
| `http_json` | Poll JSON API (`mode`: `ai_control`, `comfyui_queue`, or `generic` with `status_field`/`count_field`/`items_field`/`idle_values`) |
| `http_health` | Hidden when HTTP 200; shows `offline` when unreachable |
| `ssh_sqlite` | Read-only SQLite query over silent SSH (`host`, `db_path`, `query`) |
| `local_sqlite` | Read-only local SQLite query (`db_path`, `query`) |
| `command` | Runs a command silently (`CREATE_NO_WINDOW`) and displays stdout lines or JSON `[{name, status, color}]` |

### Colors
Allowed color tokens: `green` (`idle`), `amber`, `blue`, `purple`, `red` (`paused`), `dim`.

## Running
```powershell
# Detached launch (does not exit with the shell)
pythonw.exe "M:\code\dGPU2iGPU\overlay\gpu-overlay.pyw"

# With an explicit config file
pythonw.exe "M:\code\dGPU2iGPU\overlay\gpu-overlay.pyw" --config "C:\path\to\sources.json"
```
