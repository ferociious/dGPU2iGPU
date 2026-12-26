using System.Text.Json;
using System.Text.RegularExpressions;

namespace dGPU2iGPU.Core;

/// <summary>An installed game discovered from a local launcher (Steam, Epic, etc.).</summary>
public sealed record DiscoveredGame(string DisplayName, string ProcessName, string Source);

/// <summary>
/// Scans standard local game launcher manifests (Steam and Epic Games) to auto-populate
/// the Game Auto-Switcher without requiring users to manually type process names.
/// </summary>
public static partial class GameLibraryScanner
{
    private static readonly string[] IgnoredExeFragments =
    [
        "unins", "crash", "redist", "setup", "install", "vcredist", "dxsetup",
        "ue4prereq", "ueprereq", "easyanticheat", "battleye", "launcher", "updater", "helper"
    ];

    public static IReadOnlyList<DiscoveredGame> ScanInstalledGames()
    {
        var results = new List<DiscoveredGame>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var game in ScanSteam().Concat(ScanEpic()))
        {
            if (!string.IsNullOrWhiteSpace(game.ProcessName) && seen.Add(game.ProcessName))
            {
                results.Add(game);
            }
        }

        return results.OrderBy(g => g.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static IEnumerable<DiscoveredGame> ScanSteam()
    {
        var steamRoots = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            steamRoots.Add(@"C:\Program Files (x86)\Steam");
            steamRoots.Add(@"C:\Program Files\Steam");
        }
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            steamRoots.Add(Path.Combine(home, ".local", "share", "Steam"));
            steamRoots.Add(Path.Combine(home, ".steam", "steam"));
            steamRoots.Add(Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"));
        }

        var libraryPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in steamRoots)
        {
            var steamApps = Path.Combine(root, "steamapps");
            if (!Directory.Exists(steamApps)) continue;
            libraryPaths.Add(steamApps);

            var vdfPath = Path.Combine(steamApps, "libraryfolders.vdf");
            if (!File.Exists(vdfPath)) continue;

            try
            {
                var content = File.ReadAllText(vdfPath);
                foreach (Match match in PathValueRegex().Matches(content))
                {
                    var lib = match.Groups[1].Value.Replace(@"\\", @"\");
                    var libApps = Path.Combine(lib, "steamapps");
                    if (Directory.Exists(libApps))
                    {
                        libraryPaths.Add(libApps);
                    }
                }
            }
            catch
            {
                // Ignore unreadable VDF files.
            }
        }

        foreach (var libApps in libraryPaths)
        {
            IEnumerable<string> manifests;
            try
            {
                manifests = Directory.EnumerateFiles(libApps, "appmanifest_*.acf");
            }
            catch
            {
                continue;
            }

            foreach (var manifest in manifests)
            {
                DiscoveredGame? discovered = null;
                try
                {
                    var text = File.ReadAllText(manifest);
                    var name = MatchField(text, "name");
                    var installDir = MatchField(text, "installdir");
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(installDir))
                    {
                        continue;
                    }

                    if (name.Contains("Proton", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("Steamworks Common Redistributables", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var gameDir = Path.Combine(libApps, "common", installDir);
                    var exeName = FindBestGameExe(gameDir);
                    if (!string.IsNullOrWhiteSpace(exeName))
                    {
                        discovered = new DiscoveredGame(name, exeName, "Steam");
                    }
                }
                catch
                {
                    // Skip malformed manifests.
                }

                if (discovered is not null)
                {
                    yield return discovered;
                }
            }
        }
    }

    private static IEnumerable<DiscoveredGame> ScanEpic()
    {
        if (!OperatingSystem.IsWindows())
        {
            yield break;
        }

        const string manifestsDir = @"C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests";
        if (!Directory.Exists(manifestsDir))
        {
            yield break;
        }

        IEnumerable<string> items;
        try
        {
            items = Directory.EnumerateFiles(manifestsDir, "*.item");
        }
        catch
        {
            yield break;
        }

        foreach (var file in items)
        {
            DiscoveredGame? discovered = null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var root = doc.RootElement;
                var displayName = root.TryGetProperty("DisplayName", out var dn) ? dn.GetString() : null;
                var launchExe = root.TryGetProperty("LaunchExecutable", out var le) ? le.GetString() : null;
                if (!string.IsNullOrWhiteSpace(displayName) && !string.IsNullOrWhiteSpace(launchExe))
                {
                    var proc = Path.GetFileNameWithoutExtension(launchExe);
                    if (!string.IsNullOrWhiteSpace(proc))
                    {
                        discovered = new DiscoveredGame(displayName, proc, "Epic");
                    }
                }
            }
            catch
            {
                // Skip unreadable Epic manifest.
            }

            if (discovered is not null)
            {
                yield return discovered;
            }
        }
    }

    private static string? FindBestGameExe(string gameDir)
    {
        if (!Directory.Exists(gameDir))
        {
            return null;
        }

        try
        {
            var candidates = Directory
                .EnumerateFiles(gameDir, "*.exe", SearchOption.AllDirectories)
                .Select(p => new FileInfo(p))
                .Where(f => !IgnoredExeFragments.Any(frag =>
                    f.Name.Contains(frag, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(f => f.Length)
                .FirstOrDefault();

            return candidates is null ? null : Path.GetFileNameWithoutExtension(candidates.Name);
        }
        catch
        {
            return null;
        }
    }

    private static string? MatchField(string acf, string fieldName)
    {
        var m = Regex.Match(acf, $"\"{Regex.Escape(fieldName)}\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex PathValueRegex();
}
