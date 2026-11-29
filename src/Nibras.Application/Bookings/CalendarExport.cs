using System.Globalization;
using System.Text;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Bookings;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Bookings;

// تصدير حصة مؤكدة كملف تقويم (iCalendar) يفتحه Google/Apple/Outlook. لا يتضمن عنوانًا ولا رابط اجتماع (يبقيان داخل المنصة).

public sealed record CalendarFileDto(byte[] Content, string FileName);

public sealed record BookingCalendarQuery(Guid BookingId) : IRequest<CalendarFileDto>;

internal sealed class BookingCalendarHandler(IAppDbContext db, ICurrentUser current, TimeProvider clock)
    : IRequestHandler<BookingCalendarQuery, CalendarFileDto>
{
    public async Task<CalendarFileDto> Handle(BookingCalendarQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var b = await BookingGuard.LoadForParticipantAsync(db, q.BookingId, userId, ct);
        if (b.Status != BookingStatus.Confirmed)
            throw AppException.Validation("booking", "يتوفر ملف التقويم للحصص المؤكدة فقط.");

        var subject = await db.Subjects.AsNoTracking().Where(s => s.Id == b.SubjectId).Select(s => s.NameAr).FirstAsync(ct);
        var teacher = await db.TeacherProfiles.AsNoTracking().Where(t => t.UserId == b.TeacherId).Select(t => t.DisplayName).FirstAsync(ct);

        var text = IcsBuilder.Build(b.Id, $"نبراس: حصة {subject}",
            $"المدرس: {teacher}\n{(b.Mode == LessonMode.Online ? "حصة أونلاين" : "حصة منزلية")}\nالتفاصيل داخل منصة نبراس.",
            b.StartUtc, b.EndUtc, clock.GetUtcNow().UtcDateTime);
        return new CalendarFileDto(new UTF8Encoding(false).GetBytes(text), $"nibras-lesson-{b.Id:N}.ics");
    }
}

public static class IcsBuilder
{
    /// <param name="description">نص خام (يجوز فيه سطر جديد)؛ يُهرَّب داخليًا.</param>
    public static string Build(Guid id, string summary, string description, DateTime startUtc, DateTime endUtc, DateTime nowUtc)
    {
        var lines = new List<string>
        {
            "BEGIN:VCALENDAR",
            "VERSION:2.0",
            "PRODID:-//Nibras//Lessons//AR",
            "CALSCALE:GREGORIAN",
            "METHOD:PUBLISH",
            "BEGIN:VEVENT",
            $"UID:{id:N}@nibras",
            $"DTSTAMP:{Stamp(nowUtc)}",
            $"DTSTART:{Stamp(startUtc)}",
            $"DTEND:{Stamp(endUtc)}",
            $"SUMMARY:{Escape(summary)}",
            $"DESCRIPTION:{Escape(description)}",
            "BEGIN:VALARM",
            "TRIGGER:-PT1H",
            "ACTION:DISPLAY",
            "DESCRIPTION:تذكير بالحصة",
            "END:VALARM",
            "END:VEVENT",
            "END:VCALENDAR"
        };
        var sb = new StringBuilder();
        foreach (var l in lines) sb.Append(Fold(l)).Append("\r\n");
        return sb.ToString();
    }

    public static string Stamp(DateTime utc) =>
        DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    public static string Escape(string v) =>
        v.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\r\n", "\\n").Replace("\n", "\\n");

    /// <summary>طي الأسطر عند 75 بايت (RFC 5545) دون قطع حرف UTF-8 متعدد البايتات.</summary>
    public static string Fold(string line)
    {
        var sb = new StringBuilder();
        var bytes = 0;
        foreach (var rune in line.EnumerateRunes())
        {
            var n = rune.Utf8SequenceLength;
            if (bytes + n > 75) { sb.Append("\r\n "); bytes = 1; }
            sb.Append(rune.ToString());
            bytes += n;
        }
        return sb.ToString();
    }
}
