namespace Nibras.Domain.Notifications;

/// <summary>
/// إشعار داخل التطبيق (FR-NTF-01). يُحفظ في وحدة العمل نفسها التي تُحدث الحدث، فلا يضيع إن تعذر الإرسال الخارجي.
/// النص لا يتضمن عنوانًا ولا رقم جوال ولا رمز بدء.
/// </summary>
public class InAppNotification
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }

    /// <summary>مفتاح النوع، مثل lesson.home_started و lesson.home_ended.</summary>
    public string Type { get; set; } = "";

    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public Guid? BookingId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? ReadAtUtc { get; set; }
}
