using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Application.Payments;
using Nibras.Application.Support;
using Nibras.Domain.Payments;
using Nibras.Domain.Bookings;
using Nibras.Domain.Support;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Bookings;

// FR-LSN-06 (القسم 5): الحاضر ينتظر 15 دقيقة ثم يبلّغ عن غياب الطرف الآخر.
//  - عدم حضور الطالب: لا استرداد، ويُعترف بالمبلغ للمدرس.
//  - عدم حضور المدرس: استرداد كامل (الحصة والانتقال) + إجراء على المدرس (تدقيق وتنبيه للدعم).
// التوثيق: الأونلاين من سجل الدخول (FR-ONL-05) فلا يقبل الإبلاغ ممن لم يدخل ولا ضد من دخل. الحضوري: لم تبدأ الحصة برمز البدء،
// ويُخطَر الطرف الآخر ليعترض عبر الدعم. تحوّل الحالة Confirmed → Cancelled (القسم 7.1) ويحفظ سبب «no_show».

/// <param name="Escalated">لم يُلغَ الحجز: لم يثبت دخول المبلِّغ وأُغلق الرابط، فحُوّل البلاغ إلى تذكرة دعم تراجعها الموظفة.</param>
public sealed record NoShowResultDto(Guid BookingId, string AbsentParty, decimal RefundAmount, string Currency,
    bool Escalated = false, string? TicketReference = null);

public sealed record ReportNoShowCommand(Guid BookingId, string? Note) : IRequest<NoShowResultDto>;

public sealed class ReportNoShowValidator : AbstractValidator<ReportNoShowCommand>
{
    public ReportNoShowValidator() => RuleFor(x => x.Note).MaximumLength(300);
}

/// <summary>موضوع بلاغ الدعم الذي يُنشأ حين يتعذر إثبات الدخول آليًا. يُعرف به قرار الدعم عليه.</summary>
internal static class NoShowTicket
{
    public const string Subject = "بلاغ عدم حضور بلا إثبات دخول";
}

internal sealed class ReportNoShowHandler(
    IAppDbContext db, ICurrentUser current, IOptions<BookingOptions> options, NoShowApplier applier, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<ReportNoShowCommand, NoShowResultDto>
{
    public async Task<NoShowResultDto> Handle(ReportNoShowCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var o = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var b = await BookingGuard.LoadForParticipantAsync(db, c.BookingId, userId, ct);
        var reporterIsTeacher = userId == b.TeacherId;

        if (b.Status != BookingStatus.Confirmed)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "الإبلاغ عن عدم الحضور للحجز المؤكد الذي لم تبدأ حصته فقط.");

        var opens = b.StartUtc.AddMinutes(o.NoShowWaitMinutes);
        if (now < opens)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition,
                $"انتظر {o.NoShowWaitMinutes} دقيقة بعد موعد الحصة قبل الإبلاغ عن عدم الحضور.");
        if (now > b.EndUtc.AddHours(o.NoShowReportHoursAfterEnd))
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "انتهت مهلة الإبلاغ عن عدم الحضور. تواصل مع الدعم.");

        var session = await db.LessonSessions.FirstOrDefaultAsync(s => s.BookingId == b.Id, ct);

        // أدلة الحضور الأونلاين من سجل الدخول: لا بلاغ ممن لم يدخل، ولا ضد من دخل
        if (b.Mode == LessonMode.Online)
        {
            var reporterJoined = reporterIsTeacher ? session?.TeacherJoinedAtUtc : session?.StudentJoinedAtUtc;
            var otherJoined = reporterIsTeacher ? session?.StudentJoinedAtUtc : session?.TeacherJoinedAtUtc;
            if (otherJoined is not null)
                throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "سجل الدخول يُظهر أن الطرف الآخر دخل الحصة.");
            if (reporterJoined is null)
            {
                // الرابط ما زال متاحًا: ادخل أولًا. بعد إغلاقه لا يمكن إثبات الحضور آليًا، فلا يُضيَّع الحق: يراجع الدعم البلاغ يدويًا.
                if (now <= b.EndUtc.AddHours(o.MeetingExpiryHoursAfterEnd))
                    throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "ادخل غرفة الحصة أولًا ليثبت حضورك، ثم أبلغ إن لم يحضر الطرف الآخر.");

                var ticket = await EscalateAsync(b, userId, reporterIsTeacher, c.Note, session, now, ct);
                return new NoShowResultDto(b.Id, reporterIsTeacher ? "Student" : "Teacher", 0m, b.Currency, true, ticket.Reference);
            }
        }

        return await applier.ApplyAsync(b, studentAbsent: reporterIsTeacher, userId, c.Note, bySupport: false, now, ct);
    }

    private async Task<SupportTicket> EscalateAsync(Booking b, Guid userId, bool reporterIsTeacher, string? note, LessonSession? session, DateTime now, CancellationToken ct)
    {
        const string subject = NoShowTicket.Subject;
        var existing = await db.SupportTickets.FirstOrDefaultAsync(t => t.CreatedBy == userId && t.BookingId == b.Id && t.Subject == subject
            && t.Status != TicketStatus.Resolved && t.Status != TicketStatus.Closed, ct);
        if (existing is not null) return existing; // لا تكرار عند الضغط مرة ثانية

        var who = reporterIsTeacher ? "المدرس" : "الطالب";
        var other = reporterIsTeacher ? "الطالب" : "المدرس";
        var ticket = new SupportTicket
        {
            CreatedBy = userId, BookingId = b.Id, Category = TicketCategory.Booking, Priority = TicketPriority.High, Subject = subject,
            Description = $"أبلغ {who} أن {other} لم يحضر الحصة، لكن سجل الدخول لا يُظهر دخول {who} قبل إغلاق رابط الاجتماع، فلم يُقبل البلاغ آليًا. " +
                          $"راجع الحالة يدويًا قبل أي إلغاء أو استرداد. ملاحظة المبلِّغ: {(string.IsNullOrWhiteSpace(note) ? "—" : note.Trim())}",
            CreatedAtUtc = now, UpdatedAtUtc = now
        };
        for (var attempt = 0; ; attempt++)
        {
            ticket.Reference = SupportRules.NewReference();
            if (!await db.SupportTickets.AnyAsync(t => t.Reference == ticket.Reference, ct)) break;
            if (attempt >= 5) throw new InvalidOperationException("Could not allocate a unique ticket reference.");
        }
        db.SupportTickets.Add(ticket);
        if (session is not null) session.SupportAlertAtUtc = now;
        audit.Log("booking.no_show_escalated", nameof(Booking), b.Id.ToString(), after: new { ticket.Reference, Reporter = who }, actorId: userId);
        await db.SaveChangesAsync(ct);
        return ticket;
    }
}

