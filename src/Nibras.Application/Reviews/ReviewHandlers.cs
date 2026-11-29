using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Application.Messaging;
using Nibras.Domain.Bookings;
using Nibras.Domain.Reviews;

namespace Nibras.Application.Reviews;

public sealed record ReviewDto(
    Guid Id, int Rating, string? Comment, string AuthorDisplayName, DateTime CreatedAtUtc,
    string? TeacherReply, DateTime? TeacherReplyAtUtc, bool AuthorHasAvatar = false);

public sealed record ReviewResponse(string Message);

public sealed class ReviewOptions
{
    public const string Section = "Reviews";

    /// <summary>مهلة التقييم بالأيام من الاكتمال (1 إلى 90).</summary>
    public int WindowDays { get; set; } = ReviewRules.DefaultWindowDays;

    /// <summary>تذكير التقييم بعد كم ساعة من الاكتمال (1 إلى 720).</summary>
    public int ReminderAfterHours { get; set; } = ReviewRules.DefaultReminderAfterHours;
}

public static class ReviewRules
{
    /// <summary>المهلة الافتراضية بعد الاكتمال (FR-REV-01). تُضبط من `Reviews:WindowDays` ضمن الحدود أدناه.</summary>
    public const int DefaultWindowDays = 14;

    public const int MinWindowDays = 1;
    public const int MaxWindowDays = 90;

    internal static int ClampWindow(int days) => Math.Clamp(days, MinWindowDays, MaxWindowDays);

    public const int DefaultReminderAfterHours = 48;
    internal static int ClampReminderAfter(int hours) => Math.Clamp(hours, 1, 720);

    public const int MaxCommentLength = 1000;

    /// <summary>داخل المهلة؟ تُحسب من لحظة الاكتمال (قاعدة صرفة قابلة للاختبار دون ساعة وهمية).</summary>
    internal static bool IsWithinWindow(DateTime completedAtUtc, DateTime nowUtc, int windowDays) =>
        nowUtc <= completedAtUtc.AddDays(ClampWindow(windowDays));

    internal static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);

    /// <summary>الاسم الأول فقط في العرض العام: خصوصية الطالب وولي الأمر.</summary>
    internal static string PublicName(string? displayName)
    {
        var first = (displayName ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return string.IsNullOrEmpty(first) ? "مستخدم" : first;
    }

    internal static ReviewDto ToDto(Review r, string authorName, bool hasAvatar = false) => new(
        r.Id, r.Rating, r.Comment, PublicName(authorName), Utc(r.CreatedAtUtc),
        r.TeacherReply, r.TeacherReplyAtUtc is DateTime t ? Utc(t) : null, hasAvatar);

    /// <summary>
    /// يعيد حساب متوسط المدرس وعدده من التقييمات الظاهرة فقط. يُستدعى بعد كل تغيير في ظهور تقييم.
    /// الحساب من الأصل (لا زيادة تراكمية) فيصحح نفسه عند كل تغيير ولا يتأثر بتزامن طلبين.
    /// </summary>
    internal static async Task RecalculateAsync(IAppDbContext db, Guid teacherId, CancellationToken ct)
    {
        var ratings = await db.Reviews.AsNoTracking()
            .Where(r => r.TeacherId == teacherId && r.Status == ReviewStatus.Visible)
            .Select(r => r.Rating).ToListAsync(ct);

        var profile = await db.TeacherProfiles.FirstOrDefaultAsync(t => t.UserId == teacherId, ct);
        if (profile is null) return;

        profile.RatingCount = ratings.Count;
        profile.RatingAverage = ratings.Count == 0 ? null : Math.Round((decimal)ratings.Sum() / ratings.Count, 2, MidpointRounding.AwayFromZero);
        await db.SaveChangesAsync(ct);
    }

    internal static AppException NotAllowed(string message) => AppException.Of(422, ErrorCodes.ReviewNotAllowed, message);
}

