using Nibras.Domain.Common;

namespace Nibras.Domain.Coupons;

public enum CouponKind { Percent = 1, Fixed = 2 }

/// <summary>
/// كوبون خصم تموّله المنصة من عمولتها: الطالب يدفع أقل ومستحق المدرس لا يتغيّر، ولا يتجاوز الخصم عمولة هذا الحجز
/// (فلا يدفع أحد من جيبه ولا يلزم قيد محاسبي جديد). الكود يُخزَّن بحروف كبيرة ويُطابَق بلا حساسية لحالة الأحرف.
/// </summary>
public class Coupon
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = "";
    public string? Description { get; set; }
    public CouponKind Kind { get; set; }

    /// <summary>نسبة مئوية (1–100) أو مبلغ ثابت بالريال بحسب النوع.</summary>
    public decimal Value { get; set; }

    public DateTime ValidFromUtc { get; set; }
    public DateTime? ValidToUtc { get; set; }

    /// <summary>أقصى عدد استخدامات إجمالي (حجوزات غير ملغاة)؛ فارغ = بلا حد.</summary>
    public int? MaxRedemptions { get; set; }

    public int PerUserLimit { get; set; } = 1;

    /// <summary>للحجز الأول للطالب فقط (لا حجوزات سابقة غير ملغاة).</summary>
    public bool FirstBookingOnly { get; set; }

    /// <summary>كوبون شخصي (مكافأة إحالة): لا يقبله إلا هذا المستخدم. فارغ = عام.</summary>
    public Guid? OwnerUserId { get; set; }

    public bool IsActive { get; set; } = true;
    public Guid CreatedBy { get; set; }
    public DateTime CreatedAtUtc { get; set; }

    public bool IsLive(DateTime now) => IsActive && ValidFromUtc <= now && (ValidToUtc is null || now < ValidToUtc);

    public static string Normalize(string? code) => (code ?? "").Trim().ToUpperInvariant();

    /// <summary>الخصم المطلوب قبل سقف العمولة.</summary>
    public decimal Wanted(decimal price) =>
        Money.Round(Kind == CouponKind.Percent ? price * Value / 100m : Value);
}

/// <summary>نتيجة تطبيق كوبون على سعر حصة. <see cref="Capped"/> = خُفّض الخصم عن المطلوب بسبب عمولة الحجز.</summary>
public sealed record CouponQuote(decimal Discount, decimal FinalPrice, decimal EffectiveRate, decimal NewCommission, decimal TeacherLesson, bool Capped);

public static class CouponMath
{
    /// <summary>
    /// يخصم من عمولة المنصة فقط: العمولة الأصلية = سعر × نسبة. يصبح السعر المدفوع (سعر − خصم) وتُثبَّت نسبة عمولة فعلية
    /// بحيث (سعر مدفوع − عمولة جديدة) = مستحق المدرس الأصلي <b>تمامًا</b> (بالهللة). النسبة تُقرَّب إلى 4 خانات (دقة العمود)،
    /// فإن لم يطابق التقريب هللةً نجرّب النسبتين المجاورتين، وإلا نُنقص الخصم هللة هللة حتى يستقيم. لا يتجاوز الخصم العمولة ولا يجعل السعر صفرًا.
    /// </summary>
    public static CouponQuote Quote(decimal price, decimal rate, decimal wanted)
    {
        price = Money.Round(price);
        var baseCommission = Money.Round(price * rate);
        var teacherLesson = price - baseCommission;
        var cap = Math.Min(baseCommission, price - 0.01m);
        var discount = Money.Round(Math.Min(wanted, cap));

        while (discount > 0m)
        {
            var final = price - discount;
            var target = final - teacherLesson;                       // العمولة التي تُبقي المدرس كاملًا
            if (target >= 0m)
            {
                var r = Math.Round(target / final, 4, MidpointRounding.AwayFromZero);
                foreach (var cand in new[] { r, r + 0.0001m, r - 0.0001m })
                    if (cand is >= 0m and <= 1m && Money.Round(final * cand) == target)
                        return new CouponQuote(discount, final, cand, target, teacherLesson, discount < Money.Round(wanted));
            }
            discount = Money.Round(discount - 0.01m);
        }
        return new CouponQuote(0m, price, rate, baseCommission, teacherLesson, wanted > 0m);
    }
}
