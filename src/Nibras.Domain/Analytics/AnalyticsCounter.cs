namespace Nibras.Domain.Analytics;

/// <summary>
/// عدّاد يومي مجهول لأحداث قمع الاستخدام (زيارة، بحث، عرض مدرس، بدء حجز).
/// لا معرّف مستخدم ولا IP ولا كوكي ولا سجل لكل حدث: رقم واحد لكل (يوم، حدث)، فلا يمكن ربطه بشخص.
/// </summary>
public class AnalyticsCounter
{
    public DateOnly Day { get; set; }
    public string Event { get; set; } = "";
    public long Count { get; set; }
}
