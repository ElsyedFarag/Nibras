using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Nibras.Api.Infrastructure;
using Nibras.Application.Common;
using Nibras.Application.Teachers;
using Nibras.Domain.Teachers;

namespace Nibras.Api.Controllers;

// ───────────────────────── عام: البحث والملف العام ─────────────────────────

[ApiController]
[Route("api/v1/teachers")]
[AllowAnonymous]
[EnableRateLimiting("search")]
public sealed class TeachersController(ISender mediator) : ControllerBase
{
    /// <summary>بحث وتصفية المدرسين المعتمدين المنشورين فقط. الفرز: Relevance (الافتراضي) | PriceAsc | PriceDesc | RatingDesc.</summary>
    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] SearchTeachersQuery query, CancellationToken ct) =>
        Ok(await mediator.Send(query, ct));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) =>
        Ok(await mediator.Send(new GetTeacherPublicQuery(id), ct));

    /// <summary>باقات المدرس الفعّالة (حزم حصص بخصم). مدرس غير منشور = 404.</summary>
    [HttpGet("{id:guid}/packages")]
    public async Task<IActionResult> Packages(Guid id, CancellationToken ct) =>
        Ok(await mediator.Send(new Nibras.Application.Bookings.ListTeacherPackagesQuery(id), ct));

    /// <summary>صورة المدرس المنشور (عامة). 404 إن لم توجد أو لم يكن منشورًا.</summary>
    [HttpGet("{id:guid}/avatar")]
    public async Task<IActionResult> Avatar(Guid id, CancellationToken ct)
    {
        var f = await mediator.Send(new Nibras.Application.Me.GetTeacherAvatarQuery(id), ct);
        Response.Headers["Cache-Control"] = "public, max-age=300";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(f.Content, f.ContentType);
    }

    /// <summary>الفترات المتاحة (بتوقيت الرياض وUTC) حسب النمط والحي. حي خارج الخدمة = 422 OUT_OF_SERVICE_AREA.</summary>
    [HttpGet("{id:guid}/availability")]
    public async Task<IActionResult> Availability(
        Guid id, [FromQuery] LessonMode? mode, [FromQuery] int? districtId, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        CancellationToken ct) =>
        Ok(await mediator.Send(new Nibras.Application.Bookings.GetTeacherAvailabilityQuery(id, mode, districtId, from, to), ct));
}

// ───────────────────────── المدرس: ملفه ─────────────────────────

public sealed record UpsertTeacherProfileRequest(
    string DisplayName, string LegalName, string Bio, string? Experience, string Qualification,
    IReadOnlyList<string> Languages, LessonMode LessonModes);

public sealed record ReplaceOffersRequest(IReadOnlyList<OfferInput> Offers);
public sealed record ReplaceServiceAreasRequest(IReadOnlyList<ServiceAreaInput> Areas);

public sealed class UploadDocumentForm
{
    public TeacherDocumentType DocumentType { get; set; }
    public IFormFile? File { get; set; }
}

[ApiController]
[Route("api/v1/teacher")]
[Authorize(Policy = Policies.Teacher)]
public sealed class TeacherSelfController(ISender mediator, IOptions<TeacherRules> rules) : ControllerBase
{
    /// <summary>مؤشر التزامي (إلغاءات، عدم رد، إكمال) وأثره في ترتيب البحث.</summary>
    [HttpGet("quality")]
    public async Task<IActionResult> Quality(CancellationToken ct) => Ok(await mediator.Send(new GetMyTeacherQualityQuery(), ct));

    [HttpGet("profile")]
    public async Task<IActionResult> Get(CancellationToken ct) => Ok(await mediator.Send(new GetMyTeacherProfileQuery(), ct));

