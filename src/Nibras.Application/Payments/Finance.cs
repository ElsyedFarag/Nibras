using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Bookings;
using Nibras.Application.Common;
using Nibras.Domain.Bookings;
using Nibras.Domain.Common;
using Nibras.Domain.Payments;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Payments;

/// <summary>
/// ترحيل قيود الدفتر المزدوج. كل أثر مالي له مفتاح فريد (payment:{id} ...) فلا يتكرر مهما تكررت الاستدعاءات (FR-PAY-03/08).
/// القيود للإضافة فقط (يفرضها DbContext) والتصحيح بقيد عكسي (FR-PAY-11).
/// </summary>
internal static class LedgerPoster
{
    public static async Task<bool> PostAsync(
        IAppDbContext db, string key, LedgerTransactionType type, DateTime now, string currency, string description,
        IReadOnlyList<LedgerLine> lines, CancellationToken ct,
        Guid? bookingId = null, Guid? paymentId = null, Guid? refundId = null, Guid? payoutId = null)
    {
        var used = lines.Where(l => l.Debit + l.Credit > 0m).ToList();
        if (used.Count == 0) return false;
        if (!LedgerRules.IsBalanced(used, out var problem)) throw new InvalidOperationException(problem);

        if (db.LedgerTransactions.Local.Any(t => t.UniqueKey == key)
            || await db.LedgerTransactions.AnyAsync(t => t.UniqueKey == key, ct)) return false;

        var codes = used.Select(l => l.AccountCode).Distinct().ToList();
        var accounts = await db.LedgerAccounts.AsNoTracking().Where(a => codes.Contains(a.Code))
            .ToDictionaryAsync(a => a.Code, a => a.Id, ct);
        foreach (var c in codes)
            if (!accounts.ContainsKey(c)) throw new InvalidOperationException($"Ledger account {c} is not seeded.");

        var tx = new LedgerTransaction
        {
            Type = type, UniqueKey = key, BookingId = bookingId, PaymentId = paymentId, RefundId = refundId, PayoutId = payoutId,
            Currency = currency, Description = description, CreatedAtUtc = now
        };
        db.LedgerTransactions.Add(tx);
        foreach (var l in used)
            db.LedgerEntries.Add(new LedgerEntry
            {
                TransactionId = tx.Id, AccountId = accounts[l.AccountCode], Debit = Money.Round(l.Debit), Credit = Money.Round(l.Credit),
                Currency = currency, BookingId = bookingId, CreatedAtUtc = now
            });
        return true;
    }

    /// <summary>رصيد حساب لحجز معيّن (دائن − مدين)، يشمل القيود المضافة ولم تُحفظ بعد.</summary>
    public static async Task<decimal> BookingCreditBalanceAsync(IAppDbContext db, string accountCode, Guid bookingId, CancellationToken ct)
    {
        var accountId = await db.LedgerAccounts.AsNoTracking().Where(a => a.Code == accountCode).Select(a => a.Id).FirstAsync(ct);
        var saved = await db.LedgerEntries.AsNoTracking().Where(e => e.BookingId == bookingId && e.AccountId == accountId).ToListAsync(ct);
        var ids = saved.Select(e => e.Id).ToHashSet();
        var pending = db.LedgerEntries.Local.Where(e => e.BookingId == bookingId && e.AccountId == accountId && !ids.Contains(e.Id));
        return saved.Concat(pending).Sum(e => e.Credit - e.Debit);
    }
}

internal static class CommissionResolver
{
    /// <summary>القاعدة الفعالة بالتاريخ والنمط؛ وإلا النسبة الافتراضية من الإعداد (15% للتخطيط، غير معتمدة).</summary>
    public static async Task<(decimal Rate, Guid? RuleId)> ResolveAsync(
        IAppDbContext db, PaymentOptions options, LessonMode mode, DateTime now, CancellationToken ct)
    {
        var rules = await db.CommissionRules.AsNoTracking().Where(r => r.IsActive && r.EffectiveFromUtc <= now).ToListAsync(ct);
        var rule = rules.Where(r => r.Covers(mode, now)).OrderByDescending(r => r.AppliesTo != null)
            .ThenByDescending(r => r.EffectiveFromUtc).FirstOrDefault();
        return rule is null ? (options.DefaultCommissionRate, null) : (rule.Rate, rule.Id);
    }
}

