using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nibras.Api.Infrastructure;
using Nibras.Application.Admin;

namespace Nibras.Api.Controllers;

public sealed record SuspensionRequest(bool Suspended, string? Reason);
public sealed record AccountActionRequest(string? Reason, string? NewIdentifier);

/// <summary>إدارة مستخدمي النظام. القراءة وإجراءات الدعم للدعم والمدير؛ الإيقاف للمدير؛ التفعيل اليدوي وتغيير الجوال/البريد للمدير أو صلاحية accounts.manage.</summary>
[ApiController]
[Route("api/v1/admin/users")]
[Authorize(Policy = Policies.AccountSupport)]
public sealed class AdminUsersController(ISender mediator) : ControllerBase
{
    /// <summary>?search=&amp;role=&amp;status=Active|Suspended|Unverified&amp;page=&amp;pageSize=</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? search, [FromQuery] string? role, [FromQuery] string? status,
        [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await mediator.Send(new SearchAdminUsersQuery(search, role, status, page, pageSize), ct));

    [Authorize(Policy = Policies.Admin)]
    [HttpPut("{userId:guid}/suspension")]
    public async Task<IActionResult> Suspend(Guid userId, SuspensionRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new SetUserSuspensionCommand(userId, r.Suspended, r.Reason), ct));

    // ── إجراءات الدعم: سبب إلزامي، تدقيق، وتنبيه لصاحب الحساب ──
    [HttpPost("{userId:guid}/unlock")]
    public async Task<IActionResult> Unlock(Guid userId, AccountActionRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new AccountActionCommand(userId, AccountAction.Unlock, r.Reason, null), ct));

    [HttpPost("{userId:guid}/password-reset")]
    public async Task<IActionResult> SendReset(Guid userId, AccountActionRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new AccountActionCommand(userId, AccountAction.SendReset, r.Reason, null), ct));

    [HttpPost("{userId:guid}/verification")]
    public async Task<IActionResult> SendVerification(Guid userId, AccountActionRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new AccountActionCommand(userId, AccountAction.SendVerification, r.Reason, null), ct));

    [HttpPost("{userId:guid}/sign-out")]
    public async Task<IActionResult> SignOut(Guid userId, AccountActionRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new AccountActionCommand(userId, AccountAction.SignOut, r.Reason, null), ct));

    // ── حساسة: انتحال الهوية يمر عبرها، فتتطلب صلاحية أعلى ──
    [Authorize(Policy = Policies.AccountManage)]
    [HttpPost("{userId:guid}/activation")]
    public async Task<IActionResult> Activate(Guid userId, AccountActionRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new AccountActionCommand(userId, AccountAction.Activate, r.Reason, null), ct));

    [Authorize(Policy = Policies.AccountManage)]
    [HttpPut("{userId:guid}/contact")]
    public async Task<IActionResult> ChangeContact(Guid userId, AccountActionRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new AccountActionCommand(userId, AccountAction.ChangeContact, r.Reason, r.NewIdentifier), ct));
}
