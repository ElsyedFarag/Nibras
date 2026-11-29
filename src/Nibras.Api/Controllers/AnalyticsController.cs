using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Nibras.Application.Analytics;

namespace Nibras.Api.Controllers;

public sealed record TrackRequest(string? Event);

/// <summary>
/// تتبّع مجهول لقمع الاستخدام: يزيد عدّادًا يوميًا فقط. لا يُسجَّل IP ولا مستخدم ولا كوكي،
/// ويُحترم رأس «عدم التتبع» DNT/Sec-GPC فلا يُحسب شيء.
/// </summary>
[ApiController]
[Route("api/v1/analytics")]
[AllowAnonymous]
[EnableRateLimiting("search")]
public sealed class AnalyticsController(ISender mediator) : ControllerBase
{
    [HttpPost("event")]
    public async Task<IActionResult> Track(TrackRequest r, CancellationToken ct)
    {
        if (Request.Headers["DNT"] == "1" || Request.Headers["Sec-GPC"] == "1") return NoContent();
        await mediator.Send(new TrackEventCommand(r.Event ?? ""), ct);
        return NoContent();
    }
}
