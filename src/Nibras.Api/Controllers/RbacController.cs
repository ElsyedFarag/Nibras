using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nibras.Api.Infrastructure;
using Nibras.Application.Rbac;

namespace Nibras.Api.Controllers;

public sealed record SaveRoleRequest(string Name, string[] Permissions);
public sealed record SetUserRolesRequest(string[] Roles);
public sealed record CreateStaffRequest(string Identifier, string FullName, string[] Roles);

/// <summary>FR-ADM-09: أدوار مخصصة بصلاحيات دقيقة. للمدير الثابت مع MFA فقط (لا تُمنح هذه الصلاحية لدور مخصص).</summary>
[ApiController]
[Route("api/v1/admin/rbac")]
[Authorize(Policy = Policies.Admin)]
public sealed class RbacController(ISender mediator) : ControllerBase
{
    [HttpGet("permissions")]
    public async Task<IActionResult> Permissions(CancellationToken ct) => Ok(await mediator.Send(new ListPermissionsQuery(), ct));

    [HttpGet("roles")]
    public async Task<IActionResult> Roles(CancellationToken ct) => Ok(await mediator.Send(new ListCustomRolesQuery(), ct));

    [HttpPut("roles")]
    public async Task<IActionResult> Save(SaveRoleRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new SaveCustomRoleCommand(r.Name, r.Permissions ?? []), ct));

    [HttpDelete("roles/{name}")]
    public async Task<IActionResult> Delete(string name, CancellationToken ct)
    {
        await mediator.Send(new DeleteCustomRoleCommand(name), ct);
        return NoContent();
    }

    [HttpGet("users")]
    public async Task<IActionResult> Find([FromQuery] string identifier, CancellationToken ct) =>
        Ok(await mediator.Send(new FindStaffUserQuery(identifier ?? ""), ct));

    [HttpPost("users")]
    public async Task<IActionResult> CreateStaff(CreateStaffRequest r, CancellationToken ct) =>
        StatusCode(201, await mediator.Send(new CreateStaffCommand(r.Identifier ?? "", r.FullName ?? "", r.Roles ?? []), ct));

    [HttpPost("users/{userId:guid}/reset-two-factor")]
    public async Task<IActionResult> ResetTwoFactor(Guid userId, CancellationToken ct) =>
        Ok(await mediator.Send(new ResetStaffTwoFactorCommand(userId), ct));

    [HttpPut("users/{userId:guid}/roles")]
    public async Task<IActionResult> SetRoles(Guid userId, SetUserRolesRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new SetUserCustomRolesCommand(userId, r.Roles ?? []), ct));
}