// ───────────────────────── إنشاء تقييم (POST /bookings/{id}/reviews) ─────────────────────────

public sealed record CreateReviewCommand(Guid BookingId, int Rating, string? Comment) : IRequest<ReviewDto>;

public sealed class CreateReviewValidator : AbstractValidator<CreateReviewCommand>
{
    public CreateReviewValidator()
    {
        RuleFor(x => x.Rating).InclusiveBetween(1, 5).WithMessage("التقييم من 1 إلى 5.");
        RuleFor(x => x.Comment).Must(c => c is null || c.Trim().Length <= ReviewRules.MaxCommentLength)
            .WithMessage($"الحد الأقصى للتعليق {ReviewRules.MaxCommentLength} حرفًا.");
    }
}

internal sealed class CreateReviewHandler(
    IAppDbContext db, ICurrentUser current, IOptions<ReviewOptions> options, IAuditLogger audit, INotificationService notifications, TimeProvider clock)
    : IRequestHandler<CreateReviewCommand, ReviewDto>
{
    public async Task<ReviewDto> Handle(CreateReviewCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;

        // صاحب الحجز فقط؛ غيره 404 لا يكشف وجود الحجز
        var booking = await db.Bookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == c.BookingId && b.StudentId == userId, ct)
                      ?? throw AppException.NotFound();

        if (booking.Status != BookingStatus.Completed)
            throw ReviewRules.NotAllowed("لا يمكن تقييم حجز غير مكتمل.");

        var completedAt = await db.BookingStatusHistory.AsNoTracking()
            .Where(h => h.BookingId == booking.Id && h.NewStatus == BookingStatus.Completed)
            .Select(h => (DateTime?)h.CreatedAtUtc).MaxAsync(ct) ?? booking.EndUtc;
        var windowDays = ReviewRules.ClampWindow(options.Value.WindowDays);
        if (!ReviewRules.IsWithinWindow(completedAt, now, windowDays))
            throw ReviewRules.NotAllowed($"انتهت مهلة التقييم ({windowDays} يومًا من الاكتمال).");

        if (await db.Reviews.AnyAsync(r => r.BookingId == booking.Id, ct))
            throw ReviewRules.NotAllowed("تم تقييم هذا الحجز مسبقًا.");

        var comment = string.IsNullOrWhiteSpace(c.Comment) ? null : c.Comment.Trim();
        if (comment is not null && ContactInfoDetector.Find(comment) is not null)
            throw AppException.Of(422, ErrorCodes.ContactInfoBlocked, "التعليق لا يجوز أن يتضمن أرقام تواصل أو روابط.", "comment");

        var review = new Review
        {
            BookingId = booking.Id, TeacherId = booking.TeacherId, AuthorId = userId,
            Rating = c.Rating, Comment = comment, CreatedAtUtc = now
        };
        db.Reviews.Add(review);
        notifications.Add(booking.TeacherId, "review.received", "وصلك تقييم جديد",
            $"قيّم أحد طلابك حصته بـ {c.Rating} من 5. يمكنك الرد من تبويب التقييمات في لوحتك.", booking.Id);
        audit.Log("review.created", nameof(Review), review.Id.ToString(), after: new { booking.Id, c.Rating }, actorId: userId);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // سباق: طلبان متزامنان؛ القيد الفريد على BookingId يُبقي الأول فقط
            db.DiscardChanges();
            throw ReviewRules.NotAllowed("تم تقييم هذا الحجز مسبقًا.");
        }

        await ReviewRules.RecalculateAsync(db, booking.TeacherId, ct);

        var author = await db.UserProfiles.AsNoTracking().Where(p => p.UserId == userId).Select(p => p.DisplayName).FirstOrDefaultAsync(ct);
        return ReviewRules.ToDto(review, author ?? "");
    }
}

// ───────────────────────── تقييمات المدرس (GET /teachers/{id}/reviews) ─────────────────────────

