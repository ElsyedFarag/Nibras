using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nibras.Api.Infrastructure;
using Nibras.Application.Disputes;
using Nibras.Domain.Disputes;

namespace Nibras.Api.Controllers;

public sealed record OpenDisputeRequest(DisputeReason Reason, string Details);
public sealed record DecideDisputeRequest(DisputeDecision Decision, string Note, decimal? Amount);
public sealed record AppealDisputeRequest(string Reason);
public sealed record ReviewAppealRequest(AppealOutcome Outcome, string Note, DisputeDecision? Decision = null, decimal? Amount = null);

/// <summary>النزاع على حصة مكتملة (FR-LSN-03): طرفا الحجز فقط، خلال المهلة.</summary>
[ApiController]
[Route("api/v1/bookings/{bookingId:guid}/disputes")]
[Authorize(Policy = Policies.Participant)]
public sealed class BookingDisputesController(ISender mediator) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Open(Guid bookingId, OpenDisputeRequest r, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await mediator.Send(new OpenDisputeCommand(bookingId, r.Reason, r.Details), ct));

    [HttpGet]
    public async Task<IActionResult> Get(Guid bookingId, CancellationToken ct) =>
        Ok(await mediator.Send(new GetBookingDisputeQuery(bookingId), ct));

    /// <summary>استئناف قرار النزاع مرة واحدة خلال المهلة (FR-LSN-07).</summary>
    [HttpPost("appeal")]
    public async Task<IActionResult> Appeal(Guid bookingId, AppealDisputeRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new AppealDisputeCommand(bookingId, r.Reason ?? ""), ct));
}

/// <summary>مراجعة الدعم للنزاعات. القرار موثق ومعلَّل، والأثر المالي يمر بموافقة المالي.</summary>
[ApiController]
[Route("api/v1/admin/disputes")]
public sealed class AdminDisputesController(ISender mediator) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = Policies.DisputeRead)]
    public async Task<IActionResult> List([FromQuery] DisputeStatus? status, [FromQuery] int? page, [FromQuery] int? pageSize, [FromQuery] bool appealPending, CancellationToken ct) =>
        Ok(await mediator.Send(new ListDisputesQuery(status, page, pageSize, appealPending), ct));

    [HttpGet("{id:guid}")]
    [Authorize(Policy = Policies.DisputeRead)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) => Ok(await mediator.Send(new GetAdminDisputeQuery(id), ct));

    [HttpPost("{id:guid}/decision")]
    [Authorize(Policy = Policies.Support)]
    public async Task<IActionResult> Decide(Guid id, DecideDisputeRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new DecideDisputeCommand(id, r.Decision, r.Note, r.Amount), ct));
}

/// <summary>مراجعة الاستئناف: للمدير الثابت فقط، ومن غير من أصدر القرار الأول.</summary>
[ApiController]
[Route("api/v1/admin/disputes/{id:guid}/appeal")]
[Authorize(Policy = Policies.Admin)]
public sealed class AdminDisputeAppealsController(ISender mediator) : ControllerBase
{
    [HttpPost("review")]
    public async Task<IActionResult> Review(Guid id, ReviewAppealRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new ReviewAppealCommand(id, r.Outcome, r.Note ?? "", r.Decision, r.Amount), ct));
}
