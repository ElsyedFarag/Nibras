using System.Collections.Concurrent;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Nibras.Infrastructure.Notifications;
using Nibras.Infrastructure.Persistence;

namespace Nibras.Api.Infrastructure;

/// <summary>إعدادات التنبيه التشغيلي: Alerts:Email = عنوان المسؤول. فارغ = معطّل (لا شيء يُرسل).</summary>
public sealed class AlertOptions
{
    public const string Section = "Alerts";
    public string Email { get; set; } = "";

    /// <summary>أقل مدة (بالدقائق) بين تنبيهين من النوع نفسه؛ تمنع إغراق صندوقك عند عطل متكرر.</summary>
    public int ThrottleMinutes { get; set; } = 15;
}

/// <summary>
/// ينبّه المسؤول بالبريد عند عطل غير متوقع (500). لا يحمل البريد رسالة الاستثناء ولا أي بيانات مستخدم:
/// نوع الاستثناء والمسار ومعرّف الارتباط (CorrelationId) للبحث عنه في السجل. الإرسال في الخلفية ولا يُبطئ الطلب ولا يُفشله.
/// </summary>
public sealed class OpsAlerter(AlertOptions options, IEmailClient? email, TimeProvider clock, ILogger<OpsAlerter> logger)
{
    private readonly ConcurrentDictionary<string, DateTime> _last = new();

    public bool Enabled => email is not null && !string.IsNullOrWhiteSpace(options.Email);

    /// <summary>true إن أُرسل (أو بدأ إرساله)؛ false إن عُطِّل أو خُنق بالفترة الزمنية.</summary>
    public bool Notify(string key, string subject, string body)
    {
        if (!Enabled) return false;
        var now = clock.GetUtcNow().UtcDateTime;
        var window = TimeSpan.FromMinutes(Math.Max(1, options.ThrottleMinutes));
        var allowed = false;
        _last.AddOrUpdate(key,
            _ => { allowed = true; return now; },
            (_, prev) => { if (now - prev >= window) { allowed = true; return now; } return prev; });
        if (!allowed) return false;

        _ = Task.Run(async () =>
        {
            try { await email!.SendAsync(options.Email.Trim(), subject, body, CancellationToken.None); }
            catch (Exception ex) { logger.LogWarning("Ops alert email failed: {Type}", ex.GetType().Name); }
        });
        return true;
    }
}

/// <summary>جاهزية الخدمة: اتصال قاعدة البيانات. أبسط فحص يلتقط تعطل القاعدة أو كلمة مرور خاطئة. /health يبقى فحص حياة خفيفًا بلا قاعدة.</summary>
public sealed class DatabaseReadyCheck(NibrasDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            return await db.Database.CanConnectAsync(cts.Token)
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("Database unreachable.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Database check failed: " + ex.GetType().Name);
        }
    }
}
