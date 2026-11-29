using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Nibras.Application.Abstractions;

namespace Nibras.Infrastructure.Meetings;

public sealed class MeetingOptions
{
    public const string Section = "Meetings";

    /// <summary>Fake (افتراضي، للتطوير والاختبار) أو Jitsi (خادم Jitsi Meet خاص بك) أو JaaS (Jitsi as a Service من 8x8).</summary>
    public string Provider { get; set; } = "Fake";

    /// <summary>Jitsi المستضاف ذاتيًا مع مصادقة JWT (اختياري): معرّف التطبيق والسرّ (HS256، 32 حرفًا فأكثر) كما في إعداد prosody.</summary>
    public string JwtAppId { get; set; } = "";
    public string JwtSecret { get; set; } = "";

    /// <summary>JaaS: AppId (vpaas-magic-cookie-…) ومعرّف المفتاح الكامل (kid، مثل vpaas-magic-cookie-…/abc123) والمفتاح الخاص PEM (RS256).</summary>
    public string JaasAppId { get; set; } = "";
    public string JaasKeyId { get; set; } = "";
    public string JaasPrivateKey { get; set; } = "";

    /// <summary>أصل خادم Jitsi (مثل https://meet.example.sa). يلزم لـ Jitsi. يُفضَّل خادم مستضاف داخل المملكة ومراجعة نقل البيانات.</summary>
    public string BaseUrl { get; set; } = "";

    public bool IsJitsi => Provider.Equals("Jitsi", StringComparison.OrdinalIgnoreCase);
    public bool IsJaas => Provider.Equals("JaaS", StringComparison.OrdinalIgnoreCase);
    public bool HasJitsiJwt => JwtAppId.Length > 0 && JwtSecret.Length >= 32;

    /// <summary>يعيد سبب فساد الإعدادات (للفشل المبكر عند الإقلاع) أو null إن كانت سليمة.</summary>
    public string? Problem()
    {
        if (Provider.Equals("Fake", StringComparison.OrdinalIgnoreCase)) return null;
        if (IsJitsi)
        {
            if (!(Uri.TryCreate(BaseUrl, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps)) return "Meetings:BaseUrl must be an absolute https URL for Jitsi.";
            if ((JwtAppId.Length > 0 || JwtSecret.Length > 0) && !HasJitsiJwt) return "Meetings:JwtAppId and Meetings:JwtSecret (>= 32 chars) must be set together.";
            return null;
        }
        if (IsJaas)
        {
            if (JaasAppId.Length == 0 || JaasKeyId.Length == 0 || JaasPrivateKey.Length == 0) return "Meetings:JaasAppId, JaasKeyId and JaasPrivateKey are required for JaaS.";
            // الخطأ الأشيع: لصق معرّف المفتاح القصير فقط. يجب أن يكون الـ kid كاملًا بالشكل AppId/KeyId (كما تنسخه لوحة JaaS)
            if (!JaasKeyId.StartsWith(JaasAppId + "/", StringComparison.Ordinal)) return "Meetings:JaasKeyId must be the full key id in the form '<JaasAppId>/<key id>' (copy it from the JaaS console).";
            try { using var rsa = RSA.Create(); rsa.ImportFromPem(JaasPrivateKey.Replace("\\n", "\n")); }
            catch (Exception) { return "Meetings:JaasPrivateKey is not a valid PEM private key."; }
            return null;
        }
        return "Meetings:Provider must be Fake, Jitsi or JaaS.";
    }
}

internal static class RoomNames
{
    /// <summary>اسم غرفة عشوائي قوي (128 بت) غير قابل للتخمين؛ لا يتضمن معرّف الحجز ولا بيانات شخصية.</summary>
    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
}

/// <summary>تنفيذ تجريبي: لا يتصل بأي خدمة ويُرجع رابطًا وهميًا فريدًا. ممنوع في Production.</summary>
public sealed class FakeMeetingProvider : IMeetingProvider
{
    public Task<MeetingRoom> CreateRoomAsync(Guid bookingId, DateTime startUtc, DateTime endUtc, CancellationToken ct)
    {
        var id = "nibras-" + RoomNames.NewToken();
        return Task.FromResult(new MeetingRoom(id, $"https://meet.fake.invalid/{id}"));
    }
}

/// <summary>
/// Jitsi Meet: الغرفة تُنشأ عند أول دخول، واسمها العشوائي هو سرّ الدخول. التسجيل معطّل افتراضيًا في Jitsi
/// ولا نضيف أي معاملات تفعّله (FR-ONL-04). للتحكم الأقوى (مشرف/قفل) استخدم مصادقة JWT لخادم Jitsi لاحقًا.
/// </summary>
public sealed class JitsiMeetingProvider(IOptions<MeetingOptions> options, TimeProvider clock) : IMeetingProvider
{
    private readonly JitsiJwtIssuer? _jwt = options.Value.IsJitsi && options.Value.HasJitsiJwt ? new JitsiJwtIssuer(options.Value, clock) : null;

    public Task<MeetingRoom> CreateRoomAsync(Guid bookingId, DateTime startUtc, DateTime endUtc, CancellationToken ct)
    {
        var id = "nibras-" + RoomNames.NewToken();
        return Task.FromResult(new MeetingRoom(id, $"{options.Value.BaseUrl.TrimEnd('/')}/{id}"));
    }

