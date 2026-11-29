using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Auth;
using Nibras.Application.Common;
using Nibras.Domain.Identity;

namespace Nibras.Application.Me;

// ───────── وسيلة التواصل الثانوية ─────────
// من سجّل ببريد يضيف جوالًا، ومن سجّل بجوال يضيف بريدًا. الوسيلة الثانوية تُعتمد برمز تحقق،
// وتُستخدم للتواصل والإشعارات فقط؛ الدخول يبقى بالوسيلة الأساسية (تغييرها من الدعم).

public sealed record ContactStatusDto(string PrimaryContact, string? Secondary, bool SecondaryVerified, string? MaskedSecondary, string Message);

internal static class ContactRules
{
    public static string Mask(string value, IdentifierKind kind)
    {
        if (kind == IdentifierKind.Phone)
            return value.Length > 6 ? value[..4] + new string('•', value.Length - 6) + value[^2..] : value;
        var at = value.IndexOf('@');
        if (at <= 1) return value;
        return value[0] + new string('•', Math.Min(at - 1, 6)) + value[at..];
    }

    public static ContactStatusDto Status(AppUser u, string message)
    {
        var emailPrimary = u.IsEmailPrimary();
        var value = emailPrimary ? u.PhoneNumber : u.Email;
        var verified = emailPrimary ? u.PhoneNumberConfirmed : u.EmailConfirmed;
        var kind = emailPrimary ? IdentifierKind.Phone : IdentifierKind.Email;
        return new(emailPrimary ? "Email" : "Phone", value, verified && value is not null, value is null ? null : Mask(value, kind), message);
    }
}

public sealed record SetSecondaryContactCommand(string Identifier) : IRequest<ContactStatusDto>;

public sealed class SetSecondaryContactValidator : AbstractValidator<SetSecondaryContactCommand>
{
    public SetSecondaryContactValidator() => RuleFor(x => x.Identifier).NotEmpty().MaximumLength(256);
}

internal sealed class SetSecondaryContactHandler(UserManager<AppUser> users, IOtpService otp, ICurrentUser current, IAuditLogger audit, IAppDbContext db)
    : IRequestHandler<SetSecondaryContactCommand, ContactStatusDto>
{
    public async Task<ContactStatusDto> Handle(SetSecondaryContactCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var user = await users.FindByIdAsync(userId.ToString()) ?? throw AppException.NotFound();
        if (user.IsDependent) throw AppException.Of(403, ErrorCodes.Forbidden, "هذا الحساب لا يدعم هذا الإجراء.");

        if (!IdentifierParser.TryParse(c.Identifier, out var id))
            throw AppException.Validation("identifier", "أدخل جوالًا سعوديًا صحيحًا (05xxxxxxxx) أو بريدًا إلكترونيًا صحيحًا.");

        var emailPrimary = user.IsEmailPrimary();
        var wantPhone = emailPrimary; // الثانوية هي عكس الأساسية
        if (wantPhone != (id.Kind == IdentifierKind.Phone))
            throw AppException.Validation("identifier", wantPhone
                ? "أضف رقم جوال سعودي (حسابك مسجّل بالبريد الإلكتروني)."
                : "أضف بريدًا إلكترونيًا (حسابك مسجّل بالجوال).");

        var primaryValue = emailPrimary ? user.Email : user.PhoneNumber;
        if (string.Equals(primaryValue, id.Value, StringComparison.OrdinalIgnoreCase))
            throw AppException.Validation("identifier", "هذه هي وسيلة دخولك الحالية.");

        var taken = await users.Users.AnyAsync(u => u.Id != user.Id && (u.UserName == id.Value || u.Email == id.Value || u.PhoneNumber == id.Value), ct);
        if (taken) throw AppException.Of(409, ErrorCodes.DuplicateRequest, "هذا الجوال أو البريد مستخدم في حساب آخر.");

        var currentValue = wantPhone ? user.PhoneNumber : user.Email;
        var currentVerified = wantPhone ? user.PhoneNumberConfirmed : user.EmailConfirmed;
        if (currentValue == id.Value && currentVerified)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "هذه الوسيلة معتمدة بالفعل.");

        var (oldValue, oldVerified) = (currentValue, currentVerified);
        if (wantPhone) { user.PhoneNumber = id.Value; user.PhoneNumberConfirmed = false; }
        else { user.Email = id.Value; user.EmailConfirmed = false; }
        var upd = await users.UpdateAsync(user);
        if (!upd.Succeeded) throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "تعذّر حفظ وسيلة التواصل.");

        try
        {
            // إعادة طلب نفس القيمة تعيد إرسال الرمز (تحكمها التهدئة وسقف الساعة)
            await otp.IssueToAsync(user, OtpPurpose.VerifyContact, wantPhone ? OtpChannel.Sms : OtpChannel.Email, id.Value, ct);
        }
        catch (Exception ex) when (ex is NotSupportedException or HttpRequestException or InvalidOperationException)
        {
            // لا نترك وسيلة غير قابلة للتحقق عالقة: نعيد الحالة السابقة
            if (wantPhone) { user.PhoneNumber = oldValue; user.PhoneNumberConfirmed = oldVerified; }
            else { user.Email = oldValue; user.EmailConfirmed = oldVerified; }
            await users.UpdateAsync(user);
            throw AppException.Of(503, "CHANNEL_UNAVAILABLE", wantPhone
                ? "خدمة الرسائل النصية غير متاحة حاليًا، فتعذّر إرسال رمز التحقق إلى الجوال. حاول لاحقًا."
                : "خدمة البريد غير متاحة حاليًا، فتعذّر إرسال رمز التحقق. حاول لاحقًا.");
        }

        audit.Log("account.secondary_contact_requested", nameof(AppUser), user.Id.ToString(),
            after: new { kind = wantPhone ? "Phone" : "Email" }, actorId: user.Id);
        await db.SaveChangesAsync(ct);
        return ContactRules.Status(user, "أرسلنا رمز التحقق. أدخله لاعتماد الوسيلة.");
    }
}

