using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nibras.Domain.Identity;
using Nibras.Infrastructure.Notifications;
using Nibras.Infrastructure.Persistence;

namespace Nibras.Tests;

// FR-LOC-07: إشعار ولي الأمر عند بدء الحصة المنزلية وانتهائها + صندوق الإشعارات.
// هذا أيضًا أول اختبار لحجز منزلي كامل (حي، منطقة خدمة، عنوان، إقرار، رمز بدء).
public sealed partial class BookingFlowTests
{
    private const string ChildName = "ريان";

    private sealed record HomeCtx(string TeacherToken, Guid TeacherId, string ParentToken, Guid BookingId);

    /// <summary>حجز منزلي مؤكد (دُفع) لابن قاصر من ولي أمر، مع مدرسة تخدم الحي.</summary>
    private async Task<HomeCtx> ConfirmedHomeBooking()
    {
        var admin = Staff(Roles.Admin);
        var cityId = await FirstId("/api/v1/cities");
        var district = await Json(await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/admin/catalog/districts", admin,
            new { cityId, nameAr = "حي " + Guid.NewGuid().ToString("N")[..6], nameEn = "District", isActive = true })));
        var districtId = district.GetProperty("id").GetInt32();

        var token = await RegisterLogin("Teacher");
        var subjectId = await FirstId("/api/v1/subjects");
        var stageId = await FirstId("/api/v1/education-stages");
        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/profile", token, new
        {
            displayName = "الأستاذة هدى", legalName = "هدى اختبار", bio = "مدرسة", experience = "5 سنوات",
            qualification = "بكالوريوس", languages = new[] { "ar" }, lessonModes = "Home"
        }))).EnsureSuccessStatusCode();
        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/subjects", token, new
        {
            offers = new[] { new { subjectId, stageId, mode = "Home", price = 120m, durationMinutes = 60 } }
        }))).EnsureSuccessStatusCode();
        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/service-areas", token, new
        {
            areas = new[] { new { districtId, travelFee = 20m, isActive = true } }
        }))).EnsureSuccessStatusCode();
        await Upload(token, "NationalIdOrIqama", Png);
        await Upload(token, "Qualification", Pdf);
        await Upload(token, "CriminalRecord", Pdf); // مطلوب للدروس المنزلية
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/profile/submit", token))).EnsureSuccessStatusCode();
        var teacherId = (await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/profile", token)))).GetProperty("userId").GetGuid();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/teachers/{teacherId}/decision", Staff(Roles.TeacherReviewer),
            new { decision = "Approve" }))).EnsureSuccessStatusCode();
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/profile/publish", token))).EnsureSuccessStatusCode();

        var rules = Enum.GetNames<DayOfWeek>().Select(d => new
        {
            dayOfWeek = d, startLocal = "10:00:00", endLocal = "14:00:00", slotMinutes = 60, bufferMinutes = 0, mode = "Home"
        }).ToArray();
        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/availability-rules", token, new { rules }))).EnsureSuccessStatusCode();

        var parent = await RegisterLogin("Parent");
        var child = await Json(await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/me/dependents", parent, new
        {
            fullName = ChildName, gender = "Male", dateOfBirth = "2014-05-01", relationship = "Mother", guardianDataConsentVersion = "1.0"
        })));
        child.GetProperty("id").GetGuid(); // يتأكد من نجاح الإنشاء
        var childId = child.GetProperty("id").GetGuid();

        var address = await Json(await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/me/addresses", parent,
            new { districtId, label = "المنزل", details = "شارع 1 فيلا 2", isDefault = true })));
        var addressId = address.GetProperty("id").GetGuid();

        var slotsResp = await _client.GetAsync($"/api/v1/teachers/{teacherId}/availability?mode=Home&districtId={districtId}");
        slotsResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var slotId = (await Json(slotsResp)).EnumerateArray().First().GetProperty("slotId").GetGuid();

        var booked = await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/bookings", parent, new
        {
            slotId, subjectId, stageId, mode = "Home", addressId, beneficiaryId = childId, guardianAcknowledged = true
        }, Guid.NewGuid().ToString("N")));
        booked.StatusCode.Should().Be(HttpStatusCode.Created);
        var bookingId = (await Json(booked)).GetProperty("id").GetGuid();

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{bookingId}/accept", token))).EnsureSuccessStatusCode();
        await ConfirmPayment(bookingId);
        return new HomeCtx(token, teacherId, parent, bookingId);
    }

    /// <summary>يحرّك موعد الحجز ليبدأ الآن (لا ساعة مزيفة في اختبارات التكامل).</summary>
    private async Task MoveBookingToNow(Guid bookingId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
        var b = await db.Bookings.SingleAsync(x => x.Id == bookingId);
        b.StartUtc = DateTime.UtcNow.AddMinutes(-5);
        b.EndUtc = DateTime.UtcNow.AddMinutes(55);
        await db.SaveChangesAsync();
    }

    private async Task<JsonElement> Notifications(string token, string query = "") =>
        await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/notifications" + query, token)));

    /// <summary>تنبيهات الحصة المنزلية فقط (lesson.*) بنفس شكل قائمة الإشعارات، لأن بقية دورة الحجز تُشعر الطرفين أيضًا.</summary>
    private async Task<JsonElement> LessonAlerts(string token, string query = "")
    {
        var all = await Notifications(token, "?pageSize=100");
        var items = all.GetProperty("items").EnumerateArray()
            .Where(i => i.GetProperty("type").GetString()!.StartsWith("lesson.", StringComparison.Ordinal))
            .Where(i => !query.Contains("unreadOnly=true") || !i.GetProperty("isRead").GetBoolean())
            .ToList();
        var json = JsonSerializer.Serialize(new
        {
            items,
            totalCount = items.Count,
            unreadCount = items.Count(i => !i.GetProperty("isRead").GetBoolean())
        });
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    [Fact]
    public async Task Guardian_is_notified_when_a_home_lesson_starts_and_ends_without_address_or_code()
    {
        var ctx = await ConfirmedHomeBooking();
        await MoveBookingToNow(ctx.BookingId);

        var booking = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{ctx.BookingId}", ctx.ParentToken)));
        var code = booking.GetProperty("startCode").GetString();
        code.Should().NotBeNullOrEmpty();

        (await LessonAlerts(ctx.ParentToken)).GetProperty("totalCount").GetInt32().Should().Be(0);

        // رمز خاطئ لا يُنشئ إشعارًا
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{ctx.BookingId}/start", ctx.TeacherToken, new { startCode = "0000" == code ? "1111" : "0000" })))
            .StatusCode.Should().Be((HttpStatusCode)422);
        (await LessonAlerts(ctx.ParentToken)).GetProperty("totalCount").GetInt32().Should().Be(0);

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{ctx.BookingId}/start", ctx.TeacherToken, new { startCode = code })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var afterStart = await LessonAlerts(ctx.ParentToken);
        afterStart.GetProperty("totalCount").GetInt32().Should().Be(1);
        afterStart.GetProperty("unreadCount").GetInt32().Should().Be(1);
        var started = afterStart.GetProperty("items")[0];
        started.GetProperty("type").GetString().Should().Be("lesson.home_started");
        started.GetProperty("bookingId").GetGuid().Should().Be(ctx.BookingId);
        started.GetProperty("body").GetString().Should().Contain("الأستاذة هدى").And.Contain(ChildName);

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{ctx.BookingId}/complete", ctx.TeacherToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var afterEnd = await LessonAlerts(ctx.ParentToken);
        afterEnd.GetProperty("totalCount").GetInt32().Should().Be(2);
        var types = afterEnd.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("type").GetString()!).ToList();
        types.Should().BeEquivalentTo("lesson.home_started", "lesson.home_ended");

        // لا عنوان ولا رمز بدء ولا تفاصيل عنوان في أي نص
        foreach (var n in afterEnd.GetProperty("items").EnumerateArray())
        {
            var text = n.GetProperty("title").GetString() + " " + n.GetProperty("body").GetString();
            text.Should().NotContain(code!).And.NotContain("شارع 1").And.NotContain("فيلا");
        }

        // المدرسة لا تتلقى إشعارات ولي الأمر
        (await LessonAlerts(ctx.TeacherToken)).GetProperty("totalCount").GetInt32().Should().Be(0);

        // الإرسال الخارجي (التجريبي) تلقّى الحدثين
        var sent = factory.Services.GetRequiredService<InMemoryOutboundNotifier>().Sent
            .Where(s => s.Body.Contains(ChildName)).Select(s => s.Type).ToList();
        sent.Should().Contain(["lesson.home_started", "lesson.home_ended"]);
    }

    [Fact]
    public async Task Notifications_are_private_and_can_be_marked_read()
    {
        var ctx = await ConfirmedHomeBooking();
        await MoveBookingToNow(ctx.BookingId);
        var code = (await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{ctx.BookingId}", ctx.ParentToken))))
            .GetProperty("startCode").GetString();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{ctx.BookingId}/start", ctx.TeacherToken, new { startCode = code })))
            .EnsureSuccessStatusCode();
        await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{ctx.BookingId}/complete", ctx.TeacherToken));

        var list = await LessonAlerts(ctx.ParentToken);
        var first = list.GetProperty("items")[0].GetProperty("id").GetGuid();

        // غريب لا يقرأ ولا يعلّم إشعار غيره
        var stranger = await RegisterLogin("Parent");
        (await Notifications(stranger)).GetProperty("totalCount").GetInt32().Should().Be(0);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/me/notifications/{first}/read", stranger))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/notifications"))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // تعليم إشعار كمقروء، مرتان دون خطأ
        for (var i = 0; i < 2; i++)
            (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/me/notifications/{first}/read", ctx.ParentToken))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await LessonAlerts(ctx.ParentToken)).GetProperty("unreadCount").GetInt32().Should().Be(1);
        (await LessonAlerts(ctx.ParentToken, "?unreadOnly=true")).GetProperty("totalCount").GetInt32().Should().Be(1);

        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/me/notifications/read-all", ctx.ParentToken))).EnsureSuccessStatusCode();
        (await LessonAlerts(ctx.ParentToken)).GetProperty("unreadCount").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Online_lessons_and_adult_self_bookings_do_not_notify_anyone()
    {
        var t = await TeacherWithSlots();
        var student = await RegisterLogin("Student");
        var id = (await Json(await Book(student, t))).GetProperty("id").GetGuid();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/accept", t.Token))).EnsureSuccessStatusCode();
        await ConfirmPayment(id);
        await MoveBookingToNow(id);

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/start", t.Token, new { startCode = "" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/complete", t.Token))).EnsureSuccessStatusCode();

        (await LessonAlerts(student)).GetProperty("totalCount").GetInt32().Should().Be(0);
    }
}
