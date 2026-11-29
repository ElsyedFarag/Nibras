using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Nibras.Application.Abstractions;
using Nibras.Domain.Identity;

namespace Nibras.Infrastructure.Notifications;

/// <summary>
/// OTP عبر SMS، وعبر البريد عند ضبط مزود البريد. إن لم يُضبط مزود البريد تفشل قناته بوضوح بدل ادعاء الإرسال.
/// الرمز لا يُسجَّل ولا يرد في أي رسالة خطأ.
/// </summary>
public sealed class SmsOtpSender(ISmsClient sms, ILogger<SmsOtpSender> logger, IEmailClient? email = null) : IOtpSender
{
    public async Task SendAsync(OtpChannel channel, string destination, string code, OtpPurpose purpose, CancellationToken ct)
    {
        var reset = purpose == OtpPurpose.ResetPassword;

        if (channel == OtpChannel.Email)
        {
            if (email is null)
                throw new NotSupportedException("No email provider is configured; OTP via email is unavailable.");
            await email.SendAsync(destination,
                reset ? "نبراس: رمز استعادة كلمة المرور" : "نبراس: رمز التحقق",
                (reset ? $"رمز استعادة كلمة المرور: {code}" : $"رمز التحقق: {code}") +
                "\nصالح لمدة قصيرة. لا تشاركه مع أحد، ولن يطلبه منك فريق نبراس.", ct);
            logger.LogInformation("OTP email sent ({Purpose}); code and address not logged.", purpose);
            return;
        }

        var text = reset
            ? $"نبراس: رمز استعادة كلمة المرور {code}. لا تشاركه مع أحد."
            : $"نبراس: رمز التحقق {code}. لا تشاركه مع أحد.";

        await sms.SendAsync(destination, text, ct);
        logger.LogInformation("OTP SMS sent ({Purpose}); code and number not logged.", purpose);
    }
}

/// <summary>
/// قنوات الإشعارات الخارجية: SMS على الجوال الموثَّق، والبريد على البريد الموثَّق عند ضبط مزود البريد.
/// فشل البريد لا يُفشل الإرسال ولا يمنع SMS (يُسجَّل بنوع الإشعار فقط)، كي لا يتكرر SMS عند إعادة المحاولة.
/// مستخدم بلا جوال/بريد موثَّق: تُتخطى القناة بلا خطأ.
/// </summary>
public sealed class SmsOutboundNotifier(
    ISmsClient sms, IServiceScopeFactory scopes, ILogger<SmsOutboundNotifier> logger, IEmailClient? email = null)
    : IOutboundNotifier
{
    public async Task SendAsync(Guid userId, string type, string title, string body, NotificationChannels channels, CancellationToken ct)
    {
        if (channels.HasFlag(NotificationChannels.Email))
        {
            if (email is null)
                logger.LogWarning("Email channel requested for {Type} but no email provider is configured; skipped.", type);
            else
                await TrySendEmailAsync(userId, type, title, body, ct);
        }

        if (!channels.HasFlag(NotificationChannels.Sms)) return;

        string? phone;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            phone = await db.Users.AsNoTracking()
                .Where(u => u.Id == userId && u.PhoneNumberConfirmed)
                .Select(u => u.PhoneNumber).FirstOrDefaultAsync(ct);
        }

        if (string.IsNullOrEmpty(phone))
        {
            logger.LogInformation("SMS for {Type} skipped: user has no confirmed phone.", type);
            return;
        }

        await sms.SendAsync(phone, string.IsNullOrWhiteSpace(title) ? body : $"{title}\n{body}", ct);
    }

    private async Task TrySendEmailAsync(Guid userId, string type, string title, string body, CancellationToken ct)
    {
        try
        {
            string? address;
            using (var scope = scopes.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
                address = await db.Users.AsNoTracking()
                    .Where(u => u.Id == userId && u.EmailConfirmed)
                    .Select(u => u.Email).FirstOrDefaultAsync(ct);
            }

            if (string.IsNullOrEmpty(address))
            {
                logger.LogInformation("Email for {Type} skipped: user has no confirmed email.", type);
                return;
            }

            await email!.SendAsync(address, string.IsNullOrWhiteSpace(title) ? "نبراس" : title, body, ct);
        }
        catch (Exception ex) when (ex is EmailDeliveryException or InvalidOperationException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Email for {Type} failed: {Reason}", type, ex.Message);
        }
    }
}
