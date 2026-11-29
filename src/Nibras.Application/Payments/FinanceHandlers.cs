using System.Text.Json;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Bookings;
using Nibras.Application.Common;
using Nibras.Domain.Bookings;
using Nibras.Domain.Common;
using Nibras.Domain.Payments;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Payments;

// ───────────────────────── قواعد العمولة (FR-PAY-05) ─────────────────────────

public sealed record CommissionRuleDto(
    Guid Id, decimal Rate, LessonMode? AppliesTo, DateTime EffectiveFromUtc, DateTime? EffectiveToUtc, bool IsActive);

public sealed record ListCommissionRulesQuery : IRequest<IReadOnlyList<CommissionRuleDto>>;

internal sealed class ListCommissionRulesHandler(IAppDbContext db) : IRequestHandler<ListCommissionRulesQuery, IReadOnlyList<CommissionRuleDto>>
{
    public async Task<IReadOnlyList<CommissionRuleDto>> Handle(ListCommissionRulesQuery q, CancellationToken ct) =>
        (await db.CommissionRules.AsNoTracking().OrderByDescending(r => r.EffectiveFromUtc).ToListAsync(ct))
        .Select(r => new CommissionRuleDto(r.Id, r.Rate, r.AppliesTo, Utc(r.EffectiveFromUtc), r.EffectiveToUtc is null ? null : Utc(r.EffectiveToUtc.Value), r.IsActive))
        .ToList();

    internal static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
}

/// <summary>إنشاء أو تعديل قاعدة. لا يغيّر حجوزات قائمة (لها لقطة)، ولا يسمح بتداخل قاعدتين فعالتين.</summary>
public sealed record UpsertCommissionRuleCommand(
    Guid? Id, decimal Rate, LessonMode? AppliesTo, DateTime EffectiveFromUtc, DateTime? EffectiveToUtc, bool IsActive)
    : IRequest<CommissionRuleDto>;

public sealed class UpsertCommissionRuleValidator : AbstractValidator<UpsertCommissionRuleCommand>
{
    public UpsertCommissionRuleValidator()
    {
        RuleFor(x => x.Rate).InclusiveBetween(0m, 1m).WithMessage("النسبة بين 0 و1 (0.15 = 15%).");
        RuleFor(x => x.EffectiveFromUtc).NotEmpty();
        RuleFor(x => x.EffectiveToUtc).GreaterThan(x => x.EffectiveFromUtc).When(x => x.EffectiveToUtc is not null)
            .WithMessage("نهاية السريان يجب أن تتأخر عن بدايته.");
        RuleFor(x => x.AppliesTo).Must(m => m is null or LessonMode.Home or LessonMode.Online);
    }
}

internal sealed class UpsertCommissionRuleHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<UpsertCommissionRuleCommand, CommissionRuleDto>
{
    public async Task<CommissionRuleDto> Handle(UpsertCommissionRuleCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var from = DateTime.SpecifyKind(c.EffectiveFromUtc, DateTimeKind.Utc);
        DateTime? to = c.EffectiveToUtc is null ? null : DateTime.SpecifyKind(c.EffectiveToUtc.Value, DateTimeKind.Utc);

        CommissionRule rule;
        object? before = null;
        if (c.Id is Guid id)
        {
            rule = await db.CommissionRules.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw AppException.NotFound();
            before = new { rule.Rate, rule.AppliesTo, rule.EffectiveFromUtc, rule.EffectiveToUtc, rule.IsActive };
        }
        else
        {
            rule = new CommissionRule { CreatedBy = userId, CreatedAtUtc = now };
            db.CommissionRules.Add(rule);
        }

        rule.Rate = c.Rate; rule.AppliesTo = c.AppliesTo; rule.EffectiveFromUtc = from; rule.EffectiveToUtc = to; rule.IsActive = c.IsActive;

        var others = await db.CommissionRules.AsNoTracking().Where(r => r.Id != rule.Id && r.IsActive).ToListAsync(ct);
        if (others.Any(o => o.Overlaps(rule)))
            throw AppException.Of(409, ErrorCodes.CommissionRuleOverlap, "تتداخل هذه القاعدة مع قاعدة فعالة أخرى في الفترة والنطاق.");

        audit.Log(c.Id is null ? "commission_rule.created" : "commission_rule.updated", nameof(CommissionRule), rule.Id.ToString(),
            before: before, after: new { rule.Rate, rule.AppliesTo, rule.EffectiveFromUtc, rule.EffectiveToUtc, rule.IsActive }, actorId: userId);
        await db.SaveChangesAsync(ct);

        return new CommissionRuleDto(rule.Id, rule.Rate, rule.AppliesTo, rule.EffectiveFromUtc, rule.EffectiveToUtc, rule.IsActive);
    }
}

