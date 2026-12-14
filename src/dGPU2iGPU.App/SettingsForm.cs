using System.Diagnostics;
using System.Net.WebSockets;
using dGPU2iGPU.App.Backends;
using dGPU2iGPU.Core;
using dGPU2iGPU.Core.Backends;

namespace dGPU2iGPU.App;

/// <summary>
/// Setup and settings dialog for configuring display backend (DDC/CI monitor or LG webOS TV),
/// HDMI/DP input mapping, hotkey, and switch timing without hand-editing JSON.
/// </summary>
public sealed class SettingsForm : Form
{
    private const string TipJarUrl = "https://tips.ferociious.com";
    private static readonly string[] CommonInputs = ["HDMI1", "HDMI2", "HDMI3", "HDMI4", "DP1", "DP2", "USB-C"];

    private readonly AppConfig _config;
    private readonly ISwitchLog _log;
    private readonly Func<Task>? _onTestSwitch;

    private readonly RadioButton _rbDdc;
    private readonly RadioButton _rbLg;
    private readonly TextBox _txtLgHost;
    private readonly Button _btnFindLg;
    private readonly Button _btnPairLg;
    private readonly Label _lblPairStatus;
    private readonly ComboBox _cmbDGpuInput;
    private readonly ComboBox _cmbIGpuInput;
    private readonly TextBox _txtHotkey;
    private readonly NumericUpDown _numDelay;
    private readonly CheckBox _chkTopology;
    private readonly CheckBox _chkInput;
    private readonly CheckBox _chkShowGpuModeInTray;
    private readonly CheckBox _chkGameWatcher;
    private readonly TextBox _txtWatchedGames;
    private readonly Button _btnTestSwitch;
    private readonly Button _btnSave;

    private LgTvConfig _workingLgTv;

