using System.Security.Cryptography;
using System.Text;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Bookings;
using Nibras.Application.Common;
using Nibras.Domain.Bookings;
using Nibras.Domain.Common;
using Nibras.Domain.Payments;

namespace Nibras.Application.Payments;

public sealed record PaymentDto(
    Guid Id, Guid BookingId, PaymentStatus Status, decimal Amount, string Currency, string Provider,
    string? CheckoutUrl, DateTime ExpiresAtUtc, decimal RefundedAmount, DateTime? PaidAtUtc, DateTime CreatedAtUtc);

internal static class PaymentViews
{
    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);

    public static PaymentDto ToDto(Payment p) => new(
        p.Id, p.BookingId, p.Status, p.Amount, p.Currency, p.Provider,
        p.Status == PaymentStatus.Pending ? p.CheckoutUrl : null, // رابط الدفع للدفعة المعلقة فقط
        Utc(p.ExpiresAtUtc), p.RefundedAmount, p.PaidAtUtc is null ? null : Utc(p.PaidAtUtc.Value), Utc(p.CreatedAtUtc));
}

// ───────────────────────── بدء الدفع (FR-PAY-01) ─────────────────────────

public sealed record CreateCheckoutResult(PaymentDto Payment, bool Replayed);

/// <summary>لا مبلغ ولا عملة في الأمر: الخادم يحسبهما من لقطة الحجز (FR-PAY-01).</summary>
public sealed record CreateCheckoutCommand(Guid BookingId, string IdempotencyKey) : IRequest<CreateCheckoutResult>;

public sealed class CreateCheckoutValidator : AbstractValidator<CreateCheckoutCommand>
{
    public CreateCheckoutValidator()
    {
        RuleFor(x => x.BookingId).NotEmpty();
        RuleFor(x => x.IdempotencyKey).NotEmpty().MaximumLength(64)
            .Matches("^[A-Za-z0-9_-]+$").WithMessage("معرّف الطلب غير صالح. حدّث الصفحة وأعد المحاولة.");
    }
}

