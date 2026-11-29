using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Bookings;
using Nibras.Application.Common;
using Nibras.Application.Support;
using Nibras.Domain.Bookings;
using Nibras.Domain.Messaging;
using Nibras.Domain.Support;

namespace Nibras.Application.Messaging;

public sealed record MessageDto(Guid Id, bool FromMe, string SenderRole, string Body, DateTime CreatedAtUtc);

internal static class MessagingRules
{
    public const int MaxBodyLength = 1000;

    /// <summary>عدد الرسائل المحجوبة خلال 24 ساعة الذي يُحال بعده المستخدم إلى الدعم.</summary>
    public const int EscalateAfterBlocked = 3;
    public const string RepeatedContactSubject = "محاولات متكررة لمشاركة وسائل التواصل";

    /// <summary>نوع إشعار الرسالة الجديدة؛ يُعلَّم مقروءًا عند فتح المحادثة، وعدد غير المقروء لكل حجز = عدد هذه الإشعارات.</summary>
    public const string NewMessageType = "message.new";

    /// <summary>تُفتح المحادثة بعد قبول الطلب وتُغلق بانتهاء الحجز (FR-MSG-01).</summary>
    public static bool CanSend(BookingStatus s) =>
        s is BookingStatus.PendingPayment or BookingStatus.Confirmed or BookingStatus.InProgress;

    public static string RoleOf(Booking b, Guid senderId) => senderId == b.TeacherId ? "Teacher" : "Student";

    public static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
}

// ───────────────────────── إرسال ─────────────────────────

public sealed record SendMessageCommand(Guid BookingId, string Body) : IRequest<MessageDto>;

public sealed class SendMessageValidator : AbstractValidator<SendMessageCommand>
{
    public SendMessageValidator()
    {
        RuleFor(x => x.Body).NotEmpty().WithMessage("نص الرسالة مطلوب.");
        RuleFor(x => x.Body).Must(b => b is null || b.Trim().Length <= MessagingRules.MaxBodyLength)
            .WithMessage($"الحد الأقصى للرسالة {MessagingRules.MaxBodyLength} حرفًا.");
    }
}

internal sealed class SendMessageHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit, INotificationService notifications, TimeProvider clock)
    : IRequestHandler<SendMessageCommand, MessageDto>
{
    public async Task<MessageDto> Handle(SendMessageCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var booking = await BookingGuard.LoadForParticipantAsync(db, c.BookingId, userId, ct);

        if (!MessagingRules.CanSend(booking.Status))
            throw AppException.Of(409, ErrorCodes.ConversationClosed, "المحادثة غير متاحة في حالة الحجز الحالية.");

        var body = c.Body.Trim();

        var kind = ContactInfoDetector.Find(body);
        if (kind is not null)
        {
            // لا يُخزَّن نص الرسالة المحجوبة؛ يُسجَّل نوع المحاولة فقط ليُرصد التكرار (FR-MSG-02)
            audit.Log("message.blocked", "Booking", booking.Id.ToString(), after: new { kind = kind.ToString() }, actorId: userId);
            await db.SaveChangesAsync(ct);

            // تكرار المحاولة في 24 ساعة: تحذير ثم بلاغ مراجعة للدعم (محاولة نقل التعامل خارج المنصة)
            var now = clock.GetUtcNow().UtcDateTime;
            var attempts = await db.AuditLogs.CountAsync(a => a.Action == "message.blocked" && a.ActorId == userId && a.CreatedAtUtc >= now.AddHours(-24), ct);
            var note = "";
            if (attempts >= MessagingRules.EscalateAfterBlocked)
            {
                await SystemTickets.OpenOnceAsync(db, userId, booking.Id, TicketCategory.Other, TicketPriority.Normal,
                    MessagingRules.RepeatedContactSubject,
                    $"حُجبت {attempts} رسائل لهذا المستخدم خلال 24 ساعة لمحاولة مشاركة وسائل تواصل ({kind}). راجع المحادثة وقرّر التحذير أو أي إجراء آخر وفق السياسة.",
                    now, TimeSpan.FromHours(24), ct);
                await db.SaveChangesAsync(ct);
                note = " تكرار المحاولة أُحيل إلى فريق الدعم للمراجعة.";
            }
            else if (attempts == MessagingRules.EscalateAfterBlocked - 1)
                note = " تنبيه: تكرار المحاولة يُحال إلى فريق الدعم للمراجعة.";

            throw AppException.Of(422, ErrorCodes.ContactInfoBlocked,
                "لا يمكن مشاركة أرقام الهواتف أو الروابط أو وسائل التواصل في المحادثة. استخدم المحادثة داخل المنصة." + note, "body");
        }

        var message = new BookingMessage
        {
            BookingId = booking.Id,
            SenderId = userId,
            Body = body,
            CreatedAtUtc = clock.GetUtcNow().UtcDateTime
        };
        db.BookingMessages.Add(message);

        // إشعار داخلي للطرف الآخر (داخل التطبيق فقط، بلا بريد) كي يصله تنبيه فوري ويظهر عدّاد غير المقروء حتى لو كان خارج المحادثة.
        // لا يتضمن نص الرسالة: الإشعارات لا تحمل محتوى المحادثة.
        var recipient = userId == booking.TeacherId ? booking.StudentId : booking.TeacherId;
        notifications.Add(recipient, MessagingRules.NewMessageType, "رسالة جديدة", "وصلتك رسالة جديدة في محادثة أحد حجوزاتك.", booking.Id);
        await db.SaveChangesAsync(ct);

        return new MessageDto(message.Id, true, MessagingRules.RoleOf(booking, userId), message.Body, MessagingRules.Utc(message.CreatedAtUtc));
    }
}

