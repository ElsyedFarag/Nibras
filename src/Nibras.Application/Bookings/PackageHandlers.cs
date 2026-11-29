using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Bookings;
using Nibras.Domain.Common;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Bookings;

// الباقات: حزمة حجوزات بخصم. لا رصيد ولا مال جديد؛ كل حصة حجز عادي بسعر مخفّض مثبّت (انظر TeacherPackage).

public sealed record PackageDto(
    Guid Id, Guid TeacherId, int SubjectId, string SubjectNameAr, int StageId, string StageNameAr, LessonMode Mode,
    int Sessions, int DiscountPercent, int DurationMinutes, decimal ListPricePerSession, decimal PricePerSession,
    decimal ListTotal, decimal Total, decimal Savings, string Currency, bool IsActive);

internal static class PackageViews
{
    /// <summary>الأسعار تُحسب من عرض المدرس الحالي؛ تتبع تغيّر سعره حتى الشراء ثم تُثبَّت في كل حجز.</summary>
    public static async Task<List<PackageDto>> BuildAsync(IAppDbContext db, IQueryable<TeacherPackage> source, CancellationToken ct)
    {
        var rows = await source.AsNoTracking().OrderBy(p => p.SubjectId).ThenBy(p => p.Sessions).ToListAsync(ct);
        if (rows.Count == 0) return [];

        var teacherIds = rows.Select(r => r.TeacherId).Distinct().ToList();
        var offers = await db.TeacherSubjects.AsNoTracking().Where(o => teacherIds.Contains(o.TeacherId)).ToListAsync(ct);
        var subjects = await db.Subjects.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.NameAr, ct);
        var stages = await db.EducationStages.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.NameAr, ct);

        var list = new List<PackageDto>();
        foreach (var p in rows)
        {
            var offer = offers.FirstOrDefault(o => o.TeacherId == p.TeacherId && o.SubjectId == p.SubjectId
                && o.StageId == p.StageId && (o.Mode & p.Mode) != 0);
            if (offer is null) continue; // لم يعد المدرس يقدّم هذا العرض

            var each = Money.Round(offer.Price * (100 - p.DiscountPercent) / 100m);
            var listTotal = Money.Round(offer.Price * p.Sessions);
            var total = Money.Round(each * p.Sessions);
            list.Add(new PackageDto(p.Id, p.TeacherId, p.SubjectId, subjects.GetValueOrDefault(p.SubjectId, ""),
                p.StageId, stages.GetValueOrDefault(p.StageId, ""), p.Mode, p.Sessions, p.DiscountPercent, offer.DurationMinutes,
                offer.Price, each, listTotal, total, Money.Round(listTotal - total), Money.Sar, p.IsActive));
        }
        return list;
    }
}

// ───────────────────────── المدرس: إدارة باقاته ─────────────────────────

public sealed record ListMyPackagesQuery : IRequest<IReadOnlyList<PackageDto>>;

internal sealed class ListMyPackagesHandler(IAppDbContext db, ICurrentUser current) : IRequestHandler<ListMyPackagesQuery, IReadOnlyList<PackageDto>>
{
    public async Task<IReadOnlyList<PackageDto>> Handle(ListMyPackagesQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        return await PackageViews.BuildAsync(db, db.TeacherPackages.Where(p => p.TeacherId == userId), ct);
    }
}

public sealed record SavePackageCommand(
    Guid? Id, int SubjectId, int StageId, LessonMode Mode, int Sessions, int DiscountPercent, bool IsActive) : IRequest<PackageDto>;

public sealed class SavePackageValidator : AbstractValidator<SavePackageCommand>
{
    public SavePackageValidator()
    {
        RuleFor(x => x.SubjectId).GreaterThan(0);
        RuleFor(x => x.StageId).GreaterThan(0);
        RuleFor(x => x.Mode).Must(m => m is LessonMode.Home or LessonMode.Online).WithMessage("اختر نمط الحصة: منزلي أو عن بُعد.");
        RuleFor(x => x.Sessions).InclusiveBetween(TeacherPackage.MinSessions, TeacherPackage.MaxSessions)
            .WithMessage($"عدد الحصص بين {TeacherPackage.MinSessions} و{TeacherPackage.MaxSessions}.");
        RuleFor(x => x.DiscountPercent).InclusiveBetween(TeacherPackage.MinDiscountPercent, TeacherPackage.MaxDiscountPercent)
            .WithMessage($"الخصم بين {TeacherPackage.MinDiscountPercent}% و{TeacherPackage.MaxDiscountPercent}%.");
    }
}

