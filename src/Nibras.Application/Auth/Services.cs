using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Identity;

namespace Nibras.Application.Auth;

#region Options

public sealed class OtpOptions
{
    public const string Section = "Otp";

    /// <summary>مفتاح HMAC لتجزئة الرموز (سر؛ لا يوضع في Git).</summary>
    public string HmacKey { get; set; } = "";
    public int LifetimeMinutes { get; set; } = 5;     // FR-AUTH-01
    public int MaxAttempts { get; set; } = 5;
    public int ResendCooldownSeconds { get; set; } = 60;

    /// <summary>أقصى عدد رموز تُرسل لنفس الحساب وبالغرض نفسه خلال ساعة (حماية من إغراق البريد/الرسائل). 0 = بلا حد.</summary>
    public int MaxSendsPerHour { get; set; } = 5;
    public int CodeLength { get; set; } = 6;
}

public sealed class SessionOptions
{
    public const string Section = "Session";
    public int RefreshTokenDays { get; set; } = 30;
}

public sealed class ConsentOptions
{
    public const string Section = "Consent";
    public string TermsVersion { get; set; } = "1.0";
    public string PrivacyVersion { get; set; } = "1.0";
    public string GuardianDataVersion { get; set; } = "1.0";

    public string Current(ConsentDocumentType type) => type switch
    {
        ConsentDocumentType.Terms => TermsVersion,
        ConsentDocumentType.Privacy => PrivacyVersion,
        ConsentDocumentType.GuardianData => GuardianDataVersion,
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };
}

#endregion

#region Results

public sealed record UserSummary(Guid Id, string DisplayName, IReadOnlyList<string> Roles, IReadOnlyList<string>? Permissions = null,
    bool HasAvatar = false, long? AvatarVersion = null);

public sealed record AuthResult(
    string AccessToken,
    DateTime AccessTokenExpiresAtUtc,
    string RefreshToken,
    DateTime RefreshTokenExpiresAtUtc,
    Guid RefreshTokenId,
    Guid FamilyId,
    UserSummary User,
    bool ConsentRequired);

public sealed record RequiredConsent(ConsentDocumentType DocumentType, string Version);

#endregion

#region OTP

public interface IOtpService
{
    /// <summary>يصدر رمزًا جديدًا ويرسله. يتجاهل بصمت الطلب ضمن فترة التهدئة (لا كشف لوجود الحساب).</summary>
    /// <param name="bypassCooldown">للإجراءات الصريحة من الدعم: يُرسل الرمز دائمًا حتى لو صدر رمز قبل قليل.</param>
    Task IssueAsync(AppUser user, OtpPurpose purpose, CancellationToken ct, bool bypassCooldown = false);

    /// <summary>كـ IssueAsync لكن إلى وجهة وقناة محددتين (مثل التحقق من وسيلة تواصل ثانوية قبل اعتمادها).</summary>
    Task IssueToAsync(AppUser user, OtpPurpose purpose, OtpChannel channel, string destination, CancellationToken ct, bool bypassCooldown = false);

    /// <summary>يتحقق من الرمز ويستهلكه ذريًا. الرمز وحيد الاستخدام ومحاولاته محدودة.</summary>
    Task<bool> VerifyAsync(Guid userId, OtpPurpose purpose, string code, CancellationToken ct);
}

