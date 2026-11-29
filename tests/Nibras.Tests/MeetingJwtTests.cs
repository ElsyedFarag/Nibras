using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Nibras.Application.Abstractions;
using Nibras.Infrastructure.Meetings;

namespace Nibras.Tests;

public class MeetingJwtTests
{
    private static readonly string Secret = new('s', 48);
    private static readonly DateTime Expires = DateTime.UtcNow.AddHours(3);
    private static readonly Guid User = Guid.NewGuid();

    private static string TokenOf(string url) => url.Split("?jwt=")[1];

    private static JsonElement Payload(string jwt)
    {
        var p = jwt.Split('.')[1].Replace('-', '+').Replace('_', '/');
        p = p.PadRight(p.Length + (4 - p.Length % 4) % 4, '=');
        return JsonDocument.Parse(Convert.FromBase64String(p)).RootElement;
    }

    private static JsonElement Header(string jwt)
    {
        var p = jwt.Split('.')[0].Replace('-', '+').Replace('_', '/');
        p = p.PadRight(p.Length + (4 - p.Length % 4) % 4, '=');
        return JsonDocument.Parse(Convert.FromBase64String(p)).RootElement;
    }

    private static JitsiMeetingProvider SelfHosted(string? appId = "nibras-app", string? secret = null) =>
        new(Options.Create(new MeetingOptions { Provider = "Jitsi", BaseUrl = "https://meet.example.sa", JwtAppId = appId ?? "", JwtSecret = secret ?? "" }), TimeProvider.System);

    [Fact]
    public async Task Self_hosted_without_jwt_keeps_the_plain_room_url()
    {
        var p = SelfHosted(appId: null);
        var room = await p.CreateRoomAsync(Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow.AddHours(1), default);
        room.Url.Should().StartWith("https://meet.example.sa/nibras-");
        p.JoinUrl(room.Url, new MeetingParticipant(User, "سارة", false), Expires).Should().Be(room.Url);
    }

