using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nibras.Domain.Identity;
using Nibras.Domain.Messaging;
using Nibras.Infrastructure.Persistence;

namespace Nibras.Tests;

// اختبارات الرسائل (FR-MSG-01/02/03). تعيد استخدام مساعدات الحجز في الجزء الأول من الصنف.
public sealed partial class BookingFlowTests
{
    private static string Body(string raw) => System.Text.RegularExpressions.Regex.Unescape(raw);

    private string MessagesUrl(Guid bookingId) => $"/api/v1/bookings/{bookingId}/messages";

    private Task<HttpResponseMessage> SendMessage(string token, Guid bookingId, string body) =>
        _client.SendAsync(Req(HttpMethod.Post, MessagesUrl(bookingId), token, new { body }));

    private async Task<(TeacherCtx T, string Student, Guid BookingId)> AcceptedBooking()
    {
        var t = await TeacherWithSlots();
        var student = await RegisterLogin("Student");
        var id = (await Json(await Book(student, t))).GetProperty("id").GetGuid();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/accept", t.Token))).EnsureSuccessStatusCode();
        return (t, student, id);
    }

    [Fact]
    public async Task Messages_are_closed_until_the_teacher_accepts()
    {
        var t = await TeacherWithSlots();
        var student = await RegisterLogin("Student");
        var id = (await Json(await Book(student, t))).GetProperty("id").GetGuid();

        var resp = await SendMessage(student, id, "مرحبًا");

        resp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCode(resp)).Should().Be("CONVERSATION_CLOSED");
    }

    [Fact]
    public async Task Both_parties_can_chat_after_acceptance_and_strangers_get_404()
    {
        var (t, student, id) = await AcceptedBooking();

        (await SendMessage(student, id, "هل نبدأ بالتفاضل؟")).StatusCode.Should().Be(HttpStatusCode.Created);
        var fromTeacher = await Json(await SendMessage(t.Token, id, "نعم، جهّز الكتاب."));
        fromTeacher.GetProperty("senderRole").GetString().Should().Be("Teacher");
        fromTeacher.GetProperty("fromMe").GetBoolean().Should().BeTrue();

        var asStudent = await Json(await _client.SendAsync(Req(HttpMethod.Get, MessagesUrl(id), student)));
        asStudent.GetArrayLength().Should().Be(2);
        asStudent[0].GetProperty("body").GetString().Should().Be("هل نبدأ بالتفاضل؟");
        asStudent[0].GetProperty("fromMe").GetBoolean().Should().BeTrue();
        asStudent[1].GetProperty("fromMe").GetBoolean().Should().BeFalse();

        // غريب (طالب آخر ومدرس آخر) لا يرى ولا يكتب: 404 دون كشف وجود الحجز
        var stranger = await RegisterLogin("Student");
        var otherTeacher = await RegisterLogin("Teacher");
        foreach (var token in new[] { stranger, otherTeacher })
        {
            (await _client.SendAsync(Req(HttpMethod.Get, MessagesUrl(id), token))).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await SendMessage(token, id, "اختراق")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        (await _client.SendAsync(Req(HttpMethod.Get, MessagesUrl(id)))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Contact_information_is_blocked_not_stored_and_the_attempt_is_audited()
    {
        var (_, student, id) = await AcceptedBooking();

        var resp = await SendMessage(student, id, "كلمني على 0551234567");

        resp.StatusCode.Should().Be((HttpStatusCode)422);
        (await ErrorCode(resp)).Should().Be("CONTACT_INFO_BLOCKED");

        var list = await Json(await _client.SendAsync(Req(HttpMethod.Get, MessagesUrl(id), student)));
        list.GetArrayLength().Should().Be(0); // لم تُخزَّن

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
        var logs = await db.AuditLogs.Where(a => a.Action == "message.blocked" && a.EntityId == id.ToString()).ToListAsync();
        logs.Should().ContainSingle();
        (logs[0].After ?? "").Should().NotContain("0551234567"); // لا يُسجَّل النص المحجوب نفسه
    }

    [Fact]
    public async Task Repeated_contact_attempts_warn_then_escalate_to_support_once()
    {
        var (_, student, id) = await AcceptedBooking();

        var first = await SendMessage(student, id, "كلمني على 0551234567");
        Body(await first.Content.ReadAsStringAsync()).Should().NotContain("أُحيل");
        var second = await SendMessage(student, id, "واتساب");
        Body(await second.Content.ReadAsStringAsync()).Should().Contain("تنبيه");
        var third = await SendMessage(student, id, "خلينا نتعامل خارج المنصة");
        Body(await third.Content.ReadAsStringAsync()).Should().Contain("أُحيل");
        await SendMessage(student, id, "t.me/abc");

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
        var tickets = await db.SupportTickets.Where(t => t.Subject == "محاولات متكررة لمشاركة وسائل التواصل").ToListAsync();
        tickets.Should().ContainSingle();
        tickets[0].BookingId.Should().Be(id);
    }

    [Fact]
    public async Task Empty_and_oversized_messages_are_rejected()
    {
        var (_, student, id) = await AcceptedBooking();

        (await SendMessage(student, id, "   ")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SendMessage(student, id, new string('م', 1001))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SendMessage(student, id, new string('م', 1000))).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Conversation_closes_when_the_booking_is_cancelled()
    {
        var (t, student, id) = await AcceptedBooking();
        await ConfirmPayment(id);
        (await SendMessage(t.Token, id, "جاهزون")).StatusCode.Should().Be(HttpStatusCode.Created);

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/cancel", student, new { reason = "ظرف طارئ" })))
            .EnsureSuccessStatusCode();

        (await SendMessage(student, id, "آسف")).StatusCode.Should().Be(HttpStatusCode.Conflict);
        // القراءة تبقى متاحة للطرفين
        (await Json(await _client.SendAsync(Req(HttpMethod.Get, MessagesUrl(id), student)))).GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task Report_flow_support_reads_only_reported_conversations_and_views_are_audited()
    {
        var (t, student, id) = await AcceptedBooking();
        var msg = (await Json(await SendMessage(t.Token, id, "رسالة مسيئة للاختبار"))).GetProperty("id").GetGuid();
        await SendMessage(student, id, "رد عادي");

        // لا يبلّغ المرء عن رسالته
        (await _client.SendAsync(Req(HttpMethod.Post, $"{MessagesUrl(id)}/{msg}/report", t.Token, new { reason = "سبب" })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // الطالب يبلّغ؛ التكرار لا يُنشئ بلاغًا ثانيًا
        for (var i = 0; i < 2; i++)
            (await _client.SendAsync(Req(HttpMethod.Post, $"{MessagesUrl(id)}/{msg}/report", student, new { reason = "محتوى غير لائق" })))
                .StatusCode.Should().Be(HttpStatusCode.OK);

        // الدعم فقط (مع المصادقة الثنائية)
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/message-reports", student))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var support = Staff(Roles.Support);
        var list = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/message-reports?status=Open&pageSize=50", support)));
        var report = list.GetProperty("items").EnumerateArray().Where(r => r.GetProperty("bookingId").GetGuid() == id).ToList();
        report.Should().ContainSingle();
        report[0].TryGetProperty("body", out _).Should().BeFalse(); // القائمة لا تعرض نص الرسائل
        var reportId = report[0].GetProperty("id").GetGuid();

        var convo = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/admin/message-reports/{reportId}", support)));
        convo.GetProperty("messages").GetArrayLength().Should().Be(2);
        convo.GetProperty("messages").EnumerateArray().Count(m => m.GetProperty("isReported").GetBoolean()).Should().Be(1);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
            (await db.AuditLogs.CountAsync(a => a.Action == "message.report.viewed" && a.EntityId == reportId.ToString())).Should().Be(1);
            (await db.MessageReports.CountAsync(r => r.MessageId == msg)).Should().Be(1);
        }

        // الحسم مرة واحدة فقط
        var resolve = await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/message-reports/{reportId}/resolve", support,
            new { decision = "Reviewed", note = "تم التنبيه" }));
        resolve.StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/message-reports/{reportId}/resolve", support,
            new { decision = "Dismissed" }))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/message-reports/{reportId}/resolve", support,
            new { decision = "Open" }))).StatusCode.Should().BeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Support_without_mfa_cannot_read_reports()
    {
        using var scope = factory.Services.CreateScope();
        var token = scope.ServiceProvider.GetRequiredService<Nibras.Application.Abstractions.ITokenService>()
            .CreateAccessToken(new AppUser { UserName = "staff@example.com", TwoFactorEnabled = true }, [Roles.Support], Guid.NewGuid(), false).Value;

        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/message-reports", token))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Stored_messages_are_append_only()
    {
        var (_, student, id) = await AcceptedBooking();
        (await SendMessage(student, id, "نص أصلي")).EnsureSuccessStatusCode();

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
        var stored = await db.BookingMessages.FirstAsync(m => m.BookingId == id);
        stored.Body = "نص معدَّل";

        var act = async () => await db.SaveChangesAsync();
        await act.Should().ThrowAsync<InvalidOperationException>();
    }
}

