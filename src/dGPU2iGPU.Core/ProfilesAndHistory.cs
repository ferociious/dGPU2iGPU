using System.Text.Json;
using System.Text.Json.Serialization;

namespace dGPU2iGPU.Core;

/// <summary>
/// Named switching profile (future paid-tier feature) allowing users to save
/// per-monitor or per-workflow input and topology presets.
/// </summary>
public sealed class SwitchProfile
{
    public string Name { get; set; } = "Default";
    public DdcInput IGpuInput { get; set; } = DdcInput.Hdmi1;
    public DdcInput DGpuInput { get; set; } = DdcInput.Hdmi2;
    public bool EnableTopologySwitch { get; set; } = true;
    public bool EnableInputSwitch { get; set; } = true;
    public int DelayBetweenSwitchesMs { get; set; } = 800;

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(Name))
        {
            errors.Add("Profile name must not be empty.");
        }

        if (IGpuInput.Value == 0)
        {
            errors.Add("Profile igpuInput must not be 0x00.");
        }

        if (DGpuInput.Value == 0)
        {
            errors.Add("Profile dgpuInput must not be 0x00.");
        }

        if (IGpuInput == DGpuInput)
        {
            errors.Add("Profile igpuInput and dgpuInput must be different monitor inputs.");
        }

        if (DelayBetweenSwitchesMs is < 0 or > 10000)
        {
            errors.Add("Profile delayBetweenSwitchesMs must be between 0 and 10000.");
        }

        return errors;
    }

    public void ApplyTo(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.IGpuInput = IGpuInput;
        config.DGpuInput = DGpuInput;
        config.EnableTopologySwitch = EnableTopologySwitch;
        config.EnableInputSwitch = EnableInputSwitch;
        config.DelayBetweenSwitchesMs = DelayBetweenSwitchesMs;
    }
}

/// <summary>
/// Persisted record of a single GPU switch attempt.
/// </summary>
public sealed record SwitchHistoryEntry(
    DateTimeOffset TimestampUtc,
    GpuMode PreviousMode,
    GpuMode TargetMode,
    bool Success,
    bool TopologySwitched,
    bool InputSwitched,
    long ElapsedMs,
    string? ProfileName,
    string? ErrorSummary)
{
    public static SwitchHistoryEntry FromResult(
        SwitchResult result,
        string? profileName = null,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        var summary = result.Errors.Count > 0 ? string.Join("; ", result.Errors) : null;
        return new SwitchHistoryEntry(
            TimestampUtc: now ?? DateTimeOffset.UtcNow,
            PreviousMode: result.PreviousMode,
            TargetMode: result.TargetMode,
            Success: result.Success,
            TopologySwitched: result.TopologySwitched,
            InputSwitched: result.InputSwitched,
            ElapsedMs: (long)Math.Round(result.Elapsed.TotalMilliseconds),
            ProfileName: profileName,
            ErrorSummary: summary);
    }
}

/// <summary>
/// Bounded JSON store for <see cref="SwitchHistoryEntry"/> records.
/// </summary>
public sealed class SwitchHistoryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly string _filePath;
    private readonly int _maxEntries;

    public SwitchHistoryStore(string filePath, int maxEntries = 500)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("History file path must not be empty.", nameof(filePath));
        }

        _filePath = filePath;
        _maxEntries = Math.Max(1, maxEntries);
    }

    public IReadOnlyList<SwitchHistoryEntry> Load()
    {
        if (!File.Exists(_filePath))
        {
            return Array.Empty<SwitchHistoryEntry>();
        }

        try
        {
            var json = File.ReadAllText(_filePath);
            var list = JsonSerializer.Deserialize<List<SwitchHistoryEntry>>(json, JsonOptions);
            return list ?? (IReadOnlyList<SwitchHistoryEntry>)Array.Empty<SwitchHistoryEntry>();
        }
        catch (JsonException)
        {
            return Array.Empty<SwitchHistoryEntry>();
        }
    }

    public void Append(SwitchHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var entries = Load().ToList();
        entries.Add(entry);

        if (entries.Count > _maxEntries)
        {
            entries.RemoveRange(0, entries.Count - _maxEntries);
        }

        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = _filePath + ".tmp";
        var json = JsonSerializer.Serialize(entries, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _filePath, overwrite: true);
    }

    public void Clear()
    {
        if (File.Exists(_filePath))
        {
            File.Delete(_filePath);
        }
    }
}
