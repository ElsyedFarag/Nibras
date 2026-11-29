using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Bookings;
using Nibras.Application.Common;
using Nibras.Application.Payments;
using Nibras.Domain.Bookings;
using Nibras.Domain.Common;
using Nibras.Domain.Disputes;
using Nibras.Domain.Identity;
using Nibras.Domain.Payments;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Disputes;

public sealed record DisputeDto(
    Guid Id, Guid BookingId, DisputeReason Reason, string Details, DisputeStatus Status, string OpenedByRole,
    DateTime CreatedAtUtc, DisputeDecision? Decision, string? DecisionNote, decimal? RefundAmount, DateTime? DecidedAtUtc,
    DisputeAppealStatus? AppealStatus = null, string? AppealReason = null, DateTime? AppealedAtUtc = null, string? AppealNote = null,
    bool CanAppeal = false);

public static class DisputeRules
{
    /// <summary>داخل المهلة؟ تُحسب من انتهاء الحصة (قاعدة صرفة قابلة للاختبار دون ساعة وهمية).</summary>
    public static bool IsWithinWindow(DateTime lessonEndedAtUtc, DateTime nowUtc, int windowHours) =>
        nowUtc <= lessonEndedAtUtc.AddHours(windowHours);

    internal static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);

    internal static DisputeDto ToDto(Dispute d, DateTime nowUtc = default, int windowDays = 0) => new(
        d.Id, d.BookingId, d.Reason, d.Details, d.Status, d.OpenedByRole, Utc(d.CreatedAtUtc),
        d.Decision, d.DecisionNote, d.RefundAmount, d.DecidedAtUtc is DateTime t ? Utc(t) : null,
        d.AppealStatus, d.AppealReason, d.AppealedAtUtc is DateTime a ? Utc(a) : null, d.AppealNote,
        CanAppeal: CanAppealNow(d, nowUtc, windowDays));

    /// <summary>يُستأنف القرار مرة واحدة، من أي طرف، خلال المهلة من صدوره.</summary>
    internal static bool CanAppealNow(Dispute d, DateTime nowUtc, int windowDays) =>
        windowDays > 0 && d.Status == DisputeStatus.Resolved && d.AppealStatus is null && d.DecidedAtUtc is DateTime t && nowUtc <= t.AddDays(windowDays);
}

// ───────────────────────── فتح نزاع (POST /bookings/{id}/disputes) ─────────────────────────

public sealed record OpenDisputeCommand(Guid BookingId, DisputeReason Reason, string Details) : IRequest<DisputeDto>;

public sealed class OpenDisputeValidator : AbstractValidator<OpenDisputeCommand>
{
    public OpenDisputeValidator()
    {
        RuleFor(x => x.Reason).IsInEnum();
        RuleFor(x => x.Details).NotEmpty().MinimumLength(10).MaximumLength(1000)
            .WithMessage("تفاصيل النزاع مطلوبة (10 إلى 1000 حرف).");
    }
}

internal sealed class OpenDisputeHandler(
    IAppDbContext db, ICurrentUser current, IOptions<BookingOptions> options, INotificationService notifications,
    IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<OpenDisputeCommand, DisputeDto>
{
    public async Task<DisputeDto> Handle(OpenDisputeCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;

        // طرفا الحجز فقط؛ غيرهما 404
        var b = await BookingGuard.LoadForParticipantAsync(db, c.BookingId, userId, ct);

        if (b.Status != BookingStatus.Completed)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "لا يُفتح نزاع إلا على حصة مكتملة.");

        var endedAt = await db.LessonSessions.AsNoTracking().Where(s => s.BookingId == b.Id)
            .Select(s => s.EndedAtUtc).FirstOrDefaultAsync(ct) ?? b.EndUtc;
        if (!DisputeRules.IsWithinWindow(endedAt, now, options.Value.DisputeWindowHours))
            throw AppException.Of(422, ErrorCodes.DisputeWindowClosed, $"انتهت مهلة فتح النزاع ({options.Value.DisputeWindowHours} ساعة من انتهاء الحصة).");

        if (await db.Disputes.AnyAsync(d => d.BookingId == b.Id, ct))
            throw AppException.Of(409, ErrorCodes.DuplicateRequest, "فُتح نزاع على هذا الحجز مسبقًا.");

        var byTeacher = userId == b.TeacherId;
        var dispute = new Dispute
        {
            BookingId = b.Id, OpenedBy = userId, OpenedByRole = byTeacher ? "Teacher" : "Student",
            Reason = c.Reason, Details = c.Details.Trim(), CreatedAtUtc = now
        };
        db.Disputes.Add(dispute);

        // الحجز Disputed ⇒ يُستثنى من دفعات التسوية حتى القرار (FR-LSN-04)
        db.BookingStatusHistory.Add(b.MoveTo(BookingStatus.Disputed, userId, $"dispute:{c.Reason}", now));
        audit.Log("dispute.opened", nameof(Dispute), dispute.Id.ToString(), actorId: userId,
            after: new { b.Id, c.Reason, dispute.OpenedByRole });

        var other = byTeacher ? b.StudentId : b.TeacherId;
        notifications.Add(other, "dispute.opened", "فُتح نزاع على حصة",
            "فُتح نزاع على إحدى حصصك وستراجعه الإدارة. ستُعلَم بالقرار.", b.Id);

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            // سباق: طلبان متزامنان؛ القيد الفريد على BookingId يُبقي الأول فقط
            db.DiscardChanges();
            throw AppException.Of(409, ErrorCodes.DuplicateRequest, "فُتح نزاع على هذا الحجز مسبقًا.");
        }

        await notifications.FlushOutboundAsync(ct);
        return DisputeRules.ToDto(dispute);
    }
}