internal sealed class CreateCheckoutHandler(
    IAppDbContext db, ICurrentUser current, IPaymentGateway gateway, IOptions<PaymentOptions> options,
    IAuditLogger audit, TimeProvider clock) : IRequestHandler<CreateCheckoutCommand, CreateCheckoutResult>
{
    public async Task<CreateCheckoutResult> Handle(CreateCheckoutCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var o = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var booking = await BookingGuard.LoadForStudentAsync(db, c.BookingId, userId, ct); // IDOR: حجز غيري = 404

        // إعادة نفس الطلب (Idempotency-Key) تعيد النتيجة الأولى؛ المفتاح لحجز آخر = 409
        var byKey = await db.Payments.FirstOrDefaultAsync(p => p.IdempotencyKey == c.IdempotencyKey, ct);
        if (byKey is not null)
        {
            if (byKey.BookingId != booking.Id)
                throw AppException.Of(409, ErrorCodes.DuplicateRequest, "تعذّر إتمام الطلب لأن طلبًا مختلفًا أُرسل بنفس المعرّف. حدّث الصفحة وأعد المحاولة.");
            return new CreateCheckoutResult(PaymentViews.ToDto(byKey), true);
        }

        if (await db.Payments.AnyAsync(p => p.BookingId == booking.Id && !p.IsDuplicate
                && (p.Status == PaymentStatus.Succeeded || p.Status == PaymentStatus.PartiallyRefunded || p.Status == PaymentStatus.Refunded), ct))
            throw AppException.Of(409, ErrorCodes.PaymentAlreadyCompleted, "هذا الحجز مدفوع بالفعل.");

        if (booking.Status != BookingStatus.PendingPayment || booking.ExpiresAtUtc is null || booking.ExpiresAtUtc <= now)
            throw AppException.Of(409, ErrorCodes.BookingNotPayable, "الحجز غير قابل للدفع الآن.");

        // دفعة معلقة صالحة قائمة لنفس الحجز: تُعاد بدل إنشاء ثانية (واحدة معلقة لكل حجز بقيد فريد)
        var pending = await db.Payments.FirstOrDefaultAsync(p => p.BookingId == booking.Id && p.Status == PaymentStatus.Pending, ct);
        if (pending is not null)
        {
            if (pending.ExpiresAtUtc > now) return new CreateCheckoutResult(PaymentViews.ToDto(pending), true);
            db.PaymentStatusHistory.Add(pending.MoveTo(PaymentStatus.Cancelled, "expired", now));
            await db.SaveChangesAsync(ct);
        }

        var amount = booking.Total; // من الخادم: سعر الحصة + الانتقال من اللقطة المثبتة
        if (amount <= 0m) throw AppException.Validation("bookingId", "مبلغ الحجز غير صالح.");

        if (booking.CommissionRateSnapshot is null) await Settlement.StampCommissionAsync(db, o, booking, now, ct);

        var payment = new Payment
        {
            BookingId = booking.Id, Provider = gateway.Name, Amount = amount, Currency = booking.Currency,
            IdempotencyKey = c.IdempotencyKey, ExpiresAtUtc = booking.ExpiresAtUtc.Value, CreatedAtUtc = now, UpdatedAtUtc = now
        };
        db.Payments.Add(payment);
        db.PaymentStatusHistory.Add(Payment.CreationHistory(payment, now));
        audit.Log("payment.checkout_created", nameof(Payment), payment.Id.ToString(), after: new { payment.BookingId, payment.Amount, payment.Currency, payment.Provider });

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // سباق مع طلب متزامن: القيود الفريدة (المفتاح/دفعة معلقة واحدة) تحسم، فنعيد ما أنشأه الفائز
            db.Payments.Remove(payment);
            var winner = await db.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.IdempotencyKey == c.IdempotencyKey
                || (p.BookingId == booking.Id && p.Status == PaymentStatus.Pending), ct);
            if (winner is not null && winner.BookingId == booking.Id) return new CreateCheckoutResult(PaymentViews.ToDto(winner), true);
            throw AppException.Of(409, ErrorCodes.DuplicateRequest, "طلب دفع مكرر.");
        }

        try
        {
            var result = await gateway.CreateCheckoutAsync(new CheckoutRequest(
                payment.Id, booking.Id, MinorUnits.ToMinor(payment.Amount), payment.Currency, $"Nibras booking {booking.Id:N}",
                payment.ExpiresAtUtc, o.SuccessUrl, o.BackUrl), ct);
            payment.ProviderReference = result.ProviderReference;
            payment.CheckoutUrl = result.CheckoutUrl;
            payment.Version++;
            await db.SaveChangesAsync(ct);
        }
        catch (PaymentProviderException ex)
        {
            payment.FailureReason = "provider_checkout_error";
            db.PaymentStatusHistory.Add(payment.MoveTo(PaymentStatus.Failed, "provider_checkout_error", now));
            audit.Log("payment.checkout_failed", nameof(Payment), payment.Id.ToString(), after: new { ex.Transient });
            await db.SaveChangesAsync(ct);
            throw AppException.Of(ex.Transient ? 503 : 502, ErrorCodes.PaymentProviderError, "تعذّر بدء الدفع لدى مزود الخدمة. حاول لاحقًا.");
        }

        return new CreateCheckoutResult(PaymentViews.ToDto(payment), false);
    }
}

// ───────────────────────── الاستعلام والمزامنة ─────────────────────────

public sealed record GetPaymentQuery(Guid Id) : IRequest<PaymentDto>;

internal sealed class GetPaymentHandler(IAppDbContext db, ICurrentUser current) : IRequestHandler<GetPaymentQuery, PaymentDto>
{
    /// <summary>الحالة المخزنة فقط؛ العودة من صفحة الدفع لا تغيّرها (القسم B).</summary>
    public async Task<PaymentDto> Handle(GetPaymentQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var p = await (from pay in db.Payments.AsNoTracking()
                       join b in db.Bookings.AsNoTracking() on pay.BookingId equals b.Id
                       where pay.Id == q.Id && b.StudentId == userId
                       select pay).FirstOrDefaultAsync(ct) ?? throw AppException.NotFound();
        return PaymentViews.ToDto(p);
    }
}

/// <summary>استعلام رسمي من المزود لدفعة معلقة (FR-PAY-02): يغطي إشعارًا لم يصل بعد انتهاء محاولات المزود.</summary>
public sealed record SyncPaymentCommand(Guid Id) : IRequest<PaymentDto>;

