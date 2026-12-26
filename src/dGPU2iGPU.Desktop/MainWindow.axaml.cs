using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using dGPU2iGPU.Core;
using dGPU2iGPU.Core.Backends;
using dGPU2iGPU.Desktop.Platform;

namespace dGPU2iGPU.Desktop;

public partial class MainWindow : Window
{
    private const string TipJarUrl = "https://tips.ferociious.com";
    private static readonly string[] CommonInputs = ["HDMI1", "HDMI2", "HDMI3", "HDMI4", "DP1", "DP2", "USB-C"];
    private static readonly string[] TvBrands = ["LG webOS (SSAP)", "Samsung Tizen", "Sony Bravia"];

    private readonly string _configPath;
    private readonly AppConfig _config;
    private readonly Action? _onSaved;
    private readonly Func<Task>? _onTestSwitch;
    private readonly ISwitchLog? _log;
    private readonly Action? _onToggleOverlay;
    private readonly Func<bool>? _isOverlayVisible;
    private readonly Action<bool>? _onSetClickThrough;
    private readonly Func<bool>? _isClickThrough;
    private bool _syncingClickThrough;
    private readonly LgTvConfig _workingLgTv;
    private readonly SamsungTizenConfig _workingSamsungTv;
    private readonly SonyBraviaConfig _workingSonyTv;

    public MainWindow() : this(ConfigStore.Load(ConfigStore.DefaultConfigPath()), ConfigStore.DefaultConfigPath())
    {
    }

    public MainWindow(
        AppConfig config,
        string configPath,
        Action? onSaved = null,
        Func<Task>? onTestSwitch = null,
        ISwitchLog? log = null,
        Action? onToggleOverlay = null,
        Func<bool>? isOverlayVisible = null,
        Action<bool>? onSetClickThrough = null,
        Func<bool>? isClickThrough = null)
    {
        InitializeComponent();

        _configPath = configPath;
        _config = config;
        _onSaved = onSaved;
        _onTestSwitch = onTestSwitch;
        _log = log;
        _onToggleOverlay = onToggleOverlay;
        _isOverlayVisible = isOverlayVisible;
        _onSetClickThrough = onSetClickThrough;
        _isClickThrough = isClickThrough;
        BtnKdeShortcut.IsVisible = OperatingSystem.IsLinux();
        _workingLgTv = _config.LgTv is not null
            ? new LgTvConfig
            {
                Host = _config.LgTv.Host,
                Port = _config.LgTv.Port,
                UseTls = _config.LgTv.UseTls,
                ClientKey = _config.LgTv.ClientKey,
                TimeoutMs = _config.LgTv.TimeoutMs,
                InputMap = _config.LgTv.InputMap is not null
                    ? new Dictionary<string, string>(_config.LgTv.InputMap)
                    : null,
            }
            : new LgTvConfig();

        _workingSamsungTv = _config.SamsungTv is not null
            ? new SamsungTizenConfig
            {
                Host = _config.SamsungTv.Host,
                Port = _config.SamsungTv.Port,
                UseTls = _config.SamsungTv.UseTls,
                Token = _config.SamsungTv.Token,
                TimeoutMs = _config.SamsungTv.TimeoutMs,
            }
            : new SamsungTizenConfig();

        _workingSonyTv = _config.SonyBravia is not null
            ? new SonyBraviaConfig
            {
                Host = _config.SonyBravia.Host,
                Psk = _config.SonyBravia.Psk,
                TimeoutMs = _config.SonyBravia.TimeoutMs,
            }
            : new SonyBraviaConfig();

        CmbTvBrand.ItemsSource = TvBrands;
        CmbDGpuInput.ItemsSource = CommonInputs;
        CmbIGpuInput.ItemsSource = CommonInputs;

        LoadConfigToUi();

        RbDdc.IsCheckedChanged += (_, _) => UpdateTvControls();
        RbTv.IsCheckedChanged += (_, _) => UpdateTvControls();
        CmbTvBrand.SelectionChanged += (_, _) => OnTvBrandChanged();
        TglGameWatcher.IsCheckedChanged += (_, _) =>
        {
            var on = TglGameWatcher.IsChecked == true;
            TxtWatchedGames.IsEnabled = on;
            BtnScanGames.IsEnabled = on;
            BtnAddGameExe.IsEnabled = on;
        };
    }

    private int SelectedBrandIndex => Math.Clamp(CmbTvBrand.SelectedIndex, 0, 2);

