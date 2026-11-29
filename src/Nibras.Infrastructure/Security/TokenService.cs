using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Nibras.Application.Abstractions;
using Nibras.Domain.Identity;

namespace Nibras.Infrastructure.Security;

public sealed class JwtOptions
{
    public const string Section = "Jwt";

    public string Issuer { get; set; } = "";
    public string Audience { get; set; } = "";

    /// <summary>سر التوقيع (32 بايت على الأقل). يأتي من خزنة الأسرار/المتغيرات، لا من Git.</summary>
    public string SigningKey { get; set; } = "";

    public int AccessTokenMinutes { get; set; } = 15; // FR-AUTH-04
}

public sealed class TokenService(IOptions<JwtOptions> options, TimeProvider clock) : ITokenService
{
    private static readonly JsonWebTokenHandler Handler = new();

    public AccessToken CreateAccessToken(AppUser user, IReadOnlyCollection<string> roles, Guid sessionFamilyId, bool mfaVerified, IReadOnlyCollection<string>? permissions = null)
    {
        var o = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var expires = now.AddMinutes(o.AccessTokenMinutes);

        var claims = new List<Claim>
        {
            new("sub", user.Id.ToString()),
            new("jti", Guid.NewGuid().ToString("N")),
            new("sid", sessionFamilyId.ToString())
        };
        claims.AddRange(roles.Select(r => new Claim("role", r)));
        if (permissions is not null) claims.AddRange(permissions.Distinct().Select(p => new Claim(Permissions.ClaimType, p)));
        if (mfaVerified) claims.Add(new Claim("mfa", "true"));
        // حساب إداري لم يفعّل الثنائية (وضع اختياري): "off" يُقبل في سياسات الإدارة ما لم تُفرض الثنائية بالإعداد
        else if (!user.TwoFactorEnabled && ((permissions?.Count ?? 0) > 0 || roles.Any(Roles.IsStaffRole))) claims.Add(new Claim("mfa", "off"));

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(o.SigningKey));
        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Issuer = o.Issuer,
            Audience = o.Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = expires,
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256)
        };

        return new AccessToken(Handler.CreateToken(descriptor), expires);
    }

    public string GenerateRefreshToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    public string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
