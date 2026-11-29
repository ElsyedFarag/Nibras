using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Common;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Teachers;

internal static class TeacherGuard
{
    public static async Task<TeacherProfile> LoadAsync(IAppDbContext db, ICurrentUser current, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        return await db.TeacherProfiles.FirstOrDefaultAsync(p => p.UserId == userId, ct)
               ?? throw AppException.NotFound("لم يُنشأ ملف المدرس بعد.");
    }

    public static AppException Locked(TeacherProfile p) =>
        AppException.Of(409, ErrorCodes.InvalidStateTransition,
            p.VerificationStatus == TeacherVerificationStatus.Suspended
                ? "الحساب موقوف. تواصل مع الدعم."
                : "الملف قيد المراجعة ولا يمكن تعديله الآن.");
}

// ───────────────────────── عرض ملفي ─────────────────────────

public sealed record GetMyTeacherProfileQuery : IRequest<MyTeacherProfileDto>;

internal sealed class GetMyTeacherProfileHandler(IAppDbContext db, ICurrentUser current)
    : IRequestHandler<GetMyTeacherProfileQuery, MyTeacherProfileDto>
{
    public async Task<MyTeacherProfileDto> Handle(GetMyTeacherProfileQuery q, CancellationToken ct) =>
        await TeacherViews.BuildMineAsync(db, await TeacherGuard.LoadAsync(db, current, ct), ct);
}

// ───────────────────────── إنشاء/تحديث الملف (FR-TCH-01/03/07) ─────────────────────────

public sealed record UpsertTeacherProfileCommand(
    string DisplayName, string LegalName, string Bio, string Experience, string Qualification,
    IReadOnlyList<string> Languages, LessonMode LessonModes) : IRequest<MyTeacherProfileDto>;

public sealed class UpsertTeacherProfileValidator : AbstractValidator<UpsertTeacherProfileCommand>
{
    public UpsertTeacherProfileValidator()
    {
        RuleFor(x => x.DisplayName).NotEmpty().MinimumLength(2).MaximumLength(60);
        RuleFor(x => x.LegalName).NotEmpty().MinimumLength(3).MaximumLength(150);
        RuleFor(x => x.Bio).NotEmpty().MaximumLength(1500);
        RuleFor(x => x.Experience).MaximumLength(3000);
        RuleFor(x => x.Qualification).NotEmpty().MinimumLength(2).MaximumLength(300);
        RuleFor(x => x.Languages).NotEmpty().Must(l => l.Count <= 6).WithMessage("حتى 6 لغات.");
        RuleFor(x => x.LessonModes).Must(m => m is LessonMode.Home or LessonMode.Online or LessonMode.Both)
            .WithMessage("اختر نمط تدريس واحدًا على الأقل: منزلي أو أونلاين أو كلاهما.");
    }
}

