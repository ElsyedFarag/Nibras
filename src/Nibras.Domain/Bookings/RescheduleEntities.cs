namespace Nibras.Domain.Bookings;

public enum RescheduleStatus
{
    Pending = 1,
    Approved = 2,
    Rejected = 3,
    Withdrawn = 4,
    Expired = 5,
    /// <summary>أُلغي تلقائيًا لأن الحجز لم يعد مؤكدًا (إلغاء مثلًا).</summary>
    Cancelled = 6
}

/// <summary>
/// طلب إعادة جدولة (FR-BKG-11): يقترح أحد طرفي الحجز فترة جديدة ويوافق عليها الطرف الآخر.
/// الموعد القديم يبقى محجوزًا للحجز حتى الموافقة، والفترة المقترحة تُحجز (Held) طوال انتظار الرد.
/// طلب معلّق واحد فقط لكل حجز (فهرس فريد مُرشَّح).
/// </summary>
public class RescheduleRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BookingId { get; set; }
    public Guid ProposedSlotId { get; set; }
    public Guid RequestedBy { get; set; }
    public RescheduleStatus Status { get; set; } = RescheduleStatus.Pending;

    public DateTime OriginalStartUtc { get; set; }
    public DateTime ProposedStartUtc { get; set; }
    public DateTime ProposedEndUtc { get; set; }

    public string? Reason { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }

    public Guid? RespondedBy { get; set; }
    public DateTime? RespondedAtUtc { get; set; }
    public string? ResponseReason { get; set; }
}
