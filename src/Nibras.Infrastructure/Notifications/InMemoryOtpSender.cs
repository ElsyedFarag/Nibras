using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Nibras.Application.Abstractions;
using Nibras.Domain.Identity;

namespace Nibras.Infrastructure.Notifications;

public sealed record SentOtp(OtpChannel Channel, string Destination, string Code, OtpPurpose Purpose);

/// <summary>
/// تنفيذ تجريبي (Fake) لـ IOtpSender: لا يرسل شيئًا فعليًا ويحتفظ بالرموز في الذاكرة للاختبارات.
/// لا يُسجَّل الرمز في السجلات. مزود SMS/البريد الحقيقي يُضاف لاحقًا خلف IOtpSender،
/// ويمنع Program.cs التشغيل في Production ما دام هذا التنفيذ هو المسجَّل.
/// </summary>
public sealed class InMemoryOtpSender(ILogger<InMemoryOtpSender> logger, Microsoft.Extensions.Configuration.IConfiguration config) : IOtpSender
{
    // للتطوير المحلي فقط: Dev:LogOtpCodes=true يطبع الرمز في السجل ليكمل المطوّر التسجيل دون مزود SMS.
    // الافتراضي false، وهو مفعّل في appsettings.Development.json فقط. المرسل الوهمي نفسه محظور في Production.
    private readonly bool _logCodes = bool.TryParse(config["Dev:LogOtpCodes"], out var v) && v;

    private readonly ConcurrentQueue<SentOtp> _sent = new();

    public IReadOnlyCollection<SentOtp> Sent => _sent.ToArray();

    public Task SendAsync(OtpChannel channel, string destination, string code, OtpPurpose purpose, CancellationToken ct)
    {
        _sent.Enqueue(new SentOtp(channel, destination, code, purpose));
        if (_logCodes)
            logger.LogWarning("DEV ONLY OTP for {Destination} ({Purpose}): {Code}", destination, purpose, code);
        else
            logger.LogInformation("Fake OTP sender: {Purpose} code queued via {Channel} (code not logged).", purpose, channel);
        return Task.CompletedTask;
    }

    public string? LastCodeFor(string destination, OtpPurpose purpose) =>
        _sent.Reverse().FirstOrDefault(s => s.Destination == destination && s.Purpose == purpose)?.Code;
}
