using System.Globalization;
using System.Text.Json;

namespace Nibras.Application.Payments;

/// <summary>إعدادات الدفع. الأسرار (ApiKey/WebhookSecret) من متغيرات البيئة أو الخزنة فقط، لا من ملفات المستودع.</summary>
public sealed class PaymentOptions
{
    public const string Section = "Payments";

    /// <summary>Fake (تطوير/اختبارات) أو Moyasar. الافتراضي Fake حتى لا يُفعَّل مزود حقيقي دون قرار.</summary>
    public string Provider { get; set; } = "Fake";

    public string ApiKey { get; set; } = "";

    /// <summary>
    /// مفتاح أمان إضافي: لا يُقبل مفتاح حي (sk_live_) ما لم يكن true. يبقى false حتى تُستوفى شروط المزود والقرارات التجارية والتنظيمية.
    /// </summary>
    public bool RealPaymentsEnabled { get; set; }

    public string WebhookSecret { get; set; } = "";
    public string BaseUrl { get; set; } = "https://api.moyasar.com/v1";

    /// <summary>روابط الرجوع من صفحة الدفع المستضافة. العودة لا تعني نجاح الدفع (تأكيد الخادم وحده يحسم).</summary>
    public string SuccessUrl { get; set; } = "http://localhost:3000/bookings?payment=return";
    public string BackUrl { get; set; } = "http://localhost:3000/bookings?payment=cancelled";

    /// <summary>نسبة التخطيط 15% (القسم 5) غير معتمدة بعد؛ تُستخدم فقط عند غياب قاعدة عمولة فعالة.</summary>
    public decimal DefaultCommissionRate { get; set; } = 0.15m;

    public int PayoutHoldHours { get; set; } = 48;
    public decimal MinPayoutAmount { get; set; } = 0m;

    /// <summary>لا تُولَّد دفعة لمدرس بلا حساب بنكي محفوظ (لا وجهة تحويل معروفة).</summary>
    public bool RequireBankAccountForPayout { get; set; } = true;

    /// <summary>لا تُصرف أرباح إلى حساب لم توثّقه المالية (يتحقق من مطابقة الاسم واعتماد الهوية). يحمي من تحويل المال لحساب غير صاحبه.</summary>
    public bool RequireVerifiedBankAccount { get; set; } = true;

    /// <summary>الاسترداد اليدوي الأكبر من هذا الحد يحتاج معتمدًا ثانيًا (FR-PAY-13). صفر = كل استرداد يدوي يحتاج موافقة.</summary>
    public decimal ManualRefundApprovalThreshold { get; set; } = 0m;

    public int RefundRetryAfterMinutes { get; set; } = 2;
    public int WebhookInFlightMinutes { get; set; } = 2;
    public int WebhookMaxAgeDays { get; set; } = 7;

    /// <summary>الاحتفاظ بالجزء غير المسترد عند الإلغاء المتأخر وتسويته للمدرس (افتراض يحتاج اعتمادًا؛ ADR-004).</summary>
    public bool RetainLateCancellationForTeacher { get; set; } = true;
}

public enum ProviderPaymentStatus { Initiated, Paid, Failed, Authorized, Captured, Refunded, Voided, Verified, Expired, Unknown }

/// <summary>لقطة عملية الدفع كما يراها المزود (المبالغ بأصغر وحدة: هللة). المصدر الموثوق لحالة الدفع.</summary>
public sealed record ProviderPayment(
    string Id, string? InvoiceId, ProviderPaymentStatus Status, long AmountMinor, long RefundedMinor,
    string Currency, long? FeeMinor, DateTime CreatedAtUtc);

public sealed record CheckoutRequest(
    Guid PaymentId, Guid BookingId, long AmountMinor, string Currency, string Description,
    DateTime ExpiresAtUtc, string SuccessUrl, string BackUrl);

public sealed record CheckoutResult(string ProviderReference, string CheckoutUrl);

public sealed record WebhookEnvelope(string EventId, string EventType, string? ProviderPaymentId);

public sealed record WebhookVerification(bool IsValid, WebhookEnvelope? Envelope, string? Failure)
{
    public static WebhookVerification Invalid(string why) => new(false, null, why);
    public static WebhookVerification Valid(WebhookEnvelope e) => new(true, e, null);
}

public sealed record ProviderRefundResult(long RefundedTotalMinor, string? Reference);

/// <summary>خطأ من المزود. Transient = قابل لإعادة المحاولة (شبكة/5xx/429)، وغيره رفض نهائي.</summary>
public sealed class PaymentProviderException(string message, bool transient, Exception? inner = null) : Exception(message, inner)
{
    public bool Transient { get; } = transient;
}

/// <summary>
/// تجريد بوابة الدفع (القسم 12.2). تنفيذات: FakePaymentGateway (تطوير/اختبارات) وMoyasarPaymentGateway.
/// لا تستقبل أي دالة بيانات بطاقة: الدفع على صفحة المزود المستضافة (FR-PAY-10).
/// </summary>
public interface IPaymentGateway
{
    string Name { get; }

    Task<CheckoutResult> CreateCheckoutAsync(CheckoutRequest request, CancellationToken ct);

    /// <summary>يتحقق من صحة الإشعار قبل أي أثر. لا يثق بمحتواه: الحالة تُجلب من المزود بعد ذلك.</summary>
    WebhookVerification VerifyWebhook(IReadOnlyDictionary<string, string> headers, string rawBody);

    Task<ProviderPayment?> FetchPaymentAsync(string providerPaymentId, CancellationToken ct);

    Task<IReadOnlyList<ProviderPayment>> ListPaymentsAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct);

    Task<ProviderRefundResult> RefundAsync(string providerPaymentId, long amountMinor, string idempotencyKey, CancellationToken ct);
}

public static class MinorUnits
{
    public static long ToMinor(decimal amount) => (long)Math.Round(amount * 100m, 0, MidpointRounding.AwayFromZero);
    public static decimal FromMinor(long minor) => Math.Round(minor / 100m, 2, MidpointRounding.AwayFromZero);
}

/// <summary>تحليل جسم الإشعار بالصيغة الموثقة لدى Moyasar: id وtype وdata.id (ويستخدمه Fake لتطابق الشكل).</summary>
public static class WebhookBody
{
    public static bool TryParse(string rawBody, out WebhookEnvelope? envelope, out JsonElement root, out JsonDocument? doc)
    {
        envelope = null; root = default; doc = null;
        try
        {
            doc = JsonDocument.Parse(rawBody);
            root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            var id = Str(root, "id");
            var type = Str(root, "type");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(type)) return false;

            string? paymentId = null;
            if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
                paymentId = Str(data, "id");

            envelope = new WebhookEnvelope(id!, type!, paymentId);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind switch
        {
            JsonValueKind.String => true,
            JsonValueKind.Number => true,
            _ => false
        } ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText()) : null;

    public static long Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l) ? l : 0;

    public static DateTime Time(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
        && DateTime.TryParse(v.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
            ? t : DateTime.UtcNow;
}
