using System.Net;
using System.Text.Json;
using FluentAssertions;

namespace Nibras.Tests;

// إنهاء الحصة خطوتان: المدرس يسجّل الإنهاء ثم الطالب يؤكد. القوائم تُظهر الحالة الوسيطة للطرفين.
public sealed partial class BookingFlowTests
{
    private async Task<bool> TeacherEndedInList(string token, string path, Guid bookingId)
    {
        var list = await Json(await _client.SendAsync(Req(HttpMethod.Get, path, token)));
        return list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == bookingId).GetProperty("teacherEnded").GetBoolean();
    }

    [Fact]
    public async Task Lesson_end_is_two_step_and_lists_show_the_in_between_state()
    {
        var c = await PaidBooking();
        await MoveBookingToNow(c.BookingId);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/start", c.Teacher.Token, new { startCode = "" }))).EnsureSuccessStatusCode();

        // قبل أن ينهي المدرس: لا يستطيع الطالب التأكيد، ولا تظهر العلامة
        (await TeacherEndedInList(c.Student, "/api/v1/bookings/me?pageSize=50", c.BookingId)).Should().BeFalse();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/confirm-completion", c.Student))).StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/complete", c.Teacher.Token))).EnsureSuccessStatusCode();

        // بعد إنهاء المدرس: العلامة ظاهرة للطرفين، وإنهاء ثانٍ مرفوض
        (await TeacherEndedInList(c.Student, "/api/v1/bookings/me?pageSize=50", c.BookingId)).Should().BeTrue();
        (await TeacherEndedInList(c.Teacher.Token, "/api/v1/teacher/bookings?pageSize=50", c.BookingId)).Should().BeTrue();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/complete", c.Teacher.Token))).StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/confirm-completion", c.Student))).EnsureSuccessStatusCode();
    }
}
