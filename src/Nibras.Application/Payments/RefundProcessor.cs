using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Domain.Payments;

namespace Nibras.Application.Payments;

public enum RefundProcessOutcome { NotOpen, Deferred, Completed, RetryLater, Failed, NeedsReview }

/// <summary>
/// تنفيذ الاسترداد لدى المزود بخطوتين آمنتين (FR-PAY-07، القسم E):
/// 1) حفظ نية الاسترداد (Processing) قبل أي نداء للمزود؛ 2) النداء؛ 3) حفظ النتيجة.
/// إن نجح المزود وفشل الحفظ (أو انقطعت العملية) يبقى الاسترداد Processing، وعند إعادة المحاولة يُسأل المزود أولًا
/// عن مجموع المسترد فلا يُرسَل استرداد ثانٍ؛ وتكتمل الحالة محليًا إن كان المزود قد استرد فعلًا.
/// لم يُتحقق من دعم المزود لمفتاح Idempotency في الاسترداد، فالحماية من التكرار هنا لا تعتمد عليه.
/// </summary>
public interface IRefundProcessor
{
    Task<RefundProcessOutcome> ProcessAsync(Guid refundId, CancellationToken ct);

    /// <summary>محاولة آمنة لا ترمي (لمسارات لا يجوز أن تفشل بسبب المزود).</summary>
    Task<RefundProcessOutcome> TryProcessAsync(Guid refundId, CancellationToken ct);

    Task<int> ProcessDueAsync(CancellationToken ct);
}

