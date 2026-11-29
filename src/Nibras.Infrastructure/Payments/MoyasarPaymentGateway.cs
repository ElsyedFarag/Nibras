using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Nibras.Application.Payments;

namespace Nibras.Infrastructure.Payments;

/// <summary>
/// تكامل Moyasar عبر صفحة الدفع المستضافة (فاتورة). مبني على الوثائق العامة (docs.moyasar.com) كما قُرئت وقت الكتابة:
/// - المصادقة: HTTP Basic، المفتاح السري اسم مستخدم وكلمة المرور فارغة؛ الأساس https://api.moyasar.com/v1.
/// - POST /invoices (amount بأصغر وحدة، الحد الأدنى 100، currency، description، success_url، back_url، expired_at).
/// - GET /payments/:id وGET /payments (created[gt]/created[lt]/page) وPOST /payments/:id/refund (amount اختياري).
/// - الإشعار: لا توقيع في ترويسة؛ الحقل secret_token داخل الجسم يُقارَن بالسر المضبوط في لوحة Moyasar. لذلك لا يُوثق بجسم الإشعار
///   إلا لمعرفة معرّف الدفعة، والحالة تُجلب دائمًا من API (انظر ProcessWebhookHandler).
/// - لا يوجد Idempotency للاسترداد في الوثائق (given_id للدفع فقط)، فالحماية من تكراره في RefundProcessor.
/// <b>لم يُشغَّل هذا الكود مقابل Sandbox حقيقي</b>؛ تفاصيل لم تؤكدها الوثائق مذكورة في docs/payments-moyasar.md ويجب اختبارها بحساب تجريبي.
/// </summary>
public sealed class MoyasarPaymentGateway(HttpClient http, IOptions<PaymentOptions> options) : IPaymentGateway
{
    public const string ProviderName = "Moyasar";
    public string Name => ProviderName;

