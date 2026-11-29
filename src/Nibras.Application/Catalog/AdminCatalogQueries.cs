using MediatR;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;

namespace Nibras.Application.Catalog;

/// <summary>قراءة الإدارة للكتالوج كاملًا بما فيه المعطَّل (ليتمكن المدير من إعادة تفعيله). Kind: subjects | education-stages | cities | districts.</summary>
public sealed record ListAdminCatalogQuery(string Kind, int? CityId) : IRequest<object>;

internal sealed class ListAdminCatalogHandler(IAppDbContext db) : IRequestHandler<ListAdminCatalogQuery, object>
{
    public async Task<object> Handle(ListAdminCatalogQuery q, CancellationToken ct)
    {
        switch (q.Kind)
        {
            case "subjects":
                return await db.Subjects.AsNoTracking().OrderBy(s => s.Category).ThenBy(s => s.NameAr)
                    .Select(s => new SubjectDto(s.Id, s.NameAr, s.NameEn, s.Category, s.IsActive)).ToListAsync(ct);
            case "education-stages":
                return await db.EducationStages.AsNoTracking().OrderBy(s => s.SortOrder).ThenBy(s => s.Id)
                    .Select(s => new StageDto(s.Id, s.NameAr, s.NameEn, s.Track, s.SortOrder, s.IsActive)).ToListAsync(ct);
            case "cities":
                return await db.Cities.AsNoTracking().OrderBy(c => c.NameAr)
                    .Select(c => new CityDto(c.Id, c.NameAr, c.NameEn, c.IsActive)).ToListAsync(ct);
            case "districts":
                if (q.CityId is not int cityId) throw AppException.Validation("cityId", "المدينة مطلوبة.");
                return await db.Districts.AsNoTracking().Where(d => d.CityId == cityId).OrderBy(d => d.NameAr)
                    .Select(d => new DistrictDto(d.Id, d.CityId, d.NameAr, d.NameEn, d.IsActive)).ToListAsync(ct);
            default:
                throw AppException.NotFound();
        }
    }
}