// ───────────────────────── قراءة ─────────────────────────

/// <summary>أحدث الرسائل أولًا في الاستعلام ثم تُعاد مرتبة تصاعديًا؛ BeforeUtc للتحميل الأقدم.</summary>
public sealed record ListMessagesQuery(Guid BookingId, DateTime? BeforeUtc, int? Take) : IRequest<IReadOnlyList<MessageDto>>;

internal sealed class ListMessagesHandler(IAppDbContext db, ICurrentUser current)
    : IRequestHandler<ListMessagesQuery, IReadOnlyList<MessageDto>>
{
    public async Task<IReadOnlyList<MessageDto>> Handle(ListMessagesQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var booking = await BookingGuard.LoadForParticipantAsync(db, q.BookingId, userId, ct);
        var take = Math.Clamp(q.Take ?? 50, 1, 100);

        var query = db.BookingMessages.AsNoTracking().Where(m => m.BookingId == booking.Id);
        if (q.BeforeUtc is DateTime before) query = query.Where(m => m.CreatedAtUtc < before);

        var rows = await query.OrderByDescending(m => m.CreatedAtUtc).ThenByDescending(m => m.Id).Take(take).ToListAsync(ct);
        rows.Reverse();

        return rows.Select(m => new MessageDto(
            m.Id, m.SenderId == userId, MessagingRules.RoleOf(booking, m.SenderId), m.Body, MessagingRules.Utc(m.CreatedAtUtc))).ToList();
    }
}

// ───────────────────────── إبلاغ ─────────────────────────

public sealed record ReportMessageCommand(Guid BookingId, Guid MessageId, string Reason) : IRequest<MessageResponse>;

public sealed class ReportMessageValidator : AbstractValidator<ReportMessageCommand>
{
    public ReportMessageValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().MinimumLength(3).MaximumLength(300);
    }
}

internal sealed class ReportMessageHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<ReportMessageCommand, MessageResponse>
{
    public async Task<MessageResponse> Handle(ReportMessageCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var booking = await BookingGuard.LoadForParticipantAsync(db, c.BookingId, userId, ct);

        var message = await db.BookingMessages.AsNoTracking()
                          .FirstOrDefaultAsync(m => m.Id == c.MessageId && m.BookingId == booking.Id, ct)
                      ?? throw AppException.NotFound();

        if (message.SenderId == userId)
            throw AppException.Validation("messageId", "لا يمكنك الإبلاغ عن رسالتك.");

        // بلاغ واحد لكل مُبلِّغ على الرسالة؛ التكرار يعيد النتيجة نفسها دون ازدواج
        var already = await db.MessageReports.AnyAsync(r => r.MessageId == message.Id && r.ReportedBy == userId, ct);
        if (!already)
        {
            var report = new MessageReport
            {
                MessageId = message.Id,
                BookingId = booking.Id,
                ReportedBy = userId,
                Reason = c.Reason.Trim(),
                CreatedAtUtc = clock.GetUtcNow().UtcDateTime
            };
            db.MessageReports.Add(report);
            audit.Log("message.reported", "MessageReport", report.Id.ToString(), after: new { report.BookingId, report.MessageId }, actorId: userId);
            await db.SaveChangesAsync(ct);
        }

        return new MessageResponse("تم استلام البلاغ وسيراجعه الدعم.");
    }
}