    public SettingsForm(AppConfig config, ISwitchLog log, Func<Task>? onTestSwitch = null)
    {
        _config = config;
        _log = log;
        _onTestSwitch = onTestSwitch;
        _workingLgTv = config.LgTv is not null
            ? new LgTvConfig
            {
                Host = config.LgTv.Host,
                Port = config.LgTv.Port,
                UseTls = config.LgTv.UseTls,
                ClientKey = config.LgTv.ClientKey,
                TimeoutMs = config.LgTv.TimeoutMs,
                InputMap = config.LgTv.InputMap is not null
                    ? new Dictionary<string, string>(config.LgTv.InputMap)
                    : null,
            }
            : new LgTvConfig();

        Text = "dGPU2iGPU Settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(440, 515);
        Font = new Font("Segoe UI", 9.5f);

        var y = 16;

        var lblBackend = new Label { Text = "Display Input Backend", Location = new Point(16, y), AutoSize = true, Font = new Font(Font, FontStyle.Bold) };
        y += 24;

        _rbDdc = new RadioButton { Text = "Monitor (DDC/CI)", Location = new Point(20, y), AutoSize = true };
        _rbLg = new RadioButton { Text = "LG webOS TV (SSAP WebSocket)", Location = new Point(170, y), AutoSize = true };
        var isLg = string.Equals(config.InputBackend, "lg-ssap", StringComparison.OrdinalIgnoreCase);
        _rbDdc.Checked = !isLg;
        _rbLg.Checked = isLg;
        _rbDdc.CheckedChanged += (_, _) => UpdateLgControlsEnabled();
        _rbLg.CheckedChanged += (_, _) => UpdateLgControlsEnabled();
        y += 30;

        var lblHost = new Label { Text = "LG TV IP:", Location = new Point(20, y + 3), AutoSize = true };
        _txtLgHost = new TextBox { Text = _workingLgTv.Host, Location = new Point(95, y), Width = 145, PlaceholderText = "192.168.1.50" };
        _btnFindLg = new Button { Text = "Find TV", Location = new Point(248, y - 1), Width = 80, Height = 26 };
        _btnFindLg.Click += async (_, _) => await FindLgAsync().ConfigureAwait(true);
        _btnPairLg = new Button { Text = "Pair TV", Location = new Point(334, y - 1), Width = 86, Height = 26 };
        _btnPairLg.Click += async (_, _) => await PairLgAsync().ConfigureAwait(true);
        y += 30;

        _lblPairStatus = new Label
        {
            Text = string.IsNullOrWhiteSpace(_workingLgTv.ClientKey)
                ? "Not paired yet — click Pair TV and accept on your TV."
                : $"Paired ({(_workingLgTv.UseTls ? "WSS" : "WS")}:{_workingLgTv.Port})",
            Location = new Point(95, y),
            Width = 325,
            Height = 20,
            ForeColor = string.IsNullOrWhiteSpace(_workingLgTv.ClientKey) ? GlassTheme.TextMuted : GlassTheme.Success,
        };
        y += 30;

        var lblInputs = new Label { Text = "GPU Display Inputs", Location = new Point(16, y), AutoSize = true, Font = new Font(Font, FontStyle.Bold) };
        y += 26;

        var lblDGpu = new Label { Text = "dGPU Input:", Location = new Point(20, y + 3), AutoSize = true };
        _cmbDGpuInput = CreateInputCombo(config.DGpuInput.ToString(), new Point(120, y));
        var lblIGpu = new Label { Text = "iGPU Input:", Location = new Point(225, y + 3), AutoSize = true };
        _cmbIGpuInput = CreateInputCombo(config.IGpuInput.ToString(), new Point(310, y));
        y += 38;

        var lblBehavior = new Label { Text = "Hotkey & Switching", Location = new Point(16, y), AutoSize = true, Font = new Font(Font, FontStyle.Bold) };
        y += 26;

        var lblHotkey = new Label { Text = "Hotkey:", Location = new Point(20, y + 3), AutoSize = true };
        _txtHotkey = new TextBox { Text = config.Hotkey, Location = new Point(120, y), Width = 115 };
        var lblDelay = new Label { Text = "Delay (ms):", Location = new Point(245, y + 3), AutoSize = true };
        _numDelay = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 10000,
            Increment = 100,
            Value = Math.Clamp(config.DelayBetweenSwitchesMs, 0, 10000),
            Location = new Point(320, y),
            Width = 80,
        };
        y += 34;

        _chkTopology = new CheckBox
        {
            Text = "Switch Windows display topology (DisplaySwitch)",
            Checked = config.EnableTopologySwitch,
            Location = new Point(20, y),
            AutoSize = true,
        };
        y += 26;

        _chkInput = new CheckBox
        {
            Text = "Switch monitor / TV input",
            Checked = config.EnableInputSwitch,
            Location = new Point(20, y),
            AutoSize = true,
        };
        y += 26;

        _chkShowGpuModeInTray = new CheckBox
        {
            Text = "Show live GPU mode (dG / iG) in tray icon (uncheck for d2i)",
            Checked = config.ShowGpuModeInTray,
            Location = new Point(20, y),
            AutoSize = true,
        };
        y += 32;

        var lblGames = new Label { Text = "Game Auto-Switcher", Location = new Point(16, y), AutoSize = true, Font = new Font(Font, FontStyle.Bold) };
        y += 24;

        _chkGameWatcher = new CheckBox
        {
            Text = "Auto-switch to dGPU when these games launch (revert on exit)",
            Checked = config.EnableGameWatcher,
            Location = new Point(20, y),
            AutoSize = true,
        };
        _chkGameWatcher.CheckedChanged += (_, _) => _txtWatchedGames.Enabled = _chkGameWatcher.Checked;
        y += 26;

        _txtWatchedGames = new TextBox
        {
            Text = string.Join(", ", config.WatchedGames),
            Location = new Point(20, y),
            Width = 400,
            PlaceholderText = "Process names, e.g. Cyberpunk2077, eldenring, cs2",
            Enabled = config.EnableGameWatcher,
        };
        y += 38;

