using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Identity;

namespace Nibras.Application.Auth;

// ───────────────────────── التسجيل (FR-AUTH-01، FR-AUTH-09) ─────────────────────────

public sealed record RegisterCommand(
    string Identifier, string Password, string FullName, string Role, Gender Gender,
    bool ConfirmedAdult, string TermsVersion, string PrivacyVersion, string? ReferralCode = null) : IRequest<MessageResponse>;

public sealed class RegisterValidator : AbstractValidator<RegisterCommand>
{
    public RegisterValidator()
    {
        RuleFor(x => x.Identifier).NotEmpty().Must(v => IdentifierParser.TryParse(v, out _))
            .WithMessage("أدخل بريدًا إلكترونيًا صحيحًا أو رقم جوال سعودي صحيحًا (+966).");
        RuleFor(x => x.Password).NotEmpty().MaximumLength(128);
        RuleFor(x => x.FullName).NotEmpty().MinimumLength(3).MaximumLength(150);
        RuleFor(x => x.Role).Must(r => Roles.SelfRegistrable.Contains(r))
            .WithMessage("الدور غير مسموح به عند التسجيل.");
        RuleFor(x => x.Gender).IsInEnum();
        RuleFor(x => x.ConfirmedAdult).Equal(true)
            .WithMessage("التسجيل الذاتي للبالغين فقط. حسابات القاصرين تُضاف من حساب ولي الأمر.");
        RuleFor(x => x.TermsVersion).NotEmpty();
        RuleFor(x => x.PrivacyVersion).NotEmpty();
        RuleFor(x => x.ReferralCode).MaximumLength(32);
    }
}

