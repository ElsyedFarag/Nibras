using System.Globalization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Bookings;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Bookings;

public sealed record RescheduleRequestDto(
    Guid Id, Guid BookingId, RescheduleStatus Status, string RequestedByRole, bool RequestedByMe, bool CanRespond,
    DateTime OriginalStartUtc, DateTime OriginalStartLocal,
    DateTime ProposedStartUtc, DateTime ProposedEndUtc, DateTime ProposedStartLocal, DateTime ProposedEndLocal,
    string? Reason, string? ResponseReason, DateTime ExpiresAtUtc, DateTime CreatedAtUtc, DateTime? RespondedAtUtc);

internal static class RescheduleGuard
{
    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);

    public static RescheduleRequestDto ToDto(RescheduleRequest r, Booking b, Guid viewerId) => new(
        r.Id, r.BookingId, r.Status, r.RequestedBy == b.TeacherId ? "Teacher" : "Student",
        r.RequestedBy == viewerId, r.Status == RescheduleStatus.Pending && r.RequestedBy != viewerId,
        Utc(r.OriginalStartUtc), Riyadh.ToLocal(r.OriginalStartUtc),
        Utc(r.ProposedStartUtc), Utc(r.ProposedEndUtc), Riyadh.ToLocal(r.ProposedStartUtc), Riyadh.ToLocal(r.ProposedEndUtc),
        r.Reason, r.ResponseReason, Utc(r.ExpiresAtUtc), Utc(r.CreatedAtUtc), r.RespondedAtUtc is DateTime d ? Utc(d) : null);

    public static AppException NotAllowed(string message) => AppException.Of(422, ErrorCodes.RescheduleNotAllowed, message);

    public static async Task<(Booking Booking, RescheduleRequest Request)> LoadPendingAsync(
        IAppDbContext db, Guid bookingId, Guid requestId, Guid userId, CancellationToken ct)
    {
        var b = await BookingGuard.LoadForParticipantAsync(db, bookingId, userId, ct);
        var r = await db.RescheduleRequests.FirstOrDefaultAsync(x => x.Id == requestId && x.BookingId == b.Id, ct)
                ?? throw AppException.NotFound();
        if (r.Status != RescheduleStatus.Pending)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "الطلب مُغلق مسبقًا.");
        return (b, r);
    }

    /// <summary>يُنهي الطلب ويحرر الفترة المقترحة (تعود Open).</summary>
    public static async Task CloseAsync(
        IAppDbContext db, RescheduleRequest r, RescheduleStatus status, Guid? by, string? reason, DateTime now, CancellationToken ct)
    {
        r.Status = status;
        r.RespondedBy = by;
        r.RespondedAtUtc = now;
        r.ResponseReason = reason;
        await BookingGuard.ReleaseSlotAsync(db, r.ProposedSlotId, ct);
    }

    /// <summary>عند إلغاء الحجز: تُلغى الطلبات المعلقة وتُحرَّر فتراتها المقترحة حتى لا تبقى محجوزة.</summary>
    public static async Task CancelPendingAsync(IAppDbContext db, Guid bookingId, DateTime now, CancellationToken ct)
    {
        var pending = await db.RescheduleRequests
            .Where(r => r.BookingId == bookingId && r.Status == RescheduleStatus.Pending).ToListAsync(ct);
        foreach (var r in pending)
            await CloseAsync(db, r, RescheduleStatus.Cancelled, null, "booking_cancelled", now, ct);
    }

    public static string Describe(DateTime startUtc) =>
        Riyadh.ToLocal(startUtc).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}

// ───────────────────────── الطلب ─────────────────────────

public sealed record CreateRescheduleRequestCommand(Guid BookingId, Guid ProposedSlotId, string? Reason) : IRequest<RescheduleRequestDto>;

public sealed class CreateRescheduleRequestValidator : AbstractValidator<CreateRescheduleRequestCommand>
{
    public CreateRescheduleRequestValidator()
    {
        RuleFor(x => x.ProposedSlotId).NotEmpty();
        RuleFor(x => x.Reason).MaximumLength(300);
    }
}