/// <summary>تطبيق نتيجة عدم الحضور (إلغاء + استرداد/اعتراف + إشعارات + تدقيق). يستعملها البلاغ المباشر وقرار الدعم على البلاغ المحوَّل.</summary>
internal sealed class NoShowApplier(
    IAppDbContext db, IOptions<BookingOptions> options, IOptions<PaymentOptions> paymentOptions, IRefundProcessor refunds,
    INotificationService notifications, IAuditLogger audit)
{
    public async Task<NoShowResultDto> ApplyAsync(Booking b, bool studentAbsent, Guid actorId, string? note, bool bySupport, DateTime now, CancellationToken ct)
    {
        var o = options.Value;
        var session = await db.LessonSessions.FirstOrDefaultAsync(s => s.BookingId == b.Id, ct);
        var absent = studentAbsent ? "Student" : "Teacher";
        db.BookingStatusHistory.Add(b.MoveTo(BookingStatus.Cancelled, actorId,
            studentAbsent ? "no_show_student" : "no_show_teacher", now));
        b.CancelledBy = actorId;
        b.ExpiresAtUtc = null;
        await RescheduleGuard.CancelPendingAsync(db, b.Id, now, ct);

        Refund? queued = null;
        var currency = b.Currency;
        if (studentAbsent)
        {
            b.RefundAmount = 0m;
            await Settlement.OnStudentNoShowAsync(db, paymentOptions.Value, b, now, ct);
            notifications.Add(b.StudentId, "booking.cancelled", "سُجّل عدم حضورك للحصة",
                bySupport ? "راجع الدعم الحالة وقرّر تسجيل عدم حضورك للحصة، ولا يوجد استرداد وفق السياسة. للاعتراض تواصل مع الدعم."
                          : "سجّل المدرس عدم حضورك بعد انتظار الموعد، ولا يوجد استرداد وفق السياسة. إن كان ذلك خطأً فتواصل مع الدعم.", b.Id);
            audit.Log(bySupport ? "support.no_show_student" : "booking.no_show_student", nameof(Booking), b.Id.ToString(), after: new { Note = note?.Trim() }, actorId: actorId);
        }
        else
        {
            var refund = BookingGuard.ComputeRefund(b, byTeacher: true, now, o); // استرداد كامل
            b.RefundAmount = refund.Total.Amount;
            queued = await Settlement.OnCancelledAsync(db, paymentOptions.Value, b, byTeacher: true, refund, actorId, now, ct);
            if (session is not null) session.SupportAlertAtUtc = now; // إجراء على المدرس: يظهر للدعم ويُدقَّق
            notifications.Add(b.TeacherId, "booking.cancelled", "سُجّل عدم حضورك للحصة",
                bySupport ? "راجع الدعم البلاغ وقرّر تسجيل عدم حضورك للحصة، وأُلغيت واسُترد المبلغ للطالب. يمكنك التواصل مع الدعم."
                          : "أبلغ الطالب عن عدم حضورك، وأُلغيت الحصة واسُترد المبلغ كاملًا. سيراجع الدعم الحالة، ويمكنك التواصل معه.", b.Id);
            notifications.Add(b.StudentId, "booking.cancelled", "أُلغيت الحصة لعدم حضور المدرس",
                "سُجّل عدم حضور المدرس، وسيُسترد المبلغ كاملًا.", b.Id);
            audit.Log(bySupport ? "support.no_show_teacher" : "booking.no_show_teacher", nameof(Booking), b.Id.ToString(),
                after: new { Note = note?.Trim(), RefundAmount = b.RefundAmount }, actorId: actorId);
        }

        await db.SaveChangesAsync(ct);
        await notifications.FlushOutboundAsync(ct);
        if (queued is not null) await refunds.TryProcessAsync(queued.Id, ct);

        return new NoShowResultDto(b.Id, absent, b.RefundAmount ?? 0m, currency);
}
}
