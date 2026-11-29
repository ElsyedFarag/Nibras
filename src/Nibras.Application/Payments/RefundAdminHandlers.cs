using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Common;
using Nibras.Domain.Payments;

namespace Nibras.Application.Payments;

public sealed record RefundDto(
    Guid Id, Guid PaymentId, Guid BookingId, decimal Amount, string Currency, RefundKind Kind, RefundStatus Status, string Reason,
    Guid? RequestedBy, Guid? ApprovedBy, string? ProviderReference, DateTime CreatedAtUtc, DateTime? CompletedAtUtc);

public sealed record AdminPaymentDto(
    Guid Id, Guid BookingId, string Provider, string? ProviderReference, string? ProviderPaymentId, PaymentStatus Status,
    decimal Amount, string Currency, decimal RefundedAmount, decimal RefundReserved, bool IsDuplicate, bool NeedsReview,
    string? ReviewReason, DateTime? PaidAtUtc, DateTime CreatedAtUtc);

internal static class RefundViews
{
    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);

    public static RefundDto ToDto(Refund r) => new(
        r.Id, r.PaymentId, r.BookingId, r.Amount, r.Currency, r.Kind, r.Status, r.Reason, r.RequestedBy, r.ApprovedBy,
        r.ProviderReference, Utc(r.CreatedAtUtc), r.CompletedAtUtc is null ? null : Utc(r.CompletedAtUtc.Value));

    public static AdminPaymentDto ToDto(Payment p) => new(
        p.Id, p.BookingId, p.Provider, p.ProviderReference, p.ProviderPaymentId, p.Status, p.Amount, p.Currency,
        p.RefundedAmount, p.RefundReserved, p.IsDuplicate, p.NeedsReview, p.ReviewReason,
        p.PaidAtUtc is null ? null : Utc(p.PaidAtUtc.Value), Utc(p.CreatedAtUtc));
}

// ───────────────────────── استرداد يدوي بموافقة مزدوجة (FR-PAY-13) ─────────────────────────

public sealed record CreateManualRefundCommand(Guid PaymentId, decimal Amount, string? Reason, string IdempotencyKey) : IRequest<RefundDto>;

public sealed class CreateManualRefundValidator : AbstractValidator<CreateManualRefundCommand>
{
    public CreateManualRefundValidator()
    {
        RuleFor(x => x.PaymentId).NotEmpty();
        RuleFor(x => x.Amount).GreaterThan(0m).LessThanOrEqualTo(1_000_000m);
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(300).WithMessage("سبب الاسترداد مطلوب.");
        RuleFor(x => x.IdempotencyKey).NotEmpty().MaximumLength(64).Matches("^[A-Za-z0-9_-]+$");
    }
}

internal sealed class CreateManualRefundHandler(
    IAppDbContext db, ICurrentUser current, IRefundProcessor processor, IOptions<PaymentOptions> options, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<CreateManualRefundCommand, RefundDto>
{
    public async Task<RefundDto> Handle(CreateManualRefundCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var amount = Money.Round(c.Amount);
        var key = $"manual:{c.IdempotencyKey}";

        var existing = await db.Refunds.AsNoTracking().FirstOrDefaultAsync(r => r.IdempotencyKey == key, ct);
        if (existing is not null)
        {
            if (existing.PaymentId != c.PaymentId || existing.Amount != amount)
                throw AppException.Of(409, ErrorCodes.DuplicateRequest, "تعذّر إتمام الطلب لأن طلبًا مختلفًا أُرسل بنفس المعرّف. حدّث الصفحة وأعد المحاولة.");
            return RefundViews.ToDto(existing);
        }

        var payment = await db.Payments.FirstOrDefaultAsync(p => p.Id == c.PaymentId, ct) ?? throw AppException.NotFound();
        if (!PaymentStateMachine.HoldsMoney(payment.Status) || payment.Status == PaymentStatus.Refunded)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "الدفعة غير قابلة للاسترداد في حالتها الحالية.");

        // منع تجاوز المبلغ القابل للاسترداد؛ رمز التزامن على الدفعة يحسم الطلبات المتوازية
        if (!payment.TryReserveRefund(amount, now))
            throw AppException.Of(409, ErrorCodes.RefundExceedsPayment, "مبلغ الاسترداد يتجاوز المبلغ القابل للاسترداد.", "amount");

        var refund = new Refund
        {
            PaymentId = payment.Id, BookingId = payment.BookingId, Amount = amount, Currency = payment.Currency, Kind = RefundKind.Manual,
            Reason = c.Reason!.Trim(), IdempotencyKey = key, RequestedBy = userId, CreatedAtUtc = now, UpdatedAtUtc = now
        };

        var auto = amount <= options.Value.ManualRefundApprovalThreshold; // أقل من الحد: بلا معتمد ثانٍ
        if (auto)
        {
            refund.MoveTo(RefundStatus.Approved, now);
            refund.ApprovedBy = userId;
        }

        db.Refunds.Add(refund);
        audit.Log("refund.requested", nameof(Refund), refund.Id.ToString(), actorId: userId,
            after: new { refund.PaymentId, refund.Amount, refund.Kind, AutoApproved = auto });

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            throw AppException.Of(409, ErrorCodes.DuplicateRequest, "تغيّرت الدفعة أثناء الطلب. أعد المحاولة.");
        }

        if (auto) await processor.TryProcessAsync(refund.Id, ct);
        return RefundViews.ToDto(await db.Refunds.AsNoTracking().FirstAsync(r => r.Id == refund.Id, ct));
    }
}

