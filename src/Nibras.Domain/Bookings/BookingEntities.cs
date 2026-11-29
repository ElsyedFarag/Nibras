using Nibras.Domain.Common;
using Nibras.Domain.Teachers;

namespace Nibras.Domain.Bookings;

public enum BookingStatus
{
    PendingTeacherApproval = 1,
    PendingPayment = 2,
    Confirmed = 3,
    InProgress = 4,
    Completed = 5,
    Disputed = 6,
    Rejected = 7,
    Expired = 8,
    Cancelled = 9
}

public enum SlotStatus { Open = 1, Held = 2, Booked = 3 }

public enum AvailabilityExceptionType { Holiday = 1, Block = 2 }

public enum CompletionSource { Manual = 1, Auto = 2 }

/// <summary>عنوان طالب/ولي أمر. الحي إلزامي والتفاصيل اختيارية ومشفّرة على مستوى الحقل (FR-LOC-02).</summary>
public class StudentAddress
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public int CityId { get; set; }
    public int DistrictId { get; set; }
    public string? Label { get; set; }
    public string? DetailsEnc { get; set; }
    public bool IsDefault { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// قاعدة أسبوعية متكررة بالتوقيت المحلي (الرياض). الفترات تُولَّد بطول SlotMinutes يفصل بينها BufferMinutes.
/// </summary>
public class AvailabilityRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TeacherId { get; set; }
    public DayOfWeek DayOfWeek { get; set; }
    public TimeOnly StartLocal { get; set; }
    public TimeOnly EndLocal { get; set; }
    public int SlotMinutes { get; set; }
    public int BufferMinutes { get; set; }
    public LessonMode Mode { get; set; }
    public DateOnly? ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
}

/// <summary>إجازة أو حجب: يوم كامل (الوقتان فارغان) أو نطاق ساعات.</summary>
public class AvailabilityException
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TeacherId { get; set; }
    public DateOnly Date { get; set; }
    public TimeOnly? StartLocal { get; set; }
    public TimeOnly? EndLocal { get; set; }
    public AvailabilityExceptionType Type { get; set; }
    public string? Reason { get; set; }
}

public class AvailabilitySlot
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TeacherId { get; set; }
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public SlotStatus Status { get; set; } = SlotStatus.Open;
    public LessonMode Mode { get; set; }

    /// <summary>رمز تزامن متفائل يُزاد عند كل تغيير (بديل RowVersion المستقل عن المزود).</summary>
    public int Version { get; set; }
}

