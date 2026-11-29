using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Nibras.Application.Abstractions;
using Nibras.Domain.Identity;

namespace Nibras.Tests;

// إدارة المستخدمين: بحث وتصفية وإيقاف/إعادة تفعيل بسبب مسجَّل، للمدير فقط.
public sealed partial class BookingFlowTests
{
    private const string UsersUrl = "/api/v1/admin/users";

    [Fact]
    public async Task Admin_users_list_is_for_admins_only()
    {
        (await _client.GetAsync(UsersUrl)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var student = await RegisterLogin("Student");
        (await _client.SendAsync(Req(HttpMethod.Get, UsersUrl, student))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Get, UsersUrl, Staff(Roles.Finance)))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Get, UsersUrl, Staff(Roles.Admin)))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Admin_finds_a_user_by_phone_or_name_and_filters_by_role_and_status()
    {
        var admin = Staff(Roles.Admin);
        var (phone, userId) = await RegisterPlainUser();

        var byPhone = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"{UsersUrl}?search={Uri.EscapeDataString(phone)}", admin)));
        var item = byPhone.GetProperty("page").GetProperty("items").EnumerateArray().Single();
        item.GetProperty("id").GetGuid().Should().Be(userId);
        item.GetProperty("isVerified").GetBoolean().Should().BeTrue();
        item.GetProperty("roles").EnumerateArray().Select(x => x.GetString()).Should().Equal("Student");

        var byName = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"{UsersUrl}?search={Uri.EscapeDataString("موظف مستقبلي")}&role=Student", admin)));
        byName.GetProperty("page").GetProperty("totalCount").GetInt32().Should().BeGreaterThan(0);

        var noAdmins = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"{UsersUrl}?search={Uri.EscapeDataString(phone)}&role=Admin", admin)));
        noAdmins.GetProperty("page").GetProperty("items").GetArrayLength().Should().Be(0);

        var counts = byPhone.GetProperty("counts");
        counts.GetProperty("total").GetInt32().Should().BeGreaterThan(0);

        (await _client.SendAsync(Req(HttpMethod.Get, $"{UsersUrl}?status=Nope", admin))).IsSuccessStatusCode.Should().BeFalse();
    }

    [Fact]
    public async Task Suspending_needs_a_reason_blocks_login_and_reinstating_restores_it()
    {
        var admin = Staff(Roles.Admin);
        var (phone, userId) = await RegisterPlainUser();
        var url = $"{UsersUrl}/{userId}/suspension";

        // السبب مطلوب عند الإيقاف
        (await _client.SendAsync(Req(HttpMethod.Put, url, admin, new { suspended = true, reason = "" }))).IsSuccessStatusCode.Should().BeFalse();

        var suspended = await Json(await _client.SendAsync(Req(HttpMethod.Put, url, admin, new { suspended = true, reason = "شكاوى متكررة من الطلاب" })));
        suspended.GetProperty("isSuspended").GetBoolean().Should().BeTrue();

        var blocked = await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = phone, password = Password });
        blocked.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var listed = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"{UsersUrl}?status=Suspended&search={Uri.EscapeDataString(phone)}", admin)));
        listed.GetProperty("page").GetProperty("items").GetArrayLength().Should().Be(1);

        // إعادة التفعيل لا تحتاج سببًا
        (await _client.SendAsync(Req(HttpMethod.Put, url, admin, new { suspended = false }))).EnsureSuccessStatusCode();
        (await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = phone, password = Password })).StatusCode.Should().Be(HttpStatusCode.OK);

        // الإيقاف والتفعيل مسجَّلان في التدقيق
        var logs = await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/admin/audit-logs?entityId={userId}", admin));
        var text = await logs.Content.ReadAsStringAsync();
        text.Should().Contain("admin.user_suspended").And.Contain("admin.user_reinstated");
    }

    [Fact]
    public async Task Admin_cannot_suspend_themselves_and_unknown_users_are_not_found()
    {
        var (phone, userId) = await RegisterPlainUser();
        string selfToken;
        using (var scope = factory.Services.CreateScope())
            selfToken = scope.ServiceProvider.GetRequiredService<ITokenService>()
                .CreateAccessToken(new AppUser { Id = userId, UserName = phone }, [Roles.Admin], Guid.NewGuid(), true).Value;

        (await _client.SendAsync(Req(HttpMethod.Put, $"{UsersUrl}/{userId}/suspension", selfToken, new { suspended = true, reason = "تجربة إيقاف النفس" })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Put, $"{UsersUrl}/{Guid.NewGuid()}/suspension", Staff(Roles.Admin), new { suspended = true, reason = "مستخدم غير موجود" })))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_suspended_teacher_disappears_from_public_search_and_profile()
    {
        var admin = Staff(Roles.Admin);
        var t = await TeacherWithSlots();
        (await _client.GetAsync($"/api/v1/teachers/{t.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);

        (await _client.SendAsync(Req(HttpMethod.Put, $"{UsersUrl}/{t.Id}/suspension", admin, new { suspended = true, reason = "مخالفة سياسة المنصة" })))
            .EnsureSuccessStatusCode();

        (await _client.GetAsync($"/api/v1/teachers/{t.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
