using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nibras.Api.Infrastructure;
using Nibras.Application.Favorites;

namespace Nibras.Api.Controllers;

/// <summary>قائمة المفضلة للطالب/ولي الأمر (FR-SRCH-06). الإضافة والحذف متكرران الأثر.</summary>
[ApiController]
[Route("api/v1/me/favorites/teachers")]
[Authorize(Policy = Policies.Customer)]
public sealed class FavoritesController(ISender mediator) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await mediator.Send(new ListFavoritesQuery(page, pageSize), ct));

    /// <summary>معرّفات مدرسي المفضلة فقط (حتى 200)، لتعرف الواجهة أي القلوب ممتلئة.</summary>
    [HttpGet("ids")]
    public async Task<IActionResult> Ids(CancellationToken ct) => Ok(await mediator.Send(new FavoriteIdsQuery(), ct));

    [HttpPut("{teacherId:guid}")]
    public async Task<IActionResult> Add(Guid teacherId, CancellationToken ct) => Ok(await mediator.Send(new AddFavoriteCommand(teacherId), ct));

    [HttpDelete("{teacherId:guid}")]
    public async Task<IActionResult> Remove(Guid teacherId, CancellationToken ct) => Ok(await mediator.Send(new RemoveFavoriteCommand(teacherId), ct));
}
