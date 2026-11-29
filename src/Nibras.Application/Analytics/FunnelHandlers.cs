using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Bookings;
using Nibras.Domain.Analytics;
using Nibras.Domain.Bookings;

namespace Nibras.Application.Analytics;

// تحليلات تحترم الخصوصية: عدّادات يومية مجهولة لقمع الاستخدام، بلا معرّف مستخدم ولا IP ولا كوكي (انظر AnalyticsCounter).

public static class FunnelEvents
{
    public const string Visit = "visit", Search = "search", TeacherView = "teacher_view", BookingStart = "booking_start";
    public static readonly IReadOnlySet<string> Allowed = new HashSet<string> { Visit, Search, TeacherView, BookingStart };
}

public sealed record TrackEventCommand(string Event) : IRequest;

public sealed class TrackEventValidator : AbstractValidator<TrackEventCommand>
{
    public TrackEventValidator() => RuleFor(x => x.Event).Must(e => e is not null && FunnelEvents.Allowed.Contains(e)).WithMessage("حدث غير معروف.");
}

internal sealed class TrackEventHandler(IAppDbContext db, TimeProvider clock) : IRequestHandler<TrackEventCommand>
{
    public async Task Handle(TrackEventCommand c, CancellationToken ct)
    {
        var day = Riyadh.TodayLocal(clock.GetUtcNow().UtcDateTime);
        // زيادة ذرّية؛ إن لم يوجد السجل ننشئه، وعند سباق إنشاء متزامن نعيد الزيادة
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var n = await db.AnalyticsCounters.Where(x => x.Day == day && x.Event == c.Event)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Count, x => x.Count + 1), ct);
            if (n > 0) return;
            AnalyticsCounter? row = null;
            try
            {
                row = new AnalyticsCounter { Day = day, Event = c.Event, Count = 1 };
                db.AnalyticsCounters.Add(row);
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateException)
            {
                // سباق إنشاء متزامن: Remove على كيان Added يفصله عن المتتبّع، ثم نعيد الزيادة
                if (row is not null) db.AnalyticsCounters.Remove(row);
            }
        }
    }
}

public sealed record FunnelStepDto(string Key, string Label, long Count, decimal? RateFromPrevious);
public sealed record FunnelDto(DateOnly From, DateOnly To, IReadOnlyList<FunnelStepDto> Steps, decimal? OverallRate);

public sealed record GetFunnelQuery(DateOnly? From, DateOnly? To) : IRequest<FunnelDto>;

public sealed class GetFunnelValidator : AbstractValidator<GetFunnelQuery>
{
    public GetFunnelValidator()
    {
        RuleFor(x => x).Must(x => x.From is null || x.To is null || x.From <= x.To).WithMessage("تاريخ البداية بعد النهاية.");
        RuleFor(x => x).Must(x => x.From is null || x.To is null || x.To.Value.DayNumber - x.From.Value.DayNumber <= 366).WithMessage("الفترة أطول من سنة.");
    }
}

internal sealed class GetFunnelHandler(IAppDbContext db, TimeProvider clock) : IRequestHandler<GetFunnelQuery, FunnelDto>
{
    public async Task<FunnelDto> Handle(GetFunnelQuery q, CancellationToken ct)
    {
        var today = Riyadh.TodayLocal(clock.GetUtcNow().UtcDateTime);
        var to = q.To ?? today;
        var from = q.From ?? to.AddDays(-29);

        var counters = await db.AnalyticsCounters.AsNoTracking().Where(x => x.Day >= from && x.Day <= to)
            .GroupBy(x => x.Event).Select(g => new { Event = g.Key, Total = g.Sum(x => x.Count) }).ToListAsync(ct);
        long Of(string e) => counters.FirstOrDefault(x => x.Event == e)?.Total ?? 0;

        // الحجوزات الفعلية من قاعدة البيانات (تُنشأ في الفترة): أُنشئت، ثم أُكّدت بعد القبول والدفع
        var fromUtc = Riyadh.ToUtc(from, TimeOnly.MinValue);
        var toUtc = Riyadh.ToUtc(to.AddDays(1), TimeOnly.MinValue);
        var inRange = db.Bookings.AsNoTracking().Where(b => b.CreatedAtUtc >= fromUtc && b.CreatedAtUtc < toUtc);
        var created = await inRange.LongCountAsync(ct);
        var confirmed = await inRange.LongCountAsync(b => b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.InProgress
            || b.Status == BookingStatus.Completed || b.Status == BookingStatus.Disputed, ct);

        (string, string, long)[] raw =
        [
            (FunnelEvents.Visit, "زيارات (جلسات)", Of(FunnelEvents.Visit)),
            (FunnelEvents.Search, "جلسات بحثت عن مدرس", Of(FunnelEvents.Search)),
            (FunnelEvents.TeacherView, "جلسات فتحت صفحة مدرس", Of(FunnelEvents.TeacherView)),
            (FunnelEvents.BookingStart, "جلسات بدأت الحجز", Of(FunnelEvents.BookingStart)),
            ("booking_created", "طلبات حجز أُنشئت", created),
            ("booking_confirmed", "حجوزات مؤكدة ومدفوعة", confirmed),
        ];

        var steps = new List<FunnelStepDto>();
        for (var i = 0; i < raw.Length; i++)
        {
            var rate = i > 0 && raw[i - 1].Item3 > 0 ? Math.Round((decimal)raw[i].Item3 / raw[i - 1].Item3, 4) : (decimal?)null;
            steps.Add(new FunnelStepDto(raw[i].Item1, raw[i].Item2, raw[i].Item3, rate));
        }
        var overall = raw[0].Item3 > 0 ? Math.Round((decimal)raw[^1].Item3 / raw[0].Item3, 4) : (decimal?)null;
        return new FunnelDto(from, to, steps, overall);
    }
}