public sealed class RefundProcessor(
    IAppDbContext db, IPaymentGateway gateway, INotificationService notifications, IAuditLogger audit,
    IOptions<PaymentOptions> options, TimeProvider clock, IServiceScopeFactory scopes, ILogger<RefundProcessor> logger) : IRefundProcessor
{
    public async Task<RefundProcessOutcome> TryProcessAsync(Guid refundId, CancellationToken ct)
    {
        try { return await ProcessAsync(refundId, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Refund {RefundId} processing deferred to the retry job", refundId);
            db.DiscardChanges(); // ما لم يُحفظ لا يبقى معلّقًا في السياق؛ الحالة الموثوقة هي ما في القاعدة
            return RefundProcessOutcome.RetryLater;
        }
    }

    public async Task<RefundProcessOutcome> ProcessAsync(Guid refundId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var refund = await db.Refunds.FirstOrDefaultAsync(r => r.Id == refundId, ct);
        if (refund is null || !refund.IsOpen) return RefundProcessOutcome.NotOpen;

        // استرداد واحد مفتوح لكل دفعة في آن واحد، بترتيب الإنشاء، فيصح حساب المجموع المتوقع لدى المزود
        var earlierOpen = await db.Refunds.AnyAsync(r => r.PaymentId == refund.PaymentId && r.Id != refund.Id
            && (r.Status == RefundStatus.Approved || r.Status == RefundStatus.Processing)
            && (r.CreatedAtUtc < refund.CreatedAtUtc || (r.CreatedAtUtc == refund.CreatedAtUtc && r.Id.CompareTo(refund.Id) < 0)), ct);
        if (earlierOpen) return RefundProcessOutcome.Deferred;

        var payment = await db.Payments.FirstAsync(p => p.Id == refund.PaymentId, ct);
        if (string.IsNullOrEmpty(payment.ProviderPaymentId))
            return await FlagAsync(payment, refund, "missing_provider_payment_id", now, ct);

        // (1) نية الاسترداد تُحفظ قبل النداء
        if (refund.Status == RefundStatus.Approved) refund.MoveTo(RefundStatus.Processing, now);
        refund.Attempts++;
        refund.LastAttemptAtUtc = now;
        await db.SaveChangesAsync(ct);

        var expectedMinor = MinorUnits.ToMinor(payment.RefundedAmount) + MinorUnits.ToMinor(refund.Amount);

        try
        {
            // (2) اسأل المزود أولًا: ربما نُفِّذ الاسترداد سابقًا ولم يُحفظ
            var seen = await gateway.FetchPaymentAsync(payment.ProviderPaymentId, ct);
            if (seen is null) return await FlagAsync(payment, refund, "payment_not_found_at_provider", now, ct);

            if (seen.RefundedMinor >= expectedMinor)
                return await CompleteAsync(payment, refund, seen.Id, "recovered_from_provider_state", now, ct);

            if (seen.RefundedMinor != MinorUnits.ToMinor(payment.RefundedAmount))
                return await FlagAsync(payment, refund, "provider_refunded_total_unexplained", now, ct);

            var result = await gateway.RefundAsync(payment.ProviderPaymentId, MinorUnits.ToMinor(refund.Amount), refund.Id.ToString("N"), ct);

            // لا يكتمل الاسترداد إلا إذا أكد المزود المجموع المتوقع
            if (result.RefundedTotalMinor < expectedMinor)
                return await FlagAsync(payment, refund, "provider_did_not_confirm_refund", now, ct);

            return await CompleteAsync(payment, refund, result.Reference ?? payment.ProviderPaymentId, "provider_confirmed", now, ct);
        }
        catch (PaymentProviderException ex) when (ex.Transient)
        {
            logger.LogWarning("Refund {RefundId} transient provider failure: {Message}", refund.Id, ex.Message);
            return RefundProcessOutcome.RetryLater;
        }
        catch (PaymentProviderException ex)
        {
            // رفض نهائي من المزود: يفشل الاسترداد ويُفرج عن المبلغ المحجوز، ويحتاج متابعة بشرية
            refund.FailureReason = Truncate(ex.Message);
            refund.MoveTo(RefundStatus.Failed, now);
            payment.ReleaseRefund(refund.Amount, now);
            payment.NeedsReview = true;
            payment.ReviewReason = "refund_rejected_by_provider";
            audit.Log("refund.failed", nameof(Refund), refund.Id.ToString(), after: new { refund.PaymentId, Reason = refund.FailureReason });
            await db.SaveChangesAsync(ct);
            return RefundProcessOutcome.Failed;
        }
    }

    private async Task<RefundProcessOutcome> CompleteAsync(
        Payment payment, Refund refund, string providerReference, string source, DateTime now, CancellationToken ct)
    {
        // (3) حفظ النتيجة. فشل هذه الخطوة يترك الاسترداد Processing، فتُكمله إعادة المحاولة دون نداء ثانٍ للمزود
        try
        {
            await RefundCompletion.CompleteAsync(db, notifications, audit, payment, refund, providerReference, now, ct);
            audit.Log("refund.confirmed", nameof(Refund), refund.Id.ToString(), after: new { Source = source });
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // اكتمل بالتوازي (مثلًا عبر إشعار المزود)؛ لا شيء يُعاد
            return RefundProcessOutcome.Completed;
        }

        await notifications.FlushOutboundAsync(ct);
        return RefundProcessOutcome.Completed;
    }

    private async Task<RefundProcessOutcome> FlagAsync(Payment payment, Refund refund, string reason, DateTime now, CancellationToken ct)
    {
        payment.NeedsReview = true;
        payment.ReviewReason = reason;
        payment.UpdatedAtUtc = now;
        refund.FailureReason = reason;
        audit.Log("refund.needs_review", nameof(Refund), refund.Id.ToString(), after: new { Reason = reason });
        await db.SaveChangesAsync(ct);
        return RefundProcessOutcome.NeedsReview;
    }

    public async Task<int> ProcessDueAsync(CancellationToken ct)
    {
        var due = clock.GetUtcNow().UtcDateTime.AddMinutes(-options.Value.RefundRetryAfterMinutes);
        var ids = await db.Refunds.AsNoTracking()
            .Where(r => (r.Status == RefundStatus.Approved || r.Status == RefundStatus.Processing)
                        && (r.LastAttemptAtUtc == null || r.LastAttemptAtUtc <= due))
            .OrderBy(r => r.CreatedAtUtc).Select(r => r.Id).Take(20).ToListAsync(ct);

        // سياق جديد لكل استرداد: فشل حفظ في استرداد لا يترك تغييرات معلّقة تُحفظ مع التالي
        var done = 0;
        foreach (var id in ids)
        {
            using var scope = scopes.CreateScope();
            var processor = scope.ServiceProvider.GetRequiredService<IRefundProcessor>();
            if (await processor.TryProcessAsync(id, ct) == RefundProcessOutcome.Completed) done++;
        }
        return done;
    }

    private static string Truncate(string s) => s.Length <= 300 ? s : s[..300];
}
