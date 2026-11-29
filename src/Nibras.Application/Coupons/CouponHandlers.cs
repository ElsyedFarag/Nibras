using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Application.Payments;
using Nibras.Domain.Bookings;
using Nibras.Domain.Common;
using Nibras.Domain.Coupons;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Coupons;

public static class CouponErrors
{
    public const string Invalid = "COUPON_INVALID";
    public const string NotApplicable = "COUPON_NOT_APPLICABLE";
    public const string CodeTaken = "COUPON_CODE_TAKEN";
}

/// <summary>التحقق من كوبون وحساب خصمه. يُستدعى عند المعاينة وعند إنشاء الحجز بالمنطق نفسه فلا يختلف الرقمان.</summary>
internal static class CouponService
{
    // الحجوزات الملغاة/المرفوضة/المنتهية لا تُحتسب استخدامًا، فيعود الكوبون لصاحبه.
    private static readonly BookingStatus[] Released = [BookingStatus.Rejected, BookingStatus.Expired, BookingStatus.Cancelled];

    public static IQueryable<Booking> Used(IAppDbContext db) => db.Bookings.AsNoTracking().Where(b => b.CouponId != null && !Released.Contains(b.Status));

    public static async Task<(Coupon Coupon, CouponQuote Quote)> QuoteAsync(
        IAppDbContext db, PaymentOptions options, string rawCode, Guid userId, decimal price, LessonMode mode, DateTime now, CancellationToken ct)
    {
        var code = Coupon.Normalize(rawCode);
        // رسالة واحدة لغير الموجود/المعطّل/المنتهي: لا تكشف أي الأكواد موجودة
        var coupon = await db.Coupons.AsNoTracking().FirstOrDefaultAsync(c => c.Code == code, ct);
        if (coupon is null || !coupon.IsLive(now) || (coupon.OwnerUserId is Guid owner && owner != userId))
            throw AppException.Of(422, CouponErrors.Invalid, "الكوبون غير صالح أو منتهي.", "couponCode");

        if (coupon.MaxRedemptions is int max && await Used(db).CountAsync(b => b.CouponId == coupon.Id, ct) >= max)
            throw AppException.Of(422, CouponErrors.NotApplicable, "انتهت كمية هذا الكوبون.", "couponCode");

        if (await Used(db).CountAsync(b => b.CouponId == coupon.Id && b.StudentId == userId, ct) >= coupon.PerUserLimit)
            throw AppException.Of(422, CouponErrors.NotApplicable, "سبق أن استخدمت هذا الكوبون.", "couponCode");

        if (coupon.FirstBookingOnly
            && await db.Bookings.AsNoTracking().AnyAsync(b => b.StudentId == userId && !Released.Contains(b.Status), ct))
            throw AppException.Of(422, CouponErrors.NotApplicable, "هذا الكوبون للحجز الأول فقط.", "couponCode");

        var (rate, _) = await CommissionResolver.ResolveAsync(db, options, mode, now, ct);
        var quote = CouponMath.Quote(price, rate, coupon.Wanted(price));
        if (quote.Discount <= 0m)
            throw AppException.Of(422, CouponErrors.NotApplicable, "لا يمكن تطبيق هذا الكوبون على هذه الحصة.", "couponCode");
        return (coupon, quote);
    }
}

// ───────────────────────── معاينة للطالب ─────────────────────────

public sealed record CouponPreviewDto(string Code, decimal OriginalPrice, decimal Discount, decimal FinalPrice, bool Capped, string Currency);

public sealed record CouponPreviewQuery(Guid SlotId, int SubjectId, int StageId, LessonMode Mode, string Code) : IRequest<CouponPreviewDto>;

public sealed class CouponPreviewValidator : AbstractValidator<CouponPreviewQuery>
{
    public CouponPreviewValidator()
    {
        RuleFor(x => x.SlotId).NotEmpty();
        RuleFor(x => x.Code).NotEmpty().MaximumLength(32).WithMessage("أدخل كود الكوبون.");
    }
}

internal sealed class CouponPreviewHandler(IAppDbContext db, ICurrentUser current, IOptions<PaymentOptions> paymentOptions, TimeProvider clock)
    : IRequestHandler<CouponPreviewQuery, CouponPreviewDto>
{
    public async Task<CouponPreviewDto> Handle(CouponPreviewQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;

        var slot = await db.AvailabilitySlots.AsNoTracking().FirstOrDefaultAsync(s => s.Id == q.SlotId, ct) ?? throw AppException.NotFound();
        var offer = await db.TeacherSubjects.AsNoTracking().FirstOrDefaultAsync(x => x.TeacherId == slot.TeacherId
            && x.SubjectId == q.SubjectId && x.StageId == q.StageId && (x.Mode & q.Mode) != 0, ct)
            ?? throw AppException.Validation("subjectId", "المدرس لا يقدّم هذه المادة والمرحلة بهذا النمط.");

        var (coupon, quote) = await CouponService.QuoteAsync(db, paymentOptions.Value, q.Code, userId, offer.Price, q.Mode, now, ct);
        return new CouponPreviewDto(coupon.Code, Money.Round(offer.Price), quote.Discount, quote.FinalPrice, quote.Capped, Money.Sar);
    }
}

// ───────────────────────── إدارة الكوبونات (المالية/المدير) ─────────────────────────

public sealed record CouponDto(
    Guid Id, string Code, string? Description, CouponKind Kind, decimal Value, DateTime ValidFromUtc, DateTime? ValidToUtc,
    int? MaxRedemptions, int PerUserLimit, bool FirstBookingOnly, bool IsActive, int Used, decimal TotalDiscount);

