using MediatR;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Bookings;
using Nibras.Domain.Identity;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Me;

// لوحة ولي الأمر: كل الأبناء النشطين وحصصهم وتقارير المدرسين في استعلام واحد.
// لا تُعرض هنا بيانات مالية ولا عناوين؛ فقط ما يحتاجه ولي الأمر للمتابعة.

public sealed record GuardianLessonDto(
    Guid BookingId, DateTime StartUtc, DateTime EndUtc, string SubjectName, string TeacherName, string Mode, string Status,
    string? Summary, string? Homework, DateTime? NoteAtUtc);

public sealed record GuardianChildDto(
    Guid Id, string FullName, Gender? Gender, DateOnly? DateOfBirth, GuardianRelationship Relationship,
    int CompletedLessons, double CompletedHours, int UpcomingCount, int PendingHomework,
    IReadOnlyList<string> Teachers, IReadOnlyList<GuardianLessonDto> Upcoming, IReadOnlyList<GuardianLessonDto> Recent);

public sealed record GuardianDashboardDto(IReadOnlyList<GuardianChildDto> Children, int TotalUpcoming, int TotalCompleted);

public sealed record GuardianDashboardQuery : IRequest<GuardianDashboardDto>;

internal sealed class GuardianDashboardHandler(IAppDbContext db, ICurrentUser current, TimeProvider clock)
    : IRequestHandler<GuardianDashboardQuery, GuardianDashboardDto>
{
    private const int UpcomingLimit = 5;
    private const int RecentLimit = 5;

    public async Task<GuardianDashboardDto> Handle(GuardianDashboardQuery q, CancellationToken ct)
    {
        var parentId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;

        var kids = await (
            from l in db.ParentStudentLinks.AsNoTracking()
            where l.ParentUserId == parentId && l.IsActive
            join p in db.UserProfiles.AsNoTracking() on l.StudentUserId equals p.UserId
            orderby l.CreatedAtUtc
            select new { l.StudentUserId, p.FullName, p.Gender, p.DateOfBirth, l.Relationship }
        ).ToListAsync(ct);

        if (kids.Count == 0) return new GuardianDashboardDto([], 0, 0);

        var kidIds = kids.Select(k => k.StudentUserId).ToList();

        // حجوزات الأبناء التي أنشأها هذا الولي فقط (StudentId = الولي)، فلا يرى حجوزات ولي آخر.
        var rows = await (
            from b in db.Bookings.AsNoTracking()
            where b.StudentId == parentId && b.BeneficiaryId != null && kidIds.Contains(b.BeneficiaryId.Value)
                  && (b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.InProgress || b.Status == BookingStatus.Completed)
            join s in db.Subjects.AsNoTracking() on b.SubjectId equals s.Id
            join t in db.TeacherProfiles.AsNoTracking() on b.TeacherId equals t.UserId
            join n in db.LessonNotes.AsNoTracking() on b.Id equals n.BookingId into notes
            from n in notes.DefaultIfEmpty()
            select new
            {
                b.Id, Kid = b.BeneficiaryId!.Value, b.StartUtc, b.EndUtc, Subject = s.NameAr, Teacher = t.DisplayName,
                b.Mode, b.Status, Summary = n != null ? n.Summary : null, Homework = n != null ? n.Homework : null,
                NoteAt = n != null ? (DateTime?)n.UpdatedAtUtc : null
            }
        ).ToListAsync(ct);

        static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);

        var children = new List<GuardianChildDto>();
        foreach (var k in kids)
        {
            var mine = rows.Where(r => r.Kid == k.StudentUserId).ToList();
            var done = mine.Where(r => r.Status == BookingStatus.Completed).ToList();
            var upcoming = mine.Where(r => r.Status != BookingStatus.Completed && r.EndUtc >= now).OrderBy(r => r.StartUtc).ToList();

            GuardianLessonDto Dto(DateTime s, DateTime e, Guid id, string subj, string teacher, LessonMode mode, BookingStatus st,
                string? summary, string? hw, DateTime? noteAt) =>
                new(id, Utc(s), Utc(e), subj, teacher, mode.ToString(), st.ToString(), summary, hw, noteAt is null ? null : Utc(noteAt.Value));

            children.Add(new GuardianChildDto(
                k.StudentUserId, k.FullName, k.Gender, k.DateOfBirth, k.Relationship,
                done.Count,
                Math.Round(done.Sum(r => (r.EndUtc - r.StartUtc).TotalHours), 1),
                upcoming.Count,
                done.Count(r => !string.IsNullOrWhiteSpace(r.Homework)),
                mine.Select(r => r.Teacher).Distinct().OrderBy(x => x).ToList(),
                upcoming.Take(UpcomingLimit).Select(r => Dto(r.StartUtc, r.EndUtc, r.Id, r.Subject, r.Teacher, r.Mode, r.Status, null, null, null)).ToList(),
                done.OrderByDescending(r => r.StartUtc).Take(RecentLimit)
                    .Select(r => Dto(r.StartUtc, r.EndUtc, r.Id, r.Subject, r.Teacher, r.Mode, r.Status, r.Summary, r.Homework, r.NoteAt)).ToList()));
        }

        return new GuardianDashboardDto(children, children.Sum(c => c.UpcomingCount), children.Sum(c => c.CompletedLessons));
    }
}
