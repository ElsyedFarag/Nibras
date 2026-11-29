using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nibras.Application.Notifications;
using Nibras.Domain.Notifications;
using Nibras.Infrastructure.Notifications;
using Nibras.Infrastructure.Persistence;

namespace Nibras.Tests;

// FR-NTF-04: صندوق صادر دائم مع إعادة محاولة بتراجع أسي؛ فشل المزود لا يوقف الحجز ولا يضيع الإشعار.
public sealed partial class BookingFlowTests
{
    private InMemoryOutboundNotifier Notifier => factory.Services.GetRequiredService<InMemoryOutboundNotifier>();

    private Task<List<OutboundNotification>> OutboxOf(Guid userId, string type) =>
        Db(d => d.OutboundNotifications.AsNoTracking().Where(o => o.UserId == userId && o.Type == type).OrderBy(o => o.CreatedAtUtc).ToListAsync());

    private async Task<int> RunOutbox()
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IOutboxProcessor>().ProcessDueAsync(default);
    }

    private async Task MakeDue(Guid rowId, int? attempts = null)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
        var r = await db.OutboundNotifications.SingleAsync(x => x.Id == rowId);
        r.NextAttemptAtUtc = DateTime.UtcNow.AddMinutes(-1);
        if (attempts is int a) r.Attempts = a;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task A_provider_outage_never_fails_the_booking_and_the_notification_is_retried_later()
    {
        var t = await TeacherWithSlots();
        var teacherId = await UserIdOf(t.Token);
        var student = await RegisterLogin("Student");

        Notifier.Fail = true;
        try
        {
            var booked = await Book(student, t);
            booked.StatusCode.Should().Be(System.Net.HttpStatusCode.Created); // العطل الخارجي لا يُفشل الحجز

            var row = (await OutboxOf(teacherId, "booking.requested")).Single();
            row.Status.Should().Be(OutboundStatus.Pending);
            row.Attempts.Should().Be(1);
            row.LastError.Should().Be(nameof(InvalidOperationException)); // نوع الخطأ فقط، لا نص
            row.NextAttemptAtUtc.Should().BeAfter(DateTime.UtcNow);       // مؤجَّل بتراجع
            (await NotificationTypes(t.Token)).Should().Contain("booking.requested"); // الداخلي سليم
            SentTo(teacherId).Should().NotContain(s => s.Type == "booking.requested");

            // لم يحن موعد المحاولة: المهمة لا تلمسه
            await RunOutbox();
            (await OutboxOf(teacherId, "booking.requested")).Single().Attempts.Should().Be(1);

            // عاد المزود وحان الموعد: يُرسل ويُغلق
            Notifier.Fail = false;
            await MakeDue(row.Id);
            await RunOutbox();

            var after = (await OutboxOf(teacherId, "booking.requested")).Single();
            after.Status.Should().Be(OutboundStatus.Sent);
            after.ProcessedAtUtc.Should().NotBeNull();
            SentTo(teacherId).Count(s => s.Type == "booking.requested").Should().Be(1);

            // لا إرسال مكرر عند تكرار المهمة
            await MakeDue(row.Id);
            await RunOutbox();
            SentTo(teacherId).Count(s => s.Type == "booking.requested").Should().Be(1);
        }
        finally { Notifier.Fail = false; }
    }

    [Fact]
    public async Task After_the_maximum_attempts_the_row_becomes_dead_for_review()
    {
        var t = await TeacherWithSlots();
        var teacherId = await UserIdOf(t.Token);
        Notifier.Fail = true;
        try
        {
            await Book(await RegisterLogin("Student"), t);
            var row = (await OutboxOf(teacherId, "booking.requested")).Single();

            await MakeDue(row.Id, attempts: OutboxRules.MaxAttempts - 1);
            await RunOutbox();

            var dead = (await OutboxOf(teacherId, "booking.requested")).Single();
            dead.Status.Should().Be(OutboundStatus.Dead);
            dead.Attempts.Should().Be(OutboxRules.MaxAttempts);

            // الميت لا يُعاد تلقائيًا، ويظهر في حالة الصندوق للمدير
            Notifier.Fail = false;
            await MakeDue(row.Id);
            await RunOutbox();
            (await OutboxOf(teacherId, "booking.requested")).Single().Status.Should().Be(OutboundStatus.Dead);
            var status = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/notifications/outbox", Staff(Nibras.Domain.Identity.Roles.Admin))));
            status.GetProperty("byStatus").GetProperty("Dead").GetInt32().Should().BeGreaterThanOrEqualTo(1);
        }
        finally { Notifier.Fail = false; }
    }

    [Fact]
    public async Task Opting_out_marks_the_row_suppressed_and_internal_only_types_create_no_row()
    {
        var t = await TeacherWithSlots();
        var teacherId = await UserIdOf(t.Token);
        (await PutPrefs(t.Token, new { category = "Bookings", email = false, sms = false })).EnsureSuccessStatusCode();

        var student = await RegisterLogin("Student");
        var id = (await Json(await Book(student, t))).GetProperty("id").GetGuid();
        (await OutboxOf(teacherId, "booking.requested")).Single().Status.Should().Be(OutboundStatus.Suppressed);

        // انتهاء المهلة داخل التطبيق فقط: لا صف صندوق
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
            (await db.Bookings.SingleAsync(x => x.Id == id)).ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<Nibras.Application.Bookings.IBookingMaintenance>().RunAsync(default);
        }
        (await NotificationTypes(t.Token)).Should().Contain("booking.expired");
        (await OutboxOf(teacherId, "booking.expired")).Should().BeEmpty();
    }

    [Fact]
    public void Backoff_grows_exponentially_with_a_one_hour_cap()
    {
        OutboxRules.Backoff(1).Should().Be(TimeSpan.FromMinutes(1));
        OutboxRules.Backoff(2).Should().Be(TimeSpan.FromMinutes(2));
        OutboxRules.Backoff(4).Should().Be(TimeSpan.FromMinutes(8));
        OutboxRules.Backoff(20).Should().Be(TimeSpan.FromHours(1));
    }
}
