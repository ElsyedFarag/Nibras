using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nibras.Api.Infrastructure;
using Nibras.Application.Catalog;

namespace Nibras.Api.Controllers;

/// <summary>الكتالوج العام (القسم 10.2): النشط فقط.</summary>
[ApiController]
[Route("api/v1")]
[AllowAnonymous]
public sealed class CatalogController(ISender mediator) : ControllerBase
{
    [HttpGet("subjects")]
    public async Task<IActionResult> Subjects(CancellationToken ct) => Ok(await mediator.Send(new ListSubjectsQuery(), ct));

    [HttpGet("education-stages")]
    public async Task<IActionResult> Stages(CancellationToken ct) => Ok(await mediator.Send(new ListStagesQuery(), ct));

    [HttpGet("cities")]
    public async Task<IActionResult> Cities(CancellationToken ct) => Ok(await mediator.Send(new ListCitiesQuery(), ct));

    [HttpGet("cities/{id:int}/districts")]
    public async Task<IActionResult> Districts(int id, CancellationToken ct) =>
        Ok(await mediator.Send(new ListDistrictsQuery(id), ct));
}

public sealed record UpsertSubjectRequest(int? Id, string NameAr, string NameEn, string Category, bool IsActive);
public sealed record UpsertStageRequest(int? Id, string NameAr, string NameEn, string? Track, int SortOrder, bool IsActive);
public sealed record UpsertCityRequest(int? Id, string NameAr, string NameEn, bool IsActive);
public sealed record UpsertDistrictRequest(int? Id, int CityId, string NameAr, string NameEn, bool IsActive);

[ApiController]
[Route("api/v1/admin/catalog")]
[Authorize(Policy = Policies.CatalogManage)]
public sealed class AdminCatalogController(ISender mediator) : ControllerBase
{
    /// <summary>الكتالوج كاملًا (بما فيه المعطَّل). kind: subjects | education-stages | cities | districts (مع cityId).</summary>
    [HttpGet("{kind}")]
    public async Task<IActionResult> All(string kind, [FromQuery] int? cityId, CancellationToken ct) =>
        Ok(await mediator.Send(new ListAdminCatalogQuery(kind, cityId), ct));

    [HttpPut("subjects")]
    public async Task<IActionResult> Subject(UpsertSubjectRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new UpsertSubjectCommand(r.Id, r.NameAr, r.NameEn, r.Category, r.IsActive), ct));

    [HttpPut("education-stages")]
    public async Task<IActionResult> Stage(UpsertStageRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new UpsertStageCommand(r.Id, r.NameAr, r.NameEn, r.Track, r.SortOrder, r.IsActive), ct));

    [HttpPut("cities")]
    public async Task<IActionResult> City(UpsertCityRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new UpsertCityCommand(r.Id, r.NameAr, r.NameEn, r.IsActive), ct));

    [HttpPut("districts")]
    public async Task<IActionResult> District(UpsertDistrictRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new UpsertDistrictCommand(r.Id, r.CityId, r.NameAr, r.NameEn, r.IsActive), ct));
}
