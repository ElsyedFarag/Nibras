namespace Nibras.Domain.Notifications;

/// <summary>فئات الإشعار القابلة لتفضيلات المستخدم. «Account» نظامية/أمنية ولا تُضبط (FR-NTF-03).</summary>
public enum NotificationCategory { Bookings = 1, Reminders = 2, Payments = 3, Reviews = 4, Support = 5, Account = 6 }

/// <summary>
/// تفضيل المستخدم للقنوات الخارجية لفئة. الإشعار داخل التطبيق دائمًا مفعّل (سجل المستخدم)، فالتفضيل يخص البريد وSMS فقط.
/// غياب الصف = الافتراضي: بريد مفعّل، SMS معطّل.
/// </summary>
public class NotificationPreference
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public NotificationCategory Category { get; set; }
    public bool EmailEnabled { get; set; } = true;
    public bool SmsEnabled { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}
