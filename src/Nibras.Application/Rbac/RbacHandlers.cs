using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Auth;
using Nibras.Application.Common;
using Nibras.Domain.Identity;

namespace Nibras.Application.Rbac;

// FR-ADM-09: أدوار مخصصة مركّبة من صلاحيات دقيقة. الدور المخصص = دور Identity خارج الأدوار الثابتة،
// وصلاحياته مطالبات perm على الدور (AspNetRoleClaims)، فلا جداول جديدة. تدخل الصلاحيات في الرمز عند الدخول والتجديد.

public sealed record PermissionDto(string Code, string DescriptionAr);
public sealed record CustomRoleDto(string Name, IReadOnlyList<string> Permissions, int MemberCount);
public sealed record StaffUserDto(Guid UserId, string Identifier, string DisplayName, bool IsSuspended, bool TwoFactorEnabled,
    IReadOnlyList<string> BuiltInRoles, IReadOnlyList<string> CustomRoles);

internal static class RbacGuard
{
    public static readonly Regex NamePattern = new(@"^[A-Za-z0-9\u0600-\u06FF][A-Za-z0-9 _\-\u0600-\u06FF]{1,58}[A-Za-z0-9\u0600-\u06FF]$", RegexOptions.Compiled);

    public static async Task<CustomRoleDto> ToDtoAsync(RoleManager<AppRole> roles, UserManager<AppUser> users, AppRole role)
    {
        var perms = (await roles.GetClaimsAsync(role)).Where(c => c.Type == Permissions.ClaimType).Select(c => c.Value)
            .OrderBy(x => x, StringComparer.Ordinal).ToList();
        var members = (await users.GetUsersInRoleAsync(role.Name!)).Count;
        return new CustomRoleDto(role.Name!, perms, members);
    }

    public static async Task<AppRole> LoadCustomAsync(RoleManager<AppRole> roles, string name)
    {
        if (!Roles.IsCustom(name)) throw AppException.Of(403, ErrorCodes.Forbidden, "الأدوار الثابتة لا تُعدَّل من هنا.");
        return await roles.FindByNameAsync(name) ?? throw AppException.NotFound("الدور غير موجود.");
    }
}

// ───────────────────────── الكتالوج والقوائم ─────────────────────────

public sealed record ListPermissionsQuery : IRequest<IReadOnlyList<PermissionDto>>;

