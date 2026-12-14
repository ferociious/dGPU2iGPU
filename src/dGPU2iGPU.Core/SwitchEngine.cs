using System.Diagnostics;
using dGPU2iGPU.Core.Backends;

namespace dGPU2iGPU.Core;

/// <summary>Outcome of one switch attempt.</summary>
public sealed record SwitchResult(
    GpuMode PreviousMode,
    GpuMode TargetMode,
    bool AlreadyActive,
    bool TopologySwitched,
    bool InputSwitched,
    IReadOnlyList<string> Errors,
    TimeSpan Elapsed)
{
    /// <summary>True when nothing failed. Partial failures (input only) report false.</summary>
    public bool Success => Errors.Count == 0;

    /// <summary>True when the desktop moved but the monitor input failed.</summary>
    public bool PartialSuccess => !Success && TopologySwitched;
}

/// <summary>
/// Orchestrates a GPU switch: OS topology first, then the monitor input.
/// Mode bookkeeping rule: <see cref="CurrentMode"/> moves to the target when the
/// topology step succeeds, or, when topology switching is disabled, when the
/// input step succeeds. A failed topology step leaves the mode unchanged and
/// the input step is not attempted. A failed input step after a successful
/// topology step still counts as switched, because the desktop did move; the
/// error is reported so the caller can warn the user.
/// </summary>
public sealed class SwitchEngine
{
    private readonly AppConfig _config;
    private readonly ITopologyBackend? _topology;
    private readonly IMonitorInputBackend? _input;
    private readonly ISwitchLog _log;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public SwitchEngine(
        AppConfig config,
        ITopologyBackend? topology = null,
        IMonitorInputBackend? input = null,
        ISwitchLog? log = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _topology = topology;
        _input = input;
        _log = log ?? NullSwitchLog.Instance;
        _delay = delay ?? Task.Delay;
        CurrentMode = config.ActiveMode;
    }

    /// <summary>The GPU currently driving the desktop, as tracked by this engine.</summary>
    public GpuMode CurrentMode { get; private set; }

    /// <summary>Raised after <see cref="CurrentMode"/> changes. The app persists it to config.</summary>
    public event Action<GpuMode>? ModeChanged;

    /// <summary>
    /// Updates <see cref="CurrentMode"/> from external OS display detection (e.g. boot, wake, Win+P)
    /// without running a switch.
    /// </summary>
    public void SyncDetectedMode(GpuMode detected)
    {
        if (CurrentMode == detected)
        {
            return;
        }

        CurrentMode = detected;
        _config.ActiveMode = detected;
        ModeChanged?.Invoke(detected);
    }

    public Task<SwitchResult> ToggleAsync(CancellationToken cancellationToken = default) =>
        SwitchToAsync(CurrentMode.Opposite(), cancellationToken);

    public async Task<SwitchResult> SwitchToAsync(GpuMode target, CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var previous = CurrentMode;
        var errors = new List<string>();
        var topologySwitched = false;
        var inputSwitched = false;

        if (target == CurrentMode)
        {
            _log.Info($"Already on {target.ToDisplayName()}; nothing to switch.");
            return new SwitchResult(previous, target, AlreadyActive: true, false, false, errors, stopwatch.Elapsed);
        }

        _log.Info($"Switching from {previous.ToDisplayName()} to {target.ToDisplayName()}...");

        var topologyEnabled = _config.EnableTopologySwitch && _topology is not null;
        if (_config.EnableTopologySwitch && _topology is null)
        {
            _log.Warn("Topology switch is enabled in config but no topology backend was supplied; skipping.");
        }

        var topologyOk = true;
        if (topologyEnabled)
        {
            try
            {
                await _topology!.SwitchAsync(target, cancellationToken).ConfigureAwait(false);
                topologySwitched = true;
                _log.Info($"Topology switched to {target.ToDisplayName()}.");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                topologyOk = false;
                errors.Add($"Topology switch to {target.ToDisplayName()} failed: {ex.Message}");
                _log.Error($"Topology switch to {target.ToDisplayName()} failed.", ex);
            }
        }

        if (!topologyOk)
        {
            return new SwitchResult(previous, target, AlreadyActive: false, false, false, errors, stopwatch.Elapsed);
        }

        var inputEnabled = _config.EnableInputSwitch && _input is not null;
        if (_config.EnableInputSwitch && _input is null)
        {
            _log.Warn("Input switch is enabled in config but no input backend was supplied; skipping.");
        }

        if (inputEnabled && topologyEnabled && _config.DelayBetweenSwitchesMs > 0)
        {
            await _delay(TimeSpan.FromMilliseconds(_config.DelayBetweenSwitchesMs), cancellationToken)
                .ConfigureAwait(false);
        }

        if (inputEnabled)
        {
            var inputValue = target == GpuMode.IGpu ? _config.IGpuInput : _config.DGpuInput;
            try
            {
                await _input!.SetInputAsync(inputValue, cancellationToken).ConfigureAwait(false);
                inputSwitched = true;
                _log.Info($"Monitor input set to {inputValue} ({inputValue.Value} as hex 0x{inputValue.Value:X2}).");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                errors.Add($"Monitor input switch to {inputValue} failed: {ex.Message}");
                _log.Error($"Monitor input switch to {inputValue} failed.", ex);
            }
        }

        // The desktop moved when topology switched. With topology disabled, an
        // input-only setup counts as moved when the input switch succeeded.
        // With both steps disabled this is a purely logical toggle.
        var moved = topologyEnabled
            ? topologySwitched
            : inputEnabled
                ? inputSwitched
                : true;
        if (moved)
        {
            CurrentMode = target;
            _config.ActiveMode = target;
            ModeChanged?.Invoke(target);
        }
        else
        {
            _log.Warn($"Mode stays on {CurrentMode.ToDisplayName()} because the enabled switch step failed.");
        }

        if (errors.Count == 0)
        {
            _log.Info($"Switched to {target.ToDisplayName()} in {stopwatch.ElapsedMilliseconds} ms.");
        }

        return new SwitchResult(previous, target, AlreadyActive: false, topologySwitched, inputSwitched, errors, stopwatch.Elapsed);
    }
}