// ───────────────────────── عرض نزاع الحجز لطرفيه (GET /bookings/{id}/disputes) ─────────────────────────

public sealed record GetBookingDisputeQuery(Guid BookingId) : IRequest<DisputeDto>;

internal sealed class GetBookingDisputeHandler(IAppDbContext db, ICurrentUser current, IOptions<BookingOptions> options, TimeProvider clock)
    : IRequestHandler<GetBookingDisputeQuery, DisputeDto>
{
    public async Task<DisputeDto> Handle(GetBookingDisputeQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var b = await db.Bookings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == q.BookingId && (x.StudentId == userId || x.TeacherId == userId), ct)
                ?? throw AppException.NotFound();
        var d = await db.Disputes.AsNoTracking().FirstOrDefaultAsync(x => x.BookingId == b.Id, ct) ?? throw AppException.NotFound();
        return DisputeRules.ToDto(d, clock.GetUtcNow().UtcDateTime, options.Value.DisputeAppealWindowDays);
    }
}

// ───────────────────────── الدعم: القائمة والتفاصيل ─────────────────────────

public sealed record AdminDisputeListItemDto(
    Guid Id, Guid BookingId, DisputeReason Reason, DisputeStatus Status, DisputeDecision? Decision, string OpenedByRole, DateTime CreatedAtUtc,
    DisputeAppealStatus? AppealStatus = null, DateTime? AppealedAtUtc = null);

public sealed record ListDisputesQuery(DisputeStatus? Status, int? Page, int? PageSize, bool AppealPending = false) : IRequest<PagedResult<AdminDisputeListItemDto>>;

internal sealed class ListDisputesHandler(IAppDbContext db) : IRequestHandler<ListDisputesQuery, PagedResult<AdminDisputeListItemDto>>
{
    public async Task<PagedResult<AdminDisputeListItemDto>> Handle(ListDisputesQuery q, CancellationToken ct)
    {
        var (page, size) = Paging.Normalize(q.Page, q.PageSize);
        var query = db.Disputes.AsNoTracking().AsQueryable();
        if (q.Status is DisputeStatus s) query = query.Where(d => d.Status == s);
        if (q.AppealPending) query = query.Where(d => d.AppealStatus == DisputeAppealStatus.Pending); // الأقدم استئنافًا أولًا

        var total = await query.CountAsync(ct);
        var rows = await (q.AppealPending ? query.OrderBy(d => d.AppealedAtUtc).ThenBy(d => d.Id) : query.OrderBy(d => d.CreatedAtUtc).ThenBy(d => d.Id)).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        var items = rows.Select(d => new AdminDisputeListItemDto(
            d.Id, d.BookingId, d.Reason, d.Status, d.Decision, d.OpenedByRole, DisputeRules.Utc(d.CreatedAtUtc),
            d.AppealStatus, d.AppealedAtUtc is DateTime ap ? DisputeRules.Utc(ap) : null)).ToList();
        return new PagedResult<AdminDisputeListItemDto>(items, page, size, total);
    }
}

public sealed record DisputeHistoryItemDto(BookingStatus? From, BookingStatus To, DateTime AtUtc, string? Reason);

public sealed record DisputePaymentDto(PaymentStatus Status, decimal Amount, decimal RefundedAmount, decimal RefundReserved, string Currency);

