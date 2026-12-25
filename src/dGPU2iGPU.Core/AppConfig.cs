using System.Text.Json;
using System.Text.Json.Serialization;
using dGPU2iGPU.Core.Backends;

namespace dGPU2iGPU.Core;

/// <summary>
/// User-editable settings, stored as JSON. Defaults assume the integrated GPU
/// feeds HDMI1 and the discrete GPU feeds HDMI2; edit to match your cabling.
/// </summary>
public sealed class AppConfig
{
    /// <summary>Which GPU was active after the last switch. Persisted on every switch.</summary>
    public GpuMode ActiveMode { get; set; } = GpuMode.DGpu;

    /// <summary>Monitor input to select in iGPU mode.</summary>
    public DdcInput IGpuInput { get; set; } = DdcInput.Hdmi1;

    /// <summary>Monitor input to select in dGPU mode.</summary>
    public DdcInput DGpuInput { get; set; } = DdcInput.Hdmi2;

    /// <summary>Run the OS topology switch (DisplaySwitch on Windows).</summary>
    public bool EnableTopologySwitch { get; set; } = true;

    /// <summary>Send the monitor/TV input select command.</summary>
    public bool EnableInputSwitch { get; set; } = true;

    /// <summary>Input backend: "ddc" (monitors via DDC/CI), "lg-ssap", "samsung-tizen", or "sony-bravia".</summary>
    public string InputBackend { get; set; } = "ddc";

    /// <summary>Settings for LG webOS TV switching when <see cref="InputBackend"/> is "lg-ssap".</summary>
    public LgTvConfig? LgTv { get; set; }

    /// <summary>Settings for Samsung Tizen TV switching when <see cref="InputBackend"/> is "samsung-tizen".</summary>
    public SamsungTizenConfig? SamsungTv { get; set; }

    /// <summary>Settings for Sony Bravia TV switching when <see cref="InputBackend"/> is "sony-bravia".</summary>
    public SonyBraviaConfig? SonyBravia { get; set; }

    /// <summary>Toggle hotkey, for example "Ctrl+Shift+G".</summary>
    public string Hotkey { get; set; } = HotkeySpec.Default.ToString();

    /// <summary>Show live "dG" / "iG" GPU mode in the tray icon instead of the default "d2i" icon.</summary>
    public bool ShowGpuModeInTray { get; set; } = true;

    /// <summary>Automatically switch to dGPU when a watched game launches and back to iGPU on exit.</summary>
    public bool EnableGameWatcher { get; set; }

    /// <summary>Process names (without .exe) that trigger automatic dGPU switching when <see cref="EnableGameWatcher"/> is true.</summary>
    public List<string> WatchedGames { get; set; } = [];

    /// <summary>Launch the standalone GPU status overlay pill with dGPU2iGPU (Windows).</summary>
    public bool EnableGpuOverlay { get; set; }

    /// <summary>Optional path override to gpu-overlay.pyw. Empty auto-detects next to the app or repo.</summary>
    public string GpuOverlayScriptPath { get; set; } = string.Empty;

    /// <summary>How long the confirmation toast stays on screen.</summary>
    public int ToastDurationMs { get; set; } = 3000;

    /// <summary>Pause between the topology switch and the monitor input switch.</summary>
    public int DelayBetweenSwitchesMs { get; set; } = 800;

    /// <summary>
    /// Account server for optional sign-in and paid features. Empty disables
    /// sign-in entirely; the free tier works either way.
    /// </summary>
    public string AuthServerUrl { get; set; } = "https://auth.ferociious.com";

    /// <summary>Returns validation errors; empty means the config is usable.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();

        if (IGpuInput.Value == 0)
        {
            errors.Add("igpuInput must not be 0x00.");
        }

        if (DGpuInput.Value == 0)
        {
            errors.Add("dgpuInput must not be 0x00.");
        }

        if (IGpuInput == DGpuInput)
        {
            errors.Add("igpuInput and dgpuInput must be different monitor inputs.");
        }

        if (!HotkeySpec.TryParse(Hotkey, out _))
        {
            errors.Add($"hotkey '{Hotkey}' is invalid. Use modifiers plus one key, for example 'Ctrl+Shift+G'.");
        }

        if (ToastDurationMs is < 500 or > 15000)
        {
            errors.Add("toastDurationMs must be between 500 and 15000.");
        }

        if (DelayBetweenSwitchesMs is < 0 or > 10000)
        {
            errors.Add("delayBetweenSwitchesMs must be between 0 and 10000.");
        }

        if (!string.Equals(InputBackend, "ddc", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(InputBackend, "lg-ssap", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(InputBackend, "samsung-tizen", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(InputBackend, "sony-bravia", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"inputBackend '{InputBackend}' is invalid. Use 'ddc', 'lg-ssap', 'samsung-tizen', or 'sony-bravia'.");
        }
        else if (string.Equals(InputBackend, "lg-ssap", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(LgTv?.Host))
        {
            errors.Add("lgTv.host must be set when inputBackend is 'lg-ssap'.");
        }
        else if (string.Equals(InputBackend, "samsung-tizen", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(SamsungTv?.Host))
        {
            errors.Add("samsungTv.host must be set when inputBackend is 'samsung-tizen'.");
        }
        else if (string.Equals(InputBackend, "sony-bravia", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(SonyBravia?.Host))
        {
            errors.Add("sonyBravia.host must be set when inputBackend is 'sony-bravia'.");
        }

        if (!string.IsNullOrWhiteSpace(AuthServerUrl)
            && (!Uri.TryCreate(AuthServerUrl, UriKind.Absolute, out var authUri)
                || authUri.Scheme is not ("http" or "https")))
        {
            errors.Add("authServerUrl must be empty or an absolute http(s) URL.");
        }

        return errors;
    }

    public override string ToString() =>
        $"ActiveMode={ActiveMode.ToDisplayName()}, IGpuInput={IGpuInput}, DGpuInput={DGpuInput}, " +
        $"Topology={EnableTopologySwitch}, Input={EnableInputSwitch}, Hotkey={Hotkey}";
}

/// <summary>Serializes <see cref="DdcInput"/> as its name ("HDMI1") or hex ("0x1B").</summary>
public sealed class DdcInputJsonConverter : JsonConverter<DdcInput>
{
    public override DdcInput Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.GetString();
        return DdcInput.Parse(text);
    }

    public override void Write(Utf8JsonWriter writer, DdcInput value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}