// ───────────────────────── التقرير المالي (FR-ADM-06) ─────────────────────────

public sealed record LedgerBalanceDto(string Code, string Name, decimal Debit, decimal Credit, decimal Net);

public sealed record FinancialReportDto(
    DateTime FromUtc, DateTime ToUtc, IReadOnlyList<LedgerBalanceDto> Accounts, bool LedgerBalanced,
    int PaymentsSucceeded, decimal PaymentsTotal, int RefundsSucceeded, decimal RefundsTotal,
    decimal CommissionRecognized, decimal TeacherAmountRecognized, IReadOnlyDictionary<string, int> PayoutsByStatus);

public sealed record FinancialReportQuery(DateTime? FromUtc, DateTime? ToUtc) : IRequest<FinancialReportDto>;

/// <summary>الأرقام تُشتق من دفتر الأستاذ نفسه فتطابقه. التجميع يتم في الذاكرة لحجم التجربة المحدودة (يُنقل إلى SQL عند الحاجة).</summary>
internal sealed class FinancialReportHandler(IAppDbContext db, TimeProvider clock) : IRequestHandler<FinancialReportQuery, FinancialReportDto>
{
    public async Task<FinancialReportDto> Handle(FinancialReportQuery q, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var from = DateTime.SpecifyKind(q.FromUtc ?? now.AddDays(-30), DateTimeKind.Utc);
        var to = DateTime.SpecifyKind(q.ToUtc ?? now, DateTimeKind.Utc);
        if (to <= from) throw AppException.Validation("toUtc", "نهاية الفترة يجب أن تتأخر عن بدايتها.");

        var accounts = await db.LedgerAccounts.AsNoTracking().ToListAsync(ct);
        var entries = await db.LedgerEntries.AsNoTracking().Where(e => e.CreatedAtUtc >= from && e.CreatedAtUtc < to)
            .Select(e => new { e.AccountId, e.Debit, e.Credit }).ToListAsync(ct);

        var lines = accounts.OrderBy(a => a.Code).Select(a =>
        {
            var d = entries.Where(e => e.AccountId == a.Id).Sum(e => e.Debit);
            var cr = entries.Where(e => e.AccountId == a.Id).Sum(e => e.Credit);
            return new LedgerBalanceDto(a.Code, a.Name, d, cr, a.Type is LedgerAccountType.Asset or LedgerAccountType.Expense ? d - cr : cr - d);
        }).ToList();

        var payments = await db.Payments.AsNoTracking().Where(p => p.PaidAtUtc != null && p.PaidAtUtc >= from && p.PaidAtUtc < to)
            .Select(p => p.Amount).ToListAsync(ct);
        var refunds = await db.Refunds.AsNoTracking().Where(r => r.Status == RefundStatus.Succeeded && r.CompletedAtUtc != null
            && r.CompletedAtUtc >= from && r.CompletedAtUtc < to).Select(r => r.Amount).ToListAsync(ct);
        var commissions = await db.CommissionTransactions.AsNoTracking().Where(t => t.RecognizedAtUtc >= from && t.RecognizedAtUtc < to)
            .Select(t => new { t.CommissionAmount, t.TeacherAmount }).ToListAsync(ct);
        var payouts = (await db.TeacherPayouts.AsNoTracking().Where(p => p.RequestedAtUtc >= from && p.RequestedAtUtc < to)
            .Select(p => p.Status).ToListAsync(ct)).GroupBy(s => s.ToString()).ToDictionary(g => g.Key, g => g.Count());

        return new FinancialReportDto(from, to, lines, lines.Sum(l => l.Debit) == lines.Sum(l => l.Credit),
            payments.Count, payments.Sum(), refunds.Count, refunds.Sum(),
            commissions.Sum(c => c.CommissionAmount), commissions.Sum(c => c.TeacherAmount), payouts);
    }
}