        var lnkCoffee = new LinkLabel
        {
            Text = "Buy me a coffee ♥",
            Location = new Point(16, y + 6),
            AutoSize = true,
        };
        lnkCoffee.LinkClicked += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(TipJarUrl) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _log.Error("Could not open tip jar URL.", ex);
            }
        };

        _btnTestSwitch = new Button
        {
            Text = "Test Switch",
            Location = new Point(150, y),
            Width = 92,
            Height = 30,
            Visible = _onTestSwitch is not null,
        };
        _btnTestSwitch.Click += async (_, _) =>
        {
            if (_onTestSwitch is null) return;
            _btnTestSwitch.Enabled = false;
            try
            {
                await _onTestSwitch().ConfigureAwait(true);
            }
            finally
            {
                _btnTestSwitch.Enabled = true;
            }
        };

        _btnSave = new Button { Text = "Save", Location = new Point(250, y), Width = 80, Height = 30 };
        _btnSave.Click += OnSaveClick;

        var btnCancel = new Button { Text = "Cancel", Location = new Point(340, y), Width = 80, Height = 30, DialogResult = DialogResult.Cancel };

        AcceptButton = _btnSave;
        CancelButton = btnCancel;

        Controls.AddRange(
            [
                lblBackend, _rbDdc, _rbLg,
                lblHost, _txtLgHost, _btnFindLg, _btnPairLg, _lblPairStatus,
                lblInputs, lblDGpu, _cmbDGpuInput, lblIGpu, _cmbIGpuInput,
                lblBehavior, lblHotkey, _txtHotkey, lblDelay, _numDelay,
                _chkTopology, _chkInput, _chkShowGpuModeInTray,
                lblGames, _chkGameWatcher, _txtWatchedGames,
                lnkCoffee, _btnTestSwitch, _btnSave, btnCancel,
            ]);

        UpdateLgControlsEnabled();
        GlassTheme.ApplyWindowChrome(this);
        GlassTheme.StyleControlTree(this, primaryButton: _btnSave);
    }

    private static ComboBox CreateInputCombo(string current, Point location)
    {
        var combo = new ComboBox
        {
            Location = location,
            Width = 90,
            DropDownStyle = ComboBoxStyle.DropDown,
        };
        combo.Items.AddRange(CommonInputs);
        combo.Text = current;
        return combo;
    }

    private void UpdateLgControlsEnabled()
    {
        var enabled = _rbLg.Checked;
        _txtLgHost.Enabled = enabled;
        _btnFindLg.Enabled = enabled;
        _btnPairLg.Enabled = enabled;
        _lblPairStatus.Enabled = enabled;
    }

    private async Task FindLgAsync()
    {
        _btnFindLg.Enabled = false;
        _btnPairLg.Enabled = false;
        _lblPairStatus.ForeColor = GlassTheme.TextPrimary;
        _lblPairStatus.Text = "Scanning LAN for LG webOS TVs...";

        try
        {
            var ips = await LgTvDiscovery.DiscoverAsync().ConfigureAwait(true);
            if (ips.Count == 0)
            {
                _lblPairStatus.ForeColor = GlassTheme.Warning;
                _lblPairStatus.Text = "No LG TV found via SSDP. Enter its IP manually.";
            }
            else
            {
                _txtLgHost.Text = ips[0];
                _lblPairStatus.ForeColor = GlassTheme.Success;
                _lblPairStatus.Text = ips.Count == 1
                    ? $"Found LG TV at {ips[0]} — click Pair TV."
                    : $"Found {ips.Count} LG TVs (selected {ips[0]}).";
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"LG TV discovery failed: {ex.Message}");
            _lblPairStatus.ForeColor = GlassTheme.Error;
            _lblPairStatus.Text = "Scan failed. Enter your TV IP manually.";
        }
        finally
        {
            _btnFindLg.Enabled = _rbLg.Checked;
            _btnPairLg.Enabled = _rbLg.Checked;
        }
    }

    private async Task PairLgAsync()
    {
        var host = _txtLgHost.Text.Trim();
        if (string.IsNullOrWhiteSpace(host))
        {
            MessageBox.Show(this, "Enter your LG TV's IP address first.", "dGPU2iGPU", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _btnPairLg.Enabled = false;
        _btnSave.Enabled = false;
        _lblPairStatus.ForeColor = GlassTheme.TextPrimary;
        _lblPairStatus.Text = "Connecting — accept the prompt on your TV...";

        _workingLgTv.Host = host;
        try
        {
            _workingLgTv.UseTls = true;
            _workingLgTv.Port = 3001;
            try
            {
                await new LgSsapMonitorInputBackend(_workingLgTv).PairAsync().ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is WebSocketException or IOException)
            {
                _log.Warn($"WSS pairing on 3001 failed ({ex.Message}); trying WS on 3000.");
                _workingLgTv.UseTls = false;
                _workingLgTv.Port = 3000;
                await new LgSsapMonitorInputBackend(_workingLgTv).PairAsync().ConfigureAwait(true);
            }

            _lblPairStatus.ForeColor = GlassTheme.Success;
            _lblPairStatus.Text = $"Paired ({(_workingLgTv.UseTls ? "WSS" : "WS")}:{_workingLgTv.Port})";
        }
        catch (Exception ex)
        {
            _log.Error("LG TV pairing failed from Settings.", ex);
            _lblPairStatus.ForeColor = GlassTheme.Error;
            _lblPairStatus.Text = $"Pairing failed: {ex.Message}";
        }
        finally
        {
            _btnPairLg.Enabled = _rbLg.Checked;
            _btnSave.Enabled = true;
        }
    }

    private void OnSaveClick(object? sender, EventArgs e)
    {
        DdcInput dGpuInput;
        DdcInput iGpuInput;
        try
        {
            dGpuInput = DdcInput.Parse(_cmbDGpuInput.Text.Trim());
            iGpuInput = DdcInput.Parse(_cmbIGpuInput.Text.Trim());
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Invalid input value: {ex.Message}", "dGPU2iGPU", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _workingLgTv.Host = _txtLgHost.Text.Trim();

        var candidate = new AppConfig
        {
            ActiveMode = _config.ActiveMode,
            DGpuInput = dGpuInput,
            IGpuInput = iGpuInput,
            EnableTopologySwitch = _chkTopology.Checked,
            EnableInputSwitch = _chkInput.Checked,
            InputBackend = _rbLg.Checked ? "lg-ssap" : "ddc",
            LgTv = _rbLg.Checked ? _workingLgTv : _config.LgTv,
            Hotkey = _txtHotkey.Text.Trim(),
            ToastDurationMs = _config.ToastDurationMs,
            DelayBetweenSwitchesMs = (int)_numDelay.Value,
            AuthServerUrl = _config.AuthServerUrl,
        };

        var errors = candidate.Validate();
        if (errors.Count > 0)
        {
            MessageBox.Show(
                this,
                "Please fix the following settings:\n\n- " + string.Join("\n- ", errors),
                "dGPU2iGPU",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        _config.DGpuInput = candidate.DGpuInput;
        _config.IGpuInput = candidate.IGpuInput;
        _config.EnableTopologySwitch = candidate.EnableTopologySwitch;
        _config.EnableInputSwitch = candidate.EnableInputSwitch;
        _config.ShowGpuModeInTray = _chkShowGpuModeInTray.Checked;
        _config.EnableGameWatcher = _chkGameWatcher.Checked;
        _config.WatchedGames = _txtWatchedGames.Text
            .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        _config.InputBackend = candidate.InputBackend;
        _config.LgTv = candidate.LgTv;
        _config.Hotkey = candidate.Hotkey;
        _config.DelayBetweenSwitchesMs = candidate.DelayBetweenSwitchesMs;

        DialogResult = DialogResult.OK;
        Close();
    }
}