// ───────────────────────── الدعم: مراجعة البلاغات ─────────────────────────

public sealed record MessageReportListItemDto(
    Guid Id, Guid BookingId, Guid MessageId, string Reason, MessageReportStatus Status, DateTime CreatedAtUtc);

public sealed record ListMessageReportsQuery(MessageReportStatus? Status, int? Page, int? PageSize)
    : IRequest<PagedResult<MessageReportListItemDto>>;

/// <summary>قائمة البلاغات لا تعرض نصوص الرسائل؛ يُفتح نص المحادثة فقط عبر الاطلاع المسجَّل.</summary>
internal sealed class ListMessageReportsHandler(IAppDbContext db)
    : IRequestHandler<ListMessageReportsQuery, PagedResult<MessageReportListItemDto>>
{
    public async Task<PagedResult<MessageReportListItemDto>> Handle(ListMessageReportsQuery q, CancellationToken ct)
    {
        var (page, size) = Paging.Normalize(q.Page, q.PageSize);
        var query = db.MessageReports.AsNoTracking().AsQueryable();
        if (q.Status is MessageReportStatus status) query = query.Where(r => r.Status == status);

        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(r => r.CreatedAtUtc).ThenBy(r => r.Id)
            .Skip((page - 1) * size).Take(size)
            .Select(r => new { r.Id, r.BookingId, r.MessageId, r.Reason, r.Status, r.CreatedAtUtc })
            .ToListAsync(ct);

        var items = rows.Select(r => new MessageReportListItemDto(
            r.Id, r.BookingId, r.MessageId, r.Reason, r.Status, MessagingRules.Utc(r.CreatedAtUtc))).ToList();
        return new PagedResult<MessageReportListItemDto>(items, page, size, total);
    }
}

public sealed record ReportedMessageDto(Guid Id, string SenderRole, string Body, DateTime CreatedAtUtc, bool IsReported);

public sealed record ReportedConversationDto(
    Guid ReportId, Guid BookingId, MessageReportStatus Status, string Reason, Guid ReportedMessageId,
    IReadOnlyList<ReportedMessageDto> Messages);

public sealed record GetReportedConversationQuery(Guid ReportId) : IRequest<ReportedConversationDto>;

internal sealed class GetReportedConversationHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit)
    : IRequestHandler<GetReportedConversationQuery, ReportedConversationDto>
{
    public async Task<ReportedConversationDto> Handle(GetReportedConversationQuery q, CancellationToken ct)
    {
        var staffId = current.UserId ?? throw AppException.Unauthenticated();

        var report = await db.MessageReports.AsNoTracking().FirstOrDefaultAsync(r => r.Id == q.ReportId, ct)
                     ?? throw AppException.NotFound();
        var booking = await db.Bookings.AsNoTracking().FirstAsync(b => b.Id == report.BookingId, ct);

        var rows = await db.BookingMessages.AsNoTracking().Where(m => m.BookingId == report.BookingId)
            .OrderBy(m => m.CreatedAtUtc).ThenBy(m => m.Id).ToListAsync(ct);

        // الاطلاع على محادثة مبلَّغ عنها يُسجَّل دائمًا (FR-MSG-03)
        audit.Log("message.report.viewed", "MessageReport", report.Id.ToString(),
            after: new { report.BookingId, MessageCount = rows.Count }, actorId: staffId);
        await db.SaveChangesAsync(ct);

        var messages = rows.Select(m => new ReportedMessageDto(
            m.Id, MessagingRules.RoleOf(booking, m.SenderId), m.Body, MessagingRules.Utc(m.CreatedAtUtc), m.Id == report.MessageId)).ToList();

        return new ReportedConversationDto(report.Id, report.BookingId, report.Status, report.Reason, report.MessageId, messages);
    }
}

