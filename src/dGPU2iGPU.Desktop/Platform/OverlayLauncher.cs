using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using dGPU2iGPU.Core;

namespace dGPU2iGPU.Desktop.Platform;

/// <summary>
/// Manages the optional standalone GPU status overlay (overlay/gpu-overlay.pyw):
/// single-instance check, detached launch, stop, and opening sources.json.
/// </summary>
public static class OverlayLauncher
{
    private const string MutexName = @"Local\dGPU2iGPU_GpuOverlay_SingleInstance";
    private const uint MutexSynchronize = 0x00100000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenMutexW(uint dwDesiredAccess, bool bInheritHandle, string lpName);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr hObject);

    public static string GetSourcesConfigPath() =>
        Path.Combine(ConfigStore.DefaultDirectory(), "sources.json");

    public static string? ResolveScriptPath(AppConfig config)
    {
        if (!string.IsNullOrWhiteSpace(config.GpuOverlayScriptPath))
        {
            var custom = Environment.ExpandEnvironmentVariables(config.GpuOverlayScriptPath.Trim());
            if (File.Exists(custom))
            {
                return custom;
            }
        }

        // Check next to executable and walk up parent folders (works for publish/ and dev runs).
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && dir is not null; i++)
        {
            var candidate = Path.Combine(dir.FullName, "overlay", "gpu-overlay.pyw");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        return null;
    }

    public static bool IsOverlayRunning()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        return IsWindowsMutexPresent();
    }

    [SupportedOSPlatform("windows")]
    private static bool IsWindowsMutexPresent()
    {
        var handle = OpenMutexW(MutexSynchronize, false, MutexName);
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        CloseHandle(handle);
        return true;
    }

    public static bool StartOverlay(AppConfig config, ISwitchLog? log = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        if (IsOverlayRunning())
        {
            log?.Info("GPU overlay is already running.");
            return true;
        }

        var script = ResolveScriptPath(config);
        if (string.IsNullOrWhiteSpace(script))
        {
            log?.Warn("Could not find overlay/gpu-overlay.pyw.");
            return false;
        }

        var scriptDir = Path.GetDirectoryName(script) ?? AppContext.BaseDirectory;
        var sourcesPath = GetSourcesConfigPath();
        var args = File.Exists(sourcesPath)
            ? $"\"{script}\" --no-tray --config \"{sourcesPath}\""
            : $"\"{script}\" --no-tray";

        try
        {
            var pythonw = FindPythonW();
            var psi = new ProcessStartInfo(pythonw, args)
            {
                WorkingDirectory = scriptDir,
                UseShellExecute = true,
            };
            Process.Start(psi);
            log?.Info($"Started GPU overlay: {script}");
            return true;
        }
        catch (Exception ex)
        {
            log?.Error("Failed to start GPU overlay.", ex);
            return false;
        }
    }

    public static void StopOverlay(ISwitchLog? log = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            const string psCmd =
                "Get-CimInstance Win32_Process -Filter \"Name='pythonw.exe' OR Name='python.exe'\" | " +
                "Where-Object { $_.CommandLine -like '*gpu-overlay*' } | " +
                "ForEach-Object { Stop-Process -Id $_.ProcessId -Force }";
            using var proc = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -Command \"{psCmd}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            proc?.WaitForExit(3000);
            log?.Info("Stopped GPU overlay.");
        }
        catch (Exception ex)
        {
            log?.Error("Failed to stop GPU overlay.", ex);
        }
    }

    public static void OpenSourcesConfig(AppConfig config, ISwitchLog? log = null)
    {
        try
        {
            var path = GetSourcesConfigPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (!File.Exists(path))
            {
                var script = ResolveScriptPath(config);
                var example = script is not null
                    ? Path.Combine(Path.GetDirectoryName(script)!, "sources.example.json")
                    : null;
                if (example is not null && File.Exists(example))
                {
                    File.Copy(example, path, overwrite: false);
                }
                else
                {
                    File.WriteAllText(path, DefaultSourcesTemplate);
                }
            }

            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            log?.Error("Failed to open overlay sources.json.", ex);
        }
    }

    private const string DefaultSourcesTemplate = """
        {
          "gpu_label": "",
          "poll_interval_s": 2.0,
          "igpu_interval_s": 4.0,
          "vram_busy_gb": 1.5,
          "util_busy_pct": 10,
          "pause_flag_files": [
            "~/.local/state/gpu-pause.flag"
          ],
          "pause_match": [],
          "workloads": [
            { "match": "comfyui", "label": "ComfyUI", "color": "amber" },
            { "match": "llama-server", "label": "LLM", "color": "blue" },
            { "match": "ollama", "label": "Ollama", "color": "blue" },
            { "match": "blender", "label": "Blender", "color": "amber" },
            { "match": "ffmpeg", "label": "FFmpeg", "color": "purple" }
          ],
          "sources": [
            {
              "type": "http_json",
              "mode": "comfyui_queue",
              "name": "ComfyUI",
              "url": "http://127.0.0.1:8188/queue",
              "interval_s": 3.0,
              "color": "amber",
              "enabled": false
            },
            {
              "type": "http_health",
              "name": "Remote LLM",
              "url": "http://192.168.1.100:8081/health",
              "interval_s": 6.0,
              "enabled": false
            }
          ]
        }
        """;

    private static string FindPythonW() => "pythonw.exe";
}