public class BookingStatusHistory
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BookingId { get; set; }
    public BookingStatus? OldStatus { get; set; }
    public BookingStatus NewStatus { get; set; }
    public Guid? ChangedBy { get; set; }
    public string? Reason { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

public class Booking
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>صاحب الطلب (طالب بالغ أو ولي أمر). القاصر لا يحجز بنفسه.</summary>
    public Guid StudentId { get; set; }

    /// <summary>المستفيد القاصر عند الحجز من ولي الأمر (FR-AUTH-07).</summary>
    public Guid? BeneficiaryId { get; set; }

    public Guid TeacherId { get; set; }
    public int SubjectId { get; set; }
    public int StageId { get; set; }
    public Guid SlotId { get; set; }
    public LessonMode Mode { get; set; }
    public Guid? AddressId { get; set; }

    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }

    public BookingStatus Status { get; private set; } = BookingStatus.PendingTeacherApproval;

    // لقطات السعر من الخادم لحظة الحجز (القسم 5/12): لا تتغير بتغير سعر المدرس لاحقًا
    public decimal PriceSnapshot { get; set; }
    public decimal TravelFeeSnapshot { get; set; }
    public string Currency { get; set; } = Money.Sar;

    public bool GuardianAcknowledged { get; set; }

    /// <summary>حجز ضمن باقة: الباقة، ومعرّف المجموعة المشتراة معًا، ونسبة الخصم المثبتة (PriceSnapshot بعد الخصم).</summary>
    public Guid? PackageId { get; set; }
    public Guid? SeriesId { get; set; }
    public int? PackageDiscountPercent { get; set; }

    /// <summary>كوبون مُطبَّق وقت الحجز وقيمة خصمه (تموّله المنصة من عمولتها). PriceSnapshot هو السعر بعد الخصم.</summary>
    public Guid? CouponId { get; set; }
    public decimal DiscountSnapshot { get; set; }

    // لقطة العمولة وقت الحجز (FR-PAY-04): تعديل القاعدة لاحقًا لا يغيّر حجزًا قائمًا. فارغة للحجوزات السابقة للمرحلة 5.
    public decimal? CommissionRateSnapshot { get; set; }
    public decimal? CommissionAmountSnapshot { get; set; }
    public decimal? TeacherAmountSnapshot { get; set; }
    public Guid? CommissionRuleId { get; set; }

    /// <summary>مهلة الحالة الحالية (قبول المدرس أو الدفع).</summary>
    public DateTime? ExpiresAtUtc { get; set; }

    /// <summary>يُرفع عند إيقاف المدرس لحجز مؤكد (FR-TCH-08).</summary>
    public bool NeedsManualReview { get; set; }

    /// <summary>عدد مرات إعادة الجدولة المعتمدة (FR-BKG-11: مرة واحدة افتراضيًا).</summary>
    public int RescheduleCount { get; set; }

    public Guid? CancelledBy { get; set; }
    public string? StatusReason { get; set; }

    /// <summary>نتيجة الاسترداد المحسوبة عند الإلغاء. التنفيذ المالي في المرحلة 5.</summary>
    public decimal? RefundAmount { get; set; }

    public string IdempotencyKey { get; set; } = "";
    public string RequestHash { get; set; } = "";

    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    public decimal Total => Money.Round(PriceSnapshot + TravelFeeSnapshot);

    /// <summary>
    /// الطريق الوحيد لتغيير الحالة (القسم 7 — قاعدة ثابتة 1). يرمي InvalidStateTransitionException عند انتقال غير مسموح،
    /// ويعيد سجل التاريخ ليُضاف في نفس المعاملة.
    /// </summary>
    public BookingStatusHistory MoveTo(BookingStatus to, Guid? by, string? reason, DateTime now)
    {
        if (!BookingStateMachine.IsAllowed(Status, to))
            throw new InvalidStateTransitionException("Booking", Status.ToString(), to.ToString());

        var from = Status;
        Status = to;
        StatusReason = reason;
        UpdatedAtUtc = now;
        return new BookingStatusHistory
        {
            BookingId = Id, OldStatus = from, NewStatus = to, ChangedBy = by, Reason = reason, CreatedAtUtc = now
        };
    }

    /// <summary>سجل الإنشاء (من لا حالة إلى PendingTeacherApproval).</summary>
    public BookingStatusHistory CreationHistory(Guid by, DateTime now) => new()
    {
        BookingId = Id, OldStatus = null, NewStatus = Status, ChangedBy = by, CreatedAtUtc = now
    };

    public bool IsActiveSlotHolder => Status is
        BookingStatus.PendingTeacherApproval or BookingStatus.PendingPayment or BookingStatus.Confirmed
        or BookingStatus.InProgress or BookingStatus.Completed or BookingStatus.Disputed;
}

/// <summary>جدول الانتقالات المسموحة حرفيًا من القسم 7.1.</summary>
public static class BookingStateMachine
{
    private static readonly Dictionary<BookingStatus, BookingStatus[]> Allowed = new()
    {
        [BookingStatus.PendingTeacherApproval] =
            [BookingStatus.PendingPayment, BookingStatus.Rejected, BookingStatus.Expired, BookingStatus.Cancelled],
        [BookingStatus.PendingPayment] = [BookingStatus.Confirmed, BookingStatus.Expired],
        [BookingStatus.Confirmed] = [BookingStatus.Cancelled, BookingStatus.InProgress],
        [BookingStatus.InProgress] = [BookingStatus.Completed],
        [BookingStatus.Completed] = [BookingStatus.Disputed],
        [BookingStatus.Disputed] = [BookingStatus.Completed, BookingStatus.Cancelled]
    };

