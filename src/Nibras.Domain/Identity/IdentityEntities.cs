using Microsoft.AspNetCore.Identity;

namespace Nibras.Domain.Identity;

public static class Roles
{
    public const string Student = "Student";
    public const string Parent = "Parent";
    public const string Teacher = "Teacher";
    public const string Support = "Support";
    public const string TeacherReviewer = "TeacherReviewer";
    public const string Finance = "Finance";
    public const string Admin = "Admin";

    /// <summary>أدوار الإدارة التي تتطلب مصادقة ثنائية (FR-AUTH-08).</summary>
    public static readonly string[] Staff = [Support, TeacherReviewer, Finance, Admin];

    /// <summary>الأدوار المسموح بها عند التسجيل الذاتي. الإدارة تُنشأ داخليًا فقط.</summary>
    public static readonly string[] SelfRegistrable = [Student, Parent, Teacher];

    public static readonly string[] All = [Student, Parent, Teacher, Support, TeacherReviewer, Finance, Admin];

    /// <summary>دور مخصص = أي دور خارج الأدوار الثابتة (FR-ADM-09). صلاحياته مخزنة كمطالبات للدور (AspNetRoleClaims).</summary>
    public static bool IsCustom(string role) => !All.Contains(role, StringComparer.Ordinal);

    /// <summary>أدوار الإدارة، الثابتة والمخصصة، وكلها تتطلب مصادقة ثنائية.</summary>
    public static bool IsStaffRole(string role) => Staff.Contains(role, StringComparer.Ordinal) || IsCustom(role);
}

/// <summary>
/// كتالوج الصلاحيات الدقيقة (FR-ADM-09). الأدوار المخصصة تركّب منها. إدارة الأدوار نفسها (rbac) للمدير الثابت فقط ولا تُمنح لدور مخصص.
/// </summary>
public static class Permissions
{
    public const string ClaimType = "perm";

    public const string SupportManage = "support.manage";      // التذاكر والنزاعات وبلاغات التقييمات والرسائل
    public const string TeachersReview = "teachers.review";    // مراجعة المدرسين واعتمادهم
    public const string FinanceManage = "finance.manage";      // الاستردادات والمستحقات والعمولات والتقارير المالية
    public const string CatalogManage = "catalog.manage";      // المدن والأحياء والمواد والمراحل
    public const string AuditView = "audit.view";              // سجل التدقيق
    public const string DashboardView = "dashboard.view";      // لوحة المؤشرات
    public const string AccountSupport = "accounts.support";   // مساعدة المستخدمين: فك القفل، إرسال رمز الاستعادة، إعادة إرسال التحقق، الإخراج من الأجهزة
    public const string AccountManage = "accounts.manage";     // الحساسة: تفعيل حساب يدويًا وتغيير الجوال/البريد

    public static readonly IReadOnlyDictionary<string, string> All = new Dictionary<string, string>
    {
        [SupportManage] = "الدعم: التذاكر والنزاعات وبلاغات التقييمات والرسائل",
        [TeachersReview] = "مراجعة المدرسين واعتماد الحسابات",
        [FinanceManage] = "المالية: الاستردادات والمستحقات والعمولات والتقارير",
        [CatalogManage] = "إدارة المدن والأحياء والمواد والمراحل",
        [AuditView] = "عرض سجل التدقيق",
        [DashboardView] = "عرض لوحة المؤشرات التشغيلية",
        [AccountSupport] = "دعم الحسابات: فك القفل ورمز الاستعادة وإعادة إرسال التحقق والإخراج من الأجهزة",
        [AccountManage] = "إدارة الحسابات الحساسة: التفعيل اليدوي وتغيير الجوال أو البريد"
    };
}

public enum Gender { Male = 1, Female = 2 }

public enum OtpPurpose { VerifyAccount = 1, ResetPassword = 2, VerifyContact = 3 }

public enum OtpChannel { Sms = 1, Email = 2 }

public enum ConsentDocumentType { Terms = 1, Privacy = 2, GuardianData = 3 }

public enum GuardianRelationship { Father = 1, Mother = 2, Guardian = 3, Other = 4 }

public enum DataRequestType { Access = 1, Correction = 2, Deletion = 3, Objection = 4 }