internal sealed class SavePackageHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<SavePackageCommand, PackageDto>
{
    public async Task<PackageDto> Handle(SavePackageCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;

        var teacher = await db.TeacherProfiles.AsNoTracking().FirstOrDefaultAsync(t => t.UserId == userId, ct)
            ?? throw AppException.NotFound();

        var hasOffer = await db.TeacherSubjects.AsNoTracking().AnyAsync(o => o.TeacherId == teacher.UserId
            && o.SubjectId == c.SubjectId && o.StageId == c.StageId && (o.Mode & c.Mode) != 0, ct);
        if (!hasOffer) throw AppException.Validation("subjectId", "أضف عرضًا لهذه المادة والمرحلة والنمط أولًا.");

        TeacherPackage p;
        if (c.Id is Guid id)
        {
            p = await db.TeacherPackages.FirstOrDefaultAsync(x => x.Id == id && x.TeacherId == userId, ct) ?? throw AppException.NotFound();
        }
        else
        {
            p = new TeacherPackage { TeacherId = userId, CreatedAtUtc = now };
            db.TeacherPackages.Add(p);
        }

        var duplicate = await db.TeacherPackages.AnyAsync(x => x.Id != p.Id && x.TeacherId == userId && x.SubjectId == c.SubjectId
            && x.StageId == c.StageId && x.Mode == c.Mode && x.Sessions == c.Sessions, ct);
        if (duplicate) throw AppException.Validation("sessions", "لديك باقة بهذا العدد لنفس المادة والمرحلة والنمط.");

        p.SubjectId = c.SubjectId;
        p.StageId = c.StageId;
        p.Mode = c.Mode;
        p.Sessions = c.Sessions;
        p.DiscountPercent = c.DiscountPercent;
        p.IsActive = c.IsActive;
        p.UpdatedAtUtc = now;

        audit.Log(c.Id is null ? "package.created" : "package.updated", nameof(TeacherPackage), p.Id.ToString(),
            after: new { p.SubjectId, p.StageId, p.Mode, p.Sessions, p.DiscountPercent, p.IsActive });
        await db.SaveChangesAsync(ct);

        return (await PackageViews.BuildAsync(db, db.TeacherPackages.Where(x => x.Id == p.Id), ct)).FirstOrDefault()
            ?? throw AppException.Validation("subjectId", "أضف عرضًا لهذه المادة والمرحلة والنمط أولًا.");
    }
}

public sealed record DeletePackageCommand(Guid Id) : IRequest;

/// <summary>حذف الباقة لا يمسّ حجوزات اشتُريت منها (لقطة السعر مثبتة في كل حجز).</summary>
internal sealed class DeletePackageHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit)
    : IRequestHandler<DeletePackageCommand>
{
    public async Task Handle(DeletePackageCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var p = await db.TeacherPackages.FirstOrDefaultAsync(x => x.Id == c.Id && x.TeacherId == userId, ct) ?? throw AppException.NotFound();
        db.TeacherPackages.Remove(p);
        audit.Log("package.deleted", nameof(TeacherPackage), p.Id.ToString());
        await db.SaveChangesAsync(ct);
    }
}

// ───────────────────────── عام: باقات مدرس منشور ─────────────────────────

public sealed record ListTeacherPackagesQuery(Guid TeacherId) : IRequest<IReadOnlyList<PackageDto>>;

internal sealed class ListTeacherPackagesHandler(IAppDbContext db, IOptions<BookingOptions> options)
    : IRequestHandler<ListTeacherPackagesQuery, IReadOnlyList<PackageDto>>
{
    public async Task<IReadOnlyList<PackageDto>> Handle(ListTeacherPackagesQuery q, CancellationToken ct)
    {
        if (!options.Value.PackagesEnabled) return [];
        var visible = await db.TeacherProfiles.AsNoTracking().AnyAsync(t => t.UserId == q.TeacherId
            && t.VerificationStatus == TeacherVerificationStatus.Approved && t.IsPublished, ct);
        if (!visible) throw AppException.NotFound();
        return await PackageViews.BuildAsync(db, db.TeacherPackages.Where(p => p.TeacherId == q.TeacherId && p.IsActive), ct);
    }
}

// ───────────────────────── الطالب: شراء باقة (حجز N حصص دفعة واحدة) ─────────────────────────

public sealed record PackageBookingResult(Guid SeriesId, IReadOnlyList<BookingDto> Bookings, bool Replayed);

public sealed record CreatePackageBookingCommand(
    Guid PackageId, IReadOnlyList<Guid> SlotIds, Guid? AddressId, Guid? BeneficiaryId,
    bool GuardianAcknowledged, string IdempotencyKey) : IRequest<PackageBookingResult>;