public sealed record GetTeacherReviewsQuery(Guid TeacherId, int? Page, int? PageSize) : IRequest<PagedResult<ReviewDto>>;

internal sealed class GetTeacherReviewsHandler(IAppDbContext db) : IRequestHandler<GetTeacherReviewsQuery, PagedResult<ReviewDto>>
{
    public async Task<PagedResult<ReviewDto>> Handle(GetTeacherReviewsQuery q, CancellationToken ct)
    {
        // مدرس غير ظاهر للعامة = 404 كما في ملفه العام
        var visible = await db.TeacherProfiles.AsNoTracking().AnyAsync(t => t.UserId == q.TeacherId && t.IsPublished
            && t.VerificationStatus == Nibras.Domain.Teachers.TeacherVerificationStatus.Approved, ct);
        if (!visible) throw AppException.NotFound();

        var (page, size) = Paging.Normalize(q.Page, q.PageSize);
        var query = db.Reviews.AsNoTracking().Where(r => r.TeacherId == q.TeacherId && r.Status == ReviewStatus.Visible);

        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(r => r.CreatedAtUtc).ThenBy(r => r.Id)
            .Skip((page - 1) * size).Take(size).ToListAsync(ct);

        var authorIds = rows.Select(r => r.AuthorId).Distinct().ToList();
        var names = await db.UserProfiles.AsNoTracking().Where(p => authorIds.Contains(p.UserId))
            .ToDictionaryAsync(p => p.UserId, p => p.DisplayName, ct);

        var withAvatar = (await db.UserProfiles.AsNoTracking().Where(p => authorIds.Contains(p.UserId) && p.AvatarFileId != null && p.ShowAvatarInReviews)
            .Select(p => p.UserId).ToListAsync(ct)).ToHashSet();
        var items = rows.Select(r => ReviewRules.ToDto(r, names.GetValueOrDefault(r.AuthorId, ""), withAvatar.Contains(r.AuthorId))).ToList();
        return new PagedResult<ReviewDto>(items, page, size, total);
    }
}

// ───────────────────────── رد المدرس (POST /reviews/{id}/reply) ─────────────────────────

public sealed record ReplyToReviewCommand(Guid ReviewId, string Text) : IRequest<ReviewResponse>;

public sealed class ReplyToReviewValidator : AbstractValidator<ReplyToReviewCommand>
{
    public ReplyToReviewValidator()
    {
        RuleFor(x => x.Text).NotEmpty().MinimumLength(2).MaximumLength(ReviewRules.MaxCommentLength);
    }
}

internal sealed class ReplyToReviewHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit, INotificationService notifications, TimeProvider clock)
    : IRequestHandler<ReplyToReviewCommand, ReviewResponse>
{
    public async Task<ReviewResponse> Handle(ReplyToReviewCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var review = await db.Reviews.FirstOrDefaultAsync(r => r.Id == c.ReviewId && r.TeacherId == userId && r.Status == ReviewStatus.Visible, ct)
                     ?? throw AppException.NotFound();

        if (review.TeacherReply is not null)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "للمدرس رد واحد فقط على كل تقييم.");

        var text = c.Text.Trim();
        if (ContactInfoDetector.Find(text) is not null)
            throw AppException.Of(422, ErrorCodes.ContactInfoBlocked, "الرد لا يجوز أن يتضمن أرقام تواصل أو روابط.", "text");

        review.TeacherReply = text;
        review.TeacherReplyAtUtc = clock.GetUtcNow().UtcDateTime;
        notifications.Add(review.AuthorId, "review.reply", "ردّ المدرس على تقييمك", "كتب المدرس ردًا على تقييمك. يمكنك قراءته في صفحته.", review.BookingId);
        audit.Log("review.replied", nameof(Review), review.Id.ToString(), actorId: userId);
        await db.SaveChangesAsync(ct);
        return new ReviewResponse("تم نشر ردك.");
    }
}