internal sealed class RegisterHandler(
    UserManager<AppUser> users,
    IAppDbContext db,
    IOtpService otp,
    IAuditLogger audit,
    IOptions<ConsentOptions> consentOptions,
    ICurrentUser current,
    TimeProvider clock) : IRequestHandler<RegisterCommand, MessageResponse>
{
    // استجابة موحدة سواء وُجد الحساب أم لا (منع تعداد الحسابات)
    private static readonly MessageResponse Accepted = new("إن كانت البيانات صحيحة فقد أرسلنا رمز التحقق.");

    public async Task<MessageResponse> Handle(RegisterCommand c, CancellationToken ct)
    {
        var opts = consentOptions.Value;
        if (c.TermsVersion != opts.TermsVersion)
            throw AppException.Validation("termsVersion", "نسخة الشروط غير مطابقة للنسخة الحالية.");
        if (c.PrivacyVersion != opts.PrivacyVersion)
            throw AppException.Validation("privacyVersion", "نسخة الخصوصية غير مطابقة للنسخة الحالية.");

        IdentifierParser.TryParse(c.Identifier, out var id);

        var existing = await users.FindByNameAsync(id.Value);
        if (existing is not null)
        {
            if (!existing.IsDependent && !existing.EmailConfirmed && !existing.PhoneNumberConfirmed)
                await otp.IssueAsync(existing, OtpPurpose.VerifyAccount, ct);
            return Accepted;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var user = new AppUser
        {
            UserName = id.Value,
            Email = id.Kind == IdentifierKind.Email ? id.Value : null,
            PhoneNumber = id.Kind == IdentifierKind.Phone ? id.Value : null,
            LockoutEnabled = true,
            CreatedAtUtc = now
        };

        var created = await users.CreateAsync(user, c.Password);
        if (!created.Succeeded)
        {
            if (created.Errors.Any(e => e.Code is "DuplicateUserName" or "DuplicateEmail")) return Accepted;
            throw AppException.FromIdentity(created.Errors);
        }

        await users.AddToRoleAsync(user, c.Role);

        db.UserProfiles.Add(new UserProfile
        {
            UserId = user.Id,
            FullName = c.FullName.Trim(),
            DisplayName = c.FullName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)[0],
            Gender = c.Gender
        });

        foreach (var (type, version) in new[]
                 {
                     (ConsentDocumentType.Terms, c.TermsVersion),
                     (ConsentDocumentType.Privacy, c.PrivacyVersion)
                 })
        {
            db.ConsentRecords.Add(new ConsentRecord
            {
                UserId = user.Id, DocumentType = type, Version = version,
                AcceptedAtUtc = now, IpAddress = current.IpAddress
            });
        }

        await Nibras.Application.Coupons.Referrals.LinkAsync(db, c.ReferralCode, user.Id, now, ct); // كود غير صالح يُتجاهل بصمت
        audit.Log("auth.register", nameof(AppUser), user.Id.ToString(), after: new { c.Role, Kind = id.Kind.ToString() }, actorId: user.Id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await otp.IssueAsync(user, OtpPurpose.VerifyAccount, ct);
        return Accepted;
    }
}

// ───────────────────────── التحقق وإعادة الإرسال ─────────────────────────

public sealed record VerifyOtpCommand(string Identifier, string Code) : IRequest<MessageResponse>;

public sealed class VerifyOtpValidator : AbstractValidator<VerifyOtpCommand>
{
    public VerifyOtpValidator()
    {
        RuleFor(x => x.Identifier).NotEmpty().MaximumLength(256);
        RuleFor(x => x.Code).NotEmpty().Length(4, 10);
    }
}

internal sealed class VerifyOtpHandler(UserManager<AppUser> users, IOtpService otp, IAppDbContext db, IAuditLogger audit)
    : IRequestHandler<VerifyOtpCommand, MessageResponse>
{
    public async Task<MessageResponse> Handle(VerifyOtpCommand c, CancellationToken ct)
    {
        var user = await users.FindByIdentifierAsync(c.Identifier);
        if (user is null || user.IsDependent || !await otp.VerifyAsync(user.Id, OtpPurpose.VerifyAccount, c.Code, ct))
            throw AppException.Of(422, ErrorCodes.OtpInvalid, "رمز التحقق غير صحيح أو منتهي.", "code");

        if (user.IsEmailPrimary()) user.EmailConfirmed = true;
        else user.PhoneNumberConfirmed = true;

        await users.UpdateAsync(user);
        audit.Log("auth.account_verified", nameof(AppUser), user.Id.ToString(), actorId: user.Id);
        await db.SaveChangesAsync(ct);

        return new MessageResponse("تم تفعيل الحساب. يمكنك تسجيل الدخول الآن.");
    }
}

public sealed record ResendOtpCommand(string Identifier) : IRequest<MessageResponse>;

public sealed class ResendOtpValidator : AbstractValidator<ResendOtpCommand>
{
    public ResendOtpValidator() => RuleFor(x => x.Identifier).NotEmpty().MaximumLength(256);
}

internal sealed class ResendOtpHandler(UserManager<AppUser> users, IOtpService otp)
    : IRequestHandler<ResendOtpCommand, MessageResponse>
{
    public async Task<MessageResponse> Handle(ResendOtpCommand c, CancellationToken ct)
    {
        var user = await users.FindByIdentifierAsync(c.Identifier);
        if (user is not null && !user.IsDependent && !user.EmailConfirmed && !user.PhoneNumberConfirmed)
            await otp.IssueAsync(user, OtpPurpose.VerifyAccount, ct);

        return new MessageResponse("إن كانت البيانات صحيحة فقد أرسلنا رمز التحقق.");
    }
}

// ───────────────────────── الدخول (FR-AUTH-02/06/08) ─────────────────────────

public sealed record LoginCommand(string Identifier, string Password, string? TwoFactorCode, string? DeviceInfo)
    : IRequest<AuthResult>;

public sealed class LoginValidator : AbstractValidator<LoginCommand>
{
    public LoginValidator()
    {
        RuleFor(x => x.Identifier).NotEmpty().MaximumLength(256);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(128);
        RuleFor(x => x.TwoFactorCode).MaximumLength(10);
        RuleFor(x => x.DeviceInfo).MaximumLength(200);
    }
}

internal sealed class LoginHandler(
    UserManager<AppUser> users,
    ISessionService sessions,
    IAppDbContext db,
    IAuditLogger audit,
    IOptions<StaffSecurityOptions> staffSecurity) : IRequestHandler<LoginCommand, AuthResult>
{
    private static readonly AppUser DummyUser = new();

    private static AppException Locked(AppUser user)
    {
        var wait = user.LockoutEnd is { } end ? end - DateTimeOffset.UtcNow : TimeSpan.FromMinutes(15);
        return AppException.TooMany(ErrorCodes.AccountLocked, "تم قفل الحساب مؤقتًا بعد محاولات دخول فاشلة كثيرة.", wait < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait);
    }

    private static AppException Invalid() => AppException.Unauthenticated("بيانات الدخول غير صحيحة.");

    public async Task<AuthResult> Handle(LoginCommand c, CancellationToken ct)
    {
        var user = await users.FindByIdentifierAsync(c.Identifier);
        if (user is null || user.IsDependent)
        {
            // معادلة الزمن تقريبيًا لتقليل تسرب وجود الحساب
            users.PasswordHasher.HashPassword(DummyUser, c.Password);
            throw Invalid();
        }

        if (await users.IsLockedOutAsync(user))
            throw Locked(user);

        if (!await users.CheckPasswordAsync(user, c.Password))
        {
            await users.AccessFailedAsync(user);
            audit.Log("auth.login_failed", nameof(AppUser), user.Id.ToString(), actorId: user.Id);
            await db.SaveChangesAsync(ct);
            // المحاولة التي استنفدت الحد تُخبر صاحبها فورًا بمدة القفل بدل رسالة «بيانات خاطئة» ثم قفل مفاجئ
            if (await users.IsLockedOutAsync(user)) throw Locked(user);
            throw Invalid();
        }

        if (user.IsSuspended)
            throw AppException.Of(403, ErrorCodes.AccountSuspended, "الحساب موقوف. تواصل مع الدعم.");

        if (!user.EmailConfirmed && !user.PhoneNumberConfirmed)
            throw AppException.Of(403, ErrorCodes.AccountNotVerified, "الحساب غير مفعّل. أكمل التحقق برمز OTP.");

        var roles = (await users.GetRolesAsync(user)).ToList();
        var mfa = false;

        if (!user.TwoFactorEnabled)
        {
            // وضع إلزامي للموظفين: لا دخول قبل التفعيل. وضع اختياري (الافتراضي): يدخل ثم تُعرض عليه دعوة التفعيل في الواجهة.
            if (roles.Any(Roles.IsStaffRole) && staffSecurity.Value.RequireTwoFactor)
                throw AppException.Of(403, ErrorCodes.TwoFactorSetupRequired, "يجب تفعيل المصادقة الثنائية لهذا الحساب قبل الدخول.");
        }
        else
        {
            // أي حساب فعّل الثنائية (موظف أو عميل) يُطلب منه الرمز عند كل دخول
            if (string.IsNullOrWhiteSpace(c.TwoFactorCode))
                throw AppException.Of(401, ErrorCodes.TwoFactorRequired, "أدخل رمز المصادقة الثنائية.", "twoFactorCode");

            var valid = await users.VerifyTwoFactorTokenAsync(
                user, users.Options.Tokens.AuthenticatorTokenProvider, c.TwoFactorCode.Replace(" ", ""));
            if (!valid)
            {
                await users.AccessFailedAsync(user);
                audit.Log("auth.2fa_failed", nameof(AppUser), user.Id.ToString(), actorId: user.Id);
                await db.SaveChangesAsync(ct);
                throw Invalid();
            }
            mfa = true;
        }

        await users.ResetAccessFailedCountAsync(user);
        var result = await sessions.StartAsync(user, roles, mfa, c.DeviceInfo, ct);

        audit.Log("auth.login", nameof(AppUser), user.Id.ToString(), after: new { result.FamilyId, Mfa = mfa }, actorId: user.Id);
        await db.SaveChangesAsync(ct);
        return result;
    }
}

// ───────────────────────── التجديد بالتدوير (FR-AUTH-04) ─────────────────────────

public sealed record RefreshCommand(string RefreshToken, string? DeviceInfo) : IRequest<AuthResult>;

internal sealed class RefreshHandler(
    IAppDbContext db,
    ITokenService tokens,
    UserManager<AppUser> users,
    ISessionService sessions,
    IAuditLogger audit,
    TimeProvider clock) : IRequestHandler<RefreshCommand, AuthResult>
{
    public async Task<AuthResult> Handle(RefreshCommand c, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var hash = tokens.HashToken(c.RefreshToken);

        var stored = await db.RefreshTokens.AsNoTracking().FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (stored is null || stored.ExpiresAtUtc <= now) throw AppException.Unauthenticated("الجلسة منتهية.");

        // "حجز" ذري للرمز: ينجح طلب واحد فقط. الفشل = رمز مستخدم/ملغى سابقًا = إعادة استخدام.
        var claimed = await db.RefreshTokens
            .Where(t => t.Id == stored.Id && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, now), ct);

        if (claimed == 0)
        {
            await sessions.RevokeFamilyAsync(stored.FamilyId, ct);
            audit.Log("auth.refresh_reuse_detected", nameof(RefreshToken), stored.FamilyId.ToString(), actorId: stored.UserId);
            await db.SaveChangesAsync(ct);
            throw AppException.Unauthenticated("الجلسة منتهية.");
        }

        var user = await users.FindByIdAsync(stored.UserId.ToString());
        if (user is null || user.IsSuspended)
        {
            await sessions.RevokeFamilyAsync(stored.FamilyId, ct);
            throw AppException.Unauthenticated("الجلسة منتهية.");
        }

        var roles = (await users.GetRolesAsync(user)).ToList();
        var result = await sessions.IssueAsync(user, roles, stored.FamilyId, stored.MfaVerified, c.DeviceInfo, ct);

        await db.RefreshTokens
            .Where(t => t.Id == stored.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.ReplacedById, result.RefreshTokenId), ct);

        return result;
    }
}