internal sealed class ListPermissionsHandler : IRequestHandler<ListPermissionsQuery, IReadOnlyList<PermissionDto>>
{
    public Task<IReadOnlyList<PermissionDto>> Handle(ListPermissionsQuery q, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<PermissionDto>>(Permissions.All.Select(p => new PermissionDto(p.Key, p.Value)).ToList());
}

public sealed record ListCustomRolesQuery : IRequest<IReadOnlyList<CustomRoleDto>>;

internal sealed class ListCustomRolesHandler(RoleManager<AppRole> roles, UserManager<AppUser> users)
    : IRequestHandler<ListCustomRolesQuery, IReadOnlyList<CustomRoleDto>>
{
    public async Task<IReadOnlyList<CustomRoleDto>> Handle(ListCustomRolesQuery q, CancellationToken ct)
    {
        var all = await roles.Roles.OrderBy(r => r.Name).ToListAsync(ct);
        var result = new List<CustomRoleDto>();
        foreach (var r in all.Where(r => Roles.IsCustom(r.Name!)))
            result.Add(await RbacGuard.ToDtoAsync(roles, users, r));
        return result;
    }
}

// ───────────────────────── إنشاء/تعديل دور ─────────────────────────

public sealed record SaveCustomRoleCommand(string Name, IReadOnlyList<string> Permissions) : IRequest<CustomRoleDto>;

public sealed class SaveCustomRoleValidator : AbstractValidator<SaveCustomRoleCommand>
{
    public SaveCustomRoleValidator()
    {
        RuleFor(x => x.Name).NotEmpty().Must(n => RbacGuard.NamePattern.IsMatch(n.Trim()))
            .WithMessage("اسم الدور 3–60 حرفًا (حروف وأرقام ومسافة وشرطة).");
        RuleFor(x => x.Permissions).NotNull().Must(p => p is { Count: > 0 }).WithMessage("اختر صلاحية واحدة على الأقل.");
    }
}

internal sealed class SaveCustomRoleHandler(
    RoleManager<AppRole> roles, UserManager<AppUser> users, ICurrentUser current, IAuditLogger audit, IAppDbContext db,
    ISessionService sessions)
    : IRequestHandler<SaveCustomRoleCommand, CustomRoleDto>
{
    public async Task<CustomRoleDto> Handle(SaveCustomRoleCommand c, CancellationToken ct)
    {
        var actor = current.UserId ?? throw AppException.Unauthenticated();
        var name = c.Name.Trim();
        if (!Roles.IsCustom(name))
            throw AppException.Validation("name", "هذا الاسم محجوز لدور ثابت.");

        var wanted = c.Permissions.Select(p => p.Trim()).Distinct(StringComparer.Ordinal).ToList();
        var unknown = wanted.FirstOrDefault(p => !Permissions.All.ContainsKey(p));
        if (unknown is not null) throw AppException.Validation("permissions", "صلاحية غير معروفة.");

        var role = await roles.FindByNameAsync(name);
        var created = role is null;
        IReadOnlyList<string> before = [];

        if (role is null)
        {
            role = new AppRole(name);
            var r = await roles.CreateAsync(role);
            if (!r.Succeeded) throw AppException.Validation("name", "تعذّر إنشاء الدور.");
        }
        else
        {
            var existing = await roles.GetClaimsAsync(role);
            before = existing.Where(x => x.Type == Permissions.ClaimType).Select(x => x.Value).ToList();
            foreach (var old in existing.Where(x => x.Type == Permissions.ClaimType && !wanted.Contains(x.Value)))
                await roles.RemoveClaimAsync(role, old);
        }

        var have = (await roles.GetClaimsAsync(role)).Where(x => x.Type == Permissions.ClaimType).Select(x => x.Value).ToHashSet();
        foreach (var p in wanted.Where(p => !have.Contains(p)))
            await roles.AddClaimAsync(role, new Claim(Permissions.ClaimType, p));

        // تغيير الصلاحيات يسري على الجلسات الجديدة والتجديد؛ نُنهي جلسات الأعضاء الحاليين ليعاد إصدار رموزهم فورًا
        if (!created)
            foreach (var u in await users.GetUsersInRoleAsync(name))
                await sessions.RevokeAllForUserAsync(u.Id, ct);

        audit.Log(created ? "rbac.role_created" : "rbac.role_updated", "CustomRole", name,
            before: created ? null : new { Permissions = before }, after: new { Permissions = wanted }, actorId: actor);
        await db.SaveChangesAsync(ct);
        return await RbacGuard.ToDtoAsync(roles, users, role);
    }
}

// ───────────────────────── حذف دور ─────────────────────────

public sealed record DeleteCustomRoleCommand(string Name) : IRequest;

internal sealed class DeleteCustomRoleHandler(
    RoleManager<AppRole> roles, UserManager<AppUser> users, ICurrentUser current, IAuditLogger audit, IAppDbContext db)
    : IRequestHandler<DeleteCustomRoleCommand>
{
    public async Task Handle(DeleteCustomRoleCommand c, CancellationToken ct)
    {
        var actor = current.UserId ?? throw AppException.Unauthenticated();
        var role = await RbacGuard.LoadCustomAsync(roles, c.Name.Trim());
        if ((await users.GetUsersInRoleAsync(role.Name!)).Count > 0)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "الدور مُسنَد لمستخدمين. أزله منهم أولًا.");

        var r = await roles.DeleteAsync(role);
        if (!r.Succeeded) throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "تعذّر حذف الدور.");
        audit.Log("rbac.role_deleted", "CustomRole", role.Name!, actorId: actor);
        await db.SaveChangesAsync(ct);
    }
}

// ───────────────────────── المستخدمون وإسناد الأدوار ─────────────────────────

public sealed record FindStaffUserQuery(string Identifier) : IRequest<StaffUserDto>;

internal sealed class FindStaffUserHandler(UserManager<AppUser> users, IAppDbContext db)
    : IRequestHandler<FindStaffUserQuery, StaffUserDto>
{
    public async Task<StaffUserDto> Handle(FindStaffUserQuery q, CancellationToken ct)
    {
        var user = IdentifierParser.TryParse(q.Identifier, out var id) ? await users.FindByNameAsync(id.Value) : null;
        if (user is null || user.IsDependent) throw AppException.NotFound("لا يوجد مستخدم بهذا المعرّف.");
        return await StaffViews.BuildAsync(users, db, user, ct);
    }
}

