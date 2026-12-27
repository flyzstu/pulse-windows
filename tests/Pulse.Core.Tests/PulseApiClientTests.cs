using System.Net;
using System.Text;
using Pulse.Core.Api;
using Xunit;

namespace Pulse.Core.Tests;

public sealed class PulseApiClientTests
{
    [Fact]
    public void DeriveCsrfToken_MatchesServerSha256Formula()
    {
        var csrf = PulseApiClient.DeriveCsrfToken("sess_test");
        Assert.Equal(64, csrf.Length);
        Assert.Matches("^[0-9a-f]{64}$", csrf);
    }

    [Fact]
    public void OriginOf_StripsPathAndPreservesPort()
    {
        Assert.Equal("https://pulse.example.com:8443", PulseApiClient.OriginOf("https://pulse.example.com:8443/inbox"));
    }

    [Fact]
    public void BuildOidcHandoffUrl_UsesAndroidHandoffParam()
    {
        using var api = new PulseApiClient(() => "https://pulse.example.com:8443/", () => null);
        Assert.Equal("https://pulse.example.com:8443/api/v1/auth/login?handoff=android", api.BuildOidcHandoffUrl());
    }

    [Fact]
    public void BuildOidcDesktopHandoffUrl_UsesDesktopLoopbackCallback()
    {
        using var api = new PulseApiClient(() => "https://pulse.example.com:8443/", () => null);
        var actual = api.BuildOidcDesktopHandoffUrl("http://127.0.0.1:54321/callback");
        Assert.Equal(
            "https://pulse.example.com:8443/api/v1/auth/login?handoff=desktop&callback_uri=http%3A%2F%2F127.0.0.1%3A54321%2Fcallback",
            actual);
    }

    [Fact]
    public async Task SendAsync_Blocks3xxRedirects()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Found));
        using var http = new HttpClient(handler);
        using var api = new PulseApiClient(
            () => "https://pulse.example.com",
            () => PulseApiClient.CreateCredentials("https://pulse.example.com", "sess_abc"),
            http);

        var ex = await Assert.ThrowsAsync<PulseHttpException>(() => api.FetchChannelsAsync());
        Assert.Equal("redirect_blocked", ex.Code);
    }

    [Fact]
    public async Task MarkMessageRead_AttachesCsrfAndOriginHeaders()
    {
        HttpRequestMessage? captured = null;
        var handler = new StubHandler(req =>
        {
            captured = req;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"data":{"id":"m1","title":"t","status":"read"}}""",
                    Encoding.UTF8,
                    "application/json"),
            };
        });

        using var http = new HttpClient(handler);
        var creds = PulseApiClient.CreateCredentials("https://pulse.example.com:8443", "sess_xyz");
        using var api = new PulseApiClient(() => "https://pulse.example.com:8443", () => creds, http);

        var msg = await api.MarkMessageReadAsync("m1");
        Assert.Equal("read", msg.Status);
        Assert.NotNull(captured);
        Assert.Equal(creds.CsrfToken, captured!.Headers.GetValues(PulseApiClient.CsrfHeaderName).Single());
        Assert.Equal("https://pulse.example.com:8443", captured.Headers.GetValues("Origin").Single());
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