internal sealed class UpsertTeacherProfileHandler(
    IAppDbContext db, ICurrentUser current, IOptions<TeacherRules> rules, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<UpsertTeacherProfileCommand, MyTeacherProfileDto>
{
    public async Task<MyTeacherProfileDto> Handle(UpsertTeacherProfileCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;

        var langs = c.Languages.Select(l => l.Trim().ToLowerInvariant()).Where(l => l.Length > 0).Distinct().ToList();
        if (langs.Count == 0 || langs.Any(l => !rules.Value.AllowedLanguages.Contains(l)))
            throw AppException.Validation("languages", "لغة غير مدعومة.");

        var profile = await db.TeacherProfiles.FirstOrDefaultAsync(p => p.UserId == userId, ct);
        var isNew = profile is null;
        var materialChanged = false;

        if (profile is null)
        {
            profile = new TeacherProfile { UserId = userId, CreatedAtUtc = now };
            db.TeacherProfiles.Add(profile);
        }
        else if (!profile.IsEditableDirectly && profile.VerificationStatus != TeacherVerificationStatus.Approved)
        {
            throw TeacherGuard.Locked(profile);
        }

        // الأنماط لا تتعارض مع العروض الحالية
        if (!isNew)
        {
            var offerModes = await db.TeacherSubjects.Where(o => o.TeacherId == userId).Select(o => o.Mode).ToListAsync(ct);
            if (offerModes.Any(m => (m & ~c.LessonModes) != 0))
                throw AppException.Validation("lessonModes", "لديك عروض بنمط غير مفعّل. حدّث المواد والأسعار أولًا.");
        }

        // حقول غير جوهرية: مباشرة دائمًا
        profile.DisplayName = c.DisplayName.Trim();
        profile.Bio = c.Bio.Trim();
        profile.Experience = c.Experience.Trim();
        profile.Languages = string.Join(',', langs);
        profile.LessonModes = c.LessonModes;
        profile.UpdatedAtUtc = now;

        var legal = c.LegalName.Trim();
        var qualification = c.Qualification.Trim();

        if (isNew || profile.IsEditableDirectly)
        {
            profile.LegalName = legal;
            profile.Qualification = qualification;
        }
        else
        {
            // معتمد: التعديل الجوهري يبقى في طلب تغيير والمنشور كما هو حتى قرار المراجع
            var change = await TeacherViews.PendingChangeAsync(db, userId, ct);
            var payload = change is null ? new TeacherChangePayload() : TeacherViews.Deserialize(change.PayloadJson);

            payload.LegalName = legal == profile.LegalName ? null : legal;
            payload.Qualification = qualification == profile.Qualification ? null : qualification;
            materialChanged = !payload.IsEmpty;

            if (change is null && materialChanged)
            {
                db.TeacherChangeRequests.Add(new TeacherChangeRequest
                {
                    TeacherId = userId, PayloadJson = TeacherViews.Serialize(payload), CreatedAtUtc = now
                });
            }
            else if (change is not null && payload.IsEmpty)
            {
                db.TeacherChangeRequests.Remove(change);
            }
            else if (change is not null)
            {
                change.PayloadJson = TeacherViews.Serialize(payload);
            }
        }

        audit.Log(isNew ? "teacher.profile_created" : "teacher.profile_updated", nameof(TeacherProfile), userId.ToString(),
            after: new { Status = profile.VerificationStatus.ToString(), MaterialChangeRequested = materialChanged });
        await db.SaveChangesAsync(ct);

        return await TeacherViews.BuildMineAsync(db, profile, ct);
    }
}

// ───────────────────────── المواد والمراحل والأسعار (FR-TCH-02/07) ─────────────────────────

public sealed record ReplaceOffersCommand(IReadOnlyList<OfferInput> Offers) : IRequest<MyTeacherProfileDto>;

public sealed class ReplaceOffersValidator : AbstractValidator<ReplaceOffersCommand>
{
    public ReplaceOffersValidator() => RuleFor(x => x.Offers).NotNull();
}

internal sealed class ReplaceOffersHandler(
    IAppDbContext db, ICurrentUser current, IOptions<TeacherRules> rules, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<ReplaceOffersCommand, MyTeacherProfileDto>
{
    public async Task<MyTeacherProfileDto> Handle(ReplaceOffersCommand c, CancellationToken ct)
    {
        var profile = await TeacherGuard.LoadAsync(db, current, ct);
        var now = clock.GetUtcNow().UtcDateTime;

        if (!profile.IsEditableDirectly && profile.VerificationStatus != TeacherVerificationStatus.Approved)
            throw TeacherGuard.Locked(profile);

        await OfferRules.ValidateAsync(db, rules.Value, profile.LessonModes, c.Offers, ct);

        if (profile.IsEditableDirectly)
        {
            await OfferRules.ReplaceAsync(db, profile.UserId, c.Offers, ct);
            audit.Log("teacher.offers_replaced", nameof(TeacherProfile), profile.UserId.ToString(), after: new { Count = c.Offers.Count });
        }
        else
        {
            // معتمد: المواد جوهرية، فتُحفظ كطلب تغيير ويبقى المنشور كما هو
            var change = await TeacherViews.PendingChangeAsync(db, profile.UserId, ct);
            var payload = change is null ? new TeacherChangePayload() : TeacherViews.Deserialize(change.PayloadJson);
            payload.Offers = c.Offers.ToList();

            if (change is null)
                db.TeacherChangeRequests.Add(new TeacherChangeRequest
                {
                    TeacherId = profile.UserId, PayloadJson = TeacherViews.Serialize(payload), CreatedAtUtc = now
                });
            else
                change.PayloadJson = TeacherViews.Serialize(payload);

            audit.Log("teacher.offers_change_requested", nameof(TeacherProfile), profile.UserId.ToString(), after: new { Count = c.Offers.Count });
        }

        profile.UpdatedAtUtc = now;
        await db.SaveChangesAsync(ct);
        return await TeacherViews.BuildMineAsync(db, profile, ct);
    }
}

// ───────────────────────── مناطق الخدمة (جزء من FR-LOC-01) ─────────────────────────

public sealed record ReplaceServiceAreasCommand(IReadOnlyList<ServiceAreaInput> Areas) : IRequest<MyTeacherProfileDto>;

public sealed class ReplaceServiceAreasValidator : AbstractValidator<ReplaceServiceAreasCommand>
{
    public ReplaceServiceAreasValidator() => RuleFor(x => x.Areas).NotNull();
}

internal sealed class ReplaceServiceAreasHandler(
    IAppDbContext db, ICurrentUser current, IOptions<TeacherRules> rules, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<ReplaceServiceAreasCommand, MyTeacherProfileDto>
{
    public async Task<MyTeacherProfileDto> Handle(ReplaceServiceAreasCommand c, CancellationToken ct)
    {
        var profile = await TeacherGuard.LoadAsync(db, current, ct);
        if (profile.VerificationStatus == TeacherVerificationStatus.Suspended) throw TeacherGuard.Locked(profile);

        if (!profile.LessonModes.HasFlag(LessonMode.Home))
            throw AppException.Validation("areas", "مناطق الخدمة للدروس المنزلية فقط. فعّل النمط المنزلي أولًا.");

        var r = rules.Value;
        if (c.Areas.Count > r.MaxServiceAreas) throw AppException.Validation("areas", $"الحد الأقصى {r.MaxServiceAreas} حيًا.");
        if (c.Areas.GroupBy(a => a.DistrictId).Any(g => g.Count() > 1)) throw AppException.Validation("areas", "حي مكرر.");
        if (c.Areas.Any(a => a.TravelFee < 0 || a.TravelFee > r.MaxTravelFee || Money.Round(a.TravelFee) != a.TravelFee))
            throw AppException.Validation("areas", $"رسوم الانتقال بين 0 و{r.MaxTravelFee:0.##} ر.س بخانتين عشريتين كحد أقصى.");

        var ids = c.Areas.Select(a => a.DistrictId).ToList();
        var districts = await (from d in db.Districts.AsNoTracking()
                               join city in db.Cities.AsNoTracking() on d.CityId equals city.Id
                               where ids.Contains(d.Id) && d.IsActive && city.IsActive
                               select new { d.Id, d.CityId }).ToListAsync(ct);
        if (districts.Count != ids.Count) throw AppException.Validation("areas", "حي غير موجود أو غير مفعّل.");

        var existing = await db.TeacherServiceAreas.Where(a => a.TeacherId == profile.UserId).ToListAsync(ct);
        db.TeacherServiceAreas.RemoveRange(existing);
        foreach (var a in c.Areas)
        {
            db.TeacherServiceAreas.Add(new TeacherServiceArea
            {
                TeacherId = profile.UserId, DistrictId = a.DistrictId,
                CityId = districts.First(d => d.Id == a.DistrictId).CityId,
                TravelFee = a.TravelFee, IsActive = a.IsActive
            });
        }

        profile.UpdatedAtUtc = clock.GetUtcNow().UtcDateTime;
        audit.Log("teacher.service_areas_replaced", nameof(TeacherProfile), profile.UserId.ToString(), after: new { Count = c.Areas.Count });
        await db.SaveChangesAsync(ct);
        return await TeacherViews.BuildMineAsync(db, profile, ct);
    }
}

// ───────────────────────── الإرسال والنشر (FR-TCH-05/01) ─────────────────────────

public sealed record SubmitTeacherProfileCommand : IRequest<MyTeacherProfileDto>;

internal sealed class SubmitTeacherProfileHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<SubmitTeacherProfileCommand, MyTeacherProfileDto>
{
    public async Task<MyTeacherProfileDto> Handle(SubmitTeacherProfileCommand c, CancellationToken ct)
    {
        var profile = await TeacherGuard.LoadAsync(db, current, ct);

        var from = profile.VerificationStatus;
        if (!profile.IsEditableDirectly) throw new InvalidStateTransitionException("TeacherProfile", from.ToString(), "PendingReview");

        var blockers = await SubmissionChecker.BlockersAsync(db, profile, ct);
        if (blockers.Count > 0)
            throw new AppException(400, "الملف غير مكتمل.",
                blockers.Select(b => new ApiErrorItem(ErrorCodes.ValidationFailed, "مطلوب: " + b, "profile")).ToList());

        profile.Submit(clock.GetUtcNow().UtcDateTime);
        audit.Log("teacher.submitted", nameof(TeacherProfile), profile.UserId.ToString(),
            before: new { Status = from.ToString() }, after: new { Status = profile.VerificationStatus.ToString() });
        await db.SaveChangesAsync(ct);

        return await TeacherViews.BuildMineAsync(db, profile, ct);
    }
}

public sealed record SetPublishedCommand(bool Published) : IRequest<MyTeacherProfileDto>;

internal sealed class SetPublishedHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit)
    : IRequestHandler<SetPublishedCommand, MyTeacherProfileDto>
{
    public async Task<MyTeacherProfileDto> Handle(SetPublishedCommand c, CancellationToken ct)
    {
        var profile = await TeacherGuard.LoadAsync(db, current, ct);
        var before = profile.IsPublished;

        if (c.Published) profile.Publish(); // يرفض غير المعتمد (409)
        else profile.Unpublish();

        if (before != profile.IsPublished)
        {
            audit.Log(c.Published ? "teacher.published" : "teacher.unpublished", nameof(TeacherProfile), profile.UserId.ToString(),
                before: new { IsPublished = before }, after: new { profile.IsPublished });
            await db.SaveChangesAsync(ct);
        }

        return await TeacherViews.BuildMineAsync(db, profile, ct);
    }
}
