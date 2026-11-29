using System.Security.Cryptography;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Bookings;
using Nibras.Domain.Payments;
using Nibras.Domain.Support;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Support;

public sealed class SupportOptions
{
    public const string Section = "Support";

    /// <summary>سقف الشكاوى المفتوحة للمستخدم الواحد منعًا للإغراق.</summary>
    public int MaxOpenTicketsPerUser { get; set; } = 10;

    /// <summary>أرقام الطوارئ المعروضة مع «الإبلاغ العاجل» (FR-LOC-08). 911 الرقم الموحد؛ تُراجَع القائمة قبل الإطلاق.</summary>
    public string[] EmergencyNumbers { get; set; } = ["911"];
}

public sealed record TicketMessageDto(Guid Id, bool IsStaff, bool IsInternal, string Body, DateTime CreatedAtUtc);

public sealed record TicketDto(
    Guid Id, string Reference, TicketCategory Category, TicketPriority Priority, TicketStatus Status, string Subject,
    string Description, Guid? BookingId, DateTime CreatedAtUtc, DateTime UpdatedAtUtc, DateTime? FirstResponseAtUtc,
    IReadOnlyList<string>? EmergencyNumbers = null);

public sealed record TicketDetailDto(TicketDto Ticket, IReadOnlyList<TicketMessageDto> Messages);

internal static class SupportRules
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // بلا محارف ملتبسة (0/O، 1/I)

    internal static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);

    internal static string NewReference()
    {
        Span<char> chars = stackalloc char[6];
        for (var i = 0; i < chars.Length; i++) chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return "NB-" + new string(chars);
    }

    internal static TicketDto ToDto(SupportTicket t, IReadOnlyList<string>? emergency = null) => new(
        t.Id, t.Reference, t.Category, t.Priority, t.Status, t.Subject, t.Description, t.BookingId,
        Utc(t.CreatedAtUtc), Utc(t.UpdatedAtUtc), t.FirstResponseAtUtc is DateTime f ? Utc(f) : null, emergency);

    internal static TicketMessageDto ToDto(TicketMessage m) => new(m.Id, m.IsStaff, m.IsInternal, m.Body, Utc(m.CreatedAtUtc));

    internal static async Task<List<TicketMessage>> MessagesAsync(IAppDbContext db, Guid ticketId, bool includeInternal, CancellationToken ct) =>
        await db.TicketMessages.AsNoTracking().Where(m => m.TicketId == ticketId && (includeInternal || !m.IsInternal))
            .OrderBy(m => m.CreatedAtUtc).ThenBy(m => m.Id).ToListAsync(ct);
}

// ───────────────────────── إنشاء شكوى أو بلاغ (POST /support/tickets) ─────────────────────────

public sealed record CreateTicketCommand(TicketCategory Category, string Subject, string Description, Guid? BookingId, bool Urgent)
    : IRequest<TicketDto>;

public sealed class CreateTicketValidator : AbstractValidator<CreateTicketCommand>
{
    public CreateTicketValidator()
    {
        RuleFor(x => x.Category).IsInEnum();
        RuleFor(x => x.Subject).NotEmpty().MinimumLength(3).MaximumLength(120);
        RuleFor(x => x.Description).NotEmpty().MinimumLength(10).MaximumLength(2000);
        RuleFor(x => x.BookingId).NotNull().When(x => x.Urgent).WithMessage("الإبلاغ العاجل يتطلب تحديد الحجز.");
    }
}

internal sealed class CreateTicketHandler(
    IAppDbContext db, ICurrentUser current, IOptions<SupportOptions> options, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<CreateTicketCommand, TicketDto>
{
    public async Task<TicketDto> Handle(CreateTicketCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;

        var open = await db.SupportTickets.CountAsync(t => t.CreatedBy == userId
            && t.Status != TicketStatus.Resolved && t.Status != TicketStatus.Closed, ct);
        if (open >= options.Value.MaxOpenTicketsPerUser)
            throw AppException.Of(429, ErrorCodes.RateLimited, "لديك شكاوى مفتوحة كثيرة. انتظر معالجتها أو أغلق بعضها.");

        // الربط بالحجز (FR-SUP-02): طرفا الحجز فقط؛ غيرهما 404 بلا كشف وجوده
        Booking? booking = null;
        if (c.BookingId is Guid bid)
            booking = await db.Bookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == bid && (b.StudentId == userId || b.TeacherId == userId), ct)
                      ?? throw AppException.NotFound();

        // «إبلاغ عاجل» (FR-LOC-08): أثناء حصة جارية فقط، بأعلى أولوية
        if (c.Urgent && booking!.Status != BookingStatus.InProgress)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "الإبلاغ العاجل متاح أثناء الحصة الجارية فقط.");

        var priority = c.Urgent ? TicketPriority.Urgent
            : c.Category == TicketCategory.Safety ? TicketPriority.High
            : TicketPriority.Normal;

        var ticket = new SupportTicket
        {
            CreatedBy = userId, BookingId = booking?.Id, Category = c.Urgent ? TicketCategory.Safety : c.Category, Priority = priority,
            Subject = c.Subject.Trim(), Description = c.Description.Trim(), CreatedAtUtc = now, UpdatedAtUtc = now
        };

        for (var attempt = 0; ; attempt++)
        {
            ticket.Reference = SupportRules.NewReference();
            if (!await db.SupportTickets.AnyAsync(t => t.Reference == ticket.Reference, ct)) break;
            if (attempt >= 5) throw new InvalidOperationException("Could not allocate a unique ticket reference.");
        }

        db.SupportTickets.Add(ticket);
        audit.Log("support.ticket_created", nameof(SupportTicket), ticket.Id.ToString(), actorId: userId,
            after: new { ticket.Reference, ticket.Category, ticket.Priority, ticket.BookingId });
        await db.SaveChangesAsync(ct);

        return SupportRules.ToDto(ticket, c.Urgent ? options.Value.EmergencyNumbers : null);
    }
}

