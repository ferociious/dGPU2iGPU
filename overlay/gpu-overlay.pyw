"""Configurable, DPI-aware Windows 11 glass pill for any dGPU + iGPU workload,
Pause/Resume, native system tray minimize, and active-only queue drawer.

Zero external dependencies (Python stdlib + ctypes + tkinter).
Optional configuration lives in sources.json (see sources.example.json).
"""
from __future__ import annotations

import argparse
import ctypes
import json
import os
import sqlite3
import subprocess
import sys
import threading
import time
import tkinter as tk
import tkinter.font as tkfont
import urllib.request
from ctypes import wintypes
from pathlib import Path
from typing import Any

# Enable Per-Monitor DPI awareness BEFORE creating any Tk window (sharp fonts at 4K DPI)
try:
    ctypes.windll.shcore.SetProcessDpiAwareness(2)
except Exception:
    try:
        ctypes.windll.user32.SetProcessDPIAware()
    except Exception:
        pass

STATE_FILE = Path.home() / ".local" / "state" / "gpu-overlay.json"
SCRIPT_DIR = Path(__file__).resolve().parent

DEFAULT_PAUSE_FLAGS = (
    str(Path.home() / ".local" / "state" / "gpu-pause.flag"),
)

DEFAULT_PAUSE_EXCLUDE = (
    "dwm.exe",
    "csrss.exe",
    "explorer.exe",
    "winlogon.exe",
    "lsass.exe",
    "searchhost.exe",
    "startmenuexperiencehost.exe",
    "shellexperiencehost.exe",
    "textinputhost.exe",
    "msedgewebview2.exe",
    "applicationframehost.exe",
    "systemsettings.exe",
    "nvidia overlay.exe",
    "nvidia share.exe",
    "nvcontainer.exe",
    "dgpu2igpu",
)

DEFAULT_WORKLOADS: list[dict[str, str]] = [
    {"match": "comfyui", "label": "ComfyUI", "color": "amber"},
    {"match": "llama-server", "label": "LLM", "color": "blue"},
    {"match": "ollama", "label": "Ollama", "color": "blue"},
    {"match": "vllm", "label": "vLLM", "color": "blue"},
    {"match": "blender", "label": "Blender", "color": "amber"},
    {"match": "ffmpeg", "label": "FFmpeg", "color": "purple"},
    {"match": "obs64", "label": "OBS", "color": "purple"},
]

COLORS = {
    "bg": "#11131a",
    "surface": "#181c26",
    "surface_hover": "#232a38",
    "border": "#2a3140",
    "sep": "#1e2432",
    "track": "#1a202c",
    "btn": "#1b202c",
    "btn_hover": "#262d3d",
    "btn_pause": "#3a1f28",
    "btn_pause_border": "#7f3649",
    "text": "#f1f5f9",
    "muted": "#94a3b8",
    "dim": "#64748b",
    "idle": "#34d399",      # emerald
    "green": "#34d399",
    "amber": "#fbbf24",
    "blue": "#38bdf8",      # Win11/dGPU2iGPU sky blue
    "llm": "#38bdf8",
    "purple": "#c084fc",
    "other": "#c084fc",
    "red": "#fb7185",
    "paused": "#fb7185",
}

CREATE_NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)
PROCESS_SUSPEND_RESUME = 0x0800
ERROR_ALREADY_EXISTS = 183
MUTEX_NAME = r"Local\dGPU2iGPU_GpuOverlay_SingleInstance"

# --- Config helpers ---


def _default_config_dir() -> Path:
    override = os.environ.get("DGPU2IGPU_CONFIG_DIR")
    if override:
        return Path(override)
    local_app_data = os.environ.get("LOCALAPPDATA")
    if local_app_data:
        return Path(local_app_data) / "dGPU2iGPU"
    return Path.home() / ".config" / "dGPU2iGPU"


def _resolve_config_path(explicit: str | None = None) -> Path | None:
    if explicit:
        p = Path(os.path.expanduser(explicit))
        return p if p.exists() else p
    env_path = os.environ.get("DGPU2IGPU_OVERLAY_CONFIG")
    if env_path:
        return Path(os.path.expanduser(env_path))
    candidates = [
        _default_config_dir() / "sources.json",
        SCRIPT_DIR / "sources.json",
        Path.home() / ".local" / "state" / "gpu-overlay-sources.json",
    ]
    for c in candidates:
        if c.exists():
            return c
    return None


def _load_config(explicit: str | None = None) -> tuple[dict[str, Any], Path | None]:
    path = _resolve_config_path(explicit)
    raw: dict[str, Any] = {}
    if path and path.exists():
        try:
            loaded = json.loads(path.read_text(encoding="utf-8-sig"))
            if isinstance(loaded, dict):
                raw = loaded
        except Exception:
            raw = {}

    pause_flags = raw.get("pause_flag_files")
    if not isinstance(pause_flags, list) or not pause_flags:
        pause_flags = list(DEFAULT_PAUSE_FLAGS)

    pause_match = raw.get("pause_match")
    if not isinstance(pause_match, list):
        pause_match = []

    pause_exclude = raw.get("pause_exclude")
    if not isinstance(pause_exclude, list):
        pause_exclude = list(DEFAULT_PAUSE_EXCLUDE)

    workloads = raw.get("workloads")
    if not isinstance(workloads, list):
        workloads = list(DEFAULT_WORKLOADS)

    sources = raw.get("sources")
    if not isinstance(sources, list):
        sources = []

    cfg: dict[str, Any] = {
        "gpu_label": str(raw.get("gpu_label") or "").strip(),
        "poll_interval_s": max(0.5, float(raw.get("poll_interval_s", 2.0))),
        "igpu_interval_s": max(1.0, float(raw.get("igpu_interval_s", 4.0))),
        "vram_busy_gb": max(0.1, float(raw.get("vram_busy_gb", 1.5))),
        "util_busy_pct": max(1, int(raw.get("util_busy_pct", 10))),
        "pause_flag_files": [Path(os.path.expanduser(str(p))) for p in pause_flags if p],
        "pause_match": [str(m).lower().strip() for m in pause_match if str(m).strip()],
        "pause_exclude": [str(m).lower().strip() for m in pause_exclude if str(m).strip()],
        "workloads": [w for w in workloads if isinstance(w, dict) and w.get("match")],
        "sources": [s for s in sources if isinstance(s, dict) and s.get("enabled", True)],
    }
    return cfg, path


def _color_key(name: str | None, fallback: str = "blue") -> str:
    if not name:
        return fallback
    k = str(name).lower().strip()
    return k if k in COLORS else fallback


# --- Win32 helpers ---


def _acquire_single_instance_mutex() -> wintypes.HANDLE | None:
    try:
        k32 = ctypes.windll.kernel32
        k32.CreateMutexW.restype = wintypes.HANDLE
        handle = k32.CreateMutexW(None, False, MUTEX_NAME)
        if not handle:
            return None
        if k32.GetLastError() == ERROR_ALREADY_EXISTS:
            k32.CloseHandle(handle)
            return None
        return handle
    except Exception:
        return None


def _apply_win11_glass_frame(root: tk.Tk) -> None:
    """Apply Windows 11 native dark mode, rounded corners, and crisp slate hairline border."""
    try:
        hwnd = wintypes.HWND(ctypes.windll.user32.GetParent(root.winfo_id()) or root.winfo_id())
        dwmapi = ctypes.windll.dwmapi
        dark = ctypes.c_int(1)
        dwmapi.DwmSetWindowAttribute(hwnd, 20, ctypes.byref(dark), ctypes.sizeof(dark))
        corner = ctypes.c_int(2)  # DWMWCP_ROUND
        dwmapi.DwmSetWindowAttribute(hwnd, 33, ctypes.byref(corner), ctypes.sizeof(corner))
        border_col = ctypes.c_uint(0x0040312A)  # BGR for #2a3140 subtle hairline
        dwmapi.DwmSetWindowAttribute(hwnd, 34, ctypes.byref(border_col), ctypes.sizeof(border_col))
        backdrop = ctypes.c_int(3)  # DWMSBT_TRANSIENTWINDOW (Acrylic) when supported
        dwmapi.DwmSetWindowAttribute(hwnd, 38, ctypes.byref(backdrop), ctypes.sizeof(backdrop))
    except Exception:
        pass


