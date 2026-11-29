using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Nibras.Application.Abstractions;
using Nibras.Domain.Identity;
using Nibras.Infrastructure.Notifications;
using Nibras.Infrastructure.Persistence;

namespace Nibras.Tests;

public sealed class NibrasFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly string _storageRoot = Path.Combine(Path.GetTempPath(), "nibras-tests-" + Guid.NewGuid().ToString("N"));

    public NibrasFactory() => _connection.Open();

    public InMemoryOtpSender Otp => Services.GetRequiredService<InMemoryOtpSender>();

    /// <summary>بوابة الدفع التجريبية (مثيل واحد لكل مصنع) لمحاكاة المزود في الاختبارات.</summary>
    public Nibras.Infrastructure.Payments.FakePaymentGateway Fake => Services.GetRequiredService<Nibras.Infrastructure.Payments.FakePaymentGateway>();

    public const string WebhookSecret = "test-webhook-secret-0123456789";

    /// <summary>يُفشل الحفظ مرة واحدة عند تحويل استرداد إلى Succeeded (محاكاة فشل القاعدة بعد نجاح المزود).</summary>
    public FailRefundCommitInterceptor FailRefundCommit { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        // أسرار اختبار فقط، ليست أسرارًا حقيقية
        builder.UseSetting("Jwt:SigningKey", new string('s', 48));
        builder.UseSetting("Otp:HmacKey", new string('o', 48));
        builder.UseSetting("Storage:UrlSigningKey", new string('u', 48));
        builder.UseSetting("Storage:RootPath", _storageRoot);
        // مفاتيح Data Protection في مجلد مؤقت لكل مثيل: يمنع تسابق الاختبارات المتوازية على ملفات مجلد المصدر
        builder.UseSetting("DataProtection:KeysPath", Path.Combine(_storageRoot, "dp-keys"));
        builder.UseSetting("RateLimiting:SearchPermitPerMinute", "100000");
        builder.UseSetting("Payments:Provider", "Fake");
        builder.UseSetting("Payments:PayoutHoldHours", "0");
        builder.UseSetting("Payments:WebhookSecret", WebhookSecret);
        builder.UseSetting("Jobs:Enabled", "false"); // لا مهام خلفية أثناء الاختبارات؛ تُستدعى الصيانة يدويًا
        builder.UseSetting("RateLimiting:AuthPermitPerMinute", "100000");
        builder.UseSetting("RateLimiting:OtpPermitPer5Minutes", "100000");
        builder.UseSetting("RateLimiting:GlobalPermitPerMinute", "1000000");

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<NibrasDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<NibrasDbContext>>();
            services.AddDbContext<NibrasDbContext>(o => o.UseSqlite(_connection).AddInterceptors(FailRefundCommit));
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;

        _connection.Dispose();
        try { if (Directory.Exists(_storageRoot)) Directory.Delete(_storageRoot, recursive: true); } catch (IOException) { }
    }
}

public sealed class AuthIntegrationTests(NibrasFactory factory) : IClassFixture<NibrasFactory>
{
    private const string Password = "Str0ngPassw0rd";
    private const string CookieName = "nibras_rt";

