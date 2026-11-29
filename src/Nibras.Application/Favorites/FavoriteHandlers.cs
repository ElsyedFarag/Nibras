using MediatR;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Application.Teachers;
using Nibras.Domain.Common;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Favorites;

public static class FavoriteRules
{
    /// <summary>سقف المفضلة للمستخدم الواحد (منع الإغراق).</summary>
    public const int MaxPerUser = 200;
}

public sealed record FavoriteStateDto(Guid TeacherId, bool Favorited);

// ───────────────────────── إضافة (PUT) — متكررة الأثر ─────────────────────────

public sealed record AddFavoriteCommand(Guid TeacherId) : IRequest<FavoriteStateDto>;

internal sealed class AddFavoriteHandler(IAppDbContext db, ICurrentUser current, TimeProvider clock)
    : IRequestHandler<AddFavoriteCommand, FavoriteStateDto>
{
    public async Task<FavoriteStateDto> Handle(AddFavoriteCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();

        // المعتمد والمنشور فقط؛ غيره يظهر كغير موجود (لا تسريب لوجوده)
        var visible = await db.TeacherProfiles.AsNoTracking().AnyAsync(t => t.UserId == c.TeacherId
            && t.VerificationStatus == TeacherVerificationStatus.Approved && t.IsPublished, ct);
        if (!visible) throw AppException.NotFound();

        if (await db.FavoriteTeachers.AnyAsync(f => f.UserId == userId && f.TeacherId == c.TeacherId, ct))
            return new FavoriteStateDto(c.TeacherId, true);

        if (await db.FavoriteTeachers.CountAsync(f => f.UserId == userId, ct) >= FavoriteRules.MaxPerUser)
            throw AppException.Of(429, ErrorCodes.RateLimited, $"الحد الأقصى للمفضلة {FavoriteRules.MaxPerUser} مدرسًا.");

        db.FavoriteTeachers.Add(new FavoriteTeacher { UserId = userId, TeacherId = c.TeacherId, CreatedAtUtc = clock.GetUtcNow().UtcDateTime });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { db.DiscardChanges(); } // سباق على القيد الفريد: موجود أصلًا
        return new FavoriteStateDto(c.TeacherId, true);
    }
}

// ───────────────────────── حذف (DELETE) — متكرر الأثر ─────────────────────────

public sealed record RemoveFavoriteCommand(Guid TeacherId) : IRequest<FavoriteStateDto>;

internal sealed class RemoveFavoriteHandler(IAppDbContext db, ICurrentUser current) : IRequestHandler<RemoveFavoriteCommand, FavoriteStateDto>
{
    public async Task<FavoriteStateDto> Handle(RemoveFavoriteCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var rows = await db.FavoriteTeachers.Where(f => f.UserId == userId && f.TeacherId == c.TeacherId).ToListAsync(ct);
        if (rows.Count > 0)
        {
            db.FavoriteTeachers.RemoveRange(rows);
            await db.SaveChangesAsync(ct);
        }
        return new FavoriteStateDto(c.TeacherId, false);
    }
}

// ───────────────────────── معرّفات المفضلة (لتلوين القلب في البطاقات) ─────────────────────────

public sealed record FavoriteIdsQuery : IRequest<IReadOnlyList<Guid>>;

internal sealed class FavoriteIdsHandler(IAppDbContext db, ICurrentUser current) : IRequestHandler<FavoriteIdsQuery, IReadOnlyList<Guid>>
{
    public async Task<IReadOnlyList<Guid>> Handle(FavoriteIdsQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        return await db.FavoriteTeachers.AsNoTracking().Where(f => f.UserId == userId)
            .OrderByDescending(f => f.CreatedAtUtc).Select(f => f.TeacherId).Take(FavoriteRules.MaxPerUser).ToListAsync(ct);
    }
}

// ───────────────────────── العرض (لوحة الطالب) ─────────────────────────

public sealed record ListFavoritesQuery(int? Page, int? PageSize) : IRequest<PagedResult<TeacherCardDto>>;

/// <summary>المدرس الذي أُوقف نشره أو إيقافه لا يظهر في القائمة ولا يُحتسب، لكن الصف يبقى فيعود بعودة نشره.</summary>
internal sealed class ListFavoritesHandler(IAppDbContext db, ICurrentUser current) : IRequestHandler<ListFavoritesQuery, PagedResult<TeacherCardDto>>
{
    public async Task<PagedResult<TeacherCardDto>> Handle(ListFavoritesQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var (page, size) = Paging.Normalize(q.Page, q.PageSize);

        var query = from f in db.FavoriteTeachers.AsNoTracking()
                    join t in db.TeacherProfiles.AsNoTracking() on f.TeacherId equals t.UserId
                    where f.UserId == userId && t.VerificationStatus == TeacherVerificationStatus.Approved && t.IsPublished
                    select new { f.CreatedAtUtc, f.Id, Teacher = t };

        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(x => x.CreatedAtUtc).ThenBy(x => x.Id).Skip((page - 1) * size).Take(size).ToListAsync(ct);

        var ids = rows.Select(r => r.Teacher.UserId).ToList();
        var prices = (await db.TeacherSubjects.AsNoTracking().Where(o => ids.Contains(o.TeacherId))
                .Select(o => new { o.TeacherId, o.Price }).ToListAsync(ct))
            .GroupBy(o => o.TeacherId).ToDictionary(g => g.Key, g => g.Min(o => o.Price));
        var genders = await db.UserProfiles.AsNoTracking().Where(u => ids.Contains(u.UserId))
            .ToDictionaryAsync(u => u.UserId, u => u.Gender, ct);
        var withAvatar = (await db.UserProfiles.AsNoTracking().Where(u => ids.Contains(u.UserId) && u.AvatarFileId != null)
            .Select(u => u.UserId).ToListAsync(ct)).ToHashSet();
        var subjects = await (from o in db.TeacherSubjects.AsNoTracking()
                              where ids.Contains(o.TeacherId)
                              join s in db.Subjects.AsNoTracking() on o.SubjectId equals s.Id
                              select new { o.TeacherId, s.Id, s.NameAr, s.NameEn }).Distinct().ToListAsync(ct);

        var items = rows.Select(r => new TeacherCardDto(
            r.Teacher.UserId, r.Teacher.DisplayName, r.Teacher.Bio.Length <= 200 ? r.Teacher.Bio : r.Teacher.Bio[..200].TrimEnd() + "…",
            genders.GetValueOrDefault(r.Teacher.UserId), r.Teacher.LessonModes,
            subjects.Where(s => s.TeacherId == r.Teacher.UserId).OrderBy(s => s.NameAr).Select(s => new SubjectRefDto(s.Id, s.NameAr, s.NameEn)).ToList(),
            prices.TryGetValue(r.Teacher.UserId, out var p) ? p : null, Money.Sar, r.Teacher.RatingAverage, r.Teacher.RatingCount, IsVerified: true,
            HasAvatar: withAvatar.Contains(r.Teacher.UserId))).ToList();

        return new PagedResult<TeacherCardDto>(items, page, size, total);
    }
}