def _rounded_rect(canvas: tk.Canvas, x1: float, y1: float, x2: float, y2: float, r: float, **kwargs: Any) -> int:
    """Draw a smooth rounded rectangle on a Tk Canvas."""
    r = min(r, (x2 - x1) / 2.0, (y2 - y1) / 2.0)
    pts = [
        x1 + r, y1,
        x2 - r, y1,
        x2, y1,
        x2, y1 + r,
        x2, y2 - r,
        x2, y2,
        x2 - r, y2,
        x1 + r, y2,
        x1, y2,
        x1, y2 - r,
        x1, y1 + r,
        x1, y1,
    ]
    return canvas.create_polygon(pts, smooth=True, **kwargs)


class _PillButton(tk.Canvas):
    """Compact rounded Win11-style icon button with crisp hover state."""

    def __init__(
        self,
        parent: tk.Misc,
        text: str,
        command,
        width: int = 34,
        height: int = 28,
        font: tuple = ("Segoe UI Symbol", 11),
        fg: str = COLORS["muted"],
        bg: str = COLORS["btn"],
        hover_bg: str = COLORS["btn_hover"],
        border: str = COLORS["border"],
        canvas_bg: str = COLORS["bg"],
    ) -> None:
        super().__init__(parent, width=width, height=height, bg=canvas_bg, highlightthickness=0, cursor="hand2")
        self._command = command
        self._btn_w = width
        self._btn_h = height
        self._bg = bg
        self._hover_bg = hover_bg
        self._border = border
        self._fg = fg
        self._hovered = False

        self._rect = _rounded_rect(self, 1, 1, width - 1, height - 1, 8, fill=bg, outline=border, width=1)
        self._icon_kind = text
        self._glyph_ids: list[int] = []
        self._draw_glyph(text, fg, font)

        self.bind("<Enter>", self._on_enter)
        self.bind("<Leave>", self._on_leave)
        self.bind("<Button-1>", self._on_click)

    def _on_enter(self, _e: tk.Event) -> None:
        self._hovered = True
        self.itemconfig(self._rect, fill=self._hover_bg)

    def _on_leave(self, _e: tk.Event) -> None:
        self._hovered = False
        self.itemconfig(self._rect, fill=self._bg)

    def _on_click(self, event: tk.Event) -> None:
        self._command(event)

    def _draw_glyph(self, kind: str, fg: str, font: tuple | None = None) -> None:
        for gid in self._glyph_ids:
            self.delete(gid)
        self._glyph_ids.clear()
        self._icon_kind = kind
        cx = self._btn_w / 2.0
        cy = self._btn_h / 2.0
        if kind == "__min__":
            self._glyph_ids.append(self.create_line(cx - 5, cy + 1, cx + 5, cy + 1, fill=fg, width=1.6, capstyle="round"))
        elif kind == "__pause__":
            self._glyph_ids.append(self.create_line(cx - 2.6, cy - 4.2, cx - 2.6, cy + 4.2, fill=fg, width=2.0, capstyle="round"))
            self._glyph_ids.append(self.create_line(cx + 2.6, cy - 4.2, cx + 2.6, cy + 4.2, fill=fg, width=2.0, capstyle="round"))
        elif kind == "__play__":
            self._glyph_ids.append(self.create_polygon(cx - 3.2, cy - 4.6, cx - 3.2, cy + 4.6, cx + 4.6, cy, fill=fg, outline=fg, width=0.8, joinstyle="round"))
        elif kind == "__chev_down__":
            self._glyph_ids.append(self.create_line(cx - 4.2, cy - 1.8, cx, cy + 2.4, cx + 4.2, cy - 1.8, fill=fg, width=1.6, capstyle="round", joinstyle="round"))
        elif kind == "__chev_up__":
            self._glyph_ids.append(self.create_line(cx - 4.2, cy + 2.2, cx, cy - 2.0, cx + 4.2, cy + 2.2, fill=fg, width=1.6, capstyle="round", joinstyle="round"))
        else:
            self._glyph_ids.append(self.create_text(cx, cy, text=kind, fill=fg, font=font or ("Segoe UI", 10)))

    def set_style(self, text: str | None = None, fg: str | None = None, bg: str | None = None, border: str | None = None, hover_bg: str | None = None) -> None:
        if bg is not None:
            self._bg = bg
        if hover_bg is not None:
            self._hover_bg = hover_bg
        if border is not None:
            self._border = border
        if fg is not None:
            self._fg = fg
        self.itemconfig(self._rect, fill=self._hover_bg if self._hovered else self._bg, outline=self._border)
        if text is not None:
            self._draw_glyph(text, self._fg)
        elif fg is not None:
            self._draw_glyph(self._icon_kind, self._fg)


def _set_process_suspended(pid: int, suspend: bool) -> bool:
    try:
        k32 = ctypes.windll.kernel32
        ntdll = ctypes.windll.ntdll
        handle = k32.OpenProcess(PROCESS_SUSPEND_RESUME, False, int(pid))
        if not handle:
            return False
        try:
            fn = ntdll.NtSuspendProcess if suspend else ntdll.NtResumeProcess
            return fn(handle) == 0
        finally:
            k32.CloseHandle(handle)
    except Exception:
        return False


def _write_pause_flags(flag_files: list[Path], paused: bool) -> None:
    for path in flag_files:
        try:
            if paused:
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_text("paused\n", encoding="utf-8")
            elif path.exists():
                path.unlink()
        except Exception:
            pass


# --- Pure Win32 System Tray Icon (zero external deps) ---
WM_USER = 0x0400
WM_TRAY = WM_USER + 20
WM_DESTROY = 0x0002
WM_LBUTTONUP = 0x0202
WM_RBUTTONUP = 0x0205
NIM_ADD = 0x00000000
NIM_MODIFY = 0x00000001
NIM_DELETE = 0x00000002
NIF_MESSAGE = 0x00000001
NIF_ICON = 0x00000002
NIF_TIP = 0x00000004
TPM_RIGHTBUTTON = 0x0002
TPM_RETURNCMD = 0x0100
MF_STRING = 0x0000
MF_SEPARATOR = 0x0800
IDI_APPLICATION = 32512

WNDPROC = ctypes.WINFUNCTYPE(ctypes.c_ssize_t, wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM)


class _WNDCLASSW(ctypes.Structure):
    _fields_ = [
        ("style", wintypes.UINT),
        ("lpfnWndProc", WNDPROC),
        ("cbClsExtra", ctypes.c_int),
        ("cbWndExtra", ctypes.c_int),
        ("hInstance", wintypes.HINSTANCE),
        ("hIcon", wintypes.HICON),
        ("hCursor", wintypes.HANDLE),
        ("hbrBackground", wintypes.HBRUSH),
        ("lpszMenuName", wintypes.LPCWSTR),
        ("lpszClassName", wintypes.LPCWSTR),
    ]


class _NOTIFYICONDATAW(ctypes.Structure):
    _fields_ = [
        ("cbSize", wintypes.DWORD),
        ("hWnd", wintypes.HWND),
        ("uID", wintypes.UINT),
        ("uFlags", wintypes.UINT),
        ("uCallbackMessage", wintypes.UINT),
        ("hIcon", wintypes.HICON),
        ("szTip", ctypes.c_wchar * 128),
    ]


