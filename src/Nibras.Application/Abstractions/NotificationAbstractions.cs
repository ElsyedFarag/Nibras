namespace Nibras.Application.Abstractions;

/// <summary>
/// قناة الإرسال الخارجي (SMS/بريد/دفع). المزود غير معتمد بعد (القسم 13)، فالتنفيذ الحالي تجريبي
/// ويمنع Program.cs تشغيله في Production. يُستدعى بعد حفظ الإشعار الداخلي ولا يُفشل الحدث الأصلي عند تعذره.
/// </summary>
public interface IOutboundNotifier
{
    /// <summary>القنوات الخارجية المطلوبة فقط (بريد و/أو SMS)؛ الإشعار الداخلي محفوظ مسبقًا ولا يمر هنا.</summary>
    Task SendAsync(Guid userId, string type, string title, string body, NotificationChannels channels, CancellationToken ct);
}

[Flags]
public enum NotificationChannels
{
    None = 0,
    InApp = 1,
    Email = 2,
    Sms = 4
}

/// <summary>
/// إنشاء الإشعارات: <see cref="Add"/> يضيف الإشعار الداخلي إلى وحدة العمل الحالية (يحفظه المستدعي مع تغييراته)،
/// و<see cref="FlushOutboundAsync"/> يرسل الخارجي بعد الحفظ (best-effort، الفشل يُسجَّل بنوع الإشعار فقط).
/// </summary>
public interface INotificationService
{
    void Add(Guid userId, string type, string title, string body, Guid? bookingId = null);
    Task FlushOutboundAsync(CancellationToken ct);
}
