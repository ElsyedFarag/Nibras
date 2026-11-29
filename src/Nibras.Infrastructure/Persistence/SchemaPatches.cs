using Microsoft.EntityFrameworkCore;

namespace Nibras.Infrastructure.Persistence;

/// <summary>
/// مواءمة مخطط SQL Server لقواعد أُنشئت بـ EnsureCreated قبل إضافة أعمدة/جداول جديدة (لا ترحيلات في هذا المشروع بعد).
/// كل بند idempotent: يُنفَّذ فقط إن كان العمود/الجدول غير موجود، فلا يمسّ قاعدة جديدة أنشأها النموذج كاملًا.
/// عند اعتماد ترحيلات EF يُلغى هذا الملف. إضافة بند هنا مع كل تغيير مخطط جديد حتى ذلك الحين.
/// </summary>
internal static class SchemaPatches
{
    private static readonly string[] Statements =
    [
        // FR-LSN-07: استئناف قرار النزاع
        "IF COL_LENGTH('disputes.Disputes','AppealStatus') IS NULL ALTER TABLE disputes.Disputes ADD AppealStatus int NULL",
        "IF COL_LENGTH('disputes.Disputes','AppealedBy') IS NULL ALTER TABLE disputes.Disputes ADD AppealedBy uniqueidentifier NULL",
        "IF COL_LENGTH('disputes.Disputes','AppealReason') IS NULL ALTER TABLE disputes.Disputes ADD AppealReason nvarchar(1000) NULL",
        "IF COL_LENGTH('disputes.Disputes','AppealedAtUtc') IS NULL ALTER TABLE disputes.Disputes ADD AppealedAtUtc datetime2 NULL",
        "IF COL_LENGTH('disputes.Disputes','AppealDecidedBy') IS NULL ALTER TABLE disputes.Disputes ADD AppealDecidedBy uniqueidentifier NULL",
        "IF COL_LENGTH('disputes.Disputes','AppealNote') IS NULL ALTER TABLE disputes.Disputes ADD AppealNote nvarchar(500) NULL",
        "IF COL_LENGTH('disputes.Disputes','AppealDecidedAtUtc') IS NULL ALTER TABLE disputes.Disputes ADD AppealDecidedAtUtc datetime2 NULL",

        // FR-ONL: الدروس الأونلاين
        "IF COL_LENGTH('bookings.LessonSessions','MeetingId') IS NULL ALTER TABLE bookings.LessonSessions ADD MeetingId nvarchar(200) NULL",
        "IF COL_LENGTH('bookings.LessonSessions','MeetingUrlEnc') IS NULL ALTER TABLE bookings.LessonSessions ADD MeetingUrlEnc nvarchar(1000) NULL",
        "IF COL_LENGTH('bookings.LessonSessions','TeacherJoinedAtUtc') IS NULL ALTER TABLE bookings.LessonSessions ADD TeacherJoinedAtUtc datetime2 NULL",
        "IF COL_LENGTH('bookings.LessonSessions','NoShowNudgedAtUtc') IS NULL ALTER TABLE bookings.LessonSessions ADD NoShowNudgedAtUtc datetime2 NULL",
        "IF COL_LENGTH('bookings.LessonSessions','StudentJoinedAtUtc') IS NULL ALTER TABLE bookings.LessonSessions ADD StudentJoinedAtUtc datetime2 NULL",

        // القسم 12.3: طلبات أصحاب البيانات
        """
        IF OBJECT_ID('[identity].DataSubjectRequests','U') IS NULL
        CREATE TABLE [identity].DataSubjectRequests (
            Id uniqueidentifier NOT NULL PRIMARY KEY,
            UserId uniqueidentifier NOT NULL,
            [Type] int NOT NULL,
            [Status] int NOT NULL,
            Details nvarchar(1000) NOT NULL,
            CreatedAtUtc datetime2 NOT NULL,
            DueAtUtc datetime2 NOT NULL,
            AssignedTo uniqueidentifier NULL,
            ResolutionNote nvarchar(1000) NULL,
            ResolvedAtUtc datetime2 NULL
        )
        """,
        "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_DataSubjectRequests_UserId') CREATE INDEX IX_DataSubjectRequests_UserId ON [identity].DataSubjectRequests(UserId)",
        "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_DataSubjectRequests_Status_DueAtUtc') CREATE INDEX IX_DataSubjectRequests_Status_DueAtUtc ON [identity].DataSubjectRequests([Status], DueAtUtc)",

        // محفظة المدرس: الحساب البنكي (IBAN مشفّر)
        """
        IF OBJECT_ID('payments.TeacherBankAccounts','U') IS NULL
        CREATE TABLE payments.TeacherBankAccounts (
            TeacherId uniqueidentifier NOT NULL PRIMARY KEY,
            HolderName nvarchar(120) NOT NULL,
            IbanEnc nvarchar(500) NOT NULL,
            IbanLast4 nvarchar(4) NOT NULL,
            UpdatedAtUtc datetime2 NOT NULL
        )
        """,

        // توثيق الحساب البنكي من المالية قبل أول تحويل (الحسابات القائمة تبدأ بالانتظار)
        "IF COL_LENGTH('payments.TeacherBankAccounts','Status') IS NULL ALTER TABLE payments.TeacherBankAccounts ADD [Status] int NOT NULL CONSTRAINT DF_TeacherBankAccounts_Status DEFAULT 1",
        "IF COL_LENGTH('payments.TeacherBankAccounts','VerifiedAtUtc') IS NULL ALTER TABLE payments.TeacherBankAccounts ADD VerifiedAtUtc datetime2 NULL",
        "IF COL_LENGTH('payments.TeacherBankAccounts','VerifiedBy') IS NULL ALTER TABLE payments.TeacherBankAccounts ADD VerifiedBy uniqueidentifier NULL",
        "IF COL_LENGTH('payments.TeacherBankAccounts','ReviewNote') IS NULL ALTER TABLE payments.TeacherBankAccounts ADD ReviewNote nvarchar(300) NULL",

        // صورة الملف الشخصي
        "IF COL_LENGTH('identity.UserProfiles','AvatarFileId') IS NULL ALTER TABLE [identity].UserProfiles ADD AvatarFileId uniqueidentifier NULL",
        "IF COL_LENGTH('identity.UserProfiles','ShowAvatarInReviews') IS NULL ALTER TABLE [identity].UserProfiles ADD ShowAvatarInReviews bit NOT NULL CONSTRAINT DF_UserProfiles_ShowAvatarInReviews DEFAULT 1",
        "IF COL_LENGTH('identity.UserProfiles','AvatarUpdatedAtUtc') IS NULL ALTER TABLE [identity].UserProfiles ADD AvatarUpdatedAtUtc datetime2 NULL",

        // ملاحظات الحصة والواجب
        """
        IF OBJECT_ID('bookings.LessonNotes','U') IS NULL
        CREATE TABLE bookings.LessonNotes (
            BookingId uniqueidentifier NOT NULL PRIMARY KEY,
            TeacherId uniqueidentifier NOT NULL,
            Summary nvarchar(2000) NOT NULL,
            Homework nvarchar(2000) NULL,
            CreatedAtUtc datetime2 NOT NULL,
            UpdatedAtUtc datetime2 NOT NULL
        )
        """,

        // عدّادات قمع الاستخدام المجهولة
        "IF SCHEMA_ID('analytics') IS NULL EXEC('CREATE SCHEMA analytics')",
        """
        IF OBJECT_ID('analytics.AnalyticsCounters','U') IS NULL
        CREATE TABLE analytics.AnalyticsCounters (
            [Day] date NOT NULL,
            [Event] nvarchar(40) NOT NULL,
            [Count] bigint NOT NULL,
            CONSTRAINT PK_AnalyticsCounters PRIMARY KEY ([Day], [Event])
        )
        """,

        // إعلانات المنصة
        "IF SCHEMA_ID('content') IS NULL EXEC('CREATE SCHEMA content')",
        """
        IF OBJECT_ID('content.Announcements','U') IS NULL
        CREATE TABLE content.Announcements (
            Id uniqueidentifier NOT NULL PRIMARY KEY,
            Title nvarchar(80) NOT NULL,
            Body nvarchar(300) NOT NULL,
            Level int NOT NULL,
            Audience int NOT NULL,
            LinkUrl nvarchar(300) NULL,
            LinkLabel nvarchar(40) NULL,
            StartsAtUtc datetime2 NOT NULL,
            EndsAtUtc datetime2 NULL,
            IsActive bit NOT NULL,
            Dismissible bit NOT NULL,
            Priority int NOT NULL,
            CreatedBy uniqueidentifier NOT NULL,
            CreatedAtUtc datetime2 NOT NULL,
            UpdatedAtUtc datetime2 NOT NULL
        )
        """,
        "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_Announcements_IsActive_StartsAtUtc') CREATE INDEX IX_Announcements_IsActive_StartsAtUtc ON content.Announcements (IsActive, StartsAtUtc)",

        // الباقات (حزم حجوزات بخصم)
        """
        IF OBJECT_ID('bookings.TeacherPackages','U') IS NULL
        CREATE TABLE bookings.TeacherPackages (
            Id uniqueidentifier NOT NULL PRIMARY KEY,
            TeacherId uniqueidentifier NOT NULL,
            SubjectId int NOT NULL,
            StageId int NOT NULL,
            Mode int NOT NULL,
            Sessions int NOT NULL,
            DiscountPercent int NOT NULL,
            IsActive bit NOT NULL,
            CreatedAtUtc datetime2 NOT NULL,
            UpdatedAtUtc datetime2 NOT NULL
        )
        """,
        "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_TeacherPackages_TeacherId_IsActive') CREATE INDEX IX_TeacherPackages_TeacherId_IsActive ON bookings.TeacherPackages(TeacherId, IsActive)",
        "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_TeacherPackages_Unique') CREATE UNIQUE INDEX IX_TeacherPackages_Unique ON bookings.TeacherPackages(TeacherId, SubjectId, StageId, Mode, Sessions)",
        "IF COL_LENGTH('bookings.Bookings','PackageId') IS NULL ALTER TABLE bookings.Bookings ADD PackageId uniqueidentifier NULL",
        "IF COL_LENGTH('bookings.Bookings','SeriesId') IS NULL ALTER TABLE bookings.Bookings ADD SeriesId uniqueidentifier NULL",
        "IF COL_LENGTH('bookings.Bookings','PackageDiscountPercent') IS NULL ALTER TABLE bookings.Bookings ADD PackageDiscountPercent int NULL",
        "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_Bookings_SeriesId') CREATE INDEX IX_Bookings_SeriesId ON bookings.Bookings(SeriesId)",
    ];

    public static async Task ApplyAsync(DbContext db, CancellationToken ct)
    {
        foreach (var sql in Statements)
            await db.Database.ExecuteSqlRawAsync(sql, ct);
    }
}