// ───────────────────────── شكاواي ─────────────────────────

public sealed record ListMyTicketsQuery(int? Page, int? PageSize) : IRequest<PagedResult<TicketDto>>;

internal sealed class ListMyTicketsHandler(IAppDbContext db, ICurrentUser current) : IRequestHandler<ListMyTicketsQuery, PagedResult<TicketDto>>
{
    public async Task<PagedResult<TicketDto>> Handle(ListMyTicketsQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var (page, size) = Paging.Normalize(q.Page, q.PageSize);
        var query = db.SupportTickets.AsNoTracking().Where(t => t.CreatedBy == userId);

        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(t => t.UpdatedAtUtc).ThenBy(t => t.Id).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PagedResult<TicketDto>(rows.Select(t => SupportRules.ToDto(t)).ToList(), page, size, total);
    }
}

public sealed record GetMyTicketQuery(Guid Id) : IRequest<TicketDetailDto>;

internal sealed class GetMyTicketHandler(IAppDbContext db, ICurrentUser current) : IRequestHandler<GetMyTicketQuery, TicketDetailDto>
{
    public async Task<TicketDetailDto> Handle(GetMyTicketQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var t = await db.SupportTickets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == q.Id && x.CreatedBy == userId, ct)
                ?? throw AppException.NotFound();

        var messages = await SupportRules.MessagesAsync(db, t.Id, includeInternal: false, ct);
        return new TicketDetailDto(SupportRules.ToDto(t), messages.Select(SupportRules.ToDto).ToList());
    }
}

public sealed record AddTicketMessageCommand(Guid TicketId, string Body) : IRequest<TicketMessageDto>;

public sealed class AddTicketMessageValidator : AbstractValidator<AddTicketMessageCommand>
{
    public AddTicketMessageValidator() => RuleFor(x => x.Body).NotEmpty().MaximumLength(2000);
}

internal sealed class AddTicketMessageHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<AddTicketMessageCommand, TicketMessageDto>
{
    public async Task<TicketMessageDto> Handle(AddTicketMessageCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == c.TicketId && x.CreatedBy == userId, ct) ?? throw AppException.NotFound();

        if (t.Status == TicketStatus.Closed)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "الشكوى مغلقة. افتح شكوى جديدة.");

        var m = new TicketMessage { TicketId = t.Id, AuthorId = userId, IsStaff = false, Body = c.Body.Trim(), CreatedAtUtc = now };
        db.TicketMessages.Add(m);
        t.ReopenByUser(now);
        audit.Log("support.user_replied", nameof(SupportTicket), t.Id.ToString(), actorId: userId);
        await db.SaveChangesAsync(ct);
        return SupportRules.ToDto(m);
    }
}

// ───────────────────────── الدعم: الطابور والتفاصيل ─────────────────────────

public sealed record AdminTicketListItemDto(
    Guid Id, string Reference, TicketCategory Category, TicketPriority Priority, TicketStatus Status, string Subject,
    Guid? AssignedTo, Guid? BookingId, DateTime CreatedAtUtc, DateTime UpdatedAtUtc, DateTime? FirstResponseAtUtc);

public sealed record ListAdminTicketsQuery(
    TicketStatus? Status, TicketPriority? Priority, TicketCategory? Category, bool? Unassigned, bool? Mine, int? Page, int? PageSize)
    : IRequest<PagedResult<AdminTicketListItemDto>>;