public sealed record AdminDisputeDto(
    DisputeDto Dispute, BookingStatus BookingStatus, LessonMode Mode, DateTime StartUtc, DateTime EndUtc,
    decimal LessonPrice, decimal TravelFee, DateTime? LessonStartedAtUtc, DateTime? LessonEndedAtUtc, CompletionSource? CompletionSource,
    IReadOnlyList<DisputeHistoryItemDto> History, DisputePaymentDto? Payment);

public sealed record GetAdminDisputeQuery(Guid Id) : IRequest<AdminDisputeDto>;

internal sealed class GetAdminDisputeHandler(IAppDbContext db, IAuditLogger audit, ICurrentUser current)
    : IRequestHandler<GetAdminDisputeQuery, AdminDisputeDto>
{
    public async Task<AdminDisputeDto> Handle(GetAdminDisputeQuery q, CancellationToken ct)
    {
        var d = await db.Disputes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == q.Id, ct) ?? throw AppException.NotFound();
        var b = await db.Bookings.AsNoTracking().FirstAsync(x => x.Id == d.BookingId, ct);
        var session = await db.LessonSessions.AsNoTracking().FirstOrDefaultAsync(s => s.BookingId == b.Id, ct);

        var history = (await db.BookingStatusHistory.AsNoTracking().Where(h => h.BookingId == b.Id)
                .OrderBy(h => h.CreatedAtUtc).ToListAsync(ct))
            .Select(h => new DisputeHistoryItemDto(h.OldStatus, h.NewStatus, DisputeRules.Utc(h.CreatedAtUtc), h.Reason)).ToList();

        var p = await db.Payments.AsNoTracking().Where(x => x.BookingId == b.Id && !x.IsDuplicate
                && (x.Status == PaymentStatus.Succeeded || x.Status == PaymentStatus.PartiallyRefunded || x.Status == PaymentStatus.Refunded))
            .FirstOrDefaultAsync(ct);

        // اطلاع الدعم على ملف النزاع يُسجَّل في التدقيق (خصوصية الأطراف)
        audit.Log("dispute.viewed", nameof(Dispute), d.Id.ToString(), actorId: current.UserId);
        await db.SaveChangesAsync(ct);

        return new AdminDisputeDto(
            DisputeRules.ToDto(d), b.Status, b.Mode, DisputeRules.Utc(b.StartUtc), DisputeRules.Utc(b.EndUtc), b.PriceSnapshot, b.TravelFeeSnapshot,
            session?.StartedAtUtc is DateTime s ? DisputeRules.Utc(s) : null, session?.EndedAtUtc is DateTime e ? DisputeRules.Utc(e) : null,
            session?.CompletionSource, history,
            p is null ? null : new DisputePaymentDto(p.Status, p.Amount, p.RefundedAmount, p.RefundReserved, p.Currency));
    }
}

// ───────────────────────── قرار النزاع (POST /admin/disputes/{id}/decision) ─────────────────────────

public sealed record DecideDisputeCommand(Guid DisputeId, DisputeDecision Decision, string Note, decimal? Amount) : IRequest<DisputeDto>;

public sealed class DecideDisputeValidator : AbstractValidator<DecideDisputeCommand>
{
    public DecideDisputeValidator()
    {
        RuleFor(x => x.Decision).IsInEnum();
        // القرار موثق ومعلَّل (FR-LSN-05)
        RuleFor(x => x.Note).NotEmpty().MinimumLength(3).MaximumLength(500).WithMessage("تعليل القرار مطلوب.");
        RuleFor(x => x.Amount).NotNull().GreaterThan(0m).LessThanOrEqualTo(1_000_000m)
            .When(x => x.Decision == DisputeDecision.PartialRefund).WithMessage("مبلغ الاسترداد الجزئي مطلوب.");
        RuleFor(x => x.Amount).Null().When(x => x.Decision != DisputeDecision.PartialRefund)
            .WithMessage("المبلغ يُحدَّد للاسترداد الجزئي فقط.");
    }
}

