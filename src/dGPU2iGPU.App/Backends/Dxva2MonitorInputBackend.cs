using System.Runtime.InteropServices;
using dGPU2iGPU.Core;
using dGPU2iGPU.Core.Backends;

namespace dGPU2iGPU.App.Backends;

/// <summary>
/// Selects the monitor input over DDC/CI using the Dxva2 API (VCP feature 0x60).
/// Applies to every enumerated monitor; throws when no monitor accepts the change.
/// </summary>
public sealed class Dxva2MonitorInputBackend : IMonitorInputBackend
{
    private const byte InputSelectVcpCode = 0x60;

    public Task SetInputAsync(DdcInput input, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var errors = new List<string>();
        var monitors = EnumerateMonitors();
        if (monitors.Count == 0)
        {
            throw new InvalidOperationException("No monitors found; cannot send the DDC/CI input select.");
        }

        foreach (var hMonitor in monitors)
        {
            PHYSICAL_MONITOR[] physical;
            try
            {
                physical = GetPhysicalMonitors(hMonitor);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ExternalException)
            {
                errors.Add($"Could not read physical monitors: {ex.Message}");
                continue;
            }

            try
            {
                foreach (var pm in physical)
                {
                    if (!SetVCPFeature(pm.Handle, InputSelectVcpCode, input.Value, 0))
                    {
                        errors.Add(
                            $"'{pm.Description}' rejected input 0x{input.Value:X2} " +
                            $"(Win32 error {Marshal.GetLastWin32Error()}). " +
                            "The monitor may not support DDC/CI input select.");
                    }
                }
            }
            finally
            {
                DestroyPhysicalMonitors((uint)physical.Length, physical);
            }
        }

        if (errors.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", errors));
        }

        return Task.CompletedTask;
    }

    public Task<DdcInput?> GetCurrentInputAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            foreach (var hMonitor in EnumerateMonitors())
            {
                var physical = GetPhysicalMonitors(hMonitor);
                try
                {
                    if (physical.Length > 0
                        && GetVCPFeature(physical[0].Handle, InputSelectVcpCode, out _, out var current, out _)
                        && current <= byte.MaxValue && current != 0)
                    {
                        return Task.FromResult<DdcInput?>(new DdcInput((byte)current));
                    }
                }
                finally
                {
                    DestroyPhysicalMonitors((uint)physical.Length, physical);
                }
            }
        }
        catch
        {
            // Best-effort read; null means unknown.
        }

        return Task.FromResult<DdcInput?>(null);
    }

    private static List<IntPtr> EnumerateMonitors()
    {
        var monitors = new List<IntPtr>();
        bool Callback(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data)
        {
            monitors.Add(hMonitor);
            return true;
        }

        MonitorEnumProc callback = Callback;

        if (!EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero))
        {
            throw new InvalidOperationException(
                $"EnumDisplayMonitors failed (Win32 error {Marshal.GetLastWin32Error()}).");
        }

        return monitors;
    }

    private static PHYSICAL_MONITOR[] GetPhysicalMonitors(IntPtr hMonitor)
    {
        uint count = 16;
        var array = new PHYSICAL_MONITOR[count];
        if (!GetPhysicalMonitorsFromHMONITOR(hMonitor, ref count, array))
        {
            throw new InvalidOperationException(
                $"GetPhysicalMonitorsFromHMONITOR failed (Win32 error {Marshal.GetLastWin32Error()}).");
        }

        return count == array.Length ? array : array[..(int)Math.Min(count, (uint)array.Length)];
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public IntPtr Handle;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(
        IntPtr hMonitor, ref uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool DestroyPhysicalMonitors(
        uint dwPhysicalMonitorArraySize, PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool SetVCPFeature(IntPtr hMonitor, byte bVCPCode, uint dwNewValue, uint pvct);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetVCPFeature(
        IntPtr hMonitor, byte bVCPCode, out uint pvct, out uint currentValue, out uint maximumValue);
}
