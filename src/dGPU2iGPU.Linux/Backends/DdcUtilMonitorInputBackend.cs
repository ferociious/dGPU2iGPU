using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using dGPU2iGPU.Core;
using dGPU2iGPU.Core.Backends;

namespace dGPU2iGPU.Linux.Backends;

/// <summary>
/// Monitor input switching on Linux via <c>ddcutil</c> (VCP feature 0x60).
/// </summary>
public sealed class DdcUtilMonitorInputBackend : IMonitorInputBackend
{
    private readonly int? _displayNumber;
    private readonly string _ddcutilPath;
    private readonly Func<string, string, CancellationToken, Task<(int ExitCode, string Stdout, string Stderr)>> _runProcess;

    public DdcUtilMonitorInputBackend(
        int? displayNumber = null,
        string ddcutilPath = "ddcutil",
        Func<string, string, CancellationToken, Task<(int ExitCode, string Stdout, string Stderr)>>? runProcess = null)
    {
        _displayNumber = displayNumber;
        _ddcutilPath = ddcutilPath;
        _runProcess = runProcess ?? RunProcessAsync;
    }

    public async Task SetInputAsync(DdcInput input, CancellationToken cancellationToken = default)
    {
        var args = _displayNumber.HasValue
            ? $"--display {_displayNumber.Value} setvcp 60 0x{input.Value:X2}"
            : $"setvcp 60 0x{input.Value:X2}";

        var (exitCode, stdout, stderr) = await _runProcess(_ddcutilPath, args, cancellationToken).ConfigureAwait(false);
        if (exitCode != 0)
        {
            throw new InvalidOperationException(
                $"ddcutil failed (exit {exitCode}): {(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim()}");
        }
    }

    public async Task<DdcInput?> GetCurrentInputAsync(CancellationToken cancellationToken = default)
    {
        var args = _displayNumber.HasValue
            ? $"--display {_displayNumber.Value} getvcp 60 --terse"
            : "getvcp 60 --terse";

        var (exitCode, stdout, _) = await _runProcess(_ddcutilPath, args, cancellationToken).ConfigureAwait(false);
        if (exitCode != 0)
        {
            return null;
        }

        return ParseTerseVcp60(stdout);
    }

    internal static DdcInput? ParseTerseVcp60(string stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout))
        {
            return null;
        }

        // Terse output format: "VCP 60 SNC x11"
        var match = Regex.Match(stdout, @"\bx([0-9A-Fa-f]{2})\b");
        if (match.Success && byte.TryParse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var val))
        {
            return new DdcInput(val);
        }

        return null;
    }

    public static Task<(int ExitCode, string Stdout, string Stderr)> DetectAsync(
        string ddcutilPath = "ddcutil",
        CancellationToken cancellationToken = default) =>
        RunProcessAsync(ddcutilPath, "detect", cancellationToken);

    internal static async Task<(int ExitCode, string Stdout, string Stderr)> RunProcessAsync(
        string fileName,
        string arguments,
        CancellationToken cancellationToken)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };

        proc.Start();
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = proc.StandardError.ReadToEndAsync(cancellationToken);
        await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return (proc.ExitCode, await stdoutTask.ConfigureAwait(false), await stderrTask.ConfigureAwait(false));
    }
}
