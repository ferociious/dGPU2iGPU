using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;

namespace dGPU2iGPU.Desktop.Platform;

public sealed record UpdateInfo(
    string CurrentVersion,
    string LatestVersion,
    bool IsUpdateAvailable,
    string ReleaseUrl,
    string? DownloadUrl,
    string? AssetName);

public static class UpdateChecker
{
    private const string LatestReleaseApi = "https://api.github.com/repos/ferociious/dGPU2iGPU/releases/latest";
    private const string ReleasesFallbackUrl = "https://github.com/ferociious/dGPU2iGPU/releases";

    public static string CurrentVersion =>
        typeof(UpdateChecker).Assembly.GetName().Version?.ToString(3) ?? "0.2.4";

    public static async Task<UpdateInfo> CheckForUpdateAsync(CancellationToken ct = default)
    {
        var current = CurrentVersion;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"dGPU2iGPU/{current}");

        using var resp = await http.GetAsync(LatestReleaseApi, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            return new UpdateInfo(current, current, false, ReleasesFallbackUrl, null, null);
        }

        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var tag = root.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? "").TrimStart('v', 'V') : current;
        var htmlUrl = root.TryGetProperty("html_url", out var u) ? (u.GetString() ?? ReleasesFallbackUrl) : ReleasesFallbackUrl;

        string? downloadUrl = null;
        string? assetName = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var url = asset.TryGetProperty("browser_download_url", out var d) ? d.GetString() : null;
                if (string.IsNullOrWhiteSpace(url)) continue;

                var match = OperatingSystem.IsWindows()
                    ? name.Contains("win-x64", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    : name.Contains("linux-x64", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

                if (match)
                {
                    assetName = name;
                    downloadUrl = url;
                    break;
                }
            }
        }

        var available = Version.TryParse(tag, out var latestVer) &&
                        Version.TryParse(current, out var curVer) &&
                        latestVer > curVer;

        return new UpdateInfo(current, tag, available, htmlUrl, downloadUrl, assetName);
    }

    public static async Task<bool> DownloadAndInstallAsync(UpdateInfo info, Action<string>? onStatus = null, CancellationToken ct = default)
    {
        var currentExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(info.DownloadUrl) || string.IsNullOrWhiteSpace(currentExe))
        {
            OpenUrl(info.ReleaseUrl);
            return false;
        }

        var newPath = currentExe + ".new";
        onStatus?.Invoke($"Downloading v{info.LatestVersion}...");

        using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) })
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"dGPU2iGPU/{info.CurrentVersion}");
            using var resp = await http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var dst = File.Create(newPath);
            await src.CopyToAsync(dst, ct).ConfigureAwait(false);
        }

        onStatus?.Invoke("Applying update & restarting...");

        if (OperatingSystem.IsLinux())
        {
            using (var chmod = Process.Start(new ProcessStartInfo("chmod", $"+x \"{newPath}\"") { UseShellExecute = false, CreateNoWindow = true }))
            {
                if (chmod is not null) await chmod.WaitForExitAsync(ct).ConfigureAwait(false);
            }

            File.Move(newPath, currentExe, overwrite: true);
            Process.Start(new ProcessStartInfo(currentExe) { UseShellExecute = false });
            return true;
        }

        if (OperatingSystem.IsWindows())
        {
            var scriptPath = Path.Combine(Path.GetTempPath(), $"dgpu2igpu-update-{Environment.ProcessId}.cmd");
            var script = $"""
                @echo off
                timeout /t 2 /nobreak >nul
                move /y "{newPath}" "{currentExe}" >nul
                start "" "{currentExe}"
                del "%~f0"
                """;
            await File.WriteAllTextAsync(scriptPath, script, ct).ConfigureAwait(false);
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{scriptPath}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            return true;
        }

        OpenUrl(info.ReleaseUrl);
        return false;
    }

    public static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }
}
