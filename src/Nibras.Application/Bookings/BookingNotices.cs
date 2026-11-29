using System.Globalization;
using Nibras.Application.Abstractions;
using Nibras.Domain.Bookings;

namespace Nibras.Application.Bookings;

/// <summary>
/// إشعارات دورة الحجز (الملحق ج). تضيف الإشعارات الداخلية إلى وحدة العمل الحالية؛ يحفظها المستدعي مع تغييره
/// ثم يستدعي FlushOutboundAsync. القنوات والتفضيلات تُحسم في NotificationCatalog لا هنا. النصوص بلا عنوان أو بيانات اتصال.
/// </summary>
internal static class BookingNotices
{
    private static string When(Booking b) => Riyadh.ToLocal(b.StartUtc).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public static void Requested(INotificationService n, Booking b) =>
        n.Add(b.TeacherId, "booking.requested", "طلب حجز جديد", $"وصلك طلب حجز لموعد {When(b)} (بالتوقيت المحلي). أمامك مهلة لقبوله أو رفضه.", b.Id);

    public static void Accepted(INotificationService n, Booking b) =>
        n.Add(b.StudentId, "booking.accepted", "قُبل طلب حجزك", "قبل المدرس طلبك. أكمل الدفع خلال المهلة لتأكيد الحجز.", b.Id);

    public static void Rejected(INotificationService n, Booking b) =>
        n.Add(b.StudentId, "booking.rejected", "تعذّر قبول طلب حجزك", "اعتذر المدرس عن هذا الموعد. يمكنك اختيار موعد أو مدرس آخر.", b.Id);

    /// <summary>الإلغاء: الطرفان (الملحق ج). صيغة محايدة تذكر من ألغى دون كشف السبب الحر.</summary>
    public static void Cancelled(INotificationService n, Booking b, bool byTeacher)
    {
        var who = byTeacher ? "المدرس" : "الطالب";
        var body = $"أُلغي الحجز المقرر في {When(b)} (بالتوقيت المحلي) من قِبل {who}. تفاصيل الاسترداد إن وُجد تظهر في الحجز.";
        n.Add(b.StudentId, "booking.cancelled", "تم إلغاء الحجز", body, b.Id);
        n.Add(b.TeacherId, "booking.cancelled", "تم إلغاء الحجز", body, b.Id);
    }

    /// <summary>انتهاء مهلة القبول أو الدفع: الطرفان، داخل التطبيق فقط.</summary>
    public static void Expired(INotificationService n, Booking b, string reason)
    {
        var body = reason switch
        {
            "teacher_suspended" => "أُلغي الطلب لأن حساب المدرس أُوقف مؤقتًا.",
            _ => "انتهت مهلة الطلب قبل اكتماله. يمكنك حجز موعد جديد."
        };
        n.Add(b.StudentId, "booking.expired", "انتهت مهلة الطلب", body, b.Id);
        n.Add(b.TeacherId, "booking.expired", "انتهت مهلة الطلب", body, b.Id);
    }

    public static void ReviewRequested(INotificationService n, Booking b) =>
        n.Add(b.StudentId, "review.requested", "قيّم حصتك", "اكتملت حصتك. شاركنا تقييمك لمساعدة غيرك في اختيار المدرس المناسب.", b.Id);
}
