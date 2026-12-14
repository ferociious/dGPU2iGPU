using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace dGPU2iGPU.Core.Backends;

/// <summary>
/// Configuration for Sony Bravia TV input switching over local HTTP JSON-RPC
/// (<c>http://&lt;host&gt;/sony/avContent</c> with <c>X-Auth-PSK</c>).
/// </summary>
public sealed class SonyBraviaConfig
{
    public string Host { get; set; } = string.Empty;
    public string Psk { get; set; } = string.Empty;
    public int TimeoutMs { get; set; } = 5000;

    public Uri BuildUri()
    {
        if (string.IsNullOrWhiteSpace(Host))
        {
            throw new InvalidOperationException("Sony Bravia host must be configured.");
        }

        return new Uri($"http://{Host.Trim()}/sony/avContent");
    }
}

/// <summary>
/// Switches HDMI inputs on Sony Bravia TVs (e.g. A90K 42"/48" OLED) via the built-in
/// local IP Control JSON-RPC API (<c>setPlayContent</c>).
/// </summary>
public sealed class SonyBraviaMonitorInputBackend : IMonitorInputBackend
{
    private readonly SonyBraviaConfig _config;
    private readonly HttpMessageHandler? _handler;

    public SonyBraviaMonitorInputBackend(SonyBraviaConfig config, HttpMessageHandler? handler = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _handler = handler;
    }

    public static string MapInputUri(DdcInput input)
    {
        if (input == DdcInput.Hdmi1) return "extInput:hdmi?port=1";
        if (input == DdcInput.Hdmi2) return "extInput:hdmi?port=2";
        if (input == DdcInput.Hdmi3) return "extInput:hdmi?port=3";
        if (input == DdcInput.Hdmi4) return "extInput:hdmi?port=4";

        throw new NotSupportedException(
            $"Input '{input}' is not a supported Sony Bravia HDMI port (HDMI1–HDMI4).");
    }

    public async Task SetInputAsync(DdcInput input, CancellationToken cancellationToken = default)
    {
        var inputUri = MapInputUri(input);
        var endpoint = _config.BuildUri();

        using var client = _handler is null
            ? new HttpClient()
            : new HttpClient(_handler, disposeHandler: false);
        client.Timeout = TimeSpan.FromMilliseconds(Math.Clamp(_config.TimeoutMs, 500, 30000));

        var payload = JsonSerializer.Serialize(new
        {
            method = "setPlayContent",
            id = 1,
            @params = new[] { new { uri = inputUri } },
            version = "1.0",
        });

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(_config.Psk))
        {
            req.Headers.Add("X-Auth-PSK", _config.Psk.Trim());
        }

        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var resp = await client.SendAsync(req, cancellationToken).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Sony Bravia switchInput failed (HTTP {(int)resp.StatusCode}): {body}");
        }

        if (!string.IsNullOrWhiteSpace(body))
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                throw new InvalidOperationException($"Sony Bravia RPC error: {err}");
            }
        }
    }
}
