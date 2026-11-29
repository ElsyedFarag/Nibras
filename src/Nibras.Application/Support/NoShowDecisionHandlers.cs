using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Bookings;
using Nibras.Application.Common;
using Nibras.Domain.Bookings;
using Nibras.Domain.Support;

namespace Nibras.Application.Support;

// قرار الدعم على بلاغ «عدم حضور بلا إثبات دخول» (يُنشأ تلقائيًا حين يُغلق رابط الاجتماع قبل دخول المبلِّغ).
// القرار يطبّق النتيجة نفسها التي كانت ستحدث لو كان الإثبات آليًا، ويُغلق التذكرة، ويُنبَّه الأطراف، ويُدقَّق.

public enum NoShowDecision { TeacherAbsent = 1, StudentAbsent = 2, Dismiss = 3 }

public sealed record NoShowEvidenceDto(
    Guid TicketId, Guid BookingId, string Reporter, string Mode, string BookingStatus,
    DateTime StartUtc, DateTime EndUtc, string TeacherName, string StudentName,
    DateTime? TeacherJoinedAtUtc, DateTime? StudentJoinedAtUtc, decimal Total, string Currency, bool CanDecide);

public sealed record GetNoShowEvidenceQuery(Guid TicketId) : IRequest<NoShowEvidenceDto>;

internal sealed class GetNoShowEvidenceHandler(IAppDbContext db) : IRequestHandler<GetNoShowEvidenceQuery, NoShowEvidenceDto>
{
    public async Task<NoShowEvidenceDto> Handle(GetNoShowEvidenceQuery q, CancellationToken ct)
    {
        var t = await NoShowDecisionRules.LoadTicketAsync(db, q.TicketId, track: false, ct);
        var b = await db.Bookings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == t.BookingId, ct) ?? throw AppException.NotFound();
        var s = await db.LessonSessions.AsNoTracking().FirstOrDefaultAsync(x => x.BookingId == b.Id, ct);
        var teacher = await db.TeacherProfiles.AsNoTracking().Where(x => x.UserId == b.TeacherId).Select(x => x.DisplayName).FirstOrDefaultAsync(ct);
        var student = await db.UserProfiles.AsNoTracking().Where(x => x.UserId == (b.BeneficiaryId ?? b.StudentId)).Select(x => x.DisplayName).FirstOrDefaultAsync(ct);

        return new NoShowEvidenceDto(
            t.Id, b.Id, t.CreatedBy == b.TeacherId ? "Teacher" : "Student", b.Mode.ToString(), b.Status.ToString(),
            DateTime.SpecifyKind(b.StartUtc, DateTimeKind.Utc), DateTime.SpecifyKind(b.EndUtc, DateTimeKind.Utc),
            teacher ?? "", student ?? "",
            s?.TeacherJoinedAtUtc, s?.StudentJoinedAtUtc, b.PriceSnapshot + b.TravelFeeSnapshot, b.Currency,
            t.Status is not (TicketStatus.Resolved or TicketStatus.Closed));
    }
}

internal static class NoShowDecisionRules
{
    public static async Task<SupportTicket> LoadTicketAsync(IAppDbContext db, Guid id, bool track, CancellationToken ct)
    {
        var q = track ? db.SupportTickets : db.SupportTickets.AsNoTracking();
        var t = await q.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null || t.BookingId is null || t.Subject != NoShowTicket.Subject) throw AppException.NotFound();
        return t;
    }
}

public sealed record DecideNoShowCommand(Guid TicketId, NoShowDecision Decision, string Note) : IRequest<NoShowResultDto>;

public sealed class DecideNoShowValidator : AbstractValidator<DecideNoShowCommand>
{
    public DecideNoShowValidator()
    {
        RuleFor(x => x.Decision).IsInEnum();
        RuleFor(x => x.Note).NotEmpty().MinimumLength(5).MaximumLength(500).WithMessage("اكتب مبرر القرار (5 إلى 500 حرف).");
    }
}

internal sealed class DecideNoShowHandler(
    IAppDbContext db, ICurrentUser current, NoShowApplier applier, INotificationService notifications,
    IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<DecideNoShowCommand, NoShowResultDto>
{
    public async Task<NoShowResultDto> Handle(DecideNoShowCommand c, CancellationToken ct)
    {
        var staffId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var t = await NoShowDecisionRules.LoadTicketAsync(db, c.TicketId, track: true, ct);
        if (t.Status is TicketStatus.Resolved or TicketStatus.Closed)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "تم البت في هذا البلاغ مسبقًا.");

        var b = await db.Bookings.FirstOrDefaultAsync(x => x.Id == t.BookingId, ct) ?? throw AppException.NotFound();
        var s = await db.LessonSessions.AsNoTracking().FirstOrDefaultAsync(x => x.BookingId == b.Id, ct);
        var note = c.Note.Trim();

        string verdict;
        if (c.Decision == NoShowDecision.Dismiss)
        {
            verdict = "رُفض البلاغ ولم يتغير الحجز";
            notifications.Add(t.CreatedBy, "support.status", $"قرار الدعم على بلاغك {t.Reference}",
                $"راجع الدعم بلاغك ولم يقبله: {note}", t.BookingId);
        }
        else
        {
            if (b.Status != BookingStatus.Confirmed)
                throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "لا يمكن تطبيق القرار: الحجز لم يعد في حالة «مؤكد».");
            var studentAbsent = c.Decision == NoShowDecision.StudentAbsent;
            // لا يُسجَّل غياب من دخل الغرفة فعلًا
            if ((studentAbsent && s?.StudentJoinedAtUtc is not null) || (!studentAbsent && s?.TeacherJoinedAtUtc is not null))
                throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "سجل الدخول يُظهر أن هذا الطرف دخل الحصة، فلا يُسجَّل غيابه. ارفض البلاغ أو تواصل مع الإدارة.");
            verdict = studentAbsent ? "سُجّل عدم حضور الطالب" : "سُجّل عدم حضور المدرس واسُترد المبلغ للطالب";
        }

        db.TicketMessages.Add(new TicketMessage { TicketId = t.Id, AuthorId = staffId, IsStaff = true, Body = $"{verdict}. {note}", CreatedAtUtc = now });
        t.AssignedTo ??= staffId;
        t.FirstResponseAtUtc ??= now;
        t.MoveTo(TicketStatus.Resolved, now);
        audit.Log("support.no_show_decided", nameof(SupportTicket), t.Id.ToString(), actorId: staffId,
            after: new { Decision = c.Decision.ToString(), BookingId = b.Id, Note = note });

        if (c.Decision == NoShowDecision.Dismiss)
        {
            await db.SaveChangesAsync(ct);
            await notifications.FlushOutboundAsync(ct);
            return new NoShowResultDto(b.Id, "None", 0m, b.Currency);
        }

        // يحفظ الإلغاء والاسترداد وإغلاق التذكرة في معاملة واحدة
        return await applier.ApplyAsync(b, studentAbsent: c.Decision == NoShowDecision.StudentAbsent, staffId, note, bySupport: true, now, ct);
    }
}
