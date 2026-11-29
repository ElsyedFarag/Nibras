namespace Nibras.Domain.Notifications;

public enum OutboundStatus { Pending = 1, Sent = 2, Suppressed = 3, Dead = 4 }

/// <summary>
/// صف صندوق صادر (Outbox) لإشعار بقناة خارجية (FR-NTF-04). يُحفظ مع الحدث في المعاملة نفسها، ثم يُرسل فورًا أو بإعادة محاولة بتراجع أسي.
/// القنوات لا تُخزَّن: تُحسم لحظة الإرسال من آخر تفضيلات المستخدم. اسم الاستثناء فقط يُحفظ عند الفشل، بلا نص.
/// </summary>
public class OutboundNotification
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string Type { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public OutboundStatus Status { get; set; } = OutboundStatus.Pending;
    public int Attempts { get; set; }
    public DateTime NextAttemptAtUtc { get; set; }
    public string? LastError { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? ProcessedAtUtc { get; set; }
}
