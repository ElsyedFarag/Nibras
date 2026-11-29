using System.Net;
using FluentAssertions;

namespace Nibras.Tests;

// إيصال الدفع: للدافع فقط وبعد الدفع، ولا يدّعي أنه فاتورة ضريبية.
public sealed partial class BookingFlowTests
{
    [Fact]
    public async Task Receipt_is_available_to_the_payer_after_payment_only()
    {
        var unpaid = await PayableBooking();
        (await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{unpaid.BookingId}/receipt", unpaid.Student))).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);

        var c = await PaidBooking();
        var r = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{c.BookingId}/receipt", c.Student)));
        r.GetProperty("receiptNumber").GetString().Should().StartWith("NR-");
        r.GetProperty("amount").GetDecimal().Should().BeGreaterThan(0m);
        r.GetProperty("netAmount").GetDecimal().Should().Be(r.GetProperty("amount").GetDecimal());
        r.GetProperty("refundedAmount").GetDecimal().Should().Be(0m);
        r.GetProperty("currency").GetString().Should().Be("SAR");
        r.GetProperty("notice").GetString().Should().Contain("ليس فاتورة ضريبية");
        r.GetProperty("teacherName").GetString().Should().NotBeNullOrWhiteSpace();
        r.GetProperty("bookingId").GetGuid().Should().Be(c.BookingId);

        // المدرس وغير المشاركين وغير المسجَّلين لا يرون إيصال الدافع
        (await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{c.BookingId}/receipt", c.Teacher.Token))).IsSuccessStatusCode.Should().BeFalse();
        var other = await RegisterLogin("Student");
        (await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{c.BookingId}/receipt", other))).IsSuccessStatusCode.Should().BeFalse();
        (await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{c.BookingId}/receipt"))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
