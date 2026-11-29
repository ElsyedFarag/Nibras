using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Catalog;

namespace Nibras.Application.Catalog;

public sealed record SubjectDto(int Id, string NameAr, string NameEn, string Category, bool IsActive);
public sealed record StageDto(int Id, string NameAr, string NameEn, string? Track, int SortOrder, bool IsActive);
public sealed record CityDto(int Id, string NameAr, string NameEn, bool IsActive);
public sealed record DistrictDto(int Id, int CityId, string NameAr, string NameEn, bool IsActive);

// ───────────────────────── قراءة عامة (النشطة فقط) ─────────────────────────

public sealed record ListSubjectsQuery : IRequest<IReadOnlyList<SubjectDto>>;
public sealed record ListStagesQuery : IRequest<IReadOnlyList<StageDto>>;
public sealed record ListCitiesQuery : IRequest<IReadOnlyList<CityDto>>;
public sealed record ListDistrictsQuery(int CityId) : IRequest<IReadOnlyList<DistrictDto>>;

internal sealed class CatalogQueryHandlers(IAppDbContext db) :
    IRequestHandler<ListSubjectsQuery, IReadOnlyList<SubjectDto>>,
    IRequestHandler<ListStagesQuery, IReadOnlyList<StageDto>>,
    IRequestHandler<ListCitiesQuery, IReadOnlyList<CityDto>>,
    IRequestHandler<ListDistrictsQuery, IReadOnlyList<DistrictDto>>
{
    public async Task<IReadOnlyList<SubjectDto>> Handle(ListSubjectsQuery q, CancellationToken ct) =>
        await db.Subjects.AsNoTracking().Where(s => s.IsActive)
            .OrderBy(s => s.Category).ThenBy(s => s.NameAr)
            .Select(s => new SubjectDto(s.Id, s.NameAr, s.NameEn, s.Category, s.IsActive))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<StageDto>> Handle(ListStagesQuery q, CancellationToken ct) =>
        await db.EducationStages.AsNoTracking().Where(s => s.IsActive)
            .OrderBy(s => s.SortOrder).ThenBy(s => s.Id)
            .Select(s => new StageDto(s.Id, s.NameAr, s.NameEn, s.Track, s.SortOrder, s.IsActive))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<CityDto>> Handle(ListCitiesQuery q, CancellationToken ct) =>
        await db.Cities.AsNoTracking().Where(c => c.IsActive)
            .OrderBy(c => c.NameAr)
            .Select(c => new CityDto(c.Id, c.NameAr, c.NameEn, c.IsActive))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<DistrictDto>> Handle(ListDistrictsQuery q, CancellationToken ct)
    {
        var cityActive = await db.Cities.AnyAsync(c => c.Id == q.CityId && c.IsActive, ct);
        if (!cityActive) throw AppException.NotFound();

        return await db.Districts.AsNoTracking().Where(d => d.CityId == q.CityId && d.IsActive)
            .OrderBy(d => d.NameAr)
            .Select(d => new DistrictDto(d.Id, d.CityId, d.NameAr, d.NameEn, d.IsActive))
            .ToListAsync(ct);
    }
}

// ───────────────────────── إدارة الكتالوج (PUT /admin/catalog/*) ─────────────────────────
// Upsert: Id فارغ = إنشاء، وإلا تحديث. التعطيل بدل الحذف حفاظًا على الحجوزات السابقة.

public sealed record UpsertSubjectCommand(int? Id, string NameAr, string NameEn, string Category, bool IsActive) : IRequest<SubjectDto>;
public sealed record UpsertStageCommand(int? Id, string NameAr, string NameEn, string? Track, int SortOrder, bool IsActive) : IRequest<StageDto>;
public sealed record UpsertCityCommand(int? Id, string NameAr, string NameEn, bool IsActive) : IRequest<CityDto>;
public sealed record UpsertDistrictCommand(int? Id, int CityId, string NameAr, string NameEn, bool IsActive) : IRequest<DistrictDto>;

public sealed class UpsertSubjectValidator : AbstractValidator<UpsertSubjectCommand>
{
    public UpsertSubjectValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0).When(x => x.Id.HasValue);
        RuleFor(x => x.NameAr).NotEmpty().MaximumLength(100);
        RuleFor(x => x.NameEn).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Category).NotEmpty().MaximumLength(60);
    }
}

public sealed class UpsertStageValidator : AbstractValidator<UpsertStageCommand>
{
    public UpsertStageValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0).When(x => x.Id.HasValue);
        RuleFor(x => x.NameAr).NotEmpty().MaximumLength(100);
        RuleFor(x => x.NameEn).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Track).MaximumLength(100);
        RuleFor(x => x.SortOrder).InclusiveBetween(0, 10_000);
    }
}

