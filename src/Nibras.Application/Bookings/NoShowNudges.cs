using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Domain.Bookings;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Bookings;

public interface INoShowNudges
{
    /// <summary>ينبّه الطرف الحاضر في حصة أونلاين مؤكدة غاب عنها الطرف الآخر بعد مهلة الانتظار، ويعيد عدد التنبيهات.</summary>
    Task<int> RunAsync(CancellationToken ct);
}

/// <summary>
/// كشف عدم الحضور الأونلاين (FR-LSN-06) بصيغة متحفظة: بعد انتهاء مهلة الانتظار إن دخل طرف واحد فقط (من سجل الدخول)
/// يُرسَل له تنبيه مرة واحدة ليبلّغ. لا يُلغى الحجز ولا يتحرك مال تلقائيًا؛ القرار يبقى للبلاغ الصريح
/// (ReportNoShowCommand) لأن غياب الدخول قد يكون عطلًا تقنيًا. الحضوري خارج النطاق (لا سجل دخول).
/// </summary>
public sealed class NoShowNudges(IAppDbContext db, INotificationService notifications, IOptions<BookingOptions> options, TimeProvider clock) : INoShowNudges
{
    private const int BatchSize = 200;

    public async Task<int> RunAsync(CancellationToken ct)
    {
        var o = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var startedBefore = now.AddMinutes(-o.NoShowWaitMinutes);

        var due = await (from s in db.LessonSessions
                         join b in db.Bookings on s.BookingId equals b.Id
                         where b.Status == BookingStatus.Confirmed && b.Mode == LessonMode.Online
                               && b.StartUtc <= startedBefore && b.EndUtc > now
                               && s.NoShowNudgedAtUtc == null
                               && ((s.TeacherJoinedAtUtc != null) != (s.StudentJoinedAtUtc != null))
                         select new { Session = s, Booking = b })
            .OrderBy(x => x.Booking.StartUtc).Take(BatchSize).ToListAsync(ct);
        if (due.Count == 0) return 0;

        foreach (var x in due)
        {
            var teacherPresent = x.Session.TeacherJoinedAtUtc is not null;
            x.Session.NoShowNudgedAtUtc = now; // مرة واحدة فقط
            notifications.Add(teacherPresent ? x.Booking.TeacherId : x.Booking.StudentId, "booking.no_show_nudge",
                "الطرف الآخر لم يدخل الحصة بعد",
                $"مضت {o.NoShowWaitMinutes} دقيقة على موعد الحصة ولم يدخل الطرف الآخر. يمكنك الإبلاغ عن عدم الحضور من صفحة الحجز.", x.Booking.Id);
        }

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { db.DiscardChanges(); return 0; }
        await notifications.FlushOutboundAsync(ct);
        return due.Count;
    }
}