internal sealed class SyncPaymentHandler(
    IAppDbContext db, ICurrentUser current, IPaymentGateway gateway, IFieldCipher cipher, IAuditLogger audit,
    INotificationService notifications, IRefundProcessor refunds, TimeProvider clock) : IRequestHandler<SyncPaymentCommand, PaymentDto>
{
    public async Task<PaymentDto> Handle(SyncPaymentCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;

        // يجب أن تبقى الدفعة متتبَّعة: AsNoTracking على أي مصدر في الاستعلام يجعل كل الكيانات غير متتبَّعة فتضيع تغييراتها عند الحفظ
        var payment = await db.Payments
            .Where(pay => pay.Id == c.Id && db.Bookings.Any(b => b.Id == pay.BookingId && b.StudentId == userId))
            .FirstOrDefaultAsync(ct) ?? throw AppException.NotFound();

        ProviderPayment? provider = null;
        try
        {
            // للفاتورة الواحدة محاولات دفع متعددة (فاشلة ثم ناجحة): نفضّل المحاولة التي تحمل مالًا، وإلا الأحدث
            var attempts = payment.ProviderReference is null
                ? []
                : (await gateway.ListPaymentsAsync(payment.CreatedAtUtc.AddMinutes(-1), now.AddMinutes(1), ct))
                    .Where(p => p.InvoiceId == payment.ProviderReference).ToList();
            provider = attempts.FirstOrDefault(p => p.Status is ProviderPaymentStatus.Paid or ProviderPaymentStatus.Captured or ProviderPaymentStatus.Refunded)
                       ?? attempts.OrderByDescending(p => p.CreatedAtUtc).FirstOrDefault();
            if (provider is null && payment.ProviderPaymentId is not null)
                provider = await gateway.FetchPaymentAsync(payment.ProviderPaymentId, ct);
        }
        catch (PaymentProviderException)
        {
            throw AppException.Of(503, ErrorCodes.PaymentProviderError, "تعذّر الاستعلام من مزود الدفع الآن.");
        }

        Guid? queued = null;
        if (provider is not null)
        {
            var sync = new PaymentStateSync(db, cipher, audit, notifications);
            queued = (await sync.ApplyAsync(payment, provider, now, ct)).QueuedRefundId;
            await db.SaveChangesAsync(ct);
            await notifications.FlushOutboundAsync(ct);
            if (queued is Guid id) await refunds.TryProcessAsync(id, ct);
        }

        return PaymentViews.ToDto(payment);
    }
}

// ───────────────────────── إشعار المزود (FR-PAY-02/03) ─────────────────────────

public sealed record WebhookResult(string Outcome);

public sealed record ProcessWebhookCommand(string Provider, IReadOnlyDictionary<string, string> Headers, string RawBody) : IRequest<WebhookResult>;