class _TrayIcon:
    """Minimal native Windows system tray icon on its own message-loop thread."""

    def __init__(
        self,
        title: str,
        on_toggle_visible,
        on_toggle_pause,
        on_reload_config,
        on_open_config_dir,
        on_quit,
        is_visible,
        is_paused,
    ) -> None:
        self._title = title
        self._on_toggle_visible = on_toggle_visible
        self._on_toggle_pause = on_toggle_pause
        self._on_reload_config = on_reload_config
        self._on_open_config_dir = on_open_config_dir
        self._on_quit = on_quit
        self._is_visible = is_visible
        self._is_paused = is_paused
        self._hwnd = None
        self._nid = None
        self._wndproc_ref = None
        self._thread = threading.Thread(target=self._run, daemon=True)
        self._thread.start()

    def _run(self) -> None:
        u32 = ctypes.windll.user32
        k32 = ctypes.windll.kernel32
        shell32 = ctypes.windll.shell32
        u32.DefWindowProcW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
        u32.DefWindowProcW.restype = ctypes.c_ssize_t

        hinst = k32.GetModuleHandleW(None)
        cls_name = "dGPU2iGPUOverlayTray"

        def wndproc(hwnd, msg, wparam, lparam):
            if msg == WM_TRAY:
                if lparam == WM_LBUTTONUP:
                    self._on_toggle_visible()
                elif lparam == WM_RBUTTONUP:
                    self._show_menu(hwnd)
                return 0
            if msg == WM_DESTROY:
                u32.PostQuitMessage(0)
                return 0
            return u32.DefWindowProcW(hwnd, msg, wparam, lparam)

        self._wndproc_ref = WNDPROC(wndproc)
        wc = _WNDCLASSW()
        wc.lpfnWndProc = self._wndproc_ref
        wc.hInstance = hinst
        wc.lpszClassName = cls_name
        u32.RegisterClassW(ctypes.byref(wc))

        hwnd = u32.CreateWindowExW(0, cls_name, cls_name, 0, 0, 0, 0, 0, None, None, hinst, None)
        if not hwnd:
            return
        self._hwnd = hwnd

        icon = u32.LoadIconW(None, IDI_APPLICATION)
        nid = _NOTIFYICONDATAW()
        nid.cbSize = ctypes.sizeof(_NOTIFYICONDATAW)
        nid.hWnd = hwnd
        nid.uID = 1
        nid.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP
        nid.uCallbackMessage = WM_TRAY
        nid.hIcon = icon
        nid.szTip = self._title[:127]
        self._nid = nid
        shell32.Shell_NotifyIconW(NIM_ADD, ctypes.byref(nid))

        msg = wintypes.MSG()
        while u32.GetMessageW(ctypes.byref(msg), None, 0, 0) > 0:
            u32.TranslateMessage(ctypes.byref(msg))
            u32.DispatchMessageW(ctypes.byref(msg))

    def _show_menu(self, hwnd) -> None:
        u32 = ctypes.windll.user32
        hmenu = u32.CreatePopupMenu()
        u32.AppendMenuW(hmenu, MF_STRING, 1, "Hide to Tray" if self._is_visible() else "Show Overlay")
        u32.AppendMenuW(hmenu, MF_STRING, 2, "Resume GPU" if self._is_paused() else "Pause GPU")
        u32.AppendMenuW(hmenu, MF_SEPARATOR, 0, None)
        u32.AppendMenuW(hmenu, MF_STRING, 4, "Reload Config")
        u32.AppendMenuW(hmenu, MF_STRING, 5, "Open Config Folder")
        u32.AppendMenuW(hmenu, MF_SEPARATOR, 0, None)
        u32.AppendMenuW(hmenu, MF_STRING, 3, "Quit")
        pt = wintypes.POINT()
        u32.GetCursorPos(ctypes.byref(pt))
        u32.SetForegroundWindow(hwnd)
        cmd = u32.TrackPopupMenu(hmenu, TPM_RIGHTBUTTON | TPM_RETURNCMD, pt.x, pt.y, 0, hwnd, None)
        u32.DestroyMenu(hmenu)
        if cmd == 1:
            self._on_toggle_visible()
        elif cmd == 2:
            self._on_toggle_pause()
        elif cmd == 3:
            self._on_quit()
        elif cmd == 4:
            self._on_reload_config()
        elif cmd == 5:
            self._on_open_config_dir()

    def set_tooltip(self, text: str) -> None:
        if self._nid is not None and self._hwnd is not None:
            try:
                self._nid.szTip = text[:127]
                ctypes.windll.shell32.Shell_NotifyIconW(NIM_MODIFY, ctypes.byref(self._nid))
            except Exception:
                pass

    def stop(self) -> None:
        if self._nid is not None and self._hwnd is not None:
            try:
                ctypes.windll.shell32.Shell_NotifyIconW(NIM_DELETE, ctypes.byref(self._nid))
                ctypes.windll.user32.PostMessageW(self._hwnd, WM_DESTROY, 0, 0)
            except Exception:
                pass
            self._nid = None


# --- Position persistence ---


def _load_state() -> dict[str, Any]:
    try:
        data = json.loads(STATE_FILE.read_text(encoding="utf-8"))
        return data if isinstance(data, dict) else {}
    except Exception:
        return {}


def _save_state(updates: dict[str, Any]) -> None:
    try:
        data = _load_state()
        data.update(updates)
        STATE_FILE.parent.mkdir(parents=True, exist_ok=True)
        STATE_FILE.write_text(json.dumps(data), encoding="utf-8")
    except Exception:
        pass


def _load_pos() -> tuple[int | None, int | None]:
    data = _load_state()
    try:
        return int(data["x"]), int(data["y"])
    except Exception:
        return None, None


def _save_pos(x: int, y: int) -> None:
    _save_state({"x": x, "y": y})


def _load_queue_order() -> list[str]:
    order = _load_state().get("queue_order")
    return [str(k) for k in order if k] if isinstance(order, list) else []


def _save_queue_order(order: list[str]) -> None:
    _save_state({"queue_order": order})


# --- GPU telemetry ---


def _run_nvidia_smi(query: str, compute_apps: bool = False) -> str:
    flag = "--query-compute-apps=" if compute_apps else "--query-gpu="
    cmd = ["nvidia-smi", f"{flag}{query}", "--format=csv,noheader,nounits"]
    proc = subprocess.run(
        cmd,
        capture_output=True,
        text=True,
        timeout=3,
        creationflags=CREATE_NO_WINDOW,
    )
    return proc.stdout.strip() if proc.returncode == 0 else ""


def _detect_gpu_label() -> str:
    try:
        raw = _run_nvidia_smi("name")
        if raw:
            name = raw.splitlines()[0].strip()
            for prefix in ("NVIDIA GeForce ", "NVIDIA ", "GeForce "):
                if name.startswith(prefix):
                    name = name[len(prefix):]
                    break
            return name[:18].strip() or "dGPU"
    except Exception:
        pass
    return "dGPU"


def _parse_compute_apps() -> list[tuple[int, str, float]]:
    """Return list of (pid, process_name, used_mem_mb) for active GPU compute apps."""
    try:
        raw = _run_nvidia_smi("pid,process_name,used_memory", compute_apps=True)
        if not raw:
            raw = _run_nvidia_smi("pid,process_name", compute_apps=True)
    except Exception:
        return []
    result: list[tuple[int, str, float]] = []
    for line in raw.splitlines():
        parts = [p.strip() for p in line.split(",")]
        if len(parts) >= 2 and parts[0].isdigit():
            mem_mb = 0.0
            if len(parts) >= 3:
                try:
                    mem_mb = float(parts[2])
                except ValueError:
                    mem_mb = 0.0
            result.append((int(parts[0]), parts[1], mem_mb))
    result.sort(key=lambda item: item[2], reverse=True)
    return result


def _pretty_process_name(proc_path: str) -> str:
    base = Path(proc_path).stem or proc_path
    clean = base.replace("_", " ").replace("-", " ").strip()
    if not clean:
        return "GPU App"
    return (clean[:1].upper() + clean[1:])[:20]


def _sample_pid_gpu_util(pids: list[int]) -> dict[int, float]:
    """Return {pid: total_gpu_util_pct} from Windows GPU Engine perf counters."""
    if not pids:
        return {}
    pid_filter = "|".join(f"pid_{p}_" for p in pids)
    ps_cmd = (
        "$m = @{}; "
        f"Get-CimInstance Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine | "
        f"Where-Object {{ $_.UtilizationPercentage -gt 0 -and $_.Name -match '{pid_filter}' }} | "
        "ForEach-Object { "
        "if ($_.Name -match 'pid_(\\d+)_') { "
        "$p = [int]$Matches[1]; "
        "$m[$p] = ($m[$p] + $_.UtilizationPercentage) "
        "} }; "
        "$m.GetEnumerator() | ForEach-Object { \"$($_.Key),$($_.Value)\" }"
    )
    try:
        proc = subprocess.run(
            ["powershell", "-NoProfile", "-Command", ps_cmd],
            capture_output=True,
            text=True,
            timeout=4,
            creationflags=CREATE_NO_WINDOW,
        )
        out: dict[int, float] = {}
        if proc.returncode == 0 and proc.stdout.strip():
            for line in proc.stdout.strip().splitlines():
                parts = line.split(",")
                if len(parts) == 2 and parts[0].strip().isdigit():
                    out[int(parts[0].strip())] = float(parts[1].strip())
        return out
    except Exception:
        return {}