/// <summary>التسوية المالية المرتبطة بدورة حياة الحجز. تعمل فقط عند وجود دفعة مؤكدة؛ وإلا (حجوزات قبل المرحلة 5) لا أثر مالي.</summary>
internal static class Settlement
{
    public static async Task StampCommissionAsync(IAppDbContext db, PaymentOptions options, Booking b, DateTime now, CancellationToken ct)
    {
        var (rate, ruleId) = await CommissionResolver.ResolveAsync(db, options, b.Mode, now, ct);
        var br = CommissionCalculator.Calculate(new Money(b.PriceSnapshot, b.Currency), new Money(b.TravelFeeSnapshot, b.Currency), rate);
        b.CommissionRateSnapshot = rate;
        b.CommissionAmountSnapshot = br.Commission.Amount;
        b.TeacherAmountSnapshot = br.TeacherAmount.Amount;
        b.CommissionRuleId = ruleId;
    }

    public static Task<Payment?> FindHeldPaymentAsync(IAppDbContext db, Guid bookingId, CancellationToken ct) =>
        db.Payments.Where(p => p.BookingId == bookingId && !p.IsDuplicate
                && (p.Status == PaymentStatus.Succeeded || p.Status == PaymentStatus.PartiallyRefunded || p.Status == PaymentStatus.Refunded))
            .FirstOrDefaultAsync(ct)!;

    /// <summary>اكتمال الحجز: يُعترف بالعمولة ومستحق المدرس مرة واحدة (قيد فريد على BookingId).</summary>
    public static async Task OnCompletedAsync(IAppDbContext db, PaymentOptions options, Booking b, DateTime now, CancellationToken ct)
    {
        var payment = await FindHeldPaymentAsync(db, b.Id, ct);
        if (payment is null) return;

        await RecognizeAsync(db, options, b, payment, RecognitionKind.Completed,
            new Money(b.PriceSnapshot, b.Currency), new Money(b.TravelFeeSnapshot, b.Currency), now, ct);
    }

    /// <summary>
    /// إلغاء حجز مؤكد مدفوع: يُنشأ استرداد تلقائي بالمبلغ الذي حسبته السياسة (يُنفَّذ لاحقًا ولا يُعد مكتملًا إلا بتأكيد المزود)،
    /// ويُعترف بالجزء المحتجز (إلغاء الطالب المتأخر) كعمولة ومستحق للمدرس إن سمح الإعداد.
    /// </summary>
    public static async Task<Refund?> OnCancelledAsync(
        IAppDbContext db, PaymentOptions options, Booking b, bool byTeacher, RefundDecision? decision, Guid actor, DateTime now, CancellationToken ct)
    {
        var payment = await FindHeldPaymentAsync(db, b.Id, ct);
        if (payment is null || decision is null) return null;

        Refund? refund = null;
        var amount = decision.Total.Amount;
        if (amount > 0m)
        {
            if (!payment.TryReserveRefund(amount, now))
                throw AppException.Of(409, ErrorCodes.RefundExceedsPayment, "مبلغ الاسترداد يتجاوز المبلغ القابل للاسترداد.");

            refund = new Refund
            {
                PaymentId = payment.Id, BookingId = b.Id, Amount = amount, Currency = payment.Currency, Kind = RefundKind.Policy,
                Reason = byTeacher ? "booking_cancelled_by_teacher" : "booking_cancelled_by_student",
                IdempotencyKey = $"cancel:{b.Id:N}", RequestedBy = actor, CreatedAtUtc = now, UpdatedAtUtc = now
            };
            refund.MoveTo(RefundStatus.Approved, now); // معتمد بالسياسة
            db.Refunds.Add(refund);
        }

        var retainedLesson = Money.Round(b.PriceSnapshot - decision.LessonRefund.Amount);
        if (!byTeacher && retainedLesson > 0m)
        {
            if (options.RetainLateCancellationForTeacher)
                await RecognizeAsync(db, options, b, payment, RecognitionKind.LateCancellation,
                    new Money(retainedLesson, b.Currency), Money.Zero(b.Currency), now, ct);
            else
            {
                payment.NeedsReview = true;
                payment.ReviewReason = "late_cancellation_retained_amount_unassigned";
            }
        }

        return refund;
    }