// ───────────────────────── مستحقات المدرسين (FR-PAY-09، LSN-04) ─────────────────────────

public sealed record PayoutDto(
    Guid Id, Guid TeacherId, decimal Amount, string Currency, PayoutStatus Status, string? ProviderReference,
    string? FailureReason, int ItemCount, DateTime RequestedAtUtc, DateTime? PaidAtUtc);

internal static class PayoutViews
{
    public static PayoutDto ToDto(TeacherPayout p, int items) => new(
        p.Id, p.TeacherId, p.Amount, p.Currency, p.Status, p.ProviderReference, p.FailureReason, items,
        DateTime.SpecifyKind(p.RequestedAtUtc, DateTimeKind.Utc), p.PaidAtUtc is null ? null : DateTime.SpecifyKind(p.PaidAtUtc.Value, DateTimeKind.Utc));
}

/// <summary>
/// يُنشئ دفعات «معلقة» للمدرسين من المستحقات المعترف بها بعد مرور مهلة التسوية وبلا نزاع ولا استرداد يمس الجزء المستحق.
/// لا يحوّل أموالًا: التحويل الفعلي خارج المنصة حتى اعتماد خدمة التسوية لدى المزود (ADR-004).
/// </summary>
public sealed record GeneratePayoutsCommand : IRequest<IReadOnlyList<PayoutDto>>;