public sealed record LogoutCommand(string? RefreshToken) : IRequest;

internal sealed class LogoutHandler(IAppDbContext db, ITokenService tokens, ISessionService sessions, IAuditLogger audit)
    : IRequestHandler<LogoutCommand>
{
    public async Task Handle(LogoutCommand c, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(c.RefreshToken)) return;

        var hash = tokens.HashToken(c.RefreshToken);
        var stored = await db.RefreshTokens.AsNoTracking().FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (stored is null) return;

        await sessions.RevokeFamilyAsync(stored.FamilyId, ct);
        audit.Log("auth.logout", nameof(RefreshToken), stored.FamilyId.ToString(), actorId: stored.UserId);
        await db.SaveChangesAsync(ct);
    }
}

// ───────────────────────── استعادة الوصول (FR-AUTH-02) ─────────────────────────

public sealed record ForgotPasswordCommand(string Identifier) : IRequest<MessageResponse>;

public sealed class ForgotPasswordValidator : AbstractValidator<ForgotPasswordCommand>
{
    public ForgotPasswordValidator() => RuleFor(x => x.Identifier).NotEmpty().MaximumLength(256);
}

internal sealed class ForgotPasswordHandler(UserManager<AppUser> users, IOtpService otp)
    : IRequestHandler<ForgotPasswordCommand, MessageResponse>
{
    public async Task<MessageResponse> Handle(ForgotPasswordCommand c, CancellationToken ct)
    {
        var user = await users.FindByIdentifierAsync(c.Identifier);
        if (user is not null && !user.IsDependent && (user.EmailConfirmed || user.PhoneNumberConfirmed))
            await otp.IssueAsync(user, OtpPurpose.ResetPassword, ct);

        // الرد لا يكشف وجود الحساب
        return new MessageResponse("إن كان الحساب موجودًا فقد أرسلنا رمز الاستعادة.");
    }
}