internal sealed class ListAdminTicketsHandler(IAppDbContext db, ICurrentUser current)
    : IRequestHandler<ListAdminTicketsQuery, PagedResult<AdminTicketListItemDto>>
{
    public async Task<PagedResult<AdminTicketListItemDto>> Handle(ListAdminTicketsQuery q, CancellationToken ct)
    {
        var staffId = current.UserId ?? throw AppException.Unauthenticated();
        var (page, size) = Paging.Normalize(q.Page, q.PageSize);
        var query = db.SupportTickets.AsNoTracking().AsQueryable();
        if (q.Status is TicketStatus s) query = query.Where(t => t.Status == s);
        else query = query.Where(t => t.Status != TicketStatus.Closed); // الطابور الافتراضي بلا المغلقة
        if (q.Priority is TicketPriority p) query = query.Where(t => t.Priority == p);
        if (q.Category is TicketCategory cat) query = query.Where(t => t.Category == cat);
        if (q.Unassigned == true) query = query.Where(t => t.AssignedTo == null);
        if (q.Mine == true) query = query.Where(t => t.AssignedTo == staffId);

        var total = await query.CountAsync(ct);
        // الأعلى أولوية أولًا ثم الأقدم (ثبات الترتيب عبر الصفحات)
        var rows = await query.OrderByDescending(t => t.Priority).ThenBy(t => t.CreatedAtUtc).ThenBy(t => t.Id)
            .Skip((page - 1) * size).Take(size).ToListAsync(ct);
        var items = rows.Select(t => new AdminTicketListItemDto(
            t.Id, t.Reference, t.Category, t.Priority, t.Status, t.Subject, t.AssignedTo, t.BookingId,
            SupportRules.Utc(t.CreatedAtUtc), SupportRules.Utc(t.UpdatedAtUtc),
            t.FirstResponseAtUtc is DateTime f ? SupportRules.Utc(f) : null)).ToList();
        return new PagedResult<AdminTicketListItemDto>(items, page, size, total);
    }
}

public sealed record TicketBookingDto(
    Guid Id, BookingStatus Status, LessonMode Mode, DateTime StartUtc, DateTime EndUtc, decimal LessonPrice, decimal TravelFee,
    Guid StudentId, Guid TeacherId, IReadOnlyList<DisputeHistoryLine> History, TicketPaymentDto? Payment);

public sealed record DisputeHistoryLine(BookingStatus? From, BookingStatus To, DateTime AtUtc, string? Reason);

public sealed record TicketPaymentDto(PaymentStatus Status, decimal Amount, decimal RefundedAmount, string Currency);

public sealed record AdminTicketDto(
    TicketDto Ticket, Guid CreatedBy, Guid? AssignedTo, DateTime? ResolvedAtUtc,
    IReadOnlyList<TicketMessageDto> Messages, TicketBookingDto? Booking);

public sealed record GetAdminTicketQuery(Guid Id) : IRequest<AdminTicketDto>;

internal sealed class GetAdminTicketHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit)
    : IRequestHandler<GetAdminTicketQuery, AdminTicketDto>
{
    public async Task<AdminTicketDto> Handle(GetAdminTicketQuery q, CancellationToken ct)
    {
        var t = await db.SupportTickets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == q.Id, ct) ?? throw AppException.NotFound();
        var messages = await SupportRules.MessagesAsync(db, t.Id, includeInternal: true, ct);

        TicketBookingDto? booking = null;
        if (t.BookingId is Guid bid)
        {
            // يرى المشرف سجل الحجز من الشكوى (FR-SUP-02)
            var b = await db.Bookings.AsNoTracking().FirstAsync(x => x.Id == bid, ct);
            var history = (await db.BookingStatusHistory.AsNoTracking().Where(h => h.BookingId == bid).OrderBy(h => h.CreatedAtUtc).ToListAsync(ct))
                .Select(h => new DisputeHistoryLine(h.OldStatus, h.NewStatus, SupportRules.Utc(h.CreatedAtUtc), h.Reason)).ToList();
            var p = await db.Payments.AsNoTracking().Where(x => x.BookingId == bid && !x.IsDuplicate
                    && (x.Status == PaymentStatus.Succeeded || x.Status == PaymentStatus.PartiallyRefunded || x.Status == PaymentStatus.Refunded))
                .FirstOrDefaultAsync(ct);
            booking = new TicketBookingDto(b.Id, b.Status, b.Mode, SupportRules.Utc(b.StartUtc), SupportRules.Utc(b.EndUtc),
                b.PriceSnapshot, b.TravelFeeSnapshot, b.StudentId, b.TeacherId, history,
                p is null ? null : new TicketPaymentDto(p.Status, p.Amount, p.RefundedAmount, p.Currency));
        }

        audit.Log("support.ticket_viewed", nameof(SupportTicket), t.Id.ToString(), actorId: current.UserId);
        await db.SaveChangesAsync(ct);

        return new AdminTicketDto(SupportRules.ToDto(t), t.CreatedBy, t.AssignedTo,
            t.ResolvedAtUtc is DateTime r ? SupportRules.Utc(r) : null, messages.Select(SupportRules.ToDto).ToList(), booking);
    }
}

