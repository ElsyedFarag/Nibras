using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Nibras.Application.Payments;

namespace Nibras.Infrastructure.Payments;

/// <summary>
/// بوابة دفع تجريبية في الذاكرة للتطوير والاختبارات: لا شبكة ولا مال حقيقي ولا بيانات بطاقات.
/// تحاكي شكل Moyasar الموثق (فاتورة مستضافة ثم دفعة، إشعار بحقل secret_token في الجسم، استرداد بمبلغ بأصغر وحدة)
/// حتى تُختبر الحالات نفسها، لكنها <b>ليست دليلًا</b> على أن التكامل الحقيقي يعمل: ذلك يتطلب Sandbox فعليًا.
/// أدوات المحاكاة (Simulate*) ليست جزءًا من IPaymentGateway ولا تُستخدم إلا من الاختبارات وأدوات التطوير.
/// </summary>
public sealed class FakePaymentGateway(IOptions<PaymentOptions> options) : IPaymentGateway
{
    public const string ProviderName = "Fake";
    public string Name => ProviderName;

    private sealed class FakeInvoice
    {
        public string Id { get; init; } = "";
        public long AmountMinor { get; init; }
        public string Currency { get; init; } = "SAR";
        public DateTime CreatedAtUtc { get; init; }
        public string? PaymentId { get; set; }
    }

    private sealed class FakePayment
    {
        public string Id { get; init; } = "";
        public string InvoiceId { get; init; } = "";
        public ProviderPaymentStatus Status { get; set; }
        public long AmountMinor { get; set; }
        public string Currency { get; init; } = "SAR";
        public long RefundedMinor { get; set; }
        public DateTime CreatedAtUtc { get; init; }
    }

    private readonly ConcurrentDictionary<string, FakeInvoice> _invoices = new();
    private readonly ConcurrentDictionary<string, FakePayment> _payments = new();
    private readonly object _gate = new();

    // ───── حقن الأعطال للاختبارات ─────
    /// <summary>عدد نداءات الاسترداد القادمة التي تفشل قبل أي أثر لدى المزود (عابر).</summary>
    public int FailNextRefundsTransient { get; set; }

    /// <summary>الاسترداد القادم يُنفَّذ لدى المزود ثم يضيع الرد (مهلة): المزود نجح والمنصة لا تعرف.</summary>
    public bool LoseNextRefundResponse { get; set; }

    /// <summary>الاسترداد القادم يُرفض نهائيًا.</summary>
    public bool RejectNextRefund { get; set; }

    public bool FailNextCheckout { get; set; }
    public int RefundCalls { get; private set; }
    public int CheckoutCalls { get; private set; }

    // ───── IPaymentGateway ─────

    public Task<CheckoutResult> CreateCheckoutAsync(CheckoutRequest request, CancellationToken ct)
    {
        CheckoutCalls++;
        if (FailNextCheckout)
        {
            FailNextCheckout = false;
            throw new PaymentProviderException("fake checkout failure", transient: true);
        }

        if (request.AmountMinor < 100) throw new PaymentProviderException("amount below provider minimum", transient: false);

        var id = Guid.NewGuid().ToString();
        _invoices[id] = new FakeInvoice { Id = id, AmountMinor = request.AmountMinor, Currency = request.Currency, CreatedAtUtc = DateTime.UtcNow };
        return Task.FromResult(new CheckoutResult(id, $"https://fake-pay.invalid/invoices/{id}"));
    }

    public WebhookVerification VerifyWebhook(IReadOnlyDictionary<string, string> headers, string rawBody)
    {
        if (!WebhookBody.TryParse(rawBody, out var env, out var root, out var doc) || env is null)
            return WebhookVerification.Invalid("malformed_body");
        using (doc)
        {
            var secret = options.Value.WebhookSecret;
            if (string.IsNullOrEmpty(secret)) return WebhookVerification.Invalid("secret_not_configured");

            var given = WebhookBody.Str(root, "secret_token") ?? "";
            return ConstantTimeEquals(given, secret) ? WebhookVerification.Valid(env) : WebhookVerification.Invalid("secret_mismatch");
        }
    }

    public Task<ProviderPayment?> FetchPaymentAsync(string providerPaymentId, CancellationToken ct) =>
        Task.FromResult(_payments.TryGetValue(providerPaymentId, out var p) ? Snapshot(p) : null);

    public Task<IReadOnlyList<ProviderPayment>> ListPaymentsAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ProviderPayment>>(
            _payments.Values.Where(p => p.CreatedAtUtc >= fromUtc && p.CreatedAtUtc <= toUtc).Select(Snapshot).ToList());