public sealed record ResetPasswordCommand(string Identifier, string Code, string NewPassword) : IRequest<MessageResponse>;

public sealed class ResetPasswordValidator : AbstractValidator<ResetPasswordCommand>
{
    public ResetPasswordValidator()
    {
        RuleFor(x => x.Identifier).NotEmpty().MaximumLength(256);
        RuleFor(x => x.Code).NotEmpty().Length(4, 10);
        RuleFor(x => x.NewPassword).NotEmpty().MaximumLength(128);
    }
}

internal sealed class ResetPasswordHandler(
    UserManager<AppUser> users, IOtpService otp, ISessionService sessions, IAppDbContext db, IAuditLogger audit)
    : IRequestHandler<ResetPasswordCommand, MessageResponse>
{
    public async Task<MessageResponse> Handle(ResetPasswordCommand c, CancellationToken ct)
    {
        var user = await users.FindByIdentifierAsync(c.Identifier);
        if (user is null || user.IsDependent || !await otp.VerifyAsync(user.Id, OtpPurpose.ResetPassword, c.Code, ct))
            throw AppException.Of(422, ErrorCodes.OtpInvalid, "رمز الاستعادة غير صحيح أو منتهي.", "code");

        var token = await users.GeneratePasswordResetTokenAsync(user);
        var reset = await users.ResetPasswordAsync(user, token, c.NewPassword);
        if (!reset.Succeeded) throw AppException.FromIdentity(reset.Errors);

        // إنهاء كل الجلسات القائمة بعد تغيير كلمة المرور
        await sessions.RevokeAllForUserAsync(user.Id, ct);
        await users.ResetAccessFailedCountAsync(user);

        audit.Log("auth.password_reset", nameof(AppUser), user.Id.ToString(), actorId: user.Id);
        await db.SaveChangesAsync(ct);
        return new MessageResponse("تم تغيير كلمة المرور. سجّل الدخول من جديد.");
    }
}

