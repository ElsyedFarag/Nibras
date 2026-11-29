using System.Net;
using System.Net.Mail;
using System.Text;
using Microsoft.Extensions.Options;

namespace Nibras.Infrastructure.Notifications;

public sealed class EmailDeliveryException(string message, bool transient) : Exception(message)
{
    public bool Transient { get; } = transient;
}

public interface IEmailClient
{
    /// <summary>يرسل رسالة نصية إلى عنوان واحد. يرمي <see cref="EmailDeliveryException"/> عند الفشل (بلا كشف العنوان أو النص).</summary>
    Task SendAsync(string to, string subject, string body, CancellationToken ct);
}

/// <summary>إرسال عبر SMTP بحزمة System.Net.Mail (بلا اعتماد خارجي). لم يُجرَّب ضد خادم حي؛ الاختبارات بوهمي.</summary>
public sealed class SmtpEmailClient(IOptions<EmailOptions> options) : IEmailClient
{
    public async Task SendAsync(string to, string subject, string body, CancellationToken ct)
    {
        var o = options.Value;
        MailAddress recipient;
        try { recipient = new MailAddress(to.Trim()); }
        catch (FormatException) { throw new EmailDeliveryException("Recipient address is invalid.", transient: false); }

        using var message = new MailMessage
        {
            From = new MailAddress(o.FromAddress, o.FromName, Encoding.UTF8),
            Subject = subject,
            SubjectEncoding = Encoding.UTF8,
            Body = body,
            BodyEncoding = Encoding.UTF8,
            IsBodyHtml = false
        };
        message.To.Add(recipient);
        // نسخة HTML منسّقة بجانب النص العادي (multipart/alternative): العميل يعرض الأنسب له
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(
            EmailTemplate.Render(subject, body, o.SiteUrl), Encoding.UTF8, "text/html"));

        using var smtp = new SmtpClient(o.Host, o.Port)
        {
            EnableSsl = o.UseSsl,
            Timeout = Math.Clamp(o.TimeoutSeconds, 3, 120) * 1000,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            Credentials = string.IsNullOrEmpty(o.Username) ? null : new NetworkCredential(o.Username, o.Password)
        };

        try
        {
            await smtp.SendMailAsync(message, ct);
        }
        catch (SmtpFailedRecipientException)
        {
            throw new EmailDeliveryException("Mail server rejected the recipient.", transient: false);
        }
        catch (Exception ex) when (ex is SmtpException or OperationCanceledException or InvalidOperationException)
        {
            if (ct.IsCancellationRequested) throw;
            throw new EmailDeliveryException("Mail server unreachable, timed out or refused the message.", transient: true);
        }
    }
}