public sealed record ResolveMessageReportCommand(Guid ReportId, MessageReportStatus Decision, string? Note) : IRequest<MessageResponse>;

public sealed class ResolveMessageReportValidator : AbstractValidator<ResolveMessageReportCommand>
{
    public ResolveMessageReportValidator()
    {
        RuleFor(x => x.Decision).Must(d => d is MessageReportStatus.Reviewed or MessageReportStatus.Dismissed)
            .WithMessage("اختر القرار: تمت المراجعة أو رفض البلاغ.").OverridePropertyName("decision");
        RuleFor(x => x.Note).MaximumLength(500);
    }
}

internal sealed class ResolveMessageReportHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<ResolveMessageReportCommand, MessageResponse>
{
    public async Task<MessageResponse> Handle(ResolveMessageReportCommand c, CancellationToken ct)
    {
        var staffId = current.UserId ?? throw AppException.Unauthenticated();
        var report = await db.MessageReports.FirstOrDefaultAsync(r => r.Id == c.ReportId, ct) ?? throw AppException.NotFound();

        if (report.Status != MessageReportStatus.Open)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "البلاغ مُغلق مسبقًا.");

        var before = report.Status;
        report.Status = c.Decision;
        report.ReviewedBy = staffId;
        report.ReviewedAtUtc = clock.GetUtcNow().UtcDateTime;
        report.ReviewNote = c.Note?.Trim();

        audit.Log("message.report.resolved", "MessageReport", report.Id.ToString(),
            before: new { Status = before.ToString() }, after: new { Status = c.Decision.ToString() }, actorId: staffId);
        await db.SaveChangesAsync(ct);

        return new MessageResponse("تم تحديث حالة البلاغ.");
    }
}


// ───────────────────────── غير المقروء ─────────────────────────

public sealed record UnreadMessagesDto(Guid BookingId, int Count);

public sealed record ListUnreadMessagesQuery : IRequest<IReadOnlyList<UnreadMessagesDto>>;

internal sealed class ListUnreadMessagesHandler(IAppDbContext db, ICurrentUser current)
    : IRequestHandler<ListUnreadMessagesQuery, IReadOnlyList<UnreadMessagesDto>>
{
    public async Task<IReadOnlyList<UnreadMessagesDto>> Handle(ListUnreadMessagesQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        return await db.InAppNotifications.AsNoTracking()
            .Where(n => n.UserId == userId && n.Type == MessagingRules.NewMessageType && n.ReadAtUtc == null && n.BookingId != null)
            .GroupBy(n => n.BookingId!.Value)
            .Select(g => new UnreadMessagesDto(g.Key, g.Count()))
            .ToListAsync(ct);
    }
}

/// <summary>فتح المحادثة: تُعلَّم إشعارات الرسائل الجديدة لهذا الحجز مقروءة (لطرفي الحجز فقط).</summary>
public sealed record MarkMessagesReadCommand(Guid BookingId) : IRequest<MessageResponse>;

internal sealed class MarkMessagesReadHandler(IAppDbContext db, ICurrentUser current, TimeProvider clock)
    : IRequestHandler<MarkMessagesReadCommand, MessageResponse>
{
    public async Task<MessageResponse> Handle(MarkMessagesReadCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        await BookingGuard.LoadForParticipantAsync(db, c.BookingId, userId, ct);

        var unread = await db.InAppNotifications
            .Where(n => n.UserId == userId && n.BookingId == c.BookingId && n.Type == MessagingRules.NewMessageType && n.ReadAtUtc == null)
            .ToListAsync(ct);
        if (unread.Count > 0)
        {
            var now = clock.GetUtcNow().UtcDateTime;
            foreach (var n in unread) n.ReadAtUtc = now;
            await db.SaveChangesAsync(ct);
        }
        return new MessageResponse("تم.");
    }
}
