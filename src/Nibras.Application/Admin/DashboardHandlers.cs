using MediatR;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Bookings;
using Nibras.Domain.Bookings;
using Nibras.Domain.Disputes;
using Nibras.Domain.Payments;
using Nibras.Domain.Support;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Admin;

public sealed record BookingsTodayDto(int Total, int AwaitingTeacher, int AwaitingPayment, int Confirmed, int InProgress);
public sealed record ReviewQueueDto(int Pending, DateTime? OldestWaitingSinceUtc);
public sealed record TicketsKpiDto(int Open, int Unassigned, int Urgent, int AwaitingFirstResponse);
public sealed record PaymentsKpiDto(int FailedLast24h, int NeedsReview, int RefundsPendingApproval, int RefundsFailed);

/// <summary>لوحة مؤشرات تشغيلية (FR-ADM-08). تُحسب لحظة الطلب من البيانات الحية، فلا تتأخر عن 5 دقائق.</summary>
public sealed record DashboardDto(
    DateTime GeneratedAtUtc, DateOnly TodayRiyadh, BookingsTodayDto BookingsToday, ReviewQueueDto TeacherReviewQueue,
    int OpenDisputes, TicketsKpiDto Tickets, PaymentsKpiDto Payments, int PendingAppeals = 0);

public sealed record GetDashboardQuery : IRequest<DashboardDto>;

internal sealed class GetDashboardHandler(IAppDbContext db, TimeProvider clock) : IRequestHandler<GetDashboardQuery, DashboardDto>
{
    public async Task<DashboardDto> Handle(GetDashboardQuery q, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = Riyadh.TodayLocal(now);
        var from = Riyadh.ToUtc(today, TimeOnly.MinValue);
        var to = Riyadh.ToUtc(today.AddDays(1), TimeOnly.MinValue);

        // حجوزات اليوم (بتوقيت الرياض) حسب الحالة؛ الملغاة والمنتهية الصلاحية لا تُحتسب
        var byStatus = await db.Bookings.AsNoTracking().Where(b => b.StartUtc >= from && b.StartUtc < to)
            .GroupBy(b => b.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct);
        int N(BookingStatus s) => byStatus.Where(x => x.Status == s).Sum(x => x.Count);
        var active = new[]
        {
            BookingStatus.PendingTeacherApproval, BookingStatus.PendingPayment, BookingStatus.Confirmed,
            BookingStatus.InProgress, BookingStatus.Completed, BookingStatus.Disputed
        };
        var bookings = new BookingsTodayDto(byStatus.Where(x => active.Contains(x.Status)).Sum(x => x.Count),
            N(BookingStatus.PendingTeacherApproval), N(BookingStatus.PendingPayment), N(BookingStatus.Confirmed), N(BookingStatus.InProgress));

        var pendingTeachers = db.TeacherProfiles.AsNoTracking().Where(t => t.VerificationStatus == TeacherVerificationStatus.PendingReview);
        var reviewPending = await pendingTeachers.CountAsync(ct);
        var oldest = await pendingTeachers.MinAsync(t => t.StatusChangedAtUtc, ct);

        var openDisputes = await db.Disputes.CountAsync(d => d.Status == DisputeStatus.Open, ct);

        var openTickets = db.SupportTickets.AsNoTracking().Where(t => t.Status != TicketStatus.Resolved && t.Status != TicketStatus.Closed);
        var tickets = new TicketsKpiDto(
            await openTickets.CountAsync(ct),
            await openTickets.CountAsync(t => t.AssignedTo == null, ct),
            await openTickets.CountAsync(t => t.Priority == TicketPriority.Urgent, ct),
            await openTickets.CountAsync(t => t.FirstResponseAtUtc == null, ct));

        var since = now.AddHours(-24);
        var payments = new PaymentsKpiDto(
            await db.Payments.CountAsync(p => p.Status == PaymentStatus.Failed && p.UpdatedAtUtc >= since, ct),
            await db.Payments.CountAsync(p => p.NeedsReview, ct),
            await db.Refunds.CountAsync(r => r.Status == RefundStatus.PendingApproval, ct),
            await db.Refunds.CountAsync(r => r.Status == RefundStatus.Failed, ct));

        return new DashboardDto(now, today, bookings,
            new ReviewQueueDto(reviewPending, oldest is DateTime o ? DateTime.SpecifyKind(o, DateTimeKind.Utc) : null),
            openDisputes, tickets, payments, await db.Disputes.CountAsync(d => d.AppealStatus == DisputeAppealStatus.Pending, ct));
    }
}
