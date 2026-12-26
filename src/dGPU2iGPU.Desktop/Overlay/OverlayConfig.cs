using System.Text.Json;
using System.Text.Json.Serialization;
using dGPU2iGPU.Core;

namespace dGPU2iGPU.Desktop.Overlay;

public sealed class OverlayConfig
{
    [JsonPropertyName("gpu_label")] public string GpuLabel { get; set; } = string.Empty;
    [JsonPropertyName("poll_interval_s")] public double PollIntervalS { get; set; } = 2.0;
    [JsonPropertyName("igpu_interval_s")] public double IgpuIntervalS { get; set; } = 4.0;
    [JsonPropertyName("vram_busy_gb")] public double VramBusyGb { get; set; } = 1.5;
    [JsonPropertyName("util_busy_pct")] public int UtilBusyPct { get; set; } = 10;
    [JsonPropertyName("pause_flag_files")] public List<string> PauseFlagFiles { get; set; } =
    [
        "~/.local/state/gpu-pause.flag",
    ];
    [JsonPropertyName("pause_match")] public List<string> PauseMatch { get; set; } = [];
    [JsonPropertyName("pause_exclude")] public List<string> PauseExclude { get; set; } =
    [
        "dwm.exe", "csrss.exe", "explorer.exe", "winlogon.exe", "lsass.exe",
        "searchhost.exe", "startmenuexperiencehost.exe", "shellexperiencehost.exe",
        "textinputhost.exe", "msedgewebview2.exe", "applicationframehost.exe",
        "systemsettings.exe", "nvidia overlay.exe", "nvidia share.exe",
        "nvcontainer.exe", "dgpu2igpu",
    ];
    [JsonPropertyName("workloads")] public List<WorkloadRule> Workloads { get; set; } =
    [
        new() { Match = "comfyui", Label = "ComfyUI", Color = "amber" },
        new() { Match = "llama-server", Label = "LLM", Color = "blue" },
        new() { Match = "ollama", Label = "Ollama", Color = "blue" },
        new() { Match = "vllm", Label = "vLLM", Color = "blue" },
        new() { Match = "blender", Label = "Blender", Color = "amber" },
        new() { Match = "ffmpeg", Label = "FFmpeg", Color = "purple" },
        new() { Match = "obs64", Label = "OBS", Color = "purple" },
    ];
    [JsonPropertyName("sources")] public List<QueueSourceConfig> Sources { get; set; } = [];

    public static string SourcesConfigPath => Path.Combine(ConfigStore.DefaultDirectory(), "sources.json");
    public static string StateFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state", "gpu-overlay.json");

    public static OverlayConfig Load()
    {
        try
        {
            var path = SourcesConfigPath;
            if (!File.Exists(path)) return new OverlayConfig();
            var json = File.ReadAllText(path);
            var cfg = JsonSerializer.Deserialize<OverlayConfig>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
            return cfg ?? new OverlayConfig();
        }
        catch
        {
            return new OverlayConfig();
        }
    }

    public static string ExpandPath(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return raw;
        if (raw.StartsWith("~/", StringComparison.Ordinal) || raw.StartsWith("~\\", StringComparison.Ordinal))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, raw[2..]);
        }

        return Environment.ExpandEnvironmentVariables(raw);
    }
}

public sealed class WorkloadRule
{
    [JsonPropertyName("match")] public string Match { get; set; } = string.Empty;
    [JsonPropertyName("label")] public string Label { get; set; } = string.Empty;
    [JsonPropertyName("color")] public string Color { get; set; } = "amber";
}

public sealed class QueueSourceConfig
{
    [JsonPropertyName("type")] public string Type { get; set; } = string.Empty;
    [JsonPropertyName("mode")] public string? Mode { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("url")] public string? Url { get; set; }
    [JsonPropertyName("host")] public string? Host { get; set; }
    [JsonPropertyName("db_path")] public string? DbPath { get; set; }
    [JsonPropertyName("query")] public string? Query { get; set; }
    [JsonPropertyName("command")] public string? Command { get; set; }
    [JsonPropertyName("interval_s")] public double IntervalS { get; set; } = 5.0;
    [JsonPropertyName("timeout_s")] public double TimeoutS { get; set; } = 2.0;
    [JsonPropertyName("color")] public string Color { get; set; } = "blue";
    [JsonPropertyName("show_when_offline")] public bool ShowWhenOffline { get; set; }
    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
    [JsonPropertyName("status_field")] public string? StatusField { get; set; }
    [JsonPropertyName("count_field")] public string? CountField { get; set; }
    [JsonPropertyName("items_field")] public string? ItemsField { get; set; }
}

public sealed class OverlayState
{
    [JsonPropertyName("x")] public int? X { get; set; }
    [JsonPropertyName("y")] public int? Y { get; set; }
    [JsonPropertyName("dgpu_x")] public int? DGpuX { get; set; }
    [JsonPropertyName("dgpu_y")] public int? DGpuY { get; set; }
    [JsonPropertyName("igpu_x")] public int? IGpuX { get; set; }
    [JsonPropertyName("igpu_y")] public int? IGpuY { get; set; }
    [JsonPropertyName("width")] public double? Width { get; set; }
    [JsonPropertyName("height")] public double? Height { get; set; }
    [JsonPropertyName("resizable")] public bool Resizable { get; set; }
    [JsonPropertyName("monochrome")] public bool Monochrome { get; set; }
    [JsonPropertyName("opacity")] public double? Opacity { get; set; }
    [JsonPropertyName("locked")] public bool Locked { get; set; }
    [JsonPropertyName("compact")] public bool Compact { get; set; }
    [JsonPropertyName("auto_hide_fullscreen")] public bool AutoHideFullscreen { get; set; }
    [JsonPropertyName("click_through")] public bool ClickThrough { get; set; }
    [JsonPropertyName("pixel_shift")] public bool PixelShift { get; set; } = true;
    [JsonPropertyName("idle_dim")] public bool IdleDim { get; set; } = true;
    [JsonPropertyName("scale")] public double Scale { get; set; } = 1.0;
    [JsonPropertyName("queue_order")] public List<string> QueueOrder { get; set; } = [];

    public static OverlayState Load()
    {
        try
        {
            var path = OverlayConfig.StateFilePath;
            if (!File.Exists(path)) return new OverlayState();
            return JsonSerializer.Deserialize<OverlayState>(File.ReadAllText(path)) ?? new OverlayState();
        }
        catch
        {
            return new OverlayState();
        }
    }

    public void Save()
    {
        try
        {
            var path = OverlayConfig.StateFilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this));
        }
        catch { }
    }
}

public sealed record QueueItem(string Name, string Status, string ColorKey);

public sealed record GpuTelemetrySnapshot(
    string Label,
    string ColorKey,
    int DGpuUtil,
    double VramUsedGb,
    double VramTotalGb,
    int Watts,
    int? IGpuUtil,
    string IGpuMeta,
    IReadOnlyList<QueueItem> QueueItems,
    bool IsPaused,
    double IGpuVramUsedGb = 0,
    double IGpuVramTotalGb = 0,
    int TempC = 0,
    string TopVramTooltip = "",
    string TopRamTooltip = "",
    double SysRamUsedGb = 0,
    double SysRamTotalGb = 0);
