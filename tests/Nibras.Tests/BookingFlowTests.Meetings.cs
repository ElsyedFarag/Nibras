using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nibras.Infrastructure.Persistence;

namespace Nibras.Tests;

// FR-ONL: رابط اجتماع فريد لكل حجز أونلاين، نافذة ظهور وانتهاء، وتسجيل أول دخول لكل طرف.
public sealed partial class BookingFlowTests
{
    private string MeetingUrl(Guid bookingId) => $"/api/v1/bookings/{bookingId}/meeting/join";

    private async Task SetBookingTimes(Guid bookingId, DateTime startUtc, DateTime endUtc)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
        var b = await db.Bookings.SingleAsync(x => x.Id == bookingId);
        b.StartUtc = startUtc;
        b.EndUtc = endUtc;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Meeting_link_is_hidden_until_the_start_window_and_expires_two_hours_after_the_end()
    {
        var c = await ConfirmedFarBooking();

        var early = await _client.SendAsync(Req(HttpMethod.Post, MeetingUrl(c.BookingId), c.Student));
        early.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(early)).GetProperty("message").GetString().Should().Contain("15");

        await SetBookingTimes(c.BookingId, DateTime.UtcNow.AddMinutes(-190), DateTime.UtcNow.AddMinutes(-130));
        var late = await _client.SendAsync(Req(HttpMethod.Post, MeetingUrl(c.BookingId), c.Student));
        late.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(late)).GetProperty("message").GetString().Should().Contain("انتهت");
    }

    [Fact]
    public async Task Both_sides_get_the_same_unique_link_and_their_first_join_is_recorded()
    {
        var c = await ConfirmedFarBooking();
        await MoveBookingToNow(c.BookingId);

        var student = await Json(await _client.SendAsync(Req(HttpMethod.Post, MeetingUrl(c.BookingId), c.Student)));
        student.GetProperty("joinedAs").GetString().Should().Be("Student");
        var url = student.GetProperty("url").GetString()!;
        url.Should().StartWith("https://");

        var teacher = await Json(await _client.SendAsync(Req(HttpMethod.Post, MeetingUrl(c.BookingId), c.T.Token)));
        teacher.GetProperty("joinedAs").GetString().Should().Be("Teacher");
        teacher.GetProperty("url").GetString().Should().Be(url);

        // مكرر: الرابط نفسه ولا يتغير وقت الدخول الأول
        DateTime? firstTeacher;
        using (var scope = factory.Services.CreateScope())
        {
            var s = await scope.ServiceProvider.GetRequiredService<NibrasDbContext>().LessonSessions.AsNoTracking().SingleAsync(x => x.BookingId == c.BookingId);
            s.StudentJoinedAtUtc.Should().NotBeNull();
            s.TeacherJoinedAtUtc.Should().NotBeNull();
            s.MeetingUrlEnc.Should().NotBeNull().And.NotContain("https://"); // مشفّر
            firstTeacher = s.TeacherJoinedAtUtc;
        }
        (await Json(await _client.SendAsync(Req(HttpMethod.Post, MeetingUrl(c.BookingId), c.T.Token)))).GetProperty("url").GetString().Should().Be(url);
        using (var scope = factory.Services.CreateScope())
        {
            var s = await scope.ServiceProvider.GetRequiredService<NibrasDbContext>().LessonSessions.AsNoTracking().SingleAsync(x => x.BookingId == c.BookingId);
            s.TeacherJoinedAtUtc.Should().Be(firstTeacher);
        }

        // حجز آخر يحصل على رابط مختلف
        var other = await ConfirmedFarBooking();
        await MoveBookingToNow(other.BookingId);
        var otherUrl = (await Json(await _client.SendAsync(Req(HttpMethod.Post, MeetingUrl(other.BookingId), other.Student)))).GetProperty("url").GetString();
        otherUrl.Should().NotBe(url);
    }

    [Fact]
    public async Task Meeting_link_is_refused_to_strangers_and_for_unconfirmed_bookings()
    {
        var c = await ConfirmedFarBooking();
        await MoveBookingToNow(c.BookingId);
        var stranger = await RegisterLogin("Student");
        (await _client.SendAsync(Req(HttpMethod.Post, MeetingUrl(c.BookingId), stranger))).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // حجز لم يُؤكَّد بعد (بانتظار قبول المدرس)
        var t = await TeacherWithSlots();
        var student = await RegisterLogin("Student");
        var slot = (await SlotsWithStart(t.Id)).First(s => s.Start > DateTime.UtcNow.AddHours(30)).Id;
        var bookingId = (await Json(await Book(student, t, slot))).GetProperty("id").GetGuid();
        (await _client.SendAsync(Req(HttpMethod.Post, MeetingUrl(bookingId), student))).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }
}
