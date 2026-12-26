using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace dGPU2iGPU.Desktop.Overlay;

public sealed class GpuTelemetryService : IDisposable
{
    private const uint ProcessSuspendResume = 0x0800;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr processHandle);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr processHandle);

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int LinuxKill(int pid, int sig);

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(3) };
    private readonly Dictionary<int, (DateTimeOffset Last, List<QueueItem> Rows)> _sourceCache = [];
    private readonly List<int> _suspendedPids = [];
    private readonly object _lock = new();

    private OverlayConfig _config;
    private string _gpuLabel = "dGPU";
    private string _igpuLuid = string.Empty;
    private double _igpuUsedGb;
    private double _igpuTotalGb;
    private int? _igpuUtil;
    private string _igpuMeta = "Radeon";
    private DateTimeOffset _lastIgpu = DateTimeOffset.MinValue;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private bool _paused;

    public event Action<GpuTelemetrySnapshot>? SnapshotUpdated;
    public GpuTelemetrySnapshot? LastSnapshot { get; private set; }
    public bool IsPaused => _paused;
    public OverlayConfig Config => _config;

    public GpuTelemetryService()
    {
        _config = OverlayConfig.Load();
    }

    public void Start()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loopTask = Task.Run(() => PollLoopAsync(token), token);
    }

    public void ReloadConfig()
    {
        lock (_lock)
        {
            _config = OverlayConfig.Load();
            _sourceCache.Clear();
            if (!string.IsNullOrWhiteSpace(_config.GpuLabel))
            {
                _gpuLabel = _config.GpuLabel.Trim();
            }
        }
    }

    public bool TogglePause()
    {
        OverlayConfig cfg;
        lock (_lock) cfg = _config;

        if (!_paused)
        {
            var apps = ParseComputeApps();
            var match = cfg.PauseMatch.Select(m => m.ToLowerInvariant()).Where(m => m.Length > 0).ToList();
            var excludes = cfg.PauseExclude.Select(e => e.ToLowerInvariant()).ToList();

            var targets = match.Count > 0
                ? apps.Where(a => match.Any(k => a.Name.Contains(k, StringComparison.OrdinalIgnoreCase)))
                : apps.Where(a => !excludes.Any(ex => a.Name.Contains(ex, StringComparison.OrdinalIgnoreCase)));

            _suspendedPids.Clear();
            foreach (var app in targets)
            {
                if (SetProcessSuspended(app.Pid, true))
                {
                    _suspendedPids.Add(app.Pid);
                }
            }

            _paused = true;
            WritePauseFlags(cfg.PauseFlagFiles, true);
        }
        else
        {
            ResumeAllInternal(cfg.PauseFlagFiles);
        }

        return _paused;
    }

    private void ResumeAllInternal(IEnumerable<string> flagFiles)
    {
        foreach (var pid in _suspendedPids)
        {
            SetProcessSuspended(pid, false);
        }

        _suspendedPids.Clear();
        _paused = false;
        WritePauseFlags(flagFiles, false);
    }

    public void Dispose()
    {
        if (_paused)
        {
            ResumeAllInternal(_config.PauseFlagFiles);
        }

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _http.Dispose();
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        if (OperatingSystem.IsWindows())
        {
            var detected = DetectGpuLabel();
            lock (_lock)
            {
                _gpuLabel = string.IsNullOrWhiteSpace(_config.GpuLabel) ? detected : _config.GpuLabel.Trim();
            }

            (_igpuLuid, _igpuTotalGb) = FindAmdIgpuInfo();
            if (_igpuTotalGb > 0)
            {
                _igpuMeta = $"0.0/{_igpuTotalGb:0.0}G";
            }
        }

        while (!ct.IsCancellationRequested)
        {
            OverlayConfig cfg;
            string gpuLabel;
            lock (_lock)
            {
                cfg = _config;
                gpuLabel = _gpuLabel;
            }

            var (vramUsedGb, vramTotalGb, util, watts, tempC) = SampleNvidiaSmi();

            if (OperatingSystem.IsLinux() && (DateTimeOffset.UtcNow - _lastIgpu).TotalSeconds >= Math.Max(1.0, cfg.IgpuIntervalS))
            {
                var (lu, lUsedGb, lTotalGb) = SampleLinuxAmdIgpu();
                if (lu.HasValue) _igpuUtil = lu.Value;
                if (lTotalGb > 0)
                {
                    _igpuUsedGb = lUsedGb;
                    _igpuTotalGb = lTotalGb;
                    _igpuMeta = $"{lUsedGb:0.0}/{lTotalGb:0.0}G";
                }
                _lastIgpu = DateTimeOffset.UtcNow;
            }
            else if (!string.IsNullOrEmpty(_igpuLuid) && (DateTimeOffset.UtcNow - _lastIgpu).TotalSeconds >= Math.Max(1.0, cfg.IgpuIntervalS))
            {
                var (iu, dedGb) = SampleIgpu(_igpuLuid);
                if (iu.HasValue) _igpuUtil = iu.Value;
                if (dedGb.HasValue) _igpuUsedGb = dedGb.Value;
                if (dedGb.HasValue && _igpuTotalGb > 0) _igpuMeta = $"{dedGb.Value:0.0}/{_igpuTotalGb:0.0}G";
                _lastIgpu = DateTimeOffset.UtcNow;
            }

            var apps = ParseComputeApps();
            var excludes = cfg.PauseExclude.Select(e => e.ToLowerInvariant()).ToList();
            var nonSys = apps.Where(a => !excludes.Any(ex => a.Name.Contains(ex, StringComparison.OrdinalIgnoreCase))).ToList();
            Dictionary<int, double>? pidUtils = null;
            if (nonSys.Count > 1 && (util >= 2 || vramUsedGb >= cfg.VramBusyGb))
            {
                pidUtils = SamplePidGpuUtil(nonSys.Select(a => a.Pid).ToList());
            }

            var (label, colorKey) = ClassifyWorkload(nonSys, gpuLabel, vramUsedGb, util, cfg, pidUtils);

            var queue = new List<QueueItem>();
            var now = DateTimeOffset.UtcNow;
            var activeSources = cfg.Sources.Where(s => s.Enabled).ToList();
            for (var i = 0; i < activeSources.Count; i++)
            {
                var src = activeSources[i];
                var interval = Math.Max(1.0, src.IntervalS);
                if (!_sourceCache.TryGetValue(i, out var cached) || (now - cached.Last).TotalSeconds >= interval)
                {
                    var rows = await PollSourceAsync(src, ct).ConfigureAwait(false);
                    _sourceCache[i] = (now, rows);
                    queue.AddRange(rows);
                }
                else
                {
                    queue.AddRange(cached.Rows);
                }
            }

            if (queue.Count == 0)
            {
                queue.Add(new QueueItem("Queue empty", "nothing waiting", "idle"));
            }

            var topVramLines = apps
                .Where(a => a.MemMb > 0)
                .Select(a => (Name: CleanProcessDisplayName(a.Name), a.MemMb))
                .GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => (Name: g.Key, MemMb: g.Sum(x => x.MemMb)))
                .OrderByDescending(a => a.MemMb)
                .Take(5)
                .Select(a => a.MemMb >= 1024
                    ? $"{a.Name} · {a.MemMb / 1024.0:0.0}G"
                    : $"{a.Name} · {a.MemMb:0}M");
            var topVramTooltip = string.Join("\n", topVramLines);
            if (string.IsNullOrEmpty(topVramTooltip)) topVramTooltip = "No active GPU processes";

            var topRamTooltip = SampleTopRamTooltip();
            var (sysRamUsedGb, sysRamTotalGb) = SampleSystemRam();

            var snapshot = new GpuTelemetrySnapshot(
                label, colorKey, util, vramUsedGb, vramTotalGb, watts, _igpuUtil, _igpuMeta, queue, _paused,
                _igpuUsedGb, _igpuTotalGb, tempC, topVramTooltip, topRamTooltip, sysRamUsedGb, sysRamTotalGb);
            LastSnapshot = snapshot;
            SnapshotUpdated?.Invoke(snapshot);

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(0.5, cfg.PollIntervalS)), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    private static (double UsedGb, double TotalGb) SampleSystemRam()
    {
        try
        {
            if (OperatingSystem.IsLinux() && File.Exists("/proc/meminfo"))
            {
                double totalKb = 0, availKb = 0;
                foreach (var line in File.ReadLines("/proc/meminfo"))
                {
                    if (line.StartsWith("MemTotal:", StringComparison.Ordinal))
                    {
                        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 2) double.TryParse(parts[1], out totalKb);
                    }
                    else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                    {
                        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 2) double.TryParse(parts[1], out availKb);
                    }
                    if (totalKb > 0 && availKb > 0) break;
                }
                if (totalKb > 0)
                {
                    var totalGb = totalKb / (1024.0 * 1024.0);
                    var usedGb = Math.Max(0, (totalKb - availKb) / (1024.0 * 1024.0));
                    return (usedGb, totalGb);
                }
            }
            else if (OperatingSystem.IsWindows())
            {
                var ms = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
                if (GlobalMemoryStatusEx(ref ms) && ms.ullTotalPhys > 0)
                {
                    var totalGb = ms.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
                    var usedGb = (ms.ullTotalPhys - ms.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0);
                    return (usedGb, totalGb);
                }
            }
        }
        catch { }

        return (0, 0);
    }

    private static string SampleTopRamTooltip()
    {
        try
        {
            var byName = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    var mb = p.WorkingSet64 / (1024.0 * 1024.0);
                    if (mb < 20) continue;
                    var name = CleanProcessDisplayName(p.ProcessName);
                    byName[name] = byName.GetValueOrDefault(name) + mb;
                }
                catch { }
                finally { p.Dispose(); }
            }

            var lines = byName
                .OrderByDescending(kv => kv.Value)
                .Take(5)
                .Select(kv => kv.Value >= 1024
                    ? $"{kv.Key} · {kv.Value / 1024.0:0.0}G"
                    : $"{kv.Key} · {kv.Value:0}M");
            var res = string.Join("\n", lines);
            return string.IsNullOrEmpty(res) ? "No process data" : res;
        }
        catch
        {
            return "No process data";
        }
    }

    private static string CleanProcessDisplayName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "unknown";
        var s = raw.Trim();
        // Strip CLI flags/arguments (Linux nvidia-smi includes full cmdline).
        var spaceIdx = s.IndexOf(' ');
        if (spaceIdx > 0) s = s[..spaceIdx];
        var slashIdx = s.LastIndexOfAny(['/', '\\']);
        if (slashIdx >= 0 && slashIdx < s.Length - 1) s = s[(slashIdx + 1)..];
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        return s.Length > 28 ? s[..28] + "…" : s;
    }

    private static (string Label, string ColorKey) ClassifyWorkload(
        List<(int Pid, string Name, double MemMb)> nonSys,
        string gpuLabel,
        double vramUsedGb,
        int util,
        OverlayConfig cfg,
        Dictionary<int, double>? pidUtils)
    {
        var isBusy = vramUsedGb >= cfg.VramBusyGb || util >= cfg.UtilBusyPct;
        if (nonSys.Count == 0)
        {
            return isBusy ? ($"{gpuLabel} Busy", "purple") : ($"{gpuLabel} Idle", "idle");
        }

        if (!isBusy)
        {
            return ($"{gpuLabel} Idle", "idle");
        }

        if (pidUtils is not null && pidUtils.Count > 0)
        {
            var top = nonSys
                .OrderByDescending(a => pidUtils.GetValueOrDefault(a.Pid, 0.0))
                .ThenByDescending(a => a.MemMb)
                .First();
            if (pidUtils.GetValueOrDefault(top.Pid, 0.0) > 0)
            {
                return LabelForProcess(top.Name, cfg);
            }
        }

        var (lbl, col) = LabelForProcess(nonSys[0].Name, cfg);
        if (nonSys.Count > 1)
        {
            lbl = $"{lbl} +{nonSys.Count - 1}";
        }

        return (lbl, col);
    }

    private static (string Label, string ColorKey) LabelForProcess(string procPath, OverlayConfig cfg)
    {
        foreach (var rule in cfg.Workloads)
        {
            if (!string.IsNullOrWhiteSpace(rule.Match) &&
                procPath.Contains(rule.Match.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return (string.IsNullOrWhiteSpace(rule.Label) ? PrettyProcessName(procPath) : rule.Label, rule.Color);
            }
        }

        return (PrettyProcessName(procPath), "purple");
    }

    private static string PrettyProcessName(string procPath)
    {
        var stem = Path.GetFileNameWithoutExtension(procPath);
        if (string.IsNullOrWhiteSpace(stem)) stem = procPath;
        var clean = stem.Replace('_', ' ').Replace('-', ' ').Trim();
        if (clean.Length == 0) return "GPU App";
        var formatted = char.ToUpperInvariant(clean[0]) + clean[1..];
        return formatted.Length > 20 ? formatted[..20] : formatted;
    }

    private static string DetectGpuLabel()
    {
        var raw = RunNvidiaSmi("name", computeApps: false);
        if (string.IsNullOrWhiteSpace(raw)) return "dGPU";
        var name = raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)[0].Trim();
        foreach (var prefix in new[] { "NVIDIA GeForce ", "NVIDIA ", "GeForce " })
        {
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                name = name[prefix.Length..];
                break;
            }
        }

        return name.Length > 18 ? name[..18].Trim() : name;
    }

    private static (double VramUsedGb, double VramTotalGb, int Util, int Watts, int TempC) SampleNvidiaSmi()
    {
        var raw = RunNvidiaSmi("memory.used,memory.total,utilization.gpu,power.draw,temperature.gpu", computeApps: false);
        if (string.IsNullOrWhiteSpace(raw)) return (0, 0, 0, 0, 0);
        var parts = raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)[0].Split(',');
        if (parts.Length < 4) return (0, 0, 0, 0, 0);

        double.TryParse(parts[0].Trim(), out var usedMb);
        double.TryParse(parts[1].Trim(), out var totalMb);
        double.TryParse(parts[2].Trim(), out var util);
        double.TryParse(parts[3].Trim(), out var watts);
        var tempC = 0;
        if (parts.Length >= 5 && double.TryParse(parts[4].Trim(), out var t)) tempC = (int)Math.Round(t);
        return (usedMb / 1024.0, totalMb / 1024.0, (int)Math.Round(util), (int)Math.Round(watts), tempC);
    }

    private static (int? Util, double UsedGb, double TotalGb) SampleLinuxAmdIgpu()
    {
        try
        {
            const string drm = "/sys/class/drm";
            if (!Directory.Exists(drm)) return (null, 0, 0);
            foreach (var card in Directory.GetDirectories(drm, "card*"))
            {
                var dev = Path.Combine(card, "device");
                var vendorPath = Path.Combine(dev, "vendor");
                if (!File.Exists(vendorPath)) continue;
                var vendor = File.ReadAllText(vendorPath).Trim();
                if (!vendor.Equals("0x1002", StringComparison.OrdinalIgnoreCase)) continue;

                int? util = null;
                var busyPath = Path.Combine(dev, "gpu_busy_percent");
                if (File.Exists(busyPath) && int.TryParse(File.ReadAllText(busyPath).Trim(), out var b))
                {
                    util = b;
                }

                double usedGb = 0, totalGb = 0;
                var usedPath = Path.Combine(dev, "mem_info_vram_used");
                var totalPath = Path.Combine(dev, "mem_info_vram_total");
                if (File.Exists(usedPath) && double.TryParse(File.ReadAllText(usedPath).Trim(), out var uBytes))
                    usedGb = uBytes / (1024.0 * 1024.0 * 1024.0);
                if (File.Exists(totalPath) && double.TryParse(File.ReadAllText(totalPath).Trim(), out var tBytes))
                    totalGb = tBytes / (1024.0 * 1024.0 * 1024.0);

                return (util, usedGb, totalGb);
            }
        }
        catch { }
        return (null, 0, 0);
    }

    private static List<(int Pid, string Name, double MemMb)> ParseComputeApps()
    {
        var raw = RunNvidiaSmi("pid,process_name,used_memory", computeApps: true);
        if (string.IsNullOrWhiteSpace(raw))
        {
            raw = RunNvidiaSmi("pid,process_name", computeApps: true);
        }

        var list = new List<(int Pid, string Name, double MemMb)>();
        foreach (var line in raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(',');
            if (parts.Length >= 2 && int.TryParse(parts[0].Trim(), out var pid))
            {
                double mem = 0;
                if (parts.Length >= 3) double.TryParse(parts[2].Trim(), out mem);
                list.Add((pid, parts[1].Trim(), mem));
            }
        }

        return list.OrderByDescending(x => x.MemMb).ToList();
    }

    private static string RunNvidiaSmi(string query, bool computeApps)
    {
        try
        {
            var flag = computeApps ? "--query-compute-apps=" : "--query-gpu=";
            using var proc = Process.Start(new ProcessStartInfo("nvidia-smi", $"{flag}{query} --format=csv,noheader,nounits")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            });
            if (proc is null) return string.Empty;
            var stdout = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3000);
            return proc.ExitCode == 0 ? stdout.Trim() : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static (string Luid, double DedicatedGb) FindAmdIgpuInfo()
    {
        try
        {
            // Lightweight one-shot CIM lookup for AMD Radeon adapter LUID/RAM (runs only once at startup).
            var ps = "$a = Get-CimInstance Win32_VideoController | Where-Object { $_.PNPDeviceID -like '*VEN_1002*' } | Select-Object -First 1;" +
                     "if ($a) { " +
                     "$m = Get-CimInstance Win32_PerfFormattedData_GPUPerformanceCounters_GPUAdapterMemory | Where-Object { $_.DedicatedUsage -gt 0 } | Sort-Object DedicatedUsage | Select-Object -First 1;" +
                     "if ($m -and $m.Name -match '(luid_0x[0-9A-Fa-f]+_0x[0-9A-Fa-f]+)') { \"$($Matches[1]),$($a.AdapterRAM)\" } }";
            var outStr = RunPowerShell(ps, 5000);
            var parts = outStr.Split(',');
            if (parts.Length == 2 && parts[0].StartsWith("luid_", StringComparison.OrdinalIgnoreCase))
            {
                double.TryParse(parts[1].Trim(), out var ramBytes);
                return (parts[0].Trim(), ramBytes > 0 ? ramBytes / (1024.0 * 1024.0 * 1024.0) : 2.0);
            }
        }
        catch { }

        return (string.Empty, 0);
    }

    private static (int? Util, double? DedicatedGb) SampleIgpu(string luid)
    {
        try
        {
            var ps = $"$l='{luid}';" +
                     "$u=(Get-CimInstance Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine | " +
                     "Where-Object { $_.Name -like \"*$l*\" -and $_.UtilizationPercentage -gt 0 } | " +
                     "Measure-Object -Property UtilizationPercentage -Sum).Sum;" +
                     "if ($null -eq $u) { $u = 0 } else { $u = [int][Math]::Min(100, $u) };" +
                     "$m=Get-CimInstance Win32_PerfFormattedData_GPUPerformanceCounters_GPUAdapterMemory | " +
                     "Where-Object { $_.Name -like \"$l*\" } | Select-Object -First 1;" +
                     "$d=if($m){$m.DedicatedUsage}else{0};" +
                     "\"$u,$d\"";
            var outStr = RunPowerShell(ps, 5000);
            var parts = outStr.Split(',');
            if (parts.Length == 2 && int.TryParse(parts[0].Trim(), out var u) && double.TryParse(parts[1].Trim(), out var d))
            {
                return (u, d / (1024.0 * 1024.0 * 1024.0));
            }
        }
        catch { }

        return (null, null);
    }

    private static Dictionary<int, double> SamplePidGpuUtil(List<int> pids)
    {
        var result = new Dictionary<int, double>();
        if (pids.Count == 0) return result;
        var filter = string.Join("|", pids.Select(p => $"pid_{p}_"));
        var ps = "$m=@{};" +
                 $"Get-CimInstance Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine | " +
                 $"Where-Object {{ $_.UtilizationPercentage -gt 0 -and $_.Name -match '{filter}' }} | " +
                 "ForEach-Object { if ($_.Name -match 'pid_(\\d+)_') { $p=[int]$Matches[1]; $m[$p]=($m[$p]+$_.UtilizationPercentage) } };" +
                 "$m.GetEnumerator() | ForEach-Object { \"$($_.Key),$($_.Value)\" }";
        var outStr = RunPowerShell(ps, 4000);
        foreach (var line in outStr.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(',');
            if (parts.Length == 2 && int.TryParse(parts[0].Trim(), out var pid) && double.TryParse(parts[1].Trim(), out var pct))
            {
                result[pid] = pct;
            }
        }

        return result;
    }

    private static string RunPowerShell(string script, int timeoutMs)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -Command \"{script.Replace("\"", "\\\"")}\"")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            });
            if (proc is null) return string.Empty;
            var stdout = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(timeoutMs);
            return proc.ExitCode == 0 ? stdout.Trim() : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private async Task<List<QueueItem>> PollSourceAsync(QueueSourceConfig src, CancellationToken ct)
    {
        var type = (src.Type ?? string.Empty).ToLowerInvariant().Trim();
        return type switch
        {
            "http_json" => await PollHttpJsonAsync(src, ct).ConfigureAwait(false),
            "http_health" => await PollHttpHealthAsync(src, ct).ConfigureAwait(false),
            "ssh_sqlite" => PollSshSqlite(src),
            _ => [],
        };
    }

    private async Task<List<QueueItem>> PollHttpJsonAsync(QueueSourceConfig src, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(src.Url)) return [];
        var name = string.IsNullOrWhiteSpace(src.Name) ? src.Url : src.Name;
        var mode = (src.Mode ?? "generic").ToLowerInvariant().Trim();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(src.TimeoutS, 0.5, 10)));
            var json = await _http.GetStringAsync(src.Url, cts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (mode == "ai_control" && root.ValueKind == JsonValueKind.Object)
            {
                var running = root.TryGetProperty("running", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString()?.Trim() : null;
                var active = root.TryGetProperty("active", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString()?.Trim() : "idle";
                var dl = root.TryGetProperty("downloads_active", out var d) && d.TryGetInt32(out var dv) ? dv : 0;
                if (!string.IsNullOrEmpty(running))
                {
                    var shortName = running.Split('/').Last();
                    if (shortName.Length > 18) shortName = shortName[..18];
                    return [new QueueItem(name, $"{shortName} (active)", src.Color)];
                }

                if (dl > 0) return [new QueueItem(name, $"downloading ({dl})", src.Color)];
                if (!string.IsNullOrEmpty(active) && active is not ("idle" or "offline")) return [new QueueItem(name, active, src.Color)];
                return [];
            }

            if (mode == "comfyui_queue" && root.ValueKind == JsonValueKind.Object)
            {
                var qRun = root.TryGetProperty("queue_running", out var qr) && qr.ValueKind == JsonValueKind.Array ? qr.GetArrayLength() : 0;
                var qPend = root.TryGetProperty("queue_pending", out var qp) && qp.ValueKind == JsonValueKind.Array ? qp.GetArrayLength() : 0;
                return (qRun > 0 || qPend > 0) ? [new QueueItem(name, $"{qRun} running · {qPend} queued", src.Color)] : [];
            }

            return [];
        }
        catch
        {
            return src.ShowWhenOffline ? [new QueueItem(name, "offline", "red")] : [];
        }
    }

    private async Task<List<QueueItem>> PollHttpHealthAsync(QueueSourceConfig src, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(src.Url)) return [];
        var name = string.IsNullOrWhiteSpace(src.Name) ? src.Url : src.Name;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(src.TimeoutS, 0.5, 10)));
            using var resp = await _http.GetAsync(src.Url, cts.Token).ConfigureAwait(false);
            return resp.IsSuccessStatusCode ? [] : [new QueueItem(name, "offline", "red")];
        }
        catch
        {
            return [new QueueItem(name, "offline", "red")];
        }
    }

    private static List<QueueItem> PollSshSqlite(QueueSourceConfig src)
    {
        if (string.IsNullOrWhiteSpace(src.Host) || string.IsNullOrWhiteSpace(src.DbPath) || string.IsNullOrWhiteSpace(src.Query))
        {
            return [];
        }

        var name = string.IsNullOrWhiteSpace(src.Name) ? src.Host : src.Name;
        var py = $"import json, sqlite3\nc=sqlite3.connect({JsonSerializer.Serialize(src.DbPath)})\nc.row_factory=sqlite3.Row\nprint(json.dumps([dict(r) for r in c.execute({JsonSerializer.Serialize(src.Query)}).fetchall()]))\n";
        try
        {
            using var proc = Process.Start(new ProcessStartInfo("ssh", $"-o BatchMode=yes -o ConnectTimeout=2 {src.Host} \"python3 -\"")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            });
            if (proc is null) return src.ShowWhenOffline ? [new QueueItem(name, "offline", "dim")] : [];
            proc.StandardInput.Write(py);
            proc.StandardInput.Close();
            var stdout = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(5000);
            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                return src.ShowWhenOffline ? [new QueueItem(name, "unreachable", "dim")] : [];
            }

            using var doc = JsonDocument.Parse(stdout.Trim());
            var rows = new List<QueueItem>();
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var row in doc.RootElement.EnumerateArray().Take(6))
                {
                    var vals = row.EnumerateObject()
                        .Select(p => p.Value.ToString().Trim())
                        .Where(v => v.Length > 0)
                        .ToList();
                    if (vals.Count == 0) continue;
                    var idPart = vals[0].Length > 10 ? vals[0][^8..] : vals[0];
                    var statusPart = vals.Count > 1 ? string.Join(" · ", vals.Skip(1)) : string.Empty;
                    if (statusPart.Length > 32) statusPart = statusPart[..32];
                    rows.Add(new QueueItem($"{name} · {idPart}", statusPart, src.Color));
                }
            }

            return rows;
        }
        catch
        {
            return src.ShowWhenOffline ? [new QueueItem(name, "offline", "dim")] : [];
        }
    }

    private static bool SetProcessSuspended(int pid, bool suspend)
    {
        if (OperatingSystem.IsLinux())
        {
            const int sigStop = 19;
            const int sigCont = 18;
            return LinuxKill(pid, suspend ? sigStop : sigCont) == 0;
        }

        if (!OperatingSystem.IsWindows()) return false;
        var handle = OpenProcess(ProcessSuspendResume, false, pid);
        if (handle == IntPtr.Zero) return false;
        try
        {
            var status = suspend ? NtSuspendProcess(handle) : NtResumeProcess(handle);
            return status == 0;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static void WritePauseFlags(IEnumerable<string> paths, bool paused)
    {
        foreach (var raw in paths)
        {
            try
            {
                var p = OverlayConfig.ExpandPath(raw);
                if (paused)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                    File.WriteAllText(p, "paused\n");
                }
                else if (File.Exists(p))
                {
                    File.Delete(p);
                }
            }
            catch { }
        }
    }
}
