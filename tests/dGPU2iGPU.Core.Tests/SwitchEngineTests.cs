using dGPU2iGPU.Core;
using dGPU2iGPU.Core.Backends;

namespace dGPU2iGPU.Core.Tests;

public class SwitchEngineTests
{
    private sealed class FakeTopologyBackend : ITopologyBackend
    {
        public List<GpuMode> Calls { get; } = new();

        public Exception? Failure { get; set; }

        public Task SwitchAsync(GpuMode mode, CancellationToken cancellationToken = default)
        {
            Calls.Add(mode);
            return Failure is null ? Task.CompletedTask : Task.FromException(Failure);
        }
    }

    private sealed class FakeMonitorInputBackend : IMonitorInputBackend
    {
        public List<DdcInput> Calls { get; } = new();

        public Exception? Failure { get; set; }

        public Task SetInputAsync(DdcInput input, CancellationToken cancellationToken = default)
        {
            Calls.Add(input);
            return Failure is null ? Task.CompletedTask : Task.FromException(Failure);
        }
    }

    private static AppConfig TestConfig() => new() { DelayBetweenSwitchesMs = 0 };

    [Fact]
    public async Task SwitchToIGpu_AllSucceeds()
    {
        var config = TestConfig();
        var topology = new FakeTopologyBackend();
        var input = new FakeMonitorInputBackend();
        var engine = new SwitchEngine(config, topology, input);
        var notified = new List<GpuMode>();
        engine.ModeChanged += m => notified.Add(m);

        var result = await engine.SwitchToAsync(GpuMode.IGpu);

        Assert.True(result.Success);
        Assert.False(result.AlreadyActive);
        Assert.True(result.TopologySwitched);
        Assert.True(result.InputSwitched);
        Assert.Empty(result.Errors);
        Assert.Equal(GpuMode.DGpu, result.PreviousMode);
        Assert.Equal(GpuMode.IGpu, engine.CurrentMode);
        Assert.Equal(GpuMode.IGpu, config.ActiveMode);
        Assert.Equal([GpuMode.IGpu], topology.Calls);
        Assert.Equal([DdcInput.Hdmi1], input.Calls);
        Assert.Equal([GpuMode.IGpu], notified);
    }

    [Fact]
    public async Task SwitchToCurrentMode_IsNoOp()
    {
        var config = TestConfig();
        var topology = new FakeTopologyBackend();
        var input = new FakeMonitorInputBackend();
        var engine = new SwitchEngine(config, topology, input);

        var result = await engine.SwitchToAsync(GpuMode.DGpu);

        Assert.True(result.Success);
        Assert.True(result.AlreadyActive);
        Assert.Empty(topology.Calls);
        Assert.Empty(input.Calls);
        Assert.Equal(GpuMode.DGpu, engine.CurrentMode);
    }

    [Fact]
    public async Task Toggle_FlipsBothWays()
    {
        var config = TestConfig();
        var topology = new FakeTopologyBackend();
        var input = new FakeMonitorInputBackend();
        var engine = new SwitchEngine(config, topology, input);

        var toIGpu = await engine.ToggleAsync();
        var toDGpu = await engine.ToggleAsync();

        Assert.True(toIGpu.Success);
        Assert.True(toDGpu.Success);
        Assert.Equal([GpuMode.IGpu, GpuMode.DGpu], topology.Calls);
        Assert.Equal([DdcInput.Hdmi1, DdcInput.Hdmi2], input.Calls);
        Assert.Equal(GpuMode.DGpu, engine.CurrentMode);
    }

    [Fact]
    public async Task TopologyFailure_InputNotAttempted_ModeUnchanged()
    {
        var config = TestConfig();
        var topology = new FakeTopologyBackend { Failure = new InvalidOperationException("boom") };
        var input = new FakeMonitorInputBackend();
        var engine = new SwitchEngine(config, topology, input);
        var notified = new List<GpuMode>();
        engine.ModeChanged += m => notified.Add(m);

        var result = await engine.SwitchToAsync(GpuMode.IGpu);

        Assert.False(result.Success);
        Assert.False(result.TopologySwitched);
        Assert.False(result.InputSwitched);
        Assert.Single(result.Errors);
        Assert.Contains("Topology", result.Errors[0]);
        Assert.Empty(input.Calls);
        Assert.Equal(GpuMode.DGpu, engine.CurrentMode);
        Assert.Equal(GpuMode.DGpu, config.ActiveMode);
        Assert.Empty(notified);
    }

    [Fact]
    public async Task InputFailure_ModeStillMoves_PartialSuccess()
    {
        var config = TestConfig();
        var topology = new FakeTopologyBackend();
        var input = new FakeMonitorInputBackend { Failure = new InvalidOperationException("no DDC") };
        var engine = new SwitchEngine(config, topology, input);

        var result = await engine.SwitchToAsync(GpuMode.IGpu);

        Assert.False(result.Success);
        Assert.True(result.PartialSuccess);
        Assert.True(result.TopologySwitched);
        Assert.False(result.InputSwitched);
        Assert.Contains("Monitor input", result.Errors[0]);
        Assert.Equal(GpuMode.IGpu, engine.CurrentMode);
        Assert.Equal(GpuMode.IGpu, config.ActiveMode);
    }

