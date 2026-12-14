using System.Text.Json;
using dGPU2iGPU.Core;
using dGPU2iGPU.Core.Backends;
using Xunit;

namespace dGPU2iGPU.Core.Tests;

public sealed class LgSsapMonitorInputBackendTests
{
    private sealed class FakeLgSsapTransport : ILgSsapTransport
    {
        private readonly Queue<string> _incoming;
        public List<string> Sent { get; } = new();
        public Uri? ConnectedUri { get; private set; }
        public bool AcceptedAnyCert { get; private set; }

        public FakeLgSsapTransport(params string[] responses)
        {
            _incoming = new Queue<string>(responses);
        }

        public Task ConnectAsync(Uri uri, bool acceptAnyTlsCert, CancellationToken cancellationToken = default)
        {
            ConnectedUri = uri;
            AcceptedAnyCert = acceptAnyTlsCert;
            return Task.CompletedTask;
        }

        public Task SendJsonAsync(string json, CancellationToken cancellationToken = default)
        {
            Sent.Add(json);
            return Task.CompletedTask;
        }

        public Task<string> ReceiveJsonAsync(CancellationToken cancellationToken = default)
        {
            if (_incoming.Count == 0)
            {
                throw new IOException("No more fake responses.");
            }
            return Task.FromResult(_incoming.Dequeue());
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public void MapInputId_MapsStandardHdmiInputs()
    {
        var backend = new LgSsapMonitorInputBackend(new LgTvConfig { Host = "192.0.2.10" });
        Assert.Equal("HDMI_1", backend.MapInputId(DdcInput.Hdmi1));
        Assert.Equal("HDMI_2", backend.MapInputId(DdcInput.Hdmi2));
        Assert.Equal("HDMI_3", backend.MapInputId(DdcInput.Hdmi3));
        Assert.Equal("HDMI_4", backend.MapInputId(DdcInput.Hdmi4));
    }

    [Fact]
    public void MapInputId_UsesCustomInputMapWhenConfigured()
    {
        var cfg = new LgTvConfig
        {
            Host = "192.0.2.10",
            InputMap = new Dictionary<string, string> { ["DP1"] = "HDMI_3" },
        };
        var backend = new LgSsapMonitorInputBackend(cfg);
        Assert.Equal("HDMI_3", backend.MapInputId(DdcInput.Dp1));
    }

    [Fact]
    public void MapInputId_ThrowsForUnmappedNonHdmiInput()
    {
        var backend = new LgSsapMonitorInputBackend(new LgTvConfig { Host = "192.0.2.10" });
        Assert.Throws<NotSupportedException>(() => backend.MapInputId(DdcInput.Dp1));
    }

    [Fact]
    public async Task SetInputAsync_PairsAndSwitchesInput_EmittingClientKey()
    {
        var transport = new FakeLgSsapTransport(
            """{"type":"response","id":"register_0","payload":{"pairingType":"PROMPT","returnValue":true}}""",
            """{"type":"registered","id":"register_0","payload":{"client-key":"abc-123"}}""",
            """{"type":"response","id":"switch_1","payload":{"returnValue":true}}""");

        string? issuedKey = null;
        var cfg = new LgTvConfig { Host = "192.0.2.10", Port = 3000 };
        var backend = new LgSsapMonitorInputBackend(cfg, () => transport, k => issuedKey = k);

        await backend.SetInputAsync(DdcInput.Hdmi2);

        Assert.Equal(new Uri("ws://192.0.2.10:3000/"), transport.ConnectedUri);
        Assert.Equal("abc-123", issuedKey);
        Assert.Equal("abc-123", cfg.ClientKey);
        Assert.Equal(2, transport.Sent.Count);

        using var switchDoc = JsonDocument.Parse(transport.Sent[1]);
        Assert.Equal("ssap://tv/switchInput", switchDoc.RootElement.GetProperty("uri").GetString());
        Assert.Equal("HDMI_2", switchDoc.RootElement.GetProperty("payload").GetProperty("inputId").GetString());
    }

    [Fact]
    public async Task SetInputAsync_ThrowsWhenRegistrationRejected()
    {
        var transport = new FakeLgSsapTransport(
            """{"type":"error","id":"register_0","error":"403 cancelled"}""");

        var backend = new LgSsapMonitorInputBackend(new LgTvConfig { Host = "192.0.2.10" }, () => transport);
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.SetInputAsync(DdcInput.Hdmi1));
    }

    [Fact]
    public async Task SetInputAsync_ThrowsWhenSwitchInputReturnsFalse()
    {
        var transport = new FakeLgSsapTransport(
            """{"type":"registered","id":"register_0","payload":{"client-key":"existing"}}""",
            """{"type":"response","id":"switch_1","payload":{"returnValue":false,"errorText":"invalid input"}}""");

        var backend = new LgSsapMonitorInputBackend(
            new LgTvConfig { Host = "192.0.2.10", ClientKey = "existing" },
            () => transport);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => backend.SetInputAsync(DdcInput.Hdmi1));
        Assert.Contains("invalid input", ex.Message);
    }

    [Fact]
    public async Task PairAsync_RegistersAndReturnsClientKey()
    {
        var transport = new FakeLgSsapTransport(
            """{"type":"response","id":"register_0","payload":{"pairingType":"PROMPT"}}""",
            """{"type":"registered","id":"register_0","payload":{"client-key":"paired-key-42"}}""");

        var cfg = new LgTvConfig { Host = "192.0.2.10" };
        var backend = new LgSsapMonitorInputBackend(cfg, () => transport);

        var key = await backend.PairAsync();

        Assert.Equal("paired-key-42", key);
        Assert.Equal("paired-key-42", cfg.ClientKey);
        Assert.Single(transport.Sent);
    }
}
