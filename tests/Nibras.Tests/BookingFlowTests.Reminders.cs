using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nibras.Application.Bookings;
using Nibras.Domain.Bookings;
using Nibras.Infrastructure.Persistence;

namespace Nibras.Tests;

// FR-BKG-10: تذكيرات قبل الحصة بـ 24 ساعة وساعة، مرة واحدة لكل تذكير ولا تتكرر عند إعادة تشغيل المهام.
public sealed partial class BookingFlowTests
{
    /// <summary>يضع موعد الحجز بعد المدة المعطاة، و«آخر تحديث» قبل 48 ساعة (حجز مؤكَّد منذ زمن) ما لم يُحدَّد غير ذلك.</summary>
    private async Task SetStart(Guid bookingId, TimeSpan fromNow, TimeSpan? updatedAgo = null, bool needsReview = false)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
        var b = await db.Bookings.SingleAsync(x => x.Id == bookingId);
        b.StartUtc = DateTime.UtcNow.Add(fromNow);
        b.EndUtc = b.StartUtc.AddHours(1);
        b.UpdatedAtUtc = DateTime.UtcNow - (updatedAgo ?? TimeSpan.FromHours(48));
        b.NeedsManualReview = needsReview;
        await db.SaveChangesAsync();
    }

    private async Task<int> RunReminders()
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IBookingReminders>().RunAsync(default);
    }

    private Task<List<BookingReminder>> RemindersOf(Guid bookingId) =>
        Db(d => d.BookingReminders.AsNoTracking().Where(r => r.BookingId == bookingId).OrderBy(r => r.Kind).ToListAsync());

    private async Task<int> NotificationsOfType(string token, string type) =>
        (await Notifications(token, "?pageSize=100")).GetProperty("items").EnumerateArray()
            .Count(i => i.GetProperty("type").GetString() == type);

    [Fact]
    public async Task One_hour_reminder_goes_to_student_and_teacher_exactly_once()
    {
        var c = await PaidBooking();
        await SetStart(c.BookingId, TimeSpan.FromMinutes(30));

        await RunReminders();
        (await RemindersOf(c.BookingId)).Select(r => r.Kind).Should().Equal(ReminderKind.Hour1);
        (await NotificationsOfType(c.Student, "booking.reminder_1h")).Should().Be(1);
        (await NotificationsOfType(c.Teacher.Token, "booking.reminder_1h")).Should().Be(1);

        // إعادة تشغيل المهمة لا تكرر الإرسال
        await RunReminders();
        await RunReminders();
        (await RemindersOf(c.BookingId)).Should().HaveCount(1);
        (await NotificationsOfType(c.Student, "booking.reminder_1h")).Should().Be(1);
        (await NotificationsOfType(c.Teacher.Token, "booking.reminder_1h")).Should().Be(1);
    }

    [Fact]
    public async Task Day_before_reminder_then_one_hour_reminder_each_once()
    {
        var c = await PaidBooking();
        await SetStart(c.BookingId, TimeSpan.FromHours(20));

        await RunReminders();
        (await RemindersOf(c.BookingId)).Select(r => r.Kind).Should().Equal(ReminderKind.Hours24);
        (await NotificationsOfType(c.Student, "booking.reminder_24h")).Should().Be(1);

        // يقترب الموعد: تذكير الساعة فقط، دون تكرار تذكير اليوم
        await SetStart(c.BookingId, TimeSpan.FromMinutes(45));
        await RunReminders();
        await RunReminders();
        (await RemindersOf(c.BookingId)).Select(r => r.Kind).Should().BeEquivalentTo([ReminderKind.Hours24, ReminderKind.Hour1]);
        (await NotificationsOfType(c.Student, "booking.reminder_24h")).Should().Be(1);
        (await NotificationsOfType(c.Student, "booking.reminder_1h")).Should().Be(1);
    }

    [Fact]
    public async Task No_day_before_reminder_for_a_booking_confirmed_inside_the_last_24_hours()
    {
        var c = await PaidBooking();
        await SetStart(c.BookingId, TimeSpan.FromHours(10), updatedAgo: TimeSpan.FromMinutes(1));

        await RunReminders();

        (await RemindersOf(c.BookingId)).Should().BeEmpty();
        (await NotificationsOfType(c.Student, "booking.reminder_24h")).Should().Be(0);
    }

    [Fact]
    public async Task Nothing_is_sent_outside_the_window_for_the_past_or_for_bookings_flagged_for_review()
    {
        var far = await PaidBooking();
        await SetStart(far.BookingId, TimeSpan.FromHours(30));
        var past = await PaidBooking();
        await SetStart(past.BookingId, TimeSpan.FromMinutes(-10));
        var flagged = await PaidBooking();
        await SetStart(flagged.BookingId, TimeSpan.FromMinutes(30), needsReview: true);

        await RunReminders();

        (await RemindersOf(far.BookingId)).Should().BeEmpty();
        (await RemindersOf(past.BookingId)).Should().BeEmpty();
        (await RemindersOf(flagged.BookingId)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_rescheduled_booking_gets_a_new_reminder_for_the_new_time()
    {
        var c = await PaidBooking();
        await SetStart(c.BookingId, TimeSpan.FromMinutes(40));
        await RunReminders();
        (await RemindersOf(c.BookingId)).Should().HaveCount(1);

        await SetStart(c.BookingId, TimeSpan.FromMinutes(50)); // موعد جديد بعد إعادة الجدولة
        await RunReminders();

        (await RemindersOf(c.BookingId)).Should().HaveCount(2);
        (await NotificationsOfType(c.Student, "booking.reminder_1h")).Should().Be(2);
    }
}
