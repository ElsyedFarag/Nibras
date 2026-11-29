namespace Nibras.Domain.Disputes;

public enum DisputeStatus { Open = 1, Resolved = 2 }

/// <summary>أسباب فتح النزاع (قائمة مقترحة، FR-LSN-03). تُراجَع مع الدعم والمستشار القانوني.</summary>
public enum DisputeReason
{
    LessonNotHeld = 1,
    TeacherNoShow = 2,
    StudentNoShow = 3,
    QualityIssue = 4,
    SafetyConcern = 5,
    BillingIssue = 6,
    Other = 7
}

public enum DisputeDecision { Rejected = 1, FullRefund = 2, PartialRefund = 3 }

/// <summary>استئناف القرار (FR-LSN-07): مرة واحدة، يراجعه مدير غير صاحب القرار الأول.</summary>
public enum DisputeAppealStatus { Pending = 1, Upheld = 2, Overturned = 3 }

/// <summary>
/// نزاع على حصة مكتملة (FR-LSN-03..05). نزاع واحد لكل حجز (قيد فريد)؛ الاستئناف (FR-LSN-07) «لاحقًا» ولم يُنفَّذ.
/// يُجمِّد فتحُه التسوية لأن الحجز يصير Disputed، ويُغلَق بقرار موثق ومعلَّل.
/// </summary>
public class Dispute
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BookingId { get; set; }
    public Guid OpenedBy { get; set; }

    /// <summary>Student أو Teacher.</summary>
    public string OpenedByRole { get; set; } = "";

    public DisputeReason Reason { get; set; }
    public string Details { get; set; } = "";
    public DisputeStatus Status { get; set; } = DisputeStatus.Open;
    public DateTime CreatedAtUtc { get; set; }

    public DisputeDecision? Decision { get; set; }
    public string? DecisionNote { get; set; }

    /// <summary>مبلغ الاسترداد المقرَّر (للاسترداد الكامل أو الجزئي). التنفيذ المالي عبر طلب استرداد يعتمده المالي.</summary>
    public decimal? RefundAmount { get; set; }

    public Guid? RefundId { get; set; }
    public Guid? DecidedBy { get; set; }
    public DateTime? DecidedAtUtc { get; set; }

    // الاستئناف: من أي طرف غير راضٍ، مرة واحدة، خلال مهلة من القرار
    public DisputeAppealStatus? AppealStatus { get; set; }
    public Guid? AppealedBy { get; set; }
    public string? AppealReason { get; set; }
    public DateTime? AppealedAtUtc { get; set; }
    public Guid? AppealDecidedBy { get; set; }
    public string? AppealNote { get; set; }
    public DateTime? AppealDecidedAtUtc { get; set; }
}
