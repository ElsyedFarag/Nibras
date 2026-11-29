using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Bookings;
using Nibras.Application.Common;
using Nibras.Domain.Bookings;
using Nibras.Domain.Common;
using Nibras.Domain.Identity;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Teachers;

// ───────── DTOs العامة (FR-SRCH-02): لا عناوين ولا جوالات ولا بريد ولا مستندات ولا اسم قانوني ولا حالة مراجعة ─────────

public sealed record SubjectRefDto(int SubjectId, string NameAr, string NameEn);

public sealed record TeacherCardDto(
    Guid Id, string DisplayName, string BioExcerpt, Gender? Gender, LessonMode Modes,
    IReadOnlyList<SubjectRefDto> Subjects, decimal? MinPrice, string Currency,
    decimal? RatingAverage, int RatingCount, bool IsVerified, DateTime? NextAvailableUtc = null, bool HasAvatar = false);

public sealed record PublicOfferDto(
    int SubjectId, string SubjectNameAr, string SubjectNameEn, int StageId, string StageNameAr,
    LessonMode Mode, decimal Price, string Currency, int DurationMinutes);

public sealed record PublicServiceAreaDto(int CityId, int DistrictId, string DistrictNameAr, decimal TravelFee);

public sealed record TeacherPublicDto(
    Guid Id, string DisplayName, string Bio, string Experience, IReadOnlyList<string> Languages,
    Gender? Gender, LessonMode Modes, IReadOnlyList<PublicOfferDto> Offers, IReadOnlyList<PublicServiceAreaDto> ServiceAreas,
    decimal? RatingAverage, int RatingCount, bool IsVerified, bool HasAvatar = false);

public enum TeacherSort { Relevance = 1, PriceAsc = 2, PriceDesc = 3, RatingDesc = 4, NearestAvailability = 5 }

// ───────────────────────── البحث (FR-SRCH-01/03/04) ─────────────────────────

public sealed record SearchTeachersQuery(
    int? SubjectId, int? StageId, int? CityId, int? DistrictId, LessonMode? Mode,
    decimal? MinPrice, decimal? MaxPrice, decimal? MinRating, Gender? TeacherGender,
    TeacherSort? Sort, int? Page, int? PageSize,
    bool? AvailableOnly = null, DateOnly? AvailableFrom = null, DateOnly? AvailableTo = null,
    string? Q = null, string? Language = null) : IRequest<PagedResult<TeacherCardDto>>;

public sealed class SearchTeachersValidator : AbstractValidator<SearchTeachersQuery>
{
    public SearchTeachersValidator()
    {
        RuleFor(x => x.Mode).Must(m => m is null or LessonMode.Home or LessonMode.Online)
            .WithMessage("اختر نمط الحصة: منزلي أو عن بُعد.");
        RuleFor(x => x.MinPrice).GreaterThanOrEqualTo(0).When(x => x.MinPrice.HasValue);
        RuleFor(x => x.MaxPrice).GreaterThanOrEqualTo(0).When(x => x.MaxPrice.HasValue);
        RuleFor(x => x).Must(x => x.MinPrice is null || x.MaxPrice is null || x.MinPrice <= x.MaxPrice)
            .OverridePropertyName("minPrice").WithMessage("الحد الأدنى للسعر أكبر من الأقصى.");
        RuleFor(x => x.MinRating).InclusiveBetween(0, 5).When(x => x.MinRating.HasValue);
        RuleFor(x => x.TeacherGender).IsInEnum().When(x => x.TeacherGender.HasValue);
        RuleFor(x => x.Sort).IsInEnum().When(x => x.Sort.HasValue);
        RuleFor(x => x).Must(x => x.AvailableFrom is null || x.AvailableTo is null || x.AvailableFrom <= x.AvailableTo)
            .OverridePropertyName("availableFrom").WithMessage("بداية فترة التوفر بعد نهايتها.");
        RuleFor(x => x.Q).MaximumLength(60).WithMessage("نص البحث طويل (60 حرفًا كحد أقصى).");
        RuleFor(x => x.Language).Matches("^[A-Za-z]{2,3}$").When(x => !string.IsNullOrWhiteSpace(x.Language))
            .WithMessage("رمز اللغة غير صالح (مثل ar أو en).");
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1).When(x => x.Page.HasValue);
        RuleFor(x => x.PageSize).InclusiveBetween(1, Paging.MaxPageSize).When(x => x.PageSize.HasValue);
        RuleFor(x => x).Must(x => x.Mode != LessonMode.Online || (x.CityId is null && x.DistrictId is null))
            .OverridePropertyName("mode").WithMessage("فلاتر المدينة والحي خاصة بالدروس المنزلية.");
    }
}