internal sealed class ProcessWebhookHandler(
    IAppDbContext db, IPaymentGateway gateway, IFieldCipher cipher, IAuditLogger audit, INotificationService notifications,
    IRefundProcessor refunds, IServiceScopeFactory scopes, IOptions<PaymentOptions> options, TimeProvider clock,
    ILogger<ProcessWebhookHandler> logger) : IRequestHandler<ProcessWebhookCommand, WebhookResult>
{
    public async Task<WebhookResult> Handle(ProcessWebhookCommand c, CancellationToken ct)
    {
        if (!string.Equals(c.Provider, gateway.Name, StringComparison.OrdinalIgnoreCase)) throw AppException.NotFound();

        // 1) التحقق قبل أي أثر: إشعار غير صالح يُرفض بلا كتابة (FR-PAY-02)
        var verified = gateway.VerifyWebhook(c.Headers, c.RawBody);
        if (!verified.IsValid || verified.Envelope is null)
            throw AppException.Of(401, ErrorCodes.WebhookInvalid, "إشعار غير صالح.");

        var env = verified.Envelope;
        var now = clock.GetUtcNow().UtcDateTime;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(c.RawBody)));

        // 2) تسجيل الحدث بقيد فريد (Provider, EventId): التكرار لا يُعالج مرتين (FR-PAY-03)
        var ev = await db.PaymentWebhookEvents.FirstOrDefaultAsync(e => e.Provider == gateway.Name && e.EventId == env.EventId, ct);
        if (ev is not null)
        {
            var settled = ev.ProcessingStatus is WebhookProcessingStatus.Processed or WebhookProcessingStatus.Ignored or WebhookProcessingStatus.Rejected;
            var inFlight = ev.ProcessingStatus == WebhookProcessingStatus.Received
                           && now - ev.ReceivedAtUtc < TimeSpan.FromMinutes(options.Value.WebhookInFlightMinutes);
            if (settled || inFlight) return new WebhookResult("duplicate");

            // Failed أو Received قديم (انقطعت المعالجة): نعيد المحاولة؛ الأثر نفسه متماثل القوة (idempotent)
            ev.Attempts++;
            ev.ProcessingStatus = WebhookProcessingStatus.Received;
            ev.ReceivedAtUtc = now;
        }
        else
        {
            ev = new PaymentWebhookEvent
            {
                Provider = gateway.Name, EventId = env.EventId, EventType = env.EventType, ReceivedAtUtc = now,
                PayloadHash = hash, Attempts = 1
            };
            db.PaymentWebhookEvents.Add(ev);
        }

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            db.PaymentWebhookEvents.Remove(ev); // سباق مع نسخة متزامنة من الإشعار نفسه
            return new WebhookResult("duplicate");
        }

        // 3) المعالجة؛ الأثر وحالة الحدث «Processed» يُحفظان معًا أو لا شيء
        Guid? queuedRefund = null;
        try
        {
            var (status, note, queued) = await ApplyAsync(env, now, ct);
            ev.ProcessingStatus = status;
            ev.ProcessedAtUtc = now;
            ev.Note = note;
            queuedRefund = queued;
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Webhook {EventId} processing failed", env.EventId);
            await MarkFailedAsync(ev.Id, ex.GetType().Name, ct);
            throw; // 500: المزود يعيد المحاولة، والحدث الفاشل يُعاد معالجته
        }

        await notifications.FlushOutboundAsync(ct);
        if (queuedRefund is Guid rid) await refunds.TryProcessAsync(rid, ct);
        return new WebhookResult(ev.ProcessingStatus.ToString().ToLowerInvariant());
    }

    private async Task<(WebhookProcessingStatus Status, string? Note, Guid? Refund)> ApplyAsync(WebhookEnvelope env, DateTime now, CancellationToken ct)
    {
        if (!env.EventType.StartsWith("payment_", StringComparison.Ordinal))
            return (WebhookProcessingStatus.Ignored, "unsupported_event_type", null);
        if (string.IsNullOrWhiteSpace(env.ProviderPaymentId))
            return (WebhookProcessingStatus.Ignored, "no_payment_id", null);

        // الحالة من المزود لا من جسم الإشعار: المبلغ والعملة والحالة موثوقة
        var provider = await gateway.FetchPaymentAsync(env.ProviderPaymentId, ct);
        if (provider is null) return (WebhookProcessingStatus.Rejected, "payment_not_found_at_provider", null);

        var payment = await db.Payments.FirstOrDefaultAsync(p => p.ProviderPaymentId == provider.Id
            || (provider.InvoiceId != null && p.ProviderReference == provider.InvoiceId), ct);
        if (payment is null) return (WebhookProcessingStatus.Ignored, "unknown_payment", null);

        var sync = new PaymentStateSync(db, cipher, audit, notifications);
        var result = await sync.ApplyAsync(payment, provider, now, ct);
        return result.Outcome == SyncOutcome.Mismatch
            ? (WebhookProcessingStatus.Rejected, "amount_or_currency_mismatch", null)
            : (WebhookProcessingStatus.Processed, result.Outcome.ToString(), result.QueuedRefundId);
    }

    private async Task MarkFailedAsync(Guid eventId, string error, CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope(); // سياق نظيف: الحالي قد يحمل تغييرات فاشلة غير محفوظة
            var fresh = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var row = await fresh.PaymentWebhookEvents.FirstOrDefaultAsync(e => e.Id == eventId, ct);
            if (row is null) return;
            row.ProcessingStatus = WebhookProcessingStatus.Failed;
            row.Note = error;
            await fresh.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Could not mark webhook event {EventId} as failed", eventId);
        }
    }
}