public sealed class UpsertCityValidator : AbstractValidator<UpsertCityCommand>
{
    public UpsertCityValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0).When(x => x.Id.HasValue);
        RuleFor(x => x.NameAr).NotEmpty().MaximumLength(100);
        RuleFor(x => x.NameEn).NotEmpty().MaximumLength(100);
    }
}

public sealed class UpsertDistrictValidator : AbstractValidator<UpsertDistrictCommand>
{
    public UpsertDistrictValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0).When(x => x.Id.HasValue);
        RuleFor(x => x.CityId).GreaterThan(0);
        RuleFor(x => x.NameAr).NotEmpty().MaximumLength(100);
        RuleFor(x => x.NameEn).NotEmpty().MaximumLength(100);
    }
}

internal sealed class CatalogAdminHandlers(IAppDbContext db, IAuditLogger audit) :
    IRequestHandler<UpsertSubjectCommand, SubjectDto>,
    IRequestHandler<UpsertStageCommand, StageDto>,
    IRequestHandler<UpsertCityCommand, CityDto>,
    IRequestHandler<UpsertDistrictCommand, DistrictDto>
{
    public async Task<SubjectDto> Handle(UpsertSubjectCommand c, CancellationToken ct)
    {
        var (e, isNew) = await LoadOrCreate(db.Subjects, c.Id, ct);
        var before = isNew ? null : new { e.NameAr, e.NameEn, e.Category, e.IsActive };

        e.NameAr = c.NameAr.Trim(); e.NameEn = c.NameEn.Trim(); e.Category = c.Category.Trim(); e.IsActive = c.IsActive;
        await Save(isNew, "catalog.subject", () => e.Id, before, c, ct, () => db.Subjects.Add(e));
        return new SubjectDto(e.Id, e.NameAr, e.NameEn, e.Category, e.IsActive);
    }

    public async Task<StageDto> Handle(UpsertStageCommand c, CancellationToken ct)
    {
        var (e, isNew) = await LoadOrCreate(db.EducationStages, c.Id, ct);
        var before = isNew ? null : new { e.NameAr, e.NameEn, e.Track, e.SortOrder, e.IsActive };

        e.NameAr = c.NameAr.Trim(); e.NameEn = c.NameEn.Trim(); e.Track = c.Track?.Trim();
        e.SortOrder = c.SortOrder; e.IsActive = c.IsActive;
        await Save(isNew, "catalog.stage", () => e.Id, before, c, ct, () => db.EducationStages.Add(e));
        return new StageDto(e.Id, e.NameAr, e.NameEn, e.Track, e.SortOrder, e.IsActive);
    }

    public async Task<CityDto> Handle(UpsertCityCommand c, CancellationToken ct)
    {
        var (e, isNew) = await LoadOrCreate(db.Cities, c.Id, ct);
        var before = isNew ? null : new { e.NameAr, e.NameEn, e.IsActive };

        e.NameAr = c.NameAr.Trim(); e.NameEn = c.NameEn.Trim(); e.IsActive = c.IsActive;
        await Save(isNew, "catalog.city", () => e.Id, before, c, ct, () => db.Cities.Add(e));
        return new CityDto(e.Id, e.NameAr, e.NameEn, e.IsActive);
    }

    public async Task<DistrictDto> Handle(UpsertDistrictCommand c, CancellationToken ct)
    {
        if (!await db.Cities.AnyAsync(x => x.Id == c.CityId, ct))
            throw AppException.Validation("cityId", "المدينة غير موجودة.");

        var (e, isNew) = await LoadOrCreate(db.Districts, c.Id, ct);
        var before = isNew ? null : new { e.CityId, e.NameAr, e.NameEn, e.IsActive };

        e.CityId = c.CityId; e.NameAr = c.NameAr.Trim(); e.NameEn = c.NameEn.Trim(); e.IsActive = c.IsActive;
        await Save(isNew, "catalog.district", () => e.Id, before, c, ct, () => db.Districts.Add(e));
        return new DistrictDto(e.Id, e.CityId, e.NameAr, e.NameEn, e.IsActive);
    }

    private static async Task<(T Entity, bool IsNew)> LoadOrCreate<T>(DbSet<T> set, int? id, CancellationToken ct)
        where T : class, new()
    {
        if (id is null) return (new T(), true);
        var found = await set.FindAsync([id.Value], ct) ?? throw AppException.NotFound();
        return (found, false);
    }

    private async Task Save(bool isNew, string entityType, Func<int> idOf, object? before, object after, CancellationToken ct, Action add)
    {
        if (isNew) add();
        await db.SaveChangesAsync(ct); // يولّد المعرّف للجديد

        audit.Log(isNew ? entityType + ".created" : entityType + ".updated", entityType, idOf().ToString(), before, after);
        await db.SaveChangesAsync(ct);
    }
}