internal sealed class CreateRescheduleRequestHandler(
    IAppDbContext db, ICurrentUser current, IOptions<BookingOptions> options, IAuditLogger audit,
    INotificationService notifications, TimeProvider clock) : IRequestHandler<CreateRescheduleRequestCommand, RescheduleRequestDto>
{
    public async Task<RescheduleRequestDto> Handle(CreateRescheduleRequestCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var o = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var b = await BookingGuard.LoadForParticipantAsync(db, c.BookingId, userId, ct);

        if (b.Status != BookingStatus.Confirmed)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "إعادة الجدولة متاحة للحجز المؤكد فقط.");

        if (b.StartUtc < now.AddHours(o.RescheduleMinHours))
            throw RescheduleGuard.NotAllowed($"لا يمكن طلب إعادة الجدولة قبل أقل من {o.RescheduleMinHours} ساعة من موعد الحصة.");
        if (b.RescheduleCount >= o.MaxReschedules)
            throw RescheduleGuard.NotAllowed("استُنفد عدد مرات إعادة الجدولة المسموح بها لهذا الحجز.");
        if (await db.RescheduleRequests.CountAsync(r => r.BookingId == b.Id, ct) >= o.MaxRescheduleRequests)
            throw RescheduleGuard.NotAllowed("تجاوزت الحد الأقصى لطلبات إعادة الجدولة لهذا الحجز.");
        if (await db.RescheduleRequests.AnyAsync(r => r.BookingId == b.Id && r.Status == RescheduleStatus.Pending, ct))
            throw AppException.Of(409, ErrorCodes.DuplicateRequest, "يوجد طلب إعادة جدولة معلّق لهذا الحجز.");

        // الحصة المنزلية: حي الحجز يجب أن يبقى ضمن مناطق خدمة المدرس الفعالة (قد يكون أُوقف بعد الحجز)
        if (b.Mode == LessonMode.Home && b.AddressId is Guid addressId)
        {
            var districtId = await db.StudentAddresses.AsNoTracking().Where(a => a.Id == addressId)
                .Select(a => (int?)a.DistrictId).FirstOrDefaultAsync(ct);
            if (districtId is int did &&
                !await db.TeacherServiceAreas.AnyAsync(a => a.TeacherId == b.TeacherId && a.DistrictId == did && a.IsActive, ct))
                throw AppException.Of(422, ErrorCodes.OutOfServiceArea,
                    "لم يعد المدرس يخدم حيّ الحصة، فلا يمكن إعادة جدولتها. يمكنك إلغاء الحجز أو التواصل مع الدعم.");
        }

        var slot = await db.AvailabilitySlots.FirstOrDefaultAsync(s => s.Id == c.ProposedSlotId, ct);
        if (slot is null || slot.TeacherId != b.TeacherId || slot.Id == b.SlotId || slot.Status != SlotStatus.Open
            || slot.StartUtc < now.AddHours(o.MinLeadHours) || (slot.Mode & b.Mode) == 0)
            throw AppException.Of(409, ErrorCodes.SlotUnavailable, "الموعد المقترح لم يعد متاحًا.", "proposedSlotId");

        if (slot.EndUtc - slot.StartUtc != b.EndUtc - b.StartUtc)
            throw AppException.Validation("proposedSlotId", "مدة الفترة المقترحة لا تطابق مدة الحصة.");

        // الفترة المقترحة تُحجز طوال انتظار الرد؛ الموعد القديم يبقى محجوزًا للحجز حتى الموافقة (FR-BKG-11)
        slot.Status = SlotStatus.Held;
        slot.Version++;

        var request = new RescheduleRequest
        {
            BookingId = b.Id, ProposedSlotId = slot.Id, RequestedBy = userId,
            OriginalStartUtc = b.StartUtc, ProposedStartUtc = slot.StartUtc, ProposedEndUtc = slot.EndUtc,
            Reason = c.Reason?.Trim(), CreatedAtUtc = now,
            ExpiresAtUtc = new[] { now.AddHours(o.RescheduleResponseHours), b.StartUtc.AddHours(-1) }.Min()
        };
        db.RescheduleRequests.Add(request);

        var other = userId == b.TeacherId ? b.StudentId : b.TeacherId;
        notifications.Add(other, "booking.reschedule_requested", "طلب إعادة جدولة حصة",
            $"طُلب نقل الحصة من {RescheduleGuard.Describe(b.StartUtc)} إلى {RescheduleGuard.Describe(slot.StartUtc)} (بالتوقيت المحلي). يلزم ردّك.", b.Id);
        audit.Log("booking.reschedule_requested", nameof(Booking), b.Id.ToString(),
            after: new { RequestId = request.Id, request.ProposedStartUtc }, actorId: userId);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is DbUpdateConcurrencyException or DbUpdateException)
        {
            throw AppException.Of(409, ErrorCodes.SlotUnavailable, "الموعد المقترح لم يعد متاحًا.", "proposedSlotId");
        }
        await notifications.FlushOutboundAsync(ct);

        return RescheduleGuard.ToDto(request, b, userId);
    }
}

