namespace Nibras.Application.Bookings;

/// <summary>
/// سياسات الحجز القابلة للضبط (القسم 5: لا قيم صلبة). القيم الافتراضية هي «المقترحة» في الوثيقة وغير معتمدة رسميًا.
/// </summary>
public sealed class BookingOptions
{
    public const string Section = "Booking";

    public int AcceptanceHours { get; set; } = 12;               // قبول المدرس خلال 12 ساعة
    public int AcceptanceMinHoursBeforeStart { get; set; } = 2;  // أو قبل الحصة بساعتين أيهما أقرب
    public int PaymentWindowMinutes { get; set; } = 30;          // مهلة الدفع
    public int MinLeadHours { get; set; } = 3;                   // لا حجز لفترة تبدأ خلال أقل من هذه المدة
    public int FullRefundHours { get; set; } = 24;
    public int PartialRefundHours { get; set; } = 6;
    public int PartialRefundPercent { get; set; } = 50;
    public int StartWindowEarlyMinutes { get; set; } = 15;       // بدء الحصة قبل موعدها حتى 15 دقيقة
    public int MaxStartCodeAttempts { get; set; } = 3;           // FR-LOC-06
    public int AutoCompleteHours { get; set; } = 24;             // FR-LSN-02
    public int AddressHideAfterDays { get; set; } = 7;           // FR-LOC-04
    public int GenerationWeeks { get; set; } = 8;                // FR-BKG-01
    public int MaxAddresses { get; set; } = 10;

    /// <summary>الباقات (حزم حجوزات بخصم). إيقافها يخفيها ويمنع الشراء الجديد دون المساس بحجوزات قائمة.</summary>
    public bool PackagesEnabled { get; set; } = true;

    /// <summary>الأونلاين: يُتاح الرابط قبل الموعد بـ StartWindowEarlyMinutes (FR-ONL-02) ويُغلق بعد نهاية الحصة بهذه المدة (FR-ONL-03).</summary>
    public int MeetingExpiryHoursAfterEnd { get; set; } = 2;

    /// <summary>عدم الحضور (FR-LSN-06، القسم 5): ينتظر الطرف الحاضر هذه المدة بعد موعد البدء قبل الإبلاغ، ويُقبل الإبلاغ حتى هذه الساعات بعد النهاية.</summary>
    public int NoShowWaitMinutes { get; set; } = 15;
    public int NoShowReportHoursAfterEnd { get; set; } = 24;

    /// <summary>مهلة فتح النزاع بعد انتهاء الحصة (FR-LSN-03، مقترح 48 ساعة غير معتمد).</summary>
    public int DisputeWindowHours { get; set; } = 48;

    /// <summary>مهلة استئناف قرار النزاع بالأيام من صدور القرار (FR-LSN-07، مقترح 3 أيام غير معتمد).</summary>
    public int DisputeAppealWindowDays { get; set; } = 3;

    // إعادة الجدولة (FR-BKG-11): مرة واحدة قبل 24 ساعة، بموافقة الطرف الآخر
    public int RescheduleMinHours { get; set; } = 24;
    public int MaxReschedules { get; set; } = 1;
    public int RescheduleResponseHours { get; set; } = 12;
    public int MaxRescheduleRequests { get; set; } = 3;           // سقف الطلبات (تشمل المرفوضة) منعًا للإزعاج

    /// <summary>
    /// سياسة سلامة (القسم 5 «يحتاج اعتماد»): القاصر في حصة منزلية يتطلب دائمًا إقرار حضور ولي أمر بالغ.
    /// عند false يكفي تطابق الجنس.
    /// </summary>
    public bool MinorsAlwaysRequireGuardianAck { get; set; } = true;
}

/// <summary>التوقيت المحلي للمنصة: الرياض UTC+3 دون توقيت صيفي، فيُستخدم إزاحة ثابتة لثبات الاختبارات (FR-BKG-02).</summary>
public static class Riyadh
{
    public static readonly TimeSpan Offset = TimeSpan.FromHours(3);

    public static DateTime ToUtc(DateOnly date, TimeOnly time) =>
        DateTime.SpecifyKind(date.ToDateTime(time) - Offset, DateTimeKind.Utc);

    public static DateTime ToLocal(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).Add(Offset);

    public static DateOnly TodayLocal(DateTime utcNow) => DateOnly.FromDateTime(ToLocal(utcNow));

    /// <summary>للرسائل الموجهة للمستخدم: «4:45 م».</summary>
    public static string Time12(DateTime utc)
    {
        var l = ToLocal(utc);
        var h = l.Hour % 12 == 0 ? 12 : l.Hour % 12;
        return $"{h}:{l.Minute:00} {(l.Hour < 12 ? "ص" : "م")}";
    }

    /// <summary>«اليوم» أو «غدًا» أو التاريخ (يوم/شهر)، بالتوقيت المحلي.</summary>
    public static string DayLabel(DateTime utc, DateTime utcNow)
    {
        var d = DateOnly.FromDateTime(ToLocal(utc));
        var today = TodayLocal(utcNow);
        if (d == today) return "اليوم";
        if (d == today.AddDays(1)) return "غدًا";
        return $"{d.Day}/{d.Month}";
    }
}