def _label_for_process(proc_name: str, cfg: dict[str, Any]) -> tuple[str, str]:
    name_low = proc_name.lower()
    for rule in cfg["workloads"]:
        needle = str(rule.get("match", "")).lower().strip()
        if needle and needle in name_low:
            lbl = str(rule.get("label") or _pretty_process_name(proc_name))
            col = _color_key(rule.get("color"), "amber")
            return lbl, col
    return _pretty_process_name(proc_name), "purple"


def _classify_workload(
    apps: list[tuple[int, str, float]],
    gpu_label: str,
    vram_used_gb: float,
    util: int,
    cfg: dict[str, Any],
    pid_utils: dict[int, float] | None = None,
) -> tuple[str, str]:
    """Return (status_label, color_key) for the program actively using the GPU."""
    vram_busy = float(cfg["vram_busy_gb"])
    util_busy = int(cfg["util_busy_pct"])
    is_busy = vram_used_gb >= vram_busy or util >= util_busy
    excludes = cfg["pause_exclude"]

    active_non_sys = [
        (pid, name, mem)
        for pid, name, mem in apps
        if not any(ex in name.lower() for ex in excludes)
    ]

    if not active_non_sys:
        return (f"{gpu_label} Busy", "purple") if is_busy else (f"{gpu_label} Idle", "idle")

    if not is_busy:
        return f"{gpu_label} Idle", "idle"

    # Prefer the process with the highest live GPU engine utilization right now
    if pid_utils:
        scored = [(pid_utils.get(pid, 0.0), mem, pid, name) for pid, name, mem in active_non_sys]
        scored.sort(key=lambda item: (item[0], item[1]), reverse=True)
        top_util, _mem, _pid, top_name = scored[0]
        if top_util > 0:
            lbl, col = _label_for_process(top_name, cfg)
            return lbl, col

    # Otherwise, pick the heaviest non-system app loaded on the GPU (show +N if multiple)
    lbl, col = _label_for_process(active_non_sys[0][1], cfg)
    if len(active_non_sys) > 1:
        # Also if util is very low while multiple apps hold VRAM, clearly show "+N"
        lbl = f"{lbl} +{len(active_non_sys) - 1}"
    return lbl, col


def _find_amd_igpu_info() -> tuple[str, float]:
    """Return (DXGI AdapterLuid string, dedicated VRAM GB) for AMD Radeon iGPU."""
    try:
        class _LUID(ctypes.Structure):
            _fields_ = [("LowPart", wintypes.DWORD), ("HighPart", wintypes.LONG)]

        class _DESC1(ctypes.Structure):
            _fields_ = [
                ("Description", ctypes.c_wchar * 128),
                ("VendorId", wintypes.UINT),
                ("DeviceId", wintypes.UINT),
                ("SubSysId", wintypes.UINT),
                ("Revision", wintypes.UINT),
                ("DedicatedVideoMemory", ctypes.c_size_t),
                ("DedicatedSystemMemory", ctypes.c_size_t),
                ("SharedSystemMemory", ctypes.c_size_t),
                ("AdapterLuid", _LUID),
                ("Flags", wintypes.UINT),
            ]

        class _GUID(ctypes.Structure):
            _fields_ = [
                ("Data1", wintypes.DWORD),
                ("Data2", wintypes.WORD),
                ("Data3", wintypes.WORD),
                ("Data4", ctypes.c_ubyte * 8),
            ]

        iid = _GUID(0x770aae78, 0xf26f, 0x4dba, (0xa8, 0x29, 0x25, 0x3c, 0x83, 0xd1, 0xb3, 0x87))
        factory = ctypes.c_void_p()
        if ctypes.windll.dxgi.CreateDXGIFactory1(ctypes.byref(iid), ctypes.byref(factory)) != 0:
            return "", 0.0
        vt = ctypes.cast(ctypes.cast(factory, ctypes.POINTER(ctypes.c_void_p))[0], ctypes.POINTER(ctypes.c_void_p))
        enum_fn = ctypes.WINFUNCTYPE(ctypes.c_long, ctypes.c_void_p, wintypes.UINT, ctypes.POINTER(ctypes.c_void_p))(vt[12])
        idx = 0
        while True:
            ad = ctypes.c_void_p()
            if enum_fn(factory, idx, ctypes.byref(ad)) != 0:
                break
            avt = ctypes.cast(ctypes.cast(ad, ctypes.POINTER(ctypes.c_void_p))[0], ctypes.POINTER(ctypes.c_void_p))
            desc_fn = ctypes.WINFUNCTYPE(ctypes.c_long, ctypes.c_void_p, ctypes.POINTER(_DESC1))(avt[10])
            desc = _DESC1()
            if desc_fn(ad, ctypes.byref(desc)) == 0 and desc.VendorId == 0x1002:
                luid = f"0x{desc.AdapterLuid.HighPart:08X}_0x{desc.AdapterLuid.LowPart:08X}"
                return luid, float(desc.DedicatedVideoMemory) / (1024.0 ** 3)
            idx += 1
    except Exception:
        pass
    return "", 0.0


def _sample_igpu(luid: str) -> tuple[int | None, float | None, float | None]:
    """Return (util_pct, dedicated_used_gb, shared_used_gb) for the AMD iGPU."""
    if not luid:
        return None, None, None
    ps_cmd = (
        f"$l='{luid}';"
        "$u=(Get-CimInstance Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine | "
        "Where-Object { $_.Name -like \"*luid_${l}*\" -and $_.UtilizationPercentage -gt 0 } | "
        "Measure-Object -Property UtilizationPercentage -Sum).Sum;"
        "if ($null -eq $u) { $u = 0 } else { $u = [int][Math]::Min(100, $u) };"
        "$m=Get-CimInstance Win32_PerfFormattedData_GPUPerformanceCounters_GPUAdapterMemory | "
        "Where-Object { $_.Name -like \"luid_${l}*\" } | Select-Object -First 1;"
        "$d=if($m){$m.DedicatedUsage}else{0};$s=if($m){$m.SharedUsage}else{0};"
        "\"$u,$d,$s\""
    )
    try:
        proc = subprocess.run(
            ["powershell", "-NoProfile", "-Command", ps_cmd],
            capture_output=True,
            text=True,
            timeout=5,
            creationflags=CREATE_NO_WINDOW,
        )
        if proc.returncode == 0 and proc.stdout.strip():
            parts = [p.strip() for p in proc.stdout.strip().splitlines()[-1].split(",")]
            if len(parts) == 3:
                return int(parts[0]), float(parts[1]) / (1024.0 ** 3), float(parts[2]) / (1024.0 ** 3)
    except Exception:
        pass
    return None, None, None


# --- Configurable queue source pollers ---


def _dot_get(data: Any, path: str | None) -> Any:
    if not path:
        return None
    cur = data
    for part in str(path).split("."):
        if isinstance(cur, dict) and part in cur:
            cur = cur[part]
        elif isinstance(cur, list) and part.isdigit() and int(part) < len(cur):
            cur = cur[int(part)]
        else:
            return None
    return cur


def _poll_http_json(src: dict[str, Any]) -> list[tuple[str, str, str]]:
    url = str(src.get("url") or "").strip()
    if not url:
        return []
    name = str(src.get("name") or url)
    mode = str(src.get("mode") or "generic").lower().strip()
    color = _color_key(src.get("color"), "blue")
    timeout_s = float(src.get("timeout_s", 1.8))
    show_offline = bool(src.get("show_when_offline", False))

    try:
        with urllib.request.urlopen(url, timeout=timeout_s) as resp:
            payload = json.loads(resp.read().decode("utf-8"))
    except Exception:
        return [(name, "offline", "red")] if show_offline else []

    if mode == "ai_control" and isinstance(payload, dict):
        running = str(payload.get("running") or "").strip()
        active = str(payload.get("active") or "idle").strip()
        dl_active = int(payload.get("downloads_active") or 0)
        if running:
            return [(name, f"{running.split('/')[-1][:18]} (active)", color)]
        if dl_active > 0:
            return [(name, f"downloading ({dl_active})", color)]
        if active not in ("idle", "offline", ""):
            return [(name, active, color)]
        return []

    if mode == "comfyui_queue" and isinstance(payload, dict):
        q_run = len(payload.get("queue_running") or [])
        q_pend = len(payload.get("queue_pending") or [])
        if q_run or q_pend:
            return [(name, f"{q_run} running · {q_pend} queued", color)]
        return []

    # Generic JSON mode
    idle_vals = {str(v).lower() for v in (src.get("idle_values") or ["", "idle", "ok", "none", "offline", "0", "false"])}
    items = _dot_get(payload, src.get("items_field"))
    if isinstance(items, list):
        if not items:
            return []
        return [(name, f"{len(items)} active", color)]
    count = _dot_get(payload, src.get("count_field"))
    if count is not None:
        try:
            n = int(count)
            return [(name, f"{n} queued", color)] if n > 0 else []
        except (TypeError, ValueError):
            pass
    status = _dot_get(payload, src.get("status_field") or "status")
    if status is not None and str(status).strip().lower() not in idle_vals:
        return [(name, str(status).strip()[:28], color)]
    return []