    private readonly HttpClient _client = factory.CreateClient(
        new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });

    // ───────── مساعدات ─────────

    private static string NewPhone() => "+9665" + Random.Shared.Next(10_000_000, 99_999_999);

    private async Task RegisterAndVerify(string phone, string role = "Parent")
    {
        var reg = await _client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            identifier = phone, password = Password, fullName = "مستخدم اختبار", role,
            gender = "Male", confirmedAdult = true, termsVersion = "1.0", privacyVersion = "1.0"
        });
        reg.StatusCode.Should().Be(HttpStatusCode.Accepted);

        var code = factory.Otp.LastCodeFor(phone, OtpPurpose.VerifyAccount);
        code.Should().NotBeNull();

        var verify = await _client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { identifier = phone, code });
        verify.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static string ExtractRefreshCookie(HttpResponseMessage resp)
    {
        var header = resp.Headers.GetValues("Set-Cookie").Single(h => h.StartsWith(CookieName + "="));
        return header.Split(';')[0][(CookieName.Length + 1)..];
    }

    private async Task<(string Access, string Refresh, HttpResponseMessage Response)> Login(string phone, string? password = null)
    {
        var resp = await _client.PostAsJsonAsync("/api/v1/auth/login",
            new { identifier = phone, password = password ?? Password });
        if (resp.StatusCode != HttpStatusCode.OK) return ("", "", resp);

        var json = await resp.Content.ReadFromJsonAsync<JsonElement>();
        return (json.GetProperty("accessToken").GetString()!, ExtractRefreshCookie(resp), resp);
    }

    private Task<HttpResponseMessage> Refresh(string refreshToken, bool clientHeader = true)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        req.Headers.Add("Cookie", $"{CookieName}={refreshToken}");
        if (clientHeader) req.Headers.Add("X-Nibras-Client", "web");
        return _client.SendAsync(req);
    }

    private HttpRequestMessage Authed(HttpMethod method, string url, string accessToken, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (body is not null) req.Content = JsonContent.Create(body);
        return req;
    }

    private static async Task<string?> FirstErrorCode(HttpResponseMessage resp)
    {
        var json = await resp.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("errors")[0].GetProperty("code").GetString();
    }

    // ───────── FR-AUTH-01 ─────────

    [Fact]
    public async Task Login_before_verification_is_rejected()
    {
        var phone = NewPhone();
        await _client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            identifier = phone, password = Password, fullName = "مستخدم اختبار", role = "Parent",
            gender = "Male", confirmedAdult = true, termsVersion = "1.0", privacyVersion = "1.0"
        });

        var (_, _, resp) = await Login(phone);

        resp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await FirstErrorCode(resp)).Should().Be("ACCOUNT_NOT_VERIFIED");
    }

    [Fact]
    public async Task Duplicate_registration_does_not_reveal_the_account()
    {
        var phone = NewPhone();
        await RegisterAndVerify(phone);

        var again = await _client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            identifier = phone, password = Password, fullName = "مستخدم اختبار", role = "Parent",
            gender = "Male", confirmedAdult = true, termsVersion = "1.0", privacyVersion = "1.0"
        });

        again.StatusCode.Should().Be(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task Staff_role_cannot_self_register()
    {
        var resp = await _client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            identifier = NewPhone(), password = Password, fullName = "مستخدم اختبار", role = "Admin",
            gender = "Male", confirmedAdult = true, termsVersion = "1.0", privacyVersion = "1.0"
        });

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await FirstErrorCode(resp)).Should().Be("VALIDATION_FAILED");
    }

    [Fact]
    public async Task Weak_password_is_rejected()
    {
        var resp = await _client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            identifier = NewPhone(), password = "short1A", fullName = "مستخدم اختبار", role = "Parent",
            gender = "Male", confirmedAdult = true, termsVersion = "1.0", privacyVersion = "1.0"
        });

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Five_wrong_otp_attempts_invalidate_the_code()
    {
        var phone = NewPhone();
        await _client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            identifier = phone, password = Password, fullName = "مستخدم اختبار", role = "Parent",
            gender = "Male", confirmedAdult = true, termsVersion = "1.0", privacyVersion = "1.0"
        });
        var correct = factory.Otp.LastCodeFor(phone, OtpPurpose.VerifyAccount)!;
        var wrong = correct == "000000" ? "111111" : "000000";

        for (var i = 0; i < 5; i++)
        {
            var bad = await _client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { identifier = phone, code = wrong });
            bad.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        }

        var last = await _client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { identifier = phone, code = correct });
        last.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await FirstErrorCode(last)).Should().Be("OTP_INVALID");
    }

    // ───────── FR-AUTH-04/06 ─────────

    [Fact]
    public async Task Login_returns_access_token_and_hardened_cookie_but_no_refresh_token_in_body()
    {
        var phone = NewPhone();
        await RegisterAndVerify(phone);

        var (access, _, resp) = await Login(phone);

        access.Should().NotBeNullOrEmpty();
        var cookie = resp.Headers.GetValues("Set-Cookie").Single(h => h.StartsWith(CookieName + "=")).ToLowerInvariant();
        cookie.Should().Contain("httponly").And.Contain("secure").And.Contain("samesite=strict");

        var body = await resp.Content.ReadAsStringAsync();
        body.ToLowerInvariant().Should().NotContain("refreshtoken");
    }

    [Fact]
    public async Task Account_locks_after_five_failed_logins()
    {
        var phone = NewPhone();
        await RegisterAndVerify(phone);

        for (var i = 0; i < 4; i++)
        {
            var (_, _, bad) = await Login(phone, "Wr0ngPassword!!");
            bad.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        // المحاولة الخامسة تُخبر بالقفل ومدته فورًا
        var (_, _, fifth) = await Login(phone, "Wr0ngPassword!!");
        fifth.StatusCode.Should().Be((HttpStatusCode)429);
        (await FirstErrorCode(fifth)).Should().Be("ACCOUNT_LOCKED");

        var (_, _, locked) = await Login(phone); // حتى بكلمة المرور الصحيحة
        locked.StatusCode.Should().Be((HttpStatusCode)429);
        locked.Headers.RetryAfter!.Delta!.Value.TotalSeconds.Should().BeInRange(1, 15 * 60);
        var json = await locked.Content.ReadFromJsonAsync<JsonElement>(); // الجسم يُقرأ مرة واحدة فقط
        json.GetProperty("errors")[0].GetProperty("code").GetString().Should().Be("ACCOUNT_LOCKED");
        json.GetProperty("retryAfterSeconds").GetInt32().Should().BeInRange(1, 15 * 60);
        json.GetProperty("message").GetString().Should().Contain("حاول بعد").And.Contain("دقيقة");
    }

    [Fact]
    public async Task Refresh_rotates_and_reuse_of_an_old_token_revokes_the_whole_family()
    {
        var phone = NewPhone();
        await RegisterAndVerify(phone);
        var (_, rt1, _) = await Login(phone);

        var first = await Refresh(rt1);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        var rt2 = ExtractRefreshCookie(first);
        rt2.Should().NotBe(rt1);

        var reuse = await Refresh(rt1);                       // إعادة استخدام الرمز القديم
        reuse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var afterReuse = await Refresh(rt2);                  // العائلة كلها أُبطلت
        afterReuse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Refresh_without_client_header_is_forbidden()
    {
        var phone = NewPhone();
        await RegisterAndVerify(phone);
        var (_, rt, _) = await Login(phone);

        var resp = await Refresh(rt, clientHeader: false);

        resp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Logout_revokes_the_session()
    {
        var phone = NewPhone();
        await RegisterAndVerify(phone);
        var (_, rt, _) = await Login(phone);

        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout");
        req.Headers.Add("Cookie", $"{CookieName}={rt}");
        req.Headers.Add("X-Nibras-Client", "web");
        (await _client.SendAsync(req)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await Refresh(rt)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ───────── استعادة الوصول (FR-AUTH-02) ─────────

    [Fact]
    public async Task Password_reset_works_once_and_ends_existing_sessions()
    {
        var phone = NewPhone();
        await RegisterAndVerify(phone);
        var (_, rt, _) = await Login(phone);

        // الرد لا يكشف وجود الحساب: نفس الاستجابة لحساب غير موجود
        var unknown = await _client.PostAsJsonAsync("/api/v1/auth/forgot-password", new { identifier = NewPhone() });
        unknown.StatusCode.Should().Be(HttpStatusCode.Accepted);

        var forgot = await _client.PostAsJsonAsync("/api/v1/auth/forgot-password", new { identifier = phone });
        forgot.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var code = factory.Otp.LastCodeFor(phone, OtpPurpose.ResetPassword)!;

        const string newPassword = "N3wStr0ngPassw0rd";
        var reset = await _client.PostAsJsonAsync("/api/v1/auth/reset-password",
            new { identifier = phone, code, newPassword });
        reset.StatusCode.Should().Be(HttpStatusCode.OK);

        var replay = await _client.PostAsJsonAsync("/api/v1/auth/reset-password",
            new { identifier = phone, code, newPassword = "An0therStr0ngPass" });
        replay.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity); // وحيد الاستخدام

        (await Refresh(rt)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Login(phone, Password)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Login(phone, newPassword)).Response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ───────── FR-AUTH-05/08: الصلاحيات ─────────

    [Fact]
    public async Task Protected_endpoint_without_token_returns_401_in_the_standard_error_shape()
    {
        var resp = await _client.GetAsync("/api/v1/me/profile");

        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var json = await resp.Content.ReadFromJsonAsync<JsonElement>();
        json.GetProperty("statusCode").GetInt32().Should().Be(401);
        json.GetProperty("traceId").GetString().Should().NotBeNullOrEmpty();
        json.GetProperty("errors")[0].GetProperty("code").GetString().Should().Be("UNAUTHENTICATED");
    }

    [Fact]
    public async Task Garbage_bearer_token_returns_401()
    {
        var resp = await _client.SendAsync(Authed(HttpMethod.Get, "/api/v1/me/profile", "not-a-jwt"));
        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Customer_cannot_reach_admin_endpoint()
    {
        var phone = NewPhone();
        await RegisterAndVerify(phone, "Student");
        var (access, _, _) = await Login(phone);

        var resp = await _client.SendAsync(Authed(HttpMethod.Get, "/api/v1/admin/whoami", access));

        resp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await FirstErrorCode(resp)).Should().Be("FORBIDDEN");
    }

    [Fact]
    public async Task Admin_role_without_mfa_claim_is_forbidden_and_with_it_is_allowed()
    {
        using var scope = factory.Services.CreateScope();
        var tokens = scope.ServiceProvider.GetRequiredService<ITokenService>();
        // مسؤول فعّل المصادقة الثنائية لكنه لم يتحقق منها في هذه الجلسة
        var admin = new AppUser { UserName = "admin@example.com", TwoFactorEnabled = true };

        var withoutMfa = tokens.CreateAccessToken(admin, [Roles.Admin], Guid.NewGuid(), mfaVerified: false);
        var withMfa = tokens.CreateAccessToken(admin, [Roles.Admin], Guid.NewGuid(), mfaVerified: true);

        (await _client.SendAsync(Authed(HttpMethod.Get, "/api/v1/admin/whoami", withoutMfa.Value)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Authed(HttpMethod.Get, "/api/v1/admin/whoami", withMfa.Value)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ───────── FR-AUTH-07: التابعون ─────────

    [Fact]
    public async Task Only_parent_can_manage_dependents_and_dependent_must_be_a_minor()
    {
        var parentPhone = NewPhone();
        await RegisterAndVerify(parentPhone, "Parent");
        var (parentToken, _, _) = await Login(parentPhone);

        var studentPhone = NewPhone();
        await RegisterAndVerify(studentPhone, "Student");
        var (studentToken, _, _) = await Login(studentPhone);

        var adultDob = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-25).ToString("yyyy-MM-dd");
        var childDob = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-10).ToString("yyyy-MM-dd");

        object Body(string dob) => new
        {
            fullName = "ابن اختبار", gender = "Male", dateOfBirth = dob,
            relationship = "Father", guardianDataConsentVersion = "1.0"
        };

        (await _client.SendAsync(Authed(HttpMethod.Post, "/api/v1/me/dependents", studentToken, Body(childDob))))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await _client.SendAsync(Authed(HttpMethod.Post, "/api/v1/me/dependents", parentToken, Body(adultDob))))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var created = await _client.SendAsync(Authed(HttpMethod.Post, "/api/v1/me/dependents", parentToken, Body(childDob)));
        created.StatusCode.Should().Be(HttpStatusCode.Created);

        var list = await _client.SendAsync(Authed(HttpMethod.Get, "/api/v1/me/dependents", parentToken));
        var items = await list.Content.ReadFromJsonAsync<JsonElement>();
        items.GetArrayLength().Should().Be(1);

        // وليّ آخر لا يرى هذا التابع (عزل البيانات)
        var otherPhone = NewPhone();
        await RegisterAndVerify(otherPhone, "Parent");
        var (otherToken, _, _) = await Login(otherPhone);
        var otherList = await _client.SendAsync(Authed(HttpMethod.Get, "/api/v1/me/dependents", otherToken));
        (await otherList.Content.ReadFromJsonAsync<JsonElement>()).GetArrayLength().Should().Be(0);
    }

    // ───────── الجلسات والموافقات ─────────

    [Fact]
    public async Task Session_list_marks_current_and_cannot_revoke_someone_elses_session()
    {
        var a = NewPhone();
        await RegisterAndVerify(a);
        var (tokenA, _, _) = await Login(a);

        var b = NewPhone();
        await RegisterAndVerify(b);
        var (tokenB, _, _) = await Login(b);

        var sessionsA = await (await _client.SendAsync(Authed(HttpMethod.Get, "/api/v1/me/sessions", tokenA)))
            .Content.ReadFromJsonAsync<JsonElement>();
        sessionsA.GetArrayLength().Should().Be(1);
        sessionsA[0].GetProperty("isCurrent").GetBoolean().Should().BeTrue();
        var familyA = sessionsA[0].GetProperty("familyId").GetGuid();

        var steal = await _client.SendAsync(Authed(HttpMethod.Delete, $"/api/v1/me/sessions/{familyA}", tokenB));
        steal.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var own = await _client.SendAsync(Authed(HttpMethod.Delete, $"/api/v1/me/sessions/{familyA}", tokenA));
        own.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Consent_required_is_empty_after_registration_and_rejects_stale_versions()
    {
        var phone = NewPhone();
        await RegisterAndVerify(phone);
        var (token, _, _) = await Login(phone);

        var required = await (await _client.SendAsync(Authed(HttpMethod.Get, "/api/v1/me/consents/required", token)))
            .Content.ReadFromJsonAsync<JsonElement>();
        required.GetArrayLength().Should().Be(0);

        var stale = await _client.SendAsync(Authed(HttpMethod.Post, "/api/v1/me/consents", token,
            new { documentType = "Terms", version = "0.1" }));
        stale.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}


/// <summary>أداة اختبار: تُفشل حفظ تحويل استرداد إلى Succeeded مرة واحدة عند تفعيلها.</summary>
public sealed class FailRefundCommitInterceptor : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
{
    public volatile bool ArmNext;

    public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
        Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
        Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (ArmNext && eventData.Context!.ChangeTracker.Entries<Nibras.Domain.Payments.Refund>()
                .Any(e => e.State == Microsoft.EntityFrameworkCore.EntityState.Modified && e.Entity.Status == Nibras.Domain.Payments.RefundStatus.Succeeded))
        {
            ArmNext = false;
            throw new Microsoft.EntityFrameworkCore.DbUpdateException("simulated database failure after the provider succeeded");
        }

        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }
}