    /// <summary>
    /// عدم حضور الطالب (القسم 5): لا استرداد. يُعترف بالسعر ورسوم الانتقال كاملين كعمولة ومستحق للمدرس
    /// (المدرس انتظر ولا يُحرم). إن عُطِّل الاحتفاظ بالإعداد يُوسم للمراجعة المالية بدل الاعتراف الآلي.
    /// </summary>
    public static async Task OnStudentNoShowAsync(IAppDbContext db, PaymentOptions options, Booking b, DateTime now, CancellationToken ct)
    {
        var payment = await FindHeldPaymentAsync(db, b.Id, ct);
        if (payment is null) return;

        if (options.RetainLateCancellationForTeacher)
            await RecognizeAsync(db, options, b, payment, RecognitionKind.NoShow,
                new Money(b.PriceSnapshot, b.Currency), new Money(b.TravelFeeSnapshot, b.Currency), now, ct);
        else
        {
            payment.NeedsReview = true;
            payment.ReviewReason = "student_no_show_retained_amount_unassigned";
        }
    }

    public static async Task RecognizeAsync(
        IAppDbContext db, PaymentOptions options, Booking b, Payment payment, RecognitionKind kind,
        Money lesson, Money travel, DateTime now, CancellationToken ct)
    {
        if (db.CommissionTransactions.Local.Any(t => t.BookingId == b.Id)
            || await db.CommissionTransactions.AnyAsync(t => t.BookingId == b.Id, ct)) return;

        var rate = b.CommissionRateSnapshot ?? (await CommissionResolver.ResolveAsync(db, options, b.Mode, now, ct)).Rate;
        var br = CommissionCalculator.Calculate(lesson, travel, rate);

        db.CommissionTransactions.Add(new CommissionTransaction
        {
            BookingId = b.Id, PaymentId = payment.Id, TeacherId = b.TeacherId, Kind = kind,
            LessonAmount = br.Lesson.Amount, TravelAmount = br.Travel.Amount, GrossAmount = br.Gross.Amount, RateSnapshot = rate,
            CommissionAmount = br.Commission.Amount, TeacherAmount = br.TeacherAmount.Amount, Currency = b.Currency,
            RecognizedAtUtc = now, CreatedAtUtc = now
        });

        // Dr أموال العملاء المحتجزة = Cr مستحقات المدرسين + Cr إيراد العمولة
        await LedgerPoster.PostAsync(db, $"recognition:{b.Id:N}", LedgerTransactionType.SettlementRecognized, now, b.Currency,
            kind switch
            {
                RecognitionKind.Completed => "الاعتراف بالعمولة عند الاكتمال",
                RecognitionKind.NoShow => "الاعتراف بالمبلغ المحتجز عند عدم حضور الطالب",
                _ => "الاعتراف بالجزء المحتجز عند الإلغاء المتأخر"
            },
            [
                new(LedgerCodes.FundsHeld, br.Gross.Amount, 0m),
                new(LedgerCodes.TeacherPayable, 0m, br.TeacherAmount.Amount),
                new(LedgerCodes.CommissionRevenue, 0m, br.Commission.Amount)
            ], ct, bookingId: b.Id, paymentId: payment.Id);
    }

