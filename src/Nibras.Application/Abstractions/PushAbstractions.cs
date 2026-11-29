namespace Nibras.Application.Abstractions;

/// <summary>
/// إعدادات Web Push (VAPID). تُولَّد المفاتيح بـ scripts\new-vapid-keys.ps1 وتوضع في secrets.json أو متغيرات البيئة فقط.
/// بغيابها تبقى الميزة معطّلة والموقع يعمل كما هو.
/// </summary>
public sealed class PushOptions
{
    public const string Section = "Push";
    public string PublicKey { get; set; } = "";
    public string PrivateKey { get; set; } = "";
    public string Subject { get; set; } = "mailto:support@nibras.sa";
    public bool IsConfigured => PublicKey.Length >= 80 && PrivateKey.Length >= 40;
}

/// <summary>يرسل تنبيه دفع لأجهزة المستخدمين. best-effort: لا يرمي ولا يؤخر الطلب. الحمولة عنوان عام فقط (بلا نص الإشعار).</summary>
public interface IPushSender
{
    Task SendAsync(IReadOnlyCollection<(Guid UserId, string Title)> items, CancellationToken ct = default);
}

public sealed class NullPushSender : IPushSender
{
    public Task SendAsync(IReadOnlyCollection<(Guid UserId, string Title)> items, CancellationToken ct = default) => Task.CompletedTask;
}
