namespace dGPU2iGPU.Core.Backends;

/// <summary>
/// Switches which GPU drives the desktop. Windows implementation runs
/// DisplaySwitch.exe (/internal for iGPU, /external for dGPU).
/// </summary>
public interface ITopologyBackend
{
    Task SwitchAsync(GpuMode mode, CancellationToken cancellationToken = default);
}

/// <summary>
/// Selects a monitor input over DDC/CI (VCP 0x60). Windows implementation uses
/// the Dxva2 API.
/// </summary>
public interface IMonitorInputBackend
{
    Task SetInputAsync(DdcInput input, CancellationToken cancellationToken = default);

    /// <summary>Best-effort read of the monitor's current input; null when unsupported.</summary>
    Task<DdcInput?> GetCurrentInputAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<DdcInput?>(null);
}

/// <summary>Does nothing and always succeeds. Used for dry runs and disabled features.</summary>
public sealed class NoOpTopologyBackend : ITopologyBackend
{
    public Task SwitchAsync(GpuMode mode, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

/// <summary>Does nothing and always succeeds. Used for dry runs and disabled features.</summary>
public sealed class NoOpMonitorInputBackend : IMonitorInputBackend
{
    public Task SetInputAsync(DdcInput input, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
