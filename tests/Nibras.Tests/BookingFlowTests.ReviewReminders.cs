using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nibras.Application.Reviews;
using Nibras.Infrastructure.Persistence;

namespace Nibras.Tests;

// تذكير التقييم التلقائي + إشعارات التقييم والرد عليه.
public sealed partial class BookingFlowTests
{
    private async Task<int> RunReviewReminders()
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IReviewReminders>().RunAsync(default);
    }

    /// <summary>سجل الحالات للإضافة فقط، لذا نقدّم نهاية الحصة نفسها لمحاكاة مرور الوقت.</summary>
    private async Task AgeCompletion(Guid bookingId, TimeSpan age)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
        var b = await db.Bookings.SingleAsync(x => x.Id == bookingId);
        b.StartUtc = DateTime.UtcNow - age - TimeSpan.FromHours(1);
        b.EndUtc = DateTime.UtcNow - age;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Review_reminder_is_sent_once_after_the_delay_and_only_to_those_who_have_not_reviewed()
    {
        var pending = await CompletedBooking();
        var reviewed = await CompletedBooking();
        await PostReview(reviewed.Student, reviewed.BookingId, 5, "ممتاز");

        await RunReviewReminders(); // لم تمرّ المهلة بعد
        (await NotificationTypes(pending.Student)).Should().NotContain("review.reminder");

        await AgeCompletion(pending.BookingId, TimeSpan.FromDays(3));
        await AgeCompletion(reviewed.BookingId, TimeSpan.FromDays(3));
        (await RunReviewReminders()).Should().BeGreaterThanOrEqualTo(1);

        (await NotificationTypes(pending.Student)).Should().Contain("review.reminder");
        (await NotificationTypes(reviewed.Student)).Should().NotContain("review.reminder"); // قيّم فلا تذكير
        (await NotificationTypes(pending.Teacher.Token)).Should().NotContain("review.reminder");

        // مرة واحدة فقط
        await RunReviewReminders();
        (await NotificationTypes(pending.Student)).Count(t => t == "review.reminder").Should().Be(1);
    }

    [Fact]
    public async Task No_reminder_after_the_review_window_has_closed()
    {
        var old = await CompletedBooking();
        await AgeCompletion(old.BookingId, TimeSpan.FromDays(30));
        await RunReviewReminders();
        (await NotificationTypes(old.Student)).Should().NotContain("review.reminder");
    }

    [Fact]
    public async Task Teacher_is_told_about_a_new_review_and_the_student_about_the_reply()
    {
        var c = await CompletedBooking();
        (await NotificationTypes(c.Teacher.Token)).Should().NotContain("review.received");

        await PostReview(c.Student, c.BookingId, 4, "جيدة");
        (await NotificationTypes(c.Teacher.Token)).Should().Contain("review.received");

        var reviewId = await Db(async d => (await d.Reviews.AsNoTracking().SingleAsync(r => r.BookingId == c.BookingId)).Id);
        (await NotificationTypes(c.Student)).Should().NotContain("review.reply");
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/reviews/{reviewId}/reply", c.Teacher.Token, new { text = "شكرًا لك." }))).EnsureSuccessStatusCode();
        (await NotificationTypes(c.Student)).Should().Contain("review.reply");
    }
}
