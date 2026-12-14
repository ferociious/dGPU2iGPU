using System.Text;
using System.Text.Json;

namespace dGPU2iGPU.Core.Backends;

/// <summary>
/// Configuration for Samsung Tizen TV / Odyssey Smart Monitor input switching over
/// local WebSocket (<c>wss://&lt;host&gt;:8002/api/v2/channels/samsung.remote.control</c>).
/// </summary>
public sealed class SamsungTizenConfig
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 8002;
    public bool UseTls { get; set; } = true;
    public string? Token { get; set; }
    public int TimeoutMs { get; set; } = 5000;

    public Uri BuildUri()
    {
        if (string.IsNullOrWhiteSpace(Host))
        {
            throw new InvalidOperationException("Samsung TV host must be configured.");
        }

        var scheme = UseTls ? "wss" : "ws";
        var port = Port > 0 ? Port : (UseTls ? 8002 : 8001);
        var nameB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("dGPU2iGPU"));
        var tokenQuery = string.IsNullOrWhiteSpace(Token) ? string.Empty : $"&token={Uri.EscapeDataString(Token.Trim())}";
        return new Uri($"{scheme}://{Host.Trim()}:{port}/api/v2/channels/samsung.remote.control?name={Uri.EscapeDataString(nameB64)}{tokenQuery}");
    }
}

/// <summary>
/// Switches HDMI inputs on Samsung Tizen TVs (e.g. S90C/S90D 42"/48" OLED) and Odyssey OLED
/// Smart Monitors by sending <c>KEY_HDMI1</c>–<c>KEY_HDMI4</c> over the local WebSocket API.
/// </summary>
public sealed class SamsungTizenMonitorInputBackend : IMonitorInputBackend
{
    private readonly SamsungTizenConfig _config;
    private readonly Func<ILgSsapTransport> _transportFactory;
    private readonly Action<string>? _onTokenIssued;

    public SamsungTizenMonitorInputBackend(
        SamsungTizenConfig config,
        Func<ILgSsapTransport>? transportFactory = null,
        Action<string>? onTokenIssued = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _transportFactory = transportFactory ?? (() => new WebSocketLgSsapTransport());
        _onTokenIssued = onTokenIssued;
    }

    public static string MapKeyCode(DdcInput input)
    {
        if (input == DdcInput.Hdmi1) return "KEY_HDMI1";
        if (input == DdcInput.Hdmi2) return "KEY_HDMI2";
        if (input == DdcInput.Hdmi3) return "KEY_HDMI3";
        if (input == DdcInput.Hdmi4) return "KEY_HDMI4";

        throw new NotSupportedException(
            $"Input '{input}' is not a supported Samsung Tizen HDMI key (HDMI1–HDMI4).");
    }

    public async Task<string?> PairAsync(CancellationToken cancellationToken = default)
    {
        var uri = _config.BuildUri();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(Math.Clamp(Math.Max(_config.TimeoutMs, 30000), 5000, 120000));
        var ct = timeoutCts.Token;

        await using var transport = _transportFactory();
        await transport.ConnectAsync(uri, _config.UseTls, ct).ConfigureAwait(false);
        await WaitForConnectEventAsync(transport, ct).ConfigureAwait(false);
        return _config.Token;
    }

    public async Task SetInputAsync(DdcInput input, CancellationToken cancellationToken = default)
    {
        var keyCode = MapKeyCode(input);
        var uri = _config.BuildUri();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(Math.Clamp(_config.TimeoutMs, 500, 30000));
        var ct = timeoutCts.Token;

        await using var transport = _transportFactory();
        await transport.ConnectAsync(uri, _config.UseTls, ct).ConfigureAwait(false);
        await WaitForConnectEventAsync(transport, ct).ConfigureAwait(false);

        var cmd = JsonSerializer.Serialize(new
        {
            method = "ms.remote.control",
            @params = new
            {
                Cmd = "Click",
                DataOfCmd = keyCode,
                Option = "false",
                TypeOfRemote = "SendRemoteKey",
            },
        });

        await transport.SendJsonAsync(cmd, ct).ConfigureAwait(false);
    }

    private async Task WaitForConnectEventAsync(ILgSsapTransport transport, CancellationToken ct)
    {
        var raw = await transport.ReceiveJsonAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        var evt = root.TryGetProperty("event", out var e) ? e.GetString() : null;

        if (string.Equals(evt, "ms.channel.unauthorized", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Samsung TV rejected the connection (unauthorized).");
        }

        if (root.TryGetProperty("data", out var data)
            && data.TryGetProperty("token", out var tokEl))
        {
            var token = tokEl.GetString();
            if (!string.IsNullOrWhiteSpace(token)
                && !string.Equals(token, _config.Token, StringComparison.Ordinal))
            {
                _config.Token = token;
                _onTokenIssued?.Invoke(token);
            }
        }
    }
}