// ───────────────────────── الموافقة والرفض والسحب ─────────────────────────

public sealed record ApproveRescheduleCommand(Guid BookingId, Guid RequestId) : IRequest<RescheduleRequestDto>;

internal sealed class ApproveRescheduleHandler(
    IAppDbContext db, ICurrentUser current, IAuditLogger audit, INotificationService notifications, TimeProvider clock)
    : IRequestHandler<ApproveRescheduleCommand, RescheduleRequestDto>
{
    public async Task<RescheduleRequestDto> Handle(ApproveRescheduleCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var (b, r) = await RescheduleGuard.LoadPendingAsync(db, c.BookingId, c.RequestId, userId, ct);

        if (r.RequestedBy == userId)
            throw AppException.Of(403, ErrorCodes.Forbidden, "لا يمكنك الموافقة على طلبك. الموافقة من الطرف الآخر.");
        if (r.ExpiresAtUtc <= now)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "انتهت مهلة الرد على الطلب.");
        if (b.Status != BookingStatus.Confirmed || b.StartUtc <= now)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "لم يعد الحجز قابلًا لإعادة الجدولة.");

        var newSlot = await db.AvailabilitySlots.FirstOrDefaultAsync(s => s.Id == r.ProposedSlotId, ct)
                      ?? throw AppException.Of(409, ErrorCodes.SlotUnavailable, "الموعد المقترح لم يعد متاحًا.");

        var oldSlotId = b.SlotId;
        var oldStart = b.StartUtc;

        b.SlotId = newSlot.Id;
        b.StartUtc = newSlot.StartUtc;
        b.EndUtc = newSlot.EndUtc;
        b.RescheduleCount++;
        b.UpdatedAtUtc = now;

        newSlot.Status = SlotStatus.Booked;
        newSlot.Version++;
        await BookingGuard.ReleaseSlotAsync(db, oldSlotId, ct);

        r.Status = RescheduleStatus.Approved;
        r.RespondedBy = userId;
        r.RespondedAtUtc = now;

        notifications.Add(r.RequestedBy, "booking.reschedule_approved", "تمت الموافقة على إعادة الجدولة",
            $"أصبح موعد الحصة {RescheduleGuard.Describe(b.StartUtc)} (بالتوقيت المحلي).", b.Id);
        audit.Log("booking.rescheduled", nameof(Booking), b.Id.ToString(),
            before: new { StartUtc = oldStart }, after: new { b.StartUtc, RequestId = r.Id }, actorId: userId);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is DbUpdateConcurrencyException or DbUpdateException)
        {
            throw AppException.Of(409, ErrorCodes.SlotUnavailable, "تعذّر تطبيق الموعد الجديد، حاول مرة أخرى.");
        }
        await notifications.FlushOutboundAsync(ct);

        return RescheduleGuard.ToDto(r, b, userId);
    }
}