    private void LoadConfigToUi()
    {
        ModeBadge.Text = $"Active: {_config.ActiveMode.ToDisplayName()}";

        var backend = (_config.InputBackend ?? "ddc").ToLowerInvariant();
        var isTv = backend is "lg-ssap" or "samsung-tizen" or "sony-bravia";
        RbDdc.IsChecked = !isTv;
        RbTv.IsChecked = isTv;

        CmbTvBrand.SelectedIndex = backend switch
        {
            "samsung-tizen" => 1,
            "sony-bravia" => 2,
            _ => 0,
        };

        TxtSonyPsk.Text = _workingSonyTv.Psk;
        CmbDGpuInput.SelectedItem = _config.DGpuInput.ToString();
        CmbIGpuInput.SelectedItem = _config.IGpuInput.ToString();
        TxtHotkey.Text = _config.Hotkey;
        NumDelay.Value = Math.Clamp(_config.DelayBetweenSwitchesMs, 0, 10000);

        TglGameWatcher.IsChecked = _config.EnableGameWatcher;
        TxtWatchedGames.Text = string.Join(", ", _config.WatchedGames);
        TxtWatchedGames.IsEnabled = _config.EnableGameWatcher;
        BtnScanGames.IsEnabled = _config.EnableGameWatcher;
        BtnAddGameExe.IsEnabled = _config.EnableGameWatcher;

        var startupLabel = OperatingSystem.IsWindows() ? "Start with Windows" : "Start on Login";
        TglStartup.OnContent = startupLabel;
        TglStartup.OffContent = startupLabel;
        RefreshStartupState();

        OverlayCard.IsVisible = true;
        TglGpuOverlay.IsChecked = _config.EnableGpuOverlay;
        RefreshOverlayState();

        OnTvBrandChanged();
        UpdateTvControls();
    }

    public void RefreshStartupState()
    {
        TglStartup.IsChecked = PlatformServices.IsStartupEnabled();
    }

    public void RefreshOverlayState()
    {
        TglGpuOverlay.IsChecked = _config.EnableGpuOverlay;
        _syncingClickThrough = true;
        TglOverlayClickThrough.IsChecked = _isClickThrough?.Invoke() == true;
        _syncingClickThrough = false;
        var visible = _isOverlayVisible?.Invoke() == true;
        BtnOverlayToggle.Content = visible ? "Hide" : "Show";
        LblOverlayStatus.Text = visible
            ? $"Native overlay visible · config: {OverlayLauncher.GetSourcesConfigPath()}"
            : $"Hidden · config: {OverlayLauncher.GetSourcesConfigPath()}";
        LblOverlayStatus.Foreground = visible ? Brush.Parse("#34D399") : Brush.Parse("#94A3B8");
    }

    private void OnClickThroughToggled(object? sender, RoutedEventArgs e)
    {
        if (_syncingClickThrough) return;
        _onSetClickThrough?.Invoke(TglOverlayClickThrough.IsChecked == true);
    }

