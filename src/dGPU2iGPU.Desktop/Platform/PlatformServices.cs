using System.Diagnostics;
using System.Runtime.InteropServices;
using dGPU2iGPU.Core;
using dGPU2iGPU.Core.Backends;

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

    public static bool IsStartupEnabled()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var proc = Process.Start(new ProcessStartInfo("reg",
                    @"query HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v dGPU2iGPU")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                });
                proc?.WaitForExit(2000);
                return proc?.ExitCode == 0;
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

    public static void SetStartup(bool enable)
    {
        try
        {
            var exe = Environment.ProcessPath ?? string.Empty;
            if (string.IsNullOrWhiteSpace(exe)) return;

            if (OperatingSystem.IsWindows())
            {
                var args = enable
                    ? $@"add HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v dGPU2iGPU /t REG_SZ /d ""\""{exe}\"""" /f"
                    : @"delete HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v dGPU2iGPU /f";
                using var proc = Process.Start(new ProcessStartInfo("reg", args)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                });
                proc?.WaitForExit(2000);
            }
            else if (OperatingSystem.IsLinux())
            {
                var path = GetLinuxAutostartPath();
                if (enable)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path,
                        "[Desktop Entry]\nType=Application\nName=dGPU2iGPU\nExec=\"" + exe + "\"\nX-GNOME-Autostart-enabled=true\n");
                }
                else if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }
        catch { }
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

    private static GpuMode? DetectLinuxGpu()
    {
        try
        {
            var sawD = false;
            var sawI = false;
            foreach (var dir in Directory.EnumerateDirectories("/sys/class/drm", "card*-*"))
            {
                var statusPath = Path.Combine(dir, "status");
                var enabledPath = Path.Combine(dir, "enabled");
                if (!File.Exists(statusPath) || !File.Exists(enabledPath)) continue;
                if (File.ReadAllText(statusPath).Trim() != "connected") continue;
                if (File.ReadAllText(enabledPath).Trim() != "enabled") continue;

                var vendorPath = Path.Combine(dir, "device", "vendor");
                if (!File.Exists(vendorPath)) continue;
                var vendor = File.ReadAllText(vendorPath).Trim().ToLowerInvariant();
                if (vendor == "0x10de") sawD = true;
                else if (vendor is "0x1002" or "0x8086") sawI = true;
            }

            if (sawD && !sawI) return GpuMode.DGpu;
            if (sawI && !sawD) return GpuMode.IGpu;
            return sawD ? GpuMode.DGpu : null;
        }
        catch
        {
            return null;
        }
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
        public Task SwitchAsync(GpuMode mode, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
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