    public Task<ProviderRefundResult> RefundAsync(string providerPaymentId, long amountMinor, string idempotencyKey, CancellationToken ct)
    {
        lock (_gate)
        {
            RefundCalls++;

            if (FailNextRefundsTransient > 0)
            {
                FailNextRefundsTransient--;
                throw new PaymentProviderException("fake transient refund failure", transient: true);
            }

            if (RejectNextRefund)
            {
                RejectNextRefund = false;
                throw new PaymentProviderException("fake refund rejected", transient: false);
            }

            if (!_payments.TryGetValue(providerPaymentId, out var p)) throw new PaymentProviderException("payment not found", transient: false);
            if (p.Status is not (ProviderPaymentStatus.Paid or ProviderPaymentStatus.Captured or ProviderPaymentStatus.Refunded))
                throw new PaymentProviderException("payment is not refundable", transient: false);
            if (amountMinor <= 0 || p.RefundedMinor + amountMinor > p.AmountMinor)
                throw new PaymentProviderException("refund exceeds payment amount", transient: false);

            p.RefundedMinor += amountMinor;
            if (p.RefundedMinor >= p.AmountMinor) p.Status = ProviderPaymentStatus.Refunded;

            if (LoseNextRefundResponse)
            {
                LoseNextRefundResponse = false;
                throw new PaymentProviderException("fake timeout after provider applied the refund", transient: true);
            }

            return Task.FromResult(new ProviderRefundResult(p.RefundedMinor, p.Id));
        }
    }

    // ───── أدوات المحاكاة (اختبارات وتطوير فقط) ─────

    /// <summary>العميل يدفع الفاتورة: تُنشأ دفعة Paid وتُعاد معرّفها. دفعة ثانية لفاتورة مدفوعة تنشئ دفعة مكررة (لاختبار الازدواج).</summary>
    public string SimulatePay(string invoiceId, long? amountMinorOverride = null, string? currencyOverride = null)
    {
        var inv = _invoices[invoiceId];
        var payment = new FakePayment
        {
            Id = Guid.NewGuid().ToString(), InvoiceId = invoiceId, Status = ProviderPaymentStatus.Paid,
            AmountMinor = amountMinorOverride ?? inv.AmountMinor, Currency = currencyOverride ?? inv.Currency, CreatedAtUtc = DateTime.UtcNow
        };
        _payments[payment.Id] = payment;
        inv.PaymentId = payment.Id;
        return payment.Id;
    }

    public string SimulateFailedAttempt(string invoiceId)
    {
        var inv = _invoices[invoiceId];
        var payment = new FakePayment
        {
            Id = Guid.NewGuid().ToString(), InvoiceId = invoiceId, Status = ProviderPaymentStatus.Failed,
            AmountMinor = inv.AmountMinor, Currency = inv.Currency, CreatedAtUtc = DateTime.UtcNow
        };
        _payments[payment.Id] = payment;
        inv.PaymentId = payment.Id;
        return payment.Id;
    }

    /// <summary>دفعة بحالة initiated (لم تكتمل بعد) مثل عميل فتح الصفحة ثم رجع.</summary>
    public string SimulateInitiated(string invoiceId)
    {
        var inv = _invoices[invoiceId];
        var payment = new FakePayment
        {
            Id = Guid.NewGuid().ToString(), InvoiceId = invoiceId, Status = ProviderPaymentStatus.Initiated,
            AmountMinor = inv.AmountMinor, Currency = inv.Currency, CreatedAtUtc = DateTime.UtcNow
        };
        _payments[payment.Id] = payment;
        inv.PaymentId = payment.Id;
        return payment.Id;
    }

    public void SimulateStatus(string providerPaymentId, ProviderPaymentStatus status) => _payments[providerPaymentId].Status = status;

    /// <summary>استرداد من لوحة المزود خارج المنصة.</summary>
    public void SimulateExternalRefund(string providerPaymentId, long amountMinor)
    {
        var p = _payments[providerPaymentId];
        p.RefundedMinor += amountMinor;
        if (p.RefundedMinor >= p.AmountMinor) p.Status = ProviderPaymentStatus.Refunded;
    }

    public long RefundedMinorOf(string providerPaymentId) => _payments[providerPaymentId].RefundedMinor;

    public string? PaymentIdOfInvoice(string invoiceId) => _invoices.TryGetValue(invoiceId, out var i) ? i.PaymentId : null;

    /// <summary>جسم إشعار بالصيغة الموثقة لدى Moyasar، موقَّع بسر الإعداد الحالي (أو سر مخصص لاختبار التزوير).</summary>
    public string BuildWebhook(string eventId, string eventType, string providerPaymentId, string? secretOverride = null)
    {
        var body = new
        {
            id = eventId, type = eventType, created_at = DateTime.UtcNow.ToString("O"),
            secret_token = secretOverride ?? options.Value.WebhookSecret, account_name = "Nibras Test", live = false,
            data = new { id = providerPaymentId }
        };
        return JsonSerializer.Serialize(body);
    }

    private static ProviderPayment Snapshot(FakePayment p) =>
        new(p.Id, p.InvoiceId, p.Status, p.AmountMinor, p.RefundedMinor, p.Currency, FeeMinor: p.AmountMinor / 50, p.CreatedAtUtc);

    internal static bool ConstantTimeEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}
