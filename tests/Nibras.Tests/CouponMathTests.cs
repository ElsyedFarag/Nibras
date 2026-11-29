using FluentAssertions;
using Nibras.Domain.Common;
using Nibras.Domain.Coupons;
using Nibras.Domain.Payments;

namespace Nibras.Tests;

public class CouponMathTests
{
    [Fact]
    public void Percent_discount_within_the_commission_keeps_the_teacher_whole()
    {
        var q = CouponMath.Quote(120m, 0.15m, 12m);          // العمولة 18، الخصم المطلوب 12

        q.Discount.Should().Be(12m);
        q.FinalPrice.Should().Be(108m);
        q.Capped.Should().BeFalse();
        q.NewCommission.Should().Be(6m);                      // 108 - 102
        (q.FinalPrice - q.NewCommission).Should().Be(102m);   // مستحق المدرس الأصلي
    }

    [Fact]
    public void Discount_is_capped_at_the_platform_commission_never_beyond()
    {
        var q = CouponMath.Quote(120m, 0.15m, 60m);          // طُلب 50% لكن العمولة 18 فقط

        q.Discount.Should().Be(18m);
        q.FinalPrice.Should().Be(102m);
        q.NewCommission.Should().Be(0m);
        q.EffectiveRate.Should().Be(0m);
        q.Capped.Should().BeTrue();
    }

    [Fact]
    public void Zero_commission_means_no_discount_is_possible()
    {
        var q = CouponMath.Quote(120m, 0m, 10m);
        q.Discount.Should().Be(0m);
        q.FinalPrice.Should().Be(120m);
    }

    [Theory]
    [InlineData(0.15)]
    [InlineData(0.10)]
    [InlineData(0.20)]
    [InlineData(0.125)]
    public void Teacher_amount_is_preserved_to_the_halala_for_a_wide_grid_of_prices_and_discounts(double rateD)
    {
        var rate = (decimal)rateD;
        foreach (var priceTenths in Enumerable.Range(1, 2000))
        foreach (var wantedPct in new[] { 0.05m, 0.10m, 0.15m, 0.5m })
        {
            var price = priceTenths / 10m;
            var teacher = price - Money.Round(price * rate);
            var q = CouponMath.Quote(price, rate, Money.Round(price * wantedPct));

            q.Discount.Should().BeGreaterThanOrEqualTo(0m);
            q.FinalPrice.Should().Be(price - q.Discount);
            q.FinalPrice.Should().BeGreaterThan(0m);

            // ما سيحسبه الاعتراف المحاسبي لاحقًا من اللقطة: نفس نتيجة CommissionCalculator على السعر المدفوع
            var br = CommissionCalculator.Calculate(new Money(q.FinalPrice), Money.Zero(), q.EffectiveRate);
            br.TeacherAmount.Amount.Should().Be(teacher, $"price {price}, rate {rate}, wanted {wantedPct}");
            br.Commission.Amount.Should().BeGreaterThanOrEqualTo(0m);
        }
    }

    [Fact]
    public void Fixed_and_percent_coupons_compute_the_wanted_discount()
    {
        new Coupon { Kind = CouponKind.Percent, Value = 10m }.Wanted(120m).Should().Be(12m);
        new Coupon { Kind = CouponKind.Fixed, Value = 15m }.Wanted(120m).Should().Be(15m);
        Coupon.Normalize("  welcome-10 ").Should().Be("WELCOME-10");
    }

    [Fact]
    public void Liveness_respects_activity_and_dates()
    {
        var now = new DateTime(2026, 11, 13, 12, 0, 0, DateTimeKind.Utc);
        var c = new Coupon { IsActive = true, ValidFromUtc = now.AddDays(-1), ValidToUtc = now.AddDays(1) };
        c.IsLive(now).Should().BeTrue();
        c.IsActive = false; c.IsLive(now).Should().BeFalse();
        c.IsActive = true; c.ValidToUtc = now; c.IsLive(now).Should().BeFalse("end is exclusive");
        c.ValidToUtc = null; c.ValidFromUtc = now.AddMinutes(1); c.IsLive(now).Should().BeFalse();
    }
}
