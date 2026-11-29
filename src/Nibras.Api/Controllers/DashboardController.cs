using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nibras.Api.Infrastructure;
using Nibras.Application.Admin;
using Nibras.Application.Analytics;

namespace Nibras.Api.Controllers;

/// <summary>مؤشرات تشغيلية للإدارة (FR-ADM-08). للمدير مع مصادقة ثنائية فقط؛ أرقام تجميعية بلا بيانات شخصية.</summary>
[ApiController]
[Route("api/v1/admin/dashboard")]
[Authorize(Policy = Policies.DashboardView)]
public sealed class DashboardController(ISender mediator) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct) => Ok(await mediator.Send(new GetDashboardQuery(), ct));

    /// <summary>تحليلات فترة (افتراضيًا آخر 30 يومًا بتوقيت الرياض): حجوزات وإيراد ومدرسون نشطون ونسبة إلغاء وأحياء.</summary>
    [HttpGet("analytics")]
    public async Task<IActionResult> Analytics([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        Ok(await mediator.Send(new GetAnalyticsQuery(from, to), ct));

    /// <summary>قمع الاستخدام: من زيارة الموقع إلى الحجز المؤكد، بعدّادات مجهولة (جلسات) ثم أرقام الحجوزات الفعلية.</summary>
    [HttpGet("funnel")]
    public async Task<IActionResult> Funnel([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        Ok(await mediator.Send(new GetFunnelQuery(from, to), ct));
}