internal sealed class SearchTeachersHandler(
    IAppDbContext db, IOptions<SearchRankingOptions> ranking, IOptions<BookingOptions> booking, TimeProvider clock)
    : IRequestHandler<SearchTeachersQuery, PagedResult<TeacherCardDto>>
{
    public async Task<PagedResult<TeacherCardDto>> Handle(SearchTeachersQuery q, CancellationToken ct)
    {
        var (page, size) = Paging.Normalize(q.Page, q.PageSize);

        // العروض المطابقة للتصفية
        var offers = db.TeacherSubjects.AsNoTracking().AsQueryable();
        if (q.SubjectId is int sid) offers = offers.Where(o => o.SubjectId == sid);
        if (q.StageId is int stid) offers = offers.Where(o => o.StageId == stid);
        if (q.Mode is LessonMode mode) offers = offers.Where(o => (o.Mode & mode) != 0);
        if (q.MinPrice is decimal minP) offers = offers.Where(o => o.Price >= minP);
        if (q.MaxPrice is decimal maxP) offers = offers.Where(o => o.Price <= maxP);

        // المعتمد والمنشور فقط (FR-TCH-06)
        var teachers = db.TeacherProfiles.AsNoTracking()
            .Where(t => t.VerificationStatus == TeacherVerificationStatus.Approved && t.IsPublished
                        && !db.Users.Any(u => u.Id == t.UserId && u.IsSuspended)); // الموقوف لا يظهر في البحث

        // المدينة/الحي تخص الدروس المنزلية: عرض منزلي + منطقة خدمة فعّالة
        if (q.CityId is not null || q.DistrictId is not null)
        {
            var areas = db.TeacherServiceAreas.AsNoTracking().Where(a => a.IsActive);
            if (q.CityId is int cid) areas = areas.Where(a => a.CityId == cid);
            if (q.DistrictId is int did) areas = areas.Where(a => a.DistrictId == did);

            offers = offers.Where(o => (o.Mode & LessonMode.Home) != 0);
            teachers = teachers.Where(t => areas.Any(a => a.TeacherId == t.UserId));
        }

        teachers = teachers.Where(t => offers.Any(o => o.TeacherId == t.UserId));

        // التوفر (FR-SRCH-01/03): فترات مفتوحة تبدأ بعد الحد الأدنى للمهلة، بنفس شرط واجهة التوفر العامة،
        // ويحترم النمط المطلوب؛ ومع فلتر المدينة/الحي تُحصر بالفترات المنزلية. التواريخ بتوقيت الرياض.
        var now = clock.GetUtcNow().UtcDateTime;
        var lower = now.AddHours(booking.Value.MinLeadHours);
        if (q.AvailableFrom is DateOnly fromDate)
        {
            var fromUtc = Riyadh.ToUtc(fromDate, TimeOnly.MinValue);
            if (fromUtc > lower) lower = fromUtc;
        }
        var slots = db.AvailabilitySlots.AsNoTracking().Where(s => s.Status == SlotStatus.Open && s.StartUtc >= lower);
        if (q.AvailableTo is DateOnly toDate)
        {
            var upper = Riyadh.ToUtc(toDate.AddDays(1), TimeOnly.MinValue);
            slots = slots.Where(s => s.StartUtc < upper);
        }
        if (q.Mode is LessonMode slotMode) slots = slots.Where(s => (s.Mode & slotMode) != 0);
        if (q.CityId is not null || q.DistrictId is not null) slots = slots.Where(s => (s.Mode & LessonMode.Home) != 0);

        var filterByAvailability = q.AvailableOnly == true || q.AvailableFrom is not null || q.AvailableTo is not null;
        if (filterByAvailability)
            teachers = teachers.Where(t => slots.Any(s => s.TeacherId == t.UserId));

        // بحث نصي: الاسم أو النبذة أو اسم أي مادة يدرّسها المدرس
        var text = q.Q?.Trim();
        if (!string.IsNullOrEmpty(text))
        {
            var subjectIds = db.Subjects.AsNoTracking().Where(s => s.NameAr.Contains(text) || s.NameEn.Contains(text)).Select(s => s.Id);
            teachers = teachers.Where(t => t.DisplayName.Contains(text) || t.Bio.Contains(text)
                || db.TeacherSubjects.Any(o => o.TeacherId == t.UserId && subjectIds.Contains(o.SubjectId)));
        }

        // لغة التدريس (الحقل قائمة مفصولة بفواصل)
        var lang = q.Language?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(lang))
            teachers = teachers.Where(t => ("," + t.Languages.ToLower() + ",").Contains("," + lang + ","));

        if (q.TeacherGender is Gender g)
            teachers = teachers.Where(t => db.UserProfiles.Any(u => u.UserId == t.UserId && u.Gender == g));
        if (q.MinRating is decimal minR)
            teachers = teachers.Where(t => t.RatingAverage >= minR);

        var total = await teachers.CountAsync(ct);

        // الترتيب: ثابت عبر الصفحات بفضل ThenBy على المعرّف (FR-SRCH-03)
        var r = ranking.Value;
        var prior = r.PriorMean; var minVotes = r.MinVotes;
        var wRating = r.WeightRating; var wRel = r.WeightReliability; var neutral = r.NeutralReliability;

        IOrderedQueryable<TeacherProfile> ordered = (q.Sort ?? TeacherSort.Relevance) switch
        {
            TeacherSort.PriceAsc => teachers
                .OrderBy(t => offers.Where(o => o.TeacherId == t.UserId).Min(o => (decimal?)o.Price))
                .ThenBy(t => t.UserId),
            TeacherSort.PriceDesc => teachers
                .OrderByDescending(t => offers.Where(o => o.TeacherId == t.UserId).Min(o => (decimal?)o.Price))
                .ThenBy(t => t.UserId),
            TeacherSort.NearestAvailability => teachers
                .OrderBy(t => slots.Any(s => s.TeacherId == t.UserId) ? 0 : 1) // من لا توفر له أخيرًا
                .ThenBy(t => slots.Where(s => s.TeacherId == t.UserId).Min(s => (DateTime?)s.StartUtc))
                .ThenBy(t => t.UserId),
            TeacherSort.RatingDesc => teachers
                .OrderByDescending(t => t.RatingAverage ?? 0m)
                .ThenByDescending(t => t.RatingCount)
                .ThenBy(t => t.UserId),
            _ => teachers
                .OrderByDescending(t =>
                    wRating * ((t.RatingCount * (t.RatingAverage ?? prior) + minVotes * prior) / (t.RatingCount + minVotes))
                    + wRel * (t.ReliabilityScore ?? neutral))
                .ThenBy(t => t.UserId)
        };

        var rows = await ordered
            .Skip((page - 1) * size).Take(size)
            .Select(t => new
            {
                t.UserId, t.DisplayName, t.Bio, t.LessonModes, t.RatingAverage, t.RatingCount,
                Gender = db.UserProfiles.Where(u => u.UserId == t.UserId).Select(u => (Gender?)u.Gender).FirstOrDefault(),
                HasAvatar = db.UserProfiles.Any(u => u.UserId == t.UserId && u.AvatarFileId != null),
                MinPrice = offers.Where(o => o.TeacherId == t.UserId).Min(o => (decimal?)o.Price),
                NextAvailable = slots.Where(s => s.TeacherId == t.UserId).Min(s => (DateTime?)s.StartUtc)
            })
            .ToListAsync(ct);

        var ids = rows.Select(x => x.UserId).ToList();
        var subjectRows = await (from o in db.TeacherSubjects.AsNoTracking()
                                 where ids.Contains(o.TeacherId)
                                 join s in db.Subjects.AsNoTracking() on o.SubjectId equals s.Id
                                 select new { o.TeacherId, s.Id, s.NameAr, s.NameEn }).Distinct().ToListAsync(ct);

        var items = rows.Select(x => new TeacherCardDto(
            x.UserId, x.DisplayName, Excerpt(x.Bio), x.Gender, x.LessonModes,
            subjectRows.Where(s => s.TeacherId == x.UserId)
                .OrderBy(s => s.NameAr).Select(s => new SubjectRefDto(s.Id, s.NameAr, s.NameEn)).ToList(),
            x.MinPrice, Money.Sar, x.RatingAverage, x.RatingCount, IsVerified: true,
            NextAvailableUtc: x.NextAvailable is DateTime next ? DateTime.SpecifyKind(next, DateTimeKind.Utc) : null,
            HasAvatar: x.HasAvatar)).ToList();

        return new PagedResult<TeacherCardDto>(items, page, size, total);
    }

    private static string Excerpt(string bio) => bio.Length <= 200 ? bio : bio[..200].TrimEnd() + "…";
}

