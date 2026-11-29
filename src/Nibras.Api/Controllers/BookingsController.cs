using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Nibras.Api.Infrastructure;
using Nibras.Application.Bookings;
using Nibras.Application.Common;
using Nibras.Domain.Bookings;
using Nibras.Domain.Teachers;

namespace Nibras.Api.Controllers;

// ───────────────────────── العناوين ─────────────────────────

public sealed record SaveAddressRequest(int DistrictId, string? Label, string? Details, bool IsDefault);

[ApiController]
[Route("api/v1/me/addresses")]
[Authorize(Policy = Policies.Customer)]
public sealed class AddressesController(ISender mediator) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await mediator.Send(new ListAddressesQuery(), ct));

    [HttpPost]
    public async Task<IActionResult> Create(SaveAddressRequest r, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await mediator.Send(new SaveAddressCommand(null, r.DistrictId, r.Label, r.Details, r.IsDefault), ct));

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, SaveAddressRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new SaveAddressCommand(id, r.DistrictId, r.Label, r.Details, r.IsDefault), ct));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteAddressCommand(id), ct);
        return NoContent();
    }
}

// ───────────────────────── توفر المدرس ─────────────────────────

public sealed record ReplaceRulesRequest(IReadOnlyList<RuleInput> Rules);
public sealed record AddExceptionRequest(DateOnly Date, TimeOnly? StartLocal, TimeOnly? EndLocal, AvailabilityExceptionType Type, string? Reason);

[ApiController]
[Route("api/v1/teacher")]
[Authorize(Policy = Policies.Teacher)]
public sealed class TeacherAvailabilityController(ISender mediator) : ControllerBase
{
    [HttpGet("packages")]
    public async Task<IActionResult> Packages(CancellationToken ct) => Ok(await mediator.Send(new ListMyPackagesQuery(), ct));

    [HttpPost("packages")]
    public async Task<IActionResult> CreatePackage(SavePackageRequest r, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created,
            await mediator.Send(new SavePackageCommand(null, r.SubjectId, r.StageId, r.Mode, r.Sessions, r.DiscountPercent, r.IsActive), ct));

    [HttpPut("packages/{id:guid}")]
    public async Task<IActionResult> UpdatePackage(Guid id, SavePackageRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new SavePackageCommand(id, r.SubjectId, r.StageId, r.Mode, r.Sessions, r.DiscountPercent, r.IsActive), ct));

    [HttpDelete("packages/{id:guid}")]
    public async Task<IActionResult> DeletePackage(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeletePackageCommand(id), ct);
        return NoContent();
    }

    [HttpGet("availability-rules")]
    public async Task<IActionResult> Rules(CancellationToken ct) => Ok(await mediator.Send(new GetAvailabilityRulesQuery(), ct));

    [HttpPut("availability-rules")]
    public async Task<IActionResult> ReplaceRules(ReplaceRulesRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new ReplaceAvailabilityRulesCommand(r.Rules), ct));

    [HttpGet("availability-exceptions")]
    public async Task<IActionResult> Exceptions(CancellationToken ct) => Ok(await mediator.Send(new ListAvailabilityExceptionsQuery(), ct));

    [HttpPost("availability-exceptions")]
    public async Task<IActionResult> AddException(AddExceptionRequest r, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created,
            await mediator.Send(new AddAvailabilityExceptionCommand(r.Date, r.StartLocal, r.EndLocal, r.Type, r.Reason), ct));

    [HttpDelete("availability-exceptions/{id:guid}")]
    public async Task<IActionResult> DeleteException(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteAvailabilityExceptionCommand(id), ct);
        return NoContent();
    }

    /// <summary>حجوزات المدرس وطلباته. بيانات الطالب: الاسم الأول فقط، والعنوان التفصيلي ضمن قواعد FR-LOC-04.</summary>
    [HttpGet("bookings")]
    public async Task<IActionResult> Bookings([FromQuery] BookingStatus? status, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await mediator.Send(new ListBookingsQuery(true, status, page, pageSize), ct));
}

