using System.Reflection;
using dGPU2iGPU.Core;
using dGPU2iGPU.Core.Backends;
using dGPU2iGPU.Linux.Backends;

namespace dGPU2iGPU.Linux;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args.Contains("--help") || args.Contains("-h"))
        {
            PrintHelp();
            return 0;
        }

        if (args.Contains("--version"))
        {
            var version = typeof(Program).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? typeof(Program).Assembly.GetName().Version?.ToString(3)
                ?? "0.2.0";
            Console.WriteLine($"dgpu2igpu {version}");
            return 0;
        }

        string? customConfigPath = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--config")
            {
                if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                {
                    Console.Error.WriteLine("--config requires a file path.");
                    return 2;
                }
                customConfigPath = args[++i];
            }
        }

        var dryRun = args.Contains("--dry-run");
        var printConfig = args.Contains("--print-config");
        var detectDdc = args.Contains("--detect-ddc");
        var detectDisplays = args.Contains("--detect-displays");
        var showHistory = args.Contains("--history");
        var toIgpu = args.Contains("--to-igpu");
        var toDgpu = args.Contains("--to-dgpu");
        var toggle = args.Contains("--toggle");

        if (detectDdc)
        {
            try
            {
                var (exitCode, stdout, stderr) = await DdcUtilMonitorInputBackend.DetectAsync();
                if (!string.IsNullOrWhiteSpace(stdout)) Console.WriteLine(stdout.TrimEnd());
                if (!string.IsNullOrWhiteSpace(stderr)) Console.Error.WriteLine(stderr.TrimEnd());
                return exitCode;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"ddcutil not available: {ex.Message}");
                return 1;
            }
        }

        if (detectDisplays)
        {
            try
            {
                var (exitCode, stdout, stderr) = await LinuxTopologyBackend.DetectDisplaysAsync();
                if (!string.IsNullOrWhiteSpace(stdout)) Console.WriteLine(stdout.TrimEnd());
                if (!string.IsNullOrWhiteSpace(stderr)) Console.Error.WriteLine(stderr.TrimEnd());
                return exitCode;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Display detection failed: {ex.Message}");
                return 1;
            }
        }

        var configPath = customConfigPath ?? ConfigStore.DefaultConfigPath();
        var configDir = Path.GetDirectoryName(configPath) ?? ConfigStore.DefaultDirectory();
        var historyPath = Path.Combine(configDir, "history.json");

        var config = ConfigStore.Load(configPath);
        if (!File.Exists(configPath))
        {
            ConfigStore.Save(config, configPath);
        }
        var historyStore = new SwitchHistoryStore(historyPath);

        if (printConfig)
        {
            Console.WriteLine($"Config: {configPath}");
            Console.WriteLine(config);
            return 0;
        }

        if (showHistory)
        {
            var entries = historyStore.Load();
            if (entries.Count == 0)
            {
                Console.WriteLine("No switch history recorded yet.");
                return 0;
            }

            foreach (var e in entries.TakeLast(20))
            {
                var status = e.Success ? "OK" : $"ERR ({e.ErrorSummary})";
                Console.WriteLine($"{e.TimestampUtc:yyyy-MM-dd HH:mm:ss}Z  {e.PreviousMode.ToDisplayName()} -> {e.TargetMode.ToDisplayName()}  {e.ElapsedMs}ms  {status}");
            }
            return 0;
        }

        if (!toIgpu && !toDgpu && !toggle)
        {
            PrintHelp();
            return 1;
        }

        var iGpuOut = Environment.GetEnvironmentVariable("DGPU2IGPU_IGPU_OUTPUT") ?? string.Empty;
        var dGpuOut = Environment.GetEnvironmentVariable("DGPU2IGPU_DGPU_OUTPUT") ?? string.Empty;

        ITopologyBackend topology = dryRun || string.IsNullOrWhiteSpace(iGpuOut) || string.IsNullOrWhiteSpace(dGpuOut)
            ? new NoOpTopologyBackend()
            : new LinuxTopologyBackend(iGpuOut, dGpuOut);

        IMonitorInputBackend input = dryRun
            ? new NoOpMonitorInputBackend()
            : new DdcUtilMonitorInputBackend();

        var engine = new SwitchEngine(config, topology, input);
        if (!dryRun)
        {
            engine.ModeChanged += _ => ConfigStore.Save(config, configPath);
        }

        var result = toggle
            ? await engine.ToggleAsync()
            : await engine.SwitchToAsync(toIgpu ? GpuMode.IGpu : GpuMode.DGpu);

        if (!dryRun && !result.AlreadyActive)
        {
            historyStore.Append(SwitchHistoryEntry.FromResult(result));
        }

        if (result.AlreadyActive)
        {
            Console.WriteLine($"Already on {result.TargetMode.ToDisplayName()}.");
            return 0;
        }

        if (result.Success)
        {
            Console.WriteLine($"{(dryRun ? "[dry-run] " : "")}Switched {result.PreviousMode.ToDisplayName()} -> {result.TargetMode.ToDisplayName()} in {result.Elapsed.TotalMilliseconds:F0} ms.");
            return 0;
        }

        Console.Error.WriteLine($"Switch failed: {string.Join("; ", result.Errors)}");
        return 1;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
dgpu2igpu (Linux CLI) — offload desktop between dGPU and iGPU

Usage:
  dgpu2igpu --toggle [--dry-run]       Toggle between dGPU and iGPU
  dgpu2igpu --to-igpu [--dry-run]      Switch to iGPU
  dgpu2igpu --to-dgpu [--dry-run]      Switch to dGPU
  dgpu2igpu --config <path> ...        Use a custom config file
  dgpu2igpu --print-config             Show active config and path
  dgpu2igpu --history                  Show recent switch history
  dgpu2igpu --detect-ddc               Run 'ddcutil detect' to inspect monitors
  dgpu2igpu --detect-displays          List outputs via kscreen-doctor or xrandr
  dgpu2igpu --version                  Print version

Environment (for topology switching):
  DGPU2IGPU_IGPU_OUTPUT   Display output name on iGPU (e.g. HDMI-A-1)
  DGPU2IGPU_DGPU_OUTPUT   Display output name on dGPU (e.g. DP-1)
""");
    }
}