public sealed partial class BookingFlowTests
{
    [Fact]
    public async Task Teacher_quality_reflects_a_teacher_cancellation_and_reliability_is_stored()
    {
        var c = await PaidBooking(120m); // الإلغاء من المدرس متاح للحجز المؤكد فقط
        var t = c.Teacher;
        var id = c.BookingId;

        var before = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/quality", t.Token)));
        before.GetProperty("cancelledByMe").GetInt32().Should().Be(0);

        var cancel = await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/cancel", t.Token, new { reason = "ظرف طارئ" }));
        cancel.EnsureSuccessStatusCode();

        var after = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/quality", t.Token)));
        after.GetProperty("cancelledByMe").GetInt32().Should().Be(1);
        after.GetProperty("score").GetDecimal().Should().BeLessThan(before.GetProperty("score").GetDecimal());

        using var scope = factory.Services.CreateScope();
        var rel = scope.ServiceProvider.GetRequiredService<Nibras.Application.Teachers.ITeacherReliability>();
        (await rel.RecomputeAllAsync(default)).Should().BeGreaterThan(0);
        var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
        (await db.TeacherProfiles.AsNoTracking().SingleAsync(p => p.UserId == t.Id)).ReliabilityScore
            .Should().Be(Nibras.Application.Teachers.ReliabilityMath.Score(0, 1, 0));
    }
}

public class ReliabilityMathTests
{
    [Fact]
    public void New_teachers_start_at_the_prior_and_cancellations_lower_the_score()
    {
        Nibras.Application.Teachers.ReliabilityMath.Score(0, 0, 0).Should().Be(0.8m);
        var good = Nibras.Application.Teachers.ReliabilityMath.Score(20, 0, 0);
        var bad = Nibras.Application.Teachers.ReliabilityMath.Score(20, 5, 3);
        good.Should().BeGreaterThan(0.95m);
        bad.Should().BeLessThan(good);
        Nibras.Application.Teachers.ReliabilityMath.Score(0, 6, 0).Should().BeLessThan(0.3m);
    }
}
