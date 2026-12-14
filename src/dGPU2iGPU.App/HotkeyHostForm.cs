using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using dGPU2iGPU.App.Auth;
using dGPU2iGPU.App.Backends;
using dGPU2iGPU.Core;
using Microsoft.Win32;

namespace dGPU2iGPU.App;

/// <summary>
/// Hidden host for the toggle hotkey plus the Windows 11 monochrome system tray icon.
/// Free tier shows the default "d2i" icon; paid tier shows the live "dG" / "iG" readout.
/// </summary>
public sealed class HotkeyHostForm : Form
{
    private const int HotkeyId = 1;
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;

    private SwitchEngine _engine;
    private readonly AppConfig _config;
    private readonly string _configPath;
    private readonly Func<AppConfig, SwitchEngine> _engineFactory;
    private readonly ISwitchLog _log;
    private readonly AuthService _auth;
    private readonly bool _openSettingsOnStart;
    private HotkeySpec _spec;
    private readonly System.Windows.Forms.Timer _refreshTimer;
    private readonly System.Windows.Forms.Timer _watcherTimer;
    private bool _busy;
    private bool _gameTriggeredSwitch;
    private string? _activeWatchedGame;

    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "dGPU2iGPU";

    // System tray icon: always visible ("d2i" on free tier, live "dG" / "iG" on paid tier).
    private NotifyIcon _tray = null!;
    private ContextMenuStrip _trayMenu = null!;
    private ToolStripMenuItem _statusItem = null!;
    private ToolStripMenuItem _toggleItem = null!;
    private ToolStripMenuItem _startupItem = null!;
    private ToolStripMenuItem _signInItem = null!;
    private ToolStripMenuItem _signOutItem = null!;
    private Icon? _iconDefault;
    private Icon? _iconDGpu;
    private Icon? _iconIGpu;
    private bool _lastLightTaskbar;
    private int _trayClickCount;
    private DateTime _lastTrayClickUtc;

    public HotkeyHostForm(
        SwitchEngine engine,
        AppConfig config,
        string configPath,
        Func<AppConfig, SwitchEngine> engineFactory,
        ISwitchLog log,
        AuthService auth,
        bool openSettingsOnStart = false)
    {
        _engine = engine;
        _config = config;
        _configPath = configPath;
        _engineFactory = engineFactory;
        _log = log;
        _auth = auth;
        _openSettingsOnStart = openSettingsOnStart;
        _spec = HotkeySpec.Parse(config.Hotkey);
        _refreshTimer = new System.Windows.Forms.Timer
        {
            Interval = (int)TimeSpan.FromHours(6).TotalMilliseconds,
        };
        _refreshTimer.Tick += (_, _) => _ = _auth.RefreshAsync();

        _watcherTimer = new System.Windows.Forms.Timer
        {
            Interval = 4000,
        };
        _watcherTimer.Tick += (_, _) => _ = PollGameWatcherAsync();

        Text = "dGPU2iGPU";
        ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(-32000, -32000);
        Size = new Size(1, 1);
        Opacity = 0;

        _engine.ModeChanged += OnModeChanged;
        _auth.Changed += UpdateTray;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SyncActiveGpuFromOs();
        InitializeTray();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!TryRegisterHotkey())
        {
            _log.Error($"Could not register hotkey {_spec}; it may already be in use.");
            BeginInvoke(() =>
            {
                MessageBox.Show(
                    this,
                    $"dGPU2iGPU could not register the hotkey {_spec} because another app is using it. " +
                    $"Edit 'hotkey' in the config file and restart dGPU2iGPU.",
                    "dGPU2iGPU",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                Close();
            });
        }
        else
        {
            _log.Info($"Hotkey host ready: press {_spec} to toggle GPUs. Active: {_engine.CurrentMode.ToDisplayName()}.");
            _refreshTimer.Start();
            _watcherTimer.Start();
            if (_openSettingsOnStart)
            {
                BeginInvoke(OpenSettings);
            }
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotkey && m.WParam.ToInt32() == HotkeyId)
        {
            _ = ToggleAsync();
            return;
        }

        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (IsHandleCreated)
            {
                UnregisterHotKey(Handle, HotkeyId);
            }

            _engine.ModeChanged -= OnModeChanged;
            _auth.Changed -= UpdateTray;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _refreshTimer.Dispose();
            _watcherTimer.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            _trayMenu.Dispose();
            DisposeCachedIcons();
        }