/// <summary>
/// يسجّل القرار ويعيد الحجز: رفض أو جزئي ⇒ Completed، كامل ⇒ Cancelled (جدول 7.1).
/// الأثر المالي لا ينفذه الدعم: يُنشأ طلب استرداد من النوع Dispute بحالة PendingApproval ويعتمده موظف مالي ثانٍ (FR-PAY-13)،
/// فلا يحرّك الدعم أموالًا (القسم 4.3). الاسترداد بعد الاعتراف بالعمولة يُعكس تناسبيًا في الدفتر (ADR-004).
/// </summary>
internal static class DisputeRefunds
{
    /// <summary>
    /// يحجز مبلغ الاسترداد على الدفعة ويُنشئ طلب استرداد بحالة PendingApproval (لا يتحرك مال قبل اعتماد المالي).
    /// مشترك بين قرار النزاع الأول وقبول الاستئناف حتى لا يختلف منطق التحقق.
    /// </summary>
    internal static async Task<(Refund Refund, decimal Amount)> CreateAsync(
        IAppDbContext db, Booking b, Dispute d, DisputeDecision decision, decimal? partialAmount, string keyPrefix, Guid requestedBy, DateTime now, CancellationToken ct)
    {
        var payment = await Settlement.FindHeldPaymentAsync(db, b.Id, ct)
                      ?? throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "لا توجد دفعة مؤكدة لهذا الحجز لاسترداد جزء منها.");

        var remaining = Money.Round(payment.Amount - payment.RefundedAmount - payment.RefundReserved);
        if (remaining <= 0m)
            throw AppException.Of(409, ErrorCodes.RefundExceedsPayment, "لا مبلغ قابل للاسترداد على هذه الدفعة.");

        var amount = decision == DisputeDecision.FullRefund ? remaining : Money.Round(partialAmount!.Value);
        if (decision == DisputeDecision.PartialRefund && amount >= remaining)
            throw AppException.Validation("amount", "الاسترداد الجزئي يجب أن يقل عن المتبقي القابل للاسترداد؛ استخدم الاسترداد الكامل.");

        if (!payment.TryReserveRefund(amount, now))
            throw AppException.Of(409, ErrorCodes.RefundExceedsPayment, "مبلغ الاسترداد يتجاوز المبلغ القابل للاسترداد.", "amount");

        var refund = new Refund
        {
            PaymentId = payment.Id, BookingId = b.Id, Amount = amount, Currency = payment.Currency, Kind = RefundKind.Dispute,
            Reason = $"{keyPrefix}:{d.Id:N}", IdempotencyKey = $"{keyPrefix}:{d.Id:N}", RequestedBy = requestedBy,
            CreatedAtUtc = now, UpdatedAtUtc = now
        };
        db.Refunds.Add(refund);
        return (refund, amount);
    }
}

internal sealed class DecideDisputeHandler(
    IAppDbContext db, ICurrentUser current, INotificationService notifications, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<DecideDisputeCommand, DisputeDto>
{
    public async Task<DisputeDto> Handle(DecideDisputeCommand c, CancellationToken ct)
    {
        var staffId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;

        var d = await db.Disputes.FirstOrDefaultAsync(x => x.Id == c.DisputeId, ct) ?? throw AppException.NotFound();
        if (d.Status != DisputeStatus.Open)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "النزاع مُغلق مسبقًا.");

        var b = await db.Bookings.FirstAsync(x => x.Id == d.BookingId, ct);
        if (b.Status != BookingStatus.Disputed)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "الحجز ليس في حالة نزاع.");

        Refund? refund = null;
        decimal? amount = null;
        if (c.Decision is DisputeDecision.FullRefund or DisputeDecision.PartialRefund)
        {
            (refund, var made) = await DisputeRefunds.CreateAsync(db, b, d, c.Decision, c.Amount, "dispute", staffId, now, ct);
            amount = made;
        }

        d.Status = DisputeStatus.Resolved;
        d.Decision = c.Decision;
        d.DecisionNote = c.Note.Trim();
        d.RefundAmount = amount;
        d.RefundId = refund?.Id;
        d.DecidedBy = staffId;
        d.DecidedAtUtc = now;

        var target = c.Decision == DisputeDecision.FullRefund ? BookingStatus.Cancelled : BookingStatus.Completed;
        db.BookingStatusHistory.Add(b.MoveTo(target, staffId, $"dispute_decision:{c.Decision}", now));
        if (amount is decimal a) b.RefundAmount = a;

        audit.Log("dispute.decided", nameof(Dispute), d.Id.ToString(), actorId: staffId,
            after: new { c.Decision, Amount = amount, RefundId = refund?.Id, Note = d.DecisionNote });

        foreach (var party in new[] { b.StudentId, b.TeacherId })
            notifications.Add(party, "dispute.decided", "صدر قرار النزاع",
                "صدر قرار في النزاع على حصتك. راجع تفاصيل الحجز.", b.Id);

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            throw AppException.Of(409, ErrorCodes.DuplicateRequest, "تغيّرت البيانات أثناء القرار. أعد المحاولة.");
        }

        await notifications.FlushOutboundAsync(ct);
        return DisputeRules.ToDto(d);
    }
}