// ───────────────────────── الإبلاغ (POST /reviews/{id}/report) ─────────────────────────

public sealed record ReportReviewCommand(Guid ReviewId, string Reason) : IRequest<ReviewResponse>;

public sealed class ReportReviewValidator : AbstractValidator<ReportReviewCommand>
{
    public ReportReviewValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().MinimumLength(3).MaximumLength(300);
    }
}

internal sealed class ReportReviewHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<ReportReviewCommand, ReviewResponse>
{
    public async Task<ReviewResponse> Handle(ReportReviewCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        // المُبلِّغ هو المدرس المُقيَّم فقط (صاحب المصلحة)؛ غيره 404 فلا يُكشف وجود التقييم (ADR-011)
        var review = await db.Reviews.AsNoTracking()
                         .FirstOrDefaultAsync(r => r.Id == c.ReviewId && r.TeacherId == userId && r.Status == ReviewStatus.Visible, ct)
                     ?? throw AppException.NotFound();

        // بلاغ واحد لكل مُبلِّغ؛ التكرار يعيد النتيجة نفسها دون ازدواج
        if (!await db.ReviewReports.AnyAsync(r => r.ReviewId == review.Id && r.ReportedBy == userId, ct))
        {
            var report = new ReviewReport
            {
                ReviewId = review.Id, ReportedBy = userId, Reason = c.Reason.Trim(), CreatedAtUtc = clock.GetUtcNow().UtcDateTime
            };
            db.ReviewReports.Add(report);
            audit.Log("review.reported", nameof(ReviewReport), report.Id.ToString(), after: new { review.Id }, actorId: userId);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { db.DiscardChanges(); } // سباق على القيد الفريد: البلاغ موجود
        }

        return new ReviewResponse("تم استلام البلاغ وسيراجعه الدعم.");
    }
}

// ───────────────────────── الدعم: مراجعة البلاغات وإخفاء التقييم ─────────────────────────

public sealed record ReviewReportListItemDto(
    Guid Id, Guid ReviewId, int Rating, string? Comment, ReviewStatus ReviewStatus,
    string Reason, ReviewReportStatus Status, DateTime CreatedAtUtc);

public sealed record ListReviewReportsQuery(ReviewReportStatus? Status, int? Page, int? PageSize)
    : IRequest<PagedResult<ReviewReportListItemDto>>;

internal sealed class ListReviewReportsHandler(IAppDbContext db)
    : IRequestHandler<ListReviewReportsQuery, PagedResult<ReviewReportListItemDto>>
{
    public async Task<PagedResult<ReviewReportListItemDto>> Handle(ListReviewReportsQuery q, CancellationToken ct)
    {
        var (page, size) = Paging.Normalize(q.Page, q.PageSize);
        var query = db.ReviewReports.AsNoTracking().AsQueryable();
        if (q.Status is ReviewReportStatus s) query = query.Where(r => r.Status == s);

        var total = await query.CountAsync(ct);
        var rows = await (from r in query
                          join v in db.Reviews.AsNoTracking() on r.ReviewId equals v.Id
                          orderby r.CreatedAtUtc, r.Id
                          select new { r.Id, r.ReviewId, v.Rating, v.Comment, ReviewStatus = v.Status, r.Reason, r.Status, r.CreatedAtUtc })
            .Skip((page - 1) * size).Take(size).ToListAsync(ct);

        var items = rows.Select(r => new ReviewReportListItemDto(
            r.Id, r.ReviewId, r.Rating, r.Comment, r.ReviewStatus, r.Reason, r.Status, ReviewRules.Utc(r.CreatedAtUtc))).ToList();
        return new PagedResult<ReviewReportListItemDto>(items, page, size, total);
    }
}

public sealed record ResolveReviewReportCommand(Guid ReportId, ReviewReportStatus Decision, string Note) : IRequest<ReviewResponse>;