// ───────────────────────── الدعم: الإسناد والرد والحالة ─────────────────────────

public sealed record ClaimTicketCommand(Guid Id) : IRequest<TicketDto>;

internal sealed class ClaimTicketHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<ClaimTicketCommand, TicketDto>
{
    public async Task<TicketDto> Handle(ClaimTicketCommand c, CancellationToken ct)
    {
        var staffId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == c.Id, ct) ?? throw AppException.NotFound();

        if (t.Status is TicketStatus.Closed or TicketStatus.Resolved)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "لا يُسند طلب مغلق أو محلول.");
        if (t.AssignedTo is Guid other && other != staffId)
            throw AppException.Of(409, ErrorCodes.DuplicateRequest, "الشكوى مُسندة لموظف آخر.");

        var before = t.AssignedTo;
        t.AssignedTo = staffId;
        if (t.Status == TicketStatus.Open) t.MoveTo(TicketStatus.InProgress, now);
        t.UpdatedAtUtc = now;
        audit.Log("support.ticket_claimed", nameof(SupportTicket), t.Id.ToString(), actorId: staffId,
            before: new { AssignedTo = before }, after: new { AssignedTo = staffId });
        await db.SaveChangesAsync(ct);
        return SupportRules.ToDto(t);
    }
}

public sealed record StaffReplyCommand(Guid Id, string Body, bool Internal) : IRequest<TicketMessageDto>;

public sealed class StaffReplyValidator : AbstractValidator<StaffReplyCommand>
{
    public StaffReplyValidator() => RuleFor(x => x.Body).NotEmpty().MaximumLength(2000);
}

internal sealed class StaffReplyHandler(IAppDbContext db, ICurrentUser current, INotificationService notifications, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<StaffReplyCommand, TicketMessageDto>
{
    public async Task<TicketMessageDto> Handle(StaffReplyCommand c, CancellationToken ct)
    {
        var staffId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == c.Id, ct) ?? throw AppException.NotFound();

        if (t.Status == TicketStatus.Closed)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "الشكوى مغلقة.");

        var m = new TicketMessage { TicketId = t.Id, AuthorId = staffId, IsStaff = true, IsInternal = c.Internal, Body = c.Body.Trim(), CreatedAtUtc = now };
        db.TicketMessages.Add(m);
        t.AssignedTo ??= staffId;
        t.UpdatedAtUtc = now;

        if (!c.Internal)
        {
            t.FirstResponseAtUtc ??= now; // مهلة أول رد (FR-SUP-01): الرد العلني فقط
            if (t.Status == TicketStatus.Open) t.MoveTo(TicketStatus.InProgress, now);
            notifications.Add(t.CreatedBy, "support.replied", $"رد على شكواك {t.Reference}", "أضاف الدعم ردًا على شكواك.", t.BookingId);
        }

        audit.Log("support.staff_replied", nameof(SupportTicket), t.Id.ToString(), actorId: staffId, after: new { c.Internal });
        await db.SaveChangesAsync(ct);
        await notifications.FlushOutboundAsync(ct);
        return SupportRules.ToDto(m);
    }
}

public sealed record ChangeTicketStatusCommand(Guid Id, TicketStatus Status) : IRequest<TicketDto>;

public sealed class ChangeTicketStatusValidator : AbstractValidator<ChangeTicketStatusCommand>
{
    public ChangeTicketStatusValidator() => RuleFor(x => x.Status).IsInEnum();
}

internal sealed class ChangeTicketStatusHandler(
    IAppDbContext db, ICurrentUser current, INotificationService notifications, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<ChangeTicketStatusCommand, TicketDto>
{
    public async Task<TicketDto> Handle(ChangeTicketStatusCommand c, CancellationToken ct)
    {
        var staffId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == c.Id, ct) ?? throw AppException.NotFound();

        var before = t.Status;
        t.MoveTo(c.Status, now); // يرمي InvalidStateTransition للانتقال غير المسموح
        t.AssignedTo ??= staffId;
        audit.Log("support.ticket_status", nameof(SupportTicket), t.Id.ToString(), actorId: staffId,
            before: new { Status = before.ToString() }, after: new { Status = c.Status.ToString() });

        if (c.Status is TicketStatus.Resolved or TicketStatus.WaitingUser)
            notifications.Add(t.CreatedBy, "support.status", $"تحديث شكواك {t.Reference}",
                c.Status == TicketStatus.Resolved ? "تم حل شكواك. يمكنك الرد إن لم تُحل مشكلتك." : "بانتظار ردك على شكواك.", t.BookingId);

        await db.SaveChangesAsync(ct);
        await notifications.FlushOutboundAsync(ct);
        return SupportRules.ToDto(t);
    }
}
