using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Auth;
using Nibras.Application.Common;
using Nibras.Domain.Identity;

namespace Nibras.Application.Admin;

// إدارة مستخدمي النظام: بحث وتصفية وإيقاف/إعادة تفعيل. للمدير فقط. لا تُعرض كلمات مرور ولا أسرار، والإيقاف يُسجَّل في التدقيق بسببه.

public sealed record AdminUserDto(
    Guid Id, string Identifier, string DisplayName, IReadOnlyList<string> Roles,
    bool IsSuspended, bool IsVerified, bool TwoFactorEnabled, DateTime CreatedAtUtc, DateTime? LockedUntilUtc = null);

internal static class AdminUserViews
{
    public static async Task<AdminUserDto> BuildAsync(UserManager<AppUser> users, IAppDbContext db, AppUser u, CancellationToken ct)
    {
        var roles = (await users.GetRolesAsync(u)).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var name = await db.UserProfiles.AsNoTracking().Where(p => p.UserId == u.Id).Select(p => p.DisplayName).FirstOrDefaultAsync(ct);
        return Of(u, name ?? "", roles);
    }

    public static AdminUserDto Of(AppUser u, string name, IReadOnlyList<string> roles) =>
        new(u.Id, u.UserName ?? "", name, roles, u.IsSuspended, u.EmailConfirmed || u.PhoneNumberConfirmed, u.TwoFactorEnabled,
            DateTime.SpecifyKind(u.CreatedAtUtc, DateTimeKind.Utc),
            u.LockoutEnd is { } e && e > DateTimeOffset.UtcNow ? e.UtcDateTime : null);
}

public sealed record AdminUserCountsDto(int Total, int Active, int Suspended, int Unverified, int Staff);
public sealed record AdminUserListDto(PagedResult<AdminUserDto> Page, AdminUserCountsDto Counts);

public sealed record SearchAdminUsersQuery(string? Search, string? Role, string? Status, int? Page, int? PageSize)
    : IRequest<AdminUserListDto>;

internal sealed class SearchAdminUsersHandler(UserManager<AppUser> users, IAppDbContext db)
    : IRequestHandler<SearchAdminUsersQuery, AdminUserListDto>
{
    public static readonly string[] Statuses = ["Active", "Suspended", "Unverified"];

    public async Task<AdminUserListDto> Handle(SearchAdminUsersQuery q, CancellationToken ct)
    {
        var (page, size) = Paging.Normalize(q.Page, q.PageSize);
        var all = db.Users.AsNoTracking().Where(u => !u.IsDependent);
        var query = all;

        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var s = q.Search.Trim();
            var lower = s.ToLowerInvariant();
            var digits = new string(s.Where(char.IsDigit).ToArray()).TrimStart('0'); // 0512… يطابق +966512…
            query = query.Where(u =>
                u.UserName!.Contains(lower) ||
                (digits.Length >= 4 && u.UserName!.Contains(digits)) ||
                db.UserProfiles.Any(p => p.UserId == u.Id && (p.FullName.Contains(s) || p.DisplayName.Contains(s))));
        }

        if (!string.IsNullOrWhiteSpace(q.Role))
        {
            var ids = (await users.GetUsersInRoleAsync(q.Role.Trim())).Select(u => u.Id).ToList();
            query = query.Where(u => ids.Contains(u.Id));
        }

        if (!string.IsNullOrWhiteSpace(q.Status))
        {
            query = q.Status.Trim() switch
            {
                "Suspended" => query.Where(u => u.IsSuspended),
                "Unverified" => query.Where(u => !u.IsSuspended && !u.EmailConfirmed && !u.PhoneNumberConfirmed),
                "Active" => query.Where(u => !u.IsSuspended && (u.EmailConfirmed || u.PhoneNumberConfirmed)),
                _ => throw AppException.Validation("status", "حالة غير معروفة.")
            };
        }

        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(u => u.CreatedAtUtc).ThenBy(u => u.Id).Skip((page - 1) * size).Take(size).ToListAsync(ct);

        var rowIds = rows.Select(r => r.Id).ToList();
        var names = await db.UserProfiles.AsNoTracking().Where(p => rowIds.Contains(p.UserId))
            .ToDictionaryAsync(p => p.UserId, p => p.DisplayName, ct);

        var items = new List<AdminUserDto>();
        foreach (var u in rows)
        {
            var roles = (await users.GetRolesAsync(u)).OrderBy(r => r, StringComparer.Ordinal).ToList();
            items.Add(AdminUserViews.Of(u, names.GetValueOrDefault(u.Id) ?? "", roles));
        }

        // عدّادات الشرائح تتجاهل المرشحات ليعرف المدير الحجم الكلي
        var suspended = await all.CountAsync(u => u.IsSuspended, ct);
        var unverified = await all.CountAsync(u => !u.IsSuspended && !u.EmailConfirmed && !u.PhoneNumberConfirmed, ct);
        var totalAll = await all.CountAsync(ct);
        var staffIds = new HashSet<Guid>();
        foreach (var r in Roles.Staff) foreach (var m in await users.GetUsersInRoleAsync(r)) staffIds.Add(m.Id);

        return new AdminUserListDto(new PagedResult<AdminUserDto>(items, page, size, total),
            new AdminUserCountsDto(totalAll, totalAll - suspended - unverified, suspended, unverified, staffIds.Count));
    }
}

public sealed record SetUserSuspensionCommand(Guid UserId, bool Suspended, string? Reason) : IRequest<AdminUserDto>;

public sealed class SetUserSuspensionValidator : AbstractValidator<SetUserSuspensionCommand>
{
    public SetUserSuspensionValidator()
    {
        RuleFor(x => x.Reason).MaximumLength(300).WithMessage("السبب أطول من المسموح (300 حرفًا).");
        RuleFor(x => x.Reason).NotEmpty().MinimumLength(5).When(x => x.Suspended)
            .WithMessage("اكتب سبب الإيقاف (5 أحرف على الأقل).");
    }
}

internal sealed class SetUserSuspensionHandler(
    UserManager<AppUser> users, ICurrentUser current, IAuditLogger audit, IAppDbContext db, ISessionService sessions)
    : IRequestHandler<SetUserSuspensionCommand, AdminUserDto>
{
    public async Task<AdminUserDto> Handle(SetUserSuspensionCommand c, CancellationToken ct)
    {
        var actor = current.UserId ?? throw AppException.Unauthenticated();
        var user = await users.FindByIdAsync(c.UserId.ToString());
        if (user is null || user.IsDependent) throw AppException.NotFound("المستخدم غير موجود.");
        if (user.Id == actor) throw AppException.Of(403, ErrorCodes.Forbidden, "لا يمكنك إيقاف حسابك بنفسك.");

        if (user.IsSuspended != c.Suspended)
        {
            user.IsSuspended = c.Suspended;
            var r = await users.UpdateAsync(user);
            if (!r.Succeeded) throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "تعذّر تحديث الحساب.");
            if (c.Suspended) await sessions.RevokeAllForUserAsync(user.Id, ct); // يُخرَج من كل أجهزته

            audit.Log(c.Suspended ? "admin.user_suspended" : "admin.user_reinstated", nameof(AppUser), user.Id.ToString(),
                after: new { reason = c.Suspended ? c.Reason!.Trim() : null }, actorId: actor);
            await db.SaveChangesAsync(ct);
        }

        return await AdminUserViews.BuildAsync(users, db, user, ct);
    }
}
