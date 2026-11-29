using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Nibras.Domain.Identity;

namespace Nibras.Tests;

// قمع استخدام مجهول: عدّادات يومية فقط، تحترم DNT، وتُعرض للإدارة مع نسب التحويل.
public sealed partial class BookingFlowTests
{
    private async Task<Dictionary<string, long>> FunnelCounts()
    {
        var f = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/dashboard/funnel", Staff(Roles.Admin))));
        return f.GetProperty("steps").EnumerateArray().ToDictionary(s => s.GetProperty("key").GetString()!, s => s.GetProperty("count").GetInt64());
    }

    private Task<HttpResponseMessage> Track(string ev, bool dnt = false)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/analytics/event") { Content = JsonContent.Create(new { @event = ev }) };
        if (dnt) req.Headers.Add("DNT", "1");
        return _client.SendAsync(req);
    }

    [Fact]
    public async Task Anonymous_events_are_counted_per_day_and_shown_as_a_funnel_to_admins_only()
    {
        var before = await FunnelCounts();
        for (var i = 0; i < 3; i++) (await Track("visit")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        for (var i = 0; i < 2; i++) (await Track("search")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Track("teacher_view")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var after = await FunnelCounts();

        (after["visit"] - before["visit"]).Should().Be(3);
        (after["search"] - before["search"]).Should().Be(2);
        (after["teacher_view"] - before["teacher_view"]).Should().Be(1);
        (after["booking_start"] - before["booking_start"]).Should().Be(0);

        var f = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/dashboard/funnel", Staff(Roles.Admin))));
        f.GetProperty("steps").GetArrayLength().Should().Be(6);
        f.GetProperty("steps")[1].TryGetProperty("rateFromPrevious", out _).Should().BeTrue();

        var student = await PlainUserToken();
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/dashboard/funnel", student))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.GetAsync("/api/v1/admin/dashboard/funnel")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Do_not_track_is_respected_and_unknown_events_are_rejected()
    {
        var before = await FunnelCounts();
        (await Track("visit", dnt: true)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await FunnelCounts())["visit"].Should().Be(before["visit"]);

        (await Track("drop table")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.PostAsJsonAsync("/api/v1/analytics/event", new { })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Funnel_includes_real_bookings_and_rejects_a_reversed_range()
    {
        var c = await CompletedBooking();
        var counts = await FunnelCounts();
        counts["booking_created"].Should().BeGreaterThanOrEqualTo(1);
        counts["booking_confirmed"].Should().BeGreaterThanOrEqualTo(1);
        counts["booking_confirmed"].Should().BeLessThanOrEqualTo(counts["booking_created"]);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/dashboard/funnel?from=2030-02-01&to=2030-01-01", Staff(Roles.Admin))))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _ = c;
    }
}
