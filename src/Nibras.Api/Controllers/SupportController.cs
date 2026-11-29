using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nibras.Api.Infrastructure;
using Nibras.Application.Support;
using Nibras.Domain.Support;

namespace Nibras.Api.Controllers;

public sealed record CreateTicketRequest(TicketCategory Category, string Subject, string Description, Guid? BookingId, bool Urgent = false);
public sealed record TicketMessageRequest(string Body);
public sealed record StaffReplyRequest(string Body, bool Internal = false);
public sealed record TicketStatusRequest(TicketStatus Status);
public sealed record NoShowDecisionRequest(NoShowDecision Decision, string Note);

/// <summary>شكاوى المستخدم وبلاغاته (FR-SUP-01/02) والإبلاغ العاجل أثناء الحصة (FR-LOC-08).</summary>
[ApiController]
[Route("api/v1/support/tickets")]
[Authorize]
public sealed class SupportTicketsController(ISender mediator) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Create(CreateTicketRequest r, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await mediator.Send(new CreateTicketCommand(r.Category, r.Subject, r.Description, r.BookingId, r.Urgent), ct));

    [HttpGet]
    public async Task<IActionResult> Mine([FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await mediator.Send(new ListMyTicketsQuery(page, pageSize), ct));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) => Ok(await mediator.Send(new GetMyTicketQuery(id), ct));

    [HttpPost("{id:guid}/messages")]
    public async Task<IActionResult> Reply(Guid id, TicketMessageRequest r, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await mediator.Send(new AddTicketMessageCommand(id, r.Body), ct));
}

/// <summary>طابور الدعم: الأعلى أولوية أولًا. كل اطلاع وإجراء في سجل التدقيق. القرار على بلاغ عدم الحضور يطبّق الاسترداد الآلي نفسه.</summary>
[ApiController]
[Route("api/v1/admin/support/tickets")]
[Authorize(Policy = Policies.Support)]
public sealed class AdminSupportTicketsController(ISender mediator) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] TicketStatus? status, [FromQuery] TicketPriority? priority, [FromQuery] TicketCategory? category,
        [FromQuery] bool? unassigned, [FromQuery] bool? mine, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await mediator.Send(new ListAdminTicketsQuery(status, priority, category, unassigned, mine, page, pageSize), ct));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) => Ok(await mediator.Send(new GetAdminTicketQuery(id), ct));

    [HttpPost("{id:guid}/claim")]
    public async Task<IActionResult> Claim(Guid id, CancellationToken ct) => Ok(await mediator.Send(new ClaimTicketCommand(id), ct));

    [HttpPost("{id:guid}/reply")]
    public async Task<IActionResult> Reply(Guid id, StaffReplyRequest r, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await mediator.Send(new StaffReplyCommand(id, r.Body, r.Internal), ct));

    // بلاغ عدم حضور محوَّل (تعذر إثبات الدخول آليًا): الأدلة ثم القرار. يتبع الاسترداد الآلي نفسه المعتمد للبلاغ المباشر.
    [HttpGet("{id:guid}/no-show")]
    public async Task<IActionResult> NoShowEvidence(Guid id, CancellationToken ct) => Ok(await mediator.Send(new GetNoShowEvidenceQuery(id), ct));

    [HttpPost("{id:guid}/no-show-decision")]
    public async Task<IActionResult> DecideNoShow(Guid id, NoShowDecisionRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new DecideNoShowCommand(id, r.Decision, r.Note), ct));

    [HttpPost("{id:guid}/status")]
    public async Task<IActionResult> Status(Guid id, TicketStatusRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new ChangeTicketStatusCommand(id, r.Status), ct));
}
