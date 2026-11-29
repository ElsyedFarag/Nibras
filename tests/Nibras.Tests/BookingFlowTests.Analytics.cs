using System.Net;
using System.Text.Json;
using FluentAssertions;
using Nibras.Domain.Identity;

namespace Nibras.Tests;

// تحليلات الإدارة: أرقام الفترة تزيد بعد حصة مكتملة (مقارنة قبل/بعد لأن القاعدة مشتركة).
public sealed partial class BookingFlowTests
{
    private async Task<JsonElement> Analytics()
    {
        var today = TodayRiyadh();
        var url = $"/api/v1/admin/dashboard/analytics?from={today.AddDays(-150):yyyy-MM-dd}&to={today.AddDays(150):yyyy-MM-dd}";
        return await Json(await _client.SendAsync(Req(HttpMethod.Get, url, Staff(Roles.Admin))));
    }

    [Fact]
    public async Task Analytics_grows_after_a_completed_lesson_and_is_admin_only()
    {
        var before = await Analytics();
        await CompletedBooking();
        var after = await Analytics();

        after.GetProperty("totalBookings").GetInt32().Should().BeGreaterThan(before.GetProperty("totalBookings").GetInt32());
        after.GetProperty("completed").GetInt32().Should().BeGreaterThan(before.GetProperty("completed").GetInt32());
        after.GetProperty("commissionAmount").GetDecimal().Should().BeGreaterThan(before.GetProperty("commissionAmount").GetDecimal());
        after.GetProperty("activeTeachers").GetInt32().Should().BeGreaterThanOrEqualTo(1);
        after.GetProperty("cancellationRate").GetDecimal().Should().BeInRange(0m, 1m);
        after.GetProperty("daily").GetArrayLength().Should().Be(301);

        var student = await RegisterLogin("Student");
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/dashboard/analytics", student))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/dashboard/analytics?from=2030-02-01&to=2030-01-01", Staff(Roles.Admin))))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/dashboard/analytics?from=2020-01-01&to=2030-01-01", Staff(Roles.Admin))))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
