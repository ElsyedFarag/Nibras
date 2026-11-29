using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Nibras.Infrastructure;

namespace Nibras.Tests;

public sealed class CaptchaTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> f) : HttpMessageHandler
    {
        public int Calls;
        public string? LastBody;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Calls++;
            LastBody = r.Content is null ? null : await r.Content.ReadAsStringAsync(ct);
            return await f(r);
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    private static TurnstileCaptchaVerifier Make(StubHandler h, string provider = "Turnstile") =>
        new(new HttpClient(h), Options.Create(new CaptchaOptions { Provider = provider, Secret = "s3cret" }), NullLogger<TurnstileCaptchaVerifier>.Instance);

    [Fact]
    public async Task Disabled_provider_always_passes_without_calling_out()
    {
        var h = new StubHandler(_ => Task.FromResult(Json("{}")));
        var v = Make(h, "None");
        v.Enabled.Should().BeFalse();
        (await v.VerifyAsync(null, null, default)).Should().BeTrue();
        h.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Missing_token_fails_and_valid_token_passes()
    {
        var h = new StubHandler(_ => Task.FromResult(Json("{\"success\":true}")));
        var v = Make(h);
        (await v.VerifyAsync("", "1.2.3.4", default)).Should().BeFalse();
        h.Calls.Should().Be(0);
        (await v.VerifyAsync("tok", "1.2.3.4", default)).Should().BeTrue();
        h.LastBody.Should().Contain("response=tok").And.Contain("remoteip=1.2.3.4");
    }

    [Fact]
    public async Task Rejected_error_and_outage_all_fail_closed()
    {
        (await Make(new StubHandler(_ => Task.FromResult(Json("{\"success\":false}")))).VerifyAsync("t", null, default)).Should().BeFalse();
        (await Make(new StubHandler(_ => Task.FromResult(Json("{}", HttpStatusCode.InternalServerError)))).VerifyAsync("t", null, default)).Should().BeFalse();
        (await Make(new StubHandler(_ => throw new HttpRequestException("down"))).VerifyAsync("t", null, default)).Should().BeFalse();
    }
}