    private async void OnRegisterKdeShortcutClick(object? sender, RoutedEventArgs e)
    {
        BtnKdeShortcut.IsEnabled = false;
        LblKdeShortcutStatus.IsVisible = true;
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
            {
                LblKdeShortcutStatus.Text = "Could not determine executable path.";
                return;
            }

            var hotkey = string.IsNullOrWhiteSpace(TxtHotkey.Text) ? "Ctrl+Shift+G" : TxtHotkey.Text.Trim();
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var appsDir = Path.Combine(home, ".local", "share", "applications");
            Directory.CreateDirectory(appsDir);
            var desktopFile = Path.Combine(appsDir, "dgpu2igpu-toggle.desktop");
            var dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
            var execLine = string.IsNullOrWhiteSpace(dotnetRoot)
                ? $"\"{exe}\" --toggle"
                : $"env DOTNET_ROOT=\"{dotnetRoot}\" \"{exe}\" --toggle";

            await File.WriteAllTextAsync(desktopFile,
                $"[Desktop Entry]\nType=Application\nName=dGPU2iGPU Toggle Display\nExec={execLine}\nNoDisplay=true\n");

            using var proc = Process.Start(new ProcessStartInfo("kwriteconfig6",
                $"--file kglobalshortcutsrc --group services --group dgpu2igpu-toggle.desktop --key _launch \"{hotkey}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (proc is not null) await proc.WaitForExitAsync();

            LblKdeShortcutStatus.Text = $"Registered KDE shortcut ({hotkey}) → {desktopFile}. Log out/in or reload KGlobalAccel if it doesn't activate immediately.";
        }
        catch (Exception ex)
        {
            LblKdeShortcutStatus.Text = $"Failed to register KDE shortcut: {ex.Message}";
        }
        finally
        {
            BtnKdeShortcut.IsEnabled = true;
        }
    }

    private void OnEditOverlayConfigClick(object? sender, RoutedEventArgs e)
    {
        OverlayLauncher.OpenSourcesConfig(_config, _log);
    }

    private void OnOverlayToggleClick(object? sender, RoutedEventArgs e)
    {
        _onToggleOverlay?.Invoke();
        RefreshOverlayState();
    }

    private void OnTvBrandChanged()
    {
        var idx = SelectedBrandIndex;
        TxtTvHost.Text = idx switch
        {
            1 => _workingSamsungTv.Host,
            2 => _workingSonyTv.Host,
            _ => _workingLgTv.Host,
        };

        SonyPskPanel.IsVisible = idx == 2;
        BtnPairTv.IsVisible = idx != 2;

        if (idx == 0)
        {
            LblPairStatus.Text = string.IsNullOrWhiteSpace(_workingLgTv.ClientKey)
                ? "Not paired yet — click Pair TV and accept on your LG TV."
                : $"Paired ({(_workingLgTv.UseTls ? "WSS" : "WS")}:{_workingLgTv.Port})";
            LblPairStatus.Foreground = string.IsNullOrWhiteSpace(_workingLgTv.ClientKey)
                ? Brush.Parse("#94A3B8")
                : Brush.Parse("#34D399");
        }
        else if (idx == 1)
        {
            LblPairStatus.Text = string.IsNullOrWhiteSpace(_workingSamsungTv.Token)
                ? "Not paired yet — click Pair TV and allow on your Samsung TV."
                : $"Paired ({(_workingSamsungTv.UseTls ? "WSS" : "WS")}:{_workingSamsungTv.Port})";
            LblPairStatus.Foreground = string.IsNullOrWhiteSpace(_workingSamsungTv.Token)
                ? Brush.Parse("#94A3B8")
                : Brush.Parse("#34D399");
        }
        else
        {
            LblPairStatus.Text = "Enable IP Control (Pre-Shared Key) in Sony TV Network settings.";
            LblPairStatus.Foreground = Brush.Parse("#94A3B8");
        }
    }

    private void UpdateTvControls()
    {
        var enabled = RbTv.IsChecked == true;
        TvPanel.IsEnabled = enabled;
        LblPairStatus.IsVisible = enabled;
    }

    private async void OnFindTvClick(object? sender, RoutedEventArgs e)
    {
        BtnFindTv.IsEnabled = false;
        BtnPairTv.IsEnabled = false;
        LblPairStatus.Foreground = Brush.Parse("#F1F5F9");
        LblPairStatus.Text = "Scanning LAN for TVs...";

        try
        {
            var ips = await DiscoverTvsAsync(SelectedBrandIndex);
            if (ips.Count == 0)
            {
                LblPairStatus.Foreground = Brush.Parse("#FBBF24");
                LblPairStatus.Text = "No TV found via SSDP. Enter its IP manually.";
            }
            else
            {
                TxtTvHost.Text = ips[0];
                LblPairStatus.Foreground = Brush.Parse("#34D399");
                LblPairStatus.Text = $"Found TV at {ips[0]}.";
            }
        }
        catch
        {
            LblPairStatus.Foreground = Brush.Parse("#F87171");
            LblPairStatus.Text = "Scan failed. Enter your TV IP manually.";
        }
        finally
        {
            BtnFindTv.IsEnabled = true;
            BtnPairTv.IsEnabled = true;
        }
    }

    private async void OnPairTvClick(object? sender, RoutedEventArgs e)
    {
        var host = (TxtTvHost.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(host))
        {
            LblPairStatus.Foreground = Brush.Parse("#FBBF24");
            LblPairStatus.Text = "Enter your TV IP address first.";
            return;
        }

        BtnPairTv.IsEnabled = false;
        BtnSave.IsEnabled = false;
        LblPairStatus.Foreground = Brush.Parse("#F1F5F9");
        LblPairStatus.Text = "Connecting — accept the prompt on your TV...";

        try
        {
            if (SelectedBrandIndex == 1)
            {
                _workingSamsungTv.Host = host;
                _workingSamsungTv.UseTls = true;
                _workingSamsungTv.Port = 8002;
                await new SamsungTizenMonitorInputBackend(_workingSamsungTv).PairAsync();
                LblPairStatus.Foreground = Brush.Parse("#34D399");
                LblPairStatus.Text = $"Paired Samsung TV ({(_workingSamsungTv.UseTls ? "WSS" : "WS")}:{_workingSamsungTv.Port})";
            }
            else
            {
                _workingLgTv.Host = host;
                _workingLgTv.UseTls = true;
                _workingLgTv.Port = 3001;
                try
                {
                    await new LgSsapMonitorInputBackend(_workingLgTv).PairAsync();
                }
                catch (Exception ex) when (ex is WebSocketException or IOException)
                {
                    _workingLgTv.UseTls = false;
                    _workingLgTv.Port = 3000;
                    await new LgSsapMonitorInputBackend(_workingLgTv).PairAsync();
                }

                LblPairStatus.Foreground = Brush.Parse("#34D399");
                LblPairStatus.Text = $"Paired LG TV ({(_workingLgTv.UseTls ? "WSS" : "WS")}:{_workingLgTv.Port})";
            }
        }
        catch (Exception ex)
        {
            LblPairStatus.Foreground = Brush.Parse("#F87171");
            LblPairStatus.Text = $"Pairing failed: {ex.Message}";
        }
        finally
        {
            BtnPairTv.IsEnabled = true;
            BtnSave.IsEnabled = true;
        }
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            _config.DGpuInput = DdcInput.Parse(CmbDGpuInput.SelectedItem?.ToString() ?? "HDMI1");
            _config.IGpuInput = DdcInput.Parse(CmbIGpuInput.SelectedItem?.ToString() ?? "HDMI2");

            if (RbTv.IsChecked == true)
            {
                var host = (TxtTvHost.Text ?? string.Empty).Trim();
                switch (SelectedBrandIndex)
                {
                    case 1:
                        _config.InputBackend = "samsung-tizen";
                        _workingSamsungTv.Host = host;
                        _config.SamsungTv = _workingSamsungTv;
                        break;
                    case 2:
                        _config.InputBackend = "sony-bravia";
                        _workingSonyTv.Host = host;
                        _workingSonyTv.Psk = (TxtSonyPsk.Text ?? string.Empty).Trim();
                        _config.SonyBravia = _workingSonyTv;
                        break;
                    default:
                        _config.InputBackend = "lg-ssap";
                        _workingLgTv.Host = host;
                        _config.LgTv = _workingLgTv;
                        break;
                }
            }
            else
            {
                _config.InputBackend = "ddc";
            }

            _config.Hotkey = (TxtHotkey.Text ?? "Ctrl+Shift+G").Trim();
            _config.DelayBetweenSwitchesMs = (int)(NumDelay.Value ?? 800);
            _config.EnableTopologySwitch = true;
            _config.EnableInputSwitch = true;
            _config.ShowGpuModeInTray = true;
            _config.EnableGameWatcher = TglGameWatcher.IsChecked == true;
            _config.EnableGpuOverlay = TglGpuOverlay.IsChecked == true;
            _config.WatchedGames = (TxtWatchedGames.Text ?? string.Empty)
                .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var errors = _config.Validate();
            if (errors.Count > 0)
            {
                LblPairStatus.IsVisible = true;
                LblPairStatus.Foreground = Brush.Parse("#F87171");
                LblPairStatus.Text = string.Join(" ", errors);
                return;
            }

            ConfigStore.Save(_config, _configPath);
            PlatformServices.SetStartup(TglStartup.IsChecked == true, _log);
            RefreshStartupState();
            RefreshOverlayState();
            _onSaved?.Invoke();
            LblPairStatus.IsVisible = true;
            LblPairStatus.Foreground = Brush.Parse("#34D399");
            LblPairStatus.Text = "Settings saved.";
        }
        catch (Exception ex)
        {
            LblPairStatus.IsVisible = true;
            LblPairStatus.Foreground = Brush.Parse("#F87171");
            LblPairStatus.Text = $"Save failed: {ex.Message}";
        }
    }

