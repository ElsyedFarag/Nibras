namespace Nibras.Domain.Announcements;

public enum AnnouncementLevel { Info = 1, Success = 2, Warning = 3, Promo = 4 }

/// <summary>All الجميع، Guests الزوار غير المسجلين، Students الطلاب وأولياء الأمور، Teachers المدرسون، SignedIn كل من سجّل دخوله.</summary>
public enum AnnouncementAudience { All = 1, Guests = 2, Students = 3, Teachers = 4, SignedIn = 5 }

/// <summary>إعلان عام يظهر أعلى المنصة للجمهور المحدد خلال فترة معيّنة. لا يحوي بيانات شخصية.</summary>
public class Announcement
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public AnnouncementLevel Level { get; set; } = AnnouncementLevel.Info;
    public AnnouncementAudience Audience { get; set; } = AnnouncementAudience.All;

    /// <summary>رابط اختياري: مسار داخلي يبدأ بـ / أو https.</summary>
    public string? LinkUrl { get; set; }
    public string? LinkLabel { get; set; }

    public DateTime StartsAtUtc { get; set; }
    public DateTime? EndsAtUtc { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>هل يستطيع الزائر إخفاءه؟ التنبيهات الحرجة يمكن جعلها غير قابلة للإخفاء.</summary>
    public bool Dismissible { get; set; } = true;

    /// <summary>الأعلى أولًا.</summary>
    public int Priority { get; set; }

    public Guid CreatedBy { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    public bool IsLive(DateTime now) => IsActive && StartsAtUtc <= now && (EndsAtUtc is null || now < EndsAtUtc);
}
