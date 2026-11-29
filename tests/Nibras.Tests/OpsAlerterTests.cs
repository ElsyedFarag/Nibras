using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Nibras.Api.Infrastructure;
using Nibras.Infrastructure.Notifications;

namespace Nibras.Tests;

public class OpsAlerterTests
{
    private sealed class FakeEmail : IEmailClient
    {
        public List<(string To, string Subject, string Body)> Sent { get; } = [];
        public Task SendAsync(string to, string subject, string body, CancellationToken ct) { lock (Sent) Sent.Add((to, subject, body)); return Task.CompletedTask; }
    }

    private static async Task WaitForSent(FakeEmail e, int count)
    {
        for (var i = 0; i < 100 && e.Sent.Count < count; i++) await Task.Delay(20);
    }

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task Sends_once_per_key_within_the_throttle_window_then_again_after_it()
    {
        var mail = new FakeEmail();
        var alerter = new OpsAlerter(new AlertOptions { Email = "ops@example.com", ThrottleMinutes = 15 }, mail, _clock, NullLogger<OpsAlerter>.Instance);

        alerter.Notify("k", "s", "b").Should().BeTrue();
        alerter.Notify("k", "s", "b").Should().BeFalse("same key inside the window is throttled");
        alerter.Notify("other", "s", "b").Should().BeTrue("a different key is independent");
        await WaitForSent(mail, 2);
        mail.Sent.Should().HaveCount(2);
        mail.Sent.Should().OnlyContain(m => m.To == "ops@example.com");

        _clock.Advance(TimeSpan.FromMinutes(16));
        alerter.Notify("k", "s", "b").Should().BeTrue();
        await WaitForSent(mail, 3);
        mail.Sent.Should().HaveCount(3);
    }

    [Fact]
    public void Is_disabled_without_recipient_or_email_client_and_never_throws()
    {
        new OpsAlerter(new AlertOptions { Email = "" }, new FakeEmail(), _clock, NullLogger<OpsAlerter>.Instance)
            .Notify("k", "s", "b").Should().BeFalse();
        new OpsAlerter(new AlertOptions { Email = "ops@example.com" }, null, _clock, NullLogger<OpsAlerter>.Instance)
            .Notify("k", "s", "b").Should().BeFalse();
    }
}