// ───────────────────────── الجلسات النشطة (FR-AUTH-10) ─────────────────────────

public sealed record SessionDto(Guid FamilyId, string? DeviceInfo, string? IpAddress, DateTime LastActiveUtc, bool IsCurrent);

public sealed record ListSessionsQuery : IRequest<IReadOnlyList<SessionDto>>;

internal sealed class ListSessionsHandler(IAppDbContext db, ICurrentUser current, TimeProvider clock)
    : IRequestHandler<ListSessionsQuery, IReadOnlyList<SessionDto>>
{
    public async Task<IReadOnlyList<SessionDto>> Handle(ListSessionsQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;

        var rows = await db.RefreshTokens.AsNoTracking()
            .Where(t => t.UserId == userId && t.RevokedAtUtc == null && t.ExpiresAtUtc > now)
            .OrderByDescending(t => t.CreatedAtUtc)
            .ToListAsync(ct);

        return rows
            .Select(t => new SessionDto(t.FamilyId, t.DeviceInfo, t.IpAddress,
                DateTime.SpecifyKind(t.CreatedAtUtc, DateTimeKind.Utc), t.FamilyId == current.SessionFamilyId))
            .ToList();
    }
}

public sealed record RevokeSessionCommand(Guid FamilyId) : IRequest;

