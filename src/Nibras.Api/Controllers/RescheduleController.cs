using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nibras.Api.Infrastructure;
using Nibras.Application.Bookings;

namespace Nibras.Api.Controllers;

public sealed record CreateRescheduleRequest(Guid ProposedSlotId, string? Reason);
public sealed record RejectRescheduleRequest(string? Reason);

/// <summary>إعادة الجدولة (FR-BKG-11): يقترح أحد الطرفين فترة جديدة ويوافق عليها الآخر. الوصول لطرفي الحجز فقط.</summary>
[ApiController]
[Route("api/v1/bookings/{bookingId:guid}/reschedule-requests")]
[Authorize(Policy = Policies.Participant)]
public sealed class RescheduleController(ISender mediator) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(Guid bookingId, CancellationToken ct) =>
        Ok(await mediator.Send(new ListRescheduleRequestsQuery(bookingId), ct));

    [HttpPost]
    public async Task<IActionResult> Create(Guid bookingId, CreateRescheduleRequest r, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await mediator.Send(new CreateRescheduleRequestCommand(bookingId, r.ProposedSlotId, r.Reason), ct));

    [HttpPost("{requestId:guid}/approve")]
    public async Task<IActionResult> Approve(Guid bookingId, Guid requestId, CancellationToken ct) =>
        Ok(await mediator.Send(new ApproveRescheduleCommand(bookingId, requestId), ct));

    [HttpPost("{requestId:guid}/reject")]
    public async Task<IActionResult> Reject(Guid bookingId, Guid requestId, RejectRescheduleRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new RejectRescheduleCommand(bookingId, requestId, r.Reason), ct));

    [HttpPost("{requestId:guid}/withdraw")]
    public async Task<IActionResult> Withdraw(Guid bookingId, Guid requestId, CancellationToken ct) =>
        Ok(await mediator.Send(new WithdrawRescheduleCommand(bookingId, requestId), ct));
}