public sealed record ListCouponsQuery : IRequest<IReadOnlyList<CouponDto>>;

internal sealed class ListCouponsHandler(IAppDbContext db) : IRequestHandler<ListCouponsQuery, IReadOnlyList<CouponDto>>
{
    public async Task<IReadOnlyList<CouponDto>> Handle(ListCouponsQuery q, CancellationToken ct)
    {
        var coupons = await db.Coupons.AsNoTracking().OrderByDescending(c => c.CreatedAtUtc).Take(200).ToListAsync(ct);
        var used = (await CouponService.Used(db).Select(b => new { Id = b.CouponId!.Value, b.DiscountSnapshot }).ToListAsync(ct))
            .GroupBy(x => x.Id).ToDictionary(g => g.Key, g => (Count: g.Count(), Sum: g.Sum(x => x.DiscountSnapshot)));
        return coupons.Select(c =>
        {
            used.TryGetValue(c.Id, out var u);
            return new CouponDto(c.Id, c.Code, c.Description, c.Kind, c.Value, c.ValidFromUtc, c.ValidToUtc,
                c.MaxRedemptions, c.PerUserLimit, c.FirstBookingOnly, c.IsActive, u.Count, Money.Round(u.Sum));
        }).ToList();
    }
}

public sealed record UpsertCouponCommand(
    Guid? Id, string Code, string? Description, CouponKind Kind, decimal Value, DateTime ValidFromUtc, DateTime? ValidToUtc,
    int? MaxRedemptions, int PerUserLimit, bool FirstBookingOnly, bool IsActive) : IRequest<CouponDto>;

public sealed class UpsertCouponValidator : AbstractValidator<UpsertCouponCommand>
{
    public UpsertCouponValidator()
    {
        RuleFor(x => x.Code).Must(c => { var n = Coupon.Normalize(c); return n.Length is >= 3 and <= 32 && n.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_'); })
            .WithMessage("الكود من 3 إلى 32 حرفًا: إنجليزية وأرقام و- و_ فقط.");
        RuleFor(x => x.Kind).IsInEnum();
        RuleFor(x => x.Value).InclusiveBetween(1m, 100m).When(x => x.Kind == CouponKind.Percent).WithMessage("النسبة بين 1 و100.");
        RuleFor(x => x.Value).InclusiveBetween(0.5m, 1000m).When(x => x.Kind == CouponKind.Fixed).WithMessage("المبلغ بين 0.5 و1000 ريال.");
        RuleFor(x => x.ValidToUtc).GreaterThan(x => x.ValidFromUtc).When(x => x.ValidToUtc is not null).WithMessage("نهاية الصلاحية يجب أن تتأخر عن بدايتها.");
        RuleFor(x => x.MaxRedemptions).GreaterThanOrEqualTo(1).When(x => x.MaxRedemptions is not null);
        RuleFor(x => x.PerUserLimit).InclusiveBetween(1, 100);
        RuleFor(x => x.Description).MaximumLength(200);
    }
}

internal sealed class UpsertCouponHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<UpsertCouponCommand, CouponDto>
{
    public async Task<CouponDto> Handle(UpsertCouponCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var code = Coupon.Normalize(c.Code);

        Coupon coupon;
        if (c.Id is Guid id)
        {
            coupon = await db.Coupons.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw AppException.NotFound();
            // الكود ثابت بعد الإنشاء (الحجوزات تشير للكوبون)؛ تغييره = كوبون جديد
            if (!string.Equals(coupon.Code, code, StringComparison.Ordinal))
                throw AppException.Validation("code", "لا يمكن تغيير كود كوبون قائم. أنشئ كوبونًا جديدًا.");
        }
        else
        {
            if (await db.Coupons.AnyAsync(x => x.Code == code, ct))
                throw AppException.Of(409, CouponErrors.CodeTaken, "هذا الكود مستخدم بالفعل.", "code");
            coupon = new Coupon { Code = code, CreatedBy = userId, CreatedAtUtc = now };
            db.Coupons.Add(coupon);
        }

        coupon.Description = string.IsNullOrWhiteSpace(c.Description) ? null : c.Description.Trim();
        coupon.Kind = c.Kind;
        coupon.Value = Money.Round(c.Value);
        coupon.ValidFromUtc = c.ValidFromUtc;
        coupon.ValidToUtc = c.ValidToUtc;
        coupon.MaxRedemptions = c.MaxRedemptions;
        coupon.PerUserLimit = c.PerUserLimit;
        coupon.FirstBookingOnly = c.FirstBookingOnly;
        coupon.IsActive = c.IsActive;

        audit.Log(c.Id is null ? "coupon.created" : "coupon.updated", nameof(Coupon), coupon.Id.ToString(),
            after: new { coupon.Code, coupon.Kind, coupon.Value, coupon.IsActive, coupon.MaxRedemptions, coupon.PerUserLimit });
        await db.SaveChangesAsync(ct);

        var used = await CouponService.Used(db).Where(b => b.CouponId == coupon.Id).Select(b => b.DiscountSnapshot).ToListAsync(ct);
        return new CouponDto(coupon.Id, coupon.Code, coupon.Description, coupon.Kind, coupon.Value, coupon.ValidFromUtc, coupon.ValidToUtc,
            coupon.MaxRedemptions, coupon.PerUserLimit, coupon.FirstBookingOnly, coupon.IsActive, used.Count, Money.Round(used.Sum()));
    }
}