    private async void OnScanGamesClick(object? sender, RoutedEventArgs e)
    {
        BtnScanGames.IsEnabled = false;
        LblGameScanStatus.IsVisible = true;
        LblGameScanStatus.Foreground = Brush.Parse("#F1F5F9");
        LblGameScanStatus.Text = "Scanning Steam & Epic Games libraries...";

        try
        {
            var found = await Task.Run(GameLibraryScanner.ScanInstalledGames);
            if (found.Count == 0)
            {
                LblGameScanStatus.Foreground = Brush.Parse("#FBBF24");
                LblGameScanStatus.Text = "No Steam or Epic games found. Use Add .exe... to pick a game manually.";
                return;
            }

            var current = (TxtWatchedGames.Text ?? string.Empty)
                .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
            var existing = new HashSet<string>(current, StringComparer.OrdinalIgnoreCase);

            var added = 0;
            foreach (var g in found)
            {
                if (existing.Add(g.ProcessName))
                {
                    current.Add(g.ProcessName);
                    added++;
                }
            }

            TxtWatchedGames.Text = string.Join(", ", current);
            LblGameScanStatus.Foreground = Brush.Parse("#34D399");
            LblGameScanStatus.Text = added > 0
                ? $"Found {found.Count} installed game(s); added {added} new process(es)."
                : $"Found {found.Count} installed game(s) — all already in your list.";
        }
        catch (Exception ex)
        {
            LblGameScanStatus.Foreground = Brush.Parse("#F87171");
            LblGameScanStatus.Text = $"Scan failed: {ex.Message}";
        }
        finally
        {
            BtnScanGames.IsEnabled = TglGameWatcher.IsChecked == true;
        }
    }

