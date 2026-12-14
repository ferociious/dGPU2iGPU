using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace dGPU2iGPU.Core.Backends;

/// <summary>
/// Configuration for non-rooted LG webOS TV input switching over SSAP WebSocket.
/// </summary>
public sealed class LgTvConfig
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 3000;
    public bool UseTls { get; set; }
    public string? ClientKey { get; set; }
    public int TimeoutMs { get; set; } = 5000;
    public Dictionary<string, string>? InputMap { get; set; }

    public Uri BuildUri()
    {
        if (string.IsNullOrWhiteSpace(Host))
        {
            throw new InvalidOperationException("LG TV host must be configured.");
        }

        var scheme = UseTls ? "wss" : "ws";
        var port = Port > 0 ? Port : (UseTls ? 3001 : 3000);
        return new Uri($"{scheme}://{Host.Trim()}:{port}/");
    }
}

/// <summary>
/// Minimal JSON-over-WebSocket transport abstraction so LG SSAP protocol logic
/// can be unit-tested without a physical TV.
/// </summary>
public interface ILgSsapTransport : IAsyncDisposable
{
    Task ConnectAsync(Uri uri, bool acceptAnyTlsCert, CancellationToken cancellationToken = default);
    Task SendJsonAsync(string json, CancellationToken cancellationToken = default);
    Task<string> ReceiveJsonAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Live WebSocket transport for LG webOS SSAP using <see cref="ClientWebSocket"/>.
/// </summary>
public sealed class WebSocketLgSsapTransport : ILgSsapTransport
{
    private readonly ClientWebSocket _ws = new();

    public async Task ConnectAsync(Uri uri, bool acceptAnyTlsCert, CancellationToken cancellationToken = default)
    {
        if (acceptAnyTlsCert && uri.Scheme.Equals("wss", StringComparison.OrdinalIgnoreCase))
        {
            _ws.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        }

        await _ws.ConnectAsync(uri, cancellationToken).ConfigureAwait(false);
    }

