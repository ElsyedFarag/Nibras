using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nibras.Application.Abstractions;
using Nibras.Application.Bookings;
using Nibras.Application.Notifications;
using Nibras.Domain.Notifications;
using Nibras.Infrastructure.Notifications;
using Nibras.Infrastructure.Persistence;

namespace Nibras.Tests;

// الملحق ج (FR-NTF-01) وتفضيلات الإشعار (FR-NTF-03).
public sealed partial class BookingFlowTests
{
    private async Task<List<string>> NotificationTypes(string token) =>
        (await Notifications(token, "?pageSize=100")).GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("type").GetString()!).ToList();

    private Task<HttpResponseMessage> PutPrefs(string token, params object[] items) =>
        _client.SendAsync(Req(HttpMethod.Put, "/api/v1/me/notification-preferences", token, new { items }));

    private IReadOnlyList<SentNotification> SentTo(Guid userId) =>
        factory.Services.GetRequiredService<InMemoryOutboundNotifier>().Sent.Where(s => s.UserId == userId).ToList();

    /// <summary>معرّف المستخدم من مطالبة sub في JWT (لا حاجة لنقطة API).</summary>
    private static Task<Guid> UserIdOf(string token)
    {
        var payload = token.Split('.')[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
        using var doc = JsonDocument.Parse(Convert.FromBase64String(payload));
        var sub = doc.RootElement.TryGetProperty("sub", out var s) ? s
            : doc.RootElement.GetProperty("http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier");
        return Task.FromResult(Guid.Parse(sub.GetString()!));
    }

    // ───────── مصفوفة الإشعارات ─────────

    [Fact]
    public async Task Booking_lifecycle_notifies_the_parties_per_the_matrix()
    {
        var t = await TeacherWithSlots();
        var student = await RegisterLogin("Student");
        var id = (await Json(await Book(student, t))).GetProperty("id").GetGuid();

        (await NotificationTypes(t.Token)).Should().Contain("booking.requested");                // طلب جديد → المدرس
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/accept", t.Token))).EnsureSuccessStatusCode();
        (await NotificationTypes(student)).Should().Contain("booking.accepted");                 // قبول → الطالب
        (await NotificationTypes(t.Token)).Should().Contain("teacher.approved");                 // اعتماد المدرس

        await ConfirmPayment(id);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/cancel", student, new { reason = "ظرف" }))).EnsureSuccessStatusCode();
        (await NotificationTypes(student)).Should().Contain("booking.cancelled");                // إلغاء → الطرفان
        (await NotificationTypes(t.Token)).Should().Contain("booking.cancelled");
    }

    [Fact]
    public async Task Rejection_and_expiry_notify_the_student_and_both_parties_respectively()
    {
        var t = await TeacherWithSlots();
        var student = await RegisterLogin("Student");
        var rejected = (await Json(await Book(student, t))).GetProperty("id").GetGuid();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{rejected}/reject", t.Token, new { reason = "غير متاح" }))).EnsureSuccessStatusCode();
        (await NotificationTypes(student)).Should().Contain("booking.rejected");

        var student2 = await RegisterLogin("Student");
        var expired = (await Json(await Book(student2, t))).GetProperty("id").GetGuid();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
            (await db.Bookings.SingleAsync(x => x.Id == expired)).ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<IBookingMaintenance>().RunAsync(default);
        }
        (await NotificationTypes(student2)).Should().Contain("booking.expired");
        (await NotificationTypes(t.Token)).Should().Contain("booking.expired");
    }

    [Fact]
    public async Task Completion_asks_the_student_for_a_review()
    {
        var c = await CompletedBooking();
        (await NotificationTypes(c.Student)).Should().Contain("review.requested");
        (await NotificationTypes(c.Teacher.Token)).Should().NotContain("review.requested");
    }

    [Fact]
    public void Every_known_type_has_a_category_and_always_includes_in_app()
    {
        foreach (var type in NotificationCatalog.KnownTypes)
        {
            NotificationCatalog.Get(type).Channels.Should().HaveFlag(NotificationChannels.InApp, type);
            NotificationCatalog.Resolve(type, null).Should().HaveFlag(NotificationChannels.InApp, type);
        }
        // نوع مجهول: داخل التطبيق فقط، فلا يُرسل خارجيًا بالخطأ
        NotificationCatalog.Resolve("something.new", null).Should().Be(NotificationChannels.InApp);
    }

    // ───────── التفضيلات: القرار ─────────

    [Fact]
    public void Channel_resolution_respects_preferences_except_for_mandatory_types()
    {
        var emailOff = new NotificationPreference { EmailEnabled = false, SmsEnabled = false };
        var smsOn = new NotificationPreference { EmailEnabled = true, SmsEnabled = true };

        NotificationCatalog.Resolve("booking.requested", null).Should().Be(NotificationChannels.InApp | NotificationChannels.Email);
        NotificationCatalog.Resolve("booking.requested", emailOff).Should().Be(NotificationChannels.InApp);

        // SMS: للتذكيرات فقط وبتفعيل صريح
        NotificationCatalog.Resolve("booking.reminder_1h", null).Should().Be(NotificationChannels.InApp | NotificationChannels.Email);
        NotificationCatalog.Resolve("booking.reminder_1h", smsOn).Should().Be(NotificationChannels.InApp | NotificationChannels.Email | NotificationChannels.Sms);
        NotificationCatalog.Resolve("booking.requested", smsOn).Should().NotHaveFlag(NotificationChannels.Sms);

        // النظامي/الأمني لا يتأثر بأي تفضيل (FR-NTF-03)
        NotificationCatalog.Resolve("lesson.home_started", emailOff).Should().Be(NotificationChannels.InApp | NotificationChannels.Sms);
        NotificationCatalog.Resolve("dispute.decided", emailOff).Should().Be(NotificationChannels.InApp | NotificationChannels.Email);
    }

    // ───────── التفضيلات: الواجهة ─────────

    [Fact]
    public async Task Preferences_default_then_update_and_persist()
    {
        var u = await RegisterLogin("Student");
        var d = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/notification-preferences", u)));
        var items = d.GetProperty("items").EnumerateArray().ToList();
        items.Should().HaveCount(5);
        items.Should().OnlyContain(i => i.GetProperty("email").GetBoolean() && !i.GetProperty("sms").GetBoolean());
        items.Single(i => i.GetProperty("category").GetString() == "Reminders").GetProperty("smsAvailable").GetBoolean().Should().BeTrue();
        items.Single(i => i.GetProperty("category").GetString() == "Bookings").GetProperty("smsAvailable").GetBoolean().Should().BeFalse();

        (await PutPrefs(u, new { category = "Bookings", email = false, sms = false }, new { category = "Reminders", email = true, sms = true }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var after = (await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/notification-preferences", u)))).GetProperty("items").EnumerateArray().ToList();
        after.Single(i => i.GetProperty("category").GetString() == "Bookings").GetProperty("email").GetBoolean().Should().BeFalse();
        after.Single(i => i.GetProperty("category").GetString() == "Reminders").GetProperty("sms").GetBoolean().Should().BeTrue();
        after.Single(i => i.GetProperty("category").GetString() == "Payments").GetProperty("email").GetBoolean().Should().BeTrue(); // لم تُمسّ
    }

    [Fact]
    public async Task Preferences_reject_system_categories_sms_on_unsupported_categories_and_duplicates()
    {
        var u = await RegisterLogin("Student");
        (await PutPrefs(u, new { category = "Account", email = false, sms = false })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PutPrefs(u, new { category = "Bookings", email = true, sms = true })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PutPrefs(u, new { category = "Bookings", email = true, sms = false }, new { category = "Bookings", email = false, sms = false }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PutPrefs(u)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.GetAsync("/api/v1/me/notification-preferences")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Disabling_email_for_bookings_stops_the_external_send_but_keeps_the_in_app_notification()
    {
        var optedOut = await TeacherWithSlots();
        var optedIn = await TeacherWithSlots();
        (await PutPrefs(optedOut.Token, new { category = "Bookings", email = false, sms = false })).EnsureSuccessStatusCode();

        var student = await RegisterLogin("Student");
        await Book(student, optedOut);
        await Book(student, optedIn);

        var outId = await UserIdOf(optedOut.Token);
        var inId = await UserIdOf(optedIn.Token);
        (await NotificationTypes(optedOut.Token)).Should().Contain("booking.requested");   // الداخلي يبقى
        SentTo(outId).Select(s => s.Type).Should().NotContain("booking.requested");         // بلا بريد
        SentTo(inId).Should().Contain(s => s.Type == "booking.requested" && s.Channels.HasFlag(NotificationChannels.Email));
    }

    [Fact]
    public async Task Mandatory_lesson_alerts_ignore_preferences()
    {
        var ctx = await ConfirmedHomeBooking();
        (await PutPrefs(ctx.ParentToken, new { category = "Bookings", email = false, sms = false }, new { category = "Reminders", email = false, sms = false },
            new { category = "Payments", email = false, sms = false }, new { category = "Reviews", email = false, sms = false },
            new { category = "Support", email = false, sms = false })).EnsureSuccessStatusCode();
        await MoveBookingToNow(ctx.BookingId);
        var code = (await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{ctx.BookingId}", ctx.ParentToken)))).GetProperty("startCode").GetString();

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{ctx.BookingId}/start", ctx.TeacherToken, new { startCode = code }))).EnsureSuccessStatusCode();

        var parentId = await UserIdOf(ctx.ParentToken);
        SentTo(parentId).Should().Contain(s => s.Type == "lesson.home_started" && s.Channels.HasFlag(NotificationChannels.Sms));
        (await LessonAlerts(ctx.ParentToken)).GetProperty("totalCount").GetInt32().Should().Be(1);
    }
}
