using MediatR;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Bookings;

namespace Nibras.Application.Teachers;

/// <summary>مؤشر الالتزام (0..1) من آخر 90 يومًا: الحصص المكتملة مقابل إلغاءات المدرس وعدم ردّه على الطلبات. تُنعَّم بقيمة أولية فلا يُعاقَب الجديد.</summary>
public static class ReliabilityMath
{
    public const int WindowDays = 90;
    public const decimal PriorScore = 0.8m;
    public const decimal PriorWeight = 2m;

    public static decimal Score(int completed, int teacherCancelled, int noResponse)
    {
        var bad = teacherCancelled + noResponse;
        var s = (completed + PriorScore * PriorWeight) / (completed + bad + PriorWeight);
        return Math.Round(Math.Clamp(s, 0m, 1m), 4);
    }
}

public interface ITeacherReliability
{
    /// <summary>يعيد حساب المؤشر لكل المدرسين ويحفظه في ملفاتهم (يؤثر في ترتيب البحث). يعيد عدد الملفات المحدَّثة.</summary>
    Task<int> RecomputeAllAsync(CancellationToken ct);
}

public sealed record TeacherStats(int Completed, int CancelledByMe, int NoResponse, decimal Score);

public static class TeacherStatsLoader
{
    public static async Task<Dictionary<Guid, TeacherStats>> LoadAsync(IAppDbContext db, DateTime now, Guid? only, CancellationToken ct)
    {
        var since = now.AddDays(-ReliabilityMath.WindowDays);
        var bookings = db.Bookings.AsNoTracking().Where(b => b.CreatedAtUtc >= since);
        if (only is Guid id) bookings = bookings.Where(b => b.TeacherId == id);

        var main = await bookings.GroupBy(b => b.TeacherId).Select(g => new
        {
            TeacherId = g.Key,
            Completed = g.Count(b => b.Status == BookingStatus.Completed),
            Cancelled = g.Count(b => b.Status == BookingStatus.Cancelled && b.CancelledBy == b.TeacherId)
        }).ToListAsync(ct);

        // انتهت مهلة الطلب والمدرس لم يرد (وليس الطالب لم يدفع)
        var noResp = await (from h in db.BookingStatusHistory.AsNoTracking()
                            join b in bookings on h.BookingId equals b.Id
                            where h.NewStatus == BookingStatus.Expired && h.OldStatus == BookingStatus.PendingTeacherApproval
                            group b by b.TeacherId into g
                            select new { TeacherId = g.Key, N = g.Count() }).ToDictionaryAsync(x => x.TeacherId, x => x.N, ct);

        var result = new Dictionary<Guid, TeacherStats>();
        foreach (var m in main)
        {
            var n = noResp.GetValueOrDefault(m.TeacherId);
            result[m.TeacherId] = new(m.Completed, m.Cancelled, n, ReliabilityMath.Score(m.Completed, m.Cancelled, n));
        }
        foreach (var (tid, n) in noResp.Where(kv => !result.ContainsKey(kv.Key)))
            result[tid] = new(0, 0, n, ReliabilityMath.Score(0, 0, n));
        return result;
    }
}

public sealed class TeacherReliability(IAppDbContext db, TimeProvider clock) : ITeacherReliability
{
    public async Task<int> RecomputeAllAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var stats = await TeacherStatsLoader.LoadAsync(db, now, null, ct);

        var profiles = await db.TeacherProfiles.ToListAsync(ct);
        var changed = 0;
        foreach (var p in profiles)
        {
            decimal? target = stats.TryGetValue(p.UserId, out var s) ? s.Score : null; // بلا حجوزات حديثة: محايد (null)
            if (p.ReliabilityScore == target) continue;
            p.ReliabilityScore = target;
            changed++;
        }
        if (changed > 0) await db.SaveChangesAsync(ct);
        return changed;
    }
}

// ───── ما يراه المدرس عن جودة أدائه ─────

public sealed record TeacherQualityDto(
    int WindowDays, int Completed, int CancelledByMe, int NoResponse, decimal Score, string Level,
    decimal? RatingAverage, int RatingCount, string Tip);

public sealed record GetMyTeacherQualityQuery : IRequest<TeacherQualityDto>;

internal sealed class GetMyTeacherQualityHandler(IAppDbContext db, ICurrentUser current, TimeProvider clock)
    : IRequestHandler<GetMyTeacherQualityQuery, TeacherQualityDto>
{
    public async Task<TeacherQualityDto> Handle(GetMyTeacherQualityQuery q, CancellationToken ct)
    {
        var id = current.UserId ?? throw AppException.Unauthenticated();
        var stats = await TeacherStatsLoader.LoadAsync(db, clock.GetUtcNow().UtcDateTime, id, ct);
        var s = stats.GetValueOrDefault(id) ?? new TeacherStats(0, 0, 0, ReliabilityMath.PriorScore);
        var p = await db.TeacherProfiles.AsNoTracking().Where(t => t.UserId == id)
            .Select(t => new { t.RatingAverage, t.RatingCount }).FirstOrDefaultAsync(ct);

        var level = s.Score >= 0.9m ? "Excellent" : s.Score >= 0.7m ? "Good" : "NeedsWork";
        var tip = s.CancelledByMe + s.NoResponse == 0
            ? "التزامك ممتاز. استمر على الرد السريع وحضور الحصص ليبقى ترتيبك متقدمًا."
            : "إلغاء الحصص وعدم الرد على الطلبات يخفضان ترتيبك في البحث. ارفض الطلب بدل تجاهله، وعدّل توفرك قبل أن يحجز الطلاب.";
        return new(ReliabilityMath.WindowDays, s.Completed, s.CancelledByMe, s.NoResponse, s.Score, level, p?.RatingAverage, p?.RatingCount ?? 0, tip);
    }
}
