using dGPU2iGPU.Core;
using dGPU2iGPU.Linux.Backends;

namespace dGPU2iGPU.Linux.Tests;

public sealed class LinuxBackendTests
{
    [Fact]
    public void ParseTerseVcp60_ValidOutput_ReturnsInput()
    {
        var parsed = DdcUtilMonitorInputBackend.ParseTerseVcp60("VCP 60 SNC x11");
        Assert.Equal(DdcInput.Hdmi1, parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("VCP 60 ERR")]
    public void ParseTerseVcp60_InvalidOrEmpty_ReturnsNull(string output)
    {
        Assert.Null(DdcUtilMonitorInputBackend.ParseTerseVcp60(output));
    }

    [Fact]
    public async Task DdcUtil_SetInputAsync_FormatsDisplayAndHexArgs()
    {
        string? capturedTool = null;
        string? capturedArgs = null;

        var backend = new DdcUtilMonitorInputBackend(
            displayNumber: 2,
            ddcutilPath: "/usr/bin/ddcutil",
            runProcess: (tool, args, _) =>
            {
                capturedTool = tool;
                capturedArgs = args;
                return Task.FromResult((0, string.Empty, string.Empty));
            });

        await backend.SetInputAsync(DdcInput.Hdmi2);

        Assert.Equal("/usr/bin/ddcutil", capturedTool);
        Assert.Equal("--display 2 setvcp 60 0x12", capturedArgs);
    }

    [Fact]
    public async Task DdcUtil_SetInputAsync_NonZeroExit_Throws()
    {
        var backend = new DdcUtilMonitorInputBackend(
            runProcess: (_, _, _) => Task.FromResult((1, string.Empty, "Display not found")));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => backend.SetInputAsync(DdcInput.Dp1));
        Assert.Contains("Display not found", ex.Message);
    }

    [Fact]
    public async Task DdcUtil_GetCurrentInputAsync_NonZeroExit_ReturnsNull()
    {
        var backend = new DdcUtilMonitorInputBackend(
            runProcess: (_, _, _) => Task.FromResult((1, string.Empty, "error")));

        Assert.Null(await backend.GetCurrentInputAsync());
    }

    [Fact]
    public async Task LinuxTopology_KScreen_BuildsEnableDisableArgs()
    {
        string? capturedTool = null;
        string? capturedArgs = null;

        var backend = new LinuxTopologyBackend(
            iGpuOutput: "HDMI-A-2",
            dGpuOutput: "DP-1",
            useKScreen: true,
            runProcess: (tool, args, _) =>
            {
                capturedTool = tool;
                capturedArgs = args;
                return Task.FromResult((0, string.Empty, string.Empty));
            });

        await backend.SwitchAsync(GpuMode.IGpu);

        Assert.Equal("kscreen-doctor", capturedTool);
        Assert.Equal("output.HDMI-A-2.enable output.DP-1.disable", capturedArgs);
    }

    [Fact]
    public async Task LinuxTopology_Xrandr_BuildsAutoOffArgs()
    {
        string? capturedTool = null;
        string? capturedArgs = null;

        var backend = new LinuxTopologyBackend(
            iGpuOutput: "HDMI-A-2",
            dGpuOutput: "DP-1",
            useKScreen: false,
            runProcess: (tool, args, _) =>
            {
                capturedTool = tool;
                capturedArgs = args;
                return Task.FromResult((0, string.Empty, string.Empty));
            });

        await backend.SwitchAsync(GpuMode.DGpu);

        Assert.Equal("xrandr", capturedTool);
        Assert.Equal("--output DP-1 --auto --output HDMI-A-2 --off", capturedArgs);
    }

    [Fact]
    public async Task LinuxTopology_MissingOutputs_Throws()
    {
        var backend = new LinuxTopologyBackend("", "DP-1", useKScreen: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.SwitchAsync(GpuMode.IGpu));
    }
}
