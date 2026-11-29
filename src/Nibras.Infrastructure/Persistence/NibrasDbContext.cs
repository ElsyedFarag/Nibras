using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Nibras.Application.Abstractions;
using Nibras.Domain.Bookings;
using Nibras.Domain.Catalog;
using Nibras.Domain.Identity;
using Nibras.Domain.Messaging;
using Nibras.Domain.Notifications;
using Nibras.Domain.Payments;
using Nibras.Domain.Teachers;

namespace Nibras.Infrastructure.Persistence;

public sealed class NibrasDbContext(DbContextOptions<NibrasDbContext> options)
    : IdentityDbContext<AppUser, AppRole, Guid>(options), IAppDbContext
{
    public DbSet<UserProfile> UserProfiles => Set<UserProfile>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<ConsentRecord> ConsentRecords => Set<ConsentRecord>();
    public DbSet<OtpChallenge> OtpChallenges => Set<OtpChallenge>();
    public DbSet<ParentStudentLink> ParentStudentLinks => Set<ParentStudentLink>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    public DbSet<StudentAddress> StudentAddresses => Set<StudentAddress>();
    public DbSet<AvailabilityRule> AvailabilityRules => Set<AvailabilityRule>();
    public DbSet<AvailabilityException> AvailabilityExceptions => Set<AvailabilityException>();
    public DbSet<AvailabilitySlot> AvailabilitySlots => Set<AvailabilitySlot>();
    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<BookingStatusHistory> BookingStatusHistory => Set<BookingStatusHistory>();
    public DbSet<BookingReminder> BookingReminders => Set<BookingReminder>();
    public DbSet<FavoriteTeacher> FavoriteTeachers => Set<FavoriteTeacher>();
    public DbSet<LessonSession> LessonSessions => Set<LessonSession>();
    public DbSet<DataSubjectRequest> DataSubjectRequests => Set<DataSubjectRequest>();
    public DbSet<RescheduleRequest> RescheduleRequests => Set<RescheduleRequest>();
    public DbSet<BookingMessage> BookingMessages => Set<BookingMessage>();
    public DbSet<MessageReport> MessageReports => Set<MessageReport>();
    public DbSet<Nibras.Domain.Reviews.Review> Reviews => Set<Nibras.Domain.Reviews.Review>();
    public DbSet<Nibras.Domain.Reviews.ReviewReport> ReviewReports => Set<Nibras.Domain.Reviews.ReviewReport>();
    public DbSet<Nibras.Domain.Disputes.Dispute> Disputes => Set<Nibras.Domain.Disputes.Dispute>();
    public DbSet<Nibras.Domain.Support.SupportTicket> SupportTickets => Set<Nibras.Domain.Support.SupportTicket>();
    public DbSet<Nibras.Domain.Support.TicketMessage> TicketMessages => Set<Nibras.Domain.Support.TicketMessage>();
    public DbSet<InAppNotification> InAppNotifications => Set<InAppNotification>();
    public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();
    public DbSet<OutboundNotification> OutboundNotifications => Set<OutboundNotification>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<PaymentStatusHistory> PaymentStatusHistory => Set<PaymentStatusHistory>();
    public DbSet<PaymentWebhookEvent> PaymentWebhookEvents => Set<PaymentWebhookEvent>();
    public DbSet<Refund> Refunds => Set<Refund>();
    public DbSet<CommissionRule> CommissionRules => Set<CommissionRule>();
    public DbSet<Nibras.Domain.Coupons.Coupon> Coupons => Set<Nibras.Domain.Coupons.Coupon>();
    public DbSet<Nibras.Domain.Announcements.Announcement> Announcements => Set<Nibras.Domain.Announcements.Announcement>();
    public DbSet<Nibras.Domain.Notifications.PushDevice> PushDevices => Set<Nibras.Domain.Notifications.PushDevice>();
    public DbSet<Nibras.Domain.Coupons.ReferralCode> ReferralCodes => Set<Nibras.Domain.Coupons.ReferralCode>();
    public DbSet<Nibras.Domain.Coupons.Referral> Referrals => Set<Nibras.Domain.Coupons.Referral>();
    public DbSet<CommissionTransaction> CommissionTransactions => Set<CommissionTransaction>();
    public DbSet<LedgerAccount> LedgerAccounts => Set<LedgerAccount>();
    public DbSet<LedgerTransaction> LedgerTransactions => Set<LedgerTransaction>();
    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
    public DbSet<TeacherPayout> TeacherPayouts => Set<TeacherPayout>();
    public DbSet<TeacherPayoutItem> TeacherPayoutItems => Set<TeacherPayoutItem>();
    public DbSet<TeacherBankAccount> TeacherBankAccounts => Set<TeacherBankAccount>();
    public DbSet<LessonNote> LessonNotes => Set<LessonNote>();
    public DbSet<Nibras.Domain.Analytics.AnalyticsCounter> AnalyticsCounters => Set<Nibras.Domain.Analytics.AnalyticsCounter>();
    public DbSet<TeacherPackage> TeacherPackages => Set<TeacherPackage>();
    public DbSet<ReconciliationRun> ReconciliationRuns => Set<ReconciliationRun>();
    public DbSet<Subject> Subjects => Set<Subject>();
    public DbSet<EducationStage> EducationStages => Set<EducationStage>();
    public DbSet<City> Cities => Set<City>();
    public DbSet<District> Districts => Set<District>();
    public DbSet<TeacherProfile> TeacherProfiles => Set<TeacherProfile>();
    public DbSet<TeacherSubject> TeacherSubjects => Set<TeacherSubject>();
    public DbSet<TeacherServiceArea> TeacherServiceAreas => Set<TeacherServiceArea>();
    public DbSet<TeacherDocument> TeacherDocuments => Set<TeacherDocument>();
    public DbSet<TeacherChangeRequest> TeacherChangeRequests => Set<TeacherChangeRequest>();
    public DbSet<StoredFile> StoredFiles => Set<StoredFile>();

    private bool IsSqlServer => Database.ProviderName == "Microsoft.EntityFrameworkCore.SqlServer";
    private string? Schema(string name) => IsSqlServer ? name : null; // SQLite (الاختبارات) بلا مخططات

    protected override void ConfigureConventions(ModelConfigurationBuilder cb)
    {
        base.ConfigureConventions(cb);

        // المبالغ decimal(18,2) (القسم 8.2). SQLite لا يدعم ORDER BY/Min على decimal فيُخزَّن double في الاختبارات فقط.
        if (Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true)
            cb.Properties<decimal>().HaveConversion<double>();
        else
            cb.Properties<decimal>().HavePrecision(18, 2);
    }

    // ظاهر ضمنيًا لـ IAppDbContext: Users وDatabase موروثان من DbContext/IdentityDbContext.

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);
        // فصل منطقي للوحدات بمخططات (القسم 8). SQLite (الاختبارات) لا يدعم المخططات.
        if (Database.ProviderName == "Microsoft.EntityFrameworkCore.SqlServer")
            b.HasDefaultSchema("identity");

        b.Entity<AppUser>(e =>
        {
            e.HasIndex(u => u.PhoneNumber);
            e.HasOne<UserProfile>().WithOne().HasForeignKey<UserProfile>(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<UserProfile>(e =>
        {
            e.HasKey(p => p.UserId);
            e.Property(p => p.FullName).HasMaxLength(150).IsRequired();
            e.Property(p => p.DisplayName).HasMaxLength(60).IsRequired();
            e.Property(p => p.Locale).HasMaxLength(5).IsRequired();
        });

        b.Entity<ParentStudentLink>(e =>
        {
            e.HasIndex(l => new { l.ParentUserId, l.StudentUserId }).IsUnique();
            e.HasIndex(l => l.StudentUserId);
        });

        b.Entity<RefreshToken>(e =>
        {
            e.HasIndex(t => t.TokenHash).IsUnique();
            e.HasIndex(t => t.FamilyId);
            e.HasIndex(t => new { t.UserId, t.RevokedAtUtc });
            e.Property(t => t.TokenHash).HasMaxLength(64).IsRequired();
            e.Property(t => t.DeviceInfo).HasMaxLength(200);
            e.Property(t => t.IpAddress).HasMaxLength(45);
        });

        b.Entity<ConsentRecord>(e =>
        {
            e.HasIndex(c => new { c.UserId, c.DocumentType, c.Version });
            e.Property(c => c.Version).HasMaxLength(20).IsRequired();
            e.Property(c => c.IpAddress).HasMaxLength(45);
        });

        b.Entity<OtpChallenge>(e =>
        {
            e.HasIndex(c => new { c.UserId, c.Purpose, c.CreatedAtUtc });
            e.Property(c => c.CodeHash).HasMaxLength(64).IsRequired();
        });


        // ───────── الكتالوج ─────────
        b.Entity<Subject>(e =>
        {
            e.ToTable("Subjects", Schema("catalog"));
            e.Property(x => x.NameAr).HasMaxLength(100).IsRequired();
            e.Property(x => x.NameEn).HasMaxLength(100).IsRequired();
            e.Property(x => x.Category).HasMaxLength(60).IsRequired();
        });

        b.Entity<EducationStage>(e =>
        {
            e.ToTable("EducationStages", Schema("catalog"));
            e.Property(x => x.NameAr).HasMaxLength(100).IsRequired();
            e.Property(x => x.NameEn).HasMaxLength(100).IsRequired();
            e.Property(x => x.Track).HasMaxLength(100);
        });

        b.Entity<City>(e =>
        {
            e.ToTable("Cities", Schema("catalog"));
            e.Property(x => x.NameAr).HasMaxLength(100).IsRequired();
            e.Property(x => x.NameEn).HasMaxLength(100).IsRequired();
        });

        b.Entity<District>(e =>
        {
            e.ToTable("Districts", Schema("catalog"));
            e.HasIndex(x => x.CityId);
            e.Property(x => x.NameAr).HasMaxLength(100).IsRequired();
            e.Property(x => x.NameEn).HasMaxLength(100).IsRequired();
            e.HasOne<City>().WithMany().HasForeignKey(x => x.CityId).OnDelete(DeleteBehavior.Restrict);
        });

        // ───────── المدرس ─────────
        b.Entity<StoredFile>(e =>
        {
            e.ToTable("StoredFiles", Schema("teachers"));
            e.HasIndex(x => x.StorageKey).IsUnique();
            e.Property(x => x.StorageKey).HasMaxLength(64).IsRequired();
            e.Property(x => x.ContentType).HasMaxLength(100).IsRequired();
            e.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
        });

        b.Entity<TeacherProfile>(e =>
        {
            e.ToTable("TeacherProfiles", Schema("teachers"));
            e.HasKey(x => x.UserId);
            e.HasOne<AppUser>().WithOne().HasForeignKey<TeacherProfile>(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.VerificationStatus, x.IsPublished });
            e.Property(x => x.DisplayName).HasMaxLength(60).IsRequired();
            e.Property(x => x.LegalName).HasMaxLength(150).IsRequired();
            e.Property(x => x.Bio).HasMaxLength(1500).IsRequired();
            e.Property(x => x.Experience).HasMaxLength(3000).IsRequired();
            e.Property(x => x.Qualification).HasMaxLength(300).IsRequired();
            e.Property(x => x.Languages).HasMaxLength(40).IsRequired();
            e.Property(x => x.StatusReason).HasMaxLength(500);
        });

        b.Entity<FavoriteTeacher>(e =>
        {
            e.ToTable("FavoriteTeachers", Schema("teachers"));
            e.HasIndex(x => new { x.UserId, x.TeacherId }).IsUnique();
            e.HasIndex(x => new { x.UserId, x.CreatedAtUtc });
            e.HasOne<TeacherProfile>().WithMany().HasForeignKey(x => x.TeacherId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<TeacherSubject>(e =>
        {
            e.ToTable("TeacherSubjects", Schema("teachers"));
            e.HasIndex(x => new { x.SubjectId, x.StageId });                                   // 8.2
            e.HasIndex(x => new { x.TeacherId, x.SubjectId, x.StageId, x.Mode }).IsUnique();
            e.HasOne<TeacherProfile>().WithMany().HasForeignKey(x => x.TeacherId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Subject>().WithMany().HasForeignKey(x => x.SubjectId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<EducationStage>().WithMany().HasForeignKey(x => x.StageId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<TeacherServiceArea>(e =>
        {
            e.ToTable("TeacherServiceAreas", Schema("teachers"));
            e.HasIndex(x => x.DistrictId);                                                     // 8.2
            e.HasIndex(x => new { x.TeacherId, x.DistrictId }).IsUnique();
            e.HasOne<TeacherProfile>().WithMany().HasForeignKey(x => x.TeacherId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<District>().WithMany().HasForeignKey(x => x.DistrictId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<City>().WithMany().HasForeignKey(x => x.CityId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<TeacherDocument>(e =>
        {
            e.ToTable("TeacherDocuments", Schema("teachers"));
            e.HasIndex(x => x.TeacherId);
            e.Property(x => x.RejectionReason).HasMaxLength(500);
            // المستندات خاضعة لسياسة احتفاظ؛ لا حذف تسلسلي
            e.HasOne<TeacherProfile>().WithMany().HasForeignKey(x => x.TeacherId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<StoredFile>().WithMany().HasForeignKey(x => x.FileId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<TeacherChangeRequest>(e =>
        {
            e.ToTable("TeacherChangeRequests", Schema("teachers"));
            e.Property(x => x.Reason).HasMaxLength(500);
            e.HasOne<TeacherProfile>().WithMany().HasForeignKey(x => x.TeacherId).OnDelete(DeleteBehavior.Restrict);
            // طلب تغيير معلّق واحد فقط لكل مدرس
            e.HasIndex(x => x.TeacherId).IsUnique().HasFilter("[Status] = 1");
        });


        // ───────── العناوين والتوفر والحجز ─────────
        b.Entity<StudentAddress>(e =>
        {
            e.ToTable("StudentAddresses", Schema("bookings"));
            e.HasIndex(x => x.UserId);
            e.Property(x => x.Label).HasMaxLength(50);
            e.Property(x => x.DetailsEnc).HasMaxLength(2000); // نص مشفّر أطول من الأصل
        });

        b.Entity<AvailabilityRule>(e =>
        {
            e.ToTable("AvailabilityRules", Schema("bookings"));
            e.HasIndex(x => x.TeacherId);
            e.HasOne<TeacherProfile>().WithMany().HasForeignKey(x => x.TeacherId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<AvailabilityException>(e =>
        {
            e.ToTable("AvailabilityExceptions", Schema("bookings"));
            e.HasIndex(x => new { x.TeacherId, x.Date });
            e.Property(x => x.Reason).HasMaxLength(200);
            e.HasOne<TeacherProfile>().WithMany().HasForeignKey(x => x.TeacherId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<AvailabilitySlot>(e =>
        {
            e.ToTable("AvailabilitySlots", Schema("bookings"));
            e.HasIndex(x => new { x.TeacherId, x.StartUtc }).IsUnique();
            e.HasIndex(x => new { x.TeacherId, x.StartUtc, x.Status });                          // 8.2
            e.Property(x => x.Version).IsConcurrencyToken();                                     // تزامن متفائل
            e.HasOne<TeacherProfile>().WithMany().HasForeignKey(x => x.TeacherId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Booking>(e =>
        {
            e.ToTable("Bookings", Schema("bookings"));
            // منع الحجز المزدوج (8.2): فترة واحدة لا تُحجز إلا لحجز نشط واحد
            e.HasIndex(x => x.SlotId).IsUnique().HasFilter("[Status] IN (1, 2, 3, 4, 5, 6)");
            e.HasIndex(x => new { x.StudentId, x.Status, x.StartUtc });                          // 8.2
            e.HasIndex(x => new { x.TeacherId, x.Status, x.StartUtc });
            e.HasIndex(x => new { x.StudentId, x.IdempotencyKey }).IsUnique();
            e.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            e.Property(x => x.CommissionRateSnapshot).HasPrecision(5, 4);
            e.Property(x => x.IdempotencyKey).HasMaxLength(64).IsRequired();
            e.Property(x => x.RequestHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.StatusReason).HasMaxLength(300);
            e.HasIndex(x => x.SeriesId);
            e.HasIndex(x => x.CouponId);                                                       // عدّ استخدامات الكوبون
            e.HasOne<TeacherProfile>().WithMany().HasForeignKey(x => x.TeacherId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<AvailabilitySlot>().WithMany().HasForeignKey(x => x.SlotId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<BookingReminder>(e =>
        {
            e.ToTable("BookingReminders", Schema("bookings"));
            e.HasIndex(x => new { x.BookingId, x.Kind, x.ScheduledStartUtc }).IsUnique();
            e.HasOne<Booking>().WithMany().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<BookingStatusHistory>(e =>
        {
            e.ToTable("BookingStatusHistory", Schema("bookings"));
            e.HasIndex(x => x.BookingId);
            e.Property(x => x.Reason).HasMaxLength(300);
            e.HasOne<Booking>().WithMany().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<DataSubjectRequest>(e =>
        {
            e.ToTable("DataSubjectRequests", Schema("identity"));
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => new { x.Status, x.DueAtUtc });
            e.Property(x => x.Details).HasMaxLength(1000).IsRequired();
            e.Property(x => x.ResolutionNote).HasMaxLength(1000);
        });

        b.Entity<LessonSession>(e =>
        {
            e.ToTable("LessonSessions", Schema("bookings"));
            e.HasKey(x => x.BookingId);
            e.Property(x => x.StartCodeEnc).HasMaxLength(500);
            e.Property(x => x.MeetingId).HasMaxLength(200);
            e.Property(x => x.MeetingUrlEnc).HasMaxLength(1000);
            e.HasOne<Booking>().WithOne().HasForeignKey<LessonSession>(x => x.BookingId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<RescheduleRequest>(e =>
        {
            e.ToTable("RescheduleRequests", Schema("bookings"));
            e.Property(x => x.Reason).HasMaxLength(300);
            e.Property(x => x.ResponseReason).HasMaxLength(300);
            e.HasIndex(x => new { x.BookingId, x.CreatedAtUtc });
            e.HasIndex(x => new { x.Status, x.ExpiresAtUtc });                                   // مهمة الانتهاء
            e.HasIndex(x => x.BookingId).IsUnique().HasFilter("[Status] = 1");                  // طلب معلّق واحد لكل حجز
            e.HasOne<Booking>().WithMany().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<BookingMessage>(e =>
        {
            e.ToTable("BookingMessages", Schema("messaging"));
            e.Property(x => x.Body).HasMaxLength(1000).IsRequired();
            e.HasIndex(x => new { x.BookingId, x.CreatedAtUtc });
            e.HasOne<Booking>().WithMany().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<MessageReport>(e =>
        {
            e.ToTable("MessageReports", Schema("messaging"));
            e.Property(x => x.Reason).HasMaxLength(300).IsRequired();
            e.Property(x => x.ReviewNote).HasMaxLength(500);
            e.HasIndex(x => new { x.Status, x.CreatedAtUtc });
            e.HasIndex(x => new { x.MessageId, x.ReportedBy }).IsUnique();
            e.HasOne<BookingMessage>().WithMany().HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Booking>().WithMany().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Nibras.Domain.Reviews.Review>(e =>
        {
            e.ToTable("Reviews", Schema("reviews"), t => t.HasCheckConstraint("CK_Reviews_Rating", "[Rating] BETWEEN 1 AND 5"));
            e.Property(x => x.Comment).HasMaxLength(1000);
            e.Property(x => x.HiddenReason).HasMaxLength(500);
            e.Property(x => x.TeacherReply).HasMaxLength(1000);
            e.HasIndex(x => x.BookingId).IsUnique(); // تقييم واحد لكل حجز (FR-REV-01)
            e.HasIndex(x => new { x.TeacherId, x.Status, x.CreatedAtUtc });
            e.HasOne<Booking>().WithMany().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Nibras.Domain.Disputes.Dispute>(e =>
        {
            e.ToTable("Disputes", Schema("disputes"));
            e.Property(x => x.OpenedByRole).HasMaxLength(10).IsRequired();
            e.Property(x => x.Details).HasMaxLength(1000).IsRequired();
            e.Property(x => x.DecisionNote).HasMaxLength(500);
            e.Property(x => x.AppealReason).HasMaxLength(1000);
            e.Property(x => x.AppealNote).HasMaxLength(500);
            e.HasIndex(x => x.BookingId).IsUnique(); // نزاع واحد لكل حجز
            e.HasIndex(x => new { x.Status, x.CreatedAtUtc });
            e.HasOne<Booking>().WithMany().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Nibras.Domain.Support.SupportTicket>(e =>
        {
            e.ToTable("SupportTickets", Schema("support"));
            e.Property(x => x.Reference).HasMaxLength(16).IsRequired();
            e.Property(x => x.Subject).HasMaxLength(120).IsRequired();
            e.Property(x => x.Description).HasMaxLength(2000).IsRequired();
            e.HasIndex(x => x.Reference).IsUnique();
            e.HasIndex(x => new { x.Status, x.Priority, x.CreatedAtUtc });
            e.HasIndex(x => new { x.CreatedBy, x.CreatedAtUtc });
            e.HasIndex(x => x.AssignedTo);
            e.HasOne<Booking>().WithMany().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Nibras.Domain.Support.TicketMessage>(e =>
        {
            e.ToTable("TicketMessages", Schema("support"));
            e.Property(x => x.Body).HasMaxLength(2000).IsRequired();
            e.HasIndex(x => new { x.TicketId, x.CreatedAtUtc });
            e.HasOne<Nibras.Domain.Support.SupportTicket>().WithMany().HasForeignKey(x => x.TicketId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Nibras.Domain.Reviews.ReviewReport>(e =>
        {
            e.ToTable("ReviewReports", Schema("reviews"));
            e.Property(x => x.Reason).HasMaxLength(300).IsRequired();
            e.Property(x => x.ReviewNote).HasMaxLength(500);
            e.HasIndex(x => new { x.Status, x.CreatedAtUtc });
            e.HasIndex(x => new { x.ReviewId, x.ReportedBy }).IsUnique();
            e.HasOne<Nibras.Domain.Reviews.Review>().WithMany().HasForeignKey(x => x.ReviewId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<OutboundNotification>(e =>
        {
            e.ToTable("Outbox", Schema("notifications"));
            e.Property(x => x.Type).HasMaxLength(100).IsRequired();
            e.Property(x => x.Title).HasMaxLength(200).IsRequired();
            e.Property(x => x.Body).HasMaxLength(1000).IsRequired();
            e.Property(x => x.LastError).HasMaxLength(100);
            e.HasIndex(x => new { x.Status, x.NextAttemptAtUtc });
        });

        b.Entity<NotificationPreference>(e =>
        {
            e.ToTable("NotificationPreferences", Schema("notifications"));
            e.HasIndex(x => new { x.UserId, x.Category }).IsUnique();
        });

        b.Entity<InAppNotification>(e =>
        {
            e.ToTable("Notifications", Schema("notifications"));
            e.Property(x => x.Type).HasMaxLength(100).IsRequired();
            e.Property(x => x.Title).HasMaxLength(200).IsRequired();
            e.Property(x => x.Body).HasMaxLength(1000).IsRequired();
            e.HasIndex(x => new { x.UserId, x.CreatedAtUtc });
            e.HasIndex(x => new { x.UserId, x.ReadAtUtc });
        });

        // ───────── المدفوعات والمالية (المرحلة 5) ─────────
        b.Entity<Payment>(e =>
        {
            e.ToTable("Payments", Schema("payments"));
            e.Property(x => x.Provider).HasMaxLength(30).IsRequired();
            e.Property(x => x.ProviderReference).HasMaxLength(100);
            e.Property(x => x.ProviderPaymentId).HasMaxLength(100);
            e.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            e.Property(x => x.IdempotencyKey).HasMaxLength(64).IsRequired();
            e.Property(x => x.CheckoutUrl).HasMaxLength(500);
            e.Property(x => x.ReviewReason).HasMaxLength(200);
            e.Property(x => x.FailureReason).HasMaxLength(200);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
            e.HasIndex(x => x.ProviderPaymentId).IsUnique().HasFilter("[ProviderPaymentId] IS NOT NULL");
            e.HasIndex(x => x.ProviderReference);
            e.HasIndex(x => new { x.BookingId, x.Status });
            e.HasIndex(x => new { x.Status, x.NeedsReview });
            // دفعة معلقة واحدة لكل حجز، ودفعة واحدة تحمل المال لكل حجز (غير المكررة): قيود قاعدة بيانات لا شروط تطبيق فقط
            e.HasIndex(x => x.BookingId, "UX_Payments_Booking_Pending").IsUnique().HasFilter("[Status] = 1"); // اسم نموذج صريح: فهرسان على العمود نفسه
            e.HasIndex(x => x.BookingId, "UX_Payments_Booking_Held").IsUnique()
                .HasFilter("[Status] IN (2, 5, 6) AND [IsDuplicate] = 0");
            e.HasOne<Booking>().WithMany().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<PaymentStatusHistory>(e =>
        {
            e.ToTable("PaymentStatusHistory", Schema("payments"));
            e.Property(x => x.Reason).HasMaxLength(200);
            e.HasIndex(x => x.PaymentId);
            e.HasOne<Payment>().WithMany().HasForeignKey(x => x.PaymentId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<PaymentWebhookEvent>(e =>
        {
            e.ToTable("PaymentWebhookEvents", Schema("payments"));
            e.Property(x => x.Provider).HasMaxLength(30).IsRequired();
            e.Property(x => x.EventId).HasMaxLength(100).IsRequired();
            e.Property(x => x.EventType).HasMaxLength(60).IsRequired();
            e.Property(x => x.PayloadHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.Note).HasMaxLength(200);
            e.HasIndex(x => new { x.Provider, x.EventId }).IsUnique();                           // FR-PAY-03
            e.HasIndex(x => new { x.ProcessingStatus, x.ReceivedAtUtc });
        });

        b.Entity<Refund>(e =>
        {
            e.ToTable("Refunds", Schema("payments"));
            e.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            e.Property(x => x.Reason).HasMaxLength(300).IsRequired();
            e.Property(x => x.ProviderReference).HasMaxLength(100);
            e.Property(x => x.IdempotencyKey).HasMaxLength(100).IsRequired();
            e.Property(x => x.FailureReason).HasMaxLength(300);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
            e.HasIndex(x => new { x.PaymentId, x.Status });
            e.HasIndex(x => new { x.Status, x.LastAttemptAtUtc });
            e.HasOne<Payment>().WithMany().HasForeignKey(x => x.PaymentId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Nibras.Domain.Announcements.Announcement>(e =>
        {
            e.ToTable("Announcements", Schema("content"));
            e.Property(x => x.Title).HasMaxLength(80).IsRequired();
            e.Property(x => x.Body).HasMaxLength(300).IsRequired();
            e.Property(x => x.LinkUrl).HasMaxLength(300);
            e.Property(x => x.LinkLabel).HasMaxLength(40);
            e.HasIndex(x => new { x.IsActive, x.StartsAtUtc });
        });

        b.Entity<Nibras.Domain.Coupons.Coupon>(e =>
        {
            e.ToTable("Coupons", Schema("payments"));
            e.Property(x => x.Code).HasMaxLength(32).IsRequired();
            e.HasIndex(x => x.Code).IsUnique();
            e.Property(x => x.Description).HasMaxLength(200);
            e.Property(x => x.Value).HasPrecision(9, 2);
            e.HasIndex(x => x.OwnerUserId);
        });

        b.Entity<Nibras.Domain.Notifications.PushDevice>(e =>
        {
            e.ToTable("PushDevices", Schema("notifications"));
            e.Property(x => x.Endpoint).HasMaxLength(450).IsRequired();
            e.Property(x => x.P256dh).HasMaxLength(128).IsRequired();
            e.Property(x => x.Auth).HasMaxLength(64).IsRequired();
            e.HasIndex(x => x.Endpoint).IsUnique();
            e.HasIndex(x => x.UserId);
        });

        b.Entity<Nibras.Domain.Coupons.ReferralCode>(e =>
        {
            e.ToTable("ReferralCodes", Schema("payments"));
            e.HasKey(x => x.UserId);
            e.Property(x => x.Code).HasMaxLength(16).IsRequired();
            e.HasIndex(x => x.Code).IsUnique();
        });

        b.Entity<Nibras.Domain.Coupons.Referral>(e =>
        {
            e.ToTable("Referrals", Schema("payments"));
            e.HasIndex(x => x.RefereeId).IsUnique();   // المدعو يُحال مرة واحدة فقط
            e.HasIndex(x => x.ReferrerId);
        });

        b.Entity<CommissionRule>(e =>
        {
            e.ToTable("CommissionRules", Schema("payments"));
            e.Property(x => x.Rate).HasPrecision(5, 4); // نسبة كسرية (0.1250 مثلًا) لا decimal(18,2)
            e.HasIndex(x => new { x.IsActive, x.EffectiveFromUtc });
        });

        b.Entity<CommissionTransaction>(e =>
        {
            e.ToTable("CommissionTransactions", Schema("payments"));
            e.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            e.Property(x => x.RateSnapshot).HasPrecision(5, 4);
            e.HasIndex(x => x.BookingId).IsUnique();                                             // قيد عمولة واحد لكل حجز (7.2)
            e.HasIndex(x => x.TeacherId);
            e.HasOne<Booking>().WithMany().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Payment>().WithMany().HasForeignKey(x => x.PaymentId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<LedgerAccount>(e =>
        {
            e.ToTable("LedgerAccounts", Schema("payments"));
            e.Property(x => x.Code).HasMaxLength(10).IsRequired();
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.HasIndex(x => x.Code).IsUnique();
        });

        b.Entity<LedgerTransaction>(e =>
        {
            e.ToTable("LedgerTransactions", Schema("payments"));
            e.Property(x => x.UniqueKey).HasMaxLength(100).IsRequired();
            e.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            e.Property(x => x.Description).HasMaxLength(300).IsRequired();
            e.HasIndex(x => x.UniqueKey).IsUnique();                                             // لا أثر مالي مكرر
            e.HasIndex(x => x.BookingId);
            e.HasIndex(x => x.PaymentId);
        });

        b.Entity<LedgerEntry>(e =>
        {
            e.ToTable("LedgerEntries", Schema("payments"));
            e.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            e.HasIndex(x => x.TransactionId);
            e.HasIndex(x => new { x.AccountId, x.BookingId });
            e.HasOne<LedgerTransaction>().WithMany().HasForeignKey(x => x.TransactionId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<LedgerAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<TeacherPayout>(e =>
        {
            e.ToTable("TeacherPayouts", Schema("payments"));
            e.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            e.Property(x => x.ProviderReference).HasMaxLength(100);
            e.Property(x => x.FailureReason).HasMaxLength(300);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => new { x.TeacherId, x.Status });
            e.HasIndex(x => new { x.Status, x.RequestedAtUtc });
        });

        b.Entity<TeacherPayoutItem>(e =>
        {
            e.ToTable("TeacherPayoutItems", Schema("payments"));
            e.HasIndex(x => x.PayoutId);
            e.HasIndex(x => x.BookingId).IsUnique();                                             // حجز واحد لا يدخل في مستحقين
            e.HasOne<TeacherPayout>().WithMany().HasForeignKey(x => x.PayoutId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<CommissionTransaction>().WithMany().HasForeignKey(x => x.CommissionTransactionId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Nibras.Domain.Analytics.AnalyticsCounter>(e =>
        {
            e.ToTable("AnalyticsCounters", Schema("analytics"));
            e.HasKey(x => new { x.Day, x.Event });
            e.Property(x => x.Event).HasMaxLength(40).IsRequired();
        });

        b.Entity<LessonNote>(e =>
        {
            e.ToTable("LessonNotes", Schema("bookings"));
            e.HasKey(x => x.BookingId);
            e.Property(x => x.Summary).HasMaxLength(2000).IsRequired();
            e.Property(x => x.Homework).HasMaxLength(2000);
            e.HasOne<Booking>().WithOne().HasForeignKey<LessonNote>(x => x.BookingId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<TeacherPackage>(e =>
        {
            e.ToTable("TeacherPackages", Schema("bookings"));
            e.HasIndex(x => new { x.TeacherId, x.IsActive });
            e.HasIndex(x => new { x.TeacherId, x.SubjectId, x.StageId, x.Mode, x.Sessions }).IsUnique();
            e.HasOne<TeacherProfile>().WithMany().HasForeignKey(x => x.TeacherId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<TeacherBankAccount>(e =>
        {
            e.ToTable("TeacherBankAccounts", Schema("payments"));
            e.HasKey(x => x.TeacherId);
            e.Property(x => x.HolderName).HasMaxLength(120).IsRequired();
            e.Property(x => x.IbanEnc).HasMaxLength(500).IsRequired();
            e.Property(x => x.IbanLast4).HasMaxLength(4).IsRequired();
            e.Property(x => x.ReviewNote).HasMaxLength(300);
        });

        b.Entity<ReconciliationRun>(e =>
        {
            e.ToTable("ReconciliationRuns", Schema("payments"));
            e.Property(x => x.Provider).HasMaxLength(30).IsRequired();
            e.Property(x => x.Details).HasMaxLength(4000);
            e.HasIndex(x => new { x.RunDate, x.Provider });
        });

        b.Entity<AuditLog>(e =>
        {
            e.HasIndex(a => a.CreatedAtUtc);
            e.HasIndex(a => new { a.EntityType, a.EntityId });
            e.Property(a => a.Action).HasMaxLength(100).IsRequired();
            e.Property(a => a.EntityType).HasMaxLength(100).IsRequired();
            e.Property(a => a.EntityId).HasMaxLength(100).IsRequired();
            e.Property(a => a.CorrelationId).HasMaxLength(64);
            e.Property(a => a.IpAddress).HasMaxLength(45);
        });
    }

    public void DiscardChanges() => ChangeTracker.Clear();

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        EnforceAppendOnlyAuditLog();
        return base.SaveChangesAsync(cancellationToken);
    }

    public override int SaveChanges()
    {
        EnforceAppendOnlyAuditLog();
        return base.SaveChanges();
    }

    /// <summary>سجل التدقيق للإضافة فقط (FR-ADM-07): يُرفض أي تعديل أو حذف.</summary>
    private void EnforceAppendOnlyAuditLog()
    {
        var violated = ChangeTracker.Entries<AuditLog>()
            .Any(e => e.State is EntityState.Modified or EntityState.Deleted);
        if (violated) throw new InvalidOperationException("AuditLogs is append-only.");

        // سجل حالات الحجز للإضافة فقط (FR-BKG-09)
        var historyViolated = ChangeTracker.Entries<BookingStatusHistory>()
            .Any(e => e.State is EntityState.Modified or EntityState.Deleted);
        if (historyViolated) throw new InvalidOperationException("BookingStatusHistory is append-only.");

        // الرسائل للإضافة فقط (FR-MSG-03): لا تعديل ولا حذف حتى لا تُغيَّر الأدلة بعد الإبلاغ
        var messagesViolated = ChangeTracker.Entries<BookingMessage>()
            .Any(e => e.State is EntityState.Modified or EntityState.Deleted);
        if (messagesViolated) throw new InvalidOperationException("BookingMessages is append-only.");

        // الدفتر المالي وسجلات الدفع والعمولة للإضافة فقط (FR-PAY-08/11): التصحيح بقيد عكسي لا بالتعديل
        var financeViolated = ChangeTracker.Entries().Any(e =>
            e.State is EntityState.Modified or EntityState.Deleted
            && (e.Entity is Nibras.Domain.Payments.LedgerTransaction || e.Entity is Nibras.Domain.Payments.LedgerEntry
                || e.Entity is Nibras.Domain.Payments.CommissionTransaction || e.Entity is Nibras.Domain.Payments.PaymentStatusHistory));
        if (financeViolated) throw new InvalidOperationException("Ledger, commission and payment history records are append-only.");
    }
}
