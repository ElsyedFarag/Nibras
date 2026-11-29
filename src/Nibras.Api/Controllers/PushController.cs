using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Nibras.Api.Infrastructure;
using Nibras.Application.Notifications;

namespace Nibras.Api.Controllers;

public sealed record PushSubscribeRequest(string Endpoint, string P256dh, string Auth);
public sealed record PushUnsubscribeRequest(string Endpoint);

/// <summary>اشتراك Web Push للمستخدم الحالي (جهاز/متصفح). المفتاح العام فقط يُعاد؛ الخاص لا يغادر الخادم.</summary>
[ApiController]
[Route("api/v1/push")]
[Authorize(Policy = Policies.Participant)]
public sealed class PushController(ISender mediator) : ControllerBase
{
    [HttpGet("config")]
    public async Task<IActionResult> Config(CancellationToken ct) => Ok(await mediator.Send(new GetPushConfigQuery(), ct));

    [HttpPost("subscribe")]
    [EnableRateLimiting("search")]
    public async Task<IActionResult> Subscribe(PushSubscribeRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new SubscribePushCommand(r.Endpoint, r.P256dh, r.Auth), ct));

    [HttpPost("unsubscribe")]
    public async Task<IActionResult> Unsubscribe(PushUnsubscribeRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new UnsubscribePushCommand(r.Endpoint), ct));
}
