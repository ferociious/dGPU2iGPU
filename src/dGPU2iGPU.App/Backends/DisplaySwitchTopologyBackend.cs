using System.Diagnostics;
using dGPU2iGPU.Core;
using dGPU2iGPU.Core.Backends;

namespace dGPU2iGPU.App.Backends;

/// <summary>
/// Switches the active GPU by running Windows' DisplaySwitch.exe:
/// /internal selects the integrated GPU path, /external the discrete GPU path.
/// </summary>
public sealed class DisplaySwitchTopologyBackend : ITopologyBackend
{
    private readonly string _displaySwitchPath;

    public DisplaySwitchTopologyBackend(string? displaySwitchPath = null)
    {
        _displaySwitchPath = displaySwitchPath
            ?? Path.Combine(Environment.SystemDirectory, "DisplaySwitch.exe");
    }

    public async Task SwitchAsync(GpuMode mode, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_displaySwitchPath))
        {
            throw new InvalidOperationException($"DisplaySwitch.exe not found at '{_displaySwitchPath}'.");
        }

        var argument = mode == GpuMode.IGpu ? "/internal" : "/external";
        var startInfo = new ProcessStartInfo
        {
            FileName = _displaySwitchPath,
            Arguments = argument,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Could not start '{_displaySwitchPath}'.");

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

        if (process.ExitCode != 0)
        {
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            var detail = string.Join(" ", [stdout.Trim(), stderr.Trim()]).Trim();
            throw new InvalidOperationException(
                $"DisplaySwitch.exe {argument} exited with code {process.ExitCode}{(detail.Length > 0 ? $": {detail}" : "")}.");
        }
    }
}