internal static class StaffViews
{
    public static async Task<StaffUserDto> BuildAsync(UserManager<AppUser> users, IAppDbContext db, AppUser user, CancellationToken ct)
    {
        var roles = await users.GetRolesAsync(user);
        var name = await db.UserProfiles.AsNoTracking().Where(p => p.UserId == user.Id).Select(p => p.DisplayName).FirstOrDefaultAsync(ct);
        return new StaffUserDto(user.Id, user.UserName ?? "", name ?? "", user.IsSuspended, user.TwoFactorEnabled,
            roles.Where(r => !Roles.IsCustom(r)).OrderBy(r => r).ToList(), roles.Where(Roles.IsCustom).OrderBy(r => r).ToList());
    }
}

public sealed record SetUserCustomRolesCommand(Guid UserId, IReadOnlyList<string> Roles) : IRequest<StaffUserDto>;

internal sealed class SetUserCustomRolesHandler(
    RoleManager<AppRole> roles, UserManager<AppUser> users, ICurrentUser current, IAuditLogger audit, IAppDbContext db,
    ISessionService sessions)
    : IRequestHandler<SetUserCustomRolesCommand, StaffUserDto>
{
    public async Task<StaffUserDto> Handle(SetUserCustomRolesCommand c, CancellationToken ct)
    {
        var actor = current.UserId ?? throw AppException.Unauthenticated();
        var user = await users.FindByIdAsync(c.UserId.ToString());
        if (user is null || user.IsDependent) throw AppException.NotFound("المستخدم غير موجود.");
        if (user.Id == actor) throw AppException.Of(403, ErrorCodes.Forbidden, "لا يمكنك تعديل أدوارك بنفسك.");

        var wanted = c.Roles.Select(r => r.Trim()).Where(r => r.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        foreach (var name in wanted)
            await RbacGuard.LoadCustomAsync(roles, name); // ثابت أو غير موجود: يُرفض

        var current0 = (await users.GetRolesAsync(user)).Where(Roles.IsCustom).ToList();
        var add = wanted.Except(current0).ToList();
        var remove = current0.Except(wanted).ToList();

        if (add.Count > 0 && !(await users.AddToRolesAsync(user, add)).Succeeded)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "تعذّر إسناد الدور.");
        if (remove.Count > 0 && !(await users.RemoveFromRolesAsync(user, remove)).Succeeded)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "تعذّر إزالة الدور.");

        // يُعاد الدخول ليدخل الدور (أو تخرج صلاحياته) في الرمز، مع المصادقة الثنائية للأدوار الإدارية
        if (add.Count > 0 || remove.Count > 0) await sessions.RevokeAllForUserAsync(user.Id, ct);

        audit.Log("rbac.user_roles_set", nameof(AppUser), user.Id.ToString(),
            before: new { Roles = current0 }, after: new { Roles = wanted }, actorId: actor);
        await db.SaveChangesAsync(ct);
        return await StaffViews.BuildAsync(users, db, user, ct);
    }
}


// ───────────────────────── إنشاء حساب موظف ─────────────────────────

public sealed record CreateStaffCommand(string Identifier, string FullName, IReadOnlyList<string> Roles) : IRequest<CreatedStaffDto>;
public sealed record CreatedStaffDto(StaffUserDto User, string TemporaryPassword);

