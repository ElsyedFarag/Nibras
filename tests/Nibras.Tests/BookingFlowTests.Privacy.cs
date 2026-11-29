using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Nibras.Domain.Identity;

namespace Nibras.Tests;

// القسم 12.3: طلبات أصحاب البيانات: اطلاع (تصدير ذاتي)، حذف بالإخفاء، بمهلة وسجل ومسؤول.
public sealed partial class BookingFlowTests
{
    private Task<HttpResponseMessage> CreateDataRequest(string token, string type, string details = "أرغب بتنفيذ الطلب") =>
        _client.SendAsync(Req(HttpMethod.Post, "/api/v1/me/data-requests", token, new { type, details }));

    private Task<HttpResponseMessage> ResolveDataRequest(Guid id, string status, string? note = null) =>
        _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/data-requests/{id}/resolve", Staff(Roles.Support), new { status, note }));

    private async Task<string> LoginToken(string phone) =>
        (await Json(await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = phone, password = Password })))
            .GetProperty("accessToken").GetString()!;

    [Fact]
    public async Task User_creates_one_open_request_per_type_with_a_due_date()
    {
        var token = await RegisterLogin("Student");

        var created = await CreateDataRequest(token, "Correction");
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await Json(created);
        body.GetProperty("status").GetString().Should().Be("Open");
        body.GetProperty("dueAtUtc").GetDateTime().Should().BeAfter(DateTime.UtcNow.AddDays(20));
        body.GetProperty("isOverdue").GetBoolean().Should().BeFalse();

        (await CreateDataRequest(token, "Correction")).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CreateDataRequest(token, "Access")).StatusCode.Should().Be(HttpStatusCode.Created);
        (await CreateDataRequest(token, "Objection", "")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var mine = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/data-requests", token)));
        mine.GetArrayLength().Should().Be(2);

        // لا يرى غير صاحبه الطلبات
        var other = await RegisterLogin("Student");
        (await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/data-requests", other)))).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Self_export_contains_the_users_own_bookings_and_is_audited()
    {
        var c = await PaidFarBooking();
        var export = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/data-export", c.Student)));

        export.GetProperty("bookings").EnumerateArray().Select(b => b.GetProperty("id").GetGuid()).Should().Contain(c.BookingId);
        export.GetProperty("payments").GetArrayLength().Should().BeGreaterThan(0);
        export.GetProperty("account").GetProperty("identifier").GetString().Should().StartWith("+966");
        export.GetProperty("consents").GetArrayLength().Should().BeGreaterThan(0);

        // لا تظهر بيانات مستخدم آخر
        var other = await RegisterLogin("Student");
        (await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/data-export", other)))).GetProperty("bookings").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Support_processes_requests_but_cannot_complete_a_deletion_without_the_admin_action()
    {
        var token = await RegisterLogin("Student");
        var id = (await Json(await CreateDataRequest(token, "Deletion"))).GetProperty("id").GetGuid();

        (await ResolveDataRequest(id, "Rejected")).StatusCode.Should().Be(HttpStatusCode.BadRequest); // السبب مطلوب
        (await ResolveDataRequest(id, "InProgress")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ResolveDataRequest(id, "Completed")).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // غير الموظفين لا يصلون لقائمة الطلبات، والدعم لا ينفّذ الإخفاء
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/data-requests", token))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/data-requests/{id}/anonymize", Staff(Roles.Support))))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var list = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/data-requests?status=InProgress", Staff(Roles.Support))));
        list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).Should().Contain(id);

        (await ResolveDataRequest(id, "Rejected", "طلب غير مكتمل")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ResolveDataRequest(id, "InProgress")).StatusCode.Should().Be(HttpStatusCode.Conflict); // مُغلق
    }

    [Fact]
    public async Task Admin_anonymizes_an_account_after_a_deletion_request_and_login_stops_working()
    {
        var (phone, userId) = await RegisterPlainUser();
        var token = await LoginToken(phone);
        var id = (await Json(await CreateDataRequest(token, "Deletion"))).GetProperty("id").GetGuid();

        // لا تنفيذ قبل بدء المعالجة
        var admin = Staff(Roles.Admin);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/data-requests/{id}/anonymize", admin))).StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await ResolveDataRequest(id, "InProgress")).EnsureSuccessStatusCode();
        var done = await Json(await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/data-requests/{id}/anonymize", admin)));
        done.GetProperty("status").GetString().Should().Be("Completed");

        (await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = phone, password = Password })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // الحساب لا يظهر باسمه القديم بعد الإخفاء
        var found = await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/admin/rbac/users?identifier={Uri.EscapeDataString(phone)}", admin));
        found.StatusCode.Should().Be(HttpStatusCode.NotFound);
        userId.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Anonymization_is_blocked_while_the_account_has_an_active_booking()
    {
        var c = await ConfirmedFarBooking();
        var id = (await Json(await CreateDataRequest(c.Student, "Deletion"))).GetProperty("id").GetGuid();
        (await ResolveDataRequest(id, "InProgress")).EnsureSuccessStatusCode();

        var resp = await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/data-requests/{id}/anonymize", Staff(Roles.Admin)));
        resp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(resp)).GetProperty("message").GetString().Should().Contain("حجوزات");
    }
}
