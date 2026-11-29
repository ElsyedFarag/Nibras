using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nibras.Domain.Bookings;
using Nibras.Infrastructure.Persistence;

namespace Nibras.Tests;

// لوحة ولي الأمر: الأبناء وحصصهم القادمة والمكتملة مع ملخص المدرس.
public sealed partial class BookingFlowTests
{
    [Fact]
    public async Task Guardian_dashboard_lists_children_upcoming_and_completed_lessons_with_notes()
    {
        var ctx = await ConfirmedHomeBooking();
        const string dash = "/api/v1/me/guardian/dashboard";

        var before = await Json(await _client.SendAsync(Req(HttpMethod.Get, dash, ctx.ParentToken)));
        var kid = before.GetProperty("children").EnumerateArray().Single();
        kid.GetProperty("fullName").GetString().Should().Be(ChildName);
        kid.GetProperty("upcomingCount").GetInt32().Should().Be(1);
        kid.GetProperty("completedLessons").GetInt32().Should().Be(0);
        kid.GetProperty("upcoming").EnumerateArray().Single().GetProperty("bookingId").GetGuid().Should().Be(ctx.BookingId);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
            var b = await db.Bookings.SingleAsync(x => x.Id == ctx.BookingId);
            var now = DateTime.UtcNow;
            b.MoveTo(BookingStatus.InProgress, null, null, now);
            b.MoveTo(BookingStatus.Completed, null, null, now);
            b.StartUtc = now.AddHours(-2);
            b.EndUtc = now.AddHours(-1);
            db.LessonNotes.Add(new LessonNote
            {
                BookingId = b.Id, TeacherId = b.TeacherId, Summary = "راجعنا الكسور وحللنا أمثلة", Homework = "حل التمارين 1 إلى 5",
                CreatedAtUtc = now, UpdatedAtUtc = now
            });
            await db.SaveChangesAsync();
        }

        var after = await Json(await _client.SendAsync(Req(HttpMethod.Get, dash, ctx.ParentToken)));
        after.GetProperty("totalCompleted").GetInt32().Should().Be(1);
        var k2 = after.GetProperty("children").EnumerateArray().Single();
        k2.GetProperty("upcomingCount").GetInt32().Should().Be(0);
        k2.GetProperty("completedLessons").GetInt32().Should().Be(1);
        k2.GetProperty("completedHours").GetDouble().Should().Be(1.0);
        k2.GetProperty("pendingHomework").GetInt32().Should().Be(1);
        var last = k2.GetProperty("recent").EnumerateArray().Single();
        last.GetProperty("summary").GetString().Should().Contain("الكسور");
        last.GetProperty("homework").GetString().Should().Be("حل التمارين 1 إلى 5");
    }

    [Fact]
    public async Task Guardian_dashboard_is_private_to_the_parent_and_empty_without_children()
    {
        var ctx = await ConfirmedHomeBooking();
        var other = await RegisterLogin("Parent");
        var empty = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/guardian/dashboard", other)));
        empty.GetProperty("children").GetArrayLength().Should().Be(0);

        // المدرس والطالب العادي لا يملكان صلاحية الولي
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/guardian/dashboard", ctx.TeacherToken))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/guardian/dashboard", null))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