internal sealed class RevokeSessionHandler(IAppDbContext db, ISessionService sessions, ICurrentUser current, IAuditLogger audit)
    : IRequestHandler<RevokeSessionCommand>
{
    public async Task Handle(RevokeSessionCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();

        // تحقق الملكية: غير المالك يحصل على 404 دون كشف
        var owns = await db.RefreshTokens.AnyAsync(t => t.FamilyId == c.FamilyId && t.UserId == userId, ct);
        if (!owns) throw AppException.NotFound();

        await sessions.RevokeFamilyAsync(c.FamilyId, ct);
        audit.Log("auth.session_revoked", nameof(RefreshToken), c.FamilyId.ToString());
        await db.SaveChangesAsync(ct);
    }
}

// ───────────────────────── تفعيل المصادقة الثنائية للحسابات الإدارية (FR-AUTH-08) ─────────────────────────
// الموظف المُسنَد له دور إداري (ثابت أو مخصص) يفعّلها بنفسه: كلمة المرور → مفتاح التطبيق → رمز تأكيد. لا يرى المدير المفتاح.

public sealed record TwoFactorSetupResult(string SharedKey, string OtpAuthUri);

internal static class TwoFactorEnrollment
{
    /// <summary>يتحقق من كلمة المرور بنفس حماية الدخول (قفل بعد الفشل) ويشترط دورًا إداريًا وألا تكون الثنائية مفعّلة.</summary>
    public static async Task<AppUser> AuthorizeAsync(
        UserManager<AppUser> users, IAppDbContext db, string identifier, string password, CancellationToken ct)
    {
        var user = await users.FindByIdentifierAsync(identifier);
        return await AuthorizeUserAsync(users, db, user, password, ct);
    }

    /// <summary>نفس الفحوص لمستخدم محمَّل مسبقًا (المسجّل دخوله): كلمة المرور تُطلب مجددًا قبل كشف مفتاح الثنائية.</summary>
    public static async Task<AppUser> AuthorizeUserAsync(
        UserManager<AppUser> users, IAppDbContext db, AppUser? user, string? password, CancellationToken ct, bool signedIn = false, bool staffOnly = true)
    {
        var invalid = AppException.Unauthenticated("بيانات الدخول غير صحيحة.");
        if (user is null || user.IsDependent) throw invalid;
        if (await users.IsLockedOutAsync(user))
            throw AppException.Of(429, ErrorCodes.AccountLocked, "تم قفل الحساب مؤقتًا بسبب محاولات فاشلة. حاول لاحقًا.");
        if (!await users.CheckPasswordAsync(user, password ?? ""))
        {
            await users.AccessFailedAsync(user);
            await db.SaveChangesAsync(ct);
            // المسجّل دخوله: لا نُرجع 401 (الواجهة تفسّره انتهاءً للجلسة وتحاول التجديد)، بل خطأ تحقق على حقل كلمة المرور
            throw signedIn ? AppException.Validation("password", "كلمة المرور غير صحيحة.") : invalid;
        }
        if (user.IsSuspended)
            throw AppException.Of(403, ErrorCodes.AccountSuspended, "الحساب موقوف. تواصل مع الدعم.");
        if (staffOnly && !(await users.GetRolesAsync(user)).Any(Roles.IsStaffRole))
            throw AppException.Of(403, ErrorCodes.Forbidden, "هذا الحساب لا يتطلب مصادقة ثنائية.");
        if (user.TwoFactorEnabled)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "المصادقة الثنائية مفعّلة مسبقًا. للاستبدال تواصل مع المدير.");
        return user;
    }

    public static async Task<TwoFactorSetupResult> StartAsync(UserManager<AppUser> users, IAppDbContext db, IAuditLogger audit, AppUser user, CancellationToken ct)
    {
        await users.ResetAuthenticatorKeyAsync(user);
        var key = await users.GetAuthenticatorKeyAsync(user) ?? throw AppException.Of(500, ErrorCodes.InternalError, "تعذّر توليد المفتاح.");
        var label = Uri.EscapeDataString(user.UserName ?? "user");
        audit.Log("auth.2fa_setup_started", nameof(AppUser), user.Id.ToString(), actorId: user.Id);
        await db.SaveChangesAsync(ct);
        return new TwoFactorSetupResult(key, $"otpauth://totp/Nibras:{label}?secret={key}&issuer=Nibras&digits=6");
    }

    public static async Task ConfirmAsync(UserManager<AppUser> users, IAppDbContext db, IAuditLogger audit, AppUser user, string? code, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(await users.GetAuthenticatorKeyAsync(user)))
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "ابدأ الإعداد أولًا للحصول على المفتاح.");

        var ok = await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, (code ?? "").Replace(" ", ""));
        if (!ok)
        {
            await users.AccessFailedAsync(user);
            await db.SaveChangesAsync(ct);
            throw AppException.Validation("code", "الرمز غير صحيح.");
        }

        await users.SetTwoFactorEnabledAsync(user, true);
        await users.ResetAccessFailedCountAsync(user);
        audit.Log("auth.2fa_enabled", nameof(AppUser), user.Id.ToString(), actorId: user.Id);
        await db.SaveChangesAsync(ct);
    }
}

