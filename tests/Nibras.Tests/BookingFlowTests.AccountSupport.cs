using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Nibras.Domain.Identity;

namespace Nibras.Tests;

// دعم الحسابات: فك القفل، رمز الاستعادة، إعادة إرسال التحقق، الإخراج، التفعيل اليدوي، تغيير الجوال.
public sealed partial class BookingFlowTests
{
    private static string AcctUrl(Guid id, string action) => $"/api/v1/admin/users/{id}/{action}";
    private static object Why(string? identifier = null) => new { reason = "طلب المستخدم عبر تذكرة دعم", newIdentifier = identifier };

    private async Task<Guid> RegisterUnverified()
    {
        var phone = NewPhone();
        (await _client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            identifier = phone, password = Password, fullName = "مستخدم جديد", role = "Student",
            gender = "Female", confirmedAdult = true, termsVersion = "1.0", privacyVersion = "1.0"
        })).EnsureSuccessStatusCode();
        using var scope = factory.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().FindByNameAsync(phone))!.Id;
    }

    private async Task<string> PhoneOf(Guid id)
    {
        using var scope = factory.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().FindByIdAsync(id.ToString()))!.UserName!;
    }

    private async Task<Guid> StaffAccount()
    {
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var u = new AppUser { UserName = $"staff{Guid.NewGuid():N}@example.com", Email = $"s{Guid.NewGuid():N}@example.com", EmailConfirmed = true, LockoutEnabled = true };
        (await users.CreateAsync(u, Password)).Succeeded.Should().BeTrue();
        await users.AddToRoleAsync(u, Roles.Finance);
        return u.Id;
    }

    private Task<HttpResponseMessage> Login(string phone, string password) =>
        _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = phone, password });

    [Fact]
    public async Task Support_can_read_the_users_list_but_only_admins_get_sensitive_actions()
    {
        var support = Staff(Roles.Support);
        (await _client.SendAsync(Req(HttpMethod.Get, UsersUrl, support))).StatusCode.Should().Be(HttpStatusCode.OK);
        var student = await RegisterLogin("Student");
        (await _client.SendAsync(Req(HttpMethod.Get, UsersUrl, student))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var id = await RegisterUnverified();
        // الإيقاف والتفعيل اليدوي وتغيير الجوال ليست للدعم
        (await _client.SendAsync(Req(HttpMethod.Put, $"{UsersUrl}/{id}/suspension", support, new { suspended = true, reason = "سبب كافٍ" }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Post, AcctUrl(id, "activation"), support, Why()))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Put, AcctUrl(id, "contact"), support, Why(NewPhone())))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Support_unlocks_a_locked_account_with_a_reason_and_it_is_audited()
    {
        var support = Staff(Roles.Support);
        var (phone, id) = await RegisterPlainUser();
        for (var i = 0; i < 5; i++) await Login(phone, "Wr0ngPassword!!");
        (await Login(phone, Password)).StatusCode.Should().Be((HttpStatusCode)429);

        var list = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"{UsersUrl}?search={Uri.EscapeDataString(phone)}", support)));
        list.GetProperty("page").GetProperty("items")[0].GetProperty("lockedUntilUtc").ValueKind.Should().NotBe(System.Text.Json.JsonValueKind.Null);

        (await _client.SendAsync(Req(HttpMethod.Post, AcctUrl(id, "unlock"), support, new { reason = "" }))).IsSuccessStatusCode.Should().BeFalse();
        var done = await Json(await _client.SendAsync(Req(HttpMethod.Post, AcctUrl(id, "unlock"), support, Why())));
        done.GetProperty("lockedUntilUtc").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        (await Login(phone, Password)).StatusCode.Should().Be(HttpStatusCode.OK);

        // فكّ قفل غير موجود يُرفض
        (await _client.SendAsync(Req(HttpMethod.Post, AcctUrl(id, "unlock"), support, Why()))).StatusCode.Should().Be(HttpStatusCode.Conflict);

        var logs = await (await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/admin/audit-logs?entityId={id}", Staff(Roles.Admin)))).Content.ReadAsStringAsync();
        logs.Should().Contain("support.account_unlocked");
    }

    [Fact]
    public async Task Support_sends_a_reset_code_the_user_can_use_without_support_ever_seeing_a_password()
    {
        var support = Staff(Roles.Support);
        var (phone, id) = await RegisterPlainUser();

        (await _client.SendAsync(Req(HttpMethod.Post, AcctUrl(id, "password-reset"), support, Why()))).StatusCode.Should().Be(HttpStatusCode.OK);
        var code = factory.Otp.LastCodeFor(phone, OtpPurpose.ResetPassword);

        const string fresh = "N3wStr0ngPassw0rd";
        (await _client.PostAsJsonAsync("/api/v1/auth/reset-password", new { identifier = phone, code, newPassword = fresh })).EnsureSuccessStatusCode();
        (await Login(phone, fresh)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Login(phone, Password)).IsSuccessStatusCode.Should().BeFalse();
    }

    [Fact]
    public async Task Support_resends_verification_to_an_unverified_account_and_admin_can_activate_it_manually()
    {
        var support = Staff(Roles.Support);
        var id = await RegisterUnverified();
        var phone = await PhoneOf(id);

        // الحساب المفعّل لا يحتاج رمز تحقق، وغير المفعّل لا يُرسل له رمز استعادة
        (await _client.SendAsync(Req(HttpMethod.Post, AcctUrl(id, "password-reset"), support, Why()))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await _client.SendAsync(Req(HttpMethod.Post, AcctUrl(id, "verification"), support, Why()))).StatusCode.Should().Be(HttpStatusCode.OK);
        var code = factory.Otp.LastCodeFor(phone, OtpPurpose.VerifyAccount);
        (await _client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { identifier = phone, code })).EnsureSuccessStatusCode();
        (await _client.SendAsync(Req(HttpMethod.Post, AcctUrl(id, "verification"), support, Why()))).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // تفعيل يدوي لحساب آخر لم يصله الرمز
        var other = await RegisterUnverified();
        var otherPhone = await PhoneOf(other);
        (await Login(otherPhone, Password)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var activated = await Json(await _client.SendAsync(Req(HttpMethod.Post, AcctUrl(other, "activation"), Staff(Roles.Admin), Why())));
        activated.GetProperty("isVerified").GetBoolean().Should().BeTrue();
        (await Login(otherPhone, Password)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Admin_changes_a_login_phone_and_the_new_one_must_be_verified()
    {
        var admin = Staff(Roles.Admin);
        var (oldPhone, id) = await RegisterPlainUser();
        var (takenPhone, _) = await RegisterPlainUser();
        var fresh = NewPhone();

        // لا ينقل رقمًا مستخدمًا في حساب آخر
        (await _client.SendAsync(Req(HttpMethod.Put, AcctUrl(id, "contact"), admin, Why(takenPhone)))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await _client.SendAsync(Req(HttpMethod.Put, AcctUrl(id, "contact"), admin, Why("ليس رقمًا")))).IsSuccessStatusCode.Should().BeFalse();

        (await _client.SendAsync(Req(HttpMethod.Put, AcctUrl(id, "contact"), admin, Why(fresh)))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Login(oldPhone, Password)).IsSuccessStatusCode.Should().BeFalse();
        (await Login(fresh, Password)).StatusCode.Should().Be(HttpStatusCode.Forbidden); // غير مفعّل بعد

        var code = factory.Otp.LastCodeFor(fresh, OtpPurpose.VerifyAccount);
        (await _client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { identifier = fresh, code })).EnsureSuccessStatusCode();
        (await Login(fresh, Password)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Sign_out_revokes_sessions_and_support_cannot_touch_staff_accounts_but_admin_can()
    {
        var support = Staff(Roles.Support);
        var (phone, id) = await RegisterPlainUser();
        (await _client.SendAsync(Req(HttpMethod.Post, AcctUrl(id, "sign-out"), support, Why()))).StatusCode.Should().Be(HttpStatusCode.OK);

        var staffId = await StaffAccount();
        (await _client.SendAsync(Req(HttpMethod.Post, AcctUrl(staffId, "sign-out"), support, Why()))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Post, AcctUrl(staffId, "sign-out"), Staff(Roles.Admin), Why()))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.SendAsync(Req(HttpMethod.Post, AcctUrl(Guid.NewGuid(), "sign-out"), support, Why()))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