// ───────────────────────── الاستئناف (FR-LSN-07) ─────────────────────────

public sealed record AppealDisputeCommand(Guid BookingId, string Reason) : IRequest<DisputeDto>;

public sealed class AppealDisputeValidator : AbstractValidator<AppealDisputeCommand>
{
    public AppealDisputeValidator() =>
        RuleFor(x => x.Reason).NotEmpty().MinimumLength(10).MaximumLength(1000).WithMessage("سبب الاستئناف مطلوب (10 إلى 1000 حرف).");
}

/// <summary>أي طرف في الحجز يستأنف القرار مرة واحدة خلال المهلة. لا يعتمد المالي استردادًا مرتبطًا بنزاع قيد الاستئناف.</summary>
internal sealed class AppealDisputeHandler(
    IAppDbContext db, ICurrentUser current, IOptions<BookingOptions> options, INotificationService notifications,
    IAuditLogger audit, TimeProvider clock, UserManager<AppUser> users)
    : IRequestHandler<AppealDisputeCommand, DisputeDto>
{
    public async Task<DisputeDto> Handle(AppealDisputeCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var b = await BookingGuard.LoadForParticipantAsync(db, c.BookingId, userId, ct);
        var d = await db.Disputes.FirstOrDefaultAsync(x => x.BookingId == b.Id, ct) ?? throw AppException.NotFound();

        if (d.Status != DisputeStatus.Resolved)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "لا يُستأنف إلا نزاع صدر فيه قرار.");
        if (d.AppealStatus is not null)
            throw AppException.Of(409, ErrorCodes.DuplicateRequest, "سبق استئناف هذا القرار؛ لا يُستأنف إلا مرة واحدة.");
        var days = options.Value.DisputeAppealWindowDays;
        if (!DisputeRules.CanAppealNow(d, now, days))
            throw AppException.Of(422, ErrorCodes.DisputeWindowClosed, $"انتهت مهلة الاستئناف ({days} أيام من صدور القرار).");

        d.AppealStatus = DisputeAppealStatus.Pending;
        d.AppealedBy = userId;
        d.AppealReason = c.Reason.Trim();
        d.AppealedAtUtc = now;
        audit.Log("dispute.appealed", nameof(Dispute), d.Id.ToString(), actorId: userId);

        var other = userId == b.TeacherId ? b.StudentId : b.TeacherId;
        notifications.Add(other, "dispute.appealed", "استئناف على قرار نزاع",
            "قُدّم استئناف على قرار نزاع في إحدى حصصك وسيراجعه مدير النظام.", b.Id);

        // تنبيه مديري النظام (عدا من أصدر القرار الأول لأنه لا يراجع استئنافه) كي لا يبقى الاستئناف دون أن يراه أحد
        foreach (var admin in await users.GetUsersInRoleAsync(Roles.Admin))
            if (admin.Id != d.DecidedBy && admin.Id != userId)
                notifications.Add(admin.Id, "dispute.appeal_pending", "استئناف جديد بانتظار المراجعة",
                    "قُدّم استئناف على قرار نزاع ويحتاج مراجعتك. افتحه من صفحة الدعم والنزاعات.", b.Id);

        await db.SaveChangesAsync(ct);
        await notifications.FlushOutboundAsync(ct);
        return DisputeRules.ToDto(d, now, days);
    }
}

public enum AppealOutcome { Upheld = 1, Overturned = 2 }

public sealed record ReviewAppealCommand(Guid DisputeId, AppealOutcome Outcome, string Note, DisputeDecision? Decision = null, decimal? Amount = null) : IRequest<DisputeDto>;

