using dGPU2iGPU.Core;
using Xunit;

namespace dGPU2iGPU.Core.Tests;

public sealed class ProfilesAndHistoryTests : IDisposable
{
    private readonly string _tempDir;

    public ProfilesAndHistoryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "dgpu2igpu-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void SwitchProfile_Validate_AcceptsDefaultsAndRejectsInvalid()
    {
        var valid = new SwitchProfile { Name = "Work" };
        Assert.Empty(valid.Validate());

        var invalid = new SwitchProfile
        {
            Name = "  ",
            IGpuInput = DdcInput.Hdmi1,
            DGpuInput = DdcInput.Hdmi1,
            DelayBetweenSwitchesMs = -1,
        };
        var errors = invalid.Validate();
        Assert.Equal(3, errors.Count);
    }

    [Fact]
    public void SwitchProfile_ApplyTo_UpdatesConfigFields()
    {
        var profile = new SwitchProfile
        {
            Name = "LLM Offload",
            IGpuInput = DdcInput.Dp1,
            DGpuInput = DdcInput.Hdmi2,
            EnableTopologySwitch = false,
            EnableInputSwitch = true,
            DelayBetweenSwitchesMs = 250,
        };
        var cfg = new AppConfig();
        profile.ApplyTo(cfg);

        Assert.Equal(DdcInput.Dp1, cfg.IGpuInput);
        Assert.Equal(DdcInput.Hdmi2, cfg.DGpuInput);
        Assert.False(cfg.EnableTopologySwitch);
        Assert.True(cfg.EnableInputSwitch);
        Assert.Equal(250, cfg.DelayBetweenSwitchesMs);
    }

    [Fact]
    public void SwitchHistoryStore_AppendsLoadsTrimsAndClears()
    {
        var path = Path.Combine(_tempDir, "history.json");
        var store = new SwitchHistoryStore(path, maxEntries: 2);

        Assert.Empty(store.Load());

        var t0 = new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < 3; i++)
        {
            var res = new SwitchResult(
                GpuMode.DGpu, GpuMode.IGpu, false, true, true, Array.Empty<string>(), TimeSpan.FromMilliseconds(100 + i));
            store.Append(SwitchHistoryEntry.FromResult(res, profileName: $"P{i}", now: t0.AddMinutes(i)));
        }

        var loaded = store.Load();
        Assert.Equal(2, loaded.Count);
        Assert.Equal("P1", loaded[0].ProfileName);
        Assert.Equal("P2", loaded[1].ProfileName);

        store.Clear();
        Assert.Empty(store.Load());
    }

    [Fact]
    public void SwitchHistoryStore_HandlesCorruptJsonGracefully()
    {
        var path = Path.Combine(_tempDir, "corrupt.json");
        File.WriteAllText(path, "{ not valid json");
        var store = new SwitchHistoryStore(path);
        Assert.Empty(store.Load());
    }
}
