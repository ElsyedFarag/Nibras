namespace Nibras.Domain.Bookings;

public enum ReminderKind { Hours24 = 1, Hour1 = 2 }

/// <summary>
/// سجل تذكير أُرسل (FR-BKG-10). القيد الفريد (الحجز، النوع، الموعد) هو ما يمنع التكرار عند إعادة تشغيل المهام أو تعدد النسخ؛
/// وتتضمن الأفضلية موعد الحصة لأن إعادة الجدولة المعتمدة تستحق تذكيرًا جديدًا للموعد الجديد.
/// </summary>
public class BookingReminder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BookingId { get; set; }
    public ReminderKind Kind { get; set; }
    public DateTime ScheduledStartUtc { get; set; }
    public DateTime SentAtUtc { get; set; }
}