public sealed record RejectRescheduleCommand(Guid BookingId, Guid RequestId, string? Reason) : IRequest<RescheduleRequestDto>;

public sealed class RejectRescheduleValidator : AbstractValidator<RejectRescheduleCommand>
{
    public RejectRescheduleValidator() => RuleFor(x => x.Reason).MaximumLength(300);
}

internal sealed class RejectRescheduleHandler(
    IAppDbContext db, ICurrentUser current, IAuditLogger audit, INotificationService notifications, TimeProvider clock)
    : IRequestHandler<RejectRescheduleCommand, RescheduleRequestDto>
{
    public async Task<RescheduleRequestDto> Handle(RejectRescheduleCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var (b, r) = await RescheduleGuard.LoadPendingAsync(db, c.BookingId, c.RequestId, userId, ct);

        if (r.RequestedBy == userId)
            throw AppException.Of(403, ErrorCodes.Forbidden, "لا يمكنك رفض طلبك. يمكنك سحبه.");

        await RescheduleGuard.CloseAsync(db, r, RescheduleStatus.Rejected, userId, c.Reason?.Trim(), now, ct);
        notifications.Add(r.RequestedBy, "booking.reschedule_rejected", "رُفض طلب إعادة الجدولة",
            $"بقي موعد الحصة {RescheduleGuard.Describe(b.StartUtc)} (بالتوقيت المحلي).", b.Id);
        audit.Log("booking.reschedule_rejected", nameof(Booking), b.Id.ToString(), after: new { RequestId = r.Id }, actorId: userId);

        await db.SaveChangesAsync(ct);
        await notifications.FlushOutboundAsync(ct);
        return RescheduleGuard.ToDto(r, b, userId);
    }
}

public sealed record WithdrawRescheduleCommand(Guid BookingId, Guid RequestId) : IRequest<RescheduleRequestDto>;

internal sealed class WithdrawRescheduleHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<WithdrawRescheduleCommand, RescheduleRequestDto>
{
    public async Task<RescheduleRequestDto> Handle(WithdrawRescheduleCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var (b, r) = await RescheduleGuard.LoadPendingAsync(db, c.BookingId, c.RequestId, userId, ct);

        if (r.RequestedBy != userId)
            throw AppException.Of(403, ErrorCodes.Forbidden, "يسحب الطلبَ صاحبُه فقط.");

        await RescheduleGuard.CloseAsync(db, r, RescheduleStatus.Withdrawn, userId, null, now, ct);
        audit.Log("booking.reschedule_withdrawn", nameof(Booking), b.Id.ToString(), after: new { RequestId = r.Id }, actorId: userId);

        await db.SaveChangesAsync(ct);
        return RescheduleGuard.ToDto(r, b, userId);
    }
}

// ───────────────────────── القائمة ─────────────────────────

public sealed record ListRescheduleRequestsQuery(Guid BookingId) : IRequest<IReadOnlyList<RescheduleRequestDto>>;

internal sealed class ListRescheduleRequestsHandler(IAppDbContext db, ICurrentUser current)
    : IRequestHandler<ListRescheduleRequestsQuery, IReadOnlyList<RescheduleRequestDto>>
{
    public async Task<IReadOnlyList<RescheduleRequestDto>> Handle(ListRescheduleRequestsQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var b = await BookingGuard.LoadForParticipantAsync(db, q.BookingId, userId, ct);
        var rows = await db.RescheduleRequests.AsNoTracking().Where(r => r.BookingId == b.Id)
            .OrderByDescending(r => r.CreatedAtUtc).ThenByDescending(r => r.Id).ToListAsync(ct);
        return rows.Select(r => RescheduleGuard.ToDto(r, b, userId)).ToList();
    }
}
