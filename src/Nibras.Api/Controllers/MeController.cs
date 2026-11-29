using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nibras.Api.Infrastructure;
using Nibras.Application.Auth;
using Nibras.Application.Common;
using Nibras.Application.Me;
using Nibras.Domain.Identity;

namespace Nibras.Api.Controllers;

public sealed record UpdateProfileRequest(string FullName, string DisplayName, string Locale, int? CityId, Gender? Gender = null, DateOnly? DateOfBirth = null);

public sealed record CreateDependentRequest(
    string FullName, Gender Gender, DateOnly DateOfBirth, GuardianRelationship Relationship, string GuardianDataConsentVersion);

public sealed record AvatarVisibilityRequest(bool ShowInReviews);

public sealed record ContactRequest(string Identifier);
public sealed record ContactCodeRequest(string Code);

public sealed class AvatarForm { public IFormFile? File { get; set; } }

public sealed record AcceptConsentRequest(ConsentDocumentType DocumentType, string Version);

/// <summary>كل النقاط هنا تتطلب مصادقة (سياسة افتراضية)، وملكية البيانات تُتحقق في الطبقة التطبيقية من هوية الرمز.</summary>
[ApiController]
[Route("api/v1/me")]
public sealed class MeController(ISender mediator) : ControllerBase
{
    [HttpGet("profile")]
    public async Task<IActionResult> GetProfile(CancellationToken ct) =>
        Ok(await mediator.Send(new GetProfileQuery(), ct));

    [HttpPut("profile")]
    public async Task<IActionResult> UpdateProfile(UpdateProfileRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new UpdateProfileCommand(r.FullName, r.DisplayName, r.Locale, r.CityId, r.Gender, r.DateOfBirth), ct));

    /// <summary>إضافة أو تعديل وسيلة التواصل الثانوية (جوال لمن سجّل ببريد، وبريد لمن سجّل بجوال) وإرسال رمز التحقق.</summary>
    [HttpPut("contact")]
    public async Task<IActionResult> SetContact(ContactRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new SetSecondaryContactCommand(r.Identifier), ct));

    [HttpPost("contact/verify")]
    public async Task<IActionResult> VerifyContact(ContactCodeRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new VerifySecondaryContactCommand(r.Code), ct));

    [HttpDelete("contact")]
    public async Task<IActionResult> RemoveContact(CancellationToken ct) =>
        Ok(await mediator.Send(new RemoveSecondaryContactCommand(), ct));

    /// <summary>رفع صورة الملف الشخصي (JPG/PNG حتى 2MB). تستبدل الصورة السابقة.</summary>
    [HttpPut("avatar")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(3 * 1024 * 1024)]
    public async Task<IActionResult> UploadAvatar([FromForm] AvatarForm form, CancellationToken ct)
    {
        if (form.File is null || form.File.Length == 0) throw AppException.Validation("file", "الصورة مطلوبة.");
        if (form.File.Length > AvatarRules.MaxBytes) throw AppException.Validation("file", "حجم الصورة يتجاوز 2MB.");
        await using var ms = new MemoryStream((int)form.File.Length);
        await form.File.CopyToAsync(ms, ct);
        return Ok(await mediator.Send(new UploadAvatarCommand(ms.ToArray()), ct));
    }

    /// <summary>إظهار/إخفاء صورتي بجانب تقييماتي العلنية.</summary>
    [HttpPut("avatar/visibility")]
    public async Task<IActionResult> AvatarVisibility(AvatarVisibilityRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new SetAvatarInReviewsCommand(r.ShowInReviews), ct));

    [HttpDelete("avatar")]
    public async Task<IActionResult> DeleteAvatar(CancellationToken ct) => Ok(await mediator.Send(new DeleteAvatarCommand(), ct));

    [HttpGet("avatar")]
    public async Task<IActionResult> GetAvatar(CancellationToken ct)
    {
        var f = await mediator.Send(new GetMyAvatarQuery(), ct);
        Response.Headers["Cache-Control"] = "private, no-cache";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(f.Content, f.ContentType);
    }

    [HttpGet("dependents")]
    [Authorize(Policy = Policies.Parent)]
    public async Task<IActionResult> ListDependents(CancellationToken ct) =>
        Ok(await mediator.Send(new ListDependentsQuery(), ct));

    /// <summary>لوحة ولي الأمر: الأبناء وحصصهم القادمة وتقارير المدرسين.</summary>
    [HttpGet("guardian/dashboard")]
    [Authorize(Policy = Policies.Parent)]
    public async Task<IActionResult> GuardianDashboard(CancellationToken ct) =>
        Ok(await mediator.Send(new GuardianDashboardQuery(), ct));

    [HttpPost("dependents")]
    [Authorize(Policy = Policies.Parent)]
    public async Task<IActionResult> CreateDependent(CreateDependentRequest r, CancellationToken ct)
    {
        var dto = await mediator.Send(new CreateDependentCommand(
            r.FullName, r.Gender, r.DateOfBirth, r.Relationship, r.GuardianDataConsentVersion), ct);
        return StatusCode(StatusCodes.Status201Created, dto);
    }

    [HttpGet("sessions")]
    public async Task<IActionResult> ListSessions(CancellationToken ct) =>
        Ok(await mediator.Send(new ListSessionsQuery(), ct));

    [HttpDelete("sessions/{familyId:guid}")]
    public async Task<IActionResult> RevokeSession(Guid familyId, CancellationToken ct)
    {
        await mediator.Send(new RevokeSessionCommand(familyId), ct);
        return NoContent();
    }

    [HttpGet("consents/required")]
    public async Task<IActionResult> RequiredConsents(CancellationToken ct) =>
        Ok(await mediator.Send(new GetRequiredConsentsQuery(), ct));

    [HttpPost("consents")]
    public async Task<IActionResult> AcceptConsent(AcceptConsentRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new AcceptConsentCommand(r.DocumentType, r.Version), ct));
}
