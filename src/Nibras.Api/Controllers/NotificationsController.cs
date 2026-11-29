using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nibras.Application.Notifications;

namespace Nibras.Api.Controllers;

/// <summary>إشعاراتي داخل التطبيق. لكل مستخدم إشعاراته فقط؛ إشعار غيره 404.</summary>
[ApiController]
[Route("api/v1/me/notifications")]
[Authorize]
public sealed class NotificationsController(ISender mediator) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool? unreadOnly, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await mediator.Send(new ListNotificationsQuery(unreadOnly, page, pageSize), ct));

    [HttpPost("{id:guid}/read")]
    public async Task<IActionResult> MarkRead(Guid id, CancellationToken ct) =>
        Ok(await mediator.Send(new MarkNotificationReadCommand(id), ct));

    [HttpPost("read-all")]
    public async Task<IActionResult> MarkAllRead(CancellationToken ct) =>
        Ok(await mediator.Send(new MarkAllNotificationsReadCommand(), ct));
}

/// <summary>تفضيلات الإشعار (FR-NTF-03): بريد وSMS لكل فئة. الداخلي دائمًا مفعّل، والنظامي/الأمني لا يُعطَّل.</summary>
public sealed record UpdatePreferencesRequest(IReadOnlyList<NotificationPreferenceInput> Items);

[ApiController]
[Route("api/v1/me/notification-preferences")]
[Authorize]
public sealed class NotificationPreferencesController(ISender mediator) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct) => Ok(await mediator.Send(new GetNotificationPreferencesQuery(), ct));

    [HttpPut]
    public async Task<IActionResult> Put(UpdatePreferencesRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new UpdateNotificationPreferencesCommand(r.Items ?? []), ct));
}

/// <summary>حالة صندوق الإشعارات الصادرة للتشغيل: أعداد الحالات وعمر أقدم معلّق (Dead يحتاج مراجعة). للمدير مع MFA.</summary>
[ApiController]
[Route("api/v1/admin/notifications/outbox")]
[Authorize(Policy = Nibras.Api.Infrastructure.Policies.Admin)]
public sealed class AdminOutboxController(ISender mediator) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Status(CancellationToken ct) => Ok(await mediator.Send(new GetOutboxStatusQuery(), ct));
}
