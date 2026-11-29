namespace Nibras.Infrastructure.Notifications;

/// <summary>
/// إعدادات مزود الرسائل القصيرة. الافتراضي Fake (لا إرسال فعلي). المفتاح يأتي من متغيرات البيئة فقط
/// (Sms__ApiKey) ولا يُكتب في appsettings ولا يُسجَّل.
/// </summary>
public sealed class SmsOptions
{
    public const string Section = "Sms";

    /// <summary>Fake أو Taqnyat.</summary>
    public string Provider { get; set; } = "Fake";

    /// <summary>رمز Bearer من بوابة تقنيات (Developer → Application).</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>اسم مرسل معتمد ومفعّل في حساب تقنيات (يُسجَّل لدى المزود وفق متطلبات CST).</summary>
    public string SenderName { get; set; } = "";

    public string BaseUrl { get; set; } = "https://api.taqnyat.sa/";

    public int TimeoutSeconds { get; set; } = 15;

    public bool IsTaqnyat => Provider.Equals("Taqnyat", StringComparison.OrdinalIgnoreCase);
}
