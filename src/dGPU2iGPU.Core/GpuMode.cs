namespace dGPU2iGPU.Core;

/// <summary>Which GPU currently drives the desktop.</summary>
public enum GpuMode
{
    /// <summary>Desktop is driven by the discrete GPU.</summary>
    DGpu,

    /// <summary>Desktop is driven by the integrated GPU, freeing the dGPU for compute.</summary>
    IGpu,
}

public static class GpuModeExtensions
{
    /// <summary>Short display name used in toasts and logs ("dGPU" / "iGPU").</summary>
    public static string ToDisplayName(this GpuMode mode) => mode switch
    {
        GpuMode.DGpu => "dGPU",
        GpuMode.IGpu => "iGPU",
        _ => mode.ToString(),
    };

    /// <summary>The opposite mode, used by toggle.</summary>
    public static GpuMode Opposite(this GpuMode mode) => mode == GpuMode.DGpu ? GpuMode.IGpu : GpuMode.DGpu;

    /// <summary>
    /// Parses "dgpu", "d-gpu", "igpu", "i-gpu" (case-insensitive, separators ignored).
    /// </summary>
    public static bool TryParseGpuMode(string? text, out GpuMode mode)
    {
        mode = GpuMode.DGpu;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var normalized = text.Trim().ToLowerInvariant().Replace("-", "").Replace("_", "").Replace(" ", "");
        switch (normalized)
        {
            case "dgpu":
            case "discrete":
                mode = GpuMode.DGpu;
                return true;
            case "igpu":
            case "integrated":
            case "integratedgpu":
                mode = GpuMode.IGpu;
                return true;
            default:
                return false;
        }
    }

    public static GpuMode ParseGpuMode(string? text) =>
        TryParseGpuMode(text, out var mode)
            ? mode
            : throw new FormatException($"Unknown GPU mode '{text}'. Use 'dgpu' or 'igpu'.");
}