// ───────────────────────── الملف العام (GET /teachers/{id}) ─────────────────────────

public sealed record GetTeacherPublicQuery(Guid Id) : IRequest<TeacherPublicDto>;

internal sealed class GetTeacherPublicHandler(IAppDbContext db) : IRequestHandler<GetTeacherPublicQuery, TeacherPublicDto>
{
    public async Task<TeacherPublicDto> Handle(GetTeacherPublicQuery q, CancellationToken ct)
    {
        // غير المعتمد/غير المنشور يظهر كغير موجود (لا تسريب لوجوده)
        var t = await db.TeacherProfiles.AsNoTracking()
                    .FirstOrDefaultAsync(x => x.UserId == q.Id
                        && x.VerificationStatus == TeacherVerificationStatus.Approved && x.IsPublished
                        && !db.Users.Any(u => u.Id == x.UserId && u.IsSuspended), ct)
                ?? throw AppException.NotFound();

        var gp = await db.UserProfiles.AsNoTracking().Where(u => u.UserId == t.UserId)
            .Select(u => new { u.Gender, Has = u.AvatarFileId != null }).FirstOrDefaultAsync(ct);
        Gender? gender = gp?.Gender;

        var offers = await (from o in db.TeacherSubjects.AsNoTracking()
                            where o.TeacherId == t.UserId
                            join s in db.Subjects.AsNoTracking() on o.SubjectId equals s.Id
                            join g in db.EducationStages.AsNoTracking() on o.StageId equals g.Id
                            orderby s.NameAr, g.SortOrder, o.Mode
                            select new PublicOfferDto(s.Id, s.NameAr, s.NameEn, g.Id, g.NameAr,
                                o.Mode, o.Price, Money.Sar, o.DurationMinutes)).ToListAsync(ct);

        var areas = (await TeacherViews.AreasAsync(db, t.UserId, activeOnly: true, ct))
            .Select(a => new PublicServiceAreaDto(a.CityId, a.DistrictId, a.DistrictNameAr, a.TravelFee)).ToList();

        return new TeacherPublicDto(
            t.UserId, t.DisplayName, t.Bio, t.Experience, TeacherViews.SplitLanguages(t.Languages),
            gender, t.LessonModes, offers, areas, t.RatingAverage, t.RatingCount, IsVerified: true, HasAvatar: gp?.Has ?? false);
    }
}
