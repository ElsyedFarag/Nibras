using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nibras.Api.Infrastructure;
using Nibras.Application.Announcements;
using Nibras.Domain.Announcements;

namespace Nibras.Api.Controllers;

public sealed record AnnouncementRequest(
    string? Title, string? Body, AnnouncementLevel Level, AnnouncementAudience Audience, string? LinkUrl, string? LinkLabel,
    DateTime StartsAtUtc, DateTime? EndsAtUtc, bool IsActive, bool Dismissible, int Priority);

[ApiController]
[Route("api/v1")]
public sealed class AnnouncementsController(ISender mediator) : ControllerBase
{
    /// <summary>الإعلانات السارية الآن (عامة). يُصفّي العميل بحسب الجمهور.</summary>
    [HttpGet("announcements")]
    [AllowAnonymous]
    public async Task<IActionResult> Active(CancellationToken ct)
    {
        Response.Headers.CacheControl = "public, max-age=60";
        return Ok(await mediator.Send(new ActiveAnnouncementsQuery(), ct));
    }

    [HttpGet("admin/announcements")]
    [Authorize(Policy = Policies.CatalogManage)]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await mediator.Send(new ListAnnouncementsQuery(), ct));

    [HttpPost("admin/announcements")]
    [Authorize(Policy = Policies.CatalogManage)]
    public async Task<IActionResult> Create(AnnouncementRequest r, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await mediator.Send(Map(null, r), ct));

    [HttpPut("admin/announcements/{id:guid}")]
    [Authorize(Policy = Policies.CatalogManage)]
    public async Task<IActionResult> Update(Guid id, AnnouncementRequest r, CancellationToken ct) => Ok(await mediator.Send(Map(id, r), ct));

    [HttpDelete("admin/announcements/{id:guid}")]
    [Authorize(Policy = Policies.CatalogManage)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await mediator.Send(new DeleteAnnouncementCommand(id), ct); return NoContent(); }

    private static UpsertAnnouncementCommand Map(Guid? id, AnnouncementRequest r) => new(
        id, r.Title ?? "", r.Body ?? "", r.Level, r.Audience, r.LinkUrl, r.LinkLabel, r.StartsAtUtc, r.EndsAtUtc, r.IsActive, r.Dismissible, r.Priority);
}
