using System.Net;
using FluentAssertions;

namespace Nibras.Tests;

// تقرير أرباح المدرس: فلتر الحالة والتاريخ وتصدير CSV (للمدرس نفسه فقط).
public sealed partial class BookingFlowTests
{
    [Fact]
    public async Task Earnings_list_filters_by_state_and_date_but_totals_stay_complete()
    {
        var c = await CompletedBooking();
        var today = DateTime.UtcNow.AddHours(3).ToString("yyyy-MM-dd");

        async Task<System.Text.Json.JsonElement> Get(string qs) =>
            await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/earnings" + qs, c.Teacher.Token)));

        (await Get("")).GetProperty("items").GetArrayLength().Should().Be(1);
        (await Get($"?from={today}&to={today}")).GetProperty("items").GetArrayLength().Should().Be(1);

        var none = await Get("?state=paid");
        none.GetProperty("items").GetArrayLength().Should().Be(0);
        (none.GetProperty("holding").GetDecimal() + none.GetProperty("available").GetDecimal()).Should().Be(102m);

        (await Get("?from=2000-01-01&to=2000-01-02")).GetProperty("items").GetArrayLength().Should().Be(0);

        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/earnings?state=bogus", c.Teacher.Token)))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/earnings?from=2026-02-01&to=2026-01-01", c.Teacher.Token)))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Earnings_csv_export_is_for_the_teacher_only_and_has_total_row()
    {
        var c = await CompletedBooking();
        var resp = await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/earnings/export", c.Teacher.Token));
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        resp.Content.Headers.ContentType!.MediaType.Should().Be("text/csv");
        var text = await resp.Content.ReadAsStringAsync();
        text.Should().Contain(c.BookingId.ToString()).And.Contain("TOTAL").And.Contain("102.00");

        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/earnings/export", c.Student))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
