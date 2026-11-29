using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Domain.Identity;
using Nibras.Infrastructure.Notifications;

namespace Nibras.Tests;

/// <summary>اختبارات عقد Taqnyat بمعالج HTTP وهمي. لا اتصال بالخدمة الحية؛ السلوك مبني على وثائقهم العامة فقط.</summary>
public class TaqnyatSmsTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Req, string? Body)> Calls { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            Calls.Add((request, body));
            return respond(request, body);
        }
    }

    private sealed class Factory(HttpMessageHandler h) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(h, disposeHandler: false) { BaseAddress = new Uri("https://api.taqnyat.sa/") };
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string json) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static (TaqnyatSmsClient Client, StubHandler Handler) Make(Func<HttpRequestMessage, string?, HttpResponseMessage> respond)
    {
        var handler = new StubHandler(respond);
        var opts = Options.Create(new SmsOptions { Provider = "Taqnyat", ApiKey = "test-key-0123456789", SenderName = "Nibras" });
        return (new TaqnyatSmsClient(new Factory(handler), opts), handler);
    }

    private const string Ok = """{"statusCode":201,"messageId":1,"accepted":"[966500000000,]","rejected":"[]"}""";

    [Theory]
    [InlineData("+966500000000", "966500000000")]
    [InlineData("0500000000", "966500000000")]
    [InlineData("500000000", "966500000000")]
    [InlineData("00966500000000", "966500000000")]
    [InlineData("+966 50 000 0000", "966500000000")]
    [InlineData("+9661112345678", null)]
    [InlineData("+971500000000", null)]
    [InlineData("abc", null)]
    [InlineData("", null)]
    public void Phone_is_normalised_to_taqnyat_format(string input, string? expected) =>
        SmsPhone.ToTaqnyat(input).Should().Be(expected);

    [Fact]
    public async Task Sends_expected_request_shape_with_bearer_and_utf8_arabic()
    {
        var (client, h) = Make((_, _) => Json(HttpStatusCode.Created, Ok));

        await client.SendAsync("+966500000000", "نبراس: رمز التحقق 123456", default);

        var (req, body) = h.Calls.Single();
        req.Method.Should().Be(HttpMethod.Post);
        req.RequestUri!.AbsolutePath.Should().Be("/v1/messages");
        req.Headers.Authorization!.Scheme.Should().Be("Bearer");
        req.Headers.Authorization.Parameter.Should().Be("test-key-0123456789");

        using var doc = JsonDocument.Parse(body!);
        doc.RootElement.GetProperty("recipients")[0].GetInt64().Should().Be(966500000000);
        doc.RootElement.GetProperty("body").GetString().Should().Be("نبراس: رمز التحقق 123456");
        doc.RootElement.GetProperty("sender").GetString().Should().Be("Nibras");
    }

    [Fact]
    public async Task Rejected_recipient_with_201_is_a_permanent_failure()
    {
        var (client, _) = Make((_, _) => Json(HttpStatusCode.Created,
            """{"statusCode":201,"accepted":"[]","rejected":"[966500000000,]"}"""));

        var ex = await Assert.ThrowsAsync<SmsDeliveryException>(() => client.SendAsync("+966500000000", "x", default));
        ex.Transient.Should().BeFalse();
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, false)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.BadGateway, true)]
    public async Task Http_errors_are_classified_and_never_echo_body_or_number(HttpStatusCode code, bool transient)
    {
        var (client, _) = Make((_, _) => Json(code, """{"message":"insufficient balance for 966500000000"}"""));

        var ex = await Assert.ThrowsAsync<SmsDeliveryException>(() => client.SendAsync("+966500000000", "secret-text", default));

        ex.Transient.Should().Be(transient);
        ex.Message.Should().NotContain("966500000000").And.NotContain("secret-text").And.NotContain("test-key");
    }

    [Fact]
    public async Task Network_failure_is_transient()
    {
        var (client, _) = Make((_, _) => throw new HttpRequestException("boom 966500000000"));

        var ex = await Assert.ThrowsAsync<SmsDeliveryException>(() => client.SendAsync("+966500000000", "x", default));

        ex.Transient.Should().BeTrue();
        ex.Message.Should().NotContain("966500000000");
    }

    [Fact]
    public async Task Invalid_number_never_calls_the_provider()
    {
        var (client, h) = Make((_, _) => Json(HttpStatusCode.Created, Ok));

        await Assert.ThrowsAsync<SmsDeliveryException>(() => client.SendAsync("+971500000000", "x", default));

        h.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Otp_sender_sends_code_over_sms_and_refuses_email()
    {
        var (client, h) = Make((_, _) => Json(HttpStatusCode.Created, Ok));
        var sender = new SmsOtpSender(client, NullLogger<SmsOtpSender>.Instance);

        await sender.SendAsync(OtpChannel.Sms, "+966500000000", "123456", OtpPurpose.VerifyAccount, default);

        h.Calls.Single().Body.Should().Contain("123456");
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            sender.SendAsync(OtpChannel.Email, "a@b.sa", "123456", OtpPurpose.VerifyAccount, default));
        h.Calls.Should().HaveCount(1);
    }

    [Fact]
    public void Options_select_provider_case_insensitively()
    {
        new SmsOptions { Provider = "taqnyat" }.IsTaqnyat.Should().BeTrue();
        new SmsOptions().IsTaqnyat.Should().BeFalse();
    }
}