    public static bool IsAllowed(BookingStatus from, BookingStatus to) =>
        Allowed.TryGetValue(from, out var targets) && targets.Contains(to);

    public static IReadOnlyList<BookingStatus> TargetsFrom(BookingStatus from) =>
        Allowed.TryGetValue(from, out var t) ? t : [];
}

public class LessonSession
{
    public Guid BookingId { get; set; }

    /// <summary>رمز البدء (4 أرقام) مشفّر؛ للحضوري فقط. يراه الطالب/ولي الأمر ويدخله المدرس (FR-LOC-06).</summary>
    public string? StartCodeEnc { get; set; }

    public int FailedStartAttempts { get; set; }
    public DateTime? SupportAlertAtUtc { get; set; }
    public DateTime? StartedAtUtc { get; set; }
    public DateTime? EndedAtUtc { get; set; }
    public CompletionSource? CompletionSource { get; set; }

    // الدروس الأونلاين (FR-ONL): غرفة فريدة لكل حجز تُنشأ عند أول طلب انضمام داخل النافذة، ورابطها مشفّر.
    public string? MeetingId { get; set; }
    public string? MeetingUrlEnc { get; set; }

    /// <summary>أول دخول لكل طرف (FR-ONL-05). طرف الطالب يشمل ولي الأمر صاحب الحجز. يدعم النزاعات وعدم الحضور.</summary>
    public DateTime? TeacherJoinedAtUtc { get; set; }
    public DateTime? StudentJoinedAtUtc { get; set; }

    /// <summary>تنبيه «الطرف الآخر لم يحضر، يمكنك الإبلاغ» أُرسل مرة واحدة للطرف الحاضر. لا ينفّذ أي إجراء مالي.</summary>
    public DateTime? NoShowNudgedAtUtc { get; set; }
}

public sealed record CancellationTerms(int FullRefundHours = 24, int PartialRefundHours = 6, int PartialPercent = 50);

public sealed record RefundDecision(int LessonRefundPercent, Money LessonRefund, Money TravelRefund)
{
    public Money Total => LessonRefund + TravelRefund;
}

/// <summary>
/// سياسة الإلغاء (القسم 5). الطالب: ≥24 ساعة كامل، 6–24 ساعة 50% من سعر الحصة، <6 بلا استرداد.
/// رسوم الانتقال تُسترد كاملة إذا لم يغادر المدرس — لا يوجد تتبع للمغادرة بعد، فتُفترض كاملة (انظر README).
/// المدرس: استرداد كامل دائمًا.
/// </summary>
public static class CancellationPolicy
{
    public static RefundDecision ForStudent(Money price, Money travelFee, DateTime startUtc, DateTime nowUtc, CancellationTerms terms)
    {
        var hoursBefore = (startUtc - nowUtc).TotalHours;
        var percent = hoursBefore >= terms.FullRefundHours ? 100
            : hoursBefore >= terms.PartialRefundHours ? terms.PartialPercent
            : 0;

        return new RefundDecision(percent, price.Percentage(percent / 100m), travelFee);
    }

    public static RefundDecision ForTeacher(Money price, Money travelFee) => new(100, price, travelFee);
}

/// <summary>ملخص الحصة والواجب بعد انتهائها. سجل وحيد لكل حجز يكتبه المدرس ويقرؤه طرفا الحجز.</summary>
public class LessonNote
{
    public Guid BookingId { get; set; }
    public Guid TeacherId { get; set; }
    public string Summary { get; set; } = "";
    public string? Homework { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}
