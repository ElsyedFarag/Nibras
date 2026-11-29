using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Nibras.Domain.Identity;
using Nibras.Infrastructure.Notifications;

namespace Nibras.Tests;

public sealed class EmailTests
{
    private sealed class RecordingEmail : IEmailClient
    {
        public List<(string To, string Subject, string Body)> Sent { get; } = [];
        public Task SendAsync(string to, string subject, string body, CancellationToken ct)
        {
            Sent.Add((to, subject, body));
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingSms : ISmsClient
    {
        public int Calls;
        public Task SendAsync(string phone, string text, CancellationToken ct) { Calls++; return Task.CompletedTask; }
    }

    [Fact]
    public async Task Otp_over_email_uses_the_email_client_and_never_sms()
    {
        var email = new RecordingEmail();
        var sms = new RecordingSms();
        var sender = new SmsOtpSender(sms, NullLogger<SmsOtpSender>.Instance, email);

        await sender.SendAsync(OtpChannel.Email, "a@b.sa", "654321", OtpPurpose.ResetPassword, default);

        email.Sent.Should().ContainSingle();
        email.Sent[0].To.Should().Be("a@b.sa");
        email.Sent[0].Body.Should().Contain("654321");
        sms.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Otp_over_sms_still_uses_sms_when_email_is_configured()
    {
        var email = new RecordingEmail();
        var sms = new RecordingSms();
        var sender = new SmsOtpSender(sms, NullLogger<SmsOtpSender>.Instance, email);

        await sender.SendAsync(OtpChannel.Sms, "+966500000000", "111222", OtpPurpose.VerifyAccount, default);

        sms.Calls.Should().Be(1);
        email.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Otp_over_email_without_provider_fails_loudly()
    {
        var sender = new SmsOtpSender(new RecordingSms(), NullLogger<SmsOtpSender>.Instance);
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            sender.SendAsync(OtpChannel.Email, "a@b.sa", "123456", OtpPurpose.VerifyAccount, default));
    }

    [Fact]
    public async Task Smtp_client_rejects_a_malformed_recipient_before_any_network_call()
    {
        var client = new SmtpEmailClient(Options.Create(new EmailOptions
        {
            Provider = "Smtp", Host = "localhost", FromAddress = "noreply@example.sa"
        }));

        var ex = await Assert.ThrowsAsync<EmailDeliveryException>(() => client.SendAsync("not-an-email", "s", "b", default));
        ex.Transient.Should().BeFalse();
    }

    [Fact]
    public void Options_select_provider_case_insensitively()
    {
        new EmailOptions { Provider = "smtp" }.IsSmtp.Should().BeTrue();
        new EmailOptions().IsSmtp.Should().BeFalse();
    }

    [Fact]
    public async Task Unavailable_sms_client_refuses_instead_of_pretending()
    {
        await Assert.ThrowsAsync<NotSupportedException>(() => new UnavailableSmsClient().SendAsync("+966500000000", "x", default));
    }

    [Fact]
    public async Task Dev_log_sms_client_completes_without_sending_anything()
    {
        await new DevLogSmsClient(NullLogger<DevLogSmsClient>.Instance).SendAsync("+966500000000", "رمز 123456", default);
    }

    [Fact]
    public void Template_shows_the_code_in_a_big_box_and_keeps_rtl_branding()
    {
        var html = EmailTemplate.Render("نبراس: رمز التحقق", "رمز التحقق: 482913\nصالح لمدة قصيرة. لا تشاركه مع أحد.");

        html.Should().Contain("dir=\"rtl\"").And.Contain("نبراس");
        html.Should().Contain(">482913</div>");           // بطاقة الرمز
        html.Should().NotContain(">رمز التحقق: 482913</p>"); // الرمز ليس فقرة عادية، بل في البطاقة (والمعاينة المخفية وحدها تكرره)
        html.Should().Contain("لا تشاركه مع أحد");
        html.Should().NotContain("<h1 style=\"margin:0 0 16px;font-size:20px;line-height:1.6;color:#161b3d\">نبراس:"); // البادئة تُحذف من العنوان
    }

    [Fact]
    public void Template_encodes_html_so_titles_and_bodies_cannot_inject_markup()
    {
        var html = EmailTemplate.Render("<script>alert(1)</script>", "مرحبًا <b>x</b> & \"y\"");

        html.Should().NotContain("<script>").And.NotContain("<b>x</b>");
        html.Should().Contain("&lt;script&gt;").And.Contain("&lt;b&gt;x&lt;/b&gt;").And.Contain("&amp;");
    }

    [Theory]
    [InlineData("https://nibras-edu.runasp.net", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Template_adds_the_open_button_only_for_a_real_http_address(string? url, bool expected)
    {
        EmailTemplate.Render("عنوان", "نص", url).Contains("افتح نبراس").Should().Be(expected);
    }

    [Theory]
    [InlineData(1, "ثانية واحدة")]
    [InlineData(2, "ثانيتين")]
    [InlineData(7, "7 ثوانٍ")]
    [InlineData(45, "45 ثانية")]
    [InlineData(60, "دقيقة واحدة")]
    [InlineData(61, "دقيقتين")]
    [InlineData(5 * 60, "5 دقائق")]
    [InlineData(14 * 60 + 30, "15 دقيقة")]
    [InlineData(3600, "ساعة واحدة")]
    [InlineData(2 * 3600, "ساعتين")]
    public void Arabic_duration_is_grammatical_and_rounds_up(int seconds, string expected)
    {
        Nibras.Application.Common.ArabicDuration.Format(TimeSpan.FromSeconds(seconds)).Should().Be(expected);
    }
}
