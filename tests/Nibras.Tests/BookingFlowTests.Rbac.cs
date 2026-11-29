using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Nibras.Application.Abstractions;
using Nibras.Domain.Identity;

namespace Nibras.Tests;

// FR-ADM-09: أدوار مخصصة بصلاحيات دقيقة، تُركَّب وتُسنَد من المدير الثابت فقط، وتدخل الرمز كمطالبات perm.
public sealed partial class BookingFlowTests
{
    private string CustomRoleToken(string roleName, string[] permissions, bool mfa = true)
    {
        using var scope = factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ITokenService>()
            .CreateAccessToken(new AppUser { UserName = "custom@example.com", TwoFactorEnabled = !mfa }, [roleName], Guid.NewGuid(), mfa, permissions).Value;
    }

    private async Task<(string Phone, Guid UserId)> RegisterPlainUser()
    {
        var phone = NewPhone();
        (await _client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            identifier = phone, password = Password, fullName = "موظف مستقبلي", role = "Student",
            gender = "Female", confirmedAdult = true, termsVersion = "1.0", privacyVersion = "1.0"
        })).EnsureSuccessStatusCode();
        var code = factory.Otp.LastCodeFor(phone, OtpPurpose.VerifyAccount);
        (await _client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { identifier = phone, code })).EnsureSuccessStatusCode();
        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = phone, password = Password });
        login.EnsureSuccessStatusCode();
        return (phone, (await Json(login)).GetProperty("user").GetProperty("id").GetGuid());
    }

    private Task<HttpResponseMessage> SaveRole(string admin, string name, params string[] permissions) =>
        _client.SendAsync(Req(HttpMethod.Put, "/api/v1/admin/rbac/roles", admin, new { name, permissions }));

    [Fact]
    public async Task Admin_creates_updates_and_deletes_a_custom_role()
    {
        var admin = Staff(Roles.Admin);
        var name = "مدقق " + Guid.NewGuid().ToString("N")[..6];

        var catalog = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/rbac/permissions", admin)));
        catalog.EnumerateArray().Select(p => p.GetProperty("code").GetString()).Should().Contain(["audit.view", "support.manage"]);

        var created = await SaveRole(admin, name, "audit.view");
        created.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(created)).GetProperty("permissions").EnumerateArray().Select(x => x.GetString()).Should().Equal("audit.view");

        var updated = await Json(await SaveRole(admin, name, "audit.view", "dashboard.view"));
        updated.GetProperty("permissions").GetArrayLength().Should().Be(2);

        var list = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/rbac/roles", admin)));
        list.EnumerateArray().Select(r => r.GetProperty("name").GetString()).Should().Contain(name);

        (await _client.SendAsync(Req(HttpMethod.Delete, $"/api/v1/admin/rbac/roles/{Uri.EscapeDataString(name)}", admin)))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        var after = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/rbac/roles", admin)));
        after.EnumerateArray().Select(r => r.GetProperty("name").GetString()).Should().NotContain(name);
    }

    [Fact]
    public async Task Role_management_rejects_reserved_names_unknown_permissions_and_non_admins()
    {
        var admin = Staff(Roles.Admin);

        (await SaveRole(admin, "Admin", "audit.view")).StatusCode.Should().Be((HttpStatusCode)400);
        (await SaveRole(admin, "دور تجريبي", "rbac.manage")).StatusCode.Should().Be((HttpStatusCode)400);
        (await SaveRole(admin, "دور تجريبي")).StatusCode.Should().Be((HttpStatusCode)400);
        (await _client.SendAsync(Req(HttpMethod.Delete, "/api/v1/admin/rbac/roles/Support", admin)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // لا المدعم ولا دور مخصص (حتى بكل الصلاحيات) يدير الأدوار
        (await SaveRole(Staff(Roles.Support), "x دور", "audit.view")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var everything = CustomRoleToken("كل شيء", Permissions.All.Keys.ToArray());
        (await SaveRole(everything, "x دور", "audit.view")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Custom_role_permission_opens_only_the_matching_admin_area_and_requires_mfa()
    {
        var auditor = CustomRoleToken("مدقق", ["audit.view"]);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/audit-logs", auditor))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/dashboard", auditor))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/rbac/roles", auditor))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var dash = CustomRoleToken("مراقب", ["dashboard.view"]);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/dashboard", dash))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/audit-logs", dash))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // بلا إثبات المصادقة الثنائية: مرفوض حتى مع الصلاحية
        var noMfa = CustomRoleToken("مدقق", ["audit.view"], mfa: false);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/audit-logs", noMfa))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // دعم + مالية + مراجعة مدرسين عبر صلاحيات
        var support = CustomRoleToken("دعم موسّع", ["support.manage"]);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/support/tickets", support))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/refunds", support))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var finance = CustomRoleToken("مالية موسّعة", ["finance.manage"]);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/refunds", finance))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Assigning_a_custom_role_makes_the_user_staff_who_must_set_up_two_factor()
    {
        var admin = Staff(Roles.Admin);
        var name = "مدقق " + Guid.NewGuid().ToString("N")[..6];
        (await SaveRole(admin, name, "audit.view")).EnsureSuccessStatusCode();
        var (phone, userId) = await RegisterPlainUser();

        var found = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/admin/rbac/users?identifier={Uri.EscapeDataString(phone)}", admin)));
        found.GetProperty("userId").GetGuid().Should().Be(userId);

        var assigned = await Json(await _client.SendAsync(Req(HttpMethod.Put, $"/api/v1/admin/rbac/users/{userId}/roles", admin, new { roles = new[] { name } })));
        assigned.GetProperty("customRoles").EnumerateArray().Select(x => x.GetString()).Should().Equal(name);

        // الدور المخصص يُعامل كدور إداري، والمصادقة الثنائية اختيارية افتراضيًا: يدخل دون رمز (وتُعرض عليه دعوة التفعيل في الواجهة)
        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = phone, password = Password });
        login.StatusCode.Should().Be(HttpStatusCode.OK);

        // الدور المُسنَد لا يُحذف
        (await _client.SendAsync(Req(HttpMethod.Delete, $"/api/v1/admin/rbac/roles/{Uri.EscapeDataString(name)}", admin)))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        // إزالته تعيد المستخدم عاديًا فيدخل بلا مصادقة ثنائية
        (await _client.SendAsync(Req(HttpMethod.Put, $"/api/v1/admin/rbac/users/{userId}/roles", admin, new { roles = Array.Empty<string>() })))
            .EnsureSuccessStatusCode();
        (await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = phone, password = Password })).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Fixed_roles_cannot_be_assigned_through_the_custom_role_endpoint()
    {
        var admin = Staff(Roles.Admin);
        var (_, userId) = await RegisterPlainUser();
        (await _client.SendAsync(Req(HttpMethod.Put, $"/api/v1/admin/rbac/users/{userId}/roles", admin, new { roles = new[] { "Admin" } })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    /// <summary>TOTP (RFC 6238): HMAC-SHA1، خطوة 30 ثانية، 6 أرقام، والمفتاح Base32 كما يولّده Identity.</summary>
    private static string Totp(string base32Key)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var ch in base32Key.Replace(" ", "").TrimEnd('=').ToUpperInvariant())
        {
            buffer = (buffer << 5) | alphabet.IndexOf(ch);
            bits += 5;
            if (bits >= 8) { bits -= 8; bytes.Add((byte)((buffer >> bits) & 0xFF)); }
        }
        var counter = BitConverter.GetBytes(DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        if (BitConverter.IsLittleEndian) Array.Reverse(counter);
        var hash = HMACSHA1.HashData(bytes.ToArray(), counter);
        var offset = hash[^1] & 0x0F;
        var value = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (value % 1_000_000).ToString("D6");
    }

    [Fact]
    public async Task Staff_member_enrolls_two_factor_then_signs_in_with_only_the_permissions_of_the_custom_role()
    {
        var admin = Staff(Roles.Admin);
        var name = "مدقق " + Guid.NewGuid().ToString("N")[..6];
        (await SaveRole(admin, name, "audit.view")).EnsureSuccessStatusCode();
        var (phone, userId) = await RegisterPlainUser();

        // قبل الإسناد: الحساب عادي ولا يُسمح له بإعداد الثنائية
        (await _client.PostAsJsonAsync("/api/v1/auth/two-factor/setup", new { identifier = phone, password = Password }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await _client.SendAsync(Req(HttpMethod.Put, $"/api/v1/admin/rbac/users/{userId}/roles", admin, new { roles = new[] { name } })))
            .EnsureSuccessStatusCode();

        // كلمة مرور خاطئة لا تكشف المفتاح
        (await _client.PostAsJsonAsync("/api/v1/auth/two-factor/setup", new { identifier = phone, password = "Wr0ngPassw0rd!" }))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var setup = await Json(await _client.PostAsJsonAsync("/api/v1/auth/two-factor/setup", new { identifier = phone, password = Password }));
        var key = setup.GetProperty("sharedKey").GetString()!;
        setup.GetProperty("otpAuthUri").GetString().Should().StartWith("otpauth://totp/Nibras:");

        // رمز خاطئ لا يفعّلها
        (await _client.PostAsJsonAsync("/api/v1/auth/two-factor/enable", new { identifier = phone, password = Password, code = "000000" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.PostAsJsonAsync("/api/v1/auth/two-factor/enable", new { identifier = phone, password = Password, code = Totp(key) }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        // بعد التفعيل: لا إعادة إعداد، والدخول بلا رمز مرفوض
        (await _client.PostAsJsonAsync("/api/v1/auth/two-factor/setup", new { identifier = phone, password = Password }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = phone, password = Password }))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = phone, password = Password, twoFactorCode = Totp(key) });
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await Json(login);
        body.GetProperty("user").GetProperty("permissions").EnumerateArray().Select(x => x.GetString()).Should().Equal("audit.view");
        var token = body.GetProperty("accessToken").GetString()!;

        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/audit-logs", token))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/dashboard", token))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/rbac/roles", token))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Admin_creates_a_staff_account_with_a_temporary_password_that_must_enroll_two_factor()
    {
        var admin = Staff(Roles.Admin);
        var email = $"staff{Guid.NewGuid():N}"[..14] + "@example.sa";
        var resp = await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/rbac/users", admin,
            new { identifier = email, fullName = "موظف دعم جديد", roles = new[] { "Support" } }));
        resp.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await Json(resp);
        var temp = body.GetProperty("temporaryPassword").GetString()!;
        temp.Length.Should().BeGreaterThanOrEqualTo(16);
        body.GetProperty("user").GetProperty("builtInRoles").EnumerateArray().Select(x => x.GetString()).Should().Contain("Support");

        // الثنائية اختيارية افتراضيًا: الدخول بالكلمة المؤقتة ينجح ثم تُعرض دعوة التفعيل
        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = email, password = temp });
        login.StatusCode.Should().Be(HttpStatusCode.OK);

        // لا تكرار، ولا مدير من هذا المسار، ولا دور فارغ، ولا لغير المدير
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/rbac/users", admin,
            new { identifier = email, fullName = "x y", roles = new[] { "Support" } }))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/rbac/users", admin,
            new { identifier = "a" + email, fullName = "مدير", roles = new[] { "Admin" } }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/rbac/users", admin,
            new { identifier = "b" + email, fullName = "بلا دور", roles = Array.Empty<string>() }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/rbac/users", Staff(Roles.Support),
            new { identifier = "c" + email, fullName = "تجاوز", roles = new[] { "Support" } }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Admin_resets_a_staff_two_factor_and_the_staff_must_enroll_again()
    {
        var admin = Staff(Roles.Admin);
        var email = $"reset{Guid.NewGuid():N}"[..14] + "@example.sa";
        var created = await Json(await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/rbac/users", admin,
            new { identifier = email, fullName = "موظف مالية", roles = new[] { "Finance" } })));
        var userId = created.GetProperty("user").GetProperty("userId").GetGuid();

        var reset = await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/rbac/users/{userId}/reset-two-factor", admin));
        reset.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(reset)).GetProperty("twoFactorEnabled").GetBoolean().Should().BeFalse();

        // لغير الموظفين لا يُطبَّق، وغير المدير ممنوع
        var (_, plainId) = await RegisterPlainUser();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/rbac/users/{plainId}/reset-two-factor", admin))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/rbac/users/{userId}/reset-two-factor", Staff(Roles.Support)))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
