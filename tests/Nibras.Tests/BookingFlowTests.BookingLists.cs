using FluentAssertions;

namespace Nibras.Tests;

// قوائم الحجوزات (طالب/مدرس) تحمل الحقول التي تعرضها الشاشات، فلا يظهر السعر NaN ولا الاسم/المرحلة فارغين.
public sealed partial class BookingFlowTests
{
    [Fact]
    public async Task Booking_lists_carry_the_fields_the_screens_display()
    {
        var c = await PaidBooking(120m);

        var teacherList = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/bookings?pageSize=50", c.Teacher.Token)));
        var t = teacherList.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == c.BookingId);
        t.GetProperty("price").GetDecimal().Should().Be(120m);
        t.GetProperty("stageNameAr").GetString().Should().NotBeNullOrWhiteSpace();
        t.GetProperty("studentDisplayName").GetString().Should().NotBeNullOrWhiteSpace();
        t.GetProperty("teacherId").GetGuid().Should().Be(c.Teacher.Id);

        var studentList = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/bookings/me?pageSize=50", c.Student)));
        var s = studentList.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == c.BookingId);
        s.GetProperty("total").GetDecimal().Should().Be(120m);
        s.GetProperty("teacherDisplayName").GetString().Should().NotBeNullOrWhiteSpace();
        s.GetProperty("stageNameAr").GetString().Should().NotBeNullOrWhiteSpace();
    }
}
