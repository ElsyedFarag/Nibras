using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nibras.Api.Infrastructure;
using Nibras.Application.Messaging;
using Nibras.Domain.Messaging;

namespace Nibras.Api.Controllers;

public sealed record SendMessageRequest(string Body);
public sealed record ReportMessageRequest(string Reason);

/// <summary>رسائل مرتبطة بحجز (FR-MSG-01/02/03). الوصول لطرفي الحجز فقط؛ غيرهم 404.</summary>
[ApiController]
[Route("api/v1/bookings/{bookingId:guid}/messages")]
[Authorize(Policy = Policies.Participant)]
public sealed class BookingMessagesController(ISender mediator) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(Guid bookingId, [FromQuery] DateTime? beforeUtc, [FromQuery] int? take, CancellationToken ct) =>
        Ok(await mediator.Send(new ListMessagesQuery(bookingId, beforeUtc, take), ct));

    [HttpPost]
    public async Task<IActionResult> Send(Guid bookingId, SendMessageRequest r, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await mediator.Send(new SendMessageCommand(bookingId, r.Body), ct));

    /// <summary>يعلّم رسائل هذا الحجز الجديدة مقروءة عند فتح المحادثة.</summary>
    [HttpPost("read")]
    public async Task<IActionResult> MarkRead(Guid bookingId, CancellationToken ct) =>
        Ok(await mediator.Send(new MarkMessagesReadCommand(bookingId), ct));

    [HttpPost("{messageId:guid}/report")]
    public async Task<IActionResult> Report(Guid bookingId, Guid messageId, ReportMessageRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new ReportMessageCommand(bookingId, messageId, r.Reason), ct));
}

/// <summary>عدد الرسائل غير المقروءة لكل حجز للمستخدم الحالي (يُعرض كشارة على زر المحادثة).</summary>
[ApiController]
[Route("api/v1/me/unread-messages")]
[Authorize(Policy = Policies.Participant)]
public sealed class UnreadMessagesController(ISender mediator) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await mediator.Send(new ListUnreadMessagesQuery(), ct));
}

public sealed record ResolveReportRequest(MessageReportStatus Decision, string? Note);

/// <summary>مراجعة الدعم للبلاغات: قراءة المحادثة المبلَّغ عنها فقط، ويُسجَّل كل اطلاع.</summary>
[ApiController]
[Route("api/v1/admin/message-reports")]
[Authorize(Policy = Policies.Support)]
public sealed class AdminMessageReportsController(ISender mediator) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] MessageReportStatus? status, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await mediator.Send(new ListMessageReportsQuery(status, page, pageSize), ct));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Conversation(Guid id, CancellationToken ct) =>
        Ok(await mediator.Send(new GetReportedConversationQuery(id), ct));

    [HttpPost("{id:guid}/resolve")]
    public async Task<IActionResult> Resolve(Guid id, ResolveReportRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new ResolveMessageReportCommand(id, r.Decision, r.Note), ct));
}

[ApiController]
[Route("api/v1/me/referral")]
[Authorize(Policy = Policies.Participant)]
public sealed class ReferralController(ISender mediator) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct) => Ok(await mediator.Send(new Nibras.Application.Coupons.GetMyReferralQuery(), ct));
}