    private async void OnAddGameExeClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select Game Executable",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("Executables") { Patterns = ["*.exe"] },
                FilePickerFileTypes.All,
            ],
        });

        if (files.Count == 0)
        {
            return;
        }

        var current = (TxtWatchedGames.Text ?? string.Empty)
            .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        var existing = new HashSet<string>(current, StringComparer.OrdinalIgnoreCase);

        var added = 0;
        foreach (var file in files)
        {
            var proc = Path.GetFileNameWithoutExtension(file.Name);
            if (!string.IsNullOrWhiteSpace(proc) && existing.Add(proc))
            {
                current.Add(proc);
                added++;
            }
        }

        TxtWatchedGames.Text = string.Join(", ", current);
        LblGameScanStatus.IsVisible = true;
        LblGameScanStatus.Foreground = Brush.Parse("#34D399");
        LblGameScanStatus.Text = added > 0
            ? $"Added {added} game executable(s)."
            : "Selected game(s) already in your list.";
    }

    private void OnTipJarClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(TipJarUrl) { UseShellExecute = true });
        }
        catch
        {
            // Ignore browser launch failures.
        }
    }

    private UpdateInfo? _pendingUpdate;

    private async void OnCheckUpdatesClick(object? sender, RoutedEventArgs e)
    {
        BtnCheckUpdates.IsEnabled = false;
        try
        {
            if (_pendingUpdate is { IsUpdateAvailable: true } pending)
            {
                var installed = await UpdateChecker.DownloadAndInstallAsync(pending, status =>
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => BtnCheckUpdates.Content = status));
                if (installed && Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
                {
                    desktop.Shutdown();
                }
                return;
            }

            BtnCheckUpdates.Content = "Checking...";
            var info = await UpdateChecker.CheckForUpdateAsync();
            if (info.IsUpdateAvailable)
            {
                _pendingUpdate = info;
                BtnCheckUpdates.Content = $"Install v{info.LatestVersion} ↓";
                BtnCheckUpdates.Foreground = Avalonia.Media.Brush.Parse("#34D399");
            }
            else
            {
                BtnCheckUpdates.Content = $"Up to date (v{info.CurrentVersion})";
            }
        }
        catch
        {
            _pendingUpdate = null;
            BtnCheckUpdates.Content = "Check for updates";
        }
        finally
        {
            BtnCheckUpdates.IsEnabled = true;
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private static async Task<IReadOnlyList<string>> DiscoverTvsAsync(int brandIndex)
    {
        var st = brandIndex switch
        {
            1 => "urn:samsung.com:device:RemoteControlReceiver:1",
            2 => "urn:schemas-sony-com:service:ScalarWebAPI:1",
            _ => "urn:lge-com:service:webos-second-screen:1",
        };

        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.EnableBroadcast = true;
        var req = Encoding.ASCII.GetBytes(
            "M-SEARCH * HTTP/1.1\r\n" +
            "HOST: 239.255.255.250:1900\r\n" +
            "MAN: \"ssdp:discover\"\r\n" +
            "MX: 2\r\n" +
            $"ST: {st}\r\n\r\n");
        await udp.SendAsync(req, req.Length, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2.5));
        try
        {
            while (!cts.IsCancellationRequested)
            {
                var res = await udp.ReceiveAsync(cts.Token);
                found.Add(res.RemoteEndPoint.Address.ToString());
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException) { }

        return found.OrderBy(x => x, StringComparer.Ordinal).ToList();
    }
}
