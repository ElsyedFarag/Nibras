using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Nibras.Infrastructure.Notifications;

/// <summary>فشل إرسال SMS. الرسالة لا تحتوي رقمًا ولا نص رسالة ولا مفتاحًا؛ تُسجَّل كما هي.</summary>
public sealed class SmsDeliveryException(string message, bool transient) : Exception(message)
{
    /// <summary>true: خطأ مؤقت (شبكة/5xx/429) تصلح إعادة محاولته؛ false: رفض نهائي (مفتاح/اسم مرسل/رقم).</summary>
    public bool Transient { get; } = transient;
}

public interface ISmsClient
{
    /// <summary>يرسل نصًا إلى رقم واحد. يرمي <see cref="SmsDeliveryException"/> عند الفشل.</summary>
    Task SendAsync(string phone, string text, CancellationToken ct);
}

/// <summary>
/// للتطوير فقط (Dev:LogOtpCodes=true): بديل SMS يطبع النص في السجل، كي يعمل التسجيل بالجوال حين يُفعَّل البريد وSMS ما زال Fake.
/// لا يُستخدم خارج التطوير لأن Dev:LogOtpCodes مفعّل في appsettings.Development.json فقط.
/// </summary>
public sealed class DevLogSmsClient(Microsoft.Extensions.Logging.ILogger<DevLogSmsClient> logger) : ISmsClient
{
    public Task SendAsync(string phone, string text, CancellationToken ct)
    {
        logger.LogWarning("DEV ONLY SMS to {Phone}: {Text}", phone, text);
        return Task.CompletedTask;
    }
}

/// <summary>عميل SMS غير مفعّل (Sms:Provider=Fake مع بريد فعّال): يفشل بوضوح بدل ادعاء الإرسال.</summary>
public sealed class UnavailableSmsClient : ISmsClient
{
    public Task SendAsync(string phone, string text, CancellationToken ct) =>
        throw new NotSupportedException("No SMS provider is configured; SMS is unavailable.");
}

/// <summary>
/// عميل Taqnyat وفق وثائقهم العامة (https://dev.taqnyat.sa/en/doc/sms): POST /v1/messages
/// بجسم JSON {recipients:[966...], body, sender} وترويسة Authorization: Bearer. النجاح 201.
/// لم يُختبر ضد الخدمة الحية؛ الاختبارات بمعالج HTTP وهمي فقط.
/// </summary>
public sealed class TaqnyatSmsClient(IHttpClientFactory factory, IOptions<SmsOptions> options) : ISmsClient
{
    public const string HttpClientName = "taqnyat";

    private static readonly Regex Digits = new(@"\d{8,}", RegexOptions.Compiled);

    public async Task SendAsync(string phone, string text, CancellationToken ct)
    {
        var o = options.Value;
        var recipient = SmsPhone.ToTaqnyat(phone)
            ?? throw new SmsDeliveryException("Recipient phone is not a valid Saudi mobile number.", transient: false);

        using var req = new HttpRequestMessage(HttpMethod.Post, "v1/messages")
        {
            Content = JsonContent.Create(new
            {
                recipients = new[] { long.Parse(recipient) },
                body = text,
                sender = o.SenderName
            })
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", o.ApiKey);

        HttpResponseMessage res;
        try
        {
            res = await factory.CreateClient(HttpClientName).SendAsync(req, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new SmsDeliveryException("SMS provider unreachable or timed out.", transient: true);
        }

        using (res)
        {
            if (res.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created)
            {
                // الوثائق: accepted/rejected نصوص مثل "[9665...,]". أي رقم داخل rejected يعني رفضًا.
                string? rejected = null;
                try
                {
                    using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
                    if (doc.RootElement.TryGetProperty("rejected", out var r))
                        rejected = r.ValueKind == JsonValueKind.String ? r.GetString() : r.GetRawText();
                }
                catch (JsonException) { /* جسم غير متوقع مع 201: نعتبره مقبولًا ولا نكرر الإرسال */ }

                if (rejected is not null && Digits.IsMatch(rejected))
                    throw new SmsDeliveryException("SMS provider rejected the recipient.", transient: false);
                return;
            }

            // 401: مفتاح خاطئ. 400: رصيد/اسم مرسل/رقم/IP غير مصرّح. لا نسجل جسم الرد (قد يحوي أرقامًا).
            var transient = (int)res.StatusCode is 429 or >= 500;
            throw new SmsDeliveryException($"SMS provider returned HTTP {(int)res.StatusCode}.", transient);
        }
    }
}

/// <summary>تطبيع الأرقام السعودية إلى صيغة تقنيات: 9665XXXXXXXX بلا + ولا 00.</summary>
public static class SmsPhone
{
    public static string? ToTaqnyat(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return null;
        var d = new string(phone.Where(char.IsAsciiDigit).ToArray());
        if (d.StartsWith("00")) d = d[2..];
        if (d.StartsWith("05") && d.Length == 10) d = "966" + d[1..];
        else if (d.StartsWith("5") && d.Length == 9) d = "966" + d;
        return d.Length == 12 && d.StartsWith("9665") ? d : null;
    }
}
