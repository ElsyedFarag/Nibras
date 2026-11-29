using MediatR;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Application.Teachers;
using Nibras.Domain.Teachers;

namespace Nibras.Api.Seo;

public static class SeoEndpoints
{
    /// <summary>تُفعَّل فقط حين يُخدَّم index.html من نفس الأصل. تُسجَّل قبل fallback فتأخذ الأولوية على index.html العادي.</summary>
    public static void Map(WebApplication app, string indexPath)
    {
        string? template = null;
        string Template() => template ??= File.ReadAllText(indexPath);
        string Base(HttpContext c) => SeoPages.BaseUrl(app.Configuration["Seo:PublicBaseUrl"], c.Request.Scheme, c.Request.Host.Value ?? "");

        static IResult Html(string html, int status = 200) =>
            Results.Content(html, "text/html; charset=utf-8", statusCode: status);

        void Cache(HttpContext c, int seconds) => c.Response.Headers.CacheControl = $"public, max-age={seconds}";

        foreach (var (path, meta) in SeoPages.Static)
            app.MapGet(path, (HttpContext c) => { Cache(c, 300); return Html(SeoPages.Inject(Template(), meta, Base(c))); }).AllowAnonymous();

        app.MapGet("/teachers/{id:guid}", async (Guid id, HttpContext c, ISender mediator, CancellationToken ct) =>
        {
            try
            {
                var t = await mediator.Send(new GetTeacherPublicQuery(id), ct);
                Cache(c, 300);
                return Html(SeoPages.Inject(Template(), SeoPages.ForTeacher(t, Base(c)), Base(c)));
            }
            catch (AppException ex) when (ex.StatusCode == 404)
            {
                // غير موجود/غير منشور: تطبيق الواجهة يعرض «غير موجود»، والزاحف يتلقى 404 ولا يُفهرس
                var gone = new SeoMeta("المدرس غير موجود — نبراس", "هذه الصفحة غير متاحة.", $"/teachers/{id}", NoIndex: true);
                return Html(SeoPages.Inject(Template(), gone, Base(c)), 404);
            }
        }).AllowAnonymous();

        // صفحات الهبوط: /tutors/{مادة} و/tutors/{مادة}/{مدينة}
        async Task<IResult> Landing(int subjectId, int? cityId, HttpContext c, IAppDbContext db, ISender mediator, CancellationToken ct)
        {
            var subject = await db.Subjects.AsNoTracking().Where(x => x.Id == subjectId && x.IsActive).Select(x => x.NameAr).FirstOrDefaultAsync(ct);
            string? city = null;
            if (cityId is int cid)
                city = await db.Cities.AsNoTracking().Where(x => x.Id == cid && x.IsActive).Select(x => x.NameAr).FirstOrDefaultAsync(ct);
            if (subject is null || (cityId is not null && city is null))
            {
                var gone = new SeoMeta("الصفحة غير موجودة — نبراس", "هذه الصفحة غير متاحة.", c.Request.Path, NoIndex: true);
                return Html(SeoPages.Inject(Template(), gone, Base(c)), 404);
            }

            var r = await mediator.Send(new SearchTeachersQuery(subjectId, null, cityId, null, null, null, null, null, null, TeacherSort.RatingDesc, 1, 12), ct);
            Cache(c, 600);
            return Html(SeoPages.Inject(Template(), SeoPages.ForLanding(subject, city, subjectId, cityId, r.Items, r.TotalCount, Base(c)), Base(c)));
        }
        app.MapGet("/tutors/{subjectId:int}", (int subjectId, HttpContext c, IAppDbContext db, ISender m, CancellationToken ct) => Landing(subjectId, null, c, db, m, ct)).AllowAnonymous();
        app.MapGet("/tutors/{subjectId:int}/{cityId:int}", (int subjectId, int cityId, HttpContext c, IAppDbContext db, ISender m, CancellationToken ct) => Landing(subjectId, cityId, c, db, m, ct)).AllowAnonymous();

        app.MapGet("/sitemap.xml", async (HttpContext c, IAppDbContext db, CancellationToken ct) =>
        {
            var ids = await db.TeacherProfiles.AsNoTracking()
                .Where(t => t.VerificationStatus == TeacherVerificationStatus.Approved && t.IsPublished
                            && !db.Users.Any(u => u.Id == t.UserId && u.IsSuspended))
                .OrderBy(t => t.UserId).Select(t => t.UserId).Take(5000).ToListAsync(ct);
            // صفحات الهبوط: مواد لها مدرسون معتمدون، ومواد×مدن لها مدرس بعرض منزلي ومنطقة خدمة فعّالة
            var live = db.TeacherProfiles.AsNoTracking()
                .Where(t => t.VerificationStatus == TeacherVerificationStatus.Approved && t.IsPublished
                            && !db.Users.Any(u => u.Id == t.UserId && u.IsSuspended));
            var subjectsLive = await (from o in db.TeacherSubjects.AsNoTracking()
                                      join t in live on o.TeacherId equals t.UserId
                                      join s in db.Subjects.AsNoTracking() on o.SubjectId equals s.Id
                                      where s.IsActive
                                      select o.SubjectId).Distinct().OrderBy(x => x).Take(300).ToListAsync(ct);
            var pairs = await (from o in db.TeacherSubjects.AsNoTracking()
                               join t in live on o.TeacherId equals t.UserId
                               join a in db.TeacherServiceAreas.AsNoTracking() on o.TeacherId equals a.TeacherId
                               join ci in db.Cities.AsNoTracking() on a.CityId equals ci.Id
                               join s in db.Subjects.AsNoTracking() on o.SubjectId equals s.Id
                               where a.IsActive && ci.IsActive && s.IsActive && (o.Mode & LessonMode.Home) != 0
                               select new { o.SubjectId, a.CityId }).Distinct().OrderBy(x => x.SubjectId).ThenBy(x => x.CityId).Take(1000).ToListAsync(ct);
            var landings = subjectsLive.Select(x => (x, (int?)null)).Concat(pairs.Select(x => (x.SubjectId, (int?)x.CityId))).ToList();
            Cache(c, 3600);
            return Results.Content(SeoPages.Sitemap(Base(c), ids, landings), "application/xml; charset=utf-8");
        }).AllowAnonymous();

        app.MapGet("/robots.txt", (HttpContext c) => { Cache(c, 3600); return Results.Content(SeoPages.Robots(Base(c)), "text/plain; charset=utf-8"); }).AllowAnonymous();
    }
}
