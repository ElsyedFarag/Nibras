namespace Nibras.Domain.Messaging;

public enum MessageReportStatus { Open = 1, Reviewed = 2, Dismissed = 3 }

/// <summary>
/// رسالة ضمن حجز (FR-MSG-01). للإضافة فقط: لا تعديل ولا حذف، حتى لا تُغيَّر الأدلة بعد الإبلاغ.
/// النص يُخزَّن كما أُرسل بعد اجتياز ترشيح معلومات التواصل؛ الرسائل المحجوبة لا تُخزَّن إطلاقًا.
/// </summary>
public class BookingMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BookingId { get; set; }
    public Guid SenderId { get; set; }
    public string Body { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>بلاغ عن رسالة (FR-MSG-03). يقرأ الدعم المحادثات المبلَّغ عنها فقط، ويُسجَّل كل اطلاع في سجل التدقيق.</summary>
public class MessageReport
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid MessageId { get; set; }
    public Guid BookingId { get; set; }
    public Guid ReportedBy { get; set; }
    public string Reason { get; set; } = "";
    public MessageReportStatus Status { get; set; } = MessageReportStatus.Open;
    public DateTime CreatedAtUtc { get; set; }
    public Guid? ReviewedBy { get; set; }
    public DateTime? ReviewedAtUtc { get; set; }
    public string? ReviewNote { get; set; }
}