public sealed record TwoFactorSetupCommand(string Identifier, string Password) : IRequest<TwoFactorSetupResult>;

internal sealed class TwoFactorSetupHandler(UserManager<AppUser> users, IAppDbContext db, IAuditLogger audit)
    : IRequestHandler<TwoFactorSetupCommand, TwoFactorSetupResult>
{
    public async Task<TwoFactorSetupResult> Handle(TwoFactorSetupCommand c, CancellationToken ct)
    {
        var user = await TwoFactorEnrollment.AuthorizeAsync(users, db, c.Identifier, c.Password, ct);
        return await TwoFactorEnrollment.StartAsync(users, db, audit, user, ct);
    }
}

public sealed record TwoFactorEnableCommand(string Identifier, string Password, string Code) : IRequest;

internal sealed class TwoFactorEnableHandler(UserManager<AppUser> users, IAppDbContext db, IAuditLogger audit)
    : IRequestHandler<TwoFactorEnableCommand>
{
    public async Task Handle(TwoFactorEnableCommand c, CancellationToken ct)
    {
        var user = await TwoFactorEnrollment.AuthorizeAsync(users, db, c.Identifier, c.Password, ct);
        await TwoFactorEnrollment.ConfirmAsync(users, db, audit, user, c.Code, ct);
    }
}

// ── المستخدم المسجّل دخوله: حالة الثنائية وتفعيلها اختياريًا (يُطلب كلمة المرور مجددًا) ──
public sealed record MyTwoFactorStatus(bool IsStaff, bool Enabled, bool Required, bool CanDisable = true);
public sealed record MyTwoFactorStatusQuery : IRequest<MyTwoFactorStatus>;

internal sealed class MyTwoFactorStatusHandler(UserManager<AppUser> users, ICurrentUser me, IOptions<StaffSecurityOptions> staffSecurity)
    : IRequestHandler<MyTwoFactorStatusQuery, MyTwoFactorStatus>
{
    public async Task<MyTwoFactorStatus> Handle(MyTwoFactorStatusQuery q, CancellationToken ct)
    {
        var user = await TwoFactorMe.LoadAsync(users, me);
        var isStaff = (await users.GetRolesAsync(user)).Any(Roles.IsStaffRole);
        var required = isStaff && staffSecurity.Value.RequireTwoFactor;
        return new MyTwoFactorStatus(isStaff, user.TwoFactorEnabled, required, CanDisable: user.TwoFactorEnabled && !required);
    }
}

internal static class TwoFactorMe
{
    public static async Task<AppUser> LoadAsync(UserManager<AppUser> users, ICurrentUser me)
    {
        var id = me.UserId ?? throw AppException.Unauthenticated("سجّل الدخول أولًا.");
        return await users.FindByIdAsync(id.ToString()) ?? throw AppException.Unauthenticated("سجّل الدخول أولًا.");
    }
}

