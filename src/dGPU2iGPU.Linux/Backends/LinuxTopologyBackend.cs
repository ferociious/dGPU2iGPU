using dGPU2iGPU.Core;
using dGPU2iGPU.Core.Backends;

namespace dGPU2iGPU.Linux.Backends;

/// <summary>
/// Switches active display output on Linux using <c>kscreen-doctor</c> (KDE Plasma / Wayland)
/// or <c>xrandr</c> (X11). Output names are supplied via environment variables
/// (<c>DGPU2IGPU_IGPU_OUTPUT</c> and <c>DGPU2IGPU_DGPU_OUTPUT</c>, e.g. <c>HDMI-A-1</c>, <c>DP-1</c>).
/// </summary>
public sealed class LinuxTopologyBackend : ITopologyBackend
{
    private readonly string _iGpuOutput;
    private readonly string _dGpuOutput;
    private readonly bool _useKScreen;
    private readonly Func<string, string, CancellationToken, Task<(int ExitCode, string Stdout, string Stderr)>> _runProcess;

    public LinuxTopologyBackend(
        string iGpuOutput,
        string dGpuOutput,
        bool? useKScreen = null,
        Func<string, string, CancellationToken, Task<(int ExitCode, string Stdout, string Stderr)>>? runProcess = null)
    {
        _iGpuOutput = iGpuOutput;
        _dGpuOutput = dGpuOutput;
        _useKScreen = useKScreen ?? IsKdeSession();
        _runProcess = runProcess ?? DdcUtilMonitorInputBackend.RunProcessAsync;
    }

    internal static bool IsKdeSession() =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KDE_FULL_SESSION"));

    public static Task<(int ExitCode, string Stdout, string Stderr)> DetectDisplaysAsync(
        bool? useKScreen = null,
        CancellationToken cancellationToken = default)
    {
        var kde = useKScreen ?? IsKdeSession();
        return kde
            ? DdcUtilMonitorInputBackend.RunProcessAsync("kscreen-doctor", "-o", cancellationToken)
            : DdcUtilMonitorInputBackend.RunProcessAsync("xrandr", "--query", cancellationToken);
    }

    public async Task SwitchAsync(GpuMode mode, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_iGpuOutput) || string.IsNullOrWhiteSpace(_dGpuOutput))
        {
            throw new InvalidOperationException(
                "Linux topology switch requires DGPU2IGPU_IGPU_OUTPUT and DGPU2IGPU_DGPU_OUTPUT environment variables.");
        }

        var enableOutput = mode == GpuMode.IGpu ? _iGpuOutput : _dGpuOutput;
        var disableOutput = mode == GpuMode.IGpu ? _dGpuOutput : _iGpuOutput;

        string tool;
        string args;
        if (_useKScreen)
        {
            tool = "kscreen-doctor";
            args = $"output.{enableOutput}.enable output.{disableOutput}.disable";
        }
        else
        {
            tool = "xrandr";
            args = $"--output {enableOutput} --auto --output {disableOutput} --off";
        }

        var (exitCode, stdout, stderr) = await _runProcess(tool, args, cancellationToken)
            .ConfigureAwait(false);

        if (exitCode != 0)
        {
            throw new InvalidOperationException(
                $"{tool} failed (exit {exitCode}): {(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim()}");
        }
    }
}
