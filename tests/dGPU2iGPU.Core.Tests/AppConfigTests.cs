using dGPU2iGPU.Core;

namespace dGPU2iGPU.Core.Tests;

public class AppConfigTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dgpu2igpu-tests-" + Guid.NewGuid().ToString("N"));

    public AppConfigTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // Temp cleanup is best-effort.
        }
    }

    private string PathFor(string name) => Path.Combine(_dir, name);

    [Fact]
    public void Defaults_AreValid()
    {
        var config = new AppConfig();

        Assert.Equal(GpuMode.DGpu, config.ActiveMode);
        Assert.Equal(DdcInput.Hdmi1, config.IGpuInput);
        Assert.Equal(DdcInput.Hdmi2, config.DGpuInput);
        Assert.True(config.EnableTopologySwitch);
        Assert.True(config.EnableInputSwitch);
        Assert.Equal("Ctrl+Shift+G", config.Hotkey);
        Assert.Equal(3000, config.ToastDurationMs);
        Assert.Equal(800, config.DelayBetweenSwitchesMs);
        Assert.Empty(config.Validate());
    }

    [Fact]
    public void Validate_SameInputsForBothModes_Fails()
    {
        var config = new AppConfig { DGpuInput = DdcInput.Hdmi1 };

        Assert.Contains(config.Validate(), e => e.Contains("different"));
    }

    [Theory]
    [InlineData("G")]
    [InlineData("")]
    [InlineData("Ctrl+Banana")]
    public void Validate_BadHotkey_Fails(string hotkey)
    {
        var config = new AppConfig { Hotkey = hotkey };

        Assert.Contains(config.Validate(), e => e.Contains("hotkey"));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(20000)]
    public void Validate_ToastDurationOutOfRange_Fails(int ms)
    {
        var config = new AppConfig { ToastDurationMs = ms };

        Assert.Contains(config.Validate(), e => e.Contains("toastDurationMs"));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(20000)]
    public void Validate_DelayOutOfRange_Fails(int ms)
    {
        var config = new AppConfig { DelayBetweenSwitchesMs = ms };

        Assert.Contains(config.Validate(), e => e.Contains("delayBetweenSwitchesMs"));
    }

    [Fact]
    public void Validate_InvalidInputBackend_Fails()
    {
        var config = new AppConfig { InputBackend = "unknown" };

        Assert.Contains(config.Validate(), e => e.Contains("inputBackend"));
    }

    [Fact]
    public void Validate_LgSsapWithoutHost_Fails()
    {
        var config = new AppConfig { InputBackend = "lg-ssap" };

        Assert.Contains(config.Validate(), e => e.Contains("lgTv.host"));
    }

    [Fact]
    public void SaveLoad_RoundTrips()
    {
        var path = PathFor("config.json");
        var config = new AppConfig
        {
            ActiveMode = GpuMode.IGpu,
            IGpuInput = DdcInput.Dp1,
            DGpuInput = DdcInput.UsbC,
            EnableTopologySwitch = true,
            EnableInputSwitch = false,
            Hotkey = "Ctrl+Shift+F5",
            ToastDurationMs = 4500,
            DelayBetweenSwitchesMs = 250,
        };
        ConfigStore.Save(config, path);

        var json = File.ReadAllText(path);
        Assert.Contains("DP1", json);
        Assert.Contains("USB-C", json);
        Assert.Contains("\"Ctrl+Shift+F5\"", json);

        var loaded = ConfigStore.Load(path);
        Assert.Equal(GpuMode.IGpu, loaded.ActiveMode);
        Assert.Equal(DdcInput.Dp1, loaded.IGpuInput);
        Assert.Equal(DdcInput.UsbC, loaded.DGpuInput);
        Assert.True(loaded.EnableTopologySwitch);
        Assert.False(loaded.EnableInputSwitch);
        Assert.Equal("Ctrl+Shift+F5", loaded.Hotkey);
        Assert.Equal(4500, loaded.ToastDurationMs);
        Assert.Equal(250, loaded.DelayBetweenSwitchesMs);
    }

    [Fact]
    public void Load_MissingFile_ReturnsDefaults()
    {
        var loaded = ConfigStore.Load(PathFor("does-not-exist.json"));

        Assert.Equal(new AppConfig().ActiveMode, loaded.ActiveMode);
        Assert.Equal(DdcInput.Hdmi1, loaded.IGpuInput);
    }

    [Fact]
    public void Load_MalformedJson_Throws()
    {
        var path = PathFor("bad.json");
        File.WriteAllText(path, "{ not json");

        Assert.Throws<InvalidDataException>(() => ConfigStore.Load(path));
    }

    [Fact]
    public void Load_InvalidValues_Throws()
    {
        var path = PathFor("same.json");
        File.WriteAllText(path, """{ "igpuInput": "HDMI1", "dgpuInput": "HDMI1" }""");

        Assert.Throws<InvalidDataException>(() => ConfigStore.Load(path));
    }

    [Fact]
    public void Load_UnknownInputName_Throws()
    {
        var path = PathFor("unknown.json");
        File.WriteAllText(path, """{ "igpuInput": "BANANA" }""");

        Assert.Throws<InvalidDataException>(() => ConfigStore.Load(path));
    }

    [Fact]
    public void Load_CommentsAndTrailingCommas_AreAllowed()
    {
        var path = PathFor("commented.json");
        File.WriteAllText(path, """
            {
              // my monitor inputs
              "igpuInput": "DP1",
              "dgpuInput": "HDMI2",
            }
            """);

        var loaded = ConfigStore.Load(path);
        Assert.Equal(DdcInput.Dp1, loaded.IGpuInput);
        Assert.Equal(DdcInput.Hdmi2, loaded.DGpuInput);
    }

    [Fact]
    public void Save_InvalidConfig_ThrowsAndWritesNothing()
    {
        var path = PathFor("invalid.json");
        var config = new AppConfig { DGpuInput = DdcInput.Hdmi1 };

        Assert.Throws<InvalidDataException>(() => ConfigStore.Save(config, path));
        Assert.False(File.Exists(path));
    }
}