def _poll_http_health(src: dict[str, Any]) -> list[tuple[str, str, str]]:
    url = str(src.get("url") or "").strip()
    if not url:
        return []
    name = str(src.get("name") or url)
    timeout_s = float(src.get("timeout_s", 1.8))
    try:
        with urllib.request.urlopen(url, timeout=timeout_s) as resp:
            if 200 <= resp.status < 400:
                return []
    except Exception:
        pass
    return [(name, "offline", "red")]


def _format_sql_rows(src: dict[str, Any], rows: list[dict[str, Any]]) -> list[tuple[str, str, str]]:
    base_name = str(src.get("name") or "Queue")
    color = _color_key(src.get("color"), "amber")
    out: list[tuple[str, str, str]] = []
    for row in rows[:8]:
        vals = [str(v) for v in row.values() if v is not None and str(v).strip()]
        if not vals:
            continue
        if len(vals) == 1:
            out.append((base_name, vals[0][:28], color))
        else:
            label = f"{base_name} · {vals[0][-8:]}" if len(vals[0]) > 10 else f"{base_name} · {vals[0]}"
            status = " · ".join(vals[1:])[:32]
            out.append((label, status, color))
    return out


def _poll_local_sqlite(src: dict[str, Any]) -> list[tuple[str, str, str]]:
    db_path = os.path.expanduser(str(src.get("db_path") or "").strip())
    query = str(src.get("query") or "").strip()
    name = str(src.get("name") or "SQLite")
    if not db_path or not query:
        return []
    try:
        uri = f"file:{db_path}?mode=ro"
        conn = sqlite3.connect(uri, uri=True, timeout=2.0)
        try:
            conn.row_factory = sqlite3.Row
            rows = [dict(r) for r in conn.execute(query).fetchall()]
        finally:
            conn.close()
        return _format_sql_rows(src, rows)
    except Exception:
        return [(name, "unreachable", "dim")] if src.get("show_when_offline", False) else []


def _poll_ssh_sqlite(src: dict[str, Any]) -> list[tuple[str, str, str]]:
    host = str(src.get("host") or "").strip()
    db_path = str(src.get("db_path") or "").strip()
    query = str(src.get("query") or "").strip()
    name = str(src.get("name") or host or "Remote Queue")
    if not host or not db_path or not query:
        return []
    py_script = (
        "import json, sqlite3\n"
        f"c = sqlite3.connect({db_path!r})\n"
        "c.row_factory = sqlite3.Row\n"
        f"rows = [dict(r) for r in c.execute({query!r}).fetchall()]\n"
        "print(json.dumps(rows))\n"
    )
    try:
        proc = subprocess.run(
            ["ssh", "-o", "BatchMode=yes", "-o", "ConnectTimeout=2", host, "python3 -"],
            input=py_script,
            capture_output=True,
            text=True,
            timeout=5,
            creationflags=CREATE_NO_WINDOW,
        )
        if proc.returncode != 0 or not proc.stdout.strip():
            return [(name, "unreachable", "dim")] if src.get("show_when_offline", True) else []
        rows = json.loads(proc.stdout.strip())
        if isinstance(rows, list):
            return _format_sql_rows(src, rows)
    except Exception:
        if src.get("show_when_offline", True):
            return [(name, "offline", "dim")]
    return []


def _poll_command(src: dict[str, Any]) -> list[tuple[str, str, str]]:
    cmd = src.get("command")
    name = str(src.get("name") or "Command")
    color = _color_key(src.get("color"), "blue")
    if not cmd:
        return []
    try:
        proc = subprocess.run(
            cmd if isinstance(cmd, list) else str(cmd),
            shell=not isinstance(cmd, list),
            capture_output=True,
            text=True,
            timeout=float(src.get("timeout_s", 4.0)),
            creationflags=CREATE_NO_WINDOW,
        )
        out = proc.stdout.strip()
        if not out:
            return []
        if out.startswith("["):
            parsed = json.loads(out)
            if isinstance(parsed, list):
                rows: list[tuple[str, str, str]] = []
                for item in parsed[:8]:
                    if isinstance(item, dict):
                        rows.append((
                            str(item.get("name") or name)[:24],
                            str(item.get("status") or "")[:32],
                            _color_key(item.get("color"), color),
                        ))
                return rows
        return [(name, line.strip()[:32], color) for line in out.splitlines()[:6] if line.strip()]
    except Exception:
        return [(name, "error", "dim")] if src.get("show_when_offline", False) else []


def _poll_source(src: dict[str, Any]) -> list[tuple[str, str, str]]:
    stype = str(src.get("type") or "").lower().strip()
    if stype == "http_json":
        return _poll_http_json(src)
    if stype == "http_health":
        return _poll_http_health(src)
    if stype == "local_sqlite":
        return _poll_local_sqlite(src)
    if stype == "ssh_sqlite":
        return _poll_ssh_sqlite(src)
    if stype == "command":
        return _poll_command(src)
    return []


# --- Main UI ---


