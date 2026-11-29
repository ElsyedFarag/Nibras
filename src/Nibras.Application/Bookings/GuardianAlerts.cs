using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Domain.Bookings;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Bookings;

/// <summary>
/// إشعار ولي الأمر عند بدء الحصة المنزلية وانتهائها (FR-LOC-07).
/// المستلم هو صاحب الحجز عندما يكون الحجز لمستفيد قاصر (حساب ولي الأمر). الطالب البالغ الذي حجز لنفسه
/// لا يملك ولي أمر مسجلًا في المنصة، ولا تُجمع بيانات تواصل لشخص خارجها، فلا يُرسل له شيء (قرار مفتوح في README).
/// النص لا يتضمن العنوان ولا رمز البدء.
/// </summary>
internal static class GuardianAlerts
{
    public const string Started = "lesson.home_started";
    public const string Ended = "lesson.home_ended";

    public static async Task QueueAsync(
        IAppDbContext db, INotificationService notifications, Booking b, string type, DateTime now, CancellationToken ct)
    {
        if (b.Mode != LessonMode.Home || b.BeneficiaryId is not Guid beneficiaryId) return;

        var teacher = await db.TeacherProfiles.AsNoTracking().Where(t => t.UserId == b.TeacherId)
            .Select(t => t.DisplayName).FirstOrDefaultAsync(ct) ?? "المدرس";
        var student = await db.UserProfiles.AsNoTracking().Where(p => p.UserId == beneficiaryId)
            .Select(p => p.DisplayName).FirstOrDefaultAsync(ct) ?? "ابنكم";
        var time = Riyadh.ToLocal(now).ToString("HH:mm", CultureInfo.InvariantCulture);

        var (title, body) = type == Started
            ? ("بدأت الحصة المنزلية", $"بدأ المدرس {teacher} حصة {student} الساعة {time} (بالتوقيت المحلي).")
            : ("انتهت الحصة المنزلية", $"سجّل المدرس {teacher} انتهاء حصة {student} الساعة {time} (بالتوقيت المحلي).");

        notifications.Add(b.StudentId, type, title, body, b.Id);
    }
}
