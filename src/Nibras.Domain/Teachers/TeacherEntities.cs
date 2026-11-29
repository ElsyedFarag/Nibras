using Nibras.Domain.Common;

namespace Nibras.Domain.Teachers;

[Flags]
public enum LessonMode
{
    None = 0,
    Home = 1,
    Online = 2,
    Both = Home | Online
}

public enum TeacherVerificationStatus
{
    Draft = 1,
    PendingReview = 2,
    Approved = 3,
    Rejected = 4,
    Suspended = 5
}

public enum TeacherDocumentType
{
    NationalIdOrIqama = 1,
    Qualification = 2,
    CriminalRecord = 3,   // مطلوبة لمدرسي الدروس المنزلية (القسم 5)
    Other = 4
}

public enum DocumentReviewStatus { Pending = 1, Approved = 2, Rejected = 3 }

public enum FileScanStatus { Pending = 1, Clean = 2, Infected = 3, Failed = 4 }

public enum ChangeRequestStatus { Pending = 1, Approved = 2, Rejected = 3 }

public class TeacherProfile
{
    public Guid UserId { get; set; }

    // حقول عامة غير جوهرية: تُعدَّل دون مراجعة
    public string DisplayName { get; set; } = "";
    public string Bio { get; set; } = "";
    public string Experience { get; set; } = "";

    /// <summary>رموز لغات مفصولة بفواصل، مثل "ar,en".</summary>
    public string Languages { get; set; } = "ar";

    public LessonMode LessonModes { get; set; }

    // حقول جوهرية (FR-TCH-07): تعديلها بعد الاعتماد يمر بطلب تغيير
    public string LegalName { get; set; } = "";
    public string Qualification { get; set; } = "";

    public TeacherVerificationStatus VerificationStatus { get; private set; } = TeacherVerificationStatus.Draft;
    public bool IsPublished { get; private set; }

    public string? StatusReason { get; private set; }
    public Guid? StatusChangedBy { get; private set; }
    public DateTime? StatusChangedAtUtc { get; private set; }
    public DateTime? SubmittedAtUtc { get; private set; }

    /// <summary>0..1 — يُحسب آليًا من القبول والإلغاء والاستجابة عند توفر الحجوزات (المرحلة 4+).</summary>
    public decimal? ReliabilityScore { get; set; }

    /// <summary>قيم مجمّعة تُحدَّث من وحدة التقييمات (المرحلة 6)؛ لا تُعدَّل من الملف.</summary>
    public decimal? RatingAverage { get; set; }
    public int RatingCount { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    public bool IsEditableDirectly =>
        VerificationStatus is TeacherVerificationStatus.Draft or TeacherVerificationStatus.Rejected;

    /// <summary>الظهور في البحث والحجز يتطلب الاعتماد + تفعيل النشر (FR-TCH-01/06).</summary>
    public bool IsVisible => VerificationStatus == TeacherVerificationStatus.Approved && IsPublished;

    public void Submit(DateTime now)
    {
        if (VerificationStatus is not (TeacherVerificationStatus.Draft or TeacherVerificationStatus.Rejected))
            throw Invalid(TeacherVerificationStatus.PendingReview);

        VerificationStatus = TeacherVerificationStatus.PendingReview;
        SubmittedAtUtc = now;
        Touch(null, null, now);
    }

    /// <summary>اعتماد أولي أو إعادة تفعيل بعد إيقاف. لا ينشر تلقائيًا؛ النشر قرار المدرس.</summary>
    public void Approve(Guid reviewer, DateTime now)
    {
        if (VerificationStatus is not (TeacherVerificationStatus.PendingReview or TeacherVerificationStatus.Suspended))
            throw Invalid(TeacherVerificationStatus.Approved);

        VerificationStatus = TeacherVerificationStatus.Approved;
        Touch(null, reviewer, now);
    }

    public void Reject(Guid reviewer, string reason, DateTime now)
    {
        if (VerificationStatus != TeacherVerificationStatus.PendingReview)
            throw Invalid(TeacherVerificationStatus.Rejected);

        VerificationStatus = TeacherVerificationStatus.Rejected;
        Touch(reason, reviewer, now);
    }

    public void Suspend(Guid reviewer, string reason, DateTime now)
    {
        if (VerificationStatus != TeacherVerificationStatus.Approved)
            throw Invalid(TeacherVerificationStatus.Suspended);

        VerificationStatus = TeacherVerificationStatus.Suspended;
        IsPublished = false;
        Touch(reason, reviewer, now);
    }

    public void Publish()
    {
        if (VerificationStatus != TeacherVerificationStatus.Approved)
            throw new InvalidStateTransitionException("TeacherPublish", VerificationStatus.ToString(), "Published");
        IsPublished = true;
    }

    public void Unpublish() => IsPublished = false;

    private void Touch(string? reason, Guid? by, DateTime now)
    {
        StatusReason = reason;
        StatusChangedBy = by;
        StatusChangedAtUtc = now;
        UpdatedAtUtc = now;
    }

    private InvalidStateTransitionException Invalid(TeacherVerificationStatus to) =>
        new("TeacherProfile", VerificationStatus.ToString(), to.ToString());
}

public class TeacherSubject
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TeacherId { get; set; }
    public int SubjectId { get; set; }
    public int StageId { get; set; }

    /// <summary>Home أو Online أو Both. يجب أن يكون ضمن أنماط المدرس.</summary>
    public LessonMode Mode { get; set; }

    public decimal Price { get; set; }
    public int DurationMinutes { get; set; }
}

public class TeacherServiceArea
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TeacherId { get; set; }
    public int CityId { get; set; }
    public int DistrictId { get; set; }
    public decimal TravelFee { get; set; }
    public bool IsActive { get; set; } = true;
}

public class TeacherDocument
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TeacherId { get; set; }
    public TeacherDocumentType DocumentType { get; set; }
    public Guid FileId { get; set; }
    public DocumentReviewStatus Status { get; set; } = DocumentReviewStatus.Pending;
    public Guid? ReviewedBy { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public string? RejectionReason { get; set; }
    public DateTime UploadedAtUtc { get; set; }
}

/// <summary>مرجع لملف في التخزين الخاص. لا يحمل اسم الملف الأصلي.</summary>
public class StoredFile
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>مفتاح عشوائي من الخادم؛ لا يُكشف للعميل.</summary>
    public string StorageKey { get; set; } = "";

    public string ContentType { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public FileScanStatus ScanStatus { get; set; } = FileScanStatus.Pending;
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>تعديل جوهري مقترح على ملف معتمد؛ يبقى المنشور بصيغته السابقة حتى قرار المراجع (FR-TCH-07).</summary>
public class TeacherChangeRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TeacherId { get; set; }

    /// <summary>JSON لـ TeacherChangePayload (يعرّفه طبقة Application).</summary>
    public string PayloadJson { get; set; } = "{}";

    public ChangeRequestStatus Status { get; set; } = ChangeRequestStatus.Pending;
    public DateTime CreatedAtUtc { get; set; }
    public Guid? ReviewedBy { get; set; }
    public DateTime? ReviewedAtUtc { get; set; }
    public string? Reason { get; set; }
}

/// <summary>مدرس مفضّل لطالب/ولي أمر (FR-SRCH-06). القيد الفريد (المستخدم، المدرس) يجعل الإضافة متكررة الأثر بلا ازدواج.</summary>
public class FavoriteTeacher
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid TeacherId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}
