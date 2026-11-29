namespace Nibras.Domain.Notifications;

/// <summary>جهاز/متصفح اشترك المستخدم فيه بتنبيهات Web Push. النقطة (Endpoint) فريدة، والمفتاحان من المتصفح لتشفير الحمولة.</summary>
public class PushDevice
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string Endpoint { get; set; } = "";
    public string P256dh { get; set; } = "";
    public string Auth { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
}