/// <summary>
/// المدير ينشئ حساب موظف بدور إداري ثابت (دعم/مراجعة مدرسين/مالية) أو مخصص، دون دور المدير نفسه.
/// تُولَّد كلمة مرور مؤقتة تظهر مرة واحدة؛ الموظف يدخل فيُطلب منه تفعيل المصادقة الثنائية قبل أي عمل.
/// </summary>
internal sealed class CreateStaffHandler(
    UserManager<AppUser> users, RoleManager<AppRole> roles, IAppDbContext db, ICurrentUser current, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<CreateStaffCommand, CreatedStaffDto>
{
    private static readonly string[] BuiltIn = [Roles.Support, Roles.TeacherReviewer, Roles.Finance];

    public async Task<CreatedStaffDto> Handle(CreateStaffCommand c, CancellationToken ct)
    {
        var actor = current.UserId ?? throw AppException.Unauthenticated();
        var fullName = c.FullName.Trim();
        if (fullName.Length < 2 || fullName.Length > 100) throw AppException.Validation("fullName", "الاسم بين حرفين و100 حرف.");
        if (!IdentifierParser.TryParse(c.Identifier, out var id)) throw AppException.Validation("identifier", "أدخل بريدًا إلكترونيًا أو رقم جوال صحيحًا.");

        var wanted = c.Roles.Select(r => r.Trim()).Where(r => r.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (wanted.Count == 0) throw AppException.Validation("roles", "اختر دورًا واحدًا على الأقل.");
        foreach (var name in wanted)
        {
            if (BuiltIn.Contains(name, StringComparer.Ordinal)) continue;
            if (name == Roles.Admin || !Roles.IsCustom(name))
                throw AppException.Validation("roles", "لا يُنشأ مدير أو حساب طالب/مدرس من هنا.");
            await RbacGuard.LoadCustomAsync(roles, name);
        }

        if (await users.FindByNameAsync(id.Value) is not null)
            throw AppException.Of(409, ErrorCodes.DuplicateRequest, "يوجد حساب بهذا المعرّف.");

        var password = NewPassword();
        var now = clock.GetUtcNow().UtcDateTime;
        var user = new AppUser
        {
            UserName = id.Value,
            Email = id.Kind == IdentifierKind.Email ? id.Value : null,
            PhoneNumber = id.Kind == IdentifierKind.Phone ? id.Value : null,
            EmailConfirmed = id.Kind == IdentifierKind.Email,
            PhoneNumberConfirmed = id.Kind == IdentifierKind.Phone,
            LockoutEnabled = true,
            CreatedAtUtc = now
        };
        var created = await users.CreateAsync(user, password);
        if (!created.Succeeded) throw AppException.FromIdentity(created.Errors);
        if (!(await users.AddToRolesAsync(user, wanted)).Succeeded)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "تعذّر إسناد الدور.");

        db.UserProfiles.Add(new UserProfile { UserId = user.Id, FullName = fullName, DisplayName = fullName.Split(' ')[0] });
        audit.Log("rbac.staff_created", nameof(AppUser), user.Id.ToString(), after: new { Roles = wanted }, actorId: actor);
        await db.SaveChangesAsync(ct);
        return new CreatedStaffDto(await StaffViews.BuildAsync(users, db, user, ct), password);
    }

    private static string NewPassword()
    {
        const string upper = "ABCDEFGHJKLMNPQRSTUVWXYZ", lower = "abcdefghijkmnopqrstuvwxyz", digits = "23456789", symbols = "!@#$%*?";
        var all = upper + lower + digits + symbols;
        var chars = new List<char> { Pick(upper), Pick(lower), Pick(digits), Pick(symbols) };
        while (chars.Count < 16) chars.Add(Pick(all));
        return new string(chars.OrderBy(_ => RandomNumberGenerator.GetInt32(int.MaxValue)).ToArray());
    }

    private static char Pick(string set) => set[RandomNumberGenerator.GetInt32(set.Length)];
}


// ───────────────────────── استبدال المصادقة الثنائية (فقدان الجهاز) ─────────────────────────

public sealed record ResetStaffTwoFactorCommand(Guid UserId) : IRequest<StaffUserDto>;

/// <summary>
/// يعطّل المصادقة الثنائية لموظف فقد جهازه ويُبطل مفتاحه وجلساته؛ عند دخوله التالي يُطلب منه إعداد جديد.
/// لا ينفّذه المدير على نفسه، ولا يُطبّق على غير الموظفين.
/// </summary>
internal sealed class ResetStaffTwoFactorHandler(
    UserManager<AppUser> users, ICurrentUser current, IAuditLogger audit, IAppDbContext db, ISessionService sessions)
    : IRequestHandler<ResetStaffTwoFactorCommand, StaffUserDto>
{
    public async Task<StaffUserDto> Handle(ResetStaffTwoFactorCommand c, CancellationToken ct)
    {
        var actor = current.UserId ?? throw AppException.Unauthenticated();
        var user = await users.FindByIdAsync(c.UserId.ToString());
        if (user is null || user.IsDependent) throw AppException.NotFound("المستخدم غير موجود.");
        if (user.Id == actor) throw AppException.Of(403, ErrorCodes.Forbidden, "لا يمكنك إعادة تعيين مصادقتك بنفسك.");
        if (!(await users.GetRolesAsync(user)).Any(Roles.IsStaffRole))
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "هذا الحساب ليس حساب موظف.");

        await users.SetTwoFactorEnabledAsync(user, false);
        await users.ResetAuthenticatorKeyAsync(user);
        await sessions.RevokeAllForUserAsync(user.Id, ct);

        audit.Log("rbac.two_factor_reset", nameof(AppUser), user.Id.ToString(), actorId: actor);
        await db.SaveChangesAsync(ct);
        return await StaffViews.BuildAsync(users, db, user, ct);
    }
}