public sealed record VerifySecondaryContactCommand(string Code) : IRequest<ContactStatusDto>;

public sealed class VerifySecondaryContactValidator : AbstractValidator<VerifySecondaryContactCommand>
{
    public VerifySecondaryContactValidator() => RuleFor(x => x.Code).NotEmpty().Length(4, 10);
}

internal sealed class VerifySecondaryContactHandler(UserManager<AppUser> users, IOtpService otp, ICurrentUser current, IAuditLogger audit, IAppDbContext db)
    : IRequestHandler<VerifySecondaryContactCommand, ContactStatusDto>
{
    public async Task<ContactStatusDto> Handle(VerifySecondaryContactCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var user = await users.FindByIdAsync(userId.ToString()) ?? throw AppException.NotFound();
        var emailPrimary = user.IsEmailPrimary();
        var value = emailPrimary ? user.PhoneNumber : user.Email;
        if (string.IsNullOrEmpty(value))
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "لا توجد وسيلة تواصل بانتظار التحقق.");
        if (emailPrimary ? user.PhoneNumberConfirmed : user.EmailConfirmed)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "هذه الوسيلة معتمدة بالفعل.");

        if (!await otp.VerifyAsync(user.Id, OtpPurpose.VerifyContact, c.Code, ct))
            throw AppException.Of(422, ErrorCodes.OtpInvalid, "رمز التحقق غير صحيح أو منتهي.", "code");

        if (emailPrimary) user.PhoneNumberConfirmed = true; else user.EmailConfirmed = true;
        var upd = await users.UpdateAsync(user);
        if (!upd.Succeeded) throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "تعذّر حفظ وسيلة التواصل.");

        audit.Log("account.secondary_contact_verified", nameof(AppUser), user.Id.ToString(),
            after: new { kind = emailPrimary ? "Phone" : "Email" }, actorId: user.Id);
        await db.SaveChangesAsync(ct);
        return ContactRules.Status(user, "تم اعتماد وسيلة التواصل.");
    }
}

public sealed record RemoveSecondaryContactCommand : IRequest<ContactStatusDto>;

internal sealed class RemoveSecondaryContactHandler(UserManager<AppUser> users, ICurrentUser current, IAuditLogger audit, IAppDbContext db)
    : IRequestHandler<RemoveSecondaryContactCommand, ContactStatusDto>
{
    public async Task<ContactStatusDto> Handle(RemoveSecondaryContactCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var user = await users.FindByIdAsync(userId.ToString()) ?? throw AppException.NotFound();
        var emailPrimary = user.IsEmailPrimary();
        if (string.IsNullOrEmpty(emailPrimary ? user.PhoneNumber : user.Email))
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "لا توجد وسيلة تواصل ثانوية لحذفها.");

        if (emailPrimary) { user.PhoneNumber = null; user.PhoneNumberConfirmed = false; }
        else { user.Email = null; user.EmailConfirmed = false; }
        var upd = await users.UpdateAsync(user);
        if (!upd.Succeeded) throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "تعذّر حذف وسيلة التواصل.");

        audit.Log("account.secondary_contact_removed", nameof(AppUser), user.Id.ToString(), actorId: user.Id);
        await db.SaveChangesAsync(ct);
        return ContactRules.Status(user, "حُذفت وسيلة التواصل.");
    }
}
