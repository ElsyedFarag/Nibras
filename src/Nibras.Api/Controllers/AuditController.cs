using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nibras.Api.Infrastructure;
using Nibras.Application.Admin;

namespace Nibras.Api.Controllers;

/// <summary>بحث سجل التدقيق (FR-ADM-07). للمدير مع MFA فقط؛ للقراءة فقط (السجل append-only).</summary>
[ApiController]
[Route("api/v1/admin/audit-logs")]
[Authorize(Policy = Policies.AuditView)]
public sealed class AuditController(ISender mediator) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Search(
        [FromQuery] Guid? actorId, [FromQuery] string? entityType, [FromQuery] string? entityId, [FromQuery] string? action,
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await mediator.Send(new SearchAuditLogsQuery(actorId, entityType, entityId, action, from, to, page, pageSize), ct));
}
