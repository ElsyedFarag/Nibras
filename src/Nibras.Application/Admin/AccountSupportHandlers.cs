using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Nibras.Application.Abstractions;
using Nibras.Application.Auth;
using Nibras.Application.Common;
using Nibras.Domain.Identity;

namespace Nibras.Application.Admin;

// دعم الحسابات: يحل الدعم مشكلات الدخول دون أن يرى كلمة مرور أو يعيّنها.
// كل إجراء يتطلب سببًا مكتوبًا، ويُسجَّل في التدقيق، ويُنبَّه صاحب الحساب. حسابات الموظفين للمدير فقط.

public enum AccountAction { Unlock = 1, SendReset, SendVerification, SignOut, Activate, ChangeContact }

public sealed record AccountActionCommand(Guid UserId, AccountAction Action, string? Reason, string? NewIdentifier)
    : IRequest<AdminUserDto>;

public sealed class AccountActionValidator : AbstractValidator<AccountActionCommand>
{
    public AccountActionValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().MinimumLength(5).MaximumLength(300)
            .WithMessage("اكتب سبب الإجراء (5 إلى 300 حرف).");
        RuleFor(x => x.NewIdentifier).NotEmpty().MaximumLength(256)
            .When(x => x.Action == AccountAction.ChangeContact).WithMessage("أدخل الجوال أو البريد الجديد.");
    }
}

internal sealed class AccountActionHandler(
    UserManager<AppUser> users, ICurrentUser current, IAuditLogger audit, IAppDbContext db,
    ISessionService sessions, IOtpService otp, INotificationService notifications)
    : IRequestHandler<AccountActionCommand, AdminUserDto>
{
    public async Task<AdminUserDto> Handle(AccountActionCommand c, CancellationToken ct)
    {
        var actorId = current.UserId ?? throw AppException.Unauthenticated();
        var user = await users.FindByIdAsync(c.UserId.ToString());
        if (user is null || user.IsDependent) throw AppException.NotFound("المستخدم غير موجود.");
        if (user.Id == actorId) throw AppException.Of(403, ErrorCodes.Forbidden, "استخدم صفحة حسابك لإدارة حسابك بنفسك.");

        // الموظفون (ومنهم المدير) لا يمسّ حساباتهم إلا المدير الثابت
        var targetRoles = await users.GetRolesAsync(user);
        if (targetRoles.Any(Roles.IsStaffRole) && !current.IsAdmin)
            throw AppException.Of(403, ErrorCodes.Forbidden, "حسابات الموظفين يديرها المدير فقط.");

        var reason = c.Reason!.Trim();
        var verified = user.EmailConfirmed || user.PhoneNumberConfirmed;
        string audited, notice = "";

        switch (c.Action)
        {
            case AccountAction.Unlock:
                if (user.LockoutEnd is not { } end || end <= DateTimeOffset.UtcNow)
                    throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "الحساب غير مقفل.");
                await users.SetLockoutEndDateAsync(user, null);
                await users.ResetAccessFailedCountAsync(user);
                audited = "support.account_unlocked";
                notice = "فكّ فريق الدعم القفل المؤقت عن حسابك، ويمكنك تسجيل الدخول الآن.";
                break;

            case AccountAction.SendReset:
                if (user.IsSuspended) throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "الحساب موقوف؛ أعد تفعيله أولًا.");
                if (!verified) throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "الحساب غير مفعّل؛ أرسل رمز التحقق أو فعّله أولًا.");
                await otp.IssueAsync(user, OtpPurpose.ResetPassword, ct, bypassCooldown: true);
                audited = "support.reset_code_sent";
                break;

            case AccountAction.SendVerification:
                if (verified) throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "الحساب مفعّل بالفعل.");
                await otp.IssueAsync(user, OtpPurpose.VerifyAccount, ct, bypassCooldown: true);
                audited = "support.verification_sent";
                break;

            case AccountAction.SignOut:
                await sessions.RevokeAllForUserAsync(user.Id, ct);
                audited = "support.sessions_revoked";
                notice = "أخرجك فريق الدعم من جميع أجهزتك. سجّل الدخول من جديد عند الحاجة.";
                break;

            case AccountAction.Activate:
                if (verified) throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "الحساب مفعّل بالفعل.");
                if (user.IsEmailPrimary()) user.EmailConfirmed = true; else user.PhoneNumberConfirmed = true;
                Ensure(await users.UpdateAsync(user));
                audited = "support.account_activated";
                notice = "فعّل فريق الدعم حسابك، ويمكنك تسجيل الدخول الآن.";
                break;

            case AccountAction.ChangeContact:
                if (!IdentifierParser.TryParse(c.NewIdentifier, out var id))
                    throw AppException.Validation("newIdentifier", "أدخل جوالًا سعوديًا صحيحًا أو بريدًا إلكترونيًا صحيحًا.");
                var holder = await users.FindByNameAsync(id.Value);
                if (holder is not null && holder.Id != user.Id)
                    throw AppException.Of(409, ErrorCodes.DuplicateRequest, "هذا الجوال أو البريد مستخدم في حساب آخر.");

                // يُنبَّه صاحب الحساب قبل التغيير ليصل التنبيه إلى وسيلة التواصل القديمة إن أمكن
                notifications.Add(user.Id, "account.support_action", "تغيير بيانات الدخول",
                    "غيّر فريق الدعم جوال أو بريد دخول حسابك. إن لم تطلب ذلك فتواصل مع الدعم فورًا.");
                var old = user.UserName;
                user.UserName = id.Value;
                user.Email = id.Kind == IdentifierKind.Email ? id.Value : null;
                user.PhoneNumber = id.Kind == IdentifierKind.Phone ? id.Value : null;
                user.EmailConfirmed = false;
                user.PhoneNumberConfirmed = false; // يُعاد التحقق من الوسيلة الجديدة
                Ensure(await users.UpdateAsync(user));
                await sessions.RevokeAllForUserAsync(user.Id, ct);
                await otp.IssueAsync(user, OtpPurpose.VerifyAccount, ct, bypassCooldown: true);
                audit.Log("support.contact_changed", nameof(AppUser), user.Id.ToString(),
                    before: new { identifier = old }, after: new { identifier = id.Value, reason }, actorId: actorId);
                await db.SaveChangesAsync(ct);
                return await AdminUserViews.BuildAsync(users, db, user, ct);

            default:
                throw AppException.Validation("action", "إجراء غير معروف.");
        }

        audit.Log(audited, nameof(AppUser), user.Id.ToString(), after: new { reason }, actorId: actorId);
        if (notice.Length > 0) notifications.Add(user.Id, "account.support_action", "تحديث على حسابك", notice);
        await db.SaveChangesAsync(ct);
        return await AdminUserViews.BuildAsync(users, db, user, ct);
    }

    private static void Ensure(IdentityResult r)
    {
        if (!r.Succeeded) throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "تعذّر تحديث الحساب.");
    }
}