public sealed class CreatePackageBookingValidator : AbstractValidator<CreatePackageBookingCommand>
{
    public CreatePackageBookingValidator()
    {
        RuleFor(x => x.PackageId).NotEmpty();
        RuleFor(x => x.SlotIds).NotNull().Must(s => s is { Count: >= TeacherPackage.MinSessions and <= TeacherPackage.MaxSessions })
            .WithMessage("عدد الفترات المختارة غير صالح.");
        RuleFor(x => x.SlotIds).Must(s => s is null || s.Distinct().Count() == s.Count)
            .WithMessage("لا يمكن تكرار الفترة نفسها.");
        // يُلحق رقم الحجز بالمفتاح فيجب أن يبقى ضمن 64 حرفًا
        RuleFor(x => x.IdempotencyKey).NotEmpty().MaximumLength(58)
            .Matches("^[A-Za-z0-9_-]+$").WithMessage("معرّف الطلب غير صالح. حدّث الصفحة وأعد المحاولة.");
    }
}

/// <summary>
/// ينشئ N حجوزات عادية عبر المسار القائم نفسه (لا منطق حجز مكرر). عند فشل أي حصة تُلغى ما أُنشئ قبلها
/// (كلها بانتظار المدرس ولم يُدفع شيء) فلا تبقى باقة ناقصة. المفتاح الفردي: «المفتاح-رقم».
/// </summary>
internal sealed class CreatePackageBookingHandler(
    IAppDbContext db, ICurrentUser current, IServiceScopeFactory scopes, IOptions<BookingOptions> options)
    : IRequestHandler<CreatePackageBookingCommand, PackageBookingResult>
{
    public async Task<PackageBookingResult> Handle(CreatePackageBookingCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        if (!options.Value.PackagesEnabled) throw AppException.NotFound();

        var pkg = await db.TeacherPackages.AsNoTracking().FirstOrDefaultAsync(p => p.Id == c.PackageId && p.IsActive, ct)
            ?? throw AppException.Validation("packageId", "الباقة غير متاحة.");
        if (c.SlotIds.Count != pkg.Sessions)
            throw AppException.Validation("slotIds", $"اختر {pkg.Sessions} فترات بالضبط.");

        // إعادة الطلب نفسه: ترجع الحجوزات الأولى. بقايا ملغاة أو ناقصة بالمفتاح نفسه = 409 (استخدم مفتاحًا جديدًا)
        var prefix = c.IdempotencyKey + "-";
        var existing = await db.Bookings.AsNoTracking()
            .Where(b => b.StudentId == userId && b.IdempotencyKey.StartsWith(prefix)).ToListAsync(ct);
        Guid? seriesId = null;
        if (existing.Count > 0)
        {
            if (existing.Count != pkg.Sessions || existing.Any(b => b.Status == BookingStatus.Cancelled || b.SeriesId is null))
                throw AppException.Of(409, ErrorCodes.DuplicateRequest, "تعذّر إتمام الطلب لأن طلبًا مختلفًا أُرسل بنفس المعرّف أو انتهت صلاحيته. حدّث الصفحة وأعد المحاولة.");
            seriesId = existing[0].SeriesId;
        }
        var series = seriesId ?? Guid.NewGuid();

        var created = new List<BookingDto>();
        var replayed = existing.Count > 0;
        try
        {
            for (var i = 0; i < c.SlotIds.Count; i++)
            {
                // نطاق مستقل لكل حصة: فشل إدراج حصة (تزاحم فترة) لا يترك كيانات معطوبة في سياق الحصة التالية
                using var scope = scopes.CreateScope();
                var r = await scope.ServiceProvider.GetRequiredService<ISender>().Send(new CreateBookingCommand(
                    c.SlotIds[i], pkg.SubjectId, pkg.StageId, pkg.Mode, c.AddressId, c.BeneficiaryId, c.GuardianAcknowledged,
                    $"{c.IdempotencyKey}-{i + 1}", pkg.Id, series), ct);
                created.Add(r.Booking);
            }
        }
        catch
        {
            if (!replayed)
                foreach (var b in created)
                {
                    try
                    {
                        using var scope = scopes.CreateScope();
                        await scope.ServiceProvider.GetRequiredService<ISender>().Send(new CancelBookingCommand(b.Id, "package_rollback"), CancellationToken.None);
                    }
                    catch { /* أفضل جهد؛ المتبقي ينتهي بمهلة قبول المدرس */ }
                }
            throw;
        }

        return new PackageBookingResult(series, created, replayed);
    }
}
