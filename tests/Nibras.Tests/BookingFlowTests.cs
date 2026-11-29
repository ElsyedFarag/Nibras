using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nibras.Application.Abstractions;
using Nibras.Application.Bookings;
using Nibras.Domain.Bookings;
using Nibras.Domain.Identity;
using Nibras.Infrastructure.Persistence;

namespace Nibras.Tests;

/// <summary>
/// اختبارات تكامل للحجز. التزامن الحقيقي (طلبان متوازيان) يحتاج SQL Server؛ هنا نختبر التسلسل:
/// الأول ينجح والثاني SLOT_UNAVAILABLE، وهو ما يضمنه الفهرس الفريد المُرشَّح + رمز التزامن في الإنتاج.
/// </summary>
public sealed partial class BookingFlowTests(NibrasFactory factory) : IClassFixture<NibrasFactory>
{
    private const string Password = "Str0ngPassw0rd";
    private static readonly byte[] Pdf = "%PDF-1.4\n1 0 obj\n<<>>\nendobj\n%%EOF"u8.ToArray();
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D];

    private readonly HttpClient _client = factory.CreateClient(
        new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });

    // ───────── مساعدات ─────────

    private static string NewPhone() => "+9665" + Random.Shared.Next(10_000_000, 99_999_999);

    private HttpRequestMessage Req(HttpMethod m, string url, string? token = null, object? body = null, string? idem = null)
    {
        var r = new HttpRequestMessage(m, url);
        if (token is not null) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) r.Content = JsonContent.Create(body);
        if (idem is not null) r.Headers.Add("Idempotency-Key", idem);
        return r;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private async Task<string> RegisterLogin(string role, string gender = "Female")
    {
        var phone = NewPhone();
        (await _client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            identifier = phone, password = Password, fullName = "مستخدم اختبار", role,
            gender, confirmedAdult = true, termsVersion = "1.0", privacyVersion = "1.0"
        })).EnsureSuccessStatusCode();
        var code = factory.Otp.LastCodeFor(phone, OtpPurpose.VerifyAccount);
        (await _client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { identifier = phone, code })).EnsureSuccessStatusCode();
        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = phone, password = Password });
        login.EnsureSuccessStatusCode();
        return (await Json(login)).GetProperty("accessToken").GetString()!;
    }

    private string Staff(string role)
    {
        using var scope = factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ITokenService>()
            .CreateAccessToken(new AppUser { UserName = "staff@example.com" }, [role], Guid.NewGuid(), true).Value;
    }

    private async Task<int> FirstId(string url) => (await Json(await _client.GetAsync(url)))[0].GetProperty("id").GetInt32();

    private async Task Upload(string token, string type, byte[] bytes)
    {
        var content = new MultipartFormDataContent { { new StringContent(type), "documentType" }, { new ByteArrayContent(bytes), "file", "d.bin" } };
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/teacher/documents") { Content = content };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        (await _client.SendAsync(req)).EnsureSuccessStatusCode();
    }

    private sealed record TeacherCtx(string Token, Guid Id, int SubjectId, int StageId, Guid SlotId);

    /// <summary>مدرس أونلاين معتمد ومنشور بسعر 120 وحصة 60 دقيقة، وتوفره يوميًا 10:00–14:00 (الرياض).</summary>
    private async Task<TeacherCtx> TeacherWithSlots(decimal price = 120m)
    {
        var token = await RegisterLogin("Teacher");
        var subjectId = await FirstId("/api/v1/subjects");
        var stageId = await FirstId("/api/v1/education-stages");

        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/profile", token, new
        {
            displayName = "الأستاذة نور", legalName = "نور اختبار", bio = "مدرسة", experience = "5 سنوات",
            qualification = "بكالوريوس", languages = new[] { "ar" }, lessonModes = "Online"
        }))).EnsureSuccessStatusCode();
        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/subjects", token, new
        {
            offers = new[] { new { subjectId, stageId, mode = "Online", price, durationMinutes = 60 } }
        }))).EnsureSuccessStatusCode();
        await Upload(token, "NationalIdOrIqama", Png);
        await Upload(token, "Qualification", Pdf);

        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/profile/submit", token))).EnsureSuccessStatusCode();
        var id = (await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/profile", token)))).GetProperty("userId").GetGuid();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/teachers/{id}/decision", Staff(Roles.TeacherReviewer),
            new { decision = "Approve" }))).EnsureSuccessStatusCode();
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/profile/publish", token))).EnsureSuccessStatusCode();

        var rules = Enum.GetNames<DayOfWeek>().Select(d => new
        {
            dayOfWeek = d, startLocal = "10:00:00", endLocal = "14:00:00", slotMinutes = 60, bufferMinutes = 0, mode = "Online"
        }).ToArray();
        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/availability-rules", token, new { rules }))).EnsureSuccessStatusCode();

        var slots = await Slots(id);
        slots.Should().NotBeEmpty();
        return new TeacherCtx(token, id, subjectId, stageId, slots[0]);
    }

    private async Task<List<Guid>> Slots(Guid teacherId)
    {
        var resp = await _client.GetAsync($"/api/v1/teachers/{teacherId}/availability?mode=Online");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await Json(resp)).EnumerateArray().Select(s => s.GetProperty("slotId").GetGuid()).ToList();
    }

    private Task<HttpResponseMessage> Book(string token, TeacherCtx t, Guid? slot = null, string? key = null) =>
        _client.SendAsync(Req(HttpMethod.Post, "/api/v1/bookings", token, new
        {
            slotId = slot ?? t.SlotId, subjectId = t.SubjectId, stageId = t.StageId, mode = "Online", guardianAcknowledged = false
        }, key ?? Guid.NewGuid().ToString("N")));

    private async Task ConfirmPayment(Guid bookingId)
    {
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new ConfirmBookingPaymentCommand(bookingId));
    }

    private static async Task<string?> ErrorCode(HttpResponseMessage r) =>
        (await Json(r)).GetProperty("errors")[0].GetProperty("code").GetString();

    // ───────── الإنشاء والتزامن (FR-BKG-03/04) ─────────

    [Fact]
    public async Task Booking_takes_price_from_server_holds_the_slot_and_second_booker_gets_slot_unavailable()
    {
        var t = await TeacherWithSlots(price: 120m);
        var s1 = await RegisterLogin("Student");
        var s2 = await RegisterLogin("Student");

        var first = await Book(s1, t);
        first.StatusCode.Should().Be(HttpStatusCode.Created);
        var b = await Json(first);
        b.GetProperty("status").GetString().Should().Be("PendingTeacherApproval");
        b.GetProperty("price").GetDecimal().Should().Be(120m);
        b.GetProperty("total").GetDecimal().Should().Be(120m);

        var second = await Book(s2, t);
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCode(second)).Should().Be("SLOT_UNAVAILABLE");

        (await Slots(t.Id)).Should().NotContain(t.SlotId); // الفترة المحجوزة اختفت من المتاح
    }

    [Fact]
    public async Task Idempotency_key_replays_the_same_booking_and_rejects_a_different_request()
    {
        var t = await TeacherWithSlots();
        var student = await RegisterLogin("Student");
        var slots = await Slots(t.Id);

        var key = Guid.NewGuid().ToString("N");
        var first = await Book(student, t, key: key);
        first.StatusCode.Should().Be(HttpStatusCode.Created);
        var id = (await Json(first)).GetProperty("id").GetGuid();

        var replay = await Book(student, t, key: key);
        replay.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(replay)).GetProperty("id").GetGuid().Should().Be(id);

        var different = await Book(student, t, slot: slots[1], key: key);
        different.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCode(different)).Should().Be("DUPLICATE_REQUEST");

        var missing = await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/bookings", student, new
        {
            slotId = slots[2], subjectId = t.SubjectId, stageId = t.StageId, mode = "Online", guardianAcknowledged = false
        }));
        missing.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Only_customers_can_book_and_unknown_slots_are_unavailable()
    {
        var t = await TeacherWithSlots();

        (await Book(t.Token, t)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var student = await RegisterLogin("Student");
        var gone = await Book(student, t, slot: Guid.NewGuid());
        gone.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    // ───────── IDOR والصلاحيات ─────────

    [Fact]
    public async Task Booking_is_visible_only_to_its_participants()
    {
        var t = await TeacherWithSlots();
        var owner = await RegisterLogin("Student");
        var stranger = await RegisterLogin("Student");
        var otherTeacher = await RegisterLogin("Teacher");
        var id = (await Json(await Book(owner, t))).GetProperty("id").GetGuid();

        (await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{id}", owner))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{id}", t.Token))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{id}", stranger))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/accept", otherTeacher))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/cancel", stranger, new { reason = "x" }))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/accept", owner))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ───────── دورة الحياة (FR-BKG-07/08) ─────────

    [Fact]
    public async Task Accept_then_payment_confirms_and_cancel_matches_the_preview()
    {
        var t = await TeacherWithSlots(price: 120m);
        var student = await RegisterLogin("Student");
        var id = (await Json(await Book(student, t))).GetProperty("id").GetGuid();

        var accepted = await Json(await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/accept", t.Token)));
        accepted.GetProperty("status").GetString().Should().Be("PendingPayment");

        // في انتظار الدفع لا يوجد إلغاء من الطالب (جدول 7.1) ولا بدء
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/cancel", student, new { reason = "x" })))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/start", t.Token, new { startCode = "" })))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        await ConfirmPayment(id);
        var confirmed = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{id}", student)));
        confirmed.GetProperty("status").GetString().Should().Be("Confirmed");
        confirmed.GetProperty("startCode").ValueKind.Should().Be(JsonValueKind.Null); // أونلاين: لا رمز بدء

        var preview = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{id}/cancellation-preview", student)));
        preview.GetProperty("canCancel").GetBoolean().Should().BeTrue();
        var expected = preview.GetProperty("totalRefund").GetDecimal();

        var cancelled = await Json(await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/cancel", student, new { reason = "ظرف طارئ" })));
        cancelled.GetProperty("status").GetString().Should().Be("Cancelled");
        cancelled.GetProperty("refundAmount").GetDecimal().Should().Be(expected); // المعروض = المسترد (FR-BKG-08)

        (await Slots(t.Id)).Should().Contain(t.SlotId); // عادت الفترة للمتاح

        // حالة نهائية: لا إلغاء ثانٍ
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/cancel", student, new { reason = "x" })))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Teacher_cancellation_of_confirmed_booking_requires_reason_and_refunds_in_full()
    {
        var t = await TeacherWithSlots(price: 120m);
        var student = await RegisterLogin("Student");
        var id = (await Json(await Book(student, t))).GetProperty("id").GetGuid();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/accept", t.Token))).EnsureSuccessStatusCode();
        await ConfirmPayment(id);

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/cancel", t.Token, new { reason = "" })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var cancelled = await Json(await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/cancel", t.Token, new { reason = "مرض" })));
        cancelled.GetProperty("refundAmount").GetDecimal().Should().Be(120m);
    }

    [Fact]
    public async Task Rejecting_requires_a_reason_and_frees_the_slot()
    {
        var t = await TeacherWithSlots();
        var student = await RegisterLogin("Student");
        var id = (await Json(await Book(student, t))).GetProperty("id").GetGuid();

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/reject", t.Token, new { reason = "" })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var rejected = await Json(await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/reject", t.Token, new { reason = "غير متفرغ" })));
        rejected.GetProperty("status").GetString().Should().Be("Rejected");
        (await Slots(t.Id)).Should().Contain(t.SlotId);

        // الفترة قابلة للحجز من جديد
        (await Book(await RegisterLogin("Student"), t)).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    // ───────── المهل (FR-BKG-06) ─────────

    [Fact]
    public async Task Maintenance_expires_overdue_requests_and_releases_their_slots()
    {
        var t = await TeacherWithSlots();
        var student = await RegisterLogin("Student");
        var id = (await Json(await Book(student, t))).GetProperty("id").GetGuid();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
            var b = await db.Bookings.SingleAsync(x => x.Id == id);
            b.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();

            var result = await scope.ServiceProvider.GetRequiredService<IBookingMaintenance>().RunAsync(default);
            result.Expired.Should().BeGreaterThanOrEqualTo(1);
        }

        var after = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{id}", student)));
        after.GetProperty("status").GetString().Should().Be("Expired");
        (await Slots(t.Id)).Should().Contain(t.SlotId);

        // تأخر المدرس بعد الانتهاء: 409 (الحالة لم تعد قابلة للقبول)
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/accept", t.Token))).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    // ───────── FR-TCH-08: إيقاف المدرس ─────────

    [Fact]
    public async Task Suspending_a_teacher_expires_pending_requests_and_flags_confirmed_ones_for_review()
    {
        var t = await TeacherWithSlots();
        var slots = await Slots(t.Id);
        var s1 = await RegisterLogin("Student");
        var s2 = await RegisterLogin("Student");

        var pendingId = (await Json(await Book(s1, t, slot: slots[0]))).GetProperty("id").GetGuid();
        var confirmedId = (await Json(await Book(s2, t, slot: slots[1]))).GetProperty("id").GetGuid();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{confirmedId}/accept", t.Token))).EnsureSuccessStatusCode();
        await ConfirmPayment(confirmedId);

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/teachers/{t.Id}/decision", Staff(Roles.TeacherReviewer),
            new { decision = "Suspend", reason = "مخالفة اختبارية" }))).EnsureSuccessStatusCode();

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
        var pending = await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == pendingId);
        var confirmed = await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == confirmedId);

        pending.Status.Should().Be(BookingStatus.Expired);
        confirmed.Status.Should().Be(BookingStatus.Confirmed);
        confirmed.NeedsManualReview.Should().BeTrue();
        (await db.AvailabilitySlots.AsNoTracking().SingleAsync(s => s.Id == slots[0])).Status.Should().Be(SlotStatus.Open);
    }

    // ───────── سجل الحالات ─────────

    [Fact]
    public async Task Every_status_change_is_recorded_in_history()
    {
        var t = await TeacherWithSlots();
        var student = await RegisterLogin("Student");
        var id = (await Json(await Book(student, t))).GetProperty("id").GetGuid();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/accept", t.Token))).EnsureSuccessStatusCode();
        await ConfirmPayment(id);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
        var history = await db.BookingStatusHistory.AsNoTracking().Where(h => h.BookingId == id).OrderBy(h => h.CreatedAtUtc).ToListAsync();

        history.Select(h => h.NewStatus).Should().Contain([
            BookingStatus.PendingTeacherApproval, BookingStatus.PendingPayment, BookingStatus.Confirmed]);
        history.First().OldStatus.Should().BeNull();
    }
}