public sealed record ApproveRefundCommand(Guid Id) : IRequest<RefundDto>;

internal sealed class ApproveRefundHandler(
    IAppDbContext db, ICurrentUser current, IRefundProcessor processor, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<ApproveRefundCommand, RefundDto>
{
    public async Task<RefundDto> Handle(ApproveRefundCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var refund = await db.Refunds.FirstOrDefaultAsync(r => r.Id == c.Id, ct) ?? throw AppException.NotFound();

        if (refund.Status != RefundStatus.PendingApproval)
            throw new InvalidStateTransitionException("Refund", refund.Status.ToString(), RefundStatus.Approved.ToString());

        // استرداد نزاع قيد الاستئناف لا يُعتمد قبل قرار الاستئناف (FR-LSN-07)
        if (refund.Kind == RefundKind.Dispute
            && await db.Disputes.AnyAsync(d => d.RefundId == refund.Id && d.AppealStatus == Nibras.Domain.Disputes.DisputeAppealStatus.Pending, ct))
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "هذا الاسترداد مرتبط بنزاع عليه استئناف قيد المراجعة.");

        // لا ينفذ المنشئ والمعتمد الشخص نفسه (FR-PAY-13)
        if (refund.RequestedBy == userId)
            throw AppException.Of(403, ErrorCodes.MakerCheckerViolation, "لا يجوز لمنشئ طلب الاسترداد اعتماده.");

        refund.MoveTo(RefundStatus.Approved, now);
        refund.ApprovedBy = userId;
        audit.Log("refund.approved", nameof(Refund), refund.Id.ToString(), actorId: userId);
        await db.SaveChangesAsync(ct);

        await processor.TryProcessAsync(refund.Id, ct);
        return RefundViews.ToDto(await db.Refunds.AsNoTracking().FirstAsync(r => r.Id == refund.Id, ct)); // الحالة المحفوظة لا ما في الذاكرة
    }
}

public sealed record RejectRefundCommand(Guid Id, string? Reason) : IRequest<RefundDto>;

public sealed class RejectRefundValidator : AbstractValidator<RejectRefundCommand>
{
    public RejectRefundValidator() => RuleFor(x => x.Reason).NotEmpty().MaximumLength(300).WithMessage("سبب الرفض مطلوب.");
}

internal sealed class RejectRefundHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<RejectRefundCommand, RefundDto>
{
    public async Task<RefundDto> Handle(RejectRefundCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var refund = await db.Refunds.FirstOrDefaultAsync(r => r.Id == c.Id, ct) ?? throw AppException.NotFound();

        if (refund.RequestedBy == userId)
            throw AppException.Of(403, ErrorCodes.MakerCheckerViolation, "لا يجوز لمنشئ طلب الاسترداد رفضه نيابة عن المعتمد.");

        refund.MoveTo(RefundStatus.Rejected, now);
        refund.FailureReason = c.Reason!.Trim();
        var payment = await db.Payments.FirstAsync(p => p.Id == refund.PaymentId, ct);
        payment.ReleaseRefund(refund.Amount, now);
        audit.Log("refund.rejected", nameof(Refund), refund.Id.ToString(), actorId: userId, after: new { Reason = refund.FailureReason });
        await db.SaveChangesAsync(ct);
        return RefundViews.ToDto(refund);
    }
}

// ───────────────────────── قوائم الإدارة (FR-ADM-05) ─────────────────────────

public sealed record ListAdminPaymentsQuery(PaymentStatus? Status, Guid? BookingId, bool? NeedsReview, int? Page, int? PageSize)
    : IRequest<PagedResult<AdminPaymentDto>>;

internal sealed class ListAdminPaymentsHandler(IAppDbContext db) : IRequestHandler<ListAdminPaymentsQuery, PagedResult<AdminPaymentDto>>
{
    public async Task<PagedResult<AdminPaymentDto>> Handle(ListAdminPaymentsQuery q, CancellationToken ct)
    {
        var (page, size) = Paging.Normalize(q.Page, q.PageSize);
        var query = db.Payments.AsNoTracking().AsQueryable();
        if (q.Status is { } s) query = query.Where(p => p.Status == s);
        if (q.BookingId is { } b) query = query.Where(p => p.BookingId == b);
        if (q.NeedsReview is { } n) query = query.Where(p => p.NeedsReview == n);

        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(p => p.CreatedAtUtc).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PagedResult<AdminPaymentDto>(rows.Select(RefundViews.ToDto).ToList(), page, size, total);
    }
}

public sealed record ListRefundsQuery(RefundStatus? Status, Guid? PaymentId, int? Page, int? PageSize) : IRequest<PagedResult<RefundDto>>;

internal sealed class ListRefundsHandler(IAppDbContext db) : IRequestHandler<ListRefundsQuery, PagedResult<RefundDto>>
{
    public async Task<PagedResult<RefundDto>> Handle(ListRefundsQuery q, CancellationToken ct)
    {
        var (page, size) = Paging.Normalize(q.Page, q.PageSize);
        var query = db.Refunds.AsNoTracking().AsQueryable();
        if (q.Status is { } s) query = query.Where(r => r.Status == s);
        if (q.PaymentId is { } p) query = query.Where(r => r.PaymentId == p);

        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(r => r.CreatedAtUtc).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PagedResult<RefundDto>(rows.Select(RefundViews.ToDto).ToList(), page, size, total);
    }
}
