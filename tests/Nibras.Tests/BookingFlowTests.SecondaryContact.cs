using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Nibras.Domain.Identity;

namespace Nibras.Tests;

// وسيلة تواصل ثانوية: من سجّل بجوال يضيف بريدًا ويوثّقه برمز، وهي للتواصل والإشعارات فقط لا للدخول.
public sealed partial class BookingFlowTests
{
    private async Task<string> PlainUserToken()
    {
        var (phone, _) = await RegisterPlainUser();
        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = phone, password = Password });
        return (await Json(login)).GetProperty("accessToken").GetString()!;
    }

    private Task<HttpResponseMessage> PutContact(string token, string identifier) =>
        _client.SendAsync(Req(HttpMethod.Put, "/api/v1/me/contact", token, new { identifier }));

    [Fact]
    public async Task Phone_user_adds_an_email_verifies_it_and_cannot_log_in_with_it()
    {
        var token = await PlainUserToken();
        var email = $"second-{Guid.NewGuid():N}@example.com";

        var set = await PutContact(token, email);
        set.StatusCode.Should().Be(HttpStatusCode.OK);
        var status = await Json(set);
        status.GetProperty("primaryContact").GetString().Should().Be("Phone");
        status.GetProperty("secondaryVerified").GetBoolean().Should().BeFalse();

        var before = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/profile", token)));
        before.GetProperty("email").GetString().Should().Be(email);
        before.GetProperty("emailVerified").GetBoolean().Should().BeFalse();
        before.GetProperty("primaryContact").GetString().Should().Be("Phone");

        var wrong = await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/me/contact/verify", token, new { code = "000000" }));
        wrong.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var code = factory.Otp.LastCodeFor(email, OtpPurpose.VerifyContact)!;
        var ok = await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/me/contact/verify", token, new { code }));
        ok.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(ok)).GetProperty("secondaryVerified").GetBoolean().Should().BeTrue();

        var after = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/profile", token)));
        after.GetProperty("emailVerified").GetBoolean().Should().BeTrue();

        // الدخول بالوسيلة الثانوية غير مسموح
        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = email, password = Password });
        login.StatusCode.Should().NotBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Secondary_contact_must_be_the_other_kind_and_unique()
    {
        var token = await PlainUserToken();
        // مسجّل بجوال: إضافة جوال آخر مرفوضة
        (await PutContact(token, "0555555555")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var email = $"dup-{Guid.NewGuid():N}@example.com";
        (await PutContact(token, email)).StatusCode.Should().Be(HttpStatusCode.OK);

        var other = await PlainUserToken();
        (await PutContact(other, email)).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Secondary_contact_can_be_replaced_and_removed()
    {
        var token = await PlainUserToken();
        var first = $"a-{Guid.NewGuid():N}@example.com";
        var second = $"b-{Guid.NewGuid():N}@example.com";
        (await PutContact(token, first)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PutContact(token, second)).StatusCode.Should().Be(HttpStatusCode.OK);

        var profile = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/profile", token)));
        profile.GetProperty("email").GetString().Should().Be(second);
        profile.GetProperty("emailVerified").GetBoolean().Should().BeFalse();

        var del = await _client.SendAsync(Req(HttpMethod.Delete, "/api/v1/me/contact", token));
        del.StatusCode.Should().Be(HttpStatusCode.OK);
        var gone = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/profile", token)));
        gone.GetProperty("email").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);

        (await _client.SendAsync(Req(HttpMethod.Delete, "/api/v1/me/contact", token))).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }
}
