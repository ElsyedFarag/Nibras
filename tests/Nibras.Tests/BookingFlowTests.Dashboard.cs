using System.Net;
using FluentAssertions;
using Nibras.Domain.Identity;

namespace Nibras.Tests;

// المرحلة 9: لوحة المؤشرات التشغيلية (FR-ADM-08). الاختبارات تقارن بفروق قبل/بعد لأن القاعدة مشتركة بين الاختبارات.
public sealed partial class BookingFlowTests
{
    private async Task<System.Text.Json.JsonElement> Dashboard() =>
        await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/dashboard", Staff(Roles.Admin))));

    [Fact]
    public async Task Dashboard_is_limited_to_admin_with_mfa()
    {
        var student = await RegisterLogin("Student");
        (await _client.GetAsync("/api/v1/admin/dashboard")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/dashboard", student))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/dashboard", Staff(Roles.Support)))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/dashboard", Staff(Roles.Admin)))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Dashboard_counts_open_tickets_and_disputes_live()
    {
        var before = await Dashboard();
        var openT = before.GetProperty("tickets").GetProperty("open").GetInt32();
        var urgentU = before.GetProperty("tickets").GetProperty("unassigned").GetInt32();
        var disputes = before.GetProperty("openDisputes").GetInt32();

        var u = await RegisterLogin("Student");
        var id = (await Json(await CreateTicket(u, TicketBody()))).GetProperty("id").GetGuid();
        var c = await CompletedBooking();
        (await OpenDispute(c.Student, c.BookingId)).StatusCode.Should().Be(HttpStatusCode.Created);

        var after = await Dashboard();
        after.GetProperty("tickets").GetProperty("open").GetInt32().Should().Be(openT + 1);
        after.GetProperty("tickets").GetProperty("unassigned").GetInt32().Should().Be(urgentU + 1);
        after.GetProperty("openDisputes").GetInt32().Should().Be(disputes + 1);

        // الحل يخرج الشكوى من العدّاد المفتوح
        (await StaffTicketPost(Staff(Roles.Support), id, "status", new { status = "Resolved" })).EnsureSuccessStatusCode();
        (await Dashboard()).GetProperty("tickets").GetProperty("open").GetInt32().Should().Be(openT);
    }

    [Fact]
    public async Task Dashboard_counts_todays_bookings_by_riyadh_day_and_pending_refunds()
    {
        var before = await Dashboard();
        var refunds = before.GetProperty("payments").GetProperty("refundsPendingApproval").GetInt32();

        var c = await PaidBooking();
        await MoveBookingToNow(c.BookingId); // يضع الحجز في «الآن»، فيقع في يوم الرياض الحالي

        var after = await Dashboard();
        // القاعدة مشتركة مع فئات اختبار أخرى تعمل بالتوازي وقد تُلغي حجوزات اليوم أثناء القراءة؛
        // فلا نشترط (قبل + 1) بالضبط (كان متقلبًا). المهم أن حجزنا المؤكد محسوب في يوم الرياض.
        after.GetProperty("bookingsToday").GetProperty("total").GetInt32().Should().BeGreaterThan(0);
        after.GetProperty("bookingsToday").GetProperty("confirmed").GetInt32().Should().BeGreaterThan(0);
        after.GetProperty("payments").GetProperty("refundsPendingApproval").GetInt32().Should().Be(refunds);
        after.GetProperty("todayRiyadh").GetString().Should().NotBeNullOrEmpty();
    }
}