    [Fact]
    public async Task TopologyDisabled_InputOnly()
    {
        var config = TestConfig();
        config.EnableTopologySwitch = false;
        var topology = new FakeTopologyBackend();
        var input = new FakeMonitorInputBackend();
        var engine = new SwitchEngine(config, topology, input);

        var result = await engine.SwitchToAsync(GpuMode.IGpu);

        Assert.True(result.Success);
        Assert.False(result.TopologySwitched);
        Assert.True(result.InputSwitched);
        Assert.Empty(topology.Calls);
        Assert.Equal([DdcInput.Hdmi1], input.Calls);
        Assert.Equal(GpuMode.IGpu, engine.CurrentMode);
    }

    [Fact]
    public async Task TopologyDisabled_InputFailure_ModeUnchanged()
    {
        var config = TestConfig();
        config.EnableTopologySwitch = false;
        var topology = new FakeTopologyBackend();
        var input = new FakeMonitorInputBackend { Failure = new InvalidOperationException("no DDC") };
        var engine = new SwitchEngine(config, topology, input);

        var result = await engine.SwitchToAsync(GpuMode.IGpu);

        Assert.False(result.Success);
        Assert.False(result.PartialSuccess);
        Assert.Equal(GpuMode.DGpu, engine.CurrentMode);
        Assert.Equal(GpuMode.DGpu, config.ActiveMode);
    }

    [Fact]
    public async Task InputDisabled_TopologyOnly()
    {
        var config = TestConfig();
        config.EnableInputSwitch = false;
        var topology = new FakeTopologyBackend();
        var input = new FakeMonitorInputBackend();
        var engine = new SwitchEngine(config, topology, input);

        var result = await engine.SwitchToAsync(GpuMode.IGpu);

        Assert.True(result.Success);
        Assert.True(result.TopologySwitched);
        Assert.False(result.InputSwitched);
        Assert.Empty(input.Calls);
        Assert.Equal(GpuMode.IGpu, engine.CurrentMode);
    }

    [Fact]
    public async Task BothDisabled_IsLogicalToggle()
    {
        var config = TestConfig();
        config.EnableTopologySwitch = false;
        config.EnableInputSwitch = false;
        var topology = new FakeTopologyBackend();
        var input = new FakeMonitorInputBackend();
        var engine = new SwitchEngine(config, topology, input);

        var result = await engine.ToggleAsync();

        Assert.True(result.Success);
        Assert.Empty(topology.Calls);
        Assert.Empty(input.Calls);
        Assert.Equal(GpuMode.IGpu, engine.CurrentMode);
    }

    [Fact]
    public async Task NullBackends_TreatedAsDisabled_AndLogged()
    {
        var config = TestConfig();
        var log = new MemorySwitchLog();
        var engine = new SwitchEngine(config, topology: null, input: null, log);

        var result = await engine.SwitchToAsync(GpuMode.IGpu);

        Assert.True(result.Success);
        Assert.Equal(GpuMode.IGpu, engine.CurrentMode);
        Assert.Contains(log.Lines, line => line.Contains("skipping"));
    }

    [Fact]
    public async Task DelayRunsBetweenTopologyAndInput_WhenBothEnabled()
    {
        var config = TestConfig();
        config.DelayBetweenSwitchesMs = 250;
        var topology = new FakeTopologyBackend();
        var input = new FakeMonitorInputBackend();
        var delays = new List<TimeSpan>();
        Task RecordingDelay(TimeSpan span, CancellationToken ct)
        {
            delays.Add(span);
            return Task.CompletedTask;
        }

        var engine = new SwitchEngine(config, topology, input, delay: RecordingDelay);
        var result = await engine.SwitchToAsync(GpuMode.IGpu);

        Assert.True(result.Success);
        Assert.Equal([TimeSpan.FromMilliseconds(250)], delays);
    }

    [Fact]
    public async Task DelaySkipped_WhenTopologyDisabled()
    {
        var config = TestConfig();
        config.DelayBetweenSwitchesMs = 250;
        config.EnableTopologySwitch = false;
        var topology = new FakeTopologyBackend();
        var input = new FakeMonitorInputBackend();
        var delays = new List<TimeSpan>();
        Task RecordingDelay(TimeSpan span, CancellationToken ct)
        {
            delays.Add(span);
            return Task.CompletedTask;
        }

        var engine = new SwitchEngine(config, topology, input, delay: RecordingDelay);
        var result = await engine.SwitchToAsync(GpuMode.IGpu);

        Assert.True(result.Success);
        Assert.Empty(delays);
    }
}