public sealed class OtpService(
    IAppDbContext db,
    IOtpSender sender,
    IOptions<OtpOptions> options,
    TimeProvider clock) : IOtpService
{
    public Task IssueAsync(AppUser user, OtpPurpose purpose, CancellationToken ct, bool bypassCooldown = false)
    {
        // الوجهة هي وسيلة الدخول الأساسية دائمًا، حتى لو أضاف المستخدم وسيلة ثانوية (لا تذهب رموز الدخول/الاستعادة إلى غير المعتمد)
        var (channel, destination) = user.IsEmailPrimary()
            ? (OtpChannel.Email, user.Email!)
            : (OtpChannel.Sms, user.PhoneNumber!);
        return IssueToAsync(user, purpose, channel, destination, ct, bypassCooldown);
    }

    public async Task IssueToAsync(AppUser user, OtpPurpose purpose, OtpChannel channel, string destination, CancellationToken ct, bool bypassCooldown = false)
    {
        var opt = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;

        var cooldownStart = now.AddSeconds(-opt.ResendCooldownSeconds);
        var recent = await db.OtpChallenges.AnyAsync(
            c => c.UserId == user.Id && c.Purpose == purpose && c.CreatedAtUtc > cooldownStart, ct);
        if (recent && !bypassCooldown) return;

        // سقف الإرسال في الساعة: يتجاهل بصمت كالتهدئة (لا كشف لوجود الحساب)، ولا يسري على إجراءات الدعم الصريحة
        if (!bypassCooldown && opt.MaxSendsPerHour > 0)
        {
            var hourAgo = now.AddHours(-1);
            var sent = await db.OtpChallenges.CountAsync(c => c.UserId == user.Id && c.Purpose == purpose && c.CreatedAtUtc > hourAgo, ct);
            if (sent >= opt.MaxSendsPerHour) return;
        }

        // إبطال الرموز السابقة غير المستهلكة
        await db.OtpChallenges
            .Where(c => c.UserId == user.Id && c.Purpose == purpose && c.ConsumedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.ConsumedAtUtc, now), ct);

        var code = RandomNumberGenerator.GetInt32(0, (int)Math.Pow(10, opt.CodeLength))
            .ToString($"D{opt.CodeLength}");

        db.OtpChallenges.Add(new OtpChallenge
        {
            UserId = user.Id,
            Purpose = purpose,
            Channel = channel,
            CodeHash = Hash(opt.HmacKey, user.Id, purpose, code),
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(opt.LifetimeMinutes)
        });
        await db.SaveChangesAsync(ct);

        await sender.SendAsync(channel, destination, code, purpose, ct);
    }

    public async Task<bool> VerifyAsync(Guid userId, OtpPurpose purpose, string code, CancellationToken ct)
    {
        var opt = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;

        var challenge = await db.OtpChallenges
            .AsNoTracking()
            .Where(c => c.UserId == userId && c.Purpose == purpose && c.ConsumedAtUtc == null && c.ExpiresAtUtc > now)
            .OrderByDescending(c => c.CreatedAtUtc)
            .FirstOrDefaultAsync(ct);

        if (challenge is null || challenge.FailedAttempts >= opt.MaxAttempts) return false;

        var expected = Convert.FromHexString(challenge.CodeHash);
        var actual = Convert.FromHexString(Hash(opt.HmacKey, userId, purpose, code.Trim()));

        if (!CryptographicOperations.FixedTimeEquals(expected, actual))
        {
            await db.OtpChallenges
                .Where(c => c.Id == challenge.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.FailedAttempts, c => c.FailedAttempts + 1), ct);
            return false;
        }

        // استهلاك ذري: ينجح طلب واحد فقط حتى مع التزامن
        var consumed = await db.OtpChallenges
            .Where(c => c.Id == challenge.Id && c.ConsumedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.ConsumedAtUtc, now), ct);
        return consumed == 1;
    }

    internal static string Hash(string key, Guid userId, OtpPurpose purpose, string code)
    {
        var data = Encoding.UTF8.GetBytes($"{userId:N}:{(int)purpose}:{code}");
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), data));
    }
}

#endregion

#region Consents

public interface IConsentService
{
    Task<IReadOnlyList<RequiredConsent>> GetMissingAsync(Guid userId, CancellationToken ct);
    Task AcceptAsync(Guid userId, ConsentDocumentType type, string version, CancellationToken ct);
}

public sealed class ConsentService(
    IAppDbContext db,
    IOptions<ConsentOptions> options,
    ICurrentUser current,
    TimeProvider clock) : IConsentService
{
    private static readonly ConsentDocumentType[] Mandatory = [ConsentDocumentType.Terms, ConsentDocumentType.Privacy];

    public async Task<IReadOnlyList<RequiredConsent>> GetMissingAsync(Guid userId, CancellationToken ct)
    {
        var accepted = await db.ConsentRecords.AsNoTracking()
            .Where(c => c.UserId == userId)
            .Select(c => new { c.DocumentType, c.Version })
            .ToListAsync(ct);

        return Mandatory
            .Select(t => new RequiredConsent(t, options.Value.Current(t)))
            .Where(r => !accepted.Any(a => a.DocumentType == r.DocumentType && a.Version == r.Version))
            .ToList();
    }

    public async Task AcceptAsync(Guid userId, ConsentDocumentType type, string version, CancellationToken ct)
    {
        if (version != options.Value.Current(type))
            throw AppException.Validation("version", "نسخة الوثيقة غير مطابقة للنسخة الحالية.");

        var exists = await db.ConsentRecords.AnyAsync(
            c => c.UserId == userId && c.DocumentType == type && c.Version == version, ct);
        if (exists) return;

        db.ConsentRecords.Add(new ConsentRecord
        {
            UserId = userId,
            DocumentType = type,
            Version = version,
            AcceptedAtUtc = clock.GetUtcNow().UtcDateTime,
            IpAddress = current.IpAddress
        });
        await db.SaveChangesAsync(ct);
    }
}

#endregion

#region Sessions

public interface ISessionService
{
    Task<AuthResult> StartAsync(AppUser user, IReadOnlyList<string> roles, bool mfaVerified, string? device, CancellationToken ct);
    Task<AuthResult> IssueAsync(AppUser user, IReadOnlyList<string> roles, Guid familyId, bool mfaVerified, string? device, CancellationToken ct);
    Task RevokeFamilyAsync(Guid familyId, CancellationToken ct);
    Task RevokeAllForUserAsync(Guid userId, CancellationToken ct);
}

