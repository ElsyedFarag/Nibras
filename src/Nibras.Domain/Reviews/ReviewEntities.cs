namespace Nibras.Domain.Reviews;

public enum ReviewStatus { Visible = 1, Hidden = 2 }

public enum ReviewReportStatus { Open = 1, Upheld = 2, Dismissed = 3 }

/// <summary>
/// تقييم واحد لكل حجز مكتمل (FR-REV-01): القيد الفريد على BookingId. الإخفاء بدل الحذف (FR-REV-02).
/// لا يُعدَّل التقييم ونصه بعد الإرسال؛ الحالة والرد فقط يتغيران.
/// </summary>
public class Review
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BookingId { get; set; }
    public Guid TeacherId { get; set; }

    /// <summary>الحساب الذي أنشأ الحجز (طالب أو ولي أمر).</summary>
    public Guid AuthorId { get; set; }

    /// <summary>1..5.</summary>
    public int Rating { get; set; }

    public string? Comment { get; set; }
    public ReviewStatus Status { get; set; } = ReviewStatus.Visible;

    public string? HiddenReason { get; set; }
    public Guid? HiddenBy { get; set; }
    public DateTime? HiddenAtUtc { get; set; }

    /// <summary>رد المدرس الوحيد (FR-REV-03).</summary>
    public string? TeacherReply { get; set; }
    public DateTime? TeacherReplyAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>بلاغ عن تقييم مخالف (FR-REV-02). بلاغ واحد لكل مُبلِّغ على التقييم.</summary>
public class ReviewReport
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ReviewId { get; set; }
    public Guid ReportedBy { get; set; }
    public string Reason { get; set; } = "";
    public ReviewReportStatus Status { get; set; } = ReviewReportStatus.Open;
    public DateTime CreatedAtUtc { get; set; }
    public Guid? ReviewedBy { get; set; }
    public DateTime? ReviewedAtUtc { get; set; }
    public string? ReviewNote { get; set; }
}
