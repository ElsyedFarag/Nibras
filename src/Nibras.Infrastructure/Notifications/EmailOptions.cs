namespace Nibras.Infrastructure.Notifications;

/// <summary>
/// إعدادات البريد. الافتراضي None (لا إرسال بريد). Smtp يعمل مع أي مزود SMTP (SES، SendGrid، Office365...).
/// كلمة المرور تأتي من متغيرات البيئة فقط (Email__Password) ولا تُكتب في appsettings ولا تُسجَّل.
/// </summary>
public sealed class EmailOptions
{
    public const string Section = "Email";

    /// <summary>None أو Smtp.</summary>
    public string Provider { get; set; } = "None";

    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;

    /// <summary>STARTTLS/TLS مفعّل افتراضيًا؛ لا يُعطَّل إلا لخادم محلي للتجربة.</summary>
    public bool UseSsl { get; set; } = true;

    public string Username { get; set; } = "";
    public string Password { get; set; } = "";

    /// <summary>عنوان المرسل المعتمد لدى المزود (SPF/DKIM مضبوطان على نطاقه).</summary>
    public string FromAddress { get; set; } = "";
    public string FromName { get; set; } = "نبراس";

    /// <summary>عنوان الموقع العام (https://…). إن وُجد يظهر زر «افتح نبراس» في الرسائل.</summary>
    public string SiteUrl { get; set; } = "";

    public int TimeoutSeconds { get; set; } = 20;

    public bool IsSmtp => Provider.Equals("Smtp", StringComparison.OrdinalIgnoreCase);
}
