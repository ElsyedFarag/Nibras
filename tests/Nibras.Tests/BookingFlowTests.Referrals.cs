using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Nibras.Domain.Bookings;
using Nibras.Domain.Coupons;
using Nibras.Domain.Identity;

namespace Nibras.Tests;

// الإحالة: كوبون شخصي للطرفين بعد أول حصة مكتملة للمدعو، مرة واحدة، ولا يستعمله غير صاحبه.
public sealed partial class BookingFlowTests
{
    private async Task<(string Token, Guid UserId)> RegisterWithReferral(string? referralCode)
    {
        var phone = NewPhone();
        (await _client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            identifier = phone, password = Password, fullName = "مستخدم اختبار", role = "Student",
            gender = "Female", confirmedAdult = true, termsVersion = "1.0", privacyVersion = "1.0", referralCode
        })).EnsureSuccessStatusCode();
        var code = factory.Otp.LastCodeFor(phone, OtpPurpose.VerifyAccount);
        (await _client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { identifier = phone, code })).EnsureSuccessStatusCode();
        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = phone, password = Password });
        login.EnsureSuccessStatusCode();
        var j = await Json(login);
        return (j.GetProperty("accessToken").GetString()!, j.GetProperty("user").GetProperty("id").GetGuid());
    }

    private async Task<string> MyReferralCode(string token) =>
        (await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/referral", token)))).GetProperty("code").GetString()!;

    private async Task CompleteLesson(string student, TeacherCtx t)
    {
        var id = (await Json(await BookWithCoupon(student, t, null))).GetProperty("id").GetGuid();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/accept", t.Token))).EnsureSuccessStatusCode();
        await PayAndNotify(await StartCheckout(new PayCtx(t, student, id)));
        await MoveBookingToNow(id);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/start", t.Token, new { startCode = "" }))).EnsureSuccessStatusCode();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/complete", t.Token))).EnsureSuccessStatusCode();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/confirm-completion", student))).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Referral_code_is_stable_per_user_and_an_unknown_code_is_ignored_silently()
    {
        var (a, _) = await RegisterWithReferral(null);
        var code = await MyReferralCode(a);
        code.Should().HaveLength(8);
        (await MyReferralCode(a)).Should().Be(code);

        var (_, bob) = await RegisterWithReferral("NOSUCHCD");           // لا خطأ ولا إحالة
        (await Db(d => d.Referrals.AnyAsync(r => r.RefereeId == bob))).Should().BeFalse();
    }

    [Fact]
    public async Task First_completed_lesson_rewards_both_with_personal_coupons_once_only()
    {
        var (referrer, referrerId) = await RegisterWithReferral(null);
        var code = await MyReferralCode(referrer);
        var (referee, refereeId) = await RegisterWithReferral(code.ToLowerInvariant());   // الكود بلا حساسية للأحرف
        (await Db(d => d.Referrals.AnyAsync(r => r.ReferrerId == referrerId && r.RefereeId == refereeId && r.RewardedAtUtc == null))).Should().BeTrue();

        var t = await TeacherWithSlots(120m);
        await CompleteLesson(referee, t);

        var mine = await Db(d => d.Coupons.AsNoTracking().Where(c => c.OwnerUserId == refereeId).ToListAsync());
        var theirs = await Db(d => d.Coupons.AsNoTracking().Where(c => c.OwnerUserId == referrerId).ToListAsync());
        mine.Should().ContainSingle().Which.Code.Should().StartWith("REF-");
        theirs.Should().ContainSingle().Which.Value.Should().Be(Nibras.Application.Coupons.ReferralPolicy.RewardAmount);
        (await Db(d => d.Referrals.AnyAsync(r => r.RefereeId == refereeId && r.RewardedAtUtc != null))).Should().BeTrue();

        // حصة ثانية لا تكافئ ثانية
        var t2 = await TeacherWithSlots(120m);
        await CompleteLesson(referee, t2);
        (await Db(d => d.Coupons.CountAsync(c => c.OwnerUserId == refereeId))).Should().Be(1);
        (await Db(d => d.Coupons.CountAsync(c => c.OwnerUserId == referrerId))).Should().Be(1);

        var info = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/referral", referrer)));
        info.GetProperty("invited").GetInt32().Should().Be(1);
        info.GetProperty("rewarded").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task A_referral_coupon_works_for_its_owner_and_looks_invalid_to_anyone_else()
    {
        var (referrer, referrerId) = await RegisterWithReferral(null);
        var (referee, _) = await RegisterWithReferral(await MyReferralCode(referrer));
        await CompleteLesson(referee, await TeacherWithSlots(120m));
        var coupon = (await Db(d => d.Coupons.AsNoTracking().SingleAsync(c => c.OwnerUserId == referrerId))).Code;

        var t = await TeacherWithSlots(120m);
        var stranger = await RegisterLogin("Student");
        var denied = await PreviewCoupon(stranger, t, coupon);
        denied.StatusCode.Should().Be((HttpStatusCode)422);              // نفس رسالة «غير صالح»: لا يُكشف وجوده

        var ok = await PreviewCoupon(referrer, t, coupon);
        ok.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(ok)).GetProperty("discount").GetDecimal().Should().BeGreaterThan(0m);
    }
}
