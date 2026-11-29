using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Bookings;
using Nibras.Domain.Bookings;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Admin;

// تحليلات الإدارة لفترة (افتراضيًا آخر 30 يومًا بتوقيت الرياض): حجوزات، إيراد المنصة، مدرسون نشطون، نسبة الإلغاء، والأحياء الأعلى طلبًا.
// أرقام تجميعية فقط، بلا بيانات شخصية.

public sealed record AnalyticsStatusDto(string Status, int Count);
public sealed record AnalyticsDayDto(DateOnly Date, int Bookings, int Completed);
public sealed record AnalyticsDistrictDto(int DistrictId, string DistrictNameAr, int Bookings, int Completed);

public sealed record AnalyticsDto(
    DateOnly From, DateOnly To, int TotalBookings, int Completed, int Cancelled, decimal CancellationRate,
    int ActiveTeachers, decimal GrossAmount, decimal CommissionAmount, decimal AverageBookingValue,
    IReadOnlyList<AnalyticsStatusDto> ByStatus, IReadOnlyList<AnalyticsDayDto> Daily, IReadOnlyList<AnalyticsDistrictDto> TopDistricts);

public sealed record GetAnalyticsQuery(DateOnly? From, DateOnly? To) : IRequest<AnalyticsDto>;

public sealed class GetAnalyticsValidator : AbstractValidator<GetAnalyticsQuery>
{
    public GetAnalyticsValidator()
    {
        RuleFor(x => x).Must(x => x.From is null || x.To is null || x.From <= x.To)
            .OverridePropertyName("from").WithMessage("بداية الفترة بعد نهايتها.");
        RuleFor(x => x).Must(x => x.From is null || x.To is null || x.To.Value.DayNumber - x.From.Value.DayNumber <= 366)
            .OverridePropertyName("to").WithMessage("الفترة القصوى 366 يومًا.");
    }
}

internal sealed class GetAnalyticsHandler(IAppDbContext db, TimeProvider clock) : IRequestHandler<GetAnalyticsQuery, AnalyticsDto>
{
    public async Task<AnalyticsDto> Handle(GetAnalyticsQuery q, CancellationToken ct)
    {
        var today = Riyadh.TodayLocal(clock.GetUtcNow().UtcDateTime);
        var to = q.To ?? today;
        var from = q.From ?? to.AddDays(-29);
        var fromUtc = Riyadh.ToUtc(from, TimeOnly.MinValue);
        var toUtc = Riyadh.ToUtc(to.AddDays(1), TimeOnly.MinValue);

        // الحجوزات حسب موعد الحصة؛ المنتهية الصلاحية والمرفوضة لا تدخل الإجمالي (لم تصبح حجزًا فعليًا)
        var inRange = db.Bookings.AsNoTracking().Where(b => b.StartUtc >= fromUtc && b.StartUtc < toUtc
            && b.Status != BookingStatus.Expired && b.Status != BookingStatus.Rejected);

        var rows = await inRange.Select(b => new { b.StartUtc, b.Status, b.TeacherId, b.Mode, b.AddressId })
            .Take(50_000).ToListAsync(ct);

        var total = rows.Count;
        var completed = rows.Count(r => r.Status == BookingStatus.Completed);
        var cancelled = rows.Count(r => r.Status == BookingStatus.Cancelled);
        var activeTeachers = rows.Where(r => r.Status == BookingStatus.Completed).Select(r => r.TeacherId).Distinct().Count();

        var byStatus = rows.GroupBy(r => r.Status).OrderBy(g => g.Key)
            .Select(g => new AnalyticsStatusDto(g.Key.ToString(), g.Count())).ToList();

        var byDay = rows.GroupBy(r => Riyadh.TodayLocal(r.StartUtc)).ToDictionary(g => g.Key);
        var daily = new List<AnalyticsDayDto>();
        for (var d = from; d <= to; d = d.AddDays(1))
            daily.Add(byDay.TryGetValue(d, out var g)
                ? new AnalyticsDayDto(d, g.Count(), g.Count(x => x.Status == BookingStatus.Completed))
                : new AnalyticsDayDto(d, 0, 0));

        // الإيراد المعترف به فعلًا (عمولة معترف بها) في الفترة نفسها
        var money = await db.CommissionTransactions.AsNoTracking()
            .Where(c => c.RecognizedAtUtc >= fromUtc && c.RecognizedAtUtc < toUtc)
            .GroupBy(_ => 1).Select(g => new { Gross = g.Sum(c => c.GrossAmount), Commission = g.Sum(c => c.CommissionAmount), Count = g.Count() })
            .FirstOrDefaultAsync(ct);
        var gross = money?.Gross ?? 0m;
        var commission = money?.Commission ?? 0m;
        var average = money is { Count: > 0 } ? Math.Round(gross / money.Count, 2) : 0m;

        // الأحياء: للحصص المنزلية فقط (للأونلاين لا حي)
        var addressIds = rows.Where(r => r.Mode == LessonMode.Home && r.AddressId != null).Select(r => r.AddressId!.Value).Distinct().ToList();
        var addressDistrict = addressIds.Count == 0
            ? new Dictionary<Guid, int>()
            : await db.StudentAddresses.AsNoTracking().Where(a => addressIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.DistrictId, ct);
        var perDistrict = rows.Where(r => r.AddressId != null && addressDistrict.ContainsKey(r.AddressId.Value))
            .GroupBy(r => addressDistrict[r.AddressId!.Value])
            .Select(g => new { DistrictId = g.Key, Bookings = g.Count(), Completed = g.Count(x => x.Status == BookingStatus.Completed) })
            .OrderByDescending(x => x.Bookings).ThenBy(x => x.DistrictId).Take(10).ToList();
        var ids = perDistrict.Select(x => x.DistrictId).ToList();
        var names = ids.Count == 0 ? new Dictionary<int, string>()
            : await db.Districts.AsNoTracking().Where(d => ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.NameAr, ct);
        var top = perDistrict.Select(x => new AnalyticsDistrictDto(x.DistrictId, names.GetValueOrDefault(x.DistrictId, "—"), x.Bookings, x.Completed)).ToList();

        var rate = total == 0 ? 0m : Math.Round((decimal)cancelled / total, 4);
        return new AnalyticsDto(from, to, total, completed, cancelled, rate, activeTeachers, gross, commission, average, byStatus, daily, top);
    }
}
