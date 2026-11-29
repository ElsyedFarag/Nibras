using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Domain.Bookings;

namespace Nibras.Application.Reviews;

public interface IReviewReminders
{
    /// <summary>يذكّر من لم يقيّم حصة مكتملة، مرة واحدة لكل حجز، ما دامت مهلة التقييم قائمة. يعيد عدد التذكيرات.</summary>
    Task<int> RunAsync(CancellationToken ct);
}

/// <summary>
/// تذكير تقييم واحد بعد <c>Reviews:ReminderAfterHours</c> (افتراضيًا 48 ساعة) من نهاية الحصة المكتملة لمن لم يقيّم بعد.
/// لا جدول جديد: وجود إشعار review.reminder للحجز يعني أنه أُرسل، فلا يتكرر ولو أُعيد تشغيل الخدمة.
/// الإرسال لصاحب الحجز (الطالب أو ولي الأمر) لأنه الوحيد الذي يملك التقييم.
/// </summary>
public sealed class ReviewReminders(IAppDbContext db, INotificationService notifications, IOptions<ReviewOptions> options, TimeProvider clock) : IReviewReminders
{
    private const int BatchSize = 200;
    public const string Type = "review.reminder";

    public async Task<int> RunAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var windowDays = ReviewRules.ClampWindow(options.Value.WindowDays);
        var after = ReviewRules.ClampReminderAfter(options.Value.ReminderAfterHours);
        var dueBefore = now.AddHours(-after);
        var windowStart = now.AddDays(-windowDays);

        var due = await (
            from b in db.Bookings.AsNoTracking()
            where b.Status == BookingStatus.Completed
            let completedAt = b.EndUtc // الاكتمال يقع بعد نهاية الحصة، فالحساب من النهاية متحفظ: لا يُذكَّر أحد بعد إغلاق مهلته
            where completedAt <= dueBefore && completedAt > windowStart
                  && !db.Reviews.Any(r => r.BookingId == b.Id)
                  && !db.InAppNotifications.Any(n => n.BookingId == b.Id && n.Type == Type)
            orderby completedAt
            select new { b.Id, b.StudentId, CompletedAt = completedAt }
        ).Take(BatchSize).ToListAsync(ct);
        if (due.Count == 0) return 0;

        foreach (var x in due)
        {
            var daysLeft = Math.Max(1, (int)Math.Ceiling((x.CompletedAt.AddDays(windowDays) - now).TotalDays));
            notifications.Add(x.StudentId, Type, "لا تنسَ تقييم حصتك",
                $"رأيك يساعد غيرك في اختيار المدرس المناسب. يمكنك التقييم خلال {daysLeft} يومًا.", x.Id);
        }

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { db.DiscardChanges(); return 0; }
        await notifications.FlushOutboundAsync(ct);
        return due.Count;
    }
}