internal sealed class GeneratePayoutsHandler(
    IAppDbContext db, ICurrentUser current, IOptions<PaymentOptions> options, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<GeneratePayoutsCommand, IReadOnlyList<PayoutDto>>
{
    public async Task<IReadOnlyList<PayoutDto>> Handle(GeneratePayoutsCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        return await PayoutGenerator.RunAsync(db, options.Value, audit, userId, clock.GetUtcNow().UtcDateTime, null, ct);
    }
}

/// <summary>منطق توليد الدفعات المشترك بين الإدارة (كل المدرسين) والمدرس نفسه (طلب سحب من محفظته).</summary>
internal static class PayoutGenerator
{
    public static async Task<IReadOnlyList<PayoutDto>> RunAsync(
        IAppDbContext db, PaymentOptions o, IAuditLogger audit, Guid userId, DateTime now, Guid? teacherId, CancellationToken ct)
    {
        var cutoff = now.AddHours(-o.PayoutHoldHours);

        var taken = db.TeacherPayoutItems.Select(i => i.CommissionTransactionId);
        var query = db.CommissionTransactions.Where(t => t.RecognizedAtUtc <= cutoff && t.TeacherAmount > 0m && !taken.Contains(t.Id));
        if (teacherId is Guid only) query = query.Where(t => t.TeacherId == only);
        var candidates = await query.OrderBy(t => t.RecognizedAtUtc).Take(1000).ToListAsync(ct);
        if (candidates.Count == 0) return [];

        var bookingIds = candidates.Select(t => t.BookingId).ToList();
        var paymentIds = candidates.Select(t => t.PaymentId).ToList();
        var disputed = (await db.Bookings.AsNoTracking().Where(b => bookingIds.Contains(b.Id) && b.Status == BookingStatus.Disputed)
            .Select(b => b.Id).ToListAsync(ct)).ToHashSet(); // FR-LSN-04: النزاع يجمّد التسوية
        var payments = await db.Payments.AsNoTracking().Where(p => paymentIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);

        // رصيد مستحق المدرس لكل حجز من الدفتر نفسه: يعكس حصته من أي استرداد مؤكد بعد الاعتراف (ADR-011)
        var payableAccountId = await db.LedgerAccounts.AsNoTracking().Where(a => a.Code == LedgerCodes.TeacherPayable).Select(a => a.Id).FirstAsync(ct);
        var payableByBooking = (await db.LedgerEntries.AsNoTracking()
                .Where(e => e.AccountId == payableAccountId && e.BookingId != null && bookingIds.Contains((Guid)e.BookingId))
                .Select(e => new { e.BookingId, e.Credit, e.Debit }).ToListAsync(ct))
            .GroupBy(e => e.BookingId!.Value).ToDictionary(g => g.Key, g => g.Sum(e => e.Credit - e.Debit));

        // مؤهل: لا نزاع، ولا استرداد قيد المعالجة يمس الجزء المعترف به (مبلغه النهائي غير معروف بعد)
        var eligible = candidates
            .Select(t => (Tx: t, Payment: payments.GetValueOrDefault(t.PaymentId)))
            .Where(x => x.Payment is not null && !disputed.Contains(x.Tx.BookingId)
                && (x.Payment!.RefundReserved <= Money.Round(x.Payment.Amount - x.Tx.GrossAmount) || x.Payment.RefundReserved == x.Payment.RefundedAmount))
            .Select(x => (x.Tx, Amount: Money.Round(Math.Min(x.Tx.TeacherAmount, payableByBooking.GetValueOrDefault(x.Tx.BookingId)))))
            .Where(x => x.Amount > 0m)
            .ToList();

        HashSet<Guid>? withBank = null;
        if (o.RequireBankAccountForPayout)
        {
            var teacherIds = eligible.Select(x => x.Tx.TeacherId).Distinct().ToList();
            withBank = (await db.TeacherBankAccounts.AsNoTracking()
                .Where(a => teacherIds.Contains(a.TeacherId) && (!o.RequireVerifiedBankAccount || a.Status == BankVerificationStatus.Verified))
                .Select(a => a.TeacherId).ToListAsync(ct)).ToHashSet();
        }

        var created = new List<PayoutDto>();
        foreach (var group in eligible.GroupBy(x => x.Tx.TeacherId))
        {
            if (withBank is not null && !withBank.Contains(group.Key)) continue; // بلا IBAN موثّق: تبقى أرباحه متاحة حتى يُوثَّق
            var total = Money.Round(group.Sum(x => x.Amount));
            if (total < o.MinPayoutAmount || total <= 0m) continue;

            var payout = new TeacherPayout
            {
                TeacherId = group.Key, Amount = total, Currency = group.First().Tx.Currency, CreatedBy = userId, RequestedAtUtc = now
            };
            db.TeacherPayouts.Add(payout);
            foreach (var x in group)
                db.TeacherPayoutItems.Add(new TeacherPayoutItem
                {
                    PayoutId = payout.Id, BookingId = x.Tx.BookingId, CommissionTransactionId = x.Tx.Id, Amount = x.Amount
                });

            audit.Log("payout.created", nameof(TeacherPayout), payout.Id.ToString(), actorId: userId,
                after: new { payout.TeacherId, payout.Amount, Items = group.Count() });
            created.Add(PayoutViews.ToDto(payout, group.Count()));
        }

        await db.SaveChangesAsync(ct);
        return created;
    }
}

public sealed record ListPayoutsQuery(PayoutStatus? Status, Guid? TeacherId, int? Page, int? PageSize) : IRequest<PagedResult<PayoutDto>>;

internal sealed class ListPayoutsHandler(IAppDbContext db) : IRequestHandler<ListPayoutsQuery, PagedResult<PayoutDto>>
{
    public async Task<PagedResult<PayoutDto>> Handle(ListPayoutsQuery q, CancellationToken ct)
    {
        var (page, size) = Paging.Normalize(q.Page, q.PageSize);
        var query = db.TeacherPayouts.AsNoTracking().AsQueryable();
        if (q.Status is { } s) query = query.Where(p => p.Status == s);
        if (q.TeacherId is { } t) query = query.Where(p => p.TeacherId == t);

        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(p => p.RequestedAtUtc).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();
        var counts = (await db.TeacherPayoutItems.AsNoTracking().Where(i => ids.Contains(i.PayoutId)).Select(i => i.PayoutId).ToListAsync(ct))
            .GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());

        return new PagedResult<PayoutDto>(rows.Select(r => PayoutViews.ToDto(r, counts.GetValueOrDefault(r.Id))).ToList(), page, size, total);
    }
}

public enum PayoutAction { Processing, Paid, Failed, Retry, Hold, Release }

/// <summary>انتقالات التسوية (القسم 7.2). «Paid» لا يُقبل بلا مرجع تأكيد التحويل (FR-PAY-09).</summary>
public sealed record TransitionPayoutCommand(Guid Id, PayoutAction Action, string? ProviderReference, string? Reason) : IRequest<PayoutDto>;