    public static async Task CancelPendingPaymentsAsync(IAppDbContext db, Guid bookingId, string reason, DateTime now, CancellationToken ct)
    {
        var pending = await db.Payments.Where(p => p.BookingId == bookingId && p.Status == PaymentStatus.Pending).ToListAsync(ct);
        foreach (var p in pending)
            db.PaymentStatusHistory.Add(p.MoveTo(PaymentStatus.Cancelled, reason, now));
    }
}

/// <summary>إتمام استرداد بعد تأكيد المزود: حالة الاسترداد والدفعة والدفتر في وحدة عمل واحدة يحفظها المستدعي.</summary>
internal static class RefundCompletion
{
    public static async Task CompleteAsync(
        IAppDbContext db, INotificationService notifications, IAuditLogger audit,
        Payment payment, Refund refund, string? providerReference, DateTime now, CancellationToken ct)
    {
        refund.ProviderReference = providerReference;
        refund.MoveTo(RefundStatus.Succeeded, now);

        payment.RefundedAmount = Money.Round(payment.RefundedAmount + refund.Amount);
        payment.UpdatedAtUtc = now;
        payment.Version++;

        var target = payment.RefundedAmount >= payment.Amount ? PaymentStatus.Refunded : PaymentStatus.PartiallyRefunded;
        if (payment.Status != target)
            db.PaymentStatusHistory.Add(payment.MoveTo(target, $"refund:{refund.Id:N}", now));

        await PostRefundLedgerAsync(db, payment, refund, now, ct);

        audit.Log("refund.completed", nameof(Refund), refund.Id.ToString(),
            after: new { refund.PaymentId, refund.BookingId, refund.Amount, refund.Kind });

        var studentId = await db.Bookings.AsNoTracking().Where(b => b.Id == refund.BookingId).Select(b => (Guid?)b.StudentId).FirstOrDefaultAsync(ct);
        if (studentId is Guid sid)
            notifications.Add(sid, "payment.refunded", "تم استرداد مبلغ",
                $"تم استرداد {refund.Amount:0.00} {refund.Currency} إلى وسيلة الدفع الأصلية.", refund.BookingId);
    }

    private static async Task PostRefundLedgerAsync(IAppDbContext db, Payment payment, Refund refund, DateTime now, CancellationToken ct)
    {
        var held = Math.Max(0m, await LedgerPoster.BookingCreditBalanceAsync(db, LedgerCodes.FundsHeld, refund.BookingId, ct));
        var fromHeld = Math.Min(refund.Amount, held);
        var rest = Money.Round(refund.Amount - fromHeld);

        var lines = new List<LedgerLine> { new(LedgerCodes.ProviderClearing, 0m, refund.Amount) };
        if (fromHeld > 0m) lines.Add(new(LedgerCodes.FundsHeld, fromHeld, 0m));

        if (rest > 0m)
        {
            // استرداد بعد الاعتراف بالعمولة: عكس تناسبي لحصة العمولة والباقي من مستحق المدرس (ADR-004)
            var tx = await db.CommissionTransactions.AsNoTracking().FirstOrDefaultAsync(t => t.BookingId == refund.BookingId, ct)
                     ?? db.CommissionTransactions.Local.FirstOrDefault(t => t.BookingId == refund.BookingId);
            var commissionShare = tx is null || tx.GrossAmount <= 0m ? 0m : Money.Round(rest * tx.CommissionAmount / tx.GrossAmount);
            if (commissionShare > 0m) lines.Add(new(LedgerCodes.CommissionRevenue, commissionShare, 0m));
            lines.Add(new(LedgerCodes.TeacherPayable, Money.Round(rest - commissionShare), 0m));
        }

        await LedgerPoster.PostAsync(db, $"refund:{refund.Id:N}", LedgerTransactionType.RefundPaid, now, refund.Currency,
            "استرداد مؤكد من المزود", lines, ct, bookingId: refund.BookingId, paymentId: payment.Id, refundId: refund.Id);
    }
}