public sealed class SessionService(
    IAppDbContext db,
    ITokenService tokens,
    RoleManager<AppRole> roleManager,
    IConsentService consents,
    ICurrentUser current,
    IOptions<SessionOptions> options,
    TimeProvider clock) : ISessionService
{
    public Task<AuthResult> StartAsync(AppUser user, IReadOnlyList<string> roles, bool mfaVerified, string? device, CancellationToken ct) =>
        IssueAsync(user, roles, Guid.NewGuid(), mfaVerified, device, ct);

    public async Task<AuthResult> IssueAsync(AppUser user, IReadOnlyList<string> roles, Guid familyId, bool mfaVerified, string? device, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var permissions = await PermissionsOfAsync(roles);
        var access = tokens.CreateAccessToken(user, roles, familyId, mfaVerified, permissions);
        var refresh = tokens.GenerateRefreshToken();
        var refreshExpires = now.AddDays(options.Value.RefreshTokenDays);

        var entity = new RefreshToken
        {
            UserId = user.Id,
            TokenHash = tokens.HashToken(refresh),
            FamilyId = familyId,
            MfaVerified = mfaVerified,
            CreatedAtUtc = now,
            ExpiresAtUtc = refreshExpires,
            DeviceInfo = Truncate(device ?? current.UserAgent, 200),
            IpAddress = current.IpAddress
        };
        db.RefreshTokens.Add(entity);
        await db.SaveChangesAsync(ct);

        var prof = await db.UserProfiles.AsNoTracking()
            .Where(p => p.UserId == user.Id).Select(p => new { p.DisplayName, p.AvatarFileId, p.AvatarUpdatedAtUtc }).FirstOrDefaultAsync(ct);
        var profileName = prof?.DisplayName;
        long? avatarVersion = prof?.AvatarUpdatedAtUtc is DateTime av
            ? new DateTimeOffset(DateTime.SpecifyKind(av, DateTimeKind.Utc)).ToUnixTimeSeconds() : null;
        var missing = await consents.GetMissingAsync(user.Id, ct);

        return new AuthResult(
            access.Value, access.ExpiresAtUtc,
            refresh, refreshExpires,
            entity.Id, familyId,
            new UserSummary(user.Id, profileName ?? user.UserName ?? "", roles, permissions,
                HasAvatar: prof?.AvatarFileId != null, AvatarVersion: avatarVersion),
            missing.Count > 0);
    }

    /// <summary>صلاحيات الأدوار المخصصة فقط (الأدوار الثابتة تُحكم بالدور نفسه). تدخل الرمز عند الإصدار والتجديد.</summary>
    private async Task<IReadOnlyList<string>> PermissionsOfAsync(IEnumerable<string> roles)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in roles.Where(Roles.IsCustom))
        {
            var role = await roleManager.FindByNameAsync(name);
            if (role is null) continue;
            foreach (var c in await roleManager.GetClaimsAsync(role))
                if (c.Type == Permissions.ClaimType && Permissions.All.ContainsKey(c.Value)) result.Add(c.Value);
        }
        return result.OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    public async Task RevokeFamilyAsync(Guid familyId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await db.RefreshTokens
            .Where(t => t.FamilyId == familyId && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, now), ct);
    }

    public async Task RevokeAllForUserAsync(Guid userId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, now), ct);
    }

    private static string? Truncate(string? value, int max) =>
        value is null ? null : value.Length <= max ? value : value[..max];
}

#endregion

#region Audit

public sealed class AuditLogger(IAppDbContext db, ICurrentUser current, TimeProvider clock) : IAuditLogger
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void Log(string action, string entityType, string entityId, object? before = null, object? after = null, Guid? actorId = null)
    {
        db.AuditLogs.Add(new AuditLog
        {
            ActorId = actorId ?? current.UserId,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            Before = before is null ? null : Nibras.Application.Admin.AuditRedactor.Redact(JsonSerializer.Serialize(before, Json)),
            After = after is null ? null : Nibras.Application.Admin.AuditRedactor.Redact(JsonSerializer.Serialize(after, Json)),
            CreatedAtUtc = clock.GetUtcNow().UtcDateTime,
            CorrelationId = current.CorrelationId,
            IpAddress = current.IpAddress
        });
    }
}

#endregion

public static class UserManagerExtensions
{
    /// <summary>UserName = المعرّف المطبّع (بريد أو +966...) فالبحث به فريد ومفهرس.</summary>
    public static async Task<AppUser?> FindByIdentifierAsync(this UserManager<AppUser> users, string? raw)
        => IdentifierParser.TryParse(raw, out var id) ? await users.FindByNameAsync(id.Value) : null;
}