    [HttpPut("profile")]
    public async Task<IActionResult> Put(UpsertTeacherProfileRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new UpsertTeacherProfileCommand(
            r.DisplayName, r.LegalName, r.Bio, r.Experience ?? "", r.Qualification, r.Languages, r.LessonModes), ct));

    /// <summary>إرسال الملف للمراجعة (Draft/Rejected → PendingReview) بعد اكتمال الشروط.</summary>
    [HttpPost("profile/submit")]
    public async Task<IActionResult> Submit(CancellationToken ct) => Ok(await mediator.Send(new SubmitTeacherProfileCommand(), ct));

    /// <summary>تفعيل ظهور الملف في البحث؛ يتطلب الاعتماد (FR-TCH-01).</summary>
    [HttpPost("profile/publish")]
    public async Task<IActionResult> Publish(CancellationToken ct) => Ok(await mediator.Send(new SetPublishedCommand(true), ct));

    [HttpPost("profile/unpublish")]
    public async Task<IActionResult> Unpublish(CancellationToken ct) => Ok(await mediator.Send(new SetPublishedCommand(false), ct));

    [HttpPut("subjects")]
    public async Task<IActionResult> Subjects(ReplaceOffersRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new ReplaceOffersCommand(r.Offers), ct));

    [HttpPut("service-areas")]
    public async Task<IActionResult> ServiceAreas(ReplaceServiceAreasRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new ReplaceServiceAreasCommand(r.Areas), ct));

    [HttpGet("documents")]
    public async Task<IActionResult> Documents(CancellationToken ct) => Ok(await mediator.Send(new ListMyDocumentsQuery(), ct));

    /// <summary>رفع مستند تحقق (PDF/JPG/PNG حتى 5MB) إلى التخزين الخاص.</summary>
    [HttpPost("documents")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(6 * 1024 * 1024)]
    public async Task<IActionResult> Upload([FromForm] UploadDocumentForm form, CancellationToken ct)
    {
        if (form.File is null || form.File.Length == 0)
            throw AppException.Validation("file", "الملف مطلوب.");
        if (form.File.Length > rules.Value.MaxDocumentBytes)
            throw AppException.Validation("file", $"حجم الملف يتجاوز {rules.Value.MaxDocumentBytes / (1024 * 1024)}MB.");

        await using var ms = new MemoryStream((int)form.File.Length);
        await form.File.CopyToAsync(ms, ct);

        var dto = await mediator.Send(new UploadTeacherDocumentCommand(form.DocumentType, ms.ToArray()), ct);
        return StatusCode(StatusCodes.Status201Created, dto);
    }
}

// ───────────────────────── المراجع ─────────────────────────

public sealed record TeacherDecisionRequest(TeacherDecision Decision, string? Reason);

[ApiController]
[Route("api/v1/admin")]
[Authorize(Policy = Policies.TeacherReview)]
public sealed class AdminTeachersController(ISender mediator) : ControllerBase
{
    [HttpGet("teachers/pending")]
    public async Task<IActionResult> Pending([FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await mediator.Send(new ListPendingTeachersQuery(page, pageSize), ct));

    [HttpGet("teachers/{id:guid}")]
    public async Task<IActionResult> Detail(Guid id, CancellationToken ct) =>
        Ok(await mediator.Send(new GetTeacherForReviewQuery(id), ct));

    [HttpPost("teachers/{id:guid}/decision")]
    public async Task<IActionResult> Decide(Guid id, TeacherDecisionRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new TeacherDecisionCommand(id, r.Decision, r.Reason), ct));

    /// <summary>رابط مؤقت موقّع لعرض مستند (يُسجَّل الإصدار والتنزيل في AuditLogs).</summary>
    [HttpGet("documents/{id:guid}/download-url")]
    public async Task<IActionResult> DownloadUrl(Guid id, CancellationToken ct) =>
        Ok(await mediator.Send(new IssueDocumentUrlCommand(id), ct));
}

// ───────────────────────── تنزيل بالرابط الموقّع ─────────────────────────

/// <summary>
/// الرابط نفسه هو الصلاحية (HMAC + انتهاء قصير) فلا يتطلب Bearer ليُفتح من المتصفح.
/// أي خلل في التوقيع أو الانتهاء يعيد 404 موحّدًا.
/// </summary>
[ApiController]
[Route("api/v1/files")]
[AllowAnonymous]
public sealed class FilesController(ISender mediator) : ControllerBase
{
    [HttpGet("documents/{token}")]
    public async Task<IActionResult> Document(string token, CancellationToken ct)
    {
        var file = await mediator.Send(new DownloadDocumentQuery(token), ct);
        var ext = file.ContentType switch { "application/pdf" => ".pdf", "image/png" => ".png", _ => ".jpg" };
        return File(file.Content, file.ContentType, "document" + ext);
    }
}