    [Fact]
    public async Task Self_hosted_with_jwt_issues_a_signed_per_user_token_with_moderator_only_for_the_teacher()
    {
        var p = SelfHosted(secret: Secret);
        var room = await p.CreateRoomAsync(Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow.AddHours(1), default);
        var roomName = room.Url.Split('/').Last();

        var teacher = p.JoinUrl(room.Url, new MeetingParticipant(User, "الأستاذة نور", true), Expires);
        var student = p.JoinUrl(room.Url, new MeetingParticipant(Guid.NewGuid(), "سارة", false), Expires);

        // التوقيع صحيح بسرّ المشاركة
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(TokenOf(teacher), new TokenValidationParameters
        {
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret)),
            ValidIssuer = "nibras-app", ValidAudience = "jitsi"
        });
        result.IsValid.Should().BeTrue();

        var t = Payload(TokenOf(teacher));
        t.GetProperty("room").GetString().Should().Be(roomName);
        t.GetProperty("sub").GetString().Should().Be("meet.example.sa");
        t.GetProperty("context").GetProperty("user").GetProperty("moderator").GetBoolean().Should().BeTrue();
        t.GetProperty("context").GetProperty("user").GetProperty("name").GetString().Should().Be("الأستاذة نور");
        t.GetProperty("context").GetProperty("features").GetProperty("recording").GetBoolean().Should().BeFalse();   // لا تسجيل (FR-ONL-04)

        Payload(TokenOf(student)).GetProperty("context").GetProperty("user").GetProperty("moderator").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Jaas_builds_the_8x8_room_url_and_signs_with_the_private_key_and_kid()
    {
        using var rsa = RSA.Create(2048);
        var o = new MeetingOptions
        {
            Provider = "JaaS", JaasAppId = "vpaas-magic-cookie-abc", JaasKeyId = "vpaas-magic-cookie-abc/key1",
            JaasPrivateKey = rsa.ExportPkcs8PrivateKeyPem()
        };
        o.Problem().Should().BeNull();
        using var p = new JaasMeetingProvider(Options.Create(o), TimeProvider.System);

        var room = await p.CreateRoomAsync(Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow.AddHours(1), default);
        room.Url.Should().StartWith("https://8x8.vc/vpaas-magic-cookie-abc/nibras-");

        var url = p.JoinUrl(room.Url, new MeetingParticipant(User, "الأستاذة نور", true), Expires);
        var jwt = TokenOf(url);
        Header(jwt).GetProperty("kid").GetString().Should().Be("vpaas-magic-cookie-abc/key1");
        Header(jwt).GetProperty("alg").GetString().Should().Be("RS256");

        var ok = await new JsonWebTokenHandler().ValidateTokenAsync(jwt, new TokenValidationParameters
        {
            IssuerSigningKey = new RsaSecurityKey(rsa.ExportParameters(false)),
            ValidIssuer = "chat", ValidAudience = "jitsi"
        });
        ok.IsValid.Should().BeTrue();

        var pay = Payload(jwt);
        pay.GetProperty("sub").GetString().Should().Be("vpaas-magic-cookie-abc");
        pay.GetProperty("room").GetString().Should().Be(room.Url.Split('/').Last());
        pay.GetProperty("context").GetProperty("user").GetProperty("moderator").GetString().Should().Be("true");
        pay.GetProperty("context").GetProperty("features").GetProperty("recording").GetString().Should().Be("false");
    }

    [Theory]
    [InlineData("Fake", "", "", "", "", "", true)]
    [InlineData("Jitsi", "https://meet.example.sa", "", "", "", "", true)]
    [InlineData("Jitsi", "http://meet.example.sa", "", "", "", "", false)]         // https فقط
    [InlineData("Jitsi", "https://meet.example.sa", "app", "", "", "", false)]      // معرّف بلا سرّ
    [InlineData("Jitsi", "https://meet.example.sa", "app", "short", "", "", false)] // سرّ أقصر من 32
    [InlineData("JaaS", "", "", "", "vpaas-x", "kid", false)]                        // بلا مفتاح خاص
    [InlineData("JaaS", "", "", "", "vpaas-x", "short-key-id", false)]               // kid ناقص: لا بد من AppId/KeyId
    [InlineData("Zoom", "https://x", "", "", "", "", false)]
    public void Options_validation(string provider, string baseUrl, string appId, string secret, string jaasApp, string kid, bool valid)
    {
        var o = new MeetingOptions { Provider = provider, BaseUrl = baseUrl, JwtAppId = appId, JwtSecret = secret, JaasAppId = jaasApp, JaasKeyId = kid };
        (o.Problem() is null).Should().Be(valid);
    }

    [Fact]
    public void Jaas_requires_the_full_key_id_with_the_app_id_prefix()
    {
        using var rsa = RSA.Create(2048);
        var pem = rsa.ExportPkcs8PrivateKeyPem();
        new MeetingOptions { Provider = "JaaS", JaasAppId = "vpaas-magic-cookie-abc", JaasKeyId = "key1", JaasPrivateKey = pem }
            .Problem().Should().Contain("full key id");
        new MeetingOptions { Provider = "JaaS", JaasAppId = "vpaas-magic-cookie-abc", JaasKeyId = "vpaas-magic-cookie-OTHER/key1", JaasPrivateKey = pem }
            .Problem().Should().Contain("full key id");
        new MeetingOptions { Provider = "JaaS", JaasAppId = "vpaas-magic-cookie-abc", JaasKeyId = "vpaas-magic-cookie-abc/key1", JaasPrivateKey = pem }
            .Problem().Should().BeNull();
    }

    [Fact]
    public async Task Token_validity_starts_with_clock_skew_margin_and_carries_iat()
    {
        using var rsa = RSA.Create(2048);
        using var p = new JaasMeetingProvider(Options.Create(new MeetingOptions
        { Provider = "JaaS", JaasAppId = "a", JaasKeyId = "a/k", JaasPrivateKey = rsa.ExportPkcs8PrivateKeyPem() }), TimeProvider.System);
        var room = await p.CreateRoomAsync(Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow.AddHours(1), default);
        var pay = Payload(TokenOf(p.JoinUrl(room.Url, new MeetingParticipant(User, "س", true), Expires)));
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        pay.GetProperty("nbf").GetInt64().Should().BeLessThan(now - 8 * 60);   // هامش ≥ 8 دقائق للخلف
        pay.GetProperty("iat").GetInt64().Should().BeLessThanOrEqualTo(now);
        pay.GetProperty("exp").GetInt64().Should().BeGreaterThan(now);
    }

    [Fact]
    public void Jaas_rejects_a_private_key_that_is_not_pem()
    {
        new MeetingOptions { Provider = "JaaS", JaasAppId = "a", JaasKeyId = "a/b", JaasPrivateKey = "not a key" }
            .Problem().Should().Contain("PEM");
    }

    [Fact]
    public void Jaas_accepts_a_pem_pasted_with_escaped_newlines_as_in_secrets_json()
    {
        using var rsa = RSA.Create(2048);
        var oneLine = rsa.ExportPkcs8PrivateKeyPem().Replace("\r\n", "\n").Replace("\n", "\\n");
        new MeetingOptions { Provider = "JaaS", JaasAppId = "a", JaasKeyId = "a/b", JaasPrivateKey = oneLine }.Problem().Should().BeNull();
    }
}
