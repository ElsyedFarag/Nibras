using Nibras.Application.Abstractions;
using Nibras.Domain.Notifications;

namespace Nibras.Application.Notifications;

/// <summary>
/// مصفوفة الإشعارات (الملحق ج) في مكان واحد: لكل نوع فئته وقنواته الافتراضية، وهل هو نظامي/أمني لا يُعطَّل (FR-NTF-03).
/// الأنواع غير المعروفة تُعامَل كداخل التطبيق فقط (الأكثر تحفظًا) فلا تُرسَل خارجيًا بالخطأ.
/// </summary>
public static class NotificationCatalog
{
    public sealed record Entry(NotificationCategory Category, NotificationChannels Channels, bool Mandatory = false, bool SmsEligible = false);

    private const NotificationChannels InApp = NotificationChannels.InApp;
    private const NotificationChannels AppEmail = NotificationChannels.InApp | NotificationChannels.Email;
    private const NotificationChannels AppSms = NotificationChannels.InApp | NotificationChannels.Sms;

    private static readonly Dictionary<string, Entry> Types = new(StringComparer.Ordinal)
    {
        // الحجوزات
        ["booking.requested"] = new(NotificationCategory.Bookings, AppEmail),
        ["booking.accepted"] = new(NotificationCategory.Bookings, AppEmail),
        ["booking.rejected"] = new(NotificationCategory.Bookings, AppEmail),
        ["lesson.note"] = new(NotificationCategory.Bookings, AppEmail),
        ["booking.confirmed"] = new(NotificationCategory.Bookings, AppEmail),
        ["booking.cancelled"] = new(NotificationCategory.Bookings, AppEmail),
        ["booking.expired"] = new(NotificationCategory.Bookings, InApp),
        ["booking.reschedule_requested"] = new(NotificationCategory.Bookings, AppEmail),
        ["booking.reschedule_approved"] = new(NotificationCategory.Bookings, AppEmail),
        ["booking.reschedule_rejected"] = new(NotificationCategory.Bookings, AppEmail),

        // التذكيرات: بريد افتراضيًا وSMS بحسب التفضيل
        ["booking.no_show_nudge"] = new(NotificationCategory.Reminders, AppEmail),
        ["booking.reminder_24h"] = new(NotificationCategory.Reminders, AppEmail, SmsEligible: true),
        ["booking.reminder_1h"] = new(NotificationCategory.Reminders, AppEmail, SmsEligible: true),

        // المدفوعات والتسوية
        ["payment.refunded"] = new(NotificationCategory.Payments, AppEmail),
        ["payment.failed"] = new(NotificationCategory.Payments, AppEmail),
        ["payment.auto_refund"] = new(NotificationCategory.Payments, AppEmail),
        ["payout.paid"] = new(NotificationCategory.Payments, AppEmail),
        ["payout.requested"] = new(NotificationCategory.Payments, AppEmail),

        ["review.requested"] = new(NotificationCategory.Reviews, AppEmail),
        ["review.reminder"] = new(NotificationCategory.Reviews, AppEmail),
        ["review.received"] = new(NotificationCategory.Reviews, AppEmail),
        ["review.reply"] = new(NotificationCategory.Reviews, AppEmail),

        ["support.replied"] = new(NotificationCategory.Support, AppEmail),
        ["support.status"] = new(NotificationCategory.Support, AppEmail),

        // نظامية/أمنية: لا تُعطَّل (سلامة الحصة المنزلية، النزاعات، قرارات الاعتماد)
        ["lesson.home_started"] = new(NotificationCategory.Account, AppSms, Mandatory: true),
        ["privacy.request_updated"] = new(NotificationCategory.Account, AppEmail, Mandatory: true),
        ["lesson.online_joined"] = new(NotificationCategory.Account, AppEmail, Mandatory: true),
        ["lesson.home_ended"] = new(NotificationCategory.Account, AppSms, Mandatory: true),
        ["dispute.opened"] = new(NotificationCategory.Account, AppEmail, Mandatory: true),
        ["dispute.decided"] = new(NotificationCategory.Account, AppEmail, Mandatory: true),
        ["dispute.appealed"] = new(NotificationCategory.Account, AppEmail, Mandatory: true),
        ["dispute.appeal_decided"] = new(NotificationCategory.Account, AppEmail, Mandatory: true),
        ["teacher.approved"] = new(NotificationCategory.Account, AppEmail, Mandatory: true),
        ["teacher.rejected"] = new(NotificationCategory.Account, AppEmail, Mandatory: true),
        ["account.support_action"] = new(NotificationCategory.Account, AppEmail, Mandatory: true),
        ["teacher.suspended"] = new(NotificationCategory.Account, AppEmail, Mandatory: true),
    };

    public static readonly IReadOnlyList<NotificationCategory> Configurable =
        [NotificationCategory.Bookings, NotificationCategory.Reminders, NotificationCategory.Payments, NotificationCategory.Reviews, NotificationCategory.Support];

    public static Entry Get(string type) =>
        Types.TryGetValue(type, out var e) ? e : new Entry(NotificationCategory.Account, InApp);

    public static IEnumerable<string> KnownTypes => Types.Keys;

    /// <summary>القنوات الفعلية لمستخدم ونوع: الافتراضي من المصفوفة، ثم تفضيل المستخدم ما لم يكن النوع نظاميًا.</summary>
    public static NotificationChannels Resolve(string type, NotificationPreference? pref)
    {
        var e = Get(type);
        if (e.Mandatory || pref is null && !e.SmsEligible) return e.Channels;

        var channels = e.Channels & ~NotificationChannels.Sms; // SMS لا يُرسل إلا بتفعيل صريح وللأنواع المؤهلة
        if (pref is { EmailEnabled: false }) channels &= ~NotificationChannels.Email;
        if (e.SmsEligible && pref is { SmsEnabled: true }) channels |= NotificationChannels.Sms;
        return channels;
    }
}
