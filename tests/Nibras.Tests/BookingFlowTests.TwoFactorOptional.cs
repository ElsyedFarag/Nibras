using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using FluentAssertions;
using Nibras.Application.Common;
using Nibras.Domain.Identity;

namespace Nibras.Tests;

// المصادقة الثنائية لحسابات الإدارة اختيارية افتراضيًا: دخول دون رمز، ودعوة تفعيل بمفتاح وباركود، وبعد التفعيل يصبح الرمز مطلوبًا.
public sealed partial class BookingFlowTests
{
    private async Task<(string Phone, string Token)> SignInAuditorWithoutTwoFactor()
    {
        var admin = Staff(Roles.Admin);
        var name = "مدقق اختياري " + Guid.NewGuid().ToString("N")[..6];
        (await SaveRole(admin, name, "audit.view")).EnsureSuccessStatusCode();
        var (phone, userId) = await RegisterPlainUser();
        (await _client.SendAsync(Req(HttpMethod.Put, $"/api/v1/admin/rbac/users/{userId}/roles", admin, new { roles = new[] { name } })))
            .EnsureSuccessStatusCode();
        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = phone, password = Password });
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        return (phone, (await Json(login)).GetProperty("accessToken").GetString()!);
    }

    [Fact]
    public async Task Staff_without_two_factor_can_use_the_admin_area_and_is_offered_enrollment()
    {
        var (_, token) = await SignInAuditorWithoutTwoFactor();

        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/audit-logs", token))).StatusCode.Should().Be(HttpStatusCode.OK);

        var status = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/two-factor", token)));
        status.GetProperty("isStaff").GetBoolean().Should().BeTrue();
        status.GetProperty("enabled").GetBoolean().Should().BeFalse();
        status.GetProperty("required").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Signed_in_staff_enables_two_factor_with_password_and_code_then_must_use_the_code()
    {
        var (phone, token) = await SignInAuditorWithoutTwoFactor();

        // كلمة المرور تُطلب مجددًا قبل كشف المفتاح
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/me/two-factor/setup", token, new { password = "Wr0ngPassw0rd!" })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest); // لا 401: الواجهة تفسّره انتهاءً للجلسة
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/me/two-factor/setup", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var setup = await Json(await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/me/two-factor/setup", token, new { password = Password })));
        var key = setup.GetProperty("sharedKey").GetString()!;
        setup.GetProperty("otpAuthUri").GetString().Should().StartWith("otpauth://totp/Nibras:").And.Contain(key);

        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/me/two-factor/enable", token, new { password = Password, code = "000000" })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/me/two-factor/enable", token, new { password = Password, code = Totp(key) })))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        // لا إعادة إعداد، والدخول يتطلب الرمز الآن
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/me/two-factor/setup", token, new { password = Password })))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = phone, password = Password }))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = phone, password = Password, twoFactorCode = Totp(key) }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Customer_enables_two_factor_must_use_the_code_and_can_disable_it_with_password_and_code()
    {
        var (phone, _) = await RegisterPlainUser();
        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = phone, password = Password });
        var token = (await Json(login)).GetProperty("accessToken").GetString()!;

        var status = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/two-factor", token)));
        status.GetProperty("isStaff").GetBoolean().Should().BeFalse();
        status.GetProperty("enabled").GetBoolean().Should().BeFalse();
        (await _client.GetAsync("/api/v1/me/two-factor")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // التعطيل قبل التفعيل مرفوض
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/me/two-factor/disable", token, new { password = Password, code = "000000" })))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        var setup = await Json(await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/me/two-factor/setup", token, new { password = Password })));
        var key = setup.GetProperty("sharedKey").GetString()!;
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/me/two-factor/enable", token, new { password = Password, code = Totp(key) })))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var after = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/two-factor", token)));
        after.GetProperty("enabled").GetBoolean().Should().BeTrue();
        after.GetProperty("canDisable").GetBoolean().Should().BeTrue();

        // الدخول يتطلب الرمز لحساب عميل أيضًا
        (await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = phone, password = Password }))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = phone, password = Password, twoFactorCode = Totp(key) }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // الإلغاء يتطلب كلمة المرور والرمز معًا
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/me/two-factor/disable", token, new { password = "Wr0ngPassw0rd!", code = Totp(key) })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/me/two-factor/disable", token, new { password = Password, code = "000000" })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/me/two-factor/disable", token, new { password = Password, code = Totp(key) })))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = phone, password = Password }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("true", false, true)]    // مُثبتة دائمًا مقبولة
    [InlineData("off", false, true)]     // لم تُفعَّل + الوضع الاختياري
    [InlineData("off", true, false)]     // لم تُفعَّل + الوضع الإلزامي = مرفوض
    [InlineData("", false, false)]       // لا مطالبة (مفعّلة لكن غير مُثبتة)
    [InlineData("true", true, true)]
    public void Staff_security_policy_accepts_the_right_mfa_claims(string mfaClaim, bool required, bool accepted)
    {
        var claims = new List<Claim> { new("sub", Guid.NewGuid().ToString()) };
        if (mfaClaim != "") claims.Add(new Claim("mfa", mfaClaim));
        var user = new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
        new StaffSecurityOptions { RequireStaffTwoFactor = required }.Accepts(user).Should().Be(accepted);
    }
}