// ───────────────────────── الحجوزات ─────────────────────────

public sealed record CreateBookingRequest(
    Guid SlotId, int SubjectId, int StageId, LessonMode Mode, Guid? AddressId, Guid? BeneficiaryId, bool GuardianAcknowledged, string? CouponCode = null);

public sealed record CouponPreviewRequest(Guid SlotId, int SubjectId, int StageId, LessonMode Mode, string Code);

public sealed record CreatePackageBookingRequest(
    Guid PackageId, List<Guid> SlotIds, Guid? AddressId, Guid? BeneficiaryId, bool GuardianAcknowledged);

public sealed record SavePackageRequest(int SubjectId, int StageId, LessonMode Mode, int Sessions, int DiscountPercent, bool IsActive);

public sealed record RejectRequest(string? Reason);
public sealed record CancelRequest(string? Reason);
public sealed record StartRequest(string? StartCode);
public sealed record NoShowRequest(string? Note);
public sealed record LessonNoteRequest(string Summary, string? Homework);

[ApiController]
[Route("api/v1/bookings")]
public sealed class BookingsController(ISender mediator) : ControllerBase
{
    /// <summary>طلب حجز. ترويسة Idempotency-Key إلزامية. السعر والعمولة والتوفر تُحسب من الخادم فقط.</summary>
    [HttpPost]
    [Authorize(Policy = Policies.Customer)]
    public async Task<IActionResult> Create(
        CreateBookingRequest r, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            throw AppException.Validation("Idempotency-Key", "ترويسة Idempotency-Key مطلوبة.");

        var result = await mediator.Send(new CreateBookingCommand(
            r.SlotId, r.SubjectId, r.StageId, r.Mode, r.AddressId, r.BeneficiaryId, r.GuardianAcknowledged, idempotencyKey.Trim(),
            CouponCode: r.CouponCode), ct);

        return StatusCode(result.Replayed ? StatusCodes.Status200OK : StatusCodes.Status201Created, result.Booking);
    }

