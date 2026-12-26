using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using dGPU2iGPU.Core;
using dGPU2iGPU.Desktop.Overlay;
using dGPU2iGPU.Desktop.Platform;

namespace dGPU2iGPU.Desktop;

public partial class App : Application
{
    private string _configPath = string.Empty;
    private AppConfig _config = new();
    private ISwitchLog _log = NullSwitchLog.Instance;
    private SwitchEngine _engine = null!;
    private TrayIcon? _trayIcon;
    private NativeMenuItem? _statusMenuItem;
    private NativeMenuItem? _toggleMenuItem;
    private NativeMenuItem? _overlayMenuItem;
    private NativeMenuItem? _clickThroughMenuItem;
    private NativeMenuItem? _startupMenuItem;
    private NativeMenuItem? _updateMenuItem;
    private UpdateInfo? _pendingUpdate;
    private WindowsGlobalHotkey? _hotkey;
    private DispatcherTimer? _pollTimer;
    private DispatcherTimer? _trayClickTimer;
    private int _trayClickCount;
    private MainWindow? _settingsWindow;
    private GpuTelemetryService? _telemetryService;
    private GpuOverlayWindow? _overlayWindow;
    private CancellationTokenSource? _ipcCts;
    private bool _busy;
    private bool _gameTriggeredSwitch;
    private string? _activeWatchedGame;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            _configPath = ConfigStore.DefaultConfigPath();
            var isFirstRun = !File.Exists(_configPath);
            var logDir = Path.Combine(Path.GetDirectoryName(_configPath)!, "logs");
            _log = new FileSwitchLog(Path.Combine(logDir, $"dgpu2igpu-{DateTime.Now:yyyyMMdd}.log"));
            _config = ConfigStore.Load(_configPath);

            RebuildEngine();
            SyncGpuFromOs();
            InitializeTray(desktop);
            RegisterGlobalHotkey();
            StartIpcServer();
            _ = SilentStartupUpdateCheckAsync();

            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _pollTimer.Tick += async (_, _) => await OnPollTickAsync();
            _pollTimer.Start();

            desktop.ShutdownRequested += (_, _) =>
            {
                _ipcCts?.Cancel();
                _ipcCts?.Dispose();
                _pollTimer?.Stop();
                _hotkey?.Dispose();
                _overlayWindow?.Close();
                _telemetryService?.Dispose();
                _trayIcon?.Dispose();
            };

            _telemetryService = new GpuTelemetryService();
            _telemetryService.Start();
            if (_config.EnableGpuOverlay)
            {
                ShowOverlayWindow();
            }

