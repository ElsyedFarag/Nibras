using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nibras.Api.Infrastructure;
using Nibras.Application.Reviews;
using Nibras.Domain.Reviews;

namespace Nibras.Api.Controllers;

public sealed record CreateReviewRequest(int Rating, string? Comment);
public sealed record ReplyReviewRequest(string Text);
public sealed record ReportReviewRequest(string Reason);
public sealed record ResolveReviewReportRequest(ReviewReportStatus Decision, string Note);
public sealed record RestoreReviewRequest(string Reason);

/// <summary>تقييمات المدرس للعامة: الظاهرة فقط، بلا هوية كاملة للمُقيِّم (FR-SRCH-05، FR-REV-01).</summary>
[ApiController]
[Route("api/v1/teachers/{teacherId:guid}/reviews")]
[AllowAnonymous]
public sealed class TeacherReviewsController(ISender mediator) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(Guid teacherId, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await mediator.Send(new GetTeacherReviewsQuery(teacherId, page, pageSize), ct));
}

/// <summary>صورة كاتب تقييم ظاهر (عامة). 404 إن لم توجد أو لم يعد التقييم ظاهرًا.</summary>
[ApiController]
[AllowAnonymous]
public sealed class ReviewAvatarController(ISender mediator) : ControllerBase
{
    [HttpGet("api/v1/reviews/{id:guid}/author-avatar")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var f = await mediator.Send(new Nibras.Application.Me.GetReviewAuthorAvatarQuery(id), ct);
        Response.Headers["Cache-Control"] = "public, max-age=300";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(f.Content, f.ContentType);
    }
}

[ApiController]
public sealed class ReviewsController(ISender mediator) : ControllerBase
{
    /// <summary>تقييم حجز مكتمل (طالب/ولي أمر صاحب الحجز) خلال 14 يومًا. تقييم واحد لكل حجز.</summary>
    [HttpPost("api/v1/bookings/{bookingId:guid}/reviews")]
    [Authorize(Policy = Policies.Customer)]
    public async Task<IActionResult> Create(Guid bookingId, CreateReviewRequest r, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await mediator.Send(new CreateReviewCommand(bookingId, r.Rating, r.Comment), ct));

    /// <summary>رد المدرس الوحيد على تقييم عنه.</summary>
    [HttpPost("api/v1/reviews/{id:guid}/reply")]
    [Authorize(Policy = Policies.Teacher)]
    public async Task<IActionResult> Reply(Guid id, ReplyReviewRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new ReplyToReviewCommand(id, r.Text), ct));

    /// <summary>إبلاغ المدرس المُقيَّم عن تقييم مخالف (الإبلاغ للمدرس صاحب التقييم فقط).</summary>
    [HttpPost("api/v1/reviews/{id:guid}/report")]
    [Authorize(Policy = Policies.Teacher)]
    public async Task<IActionResult> Report(Guid id, ReportReviewRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new ReportReviewCommand(id, r.Reason), ct));
}

/// <summary>مراجعة الدعم لبلاغات التقييمات: الإخفاء بدل الحذف، والقرار وسببه في السجل.</summary>
[ApiController]
[Route("api/v1/admin")]
[Authorize(Policy = Policies.Support)]
public sealed class AdminReviewsController(ISender mediator) : ControllerBase
{
    [HttpGet("review-reports")]
    public async Task<IActionResult> List([FromQuery] ReviewReportStatus? status, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await mediator.Send(new ListReviewReportsQuery(status, page, pageSize), ct));

    [HttpPost("review-reports/{id:guid}/resolve")]
    public async Task<IActionResult> Resolve(Guid id, ResolveReviewReportRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new ResolveReviewReportCommand(id, r.Decision, r.Note), ct));

    [HttpPost("reviews/{id:guid}/restore")]
    public async Task<IActionResult> Restore(Guid id, RestoreReviewRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new RestoreReviewCommand(id, r.Reason), ct));
}