    public async Task<CheckoutResult> CreateCheckoutAsync(CheckoutRequest request, CancellationToken ct)
    {
        var payload = new Dictionary<string, object?>
        {
            ["amount"] = request.AmountMinor,
            ["currency"] = request.Currency,
            ["description"] = request.Description,
            ["success_url"] = request.SuccessUrl,
            ["back_url"] = request.BackUrl,
            ["expired_at"] = request.ExpiresAtUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
        };

        using var doc = await SendAsync(HttpMethod.Post, "invoices", payload, ct);
        var root = doc.RootElement;
        var id = WebhookBody.Str(root, "id");
        var url = WebhookBody.Str(root, "url");
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(url))
            throw new PaymentProviderException("Unexpected invoice response shape.", transient: false);
        return new CheckoutResult(id, url);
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
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(secret)))
                return WebhookVerification.Invalid("secret_mismatch");

            // إشعار حي لا يُقبل بمفتاح تجريبي والعكس: يمنع خلط البيئتين
            var isLiveKey = options.Value.ApiKey.StartsWith("sk_live_", StringComparison.Ordinal);
            if (root.TryGetProperty("live", out var live) && (live.ValueKind is JsonValueKind.True or JsonValueKind.False)
                && live.GetBoolean() != isLiveKey)
                return WebhookVerification.Invalid("environment_mismatch");

            return WebhookVerification.Valid(env);
        }
    }

    public async Task<ProviderPayment?> FetchPaymentAsync(string providerPaymentId, CancellationToken ct)
    {
        try
        {
            using var doc = await SendAsync(HttpMethod.Get, $"payments/{Uri.EscapeDataString(providerPaymentId)}", null, ct);
            return Parse(doc.RootElement);
        }
        catch (ProviderNotFoundException)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<ProviderPayment>> ListPaymentsAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct)
    {
        var result = new List<ProviderPayment>();
        var from = Uri.EscapeDataString(fromUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        var to = Uri.EscapeDataString(toUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));

        for (var page = 1; page <= 100; page++) // سقف أمان
        {
            using var doc = await SendAsync(HttpMethod.Get, $"payments?created%5Bgt%5D={from}&created%5Blt%5D={to}&page={page}", null, ct);
            var root = doc.RootElement;
            if (root.TryGetProperty("payments", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var item in arr.EnumerateArray()) result.Add(Parse(item));

            var next = root.TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object ? WebhookBody.Long(meta, "next_page") : 0;
            if (next <= page) break;
        }

        return result;
    }

    public async Task<ProviderRefundResult> RefundAsync(string providerPaymentId, long amountMinor, string idempotencyKey, CancellationToken ct)
    {
        // الوثائق لا تذكر مفتاح Idempotency للاسترداد، فلا يُرسل؛ التكرار تمنعه الخطوة السابقة في RefundProcessor (سؤال المزود عن المجموع).
        using var doc = await SendAsync(HttpMethod.Post, $"payments/{Uri.EscapeDataString(providerPaymentId)}/refund",
            new Dictionary<string, object?> { ["amount"] = amountMinor }, ct);
        var p = Parse(doc.RootElement);
        return new ProviderRefundResult(p.RefundedMinor, p.Id);
    }

    // ───────────────────────── داخلي ─────────────────────────

    private sealed class ProviderNotFoundException() : Exception("not found");

    private static ProviderPayment Parse(JsonElement e)
    {
        var id = WebhookBody.Str(e, "id") ?? throw new PaymentProviderException("Payment without id.", transient: false);
        var status = (WebhookBody.Str(e, "status") ?? "").ToLowerInvariant() switch
        {
            "initiated" => ProviderPaymentStatus.Initiated,
            "paid" => ProviderPaymentStatus.Paid,
            "failed" => ProviderPaymentStatus.Failed,
            "authorized" => ProviderPaymentStatus.Authorized,
            "captured" => ProviderPaymentStatus.Captured,
            "refunded" => ProviderPaymentStatus.Refunded,
            "voided" => ProviderPaymentStatus.Voided,
            "verified" => ProviderPaymentStatus.Verified,
            "expired" => ProviderPaymentStatus.Expired,
            _ => ProviderPaymentStatus.Unknown
        };

        long? fee = e.TryGetProperty("fee", out var f) && f.ValueKind == JsonValueKind.Number && f.TryGetInt64(out var fv) ? fv : null;
        return new ProviderPayment(
            id, WebhookBody.Str(e, "invoice_id"), status, WebhookBody.Long(e, "amount"), WebhookBody.Long(e, "refunded"),
            (WebhookBody.Str(e, "currency") ?? "").ToUpperInvariant(), fee, WebhookBody.Time(e, "created_at"));
    }

    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.ApiKey)) throw new PaymentProviderException("Payment provider key is not configured.", transient: false);

        using var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(o.ApiKey + ":")));
        if (body is not null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

        HttpResponseMessage resp;
        try
        {
            resp = await http.SendAsync(req, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new PaymentProviderException("Provider network error.", transient: true, ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new PaymentProviderException("Provider timeout.", transient: true, ex);
        }

        using (resp)
        {
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (resp.IsSuccessStatusCode)
            {
                try { return JsonDocument.Parse(text); }
                catch (JsonException ex) { throw new PaymentProviderException("Malformed provider response.", transient: true, ex); }
            }

            if (resp.StatusCode == HttpStatusCode.NotFound) throw new ProviderNotFoundException();

            var transient = (int)resp.StatusCode >= 500 || resp.StatusCode == HttpStatusCode.TooManyRequests || resp.StatusCode == HttpStatusCode.RequestTimeout;
            // لا يُضمَّن جسم الرد في الاستثناء (قد يحوي بيانات)، يكفي الرمز ونوع الخطأ إن وُجد
            throw new PaymentProviderException($"Provider returned HTTP {(int)resp.StatusCode}{ErrorType(text)}.", transient);
        }
    }

    private static string ErrorType(string text)
    {
        try
        {
            using var d = JsonDocument.Parse(text);
            var t = WebhookBody.Str(d.RootElement, "type");
            return string.IsNullOrEmpty(t) ? "" : $" ({new string(t.Where(c => char.IsLetterOrDigit(c) || c == '_').Take(40).ToArray())})";
        }
        catch (JsonException)
        {
            return "";
        }
    }
}