public sealed class TransitionPayoutValidator : AbstractValidator<TransitionPayoutCommand>
{
    public TransitionPayoutValidator()
    {
        RuleFor(x => x.ProviderReference).NotEmpty().MaximumLength(100).When(x => x.Action == PayoutAction.Paid)
            .WithMessage("مرجع تأكيد التحويل إلزامي لتسجيل الدفع.");
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(300).When(x => x.Action is PayoutAction.Failed or PayoutAction.Hold);
    }
}

internal sealed class TransitionPayoutHandler(
    IAppDbContext db, ICurrentUser current, INotificationService notifications, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<TransitionPayoutCommand, PayoutDto>
{
    public async Task<PayoutDto> Handle(TransitionPayoutCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var payout = await db.TeacherPayouts.FirstOrDefaultAsync(p => p.Id == c.Id, ct) ?? throw AppException.NotFound();

        var target = c.Action switch
        {
            PayoutAction.Processing => PayoutStatus.Processing,
            PayoutAction.Paid => PayoutStatus.Paid,
            PayoutAction.Failed => PayoutStatus.Failed,
            PayoutAction.Hold => PayoutStatus.OnHold,
            _ => PayoutStatus.Pending // Retry/Release
        };

        if (c.Action == PayoutAction.Paid) payout.ProviderReference = c.ProviderReference!.Trim();
        if (c.Action == PayoutAction.Failed || c.Action == PayoutAction.Hold) payout.FailureReason = c.Reason!.Trim();
        if (c.Action is PayoutAction.Retry or PayoutAction.Release) payout.FailureReason = null;

        payout.MoveTo(target, now); // يرمي إن لم يسمح به جدول الانتقالات

        if (target == PayoutStatus.Paid)
        {
            // Dr مستحقات المدرسين = Cr رصيد المزود: المال خرج فعلًا بمرجع تأكيد
            await LedgerPoster.PostAsync(db, $"payout:{payout.Id:N}", LedgerTransactionType.PayoutPaid, now, payout.Currency,
                "تحويل مستحقات مدرس", [new(LedgerCodes.TeacherPayable, payout.Amount, 0m), new(LedgerCodes.ProviderClearing, 0m, payout.Amount)],
                ct, payoutId: payout.Id);
            notifications.Add(payout.TeacherId, "payout.paid", "تم تحويل مستحقاتك", $"تم تسجيل تحويل {payout.Amount:0.00} {payout.Currency}.");
        }

        audit.Log("payout.transition", nameof(TeacherPayout), payout.Id.ToString(), actorId: userId, after: new { Status = target.ToString() });
        await db.SaveChangesAsync(ct);
        await notifications.FlushOutboundAsync(ct);

        var items = await db.TeacherPayoutItems.AsNoTracking().CountAsync(i => i.PayoutId == payout.Id, ct);
        return PayoutViews.ToDto(payout, items);
    }
}

// ───────────────────────── ملخص مستحقات المدرس (GET /teacher/earnings) ─────────────────────────

public sealed record EarningItemDto(Guid BookingId, decimal Amount, RecognitionKind Kind, DateTime RecognizedAtUtc, string State);

public sealed record EarningsDto(
    string Currency, decimal Holding, decimal Available, decimal InPayout, decimal Paid, IReadOnlyList<EarningItemDto> Items);

/// <summary>الفلاتر تقيّد قائمة البنود فقط؛ الإجماليات تبقى على كل أرباح المدرس (آخر 500 بند).</summary>
public sealed record TeacherEarningsQuery(string? State = null, DateOnly? From = null, DateOnly? To = null) : IRequest<EarningsDto>;

public sealed class TeacherEarningsValidator : AbstractValidator<TeacherEarningsQuery>
{
    private static readonly string[] States = ["holding", "available", "in_payout", "paid"];
    public TeacherEarningsValidator()
    {
        RuleFor(x => x.State).Must(s => s is null || States.Contains(s)).WithMessage("حالة غير معروفة.");
        RuleFor(x => x).Must(x => x.From is null || x.To is null || x.From <= x.To).WithMessage("تاريخ البداية بعد تاريخ النهاية.");
    }
}

internal sealed class TeacherEarningsHandler(IAppDbContext db, ICurrentUser current, IOptions<PaymentOptions> options, TimeProvider clock)
    : IRequestHandler<TeacherEarningsQuery, EarningsDto>
{
    public async Task<EarningsDto> Handle(TeacherEarningsQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var cutoff = clock.GetUtcNow().UtcDateTime.AddHours(-options.Value.PayoutHoldHours);

        var txs = await db.CommissionTransactions.AsNoTracking().Where(t => t.TeacherId == userId)
            .OrderByDescending(t => t.RecognizedAtUtc).Take(500).ToListAsync(ct);
        var ids = txs.Select(t => t.Id).ToList();

        var links = await (from i in db.TeacherPayoutItems.AsNoTracking()
                           join p in db.TeacherPayouts.AsNoTracking() on i.PayoutId equals p.Id
                           where ids.Contains(i.CommissionTransactionId)
                           select new { i.CommissionTransactionId, p.Status }).ToListAsync(ct);
        var status = links.ToDictionary(l => l.CommissionTransactionId, l => l.Status);

        string StateOf(CommissionTransaction t) => status.TryGetValue(t.Id, out var s)
            ? (s == PayoutStatus.Paid ? "paid" : "in_payout")
            : (t.RecognizedAtUtc <= cutoff ? "available" : "holding");

        var items = txs.Select(t => new EarningItemDto(t.BookingId, t.TeacherAmount, t.Kind,
            DateTime.SpecifyKind(t.RecognizedAtUtc, DateTimeKind.Utc), StateOf(t))).ToList();

        decimal Sum(string s) => items.Where(i => i.State == s).Sum(i => i.Amount);
        var shown = items.Where(i => (q.State is null || i.State == q.State)
            && (q.From is null || DateOnly.FromDateTime(Riyadh.ToLocal(i.RecognizedAtUtc)) >= q.From)
            && (q.To is null || DateOnly.FromDateTime(Riyadh.ToLocal(i.RecognizedAtUtc)) <= q.To)).ToList();
        return new EarningsDto(Money.Sar, Sum("holding"), Sum("available"), Sum("in_payout"), Sum("paid"), shown);
    }
}

// ───────────────────────── المطابقة اليومية (FR-PAY-14) ─────────────────────────

public sealed record ReconciliationRunDto(
    Guid Id, DateOnly RunDate, string Provider, int MatchedCount, int MismatchCount, ReconciliationStatus Status, string? Details, DateTime CreatedAtUtc);

public sealed record RunReconciliationCommand(DateOnly Date) : IRequest<ReconciliationRunDto>;

/// <summary>
/// يقارن عمليات المزود في يوم الرياض بسجلاتنا: وجود، حالة، مبلغ، مجموع المسترد؛ ويتحقق من توازن الدفتر كله.
/// رصيد قاعدة البيانات ليس بديلًا عن الأموال الفعلية لدى المزود: التقرير يكشف الفروق ولا «يصلحها».
/// </summary>
internal sealed class RunReconciliationHandler(
    IAppDbContext db, IPaymentGateway gateway, ICurrentUser current, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<RunReconciliationCommand, ReconciliationRunDto>
{
    public async Task<ReconciliationRunDto> Handle(RunReconciliationCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var from = Riyadh.ToUtc(c.Date, TimeOnly.MinValue);
        var to = from.AddDays(1);

        IReadOnlyList<ProviderPayment> remote;
        try { remote = await gateway.ListPaymentsAsync(from, to, ct); }
        catch (PaymentProviderException)
        {
            return await SaveAsync(c.Date, 0, 0, ReconciliationStatus.Failed, "provider_unreachable", userId, now, ct);
        }

        var mismatches = new List<object>();
        var matched = 0;

        var remoteIds = remote.Select(r => r.Id).ToHashSet();
        var remoteInvoices = remote.Where(r => r.InvoiceId != null).Select(r => r.InvoiceId!).ToHashSet();

        foreach (var r in remote.Where(r => r.Status is ProviderPaymentStatus.Paid or ProviderPaymentStatus.Captured or ProviderPaymentStatus.Refunded))
        {
            var ours = await db.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.ProviderPaymentId == r.Id
                || (r.InvoiceId != null && p.ProviderReference == r.InvoiceId), ct);

            if (ours is null) { mismatches.Add(new { Kind = "unknown_at_platform", ProviderPaymentId = r.Id }); continue; }
            if (!PaymentStateMachine.HoldsMoney(ours.Status)) { mismatches.Add(new { Kind = "not_succeeded_at_platform", PaymentId = ours.Id, ProviderPaymentId = r.Id }); continue; }
            if (MinorUnits.ToMinor(ours.Amount) != r.AmountMinor || !string.Equals(ours.Currency, r.Currency, StringComparison.OrdinalIgnoreCase))
            { mismatches.Add(new { Kind = "amount_mismatch", PaymentId = ours.Id, ProviderPaymentId = r.Id }); continue; }
            if (MinorUnits.ToMinor(ours.RefundedAmount) != r.RefundedMinor)
            { mismatches.Add(new { Kind = "refunded_total_mismatch", PaymentId = ours.Id, ProviderPaymentId = r.Id }); continue; }
            matched++;
        }

        var paidHere = await db.Payments.AsNoTracking()
            .Where(p => p.PaidAtUtc != null && p.PaidAtUtc >= from && p.PaidAtUtc < to).ToListAsync(ct);
        foreach (var p in paidHere)
            if (!(p.ProviderPaymentId != null && remoteIds.Contains(p.ProviderPaymentId))
                && !(p.ProviderReference != null && remoteInvoices.Contains(p.ProviderReference)))
                mismatches.Add(new { Kind = "missing_at_provider", PaymentId = p.Id });

        // سلامة الدفتر: مجموع المدين = مجموع الدائن عبر كل المعاملات
        var all = await db.LedgerEntries.AsNoTracking().Select(e => new { e.Debit, e.Credit }).ToListAsync(ct);
        if (all.Sum(e => e.Debit) != all.Sum(e => e.Credit)) mismatches.Add(new { Kind = "ledger_unbalanced" });

        var details = mismatches.Count == 0 ? null : JsonSerializer.Serialize(mismatches.Take(200));
        return await SaveAsync(c.Date, matched, mismatches.Count,
            mismatches.Count == 0 ? ReconciliationStatus.Clean : ReconciliationStatus.Mismatches, details, userId, now, ct);
    }

    private async Task<ReconciliationRunDto> SaveAsync(
        DateOnly date, int matched, int mismatches, ReconciliationStatus status, string? details, Guid userId, DateTime now, CancellationToken ct)
    {
        var run = new ReconciliationRun
        {
            RunDate = date, Provider = gateway.Name, MatchedCount = matched, MismatchCount = mismatches, Status = status,
            Details = details is { Length: > 3900 } ? details[..3900] : details, RunBy = userId, CreatedAtUtc = now
        };
        db.ReconciliationRuns.Add(run);
        audit.Log("reconciliation.run", nameof(ReconciliationRun), run.Id.ToString(), actorId: userId,
            after: new { date, matched, mismatches, Status = status.ToString() });
        await db.SaveChangesAsync(ct);
        return ReconView.ToDto(run);
    }
}

internal static class ReconView
{
    public static ReconciliationRunDto ToDto(ReconciliationRun r) =>
        new(r.Id, r.RunDate, r.Provider, r.MatchedCount, r.MismatchCount, r.Status, r.Details, DateTime.SpecifyKind(r.CreatedAtUtc, DateTimeKind.Utc));
}

public sealed record ListReconciliationRunsQuery(int? Page, int? PageSize) : IRequest<PagedResult<ReconciliationRunDto>>;

internal sealed class ListReconciliationRunsHandler(IAppDbContext db) : IRequestHandler<ListReconciliationRunsQuery, PagedResult<ReconciliationRunDto>>
{
    public async Task<PagedResult<ReconciliationRunDto>> Handle(ListReconciliationRunsQuery q, CancellationToken ct)
    {
        var (page, size) = Paging.Normalize(q.Page, q.PageSize);
        var total = await db.ReconciliationRuns.CountAsync(ct);
        var rows = await db.ReconciliationRuns.AsNoTracking().OrderByDescending(r => r.CreatedAtUtc).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PagedResult<ReconciliationRunDto>(rows.Select(ReconView.ToDto).ToList(), page, size, total);
    }
}