    public Task SendJsonAsync(string json, CancellationToken cancellationToken = default)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        return _ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, endOfMessage: true, cancellationToken);
    }

    public async Task<string> ReceiveJsonAsync(CancellationToken cancellationToken = default)
    {
        var buffer = new byte[4096];
        using var ms = new MemoryStream();
        while (true)
        {
            var result = await _ws.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                throw new IOException("LG TV closed the SSAP WebSocket connection.");
            }

            ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        _ws.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Switches HDMI inputs on a non-rooted LG webOS TV via SSAP WebSocket
/// (<c>ssap://tv/switchInput</c>). Supports one-time prompt/PIN pairing and
/// persists the issued <c>client-key</c> via callback.
/// </summary>
public sealed class LgSsapMonitorInputBackend : IMonitorInputBackend
{
    private static readonly string[] RequiredPermissions =
    [
        "LAUNCH",
        "CONTROL_INPUT_TV",
        "READ_INPUT_DEVICE_LIST",
    ];

    private readonly LgTvConfig _config;
    private readonly Func<ILgSsapTransport> _transportFactory;
    private readonly Action<string>? _onClientKeyIssued;

    public LgSsapMonitorInputBackend(
        LgTvConfig config,
        Func<ILgSsapTransport>? transportFactory = null,
        Action<string>? onClientKeyIssued = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _transportFactory = transportFactory ?? (() => new WebSocketLgSsapTransport());
        _onClientKeyIssued = onClientKeyIssued;
    }

    public string MapInputId(DdcInput input)
    {
        if (_config.InputMap is not null)
        {
            var key = input.ToString();
            if (_config.InputMap.TryGetValue(key, out var mapped) && !string.IsNullOrWhiteSpace(mapped))
            {
                return mapped;
            }
        }

        if (input == DdcInput.Hdmi1) return "HDMI_1";
        if (input == DdcInput.Hdmi2) return "HDMI_2";
        if (input == DdcInput.Hdmi3) return "HDMI_3";
        if (input == DdcInput.Hdmi4) return "HDMI_4";

        throw new NotSupportedException(
            $"Input '{input}' has no default LG TV inputId mapping. Configure lgTv.inputMap to map it explicitly.");
    }

    public async Task<string?> PairAsync(CancellationToken cancellationToken = default)
    {
        var uri = _config.BuildUri();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(Math.Clamp(Math.Max(_config.TimeoutMs, 30000), 5000, 120000));
        var ct = timeoutCts.Token;

        await using var transport = _transportFactory();
        await transport.ConnectAsync(uri, _config.UseTls, ct).ConfigureAwait(false);
        await RegisterAsync(transport, ct).ConfigureAwait(false);
        return _config.ClientKey;
    }

    public async Task SetInputAsync(DdcInput input, CancellationToken cancellationToken = default)
    {
        var inputId = MapInputId(input);
        var uri = _config.BuildUri();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(Math.Clamp(_config.TimeoutMs, 500, 60000));
        var ct = timeoutCts.Token;

        await using var transport = _transportFactory();
        await transport.ConnectAsync(uri, _config.UseTls, ct).ConfigureAwait(false);

        await RegisterAsync(transport, ct).ConfigureAwait(false);
        await SwitchInputAsync(transport, inputId, ct).ConfigureAwait(false);
    }

    private async Task RegisterAsync(ILgSsapTransport transport, CancellationToken ct)
    {
        var payload = new Dictionary<string, object?>
        {
            ["forcePairing"] = false,
            ["pairingType"] = "PROMPT",
            ["manifest"] = new Dictionary<string, object>
            {
                ["manifestVersion"] = 1,
                ["appVersion"] = "1.0",
                ["permissions"] = RequiredPermissions,
            },
        };

        if (!string.IsNullOrWhiteSpace(_config.ClientKey))
        {
            payload["client-key"] = _config.ClientKey;
        }

        var registerMsg = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["type"] = "register",
            ["id"] = "register_0",
            ["payload"] = payload,
        });

        await transport.SendJsonAsync(registerMsg, ct).ConfigureAwait(false);

        for (var attempts = 0; attempts < 10; attempts++)
        {
            var raw = await transport.ReceiveJsonAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;

            if (string.Equals(type, "registered", StringComparison.OrdinalIgnoreCase))
            {
                if (root.TryGetProperty("payload", out var respPayload)
                    && respPayload.TryGetProperty("client-key", out var keyEl))
                {
                    var issuedKey = keyEl.GetString();
                    if (!string.IsNullOrWhiteSpace(issuedKey)
                        && !string.Equals(issuedKey, _config.ClientKey, StringComparison.Ordinal))
                    {
                        _config.ClientKey = issuedKey;
                        _onClientKeyIssued?.Invoke(issuedKey);
                    }
                }
                return;
            }

            if (string.Equals(type, "error", StringComparison.OrdinalIgnoreCase))
            {
                var errText = root.TryGetProperty("error", out var e) ? e.GetString() : "Registration rejected";
                throw new InvalidOperationException($"LG TV registration failed: {errText}");
            }

            // Intermediate "response" with pairingType ("PROMPT") — keep waiting for user accept / "registered".
        }

        throw new InvalidOperationException("LG TV registration did not complete within expected message count.");
    }

    private static async Task SwitchInputAsync(ILgSsapTransport transport, string inputId, CancellationToken ct)
    {
        var reqMsg = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["type"] = "request",
            ["id"] = "switch_1",
            ["uri"] = "ssap://tv/switchInput",
            ["payload"] = new Dictionary<string, string>
            {
                ["inputId"] = inputId,
            },
        });

        await transport.SendJsonAsync(reqMsg, ct).ConfigureAwait(false);

        var raw = await transport.ReceiveJsonAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;

        if (string.Equals(type, "error", StringComparison.OrdinalIgnoreCase))
        {
            var errText = root.TryGetProperty("error", out var e) ? e.GetString() : "switchInput failed";
            throw new InvalidOperationException($"LG TV switchInput '{inputId}' failed: {errText}");
        }

        if (root.TryGetProperty("payload", out var respPayload)
            && respPayload.TryGetProperty("returnValue", out var rv)
            && rv.ValueKind == JsonValueKind.False)
        {
            var errText = respPayload.TryGetProperty("errorText", out var et) ? et.GetString() : "returnValue=false";
            throw new InvalidOperationException($"LG TV switchInput '{inputId}' returned false: {errText}");
        }
    }
}