public enum DataRequestStatus { Open = 1, InProgress = 2, Completed = 3, Rejected = 4 }

/// <summary>
/// طلب صاحب بيانات (القسم 12.3): اطلاع/تصحيح/حذف/اعتراض، بمهلة DueAtUtc وسجل ومسؤول. المهل والأسس النظامية الدقيقة تؤكدها
/// المراجعة القانونية؛ المهلة قابلة للضبط (Privacy:ResponseDays).
/// </summary>
public class DataSubjectRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public DataRequestType Type { get; set; }
    public DataRequestStatus Status { get; set; } = DataRequestStatus.Open;
    public string Details { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
    public DateTime DueAtUtc { get; set; }
    public Guid? AssignedTo { get; set; }
    public string? ResolutionNote { get; set; }
    public DateTime? ResolvedAtUtc { get; set; }
}

public class AppUser : IdentityUser<Guid>
{
    public AppUser() => Id = Guid.NewGuid(); // معرّفات غير متسلسلة (القسم 12.1)

    /// <summary>حساب تابع (قاصر) بلا بيانات دخول؛ يُدار من حساب ولي الأمر فقط.</summary>
    public bool IsDependent { get; set; }

    public bool IsSuspended { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    /// <summary>وسيلة الدخول الأساسية بريد (UserName = Email)؛ وإلا فهي الجوال. الوسيلة الأخرى «ثانوية» للتواصل والإشعارات فقط ولا تُستخدم للدخول.</summary>
    public bool IsEmailPrimary() => !string.IsNullOrEmpty(Email) && string.Equals(UserName, Email, StringComparison.OrdinalIgnoreCase);
}

public class AppRole : IdentityRole<Guid>
{
    public AppRole() { }
    public AppRole(string name) : base(name) => Id = Guid.NewGuid();
}

public class UserProfile
{
    public Guid UserId { get; set; }
    public string FullName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public Gender? Gender { get; set; }
    public DateOnly? DateOfBirth { get; set; }
    public int? CityId { get; set; }
    public string Locale { get; set; } = "ar";

    /// <summary>صورة الملف الشخصي (StoredFile). null = بلا صورة.</summary>
    public Guid? AvatarFileId { get; set; }
    public DateTime? AvatarUpdatedAtUtc { get; set; }

    /// <summary>هل تظهر صورتي بجانب تقييماتي العلنية للمدرسين؟ (الافتراضي نعم).</summary>
    public bool ShowAvatarInReviews { get; set; } = true;
}

public class ParentStudentLink
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ParentUserId { get; set; }
    public Guid StudentUserId { get; set; }
    public GuardianRelationship Relationship { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
}

public class RefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }

    /// <summary>SHA-256 للرمز؛ لا يُخزَّن الرمز نفسه.</summary>
    public string TokenHash { get; set; } = "";

    /// <summary>تُشارك كل رموز التدوير المتتابعة نفس العائلة؛ كشف إعادة الاستخدام يبطل العائلة كلها.</summary>
    public Guid FamilyId { get; set; }

    public bool MfaVerified { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? RevokedAtUtc { get; set; }
    public Guid? ReplacedById { get; set; }
    public string? DeviceInfo { get; set; }
    public string? IpAddress { get; set; }
}

public class ConsentRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public ConsentDocumentType DocumentType { get; set; }
    public string Version { get; set; } = "";
    public DateTime AcceptedAtUtc { get; set; }
    public string? IpAddress { get; set; }
}

public class OtpChallenge
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public OtpPurpose Purpose { get; set; }
    public OtpChannel Channel { get; set; }

    /// <summary>HMAC-SHA256 للرمز؛ لا يُخزَّن الرمز نفسه.</summary>
    public string CodeHash { get; set; } = "";

    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public int FailedAttempts { get; set; }
    public DateTime? ConsumedAtUtc { get; set; }
}

/// <summary>سجل تدقيق للإضافة فقط (FR-ADM-07). التعديل والحذف مرفوضان في DbContext.</summary>
public class AuditLog
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? ActorId { get; set; }
    public string Action { get; set; } = "";
    public string EntityType { get; set; } = "";
    public string EntityId { get; set; } = "";
    public string? Before { get; set; }
    public string? After { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public string? CorrelationId { get; set; }
    public string? IpAddress { get; set; }
}
