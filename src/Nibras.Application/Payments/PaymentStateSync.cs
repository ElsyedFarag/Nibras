using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Bookings;
using Nibras.Domain.Bookings;
using Nibras.Domain.Teachers;
using Nibras.Domain.Common;
using Nibras.Domain.Payments;

namespace Nibras.Application.Payments;

public enum SyncOutcome { NoChange, Succeeded, Failed, Cancelled, Refunded, Mismatch, Anomaly }

public sealed record SyncResult(SyncOutcome Outcome, Guid? QueuedRefundId = null, string? Note = null);

/// <summary>
/// مواءمة حالة دفعتنا مع حالة المزود. الحالة تُشتق من لقطة المزود الحالية وليس من نوع الإشعار،
/// فيتحمّل التكرار والتأخر والخروج عن الترتيب (القسم B). لا يحفظ: يحفظ المستدعي كل الأثر في معاملة واحدة.
/// </summary>
internal sealed class PaymentStateSync(
    IAppDbContext db, IFieldCipher cipher, IAuditLogger audit, INotificationService notifications)
{
    public async Task<SyncResult> ApplyAsync(Payment payment, ProviderPayment provider, DateTime now, CancellationToken ct)
    {
        var holdsMoney = provider.Status is ProviderPaymentStatus.Paid or ProviderPaymentStatus.Captured or ProviderPaymentStatus.Refunded;

        // FR-PAY-02: المبلغ والعملة ومعرّف الطلب يُتحقق منها قبل أي أثر
        if (holdsMoney && !Matches(payment, provider))
        {
            payment.NeedsReview = true;
            payment.ReviewReason = "amount_or_currency_mismatch";
            payment.UpdatedAtUtc = now;
            audit.Log("payment.mismatch", nameof(Payment), payment.Id.ToString(),
                after: new { ExpectedMinor = MinorUnits.ToMinor(payment.Amount), payment.Currency, ProviderMinor = provider.AmountMinor, ProviderCurrency = provider.Currency });
            return new SyncResult(SyncOutcome.Mismatch, null, "amount_or_currency_mismatch");
        }

        Guid? queued = null;
        var outcome = SyncOutcome.NoChange;

        if (holdsMoney && payment.Status is PaymentStatus.Pending or PaymentStatus.Failed or PaymentStatus.Cancelled)
        {
            queued = await SucceedAsync(payment, provider, now, ct);
            outcome = SyncOutcome.Succeeded;
        }

        switch (provider.Status)
        {
            case ProviderPaymentStatus.Failed when payment.Status == PaymentStatus.Pending:
                payment.ProviderPaymentId ??= provider.Id;
                payment.FailureReason = "provider_failed";
                db.PaymentStatusHistory.Add(payment.MoveTo(PaymentStatus.Failed, "provider_failed", now));
                await NotifyStudentAsync(payment, "payment.failed", "فشلت عملية الدفع", "لم تكتمل عملية الدفع. يمكنك المحاولة مجددًا خلال مهلة الدفع.", ct);
                audit.Log("payment.failed", nameof(Payment), payment.Id.ToString());
                outcome = SyncOutcome.Failed;
                break;

            case ProviderPaymentStatus.Voided when payment.Status == PaymentStatus.Pending:
                db.PaymentStatusHistory.Add(payment.MoveTo(PaymentStatus.Cancelled, "provider_voided", now));
                outcome = SyncOutcome.Cancelled;
                break;
        }

        if (PaymentStateMachine.HoldsMoney(payment.Status) && holdsMoney)
        {
            var refunded = await SyncRefundsAsync(payment, provider, now, ct);
            if (refunded == SyncOutcome.Anomaly) outcome = SyncOutcome.Anomaly;
            else if (refunded == SyncOutcome.Refunded && outcome == SyncOutcome.NoChange) outcome = SyncOutcome.Refunded;
        }

        return new SyncResult(outcome, queued);
    }

    private static bool Matches(Payment p, ProviderPayment pp) =>
        pp.AmountMinor == MinorUnits.ToMinor(p.Amount)
        && string.Equals(pp.Currency, p.Currency, StringComparison.OrdinalIgnoreCase);

    private async Task<Guid?> SucceedAsync(Payment payment, ProviderPayment provider, DateTime now, CancellationToken ct)
    {
        var otherHoldsMoney = await db.Payments.AnyAsync(p => p.BookingId == payment.BookingId && p.Id != payment.Id && !p.IsDuplicate
            && (p.Status == PaymentStatus.Succeeded || p.Status == PaymentStatus.PartiallyRefunded || p.Status == PaymentStatus.Refunded), ct);

        payment.ProviderPaymentId = provider.Id; // محاولة سابقة فاشلة على الفاتورة نفسها قد تكون سجلت معرّفًا آخر؛ المعرّف الدافع هو المرجع للاسترداد
        payment.IsDuplicate = otherHoldsMoney;
        payment.FailureReason = null;
        payment.PaidAtUtc = now;
        db.PaymentStatusHistory.Add(payment.MoveTo(PaymentStatus.Succeeded, "provider_paid", now));

        // Dr رصيد المزود = Cr أموال العملاء المحتجزة
        await LedgerPoster.PostAsync(db, $"payment:{payment.Id:N}", LedgerTransactionType.PaymentReceived, now, payment.Currency,
            "دفعة مؤكدة من المزود",
            [new(LedgerCodes.ProviderClearing, payment.Amount, 0m), new(LedgerCodes.FundsHeld, 0m, payment.Amount)], ct,
            bookingId: payment.BookingId, paymentId: payment.Id);

        var booking = await db.Bookings.FirstAsync(b => b.Id == payment.BookingId, ct);

        if (!otherHoldsMoney && booking.Status == BookingStatus.PendingPayment)
        {
            await BookingConfirmation.ApplyAsync(db, cipher, booking, now, ct);

            // الدفعات المعلقة الأخرى لهذا الحجز تُلغى؛ إن دُفعت لاحقًا تُسترد كمكررة
            var others = await db.Payments.Where(p => p.BookingId == booking.Id && p.Id != payment.Id && p.Status == PaymentStatus.Pending).ToListAsync(ct);
            foreach (var o in others) db.PaymentStatusHistory.Add(o.MoveTo(PaymentStatus.Cancelled, "booking_paid_by_other_payment", now));

            audit.Log("booking.confirmed", nameof(Booking), booking.Id.ToString(), after: new { PaymentId = payment.Id });
            audit.Log("payment.succeeded", nameof(Payment), payment.Id.ToString());
            notifications.Add(booking.StudentId, "booking.confirmed", "تم تأكيد الحجز",
                booking.Mode == LessonMode.Online
                    ? "تم الدفع وتأكيد حجزك. يظهر رابط الحصة الأونلاين في صفحة حجوزاتك قبل الموعد بـ 15 دقيقة."
                    : "تم الدفع وتأكيد حجزك.", booking.Id);
            notifications.Add(booking.TeacherId, "booking.confirmed", "حجز مؤكد", "تم دفع قيمة حجز جديد وتأكيده.", booking.Id);
            return null;
        }

        // دفعة متأخرة (الحجز لم يعد قابلًا للدفع) أو مكررة: المال وصل فعلًا فيُسترد كاملًا تلقائيًا (القسم B)
        var kind = otherHoldsMoney ? RefundKind.DuplicatePayment : RefundKind.LatePayment;
        payment.NeedsReview = true;
        payment.ReviewReason = otherHoldsMoney ? "duplicate_payment_for_booking" : "payment_received_for_non_payable_booking";

        payment.TryReserveRefund(payment.Amount, now);
        var refund = new Refund
        {
            PaymentId = payment.Id, BookingId = payment.BookingId, Amount = payment.Amount, Currency = payment.Currency, Kind = kind,
            Reason = payment.ReviewReason, IdempotencyKey = $"auto:{payment.Id:N}", CreatedAtUtc = now, UpdatedAtUtc = now
        };
        refund.MoveTo(RefundStatus.Approved, now);
        db.Refunds.Add(refund);

        audit.Log("payment.succeeded_unusable", nameof(Payment), payment.Id.ToString(), after: new { Kind = kind.ToString(), BookingStatus = booking.Status.ToString() });
        await NotifyStudentAsync(payment, "payment.auto_refund", "سيُسترد مبلغك",
            "وصلنا دفعك بعد أن لم يعد الحجز متاحًا، وسيُسترد المبلغ كاملًا.", ct);
        return refund.Id;
    }

    /// <summary>
    /// مواءمة المسترد: يُكمل استردادات قيد المعالجة التي يغطيها مجموع المزود، وما زاد دون تفسير (استرداد من لوحة المزود)
    /// يُسجَّل استردادًا خارجيًا ويُرفع للمراجعة. نقص مجموع المزود عما سجلناه حالة شاذة تُرفع للمراجعة ولا يُعدَّل فيها شيء.
    /// </summary>
    private async Task<SyncOutcome> SyncRefundsAsync(Payment payment, ProviderPayment provider, DateTime now, CancellationToken ct)
    {
        var known = MinorUnits.ToMinor(payment.RefundedAmount);
        var seen = provider.RefundedMinor;

        if (seen < known)
        {
            payment.NeedsReview = true;
            payment.ReviewReason = "provider_refunded_total_below_recorded";
            audit.Log("payment.refund_anomaly", nameof(Payment), payment.Id.ToString(), after: new { RecordedMinor = known, ProviderMinor = seen });
            return SyncOutcome.Anomaly;
        }

        if (seen == known) return SyncOutcome.NoChange;

        var delta = seen - known;
        var open = await db.Refunds.Where(r => r.PaymentId == payment.Id && (r.Status == RefundStatus.Approved || r.Status == RefundStatus.Processing))
            .OrderBy(r => r.CreatedAtUtc).ToListAsync(ct);

        foreach (var r in open)
        {
            var minor = MinorUnits.ToMinor(r.Amount);
            if (minor > delta) break;
            await RefundCompletion.CompleteAsync(db, notifications, audit, payment, r, provider.Id, now, ct);
            delta -= minor;
        }

        if (delta > 0)
        {
            var external = new Refund
            {
                PaymentId = payment.Id, BookingId = payment.BookingId, Amount = MinorUnits.FromMinor(delta), Currency = payment.Currency,
                Kind = RefundKind.ExternalDetected, Reason = "refund_detected_at_provider", IdempotencyKey = $"ext:{payment.Id:N}:{seen}",
                CreatedAtUtc = now, UpdatedAtUtc = now
            };
            payment.TryReserveRefund(external.Amount, now);
            external.MoveTo(RefundStatus.Approved, now);
            db.Refunds.Add(external);
            await RefundCompletion.CompleteAsync(db, notifications, audit, payment, external, provider.Id, now, ct);
            payment.NeedsReview = true;
            payment.ReviewReason = "refund_performed_outside_platform";
        }

        return SyncOutcome.Refunded;
    }

    private async Task NotifyStudentAsync(Payment payment, string type, string title, string body, CancellationToken ct)
    {
        var studentId = await db.Bookings.AsNoTracking().Where(b => b.Id == payment.BookingId).Select(b => (Guid?)b.StudentId).FirstOrDefaultAsync(ct);
        if (studentId is Guid id) notifications.Add(id, type, title, body, payment.BookingId);
    }
}
