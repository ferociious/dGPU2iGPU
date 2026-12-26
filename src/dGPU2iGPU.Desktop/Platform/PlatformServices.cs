using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using dGPU2iGPU.Core;
using dGPU2iGPU.Core.Backends;
using Microsoft.Win32;

namespace dGPU2iGPU.Desktop.Platform;

/// <summary>
/// Cross-platform OS adapters for Windows and Linux (topology, DDC/CI, TV backends,
/// live GPU detection, and OS autostart).
/// </summary>
public static class PlatformServices
{
    public static ITopologyBackend CreateTopologyBackend() =>
        OperatingSystem.IsWindows()
            ? new WindowsDisplaySwitchBackend()
            : new LinuxDisplayTopologyBackend();

    public static IMonitorInputBackend CreateInputBackend(AppConfig config, string configPath, ISwitchLog log)
    {
        var backend = (config.InputBackend ?? "ddc").ToLowerInvariant();
        if (backend == "lg-ssap" && config.LgTv is not null)
        {
            return new LgSsapMonitorInputBackend(config.LgTv, onClientKeyIssued: key =>
            {
                config.LgTv.ClientKey = key;
                try { ConfigStore.Save(config, configPath); } catch { }
            });
        }

        if (backend == "samsung-tizen" && config.SamsungTv is not null)
        {
            return new SamsungTizenMonitorInputBackend(config.SamsungTv, onTokenIssued: tok =>
            {
                config.SamsungTv.Token = tok;
                try { ConfigStore.Save(config, configPath); } catch { }
            });
        }

        if (backend == "sony-bravia" && config.SonyBravia is not null)
        {
            return new SonyBraviaMonitorInputBackend(config.SonyBravia);
        }

        return OperatingSystem.IsWindows()
            ? new WindowsDxva2InputBackend()
            : new LinuxDdcUtilInputBackend();
    }

    public static GpuMode? DetectActiveGpu()
    {
        if (OperatingSystem.IsWindows())
        {
            return DetectWindowsGpu();
        }

        if (OperatingSystem.IsLinux())
        {
            return DetectLinuxGpu();
        }

        return null;
    }

    private const string WindowsRunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string WindowsStartupApprovedSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string StartupValueName = "dGPU2iGPU";

