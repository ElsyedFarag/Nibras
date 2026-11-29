using Nibras.Domain.Teachers;

namespace Nibras.Domain.Bookings;

/// <summary>
/// باقة يعرّفها المدرس: عدد حصص بمادة ومرحلة ونمط محدد، بنسبة خصم على سعر الحصة.
/// لا تحمل رصيدًا ولا مالًا: الشراء ينشئ حجوزات عادية (كل حجز يمر بالقبول والدفع والاسترداد المعتادة)،
/// والخصم يُثبَّت في لقطة سعر كل حجز. بهذا لا يتغير أي مسار مالي قائم.
/// </summary>
public class TeacherPackage
{
    public const int MinSessions = 3;
    public const int MaxSessions = 12;
    public const int MinDiscountPercent = 5;
    public const int MaxDiscountPercent = 30;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TeacherId { get; set; }
    public int SubjectId { get; set; }
    public int StageId { get; set; }

    /// <summary>Home أو Online فقط (ليس Both): الباقة تُحجز بنمط واحد.</summary>
    public LessonMode Mode { get; set; }

    public int Sessions { get; set; }
    public int DiscountPercent { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}
