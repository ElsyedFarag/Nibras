using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nibras.Api.Infrastructure;
using Nibras.Application.Privacy;
using Nibras.Domain.Identity;

namespace Nibras.Api.Controllers;

public sealed record CreateDataRequestRequest(DataRequestType Type, string Details);
public sealed record ResolveDataRequestRequest(DataRequestStatus Status, string? Note);

/// <summary>القسم 12.3: طلبات أصحاب البيانات. المستخدم يطلب ويصدّر بياناته، والدعم يعالج، والمدير ينفّذ الإخفاء.</summary>
[ApiController]
[Route("api/v1/me")]
public sealed class MyPrivacyController(ISender mediator) : ControllerBase
{
    [HttpPost("data-requests")]
    public async Task<IActionResult> Create(CreateDataRequestRequest r, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await mediator.Send(new CreateDataRequestCommand(r.Type, r.Details), ct));

    [HttpGet("data-requests")]
    public async Task<IActionResult> Mine(CancellationToken ct) => Ok(await mediator.Send(new ListMyDataRequestsQuery(), ct));

    /// <summary>تصدير فوري لبياناتك (الاطلاع). يُسجَّل في التدقيق.</summary>
    [HttpGet("data-export")]
    public async Task<IActionResult> Export(CancellationToken ct)
    {
        Response.Headers.ContentDisposition = "attachment; filename=\"nibras-my-data.json\"";
        return Ok(await mediator.Send(new ExportMyDataQuery(), ct));
    }
}

[ApiController]
[Route("api/v1/admin/data-requests")]
public sealed class AdminPrivacyController(ISender mediator) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = Policies.Support)]
    public async Task<IActionResult> List([FromQuery] DataRequestStatus? status, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await mediator.Send(new ListDataRequestsQuery(status, page, pageSize), ct));

    [HttpPost("{id:guid}/resolve")]
    [Authorize(Policy = Policies.Support)]
    public async Task<IActionResult> Resolve(Guid id, ResolveDataRequestRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new ResolveDataRequestCommand(id, r.Status, r.Note), ct));

    /// <summary>تنفيذ طلب حذف بإخفاء بيانات التعريف (المدير فقط، مع MFA). لا يمسح سجلات الحجوزات والمدفوعات.</summary>
    [HttpPost("{id:guid}/anonymize")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<IActionResult> Anonymize(Guid id, CancellationToken ct) =>
        Ok(await mediator.Send(new AnonymizeAccountCommand(id), ct));
}