    // بلا JWT مُعدّ يبقى الرابط العام (اسم الغرفة العشوائي هو السرّ)؛ مع JWT يلزم رمز شخصي ويُقفل الخادم أمام غير حاملي الرمز
    public string JoinUrl(string roomUrl, MeetingParticipant who, DateTime expiresUtc) =>
        _jwt is null ? roomUrl : $"{roomUrl}?jwt={_jwt.Create(JitsiJwtIssuer.RoomOf(roomUrl), who, expiresUtc)}";
}


/// <summary>
/// إصدار رموز JWT لدخول Jitsi: المدرس مشرف والطالب مشارك، الرمز قصير العمر ولا يتضمن تسجيلًا ولا بثًا (FR-ONL-04).
/// الصيغتان: Jitsi مستضاف ذاتيًا (HS256 بسرّ مشترك مع prosody) وJaaS (RS256 بمفتاح خاص من لوحة 8x8).
/// الرمز لا يُخزَّن ولا يُسجَّل؛ يُصدر عند كل ضغطة «دخول» ويصل المشارك وحده.
/// </summary>
internal sealed class JitsiJwtIssuer : IDisposable
{
    private readonly MeetingOptions _o;
    private readonly TimeProvider _clock;
    private readonly RSA? _rsa;
    private readonly JsonWebTokenHandler _handler = new();

    public JitsiJwtIssuer(MeetingOptions o, TimeProvider clock)
    {
        _o = o; _clock = clock;
        if (o.IsJaas) { _rsa = RSA.Create(); _rsa.ImportFromPem(o.JaasPrivateKey.Replace("\\n", "\n")); }
    }

    public void Dispose() => _rsa?.Dispose();

    public static string RoomOf(string roomUrl) => roomUrl.TrimEnd('/').Split('/').Last();

    public string Create(string room, MeetingParticipant who, DateTime expiresUtc)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var exp = expiresUtc < now.AddMinutes(5) ? now.AddMinutes(5) : expiresUtc;
        var user = new Dictionary<string, object>
        {
            ["id"] = who.UserId.ToString("N"),
            ["name"] = string.IsNullOrWhiteSpace(who.DisplayName) ? (who.IsModerator ? "المدرس" : "الطالب") : who.DisplayName,
            ["moderator"] = _o.IsJaas ? (who.IsModerator ? "true" : "false") : who.IsModerator
        };
        var features = new Dictionary<string, object>
        {
            ["recording"] = _o.IsJaas ? "false" : false, ["livestreaming"] = _o.IsJaas ? "false" : false,
            ["transcription"] = _o.IsJaas ? "false" : false, ["outbound-call"] = _o.IsJaas ? "false" : false
        };
        var claims = new Dictionary<string, object>
        {
            ["room"] = room,
            ["context"] = new Dictionary<string, object> { ["user"] = user, ["features"] = features }
        };

        // نبدأ الصلاحية قبل 10 دقائق ونضع iat: ساعة الخادم المستضاف قد تتأخر أو تتقدم قليلًا، والرفض بسبب nbf يظهر للمستخدم «Authentication failed»
        var d = new SecurityTokenDescriptor { NotBefore = now.AddMinutes(-10), IssuedAt = now.AddMinutes(-1), Expires = exp, Audience = "jitsi" };
        if (_o.IsJaas)
        {
            d.Issuer = "chat";
            claims["sub"] = _o.JaasAppId;
            d.SigningCredentials = new SigningCredentials(new RsaSecurityKey(_rsa!) { KeyId = _o.JaasKeyId }, SecurityAlgorithms.RsaSha256);
        }
        else
        {
            d.Issuer = _o.JwtAppId;
            claims["sub"] = new Uri(_o.BaseUrl).Host;
            d.SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_o.JwtSecret)), SecurityAlgorithms.HmacSha256);
        }
        d.Claims = claims;
        return _handler.CreateToken(d);
    }
}

/// <summary>JaaS (8x8): الغرفة تحت AppId الحساب، والدخول برمز RS256 شخصي. لا خادم لتشغّله.</summary>
public sealed class JaasMeetingProvider : IMeetingProvider, IDisposable
{
    private readonly MeetingOptions _o;
    private readonly JitsiJwtIssuer _jwt;

    public JaasMeetingProvider(IOptions<MeetingOptions> options, TimeProvider clock)
    {
        _o = options.Value;
        _jwt = new JitsiJwtIssuer(_o, clock);
    }

    public void Dispose() => _jwt.Dispose();

    public Task<MeetingRoom> CreateRoomAsync(Guid bookingId, DateTime startUtc, DateTime endUtc, CancellationToken ct)
    {
        var id = "nibras-" + RoomNames.NewToken();
        return Task.FromResult(new MeetingRoom(id, $"https://8x8.vc/{_o.JaasAppId}/{id}"));
    }

    public string JoinUrl(string roomUrl, MeetingParticipant who, DateTime expiresUtc) =>
        $"{roomUrl}?jwt={_jwt.Create(JitsiJwtIssuer.RoomOf(roomUrl), who, expiresUtc)}";
}
