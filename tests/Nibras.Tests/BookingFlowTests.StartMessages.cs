using System.Net;
using FluentAssertions;

namespace Nibras.Tests;

// رسائل بدء الحصة: مفهومة وتذكر الوقت المتاح بدل عبارة عامة.
public sealed partial class BookingFlowTests
{
    private async Task<string> ErrorMessage(HttpResponseMessage r) =>
        (await Json(r)).GetProperty("message").GetString() ?? "";

    [Fact]
    public async Task Starting_too_early_explains_when_the_start_button_opens()
    {
        var ctx = await ConfirmedFarBooking();

        var r = await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{ctx.BookingId}/start", ctx.T.Token, new { startCode = (string?)null }));
        r.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var msg = await ErrorMessage(r);
        msg.Should().Contain("لا يمكن بدء الحصة الآن").And.Contain("الساعة").And.Contain("15 دقيقة");
    }

    [Fact]
    public async Task Starting_an_unpaid_booking_says_the_student_must_pay_first()
    {
        var t = await TeacherWithSlots();
        var student = await RegisterLogin("Student");
        var id = (await Json(await Book(student, t))).GetProperty("id").GetGuid();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/accept", t.Token))).EnsureSuccessStatusCode();

        var r = await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/start", t.Token, new { startCode = (string?)null }));
        r.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorMessage(r)).Should().Contain("يدفع الطالب");
    }
}