        base.Dispose(disposing);
    }

    private bool TryRegisterHotkey()
    {
        var modifiers = ModNoRepeat;
        if (_spec.Ctrl) modifiers |= ModControl;
        if (_spec.Alt) modifiers |= ModAlt;
        if (_spec.Shift) modifiers |= ModShift;
        if (_spec.Win) modifiers |= ModWin;

        return RegisterHotKey(Handle, HotkeyId, modifiers, ToVirtualKeyCode(_spec.Key));
    }

    private async Task ToggleAsync()
    {
        if (_busy)
        {
            _log.Warn("Toggle ignored: a switch is already running.");
            return;
        }

        _busy = true;
        try
        {
            var result = await _engine.ToggleAsync().ConfigureAwait(true);
            ShowToast(DescribeResult(result));
        }
        catch (Exception ex)
        {
            _log.Error("Hotkey toggle failed.", ex);
            ShowToast("Switch failed. See the log file for details.");
        }
        finally
        {
            _busy = false;
        }
    }

    private static string DescribeResult(SwitchResult result)
    {
        var target = result.TargetMode.ToDisplayName();
        if (result.AlreadyActive)
        {
            return $"Already using the {target}.";
        }

        if (result.Success)
        {
            return $"Switched to the {target}.";
        }

        return result.PartialSuccess
            ? $"Desktop is on the {target}, but the monitor input switch failed.\nSee the log for details."
            : $"Switch to the {target} failed.\nSee the log for details.";
    }

    private void ShowToast(string text)
    {
        var toast = new ToastForm(text, TimeSpan.FromMilliseconds(_config.ToastDurationMs));
        toast.FormClosed += (_, _) => toast.Dispose();
        toast.Show(this);
    }

    private void InitializeTray()
    {
        _statusItem = new ToolStripMenuItem("Not signed in") { Enabled = false };

        _toggleItem = new ToolStripMenuItem($"Toggle Display ({_spec})");
        _toggleItem.Click += (_, _) => _ = ToggleAsync();

        var settingsItem = new ToolStripMenuItem("Settings...");
        settingsItem.Click += (_, _) => OpenSettings();

        var refreshItem = new ToolStripMenuItem("Refresh Now");
        refreshItem.Click += (_, _) =>
        {
            SyncActiveGpuFromOs();
            UpdateTray();
            _ = _auth.RefreshAsync();
        };

        _startupItem = new ToolStripMenuItem("Start with Windows")
        {
            Checked = IsStartupEnabled(),
            CheckOnClick = true,
        };
        _startupItem.Click += (_, _) => SetStartup(_startupItem.Checked);

        _signInItem = new ToolStripMenuItem("Sign in / create account...");
        _signInItem.Click += (_, _) => _ = OpenSignInAsync();

        _signOutItem = new ToolStripMenuItem("Sign out");
        _signOutItem.Click += (_, _) => _auth.SignOut();

        var exitItem = new ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => Application.Exit();

        _trayMenu = GlassTheme.CreateGlassContextMenu();
        _trayMenu.Opening += (_, _) => RefreshTrayMenu();
        _trayMenu.Items.AddRange(
            [
                _statusItem,
                new ToolStripSeparator(),
                _toggleItem,
                settingsItem,
                refreshItem,
                _startupItem,
                new ToolStripSeparator(),
                _signInItem,
                _signOutItem,
                exitItem,
            ]);

        _tray = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            ContextMenuStrip = _trayMenu,
            Text = "dGPU2iGPU",
        };
        _tray.MouseClick += OnTrayMouseClick;
        UpdateTray();
    }

    private void OnModeChanged(GpuMode mode) => UpdateTray();

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (IsHandleCreated)
        {
            BeginInvoke(() =>
            {
                SyncActiveGpuFromOs();
                UpdateTray();
            });
        }
    }

    private void SyncActiveGpuFromOs()
    {
        try
        {
            var detected = WindowsGpuDetector.DetectActiveMode();
            if (detected is { } mode)
            {
                _engine.SyncDetectedMode(mode);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not detect active GPU from OS: {ex.Message}");
        }
    }

    private async Task PollGameWatcherAsync()
    {
        if (_busy || !_config.EnableGameWatcher || _config.WatchedGames.Count == 0)
        {
            return;
        }

        string? runningGame = null;
        foreach (var raw in _config.WatchedGames)
        {
            var name = raw.Trim();
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^4];
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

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
            catch
            {
                // Ignore transient process inspection errors.
            }
        }

        if (runningGame is not null && !_gameTriggeredSwitch)
        {
            _activeWatchedGame = runningGame;
            if (_engine.CurrentMode != GpuMode.DGpu)
            {
                _gameTriggeredSwitch = true;
                _log.Info($"Game Watcher: '{runningGame}' launched — switching to dGPU.");
                await SwitchToModeAsync(GpuMode.DGpu, $"Game '{runningGame}' detected — switched to dGPU.").ConfigureAwait(true);
            }
        }
        else if (runningGame is null && _gameTriggeredSwitch)
        {
            var exitedGame = _activeWatchedGame ?? "game";
            _gameTriggeredSwitch = false;
            _activeWatchedGame = null;
            if (_engine.CurrentMode != GpuMode.IGpu)
            {
                _log.Info($"Game Watcher: '{exitedGame}' exited — reverting to iGPU.");
                await SwitchToModeAsync(GpuMode.IGpu, $"'{exitedGame}' closed — reverted to iGPU.").ConfigureAwait(true);
            }
        }
    }

    private async Task SwitchToModeAsync(GpuMode target, string successToast)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        try
        {
            var result = await _engine.SwitchToAsync(target).ConfigureAwait(true);
            ShowToast(result.Success ? successToast : DescribeResult(result));
        }
        catch (Exception ex)
        {
            _log.Error($"Switch to {target.ToDisplayName()} failed.", ex);
            ShowToast("Switch failed. See the log file for details.");
        }
        finally
        {
            _busy = false;
        }
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color)
        {
            if (IsHandleCreated)
            {
                BeginInvoke(UpdateTray);
            }
        }
    }

    private void UpdateTray()
    {
        var isLight = IsLightTaskbar();
        if (isLight != _lastLightTaskbar)
        {
            DisposeCachedIcons();
            _lastLightTaskbar = isLight;
        }

        _tray.Visible = true;

        var mode = _engine.CurrentMode;
        if (!_config.ShowGpuModeInTray)
        {
            _iconDefault ??= MakeMonochromeTextIcon("d2i", isLight);
            _tray.Icon = _iconDefault;
            _tray.Text = $"dGPU2iGPU ({_spec})";
            return;
        }

        _iconDGpu ??= MakeMonochromeTextIcon("dG", isLight);
        _iconIGpu ??= MakeMonochromeTextIcon("iG", isLight);
        _tray.Icon = mode == GpuMode.IGpu ? _iconIGpu : _iconDGpu;
        _tray.Text = $"dGPU2iGPU: {mode.ToDisplayName()} active ({_spec})";
    }

    private void DisposeCachedIcons()
    {
        _iconDefault?.Dispose();
        _iconDefault = null;
        _iconDGpu?.Dispose();
        _iconDGpu = null;
        _iconIGpu?.Dispose();
        _iconIGpu = null;
    }

    private static bool IsLightTaskbar()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false);
            var val = key?.GetValue("SystemUsesLightTheme");
            return val is int i && i == 1;
        }
        catch
        {
            return false;
        }
    }

    private void OnTrayMouseClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        var now = DateTime.UtcNow;
        var windowMs = Math.Max(SystemInformation.DoubleClickTime, 500);
        if ((now - _lastTrayClickUtc).TotalMilliseconds <= windowMs)
        {
            _trayClickCount++;
        }
        else
        {
            _trayClickCount = 1;
        }

        _lastTrayClickUtc = now;

        if (_trayClickCount >= 3)
        {
            _trayClickCount = 0;
            _ = ToggleAsync();
        }
    }

    private static bool IsStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            return key?.GetValue(StartupValueName) is not null;
        }
        catch
        {
            return false;
        }
    }

    private void SetStartup(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            if (key is null)
            {
                return;
            }

            if (enable)
            {
                var exePath = Environment.ProcessPath ?? Application.ExecutablePath;
                key.SetValue(StartupValueName, $"\"{exePath}\"");
            }
            else
            {
                key.DeleteValue(StartupValueName, false);
            }
        }
        catch (Exception ex)
        {
            _log.Error("Could not update Start with Windows registry setting.", ex);
        }
    }

    private void RefreshTrayMenu()
    {
        _statusItem.Text = $"Active: {_engine.CurrentMode.ToDisplayName()}";
        _startupItem.Checked = IsStartupEnabled();
        _signInItem.Visible = false;
        _signOutItem.Visible = false;
    }

    private void OpenSettings()
    {
        using var dialog = new SettingsForm(_config, _log, () => ToggleAsync());
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            ConfigStore.Save(_config, _configPath);
        }
        catch (Exception ex)
        {
            _log.Error("Could not save settings to config.", ex);
            ShowToast("Could not save settings. See the log for details.");
            return;
        }

        var newSpec = HotkeySpec.Parse(_config.Hotkey);
        if (!newSpec.Equals(_spec))
        {
            if (IsHandleCreated)
            {
                UnregisterHotKey(Handle, HotkeyId);
            }

            var oldSpec = _spec;
            _spec = newSpec;
            if (!TryRegisterHotkey())
            {
                _spec = oldSpec;
                _config.Hotkey = oldSpec.ToString();
                TryRegisterHotkey();
                ShowToast($"Hotkey {newSpec} is already in use; kept {oldSpec}.");
            }
            else
            {
                _toggleItem.Text = $"Toggle Display ({_spec})";
            }
        }

        _engine.ModeChanged -= OnModeChanged;
        _engine = _engineFactory(_config);
        _engine.ModeChanged += OnModeChanged;
        UpdateTray();
        ShowToast("Settings saved.");
    }

    private async Task OpenSignInAsync()
    {
        if (string.IsNullOrWhiteSpace(_config.AuthServerUrl))
        {
            ShowToast("Sign-in is disabled in config (authServerUrl is empty).");
            return;
        }

        using var dialog = new SignInForm();
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            var access = dialog.RegisterMode
                ? await _auth.RegisterAsync(_config.AuthServerUrl, dialog.Email, dialog.Password).ConfigureAwait(true)
                : await _auth.SignInAsync(_config.AuthServerUrl, dialog.Email, dialog.Password).ConfigureAwait(true);
            ShowToast($"Signed in as {access.Email} (plan {access.Plan}).");
        }
        catch (Exception ex)
        {
            _log.Error("Sign-in from tray failed.", ex);
            ShowToast("Sign-in failed. See the log for details.");
        }
    }

    private static Icon MakeMonochromeTextIcon(string text, bool isLightTaskbar)
    {
        var fg = isLightTaskbar
            ? Color.FromArgb(24, 24, 24)
            : Color.FromArgb(255, 255, 255);

        using var bitmap = new Bitmap(64, 64);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.HighQuality;
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.Clear(Color.Transparent);

            using var family = new FontFamily("Segoe UI Semibold");
            using var path = new GraphicsPath();
            using var brush = new SolidBrush(fg);

            path.AddString(text, family, (int)FontStyle.Regular, 64f, PointF.Empty, StringFormat.GenericTypographic);
            var bounds = path.GetBounds();
            if (bounds.Width > 0 && bounds.Height > 0)
            {
                const float maxW = 60f;
                const float maxH = 56f;

                // Use "dG" as the shared reference width so "dG" and "iG" render at the exact same font size.
                using var refPath = new GraphicsPath();
                refPath.AddString("dG", family, (int)FontStyle.Regular, 64f, PointF.Empty, StringFormat.GenericTypographic);
                var refBounds = refPath.GetBounds();
                var refScale = Math.Min(maxW / refBounds.Width, maxH / refBounds.Height);
                var fitScale = Math.Min(maxW / bounds.Width, maxH / bounds.Height);
                var scale = Math.Min(refScale, fitScale);

                var offsetX = (64f - bounds.Width * scale) / 2f - bounds.X * scale;
                var offsetY = (64f - bounds.Height * scale) / 2f - bounds.Y * scale;

                using var matrix = new Matrix();
                matrix.Translate(offsetX, offsetY);
                matrix.Scale(scale, scale);
                path.Transform(matrix);
                graphics.FillPath(brush, path);
            }
        }

        var hicon = bitmap.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(hicon).Clone();
        }
        finally
        {
            DestroyIcon(hicon);
        }
    }

    private static uint ToVirtualKeyCode(string key)
    {
        var keysName = key switch
        {
            "Backspace" => "Back",
            "PageUp" => "Prior",
            "PageDown" => "Next",
            _ when key.Length == 1 && char.IsDigit(key[0]) => "D" + key,
            _ => key,
        };
        return (uint)Enum.Parse<Keys>(keysName);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
