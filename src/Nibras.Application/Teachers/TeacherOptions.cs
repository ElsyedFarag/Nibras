namespace Nibras.Application.Teachers;

/// <summary>
/// قواعد المدرسين القابلة للضبط (القسم 5: لا قيم صلبة). القيم الافتراضية أدناه **افتراضات تطوير**
/// لم تُعتمد في سجل القرارات (حدود السعر مثلًا)، وتُضبط عبر الإعدادات.
/// </summary>
public sealed class TeacherRules
{
    public const string Section = "Teachers";

    public decimal MinPrice { get; set; } = 20m;
    public decimal MaxPrice { get; set; } = 1000m;
    public decimal MaxTravelFee { get; set; } = 200m;
    public int[] AllowedDurationsMinutes { get; set; } = [30, 45, 60, 90, 120];
    public int MaxOffers { get; set; } = 100;
    public int MaxServiceAreas { get; set; } = 200;
    public int MaxDocuments { get; set; } = 20;
    public long MaxDocumentBytes { get; set; } = 5 * 1024 * 1024; // 5MB (FR-TCH-04)
    public int DocumentUrlTtlMinutes { get; set; } = 5;
    public string[] AllowedLanguages { get; set; } = ["ar", "en", "ur", "fr", "tr"];
}

/// <summary>
/// صيغة الترتيب الافتراضي (FR-SRCH-04) — موثقة وقابلة للضبط، ولا ترتيب مدفوع:
/// score = WeightRating × تقييم_موزون + WeightReliability × (موثوقية أو NeutralReliability)
/// تقييم_موزون = (n × avg + m × C) / (n + m)  — متوسط بايزي: n عدد التقييمات، m = MinVotes، C = PriorMean.
/// الملاءمة (تطابق المادة/المرحلة) مضمونة بالتصفية؛ والتوفر يُضاف في المرحلة 4 (وزنه صفر الآن).
/// </summary>
public sealed class SearchRankingOptions
{
    public const string Section = "SearchRanking";

    public decimal PriorMean { get; set; } = 4.0m;
    public decimal MinVotes { get; set; } = 5m;
    public decimal WeightRating { get; set; } = 0.7m;
    public decimal WeightReliability { get; set; } = 0.3m;
    public decimal NeutralReliability { get; set; } = 0.5m;
}