    /// <summary>معاينة خصم كوبون على حصة قبل الحجز. السعر والخصم من الخادم؛ لا يُنشئ شيئًا ولا يستهلك الكوبون.</summary>
    [HttpPost("coupon-preview")]
    [Authorize(Policy = Policies.Customer)]
    [EnableRateLimiting("search")]
    public async Task<IActionResult> CouponPreview(CouponPreviewRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new Nibras.Application.Coupons.CouponPreviewQuery(r.SlotId, r.SubjectId, r.StageId, r.Mode, r.Code), ct));

    /// <summary>شراء باقة: حجز كل حصصها دفعة واحدة بسعر مخفّض. Idempotency-Key إلزامية. كل حصة تمر بالقبول والدفع كحجز عادي.</summary>
    [HttpPost("package")]
    [Authorize(Policy = Policies.Customer)]
    public async Task<IActionResult> CreatePackage(
        CreatePackageBookingRequest r, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            throw AppException.Validation("Idempotency-Key", "ترويسة Idempotency-Key مطلوبة.");

        var result = await mediator.Send(new CreatePackageBookingCommand(
            r.PackageId, r.SlotIds ?? [], r.AddressId, r.BeneficiaryId, r.GuardianAcknowledged, idempotencyKey.Trim()), ct);

        return StatusCode(result.Replayed ? StatusCodes.Status200OK : StatusCodes.Status201Created, result);
    }

    [HttpGet("me")]
    [Authorize(Policy = Policies.Customer)]
    public async Task<IActionResult> Mine([FromQuery] BookingStatus? status, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await mediator.Send(new ListBookingsQuery(false, status, page, pageSize), ct));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) => Ok(await mediator.Send(new GetBookingQuery(id), ct));

    [HttpPost("{id:guid}/accept")]
    [Authorize(Policy = Policies.Teacher)]
    public async Task<IActionResult> Accept(Guid id, CancellationToken ct) => Ok(await mediator.Send(new AcceptBookingCommand(id), ct));

    [HttpPost("{id:guid}/reject")]
    [Authorize(Policy = Policies.Teacher)]
    public async Task<IActionResult> Reject(Guid id, RejectRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new RejectBookingCommand(id, r.Reason), ct));

    /// <summary>ملف تقويم (.ics) لحصة مؤكدة، لطرفي الحجز فقط.</summary>
    [HttpGet("{id:guid}/calendar.ics")]
    public async Task<IActionResult> Calendar(Guid id, CancellationToken ct)
    {
        var f = await mediator.Send(new BookingCalendarQuery(id), ct);
        return File(f.Content, "text/calendar; charset=utf-8", f.FileName);
    }

    /// <summary>إيصال دفع لحجز مدفوع، للدافع فقط (ليس فاتورة ضريبية).</summary>
    [HttpGet("{id:guid}/receipt")]
    public async Task<IActionResult> Receipt(Guid id, CancellationToken ct) =>
        Ok(await mediator.Send(new Nibras.Application.Payments.BookingReceiptQuery(id), ct));

    /// <summary>ملخص الحصة والواجب: يقرؤه طرفا الحجز (204 إن لم يُكتب بعد) ويكتبه المدرس بعد اكتمال الحصة.</summary>
    [HttpGet("{id:guid}/lesson-note")]
    public async Task<IActionResult> GetLessonNote(Guid id, CancellationToken ct)
    {
        var n = await mediator.Send(new LessonNoteQuery(id), ct);
        return n is null ? NoContent() : Ok(n);
    }

    [HttpPut("{id:guid}/lesson-note")]
    public async Task<IActionResult> SaveLessonNote(Guid id, [FromBody] LessonNoteRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new SaveLessonNoteCommand(id, r.Summary, r.Homework), ct));

    [HttpGet("{id:guid}/cancellation-preview")]
    public async Task<IActionResult> CancellationPreview(Guid id, CancellationToken ct) =>
        Ok(await mediator.Send(new CancellationPreviewQuery(id), ct));

    /// <summary>طرفا الحجز فقط؛ نتيجة الاسترداد تطابق المعاينة.</summary>
    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancelRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new CancelBookingCommand(id, r.Reason), ct));

    /// <summary>FR-ONL: رابط اجتماع الحصة الأونلاين للطرفين داخل النافذة المسموحة، ويسجّل أول دخول لكل طرف.</summary>
    [HttpPost("{id:guid}/meeting/join")]
    [Authorize(Policy = Policies.Participant)]
    public async Task<IActionResult> JoinMeeting(Guid id, CancellationToken ct) => Ok(await mediator.Send(new JoinMeetingCommand(id), ct));

    /// <summary>FR-LSN-06: إبلاغ عن عدم حضور الطرف الآخر بعد انتظار 15 دقيقة. المبلّغ طالب/ولي أمر (غياب المدرس) أو مدرس (غياب الطالب).</summary>
    [HttpPost("{id:guid}/no-show")]
    [Authorize(Policy = Policies.Participant)]
    public async Task<IActionResult> NoShow(Guid id, NoShowRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new ReportNoShowCommand(id, r.Note), ct));

    [HttpPost("{id:guid}/start")]
    [Authorize(Policy = Policies.Teacher)]
    public async Task<IActionResult> Start(Guid id, StartRequest r, CancellationToken ct) =>
        Ok(await mediator.Send(new StartBookingCommand(id, r.StartCode), ct));

    [HttpPost("{id:guid}/complete")]
    [Authorize(Policy = Policies.Teacher)]
    public async Task<IActionResult> Complete(Guid id, CancellationToken ct) => Ok(await mediator.Send(new CompleteBookingCommand(id), ct));

    [HttpPost("{id:guid}/confirm-completion")]
    [Authorize(Policy = Policies.Customer)]
    public async Task<IActionResult> ConfirmCompletion(Guid id, CancellationToken ct) =>
        Ok(await mediator.Send(new ConfirmCompletionCommand(id), ct));
}