public sealed record MyTwoFactorSetupCommand(string? Password) : IRequest<TwoFactorSetupResult>;

internal sealed class MyTwoFactorSetupHandler(UserManager<AppUser> users, IAppDbContext db, IAuditLogger audit, ICurrentUser me)
    : IRequestHandler<MyTwoFactorSetupCommand, TwoFactorSetupResult>
{
    public async Task<TwoFactorSetupResult> Handle(MyTwoFactorSetupCommand c, CancellationToken ct)
    {
        var user = await TwoFactorEnrollment.AuthorizeUserAsync(users, db, await TwoFactorMe.LoadAsync(users, me), c.Password, ct, signedIn: true, staffOnly: false);
        return await TwoFactorEnrollment.StartAsync(users, db, audit, user, ct);
    }
}

public sealed record MyTwoFactorEnableCommand(string? Password, string? Code) : IRequest;

internal sealed class MyTwoFactorEnableHandler(UserManager<AppUser> users, IAppDbContext db, IAuditLogger audit, ICurrentUser me)
    : IRequestHandler<MyTwoFactorEnableCommand>
{
    public async Task Handle(MyTwoFactorEnableCommand c, CancellationToken ct)
    {
        var user = await TwoFactorEnrollment.AuthorizeUserAsync(users, db, await TwoFactorMe.LoadAsync(users, me), c.Password, ct, signedIn: true, staffOnly: false);
        await TwoFactorEnrollment.ConfirmAsync(users, db, audit, user, c.Code, ct);
    }
}

public sealed record MyTwoFactorDisableCommand(string? Password, string? Code) : IRequest;

internal sealed class MyTwoFactorDisableHandler(UserManager<AppUser> users, IAppDbContext db, IAuditLogger audit, ICurrentUser me, IOptions<StaffSecurityOptions> staffSecurity)
    : IRequestHandler<MyTwoFactorDisableCommand>
{
    public async Task Handle(MyTwoFactorDisableCommand c, CancellationToken ct)
    {
        var user = await TwoFactorMe.LoadAsync(users, me);
        if (user.IsDependent) throw AppException.Unauthenticated("بيانات الدخول غير صحيحة.");
        if (await users.IsLockedOutAsync(user))
            throw AppException.Of(429, ErrorCodes.AccountLocked, "تم قفل الحساب مؤقتًا بسبب محاولات فاشلة. حاول لاحقًا.");
        if (!user.TwoFactorEnabled)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "المصادقة الثنائية غير مفعّلة.");
        if (staffSecurity.Value.RequireTwoFactor && (await users.GetRolesAsync(user)).Any(Roles.IsStaffRole))
            throw AppException.Of(403, ErrorCodes.Forbidden, "المصادقة الثنائية إلزامية لحسابات الإدارة ولا يمكن إلغاؤها.");

        // إلغاء الحماية يتطلب كلمة المرور ورمز التطبيق معًا، فلا تكفي جلسة مسروقة وحدها
        if (!await users.CheckPasswordAsync(user, c.Password ?? ""))
        {
            await users.AccessFailedAsync(user);
            await db.SaveChangesAsync(ct);
            throw AppException.Validation("password", "كلمة المرور غير صحيحة.");
        }
        if (!await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, (c.Code ?? "").Replace(" ", "")))
        {
            await users.AccessFailedAsync(user);
            await db.SaveChangesAsync(ct);
            throw AppException.Validation("code", "الرمز غير صحيح.");
        }

        await users.SetTwoFactorEnabledAsync(user, false);
        await users.ResetAuthenticatorKeyAsync(user);
        await users.ResetAccessFailedCountAsync(user);
        audit.Log("auth.2fa_disabled", nameof(AppUser), user.Id.ToString(), actorId: user.Id);
        await db.SaveChangesAsync(ct);
    }
}
