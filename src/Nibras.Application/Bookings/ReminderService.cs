using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nibras.Application.Abstractions;
using Nibras.Domain.Bookings;

namespace Nibras.Application.Bookings;

public interface IBookingReminders
{
    /// <summary>يرسل التذكيرات المستحقة (24 ساعة وساعة) ويعيد عدد التذكيرات المرسلة.</summary>
    Task<int> RunAsync(CancellationToken ct);
}

/// <summary>
/// تذكيرات ما قبل الحصة (FR-BKG-10) للطالب/الولي والمدرس. تُرسل مرة واحدة لكل (حجز، نوع، موعد):
/// نحجز الصف الفريد أولًا ثم نُرسل، فالتكرار عند إعادة التشغيل أو تعدد النسخ مستحيل،
/// وثمن ذلك «مرة على الأكثر»: لو سقط الحفظ بعد الحجز لا يُعاد الإرسال.
/// </summary>
public sealed class BookingReminders(
    IAppDbContext db, INotificationService notifications, TimeProvider clock, ILogger<BookingReminders> logger) : IBookingReminders
{
    private const int BatchSize = 200;

    public async Task<int> RunAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var oneHour = now.AddHours(1);

        var bookings = await db.Bookings.AsNoTracking()
            .Where(b => b.Status == BookingStatus.Confirmed && !b.NeedsManualReview && b.StartUtc > now && b.StartUtc <= now.AddHours(24))
            .OrderBy(b => b.StartUtc).Take(BatchSize).ToListAsync(ct);
        if (bookings.Count == 0) return 0;

        var ids = bookings.Select(b => b.Id).ToList();
        var sent = (await db.BookingReminders.AsNoTracking().Where(r => ids.Contains(r.BookingId))
                .Select(r => new { r.BookingId, r.Kind, r.ScheduledStartUtc }).ToListAsync(ct))
            .Select(r => (r.BookingId, r.Kind, r.ScheduledStartUtc)).ToHashSet();

        var count = 0;
        foreach (var b in bookings)
        {
            ReminderKind? due = b.StartUtc <= oneHour
                ? ReminderKind.Hour1
                // تذكير 24 ساعة بلا معنى لحجز أُكّد/أُعيدت جدولته داخل الـ24 ساعة الأخيرة
                : b.UpdatedAtUtc <= b.StartUtc.AddHours(-24) ? ReminderKind.Hours24 : null;
            if (due is not ReminderKind kind || sent.Contains((b.Id, kind, b.StartUtc))) continue;

            db.BookingReminders.Add(new BookingReminder { BookingId = b.Id, Kind = kind, ScheduledStartUtc = b.StartUtc, SentAtUtc = now });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException)
            {
                db.DiscardChanges(); // نسخة أخرى سبقتنا: لا إرسال مكرر
                continue;
            }

            var local = Riyadh.ToLocal(b.StartUtc).ToString("yyyy-MM-dd HH:mm");
            var (type, title) = kind == ReminderKind.Hour1
                ? ("booking.reminder_1h", "حصتك تبدأ بعد ساعة")
                : ("booking.reminder_24h", "تذكير: حصتك غدًا");
            var body = $"موعد الحصة {local} (بالتوقيت المحلي).";
            notifications.Add(b.StudentId, type, title, body, b.Id);
            notifications.Add(b.TeacherId, type, title, body, b.Id);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException ex)
            {
                db.DiscardChanges();
                logger.LogError(ex, "Reminder notifications could not be saved for a booking.");
                continue;
            }
            count++;
        }

        await notifications.FlushOutboundAsync(ct);
        return count;
    }
}
