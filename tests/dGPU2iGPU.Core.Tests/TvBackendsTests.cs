using System.Net;
using System.Text;
using System.Text.Json;
using dGPU2iGPU.Core;
using dGPU2iGPU.Core.Backends;
using Xunit;

namespace dGPU2iGPU.Core.Tests;

public sealed class TvBackendsTests
{
    private sealed class FakeHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return responder(request);
        }
    }

    private sealed class FakeWsTransport(params string[] responses) : ILgSsapTransport
    {
        private readonly Queue<string> _responses = new(responses);
        public Uri? ConnectedUri { get; private set; }
        public List<string> Sent { get; } = [];

        public Task ConnectAsync(Uri uri, bool acceptAnyTlsCert, CancellationToken cancellationToken = default)
        {
            ConnectedUri = uri;
            return Task.CompletedTask;
        }

        public Task SendJsonAsync(string json, CancellationToken cancellationToken = default)
        {
            Sent.Add(json);
            return Task.CompletedTask;
        }

        public Task<string> ReceiveJsonAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_responses.Dequeue());

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task SonyBravia_SendsSetPlayContentWithPsk()
    {
        var handler = new FakeHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"result":[],"id":1}""", Encoding.UTF8, "application/json"),
        });

        var cfg = new SonyBraviaConfig { Host = "192.0.2.20", Psk = "0000" };
        var backend = new SonyBraviaMonitorInputBackend(cfg, handler);

        await backend.SetInputAsync(DdcInput.Hdmi3);

        Assert.Equal("http://192.0.2.20/sony/avContent", handler.LastRequest!.RequestUri!.ToString());
        Assert.Equal("0000", handler.LastRequest.Headers.GetValues("X-Auth-PSK").Single());
        Assert.Contains("extInput:hdmi?port=3", handler.LastBody);
    }

    [Fact]
    public async Task SamsungTizen_PairsAndSendsKeyHdmi2()
    {
        var transport = new FakeWsTransport(
            """{"event":"ms.channel.connect","data":{"token":"sam-tok-99"}}""");

        string? issued = null;
        var cfg = new SamsungTizenConfig { Host = "192.0.2.30" };
        var backend = new SamsungTizenMonitorInputBackend(cfg, () => transport, tok => issued = tok);

        await backend.SetInputAsync(DdcInput.Hdmi2);

        Assert.Equal("sam-tok-99", issued);
        Assert.Equal("sam-tok-99", cfg.Token);
        Assert.Single(transport.Sent);
        using var doc = JsonDocument.Parse(transport.Sent[0]);
        Assert.Equal("KEY_HDMI2", doc.RootElement.GetProperty("params").GetProperty("DataOfCmd").GetString());
    }
}