    public static bool IsStartupEnabled()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return IsWindowsStartupEnabled();
            }

            if (OperatingSystem.IsLinux())
            {
                var path = GetLinuxAutostartPath();
                return File.Exists(path);
            }
        }
        catch { }

        return false;
    }

    public static void SetStartup(bool enable, ISwitchLog? log = null)
    {
        try
        {
            var exe = Environment.ProcessPath ?? string.Empty;
            if (enable && string.IsNullOrWhiteSpace(exe))
            {
                log?.Warn("Cannot enable startup: Environment.ProcessPath is empty.");
                return;
            }

            if (OperatingSystem.IsWindows())
            {
                SetWindowsStartup(enable, exe, log);
            }
            else if (OperatingSystem.IsLinux())
            {
                var path = GetLinuxAutostartPath();
                if (enable)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    var dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
                    if (string.IsNullOrWhiteSpace(dotnetRoot))
                    {
                        var homeDotnet = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet");
                        if (Directory.Exists(homeDotnet))
                        {
                            dotnetRoot = homeDotnet;
                        }
                    }

                    var execLine = !string.IsNullOrWhiteSpace(dotnetRoot)
                        ? $"env DOTNET_ROOT=\"{dotnetRoot}\" \"{exe}\""
                        : $"\"{exe}\"";

                    File.WriteAllText(path,
                        $"[Desktop Entry]\nType=Application\nName=dGPU2iGPU\nExec={execLine}\nX-GNOME-Autostart-enabled=true\n");
                    log?.Info($"Enabled Linux autostart at {path}.");
                }
                else if (File.Exists(path))
                {
                    File.Delete(path);
                    log?.Info($"Removed Linux autostart at {path}.");
                }
            }
        }
        catch (Exception ex)
        {
            log?.Error($"Failed to {(enable ? "enable" : "disable")} startup.", ex);
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool IsWindowsStartupEnabled()
    {
        using var runKey = Registry.CurrentUser.OpenSubKey(WindowsRunSubKey, writable: false);
        var command = runKey?.GetValue(StartupValueName) as string;
        if (string.IsNullOrWhiteSpace(command))
        {
            return false;
        }

        // Task Manager / Windows Settings disable Run entries via StartupApproved\Run without deleting Run.
        using var approvedKey = Registry.CurrentUser.OpenSubKey(WindowsStartupApprovedSubKey, writable: false);
        if (approvedKey?.GetValue(StartupValueName) is byte[] state && state.Length > 0)
        {
            return state[0] is 0x02 or 0x06;
        }

        return true;
    }

    [SupportedOSPlatform("windows")]
    private static void SetWindowsStartup(bool enable, string exe, ISwitchLog? log)
    {
        if (enable)
        {
            using var runKey = Registry.CurrentUser.CreateSubKey(WindowsRunSubKey, writable: true);
            runKey.SetValue(StartupValueName, $"\"{exe}\"", RegistryValueKind.String);

            using var approvedKey = Registry.CurrentUser.OpenSubKey(WindowsStartupApprovedSubKey, writable: true);
            approvedKey?.DeleteValue(StartupValueName, throwOnMissingValue: false);

            log?.Info($"Enabled Start with Windows for \"{exe}\".");
        }
        else
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(WindowsRunSubKey, writable: true);
            runKey?.DeleteValue(StartupValueName, throwOnMissingValue: false);

            using var approvedKey = Registry.CurrentUser.OpenSubKey(WindowsStartupApprovedSubKey, writable: true);
            approvedKey?.DeleteValue(StartupValueName, throwOnMissingValue: false);

            log?.Info("Disabled Start with Windows.");
        }
    }

    private static string GetLinuxAutostartPath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".config", "autostart", "dgpu2igpu.desktop");

    // --- Windows GPU Detection ---
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct DisplayDevice
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DisplayDevice lpDisplayDevice, uint dwFlags);

    private static GpuMode? DetectWindowsGpu()
    {
        var sawD = false;
        var sawI = false;
        for (uint i = 0; i < 64; i++)
        {
            var dev = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevices(null, i, ref dev, 0)) break;
            if ((dev.StateFlags & 0x1) == 0) continue;

            var id = (dev.DeviceID ?? string.Empty).ToUpperInvariant();
            var name = (dev.DeviceString ?? string.Empty).ToUpperInvariant();
            if (id.Contains("VEN_10DE") || name.Contains("NVIDIA")) sawD = true;
            else if (name.Contains("AMD RADEON(TM) GRAPHICS") || id.Contains("VEN_8086") || name.Contains("INTEL")) sawI = true;
            else if (id.Contains("VEN_1002"))
            {
                if (name.Contains("RX ") || name.Contains("PRO ")) sawD = true;
                else sawI = true;
            }
        }

        if (sawD && !sawI) return GpuMode.DGpu;
        if (sawI && !sawD) return GpuMode.IGpu;
        return sawD ? GpuMode.DGpu : null;
    }

    private static IReadOnlyList<(string Connector, GpuMode Mode, bool Enabled)> EnumerateLinuxConnectedOutputs()
    {
        var results = new List<(string Connector, GpuMode Mode, bool Enabled)>();
        try
        {
            foreach (var dir in Directory.EnumerateDirectories("/sys/class/drm", "card*-*"))
            {
                var statusPath = Path.Combine(dir, "status");
                var enabledPath = Path.Combine(dir, "enabled");
                if (!File.Exists(statusPath) || !File.Exists(enabledPath)) continue;
                if (File.ReadAllText(statusPath).Trim() != "connected") continue;

                var dirName = Path.GetFileName(dir);
                var dashIdx = dirName.IndexOf('-');
                if (dashIdx <= 0 || dashIdx >= dirName.Length - 1) continue;

                var cardName = dirName[..dashIdx];
                var connector = dirName[(dashIdx + 1)..];
                var vendorPath = Path.Combine("/sys/class/drm", cardName, "device", "vendor");
                if (!File.Exists(vendorPath)) continue;

                var vendor = File.ReadAllText(vendorPath).Trim().ToLowerInvariant();
                GpuMode? mode = vendor switch
                {
                    "0x10de" => GpuMode.DGpu,
                    "0x1002" or "0x8086" => GpuMode.IGpu,
                    _ => null,
                };
                if (mode is null) continue;

                var enabled = File.ReadAllText(enabledPath).Trim() == "enabled";
                results.Add((connector, mode.Value, enabled));
            }
        }
        catch { }

        return results;
    }

    private static GpuMode? DetectLinuxGpu()
    {
        var outputs = EnumerateLinuxConnectedOutputs();
        var sawD = outputs.Any(o => o.Enabled && o.Mode == GpuMode.DGpu);
        var sawI = outputs.Any(o => o.Enabled && o.Mode == GpuMode.IGpu);

        if (sawD && !sawI) return GpuMode.DGpu;
        if (sawI && !sawD) return GpuMode.IGpu;
        return sawD ? GpuMode.DGpu : null;
    }

    // --- Topology Backends ---
    private sealed class WindowsDisplaySwitchBackend : ITopologyBackend
    {
        public async Task SwitchAsync(GpuMode mode, CancellationToken cancellationToken = default)
        {
            var arg = mode == GpuMode.IGpu ? "/internal" : "/external";
            var exe = Path.Combine(Environment.SystemDirectory, "DisplaySwitch.exe");
            using var proc = Process.Start(new ProcessStartInfo(exe, arg)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            }) ?? throw new InvalidOperationException("Failed to start DisplaySwitch.exe.");
            await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class LinuxDisplayTopologyBackend : ITopologyBackend
    {
        private static bool IsKdeSession()
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KDE_FULL_SESSION")))
                return true;
            var desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? string.Empty;
            return desktop.Contains("KDE", StringComparison.OrdinalIgnoreCase);
        }

        public async Task SwitchAsync(GpuMode mode, CancellationToken cancellationToken = default)
        {
            var iGpuOut = Environment.GetEnvironmentVariable("DGPU2IGPU_IGPU_OUTPUT");
            var dGpuOut = Environment.GetEnvironmentVariable("DGPU2IGPU_DGPU_OUTPUT");

            if (string.IsNullOrWhiteSpace(iGpuOut) || string.IsNullOrWhiteSpace(dGpuOut))
            {
                var outputs = EnumerateLinuxConnectedOutputs();
                iGpuOut = string.IsNullOrWhiteSpace(iGpuOut)
                    ? outputs.FirstOrDefault(o => o.Mode == GpuMode.IGpu).Connector
                    : iGpuOut;
                dGpuOut = string.IsNullOrWhiteSpace(dGpuOut)
                    ? outputs.FirstOrDefault(o => o.Mode == GpuMode.DGpu).Connector
                    : dGpuOut;
            }

            if (string.IsNullOrWhiteSpace(iGpuOut) || string.IsNullOrWhiteSpace(dGpuOut))
            {
                throw new InvalidOperationException(
                    $"Could not detect both iGPU and dGPU Linux outputs (iGPU='{iGpuOut}', dGPU='{dGpuOut}').");
            }

            var enableOutput = mode == GpuMode.IGpu ? iGpuOut : dGpuOut;
            var disableOutput = mode == GpuMode.IGpu ? dGpuOut : iGpuOut;

            var useKScreen = IsKdeSession();
            var tool = useKScreen ? "kscreen-doctor" : "xrandr";
            var args = useKScreen
                ? $"output.{enableOutput}.enable output.{disableOutput}.disable"
                : $"--output {enableOutput} --auto --output {disableOutput} --off";

            using var proc = Process.Start(new ProcessStartInfo(tool, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            }) ?? throw new InvalidOperationException($"Failed to start {tool}.");

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = proc.StandardError.ReadToEndAsync(cancellationToken);
            await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            if (proc.ExitCode != 0)
            {
                var stderr = await stderrTask.ConfigureAwait(false);
                var stdout = await stdoutTask.ConfigureAwait(false);
                var msg = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
                throw new InvalidOperationException($"{tool} exited with code {proc.ExitCode}: {msg.Trim()}");
            }
        }
    }

    // --- DDC/CI Backends ---
    private sealed class WindowsDxva2InputBackend : IMonitorInputBackend
    {
        private const byte VcpInputSelect = 0x60;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PhysicalMonitor
        {
            public IntPtr hPhysicalMonitor;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szPhysicalMonitorDescription;
        }

        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, IntPtr lprcMonitor, IntPtr dwData);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint pdwNumberOfPhysicalMonitors);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint dwPhysicalMonitorArraySize, [Out] PhysicalMonitor[] pPhysicalMonitorArray);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, PhysicalMonitor[] pPhysicalMonitorArray);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool SetVCPFeature(IntPtr hMonitor, byte bVCPCode, uint dwNewValue);

        public Task SetInputAsync(DdcInput input, CancellationToken cancellationToken = default)
        {
            var sent = 0;
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hMon, _, _, _) =>
            {
                if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out var count) || count == 0) return true;
                var arr = new PhysicalMonitor[count];
                if (!GetPhysicalMonitorsFromHMONITOR(hMon, count, arr)) return true;
                try
                {
                    foreach (var pm in arr)
                    {
                        if (SetVCPFeature(pm.hPhysicalMonitor, VcpInputSelect, input.Value))
                        {
                            sent++;
                        }
                    }
                }
                finally
                {
                    DestroyPhysicalMonitors(count, arr);
                }

                return true;
            }, IntPtr.Zero);

            if (sent == 0)
            {
                throw new InvalidOperationException("No DDC/CI-capable monitor accepted the input switch command.");
            }

            return Task.CompletedTask;
        }
    }

    private sealed class LinuxDdcUtilInputBackend : IMonitorInputBackend
    {
        public async Task SetInputAsync(DdcInput input, CancellationToken cancellationToken = default)
        {
            using var proc = Process.Start(new ProcessStartInfo("ddcutil", $"setvcp 60 0x{input.Value:X2}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            }) ?? throw new InvalidOperationException("Failed to start ddcutil.");
            await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (proc.ExitCode != 0)
            {
                throw new InvalidOperationException($"ddcutil exited with code {proc.ExitCode}.");
            }
        }
    }
}