class GpuOverlay:
    def __init__(self, config_path: str | None = None, no_tray: bool = False) -> None:
        self._explicit_config_path = config_path
        self._no_tray = no_tray
        self._cfg, self._cfg_path = _load_config(config_path)
        self._gpu_label = self._cfg["gpu_label"] or _detect_gpu_label()
        self._source_cache: dict[int, tuple[float, list[tuple[str, str, str]]]] = {}

        self.root = tk.Tk()
        self.root.title(f"{self._gpu_label} Status")
        self.root.overrideredirect(True)
        self.root.attributes("-topmost", True)
        self.root.configure(bg=COLORS["bg"])
        self.alpha = 0.90
        self.root.attributes("-alpha", self.alpha)

        fams = {f.lower(): f for f in tkfont.families(self.root)}
        self._font_ui = fams.get("inter") or fams.get("segoe ui variable text") or fams.get("segoe ui") or "Segoe UI"
        self._font_ui_sb = fams.get("inter semibold") or fams.get("segoe ui variable text semibold") or fams.get("segoe ui semibold") or self._font_ui
        self._font_display = fams.get("inter") or fams.get("segoe ui variable display semibold") or self._font_ui_sb
        self._font_mono = fams.get("cascadia mono") or fams.get("consolas") or "Consolas"
        self._font_mono_sb = fams.get("cascadia mono semibold") or self._font_mono

        self._drag_x = 0
        self._drag_y = 0
        self._stop = threading.Event()
        self._lock = threading.Lock()
        self._paused = False
        self._suspended_pids: list[int] = []
        self._expanded = False
        self._visible = True
        self._last_tip = ""

        # Track last rendered values so we never trigger redundant repaints (zero flicker)
        self._last_title = ""
        self._last_color = ""
        self._last_queue: list[tuple[str, str, str]] = []
        self._queue_widgets: list[tuple[tk.Frame, tk.Label, tk.Label, tk.Label, tk.Label, tk.Label]] = []
        self._queue_order: list[str] = _load_queue_order()
        self._drag_row_idx: int | None = None

        self._latest: dict[str, Any] = {
            "vram_used_gb": 0.0,
            "vram_total_gb": 0.0,
            "util": 0,
            "watts": 0,
            "igpu_util": None,
            "igpu_meta": "",
            "label": f"{self._gpu_label} Idle",
            "kind": "idle",
            "detail": "starting...",
            "queue_rows": [],
        }

        self._outer = tk.Frame(self.root, bg=COLORS["bg"], padx=18, pady=14)
        self._outer.pack(fill="both", expand=True)

        header = tk.Frame(self._outer, bg=COLORS["bg"])
        header.pack(fill="x")

        self.dot = tk.Canvas(header, width=18, height=18, bg=COLORS["bg"], highlightthickness=0)
        self.dot.pack(side="left", padx=(0, 10))
        self.glow_id = self.dot.create_oval(1, 1, 17, 17, fill="", outline=COLORS["idle"], width=1.5)
        self.dot_id = self.dot.create_oval(5, 5, 13, 13, fill=COLORS["idle"], outline="")

        self.title_lbl = tk.Label(
            header, text=f"{self._gpu_label} Idle", fg=COLORS["text"], bg=COLORS["bg"],
            font=(self._font_display, 12, "bold"),
        )
        self.title_lbl.pack(side="left")

        self.expand_btn = _PillButton(
            header, text="__chev_down__", command=self._toggle_expand,
            width=30, height=26,
        )
        self.expand_btn.pack(side="right", padx=(6, 0))

        self.hide_btn = _PillButton(
            header, text="__min__", command=lambda _e: self._quit() if self._no_tray else self._hide_to_tray(),
            width=30, height=26,
        )
        self.hide_btn.pack(side="right", padx=(6, 0))

        self.pause_btn = _PillButton(
            header, text="__pause__", command=self._toggle_pause,
            width=32, height=26, fg=COLORS["text"],
        )
        self.pause_btn.pack(side="right", padx=(18, 0))

        # Subtle Win11 flyout divider between header and meters
        self._header_sep = tk.Frame(self._outer, bg=COLORS["sep"], height=1)
        self._header_sep.pack(fill="x", pady=(11, 10))

        # Meter rows with smooth rounded capsule bars
        self._bar_w = 148
        self._bar_h = 8
        self._gpu_rows = tk.Frame(self._outer, bg=COLORS["bg"])
        self._gpu_rows.pack(fill="x")

        dgpu_row = tk.Frame(self._gpu_rows, bg=COLORS["bg"])
        dgpu_row.pack(fill="x", pady=(0, 7))
        tk.Label(dgpu_row, text="dGPU", fg=COLORS["dim"], bg=COLORS["bg"], font=(self._font_ui_sb, 9), width=5, anchor="w").pack(side="left")
        self.dgpu_pct_lbl = tk.Label(dgpu_row, text="  0%", fg=COLORS["text"], bg=COLORS["bg"], font=(self._font_mono_sb, 9), width=4, anchor="e")
        self.dgpu_pct_lbl.pack(side="left", padx=(2, 10))
        self.dgpu_bar = tk.Canvas(dgpu_row, width=self._bar_w, height=self._bar_h, bg=COLORS["bg"], highlightthickness=0)
        self.dgpu_bar.pack(side="left", padx=(0, 12))
        self.dgpu_bar.create_line(4, 4, self._bar_w - 4, 4, fill=COLORS["track"], width=self._bar_h, capstyle="round")
        self.dgpu_fill = self.dgpu_bar.create_line(4, 4, 4, 4, fill=COLORS["idle"], width=self._bar_h, capstyle="round", state="hidden")
        self.dgpu_meta_lbl = tk.Label(dgpu_row, text="--/--G · --W", fg=COLORS["muted"], bg=COLORS["bg"], font=(self._font_mono, 9), anchor="w")
        self.dgpu_meta_lbl.pack(side="left")

        igpu_row = tk.Frame(self._gpu_rows, bg=COLORS["bg"])
        igpu_row.pack(fill="x")
        tk.Label(igpu_row, text="iGPU", fg=COLORS["dim"], bg=COLORS["bg"], font=(self._font_ui_sb, 9), width=5, anchor="w").pack(side="left")
        self.igpu_pct_lbl = tk.Label(igpu_row, text=" --%", fg=COLORS["text"], bg=COLORS["bg"], font=(self._font_mono_sb, 9), width=4, anchor="e")
        self.igpu_pct_lbl.pack(side="left", padx=(2, 10))
        self.igpu_bar = tk.Canvas(igpu_row, width=self._bar_w, height=self._bar_h, bg=COLORS["bg"], highlightthickness=0)
        self.igpu_bar.pack(side="left", padx=(0, 12))
        self.igpu_bar.create_line(4, 4, self._bar_w - 4, 4, fill=COLORS["track"], width=self._bar_h, capstyle="round")
        self.igpu_fill = self.igpu_bar.create_line(4, 4, 4, 4, fill=COLORS["blue"], width=self._bar_h, capstyle="round", state="hidden")
        self.igpu_meta_lbl = tk.Label(igpu_row, text="Radeon", fg=COLORS["dim"], bg=COLORS["bg"], font=(self._font_mono, 9), anchor="w")
        self.igpu_meta_lbl.pack(side="left")

        self._last_dgpu_pct = -1
        self._last_igpu_pct = -2
        self._last_dgpu_meta = ""
        self._last_igpu_meta = ""

        # Drawer
        self.drawer = tk.Frame(self._outer, bg=COLORS["bg"])
        self.sep = tk.Frame(self.drawer, bg=COLORS["sep"], height=1)
        self.sep.pack(fill="x", pady=(12, 9))

        self.queue_header = tk.Label(
            self.drawer, text="PENDING QUEUE", fg=COLORS["dim"], bg=COLORS["bg"],
            font=(self._font_ui_sb, 9),
        )
        self.queue_header.pack(anchor="w", pady=(0, 5))

        self.queue_body = tk.Frame(self.drawer, bg=COLORS["bg"])
        self.queue_body.pack(fill="x")

        # Right-click menu
        self.menu = tk.Menu(self.root, tearoff=0, bg=COLORS["surface"], fg=COLORS["text"], activebackground=COLORS["surface_hover"], activeforeground=COLORS["text"], relief="flat", bd=1)
        self.menu.add_command(
            label="Hide to Tray" if self._no_tray else "Minimize to Tray",
            command=self._quit if self._no_tray else self._hide_to_tray,
        )
        self.menu.add_separator()
        self.menu.add_command(label="Glass Clear (65%)", command=lambda: self._set_opacity(0.65))
        self.menu.add_command(label="Glass Frosted (84%)", command=lambda: self._set_opacity(0.84))
        self.menu.add_command(label="Glass Solid (94%)", command=lambda: self._set_opacity(0.94))
        self.menu.add_separator()
        self.menu.add_command(label="Toggle Queue Drawer", command=lambda: self._toggle_expand(None))
        self.menu.add_command(label="Reload Config", command=self._reload_config)
        self.menu.add_command(label="Open Config Folder", command=self._open_config_dir)
        self.menu.add_command(label="Reset Position (Top-Right)", command=self._place_default)
        self.menu.add_separator()
        self.menu.add_command(label="Quit", command=self._quit)

        for w in (self.root, self._outer, header, self._header_sep, self.dot, self.title_lbl, self._gpu_rows, dgpu_row, igpu_row, self.dgpu_meta_lbl, self.igpu_meta_lbl):
            w.bind("<ButtonPress-1>", self._start_drag)
            w.bind("<B1-Motion>", self._do_drag)
            w.bind("<ButtonRelease-1>", self._end_drag)
            w.bind("<Button-3>", self._show_menu)

        self.root.update_idletasks()
        sx, sy = _load_pos()
        if sx is not None and sy is not None:
            self.root.geometry(f"+{sx}+{sy}")
        else:
            self._place_default()

        self.root.after(40, lambda: _apply_win11_glass_frame(self.root))

        self._tray: _TrayIcon | None = None
        if not self._no_tray:
            self._tray = _TrayIcon(
                title=f"{self._gpu_label} Status",
                on_toggle_visible=lambda: self.root.after(0, self._toggle_visible),
                on_toggle_pause=lambda: self.root.after(0, lambda: self._toggle_pause(None)),
                on_reload_config=lambda: self.root.after(0, self._reload_config),
                on_open_config_dir=lambda: self.root.after(0, self._open_config_dir),
                on_quit=lambda: self.root.after(0, self._quit),
                is_visible=lambda: self._visible,
                is_paused=lambda: self._paused,
            )

        self._worker = threading.Thread(target=self._poll_loop, daemon=True)
        self._worker.start()
        self.root.after(250, self._refresh_ui)

    def _reload_config(self) -> None:
        cfg, path = _load_config(self._explicit_config_path)
        with self._lock:
            self._cfg = cfg
            self._cfg_path = path
            self._gpu_label = cfg["gpu_label"] or _detect_gpu_label()
            self._source_cache.clear()
        self._last_title = ""
        self._last_queue = []

    def _open_config_dir(self) -> None:
        target = (self._cfg_path.parent if self._cfg_path else _default_config_dir())
        try:
            target.mkdir(parents=True, exist_ok=True)
            os.startfile(str(target))
        except Exception:
            pass

    def _hide_to_tray(self) -> None:
        self._visible = False
        self.root.withdraw()

    def _show_from_tray(self) -> None:
        self._visible = True
        self.root.deiconify()
        self.root.attributes("-topmost", True)
        self.root.after(30, lambda: _apply_win11_glass_frame(self.root))

    def _toggle_visible(self) -> None:
        if self._visible:
            self._hide_to_tray()
        else:
            self._show_from_tray()

    def _set_opacity(self, alpha: float) -> None:
        self.alpha = alpha
        self.root.attributes("-alpha", alpha)

    def _toggle_expand(self, _event: tk.Event | None) -> None:
        self._expanded = not self._expanded
        if self._expanded:
            self.drawer.pack(fill="x")
            self.expand_btn.set_style(text="__chev_up__", fg=COLORS["text"])
            self._last_queue = []
            self._sync_queue_widgets(self._latest["queue_rows"])
        else:
            self.drawer.pack_forget()
            self.expand_btn.set_style(text="__chev_down__", fg=COLORS["muted"])

    def _toggle_pause(self, _event: tk.Event | None) -> None:
        with self._lock:
            cfg = self._cfg
        if not self._paused:
            apps = _parse_compute_apps()
            match_list = cfg["pause_match"]
            excludes = cfg["pause_exclude"]
            if match_list:
                targets = [pid for pid, name, _mem in apps if any(k in name.lower() for k in match_list)]
            else:
                targets = [pid for pid, name, _mem in apps if not any(ex in name.lower() for ex in excludes)]
            self._suspended_pids = [pid for pid in targets if _set_process_suspended(pid, True)]
            self._paused = True
            _write_pause_flags(cfg["pause_flag_files"], True)
            self.pause_btn.set_style(text="__play__", bg=COLORS["btn_pause"], hover_bg="#4a2632", border=COLORS["btn_pause_border"], fg=COLORS["paused"])
        else:
            for pid in self._suspended_pids:
                _set_process_suspended(pid, False)
            self._suspended_pids = []
            self._paused = False
            _write_pause_flags(cfg["pause_flag_files"], False)
            self.pause_btn.set_style(text="__pause__", bg=COLORS["btn"], hover_bg=COLORS["btn_hover"], border=COLORS["border"], fg=COLORS["text"])
        self._last_title = ""
        self._refresh_ui()

    def _place_default(self) -> None:
        self.root.update_idletasks()
        sw = self.root.winfo_screenwidth()
        ww = max(390, self.root.winfo_width())
        x = max(20, sw - ww - 36)
        y = 32
        self.root.geometry(f"+{x}+{y}")
        _save_pos(x, y)

    def _start_drag(self, event: tk.Event) -> None:
        self._drag_x = event.x_root - self.root.winfo_x()
        self._drag_y = event.y_root - self.root.winfo_y()

    def _do_drag(self, event: tk.Event) -> None:
        self.root.geometry(f"+{event.x_root - self._drag_x}+{event.y_root - self._drag_y}")

    def _end_drag(self, _event: tk.Event) -> None:
        _save_pos(self.root.winfo_x(), self.root.winfo_y())

    def _show_menu(self, event: tk.Event) -> None:
        self.menu.tk_popup(event.x_root, event.y_root)

    def _poll_loop(self) -> None:
        last_igpu = 0.0
        igpu_luid, igpu_total_gb = _find_amd_igpu_info()
        igpu_util: int | None = None
        igpu_meta = f"0.0/{igpu_total_gb:.1f}G" if igpu_total_gb > 0 else "Radeon"

        while not self._stop.is_set():
            with self._lock:
                cfg = self._cfg
                gpu_label = self._gpu_label

            now = time.monotonic()
            vram_used_gb, vram_total_gb, util, watts = 0.0, 0.0, 0, 0
            try:
                line = _run_nvidia_smi("memory.used,memory.total,utilization.gpu,power.draw")
                if line:
                    parts = [p.strip() for p in line.splitlines()[0].split(",")]
                    if len(parts) >= 4:
                        vram_used_gb = float(parts[0]) / 1024.0
                        vram_total_gb = float(parts[1]) / 1024.0
                        util = int(round(float(parts[2])))
                        watts = int(round(float(parts[3])))
            except Exception:
                pass

            if igpu_luid and now - last_igpu >= float(cfg["igpu_interval_s"]):
                val, ded_gb, _shr_gb = _sample_igpu(igpu_luid)
                if val is not None:
                    igpu_util = val
                if ded_gb is not None and igpu_total_gb > 0:
                    igpu_meta = f"{ded_gb:.1f}/{igpu_total_gb:.1f}G"
                last_igpu = now

            apps = _parse_compute_apps()
            excludes = cfg["pause_exclude"]
            non_sys_pids = [pid for pid, name, _mem in apps if not any(ex in name.lower() for ex in excludes)]
            pid_utils: dict[int, float] = {}
            if len(non_sys_pids) > 1 and (util >= 2 or vram_used_gb >= float(cfg["vram_busy_gb"])):
                pid_utils = _sample_pid_gpu_util(non_sys_pids)
            label, kind = _classify_workload(apps, gpu_label, vram_used_gb, util, cfg, pid_utils=pid_utils)

            # Drawer rows: ONLY pending/active items from configured sources (not raw GPU PIDs)
            queue_rows: list[tuple[str, str, str]] = []
            for idx, src in enumerate(cfg["sources"]):
                interval = max(1.0, float(src.get("interval_s", 5.0)))
                cached = self._source_cache.get(idx)
                if cached is None or now - cached[0] >= interval:
                    rows = _poll_source(src)
                    self._source_cache[idx] = (now, rows)
                else:
                    rows = cached[1]
                queue_rows.extend(rows)

            if not queue_rows:
                queue_rows.append(("Queue empty", "nothing waiting", "idle"))

            detail = f"{vram_used_gb:.1f}/{vram_total_gb:.0f}G · {watts}W" if vram_total_gb > 0 else "no NVIDIA dGPU"
            with self._lock:
                self._latest = {
                    "vram_used_gb": vram_used_gb,
                    "vram_total_gb": vram_total_gb,
                    "util": util,
                    "watts": watts,
                    "igpu_util": igpu_util,
                    "igpu_meta": igpu_meta,
                    "label": label,
                    "kind": kind,
                    "detail": detail,
                    "queue_rows": queue_rows,
                }
            self._stop.wait(float(cfg["poll_interval_s"]))

    def _sort_queue_rows(self, rows: list[tuple[str, str, str]]) -> list[tuple[str, str, str]]:
        if not rows or (len(rows) == 1 and rows[0][0] == "Queue empty"):
            return rows
        rank = {key: i for i, key in enumerate(self._queue_order)}
        return sorted(rows, key=lambda r: (0, rank[r[0]]) if r[0] in rank else (1, 0))

    def _move_queue_item(self, idx: int, target_idx: int) -> None:
        rows = list(self._last_queue)
        if not rows or (len(rows) == 1 and rows[0][0] == "Queue empty"):
            return
        if idx < 0 or idx >= len(rows) or target_idx < 0 or target_idx >= len(rows) or idx == target_idx:
            return
        item = rows.pop(idx)
        rows.insert(target_idx, item)
        self._queue_order = [r[0] for r in rows]
        _save_queue_order(self._queue_order)
        self._sync_queue_widgets(rows, already_sorted=True)

    def _start_row_drag(self, idx: int) -> None:
        if len(self._last_queue) > 1:
            self._drag_row_idx = idx

    def _do_row_drag(self, event: tk.Event) -> None:
        if self._drag_row_idx is None or len(self._queue_widgets) <= 1:
            return
        y_root = event.y_root
        target = self._drag_row_idx
        for i, (frame, *_rest) in enumerate(self._queue_widgets):
            fy = frame.winfo_rooty()
            fh = max(1, frame.winfo_height())
            if fy <= y_root <= fy + fh:
                target = i
                break
        if target != self._drag_row_idx:
            old = self._drag_row_idx
            self._drag_row_idx = target
            self._move_queue_item(old, target)

    def _end_row_drag(self, _event: tk.Event) -> None:
        self._drag_row_idx = None

    def _sync_queue_widgets(self, rows: list[tuple[str, str, str]], already_sorted: bool = False) -> None:
        ordered = rows if already_sorted else self._sort_queue_rows(rows)
        if ordered == self._last_queue:
            return
        self._last_queue = list(ordered)
        is_empty = len(ordered) == 1 and ordered[0][0] == "Queue empty"
        show_controls = (not is_empty) and len(ordered) > 1

        while len(self._queue_widgets) > len(ordered):
            frame, *_rest = self._queue_widgets.pop()
            frame.destroy()
        while len(self._queue_widgets) < len(ordered):
            idx = len(self._queue_widgets)
            frame = tk.Frame(self.queue_body, bg=COLORS["bg"])
            frame.pack(fill="x", pady=2)
            dot_lbl = tk.Label(frame, text="●", fg=COLORS["idle"], bg=COLORS["bg"], font=(self._font_ui, 9))
            dot_lbl.pack(side="left", padx=(0, 8))
            name_lbl = tk.Label(frame, text="", fg=COLORS["text"], bg=COLORS["bg"], font=(self._font_ui_sb, 10))
            name_lbl.pack(side="left")
            down_btn = tk.Label(frame, text="↓", fg=COLORS["dim"], bg=COLORS["btn"], font=(self._font_ui, 9), padx=5, pady=1, cursor="hand2")
            up_btn = tk.Label(frame, text="↑", fg=COLORS["dim"], bg=COLORS["btn"], font=(self._font_ui, 9), padx=5, pady=1, cursor="hand2")
            status_lbl = tk.Label(frame, text="", fg=COLORS["muted"], bg=COLORS["bg"], font=(self._font_mono, 9))
            status_lbl.pack(side="right", padx=(16, 0))

            for drag_w in (frame, dot_lbl, name_lbl, status_lbl):
                drag_w.bind("<ButtonPress-1>", lambda _e, i=idx: self._start_row_drag(i))
                drag_w.bind("<B1-Motion>", self._do_row_drag)
                drag_w.bind("<ButtonRelease-1>", self._end_row_drag)
            up_btn.bind("<Button-1>", lambda _e, i=idx: self._move_queue_item(i, i - 1))
            down_btn.bind("<Button-1>", lambda _e, i=idx: self._move_queue_item(i, i + 1))

            self._queue_widgets.append((frame, dot_lbl, name_lbl, status_lbl, up_btn, down_btn))

        for i, ((_frame, dot_lbl, name_lbl, status_lbl, up_btn, down_btn), (name, status, kind)) in enumerate(zip(self._queue_widgets, ordered)):
            dot_col = COLORS.get(kind, COLORS["dim"])
            dot_lbl.config(fg=dot_col)
            name_lbl.config(text=name, cursor="fleur" if show_controls else "arrow")
            dot_lbl.config(cursor="fleur" if show_controls else "arrow")
            status_lbl.config(text=status)
            if show_controls:
                up_btn.config(fg=COLORS["muted"] if i > 0 else "#394154")
                down_btn.config(fg=COLORS["muted"] if i < len(ordered) - 1 else "#394154")
                down_btn.pack(side="right", padx=(3, 0), before=status_lbl)
                up_btn.pack(side="right", padx=(8, 0), before=status_lbl)
            else:
                up_btn.pack_forget()
                down_btn.pack_forget()

    def _refresh_ui(self) -> None:
        with self._lock:
            sample = dict(self._latest)
        if self._paused:
            color = COLORS["paused"]
            title = f"Paused · {sample['label']}"
        else:
            color = COLORS.get(sample["kind"], COLORS["idle"])
            title = sample["label"]

        if color != self._last_color:
            self._last_color = color
            self.dot.itemconfig(self.dot_id, fill=color)
            self.dot.itemconfig(self.glow_id, outline=color)
        if title != self._last_title:
            self._last_title = title
            self.title_lbl.config(text=title)

        dgpu_pct = int(sample.get("util", 0))
        if dgpu_pct != self._last_dgpu_pct:
            self._last_dgpu_pct = dgpu_pct
            bar_col = COLORS["paused"] if self._paused else (COLORS["amber"] if dgpu_pct >= 85 else (COLORS["blue"] if dgpu_pct >= 40 else COLORS["idle"]))
            pct_fg = COLORS["paused"] if self._paused else (COLORS["amber"] if dgpu_pct >= 85 else COLORS["text"])
            self.dgpu_pct_lbl.config(text=f"{dgpu_pct:3d}%", fg=pct_fg)
            if dgpu_pct <= 0:
                self.dgpu_bar.itemconfig(self.dgpu_fill, state="hidden")
            else:
                end_x = 4 + (self._bar_w - 8) * max(0, min(100, dgpu_pct)) / 100.0
                self.dgpu_bar.coords(self.dgpu_fill, 4, 4, end_x, 4)
                self.dgpu_bar.itemconfig(self.dgpu_fill, fill=bar_col, state="normal")

        if sample["detail"] != self._last_dgpu_meta:
            self._last_dgpu_meta = sample["detail"]
            self.dgpu_meta_lbl.config(text=sample["detail"])

        igpu_pct = sample.get("igpu_util")
        igpu_key = -1 if igpu_pct is None else int(igpu_pct)
        if igpu_key != self._last_igpu_pct:
            self._last_igpu_pct = igpu_key
            if igpu_pct is None or igpu_pct <= 0:
                self.igpu_pct_lbl.config(text=" --%" if igpu_pct is None else "  0%")
                self.igpu_bar.itemconfig(self.igpu_fill, state="hidden")
            else:
                icol = COLORS["amber"] if igpu_pct >= 85 else (COLORS["blue"] if igpu_pct >= 40 else COLORS["idle"])
                self.igpu_pct_lbl.config(text=f"{igpu_pct:3d}%")
                end_x = 4 + (self._bar_w - 8) * max(0, min(100, igpu_pct)) / 100.0
                self.igpu_bar.coords(self.igpu_fill, 4, 4, end_x, 4)
                self.igpu_bar.itemconfig(self.igpu_fill, fill=icol, state="normal")

        igpu_meta = str(sample.get("igpu_meta") or "")
        if igpu_meta and igpu_meta != self._last_igpu_meta:
            self._last_igpu_meta = igpu_meta
            self.igpu_meta_lbl.config(text=igpu_meta)

        if self._expanded:
            self._sync_queue_widgets(sample["queue_rows"])

        tip = f"{title} · dGPU {dgpu_pct}% · iGPU {'--' if igpu_pct is None else f'{igpu_pct}%'}"
        if tip != self._last_tip:
            self._last_tip = tip
            if self._tray is not None:
                self._tray.set_tooltip(tip)

        if not self._stop.is_set():
            self.root.after(1000, self._refresh_ui)

    def _quit(self) -> None:
        if self._paused:
            for pid in self._suspended_pids:
                _set_process_suspended(pid, False)
            with self._lock:
                _write_pause_flags(self._cfg["pause_flag_files"], False)
        self._stop.set()
        if self._tray is not None:
            self._tray.stop()
        self.root.destroy()

    def run(self) -> None:
        self.root.mainloop()


def main() -> int:
    parser = argparse.ArgumentParser(description="dGPU2iGPU standalone GPU status overlay")
    parser.add_argument("--config", help="Path to optional sources.json configuration file")
    parser.add_argument("--no-tray", action="store_true", help="Do not create a separate system tray icon")
    args = parser.parse_args()

    mutex = _acquire_single_instance_mutex()
    if mutex is None:
        return 0
    try:
        GpuOverlay(config_path=args.config, no_tray=args.no_tray).run()
    finally:
        try:
            ctypes.windll.kernel32.CloseHandle(mutex)
        except Exception:
            pass
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