            if (isFirstRun)
            {
                ShowSettingsWindow();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void RebuildEngine()
    {
        if (_engine is not null)
        {
            _engine.ModeChanged -= OnModeChanged;
        }

        _engine = new SwitchEngine(
            _config,
            PlatformServices.CreateTopologyBackend(),
            PlatformServices.CreateInputBackend(_config, _configPath, _log),
            _log);
        _engine.ModeChanged += OnModeChanged;
    }

    private void RegisterGlobalHotkey()
    {
        _hotkey?.Dispose();
        if (!OperatingSystem.IsWindows()) return;

        if (HotkeySpec.TryParse(_config.Hotkey, out var spec))
        {
            _hotkey = new WindowsGlobalHotkey(spec, _log);
            _hotkey.Pressed += () => Dispatcher.UIThread.Post(() => _ = ToggleAsync());
        }
        else
        {
            _log.Warn($"Could not parse hotkey '{_config.Hotkey}'.");
        }
    }

    private void InitializeTray(IClassicDesktopStyleApplicationLifetime desktop)
    {
        _statusMenuItem = new NativeMenuItem($"Active: {_engine.CurrentMode.ToDisplayName()}") { IsEnabled = false };

        _toggleMenuItem = new NativeMenuItem($"Toggle Display ({_config.Hotkey})");
        _toggleMenuItem.Click += (_, _) => _ = ToggleAsync();

        var settingsItem = new NativeMenuItem("Settings...");
        settingsItem.Click += (_, _) => ShowSettingsWindow();

        _overlayMenuItem = new NativeMenuItem
        {
            ToggleType = NativeMenuItemToggleType.None,
        };
        RefreshOverlayMenuItem();
        _overlayMenuItem.Click += (_, _) => ToggleOverlayWindow();

        _clickThroughMenuItem = new NativeMenuItem
        {
            Header = "Overlay Click-Through",
            ToggleType = NativeMenuItemToggleType.None,
        };
        _clickThroughMenuItem.Click += (_, _) =>
        {
            if (_overlayWindow is null) return;
            _overlayWindow.SetClickThrough(!_overlayWindow.IsClickThrough);
            RefreshOverlayMenuItem();
        };

        _startupMenuItem = new NativeMenuItem
        {
            // Win32 tray menus ignore CheckBox marks; Windows gets a ✓ in the header instead.
            ToggleType = OperatingSystem.IsWindows() ? NativeMenuItemToggleType.None : NativeMenuItemToggleType.CheckBox,
        };
        RefreshStartupMenuItem();
        _startupMenuItem.Click += (_, _) =>
        {
            var next = !PlatformServices.IsStartupEnabled();
            PlatformServices.SetStartup(next, _log);
            RefreshStartupMenuItem();
            _settingsWindow?.RefreshStartupState();
        };

        _updateMenuItem = new NativeMenuItem("Check for Updates");
        _updateMenuItem.Click += (_, _) => _ = CheckOrInstallUpdateFromTrayAsync(desktop);

        var exitItem = new NativeMenuItem("Exit");
        exitItem.Click += (_, _) => desktop.Shutdown();

        var menu = new NativeMenu();
        menu.Items.Add(_statusMenuItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(_toggleMenuItem);
        menu.Items.Add(settingsItem);
        if (_overlayMenuItem is not null)
        {
            menu.Items.Add(_overlayMenuItem);
        }
        if (_clickThroughMenuItem is not null)
        {
            menu.Items.Add(_clickThroughMenuItem);
        }

        menu.Items.Add(_startupMenuItem);
        menu.Items.Add(_updateMenuItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(exitItem);

        _trayIcon = new TrayIcon
        {
            ToolTipText = $"{_engine.CurrentMode.ToDisplayName()} active ({_config.Hotkey})",
            Menu = menu,
            IsVisible = true,
        };
        _trayClickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _trayClickTimer.Tick += (_, _) =>
        {
            _trayClickTimer.Stop();
            var count = _trayClickCount;
            _trayClickCount = 0;
            if (count >= 1 && count < 3)
            {
                ShowSettingsWindow();
            }
        };

        _trayIcon.Clicked += (_, _) =>
        {
            _trayClickCount++;
            if (_trayClickCount >= 3)
            {
                _trayClickTimer.Stop();
                _trayClickCount = 0;
                _ = ToggleAsync();
                return;
            }

            _trayClickTimer.Stop();
            _trayClickTimer.Start();
        };
        UpdateTrayVisuals();
    }

    private void ShowSettingsWindow()
    {
        if (_settingsWindow is not null)
        {
            _settingsWindow.RefreshStartupState();
            _settingsWindow.RefreshOverlayState();
            _settingsWindow.Show();
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new MainWindow(
            _config,
            _configPath,
            OnSettingsSaved,
            () => ToggleAsync(),
            _log,
            onToggleOverlay: ToggleOverlayWindow,
            isOverlayVisible: () => _overlayWindow?.IsVisible == true,
            onSetClickThrough: enable =>
            {
                if (_overlayWindow is null) return;
                _overlayWindow.SetClickThrough(enable);
                RefreshOverlayMenuItem();
            },
            isClickThrough: () => _overlayWindow?.IsClickThrough == true);
        _settingsWindow.Closing += (_, e) =>
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime)
            {
                e.Cancel = true;
                _settingsWindow.Hide();
            }
        };
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void OnSettingsSaved()
    {
        RebuildEngine();
        RegisterGlobalHotkey();
        RefreshStartupMenuItem();
        RefreshOverlayMenuItem();
        if (_toggleMenuItem is not null)
        {
            _toggleMenuItem.Header = $"Toggle Display ({_config.Hotkey})";
        }

        UpdateTrayVisuals();
    }

    private void ShowOverlayWindow()
    {
        if (_telemetryService is null) return;
        if (_overlayWindow is null)
        {
            _overlayWindow = new GpuOverlayWindow(_telemetryService);
            _overlayWindow.ToggleDisplayRequested += () => _ = ToggleAsync();
            _overlayWindow.HiddenByUser += () =>
            {
                _config.EnableGpuOverlay = false;
                try { ConfigStore.Save(_config, _configPath); } catch { }
                RefreshOverlayMenuItem();
                _settingsWindow?.RefreshOverlayState();
            };
        }

        _overlayWindow.SetActiveGpuMode(_engine.CurrentMode);
        _overlayWindow.Show();
        RefreshOverlayMenuItem();
        _settingsWindow?.RefreshOverlayState();
    }

    private void ToggleOverlayWindow()
    {
        if (_overlayWindow?.IsVisible == true)
        {
            _overlayWindow.Hide();
            _config.EnableGpuOverlay = false;
        }
        else
        {
            _config.EnableGpuOverlay = true;
            ShowOverlayWindow();
        }

        try { ConfigStore.Save(_config, _configPath); } catch { }
        RefreshOverlayMenuItem();
        _settingsWindow?.RefreshOverlayState();
    }

    private void RefreshOverlayMenuItem()
    {
        if (_overlayMenuItem is not null)
        {
            var visible = _overlayWindow?.IsVisible == true;
            _overlayMenuItem.IsChecked = visible;
            _overlayMenuItem.Header = visible ? "✓ GPU Overlay" : "GPU Overlay";
        }
        if (_clickThroughMenuItem is not null)
        {
            var ct = _overlayWindow?.IsClickThrough == true;
            _clickThroughMenuItem.IsChecked = ct;
            _clickThroughMenuItem.Header = ct ? "✓ Overlay Click-Through" : "Overlay Click-Through";
        }
    }

    private void RefreshStartupMenuItem()
    {
        if (_startupMenuItem is null) return;
        var enabled = PlatformServices.IsStartupEnabled();
        var label = OperatingSystem.IsWindows() ? "Start with Windows" : "Start on Login";
        _startupMenuItem.IsChecked = enabled;
        _startupMenuItem.Header = OperatingSystem.IsWindows() && enabled ? $"✓ {label}" : label;
    }

    private void OnModeChanged(GpuMode mode)
    {
        try
        {
            ConfigStore.Save(_config, _configPath);
        }
        catch { }

        Dispatcher.UIThread.Post(UpdateTrayVisuals);
    }

    private void StartIpcServer()
    {
        _ipcCts = new CancellationTokenSource();
        var ct = _ipcCts.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        Program.IpcPipeName,
                        PipeDirection.In,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    using var reader = new StreamReader(server);
                    var line = (await reader.ReadLineAsync(ct).ConfigureAwait(false))?.Trim();
                    if (string.Equals(line, "toggle", StringComparison.OrdinalIgnoreCase))
                    {
                        Dispatcher.UIThread.Post(() => _ = ToggleAsync());
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    try { await Task.Delay(500, ct).ConfigureAwait(false); } catch { break; }
                }
            }
        }, ct);
    }

    private async Task SilentStartupUpdateCheckAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            var info = await UpdateChecker.CheckForUpdateAsync().ConfigureAwait(false);
            if (info.IsUpdateAvailable)
            {
                _pendingUpdate = info;
                Dispatcher.UIThread.Post(() =>
                {
                    if (_updateMenuItem is not null)
                    {
                        _updateMenuItem.Header = $"Install Update v{info.LatestVersion}";
                    }
                    _overlayWindow?.ShowWarning($"dGPU2iGPU v{info.LatestVersion} available — update from tray menu", 6000);
                });
            }
        }
        catch { }
    }

    private async Task CheckOrInstallUpdateFromTrayAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (_updateMenuItem is null) return;
        try
        {
            if (_pendingUpdate is { IsUpdateAvailable: true } pending)
            {
                _updateMenuItem.Header = $"Updating to v{pending.LatestVersion}...";
                var installed = await UpdateChecker.DownloadAndInstallAsync(pending, status =>
                    Dispatcher.UIThread.Post(() => _overlayWindow?.ShowWarning(status, 6000)));
                if (installed)
                {
                    desktop.Shutdown();
                }
                return;
            }

            _updateMenuItem.Header = "Checking for Updates...";
            var info = await UpdateChecker.CheckForUpdateAsync();
            if (info.IsUpdateAvailable)
            {
                _pendingUpdate = info;
                _updateMenuItem.Header = $"Install Update v{info.LatestVersion}";
                _overlayWindow?.ShowWarning($"Update v{info.LatestVersion} available — click tray menu to install", 6000);
            }
            else
            {
                _updateMenuItem.Header = $"Up to Date (v{info.CurrentVersion})";
                _overlayWindow?.ShowWarning($"dGPU2iGPU v{info.CurrentVersion} is up to date", 3000);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Update check failed: {ex.Message}");
            _updateMenuItem.Header = "Check for Updates";
        }
    }

    private void SyncGpuFromOs()
    {
        var detected = PlatformServices.DetectActiveGpu();
        if (detected is { } mode)
        {
            _engine.SyncDetectedMode(mode);
        }
    }

    private async Task ToggleAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            if (_engine.CurrentMode == GpuMode.DGpu &&
                _telemetryService?.LastSnapshot is { } snap &&
                snap.VramUsedGb >= _telemetryService.Config.VramBusyGb)
            {
                var warnMsg = $"Warning: {snap.Label} using {snap.VramUsedGb:0.0}G VRAM";
                _log.Warn($"Switching from dGPU while {snap.Label} is using {snap.VramUsedGb:0.0}G VRAM.");
                if (_trayIcon is not null)
                {
                    _trayIcon.ToolTipText = warnMsg;
                }
                _overlayWindow?.ShowWarning(warnMsg);
            }

            await _engine.ToggleAsync();
            UpdateTrayVisuals();
        }
        catch (Exception ex)
        {
            _log.Error("Toggle failed.", ex);
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task OnPollTickAsync()
    {
        SyncGpuFromOs();

        if (_busy || !_config.EnableGameWatcher || _config.WatchedGames.Count == 0)
        {
            return;
        }

        string? runningGame = null;
        foreach (var raw in _config.WatchedGames)
        {
            var name = raw.Trim();
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            if (string.IsNullOrWhiteSpace(name)) continue;

            try
            {
                var procs = Process.GetProcessesByName(name);
                var found = procs.Length > 0;
                foreach (var p in procs) p.Dispose();
                if (found)
                {
                    runningGame = name;
                    break;
                }
            }
            catch { }
        }

        if (runningGame is not null && !_gameTriggeredSwitch)
        {
            _activeWatchedGame = runningGame;
            if (_engine.CurrentMode != GpuMode.DGpu)
            {
                _gameTriggeredSwitch = true;
                _busy = true;
                try { await _engine.SwitchToAsync(GpuMode.DGpu); }
                finally { _busy = false; UpdateTrayVisuals(); }
            }
        }
        else if (runningGame is null && _gameTriggeredSwitch)
        {
            _gameTriggeredSwitch = false;
            _activeWatchedGame = null;
            if (_engine.CurrentMode != GpuMode.IGpu)
            {
                _busy = true;
                try { await _engine.SwitchToAsync(GpuMode.IGpu); }
                finally { _busy = false; UpdateTrayVisuals(); }
            }
        }
    }

    private void UpdateTrayVisuals()
    {
        var mode = _engine.CurrentMode;
        if (_statusMenuItem is not null)
        {
            _statusMenuItem.Header = $"Active: {mode.ToDisplayName()}";
        }

        if (_trayIcon is not null)
        {
            _trayIcon.ToolTipText = $"{mode.ToDisplayName()} active ({_config.Hotkey})";
            _trayIcon.Icon = RenderTextTrayIcon(mode == GpuMode.IGpu ? "iG" : "dG");
        }

        _overlayWindow?.SetActiveGpuMode(mode);
    }

    private static WindowIcon RenderTextTrayIcon(string text)
    {
        const int size = 64;
        using var rtb = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
        using (var ctx = rtb.CreateDrawingContext(true))
        {
            var typeface = new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);
            var ft = new FormattedText(
                text,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                typeface,
                42,
                Brushes.White);

            var x = (size - ft.Width) / 2.0;
            var y = (size - ft.Height) / 2.0;
            ctx.DrawText(ft, new Point(x, y));
        }

        using var ms = new MemoryStream();
        rtb.Save(ms);
        ms.Position = 0;
        return new WindowIcon(ms);
    }
}