public sealed class ResolveReviewReportValidator : AbstractValidator<ResolveReviewReportCommand>
{
    public ResolveReviewReportValidator()
    {
        RuleFor(x => x.Decision).Must(d => d is ReviewReportStatus.Upheld or ReviewReportStatus.Dismissed)
            .WithMessage("اختر القرار: إخفاء التقييم أو رفض البلاغ.").OverridePropertyName("decision");
        // يُسجَّل القرار وسببه (FR-REV-02)
        RuleFor(x => x.Note).NotEmpty().MinimumLength(3).MaximumLength(500);
    }
}

internal sealed class ResolveReviewReportHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<ResolveReviewReportCommand, ReviewResponse>
{
    public async Task<ReviewResponse> Handle(ResolveReviewReportCommand c, CancellationToken ct)
    {
        var staffId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var report = await db.ReviewReports.FirstOrDefaultAsync(r => r.Id == c.ReportId, ct) ?? throw AppException.NotFound();

        if (report.Status != ReviewReportStatus.Open)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "البلاغ مُغلق مسبقًا.");

        var note = c.Note.Trim();
        var review = await db.Reviews.FirstAsync(r => r.Id == report.ReviewId, ct);

        report.Status = c.Decision;
        report.ReviewedBy = staffId;
        report.ReviewedAtUtc = now;
        report.ReviewNote = note;

        var hide = c.Decision == ReviewReportStatus.Upheld && review.Status == ReviewStatus.Visible;
        if (hide)
        {
            review.Status = ReviewStatus.Hidden;
            review.HiddenReason = note;
            review.HiddenBy = staffId;
            review.HiddenAtUtc = now;

            // بقية البلاغات المفتوحة على التقييم نفسه تُغلق بالقرار نفسه
            var others = await db.ReviewReports.Where(r => r.ReviewId == review.Id && r.Id != report.Id && r.Status == ReviewReportStatus.Open).ToListAsync(ct);
            foreach (var o in others)
            {
                o.Status = ReviewReportStatus.Upheld; o.ReviewedBy = staffId; o.ReviewedAtUtc = now; o.ReviewNote = note;
            }
        }

        audit.Log("review.report.resolved", nameof(ReviewReport), report.Id.ToString(),
            after: new { Decision = c.Decision.ToString(), Hidden = hide, ReviewId = review.Id }, actorId: staffId);
        await db.SaveChangesAsync(ct);

        if (hide) await ReviewRules.RecalculateAsync(db, review.TeacherId, ct);
        return new ReviewResponse("تم تسجيل القرار.");
    }
}

public sealed record RestoreReviewCommand(Guid ReviewId, string Reason) : IRequest<ReviewResponse>;

public sealed class RestoreReviewValidator : AbstractValidator<RestoreReviewCommand>
{
    public RestoreReviewValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().MinimumLength(3).MaximumLength(500);
    }
}

internal sealed class RestoreReviewHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit)
    : IRequestHandler<RestoreReviewCommand, ReviewResponse>
{
    public async Task<ReviewResponse> Handle(RestoreReviewCommand c, CancellationToken ct)
    {
        var staffId = current.UserId ?? throw AppException.Unauthenticated();
        var review = await db.Reviews.FirstOrDefaultAsync(r => r.Id == c.ReviewId, ct) ?? throw AppException.NotFound();

        if (review.Status != ReviewStatus.Hidden)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "التقييم ظاهر أصلًا.");

        review.Status = ReviewStatus.Visible;
        audit.Log("review.restored", nameof(Review), review.Id.ToString(),
            before: new { Status = "Hidden", review.HiddenReason }, after: new { Status = "Visible", c.Reason }, actorId: staffId);
        await db.SaveChangesAsync(ct);

        await ReviewRules.RecalculateAsync(db, review.TeacherId, ct);
        return new ReviewResponse("أُعيد إظهار التقييم.");
    }
}
