using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Nibras.Domain.Bookings;
using Nibras.Domain.Catalog;
using Nibras.Domain.Identity;
using Nibras.Domain.Messaging;
using Nibras.Domain.Notifications;
using Nibras.Domain.Payments;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Abstractions;

public interface IAppDbContext
{
    DbSet<StudentAddress> StudentAddresses { get; }
    DbSet<AvailabilityRule> AvailabilityRules { get; }
    DbSet<AvailabilityException> AvailabilityExceptions { get; }
    DbSet<AvailabilitySlot> AvailabilitySlots { get; }
    DbSet<Booking> Bookings { get; }
    DbSet<BookingStatusHistory> BookingStatusHistory { get; }
    DbSet<BookingReminder> BookingReminders { get; }
    DbSet<LessonSession> LessonSessions { get; }
    DbSet<RescheduleRequest> RescheduleRequests { get; }
    DbSet<BookingMessage> BookingMessages { get; }
    DbSet<MessageReport> MessageReports { get; }
    DbSet<Nibras.Domain.Reviews.Review> Reviews { get; }
    DbSet<Nibras.Domain.Reviews.ReviewReport> ReviewReports { get; }
    DbSet<Nibras.Domain.Disputes.Dispute> Disputes { get; }
    DbSet<Nibras.Domain.Support.SupportTicket> SupportTickets { get; }
    DbSet<Nibras.Domain.Support.TicketMessage> TicketMessages { get; }
    DbSet<InAppNotification> InAppNotifications { get; }
    DbSet<NotificationPreference> NotificationPreferences { get; }
    DbSet<OutboundNotification> OutboundNotifications { get; }
    DbSet<Payment> Payments { get; }
    DbSet<PaymentStatusHistory> PaymentStatusHistory { get; }
    DbSet<PaymentWebhookEvent> PaymentWebhookEvents { get; }
    DbSet<Refund> Refunds { get; }
    DbSet<CommissionRule> CommissionRules { get; }
    DbSet<Nibras.Domain.Coupons.Coupon> Coupons { get; }
    DbSet<Nibras.Domain.Announcements.Announcement> Announcements { get; }
    DbSet<Nibras.Domain.Coupons.ReferralCode> ReferralCodes { get; }
    DbSet<Nibras.Domain.Notifications.PushDevice> PushDevices { get; }
    DbSet<Nibras.Domain.Coupons.Referral> Referrals { get; }
    DbSet<CommissionTransaction> CommissionTransactions { get; }
    DbSet<LedgerAccount> LedgerAccounts { get; }
    DbSet<LedgerTransaction> LedgerTransactions { get; }
    DbSet<LedgerEntry> LedgerEntries { get; }
    DbSet<TeacherPayout> TeacherPayouts { get; }
    DbSet<TeacherPayoutItem> TeacherPayoutItems { get; }
    DbSet<TeacherBankAccount> TeacherBankAccounts { get; }
    DbSet<LessonNote> LessonNotes { get; }
    DbSet<Nibras.Domain.Analytics.AnalyticsCounter> AnalyticsCounters { get; }
    DbSet<TeacherPackage> TeacherPackages { get; }
    DbSet<ReconciliationRun> ReconciliationRuns { get; }
    DbSet<Subject> Subjects { get; }
    DbSet<EducationStage> EducationStages { get; }
    DbSet<City> Cities { get; }
    DbSet<District> Districts { get; }
    DbSet<TeacherProfile> TeacherProfiles { get; }
    DbSet<TeacherSubject> TeacherSubjects { get; }
    DbSet<FavoriteTeacher> FavoriteTeachers { get; }
    DbSet<TeacherServiceArea> TeacherServiceAreas { get; }
    DbSet<TeacherDocument> TeacherDocuments { get; }
    DbSet<TeacherChangeRequest> TeacherChangeRequests { get; }
    DbSet<StoredFile> StoredFiles { get; }
    DbSet<AppUser> Users { get; }
    DbSet<UserProfile> UserProfiles { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DbSet<ConsentRecord> ConsentRecords { get; }
    DbSet<DataSubjectRequest> DataSubjectRequests { get; }
    DbSet<OtpChallenge> OtpChallenges { get; }
    DbSet<ParentStudentLink> ParentStudentLinks { get; }
    DbSet<AuditLog> AuditLogs { get; }
    DatabaseFacade Database { get; }

    /// <summary>يتخلى عن كل تغيير غير محفوظ في السياق (بعد فشل حفظ) كي لا يُحفظ لاحقًا بالخطأ.</summary>
    void DiscardChanges();
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>سياق الطلب الحالي (يُنفَّذ في طبقة API).</summary>
public interface ICurrentUser
{
    Guid? UserId { get; }
    Guid? SessionFamilyId { get; }
    string? IpAddress { get; }
    string? UserAgent { get; }
    string? CorrelationId { get; }

    /// <summary>هل المستخدم الحالي مدير ثابت؟ يُقرأ من الرمز لا من القاعدة.</summary>
    bool IsAdmin => false;
}

/// <summary>مرسل رموز التحقق. التنفيذ الحقيقي (SMS/بريد) يُضاف لاحقًا خلف هذه الواجهة.</summary>
public interface IOtpSender
{
    Task SendAsync(OtpChannel channel, string destination, string code, OtpPurpose purpose, CancellationToken ct);
}

public sealed record AccessToken(string Value, DateTime ExpiresAtUtc);

/// <summary>غرفة اجتماع أنشأها المزود: معرّف عند المزود ورابط الدخول.</summary>
public sealed record MeetingRoom(string Id, string Url);

/// <summary>
/// تجريد مزود الاجتماعات (FR-ONL-01). الغرفة فريدة لكل حجز وغير قابلة للتخمين. التسجيل غير مُفعَّل (FR-ONL-04):
/// لا تمرّر أي تنفيذات خيار تسجيل. المزود الحقيقي قرار مفتوح؛ ويمنع Program.cs التنفيذ التجريبي في Production.
/// </summary>
public interface IMeetingProvider
{
    Task<MeetingRoom> CreateRoomAsync(Guid bookingId, DateTime startUtc, DateTime endUtc, CancellationToken ct);

    /// <summary>
    /// رابط الدخول الشخصي لمشارك: المزودات التي تدعم المصادقة بـ JWT (Jitsi بتوكن، JaaS) تُصدر رمزًا قصير العمر باسم المشارك
    /// وصلاحيته (المدرس مشرف) وبلا تسجيل. الافتراضي: رابط الغرفة كما هو.
    /// </summary>
    string JoinUrl(string roomUrl, MeetingParticipant who, DateTime expiresUtc) => roomUrl;
}

public sealed record MeetingParticipant(Guid UserId, string DisplayName, bool IsModerator);

public interface ITokenService
{
    AccessToken CreateAccessToken(AppUser user, IReadOnlyCollection<string> roles, Guid sessionFamilyId, bool mfaVerified, IReadOnlyCollection<string>? permissions = null);
    string GenerateRefreshToken();
    string HashToken(string token);
}

public interface IAuditLogger
{
    /// <summary>يضيف سجل تدقيق إلى وحدة العمل الحالية؛ يحفظه المستدعي مع تغييراته.</summary>
    void Log(string action, string entityType, string entityId, object? before = null, object? after = null, Guid? actorId = null);
}


/// <summary>تشفير على مستوى الحقل للبيانات السرية (تفاصيل العنوان، رمز البدء) — القسم 8.2.</summary>
public interface IFieldCipher
{
    string Protect(string plaintext);
    string Unprotect(string protectedValue);
}

public static class FieldCipherExtensions
{
    /// <summary>للعرض فقط: مفتاح تشفير مفقود (مجلد dp-keys استُبدل) يعطي null بدل أن يُسقط القائمة كلها بـ 500. لا تُستخدم في التحقق.</summary>
    public static string? TryUnprotect(this IFieldCipher cipher, string protectedValue)
    {
        try { return cipher.Unprotect(protectedValue); }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
    }
}


/// <summary>التحقق من اختبار «لست روبوتًا» (Cloudflare Turnstile). معطّل افتراضيًا (Captcha:Provider = None).</summary>
public interface ICaptchaVerifier
{
    bool Enabled { get; }
    Task<bool> VerifyAsync(string? token, string? remoteIp, CancellationToken ct);
}
