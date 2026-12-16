using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace dGPU2iGPU.Core;

/// <summary>Loads and saves <see cref="AppConfig"/> as indented JSON.</summary>
public static class ConfigStore
{
    public static JsonSerializerOptions JsonOptions { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            // Keep values like "Ctrl+Shift+G" readable in the hand-edited file.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            AllowTrailingCommas = true,
        };
        options.Converters.Add(new DdcInputJsonConverter());
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }

    /// <summary>
    /// Config directory: $DGPU2IGPU_CONFIG_DIR if set, else %LOCALAPPDATA%\dGPU2iGPU
    /// on Windows, else $XDG_CONFIG_HOME/dGPU2iGPU or ~/.config/dGPU2iGPU.
    /// </summary>
    public static string DefaultDirectory()
    {
        var overrideDir = Environment.GetEnvironmentVariable("DGPU2IGPU_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(overrideDir))
        {
            return overrideDir;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            return Path.Combine(localAppData, "dGPU2iGPU");
        }

        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!string.IsNullOrWhiteSpace(xdg))
        {
            return Path.Combine(xdg, "dGPU2iGPU");
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".config", "dGPU2iGPU");
    }

    public static string DefaultConfigPath() => Path.Combine(DefaultDirectory(), "config.json");

    public static string DefaultLogPath() =>
        Path.Combine(DefaultDirectory(), "logs", $"dgpu2igpu-{DateTime.Now:yyyyMMdd}.log");

    /// <summary>Loads the config at <paramref name="path"/>, or defaults when the file is missing.</summary>
    public static AppConfig Load(string path)
    {
        if (!File.Exists(path))
        {
            return new AppConfig();
        }

        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException($"Could not read config file '{path}'.", ex);
        }

        AppConfig? config;
        try
        {
            config = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Config file '{path}' is not valid JSON: {ex.Message}", ex);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException($"Config file '{path}' has an invalid value: {ex.Message}", ex);
        }

        config ??= new AppConfig();
        var errors = config.Validate();
        if (errors.Count > 0)
        {
            throw new InvalidDataException(
                $"Config file '{path}' is invalid: {string.Join(" ", errors)}");
        }

        return config;
    }

    /// <summary>Saves atomically: writes a temp file in the same folder, then replaces.</summary>
    public static void Save(AppConfig config, string path)
    {
        var errors = config.Validate();
        if (errors.Count > 0)
        {
            throw new InvalidDataException($"Refusing to save invalid config: {string.Join(" ", errors)}");
        }

        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(config, JsonOptions);
        var tempPath = path + ".tmp";
        File.WriteAllText(tempPath, json + Environment.NewLine);
        File.Move(tempPath, path, overwrite: true);
    }

    public static string ToJson(AppConfig config) =>
        JsonSerializer.Serialize(config, JsonOptions);
}
