namespace Nibras.Application.Abstractions;

/// <summary>أنواع الأحداث الفورية المرسلة للواجهة. الحدث خفيف (نوع + معرّف حجز اختياري) ولا يحمل بيانات؛ الواجهة تعيد جلب ما يخصها بصلاحياتها.</summary>
public static class RealtimeEvents
{
    public const string Notification = "notification";
    public const string Booking = "booking";
    public const string Message = "message";
    /// <summary>تغيّر في طوابير الإدارة (دعم، نزاعات، بلاغات، مراجعة معلمين). يصل لموظفي الإدارة فقط.</summary>
    public const string Admin = "admin";
}

/// <summary>
/// ينبّه المستخدمين المتصلين بأن بياناتهم تغيّرت (FR-NTF). التنفيذ الحقيقي SignalR في طبقة API؛ الافتراضي لا يفعل شيئًا (اختبارات، مهام خلفية).
/// لا يُفشل الحفظ أبدًا: أي فشل في الإرسال يُهمَل.
/// </summary>
public interface IRealtimePublisher
{
    Task PublishAsync(IReadOnlyCollection<Guid> userIds, string type, Guid? bookingId, CancellationToken ct = default);

    /// <summary>ينبّه موظفي الإدارة المتصلين (مجموعة staff). الافتراضي لا يفعل شيئًا.</summary>
    Task PublishToStaffAsync(string type, CancellationToken ct = default) => Task.CompletedTask;
}

public sealed class NullRealtimePublisher : IRealtimePublisher
{
    public Task PublishAsync(IReadOnlyCollection<Guid> userIds, string type, Guid? bookingId, CancellationToken ct = default) => Task.CompletedTask;
}