public sealed class ReviewAppealValidator : AbstractValidator<ReviewAppealCommand>
{
    public ReviewAppealValidator()
    {
        RuleFor(x => x.Outcome).IsInEnum();
        RuleFor(x => x.Note).NotEmpty().MinimumLength(3).MaximumLength(500).WithMessage("تعليل قرار الاستئناف مطلوب.");
        // عند قبول الاستئناف يمكن تحديد الاسترداد الجديد ليُنشأ طلب اعتماد للمالية (يبقى اختياريًا للتوافق: دونه تُوسم الدفعة للمراجعة اليدوية)
        RuleFor(x => x.Decision).Must(v => v is null or DisputeDecision.FullRefund or DisputeDecision.PartialRefund)
            .WithMessage("قبول الاستئناف يحدد استردادًا كاملًا أو جزئيًا فقط.");
        RuleFor(x => x.Decision).Null().When(x => x.Outcome == AppealOutcome.Upheld).WithMessage("لا استرداد جديد عند تأييد القرار.");
        RuleFor(x => x.Amount).NotNull().GreaterThan(0).When(x => x.Decision == DisputeDecision.PartialRefund).WithMessage("مبلغ الاسترداد الجزئي مطلوب.");
        RuleFor(x => x.Amount).Null().When(x => x.Decision != DisputeDecision.PartialRefund).WithMessage("المبلغ يُحدَّد للاسترداد الجزئي فقط.");
    }
}

/// <summary>
/// يراجع الاستئناف مديرٌ غير من أصدر القرار الأول. التأييد يُبقي القرار والمال كما هما.
/// النقض يضع الدفعة في «تحتاج مراجعة» ليعدّل المالي الأثر يدويًا (لا عكس آلي لأموال قُرِّرت)، ويُعلَم الطرفان.
/// </summary>
internal sealed class ReviewAppealHandler(
    IAppDbContext db, ICurrentUser current, INotificationService notifications, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<ReviewAppealCommand, DisputeDto>
{
    public async Task<DisputeDto> Handle(ReviewAppealCommand c, CancellationToken ct)
    {
        var staffId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var d = await db.Disputes.FirstOrDefaultAsync(x => x.Id == c.DisputeId, ct) ?? throw AppException.NotFound();

        if (d.AppealStatus != DisputeAppealStatus.Pending)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "لا استئناف قيد المراجعة على هذا النزاع.");
        if (d.DecidedBy == staffId)
            throw AppException.Of(403, ErrorCodes.MakerCheckerViolation, "لا يراجع الاستئناف من أصدر القرار الأول.");

        var b = await db.Bookings.FirstAsync(x => x.Id == d.BookingId, ct);
        d.AppealStatus = c.Outcome == AppealOutcome.Upheld ? DisputeAppealStatus.Upheld : DisputeAppealStatus.Overturned;
        d.AppealDecidedBy = staffId;
        d.AppealNote = c.Note.Trim();
        d.AppealDecidedAtUtc = now;

        Refund? newRefund = null;
        if (c.Outcome == AppealOutcome.Overturned && c.Decision is DisputeDecision decision)
        {
            // استرداد جديد يمر بموافقة المالية كأي استرداد نزاع (FR-PAY-13)
            var (refund, amount) = await DisputeRefunds.CreateAsync(db, b, d, decision, c.Amount, "dispute_appeal", staffId, now, ct);
            newRefund = refund;
            d.RefundId = refund.Id;
            d.RefundAmount = Money.Round((d.RefundAmount ?? 0m) + amount);
            b.RefundAmount = Money.Round((b.RefundAmount ?? 0m) + amount);
            // الاسترداد الكامل يلغي الحجز، وجدول الانتقالات يمرّ بالنزاع: Completed ← Disputed ← Cancelled
            if (decision == DisputeDecision.FullRefund && b.Status == BookingStatus.Completed)
            {
                db.BookingStatusHistory.Add(b.MoveTo(BookingStatus.Disputed, staffId, "dispute_appeal_overturned", now));
                db.BookingStatusHistory.Add(b.MoveTo(BookingStatus.Cancelled, staffId, "dispute_appeal_overturned", now));
            }
        }
        else if (c.Outcome == AppealOutcome.Overturned)
        {
            var payment = await Settlement.FindHeldPaymentAsync(db, b.Id, ct);
            if (payment is not null)
            {
                payment.NeedsReview = true;
                payment.ReviewReason = $"dispute_appeal_overturned:{d.Id:N}";
            }
        }

        audit.Log("dispute.appeal_decided", nameof(Dispute), d.Id.ToString(), actorId: staffId, after: new { c.Outcome, d.AppealNote, c.Decision, c.Amount, RefundId = newRefund?.Id });
        foreach (var party in new[] { b.StudentId, b.TeacherId })
            notifications.Add(party, "dispute.appeal_decided", "صدر قرار الاستئناف",
                "صدر قرار في الاستئناف على نزاع حصتك. راجع تفاصيل الحجز.", b.Id);

        await db.SaveChangesAsync(ct);
        await notifications.FlushOutboundAsync(ct);
        return DisputeRules.ToDto(d);
    }
}
