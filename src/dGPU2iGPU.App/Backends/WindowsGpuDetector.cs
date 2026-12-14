using System.Runtime.InteropServices;
using dGPU2iGPU.Core;

namespace dGPU2iGPU.App.Backends;

/// <summary>
/// Detects which GPU (iGPU vs dGPU) is currently driving the attached Windows desktop display(s)
/// using Win32 <c>EnumDisplayDevices</c>.
/// </summary>
public static class WindowsGpuDetector
{
    private const int DisplayDeviceAttachedToDesktop = 0x1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct DisplayDevice
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool EnumDisplayDevices(
        string? lpDevice, uint iDevNum, ref DisplayDevice lpDisplayDevice, uint dwFlags);

    /// <summary>
    /// Returns the detected <see cref="GpuMode"/> for attached displays, or <c>null</c> if
    /// no attached display could be classified.
    /// </summary>
    public static GpuMode? DetectActiveMode()
    {
        var sawDGpu = false;
        var sawIGpu = false;

        for (uint i = 0; i < 64; i++)
        {
            var dev = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevices(null, i, ref dev, 0))
            {
                break;
            }

            if ((dev.StateFlags & DisplayDeviceAttachedToDesktop) == 0)
            {
                continue;
            }

            var id = (dev.DeviceID ?? string.Empty).ToUpperInvariant();
            var name = (dev.DeviceString ?? string.Empty).ToUpperInvariant();

            if (id.Contains("VEN_10DE", StringComparison.Ordinal) || name.Contains("NVIDIA", StringComparison.Ordinal))
            {
                sawDGpu = true;
            }
            else if (name.Contains("AMD RADEON(TM) GRAPHICS", StringComparison.Ordinal)
                || id.Contains("VEN_8086", StringComparison.Ordinal)
                || name.Contains("INTEL", StringComparison.Ordinal))
            {
                sawIGpu = true;
            }
            else if (id.Contains("VEN_1002", StringComparison.Ordinal))
            {
                // Discrete AMD GPUs usually include RX / PRO / W / XT; integrated Ryzen Graphics is handled above.
                if (name.Contains("RX ", StringComparison.Ordinal) || name.Contains("PRO ", StringComparison.Ordinal))
                {
                    sawDGpu = true;
                }
                else
                {
                    sawIGpu = true;
                }
            }
        }

        if (sawDGpu && !sawIGpu) return GpuMode.DGpu;
        if (sawIGpu && !sawDGpu) return GpuMode.IGpu;
        if (sawDGpu) return GpuMode.DGpu;
        return null;
    }
}
