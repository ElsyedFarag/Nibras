using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nibras.Domain.Payments;
using Nibras.Infrastructure.Persistence;

namespace Nibras.Tests;

// FR-LSN-06: عدم الحضور. الحاضر ينتظر 15 دقيقة. غياب الطالب: لا استرداد ويُعترف بالمبلغ للمدرس. غياب المدرس: استرداد كامل.
public sealed partial class BookingFlowTests
{
    private string NoShowUrl(Guid bookingId) => $"/api/v1/bookings/{bookingId}/no-show";

    private Task<HttpResponseMessage> ReportNoShow(string token, Guid bookingId) =>
        _client.SendAsync(Req(HttpMethod.Post, NoShowUrl(bookingId), token, new { note = "لم يحضر" }));

    /// <summary>مثل ConfirmedFarBooking لكن بدفعة حقيقية عبر Fake (صف دفع + احتفاظ)، لأن الاسترداد والاعتراف المالي يحتاجانها.</summary>
    private async Task<RescheduleCtx> PaidFarBooking()
    {
        var t = await TeacherWithSlots();
        var far = (await SlotsWithStart(t.Id)).Where(s => s.Start > DateTime.UtcNow.AddHours(30)).ToList();
        far.Count.Should().BeGreaterThan(2);
        var student = await RegisterLogin("Student");
        var bookingId = (await Json(await Book(student, t, far[0].Id))).GetProperty("id").GetGuid();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{bookingId}/accept", t.Token))).EnsureSuccessStatusCode();
        var paymentId = await StartCheckout(new PayCtx(t, student, bookingId));
        await PayAndNotify(paymentId);
        (await BookingStatusOf(bookingId)).Should().Be(Nibras.Domain.Bookings.BookingStatus.Confirmed);
        return new RescheduleCtx(t, student, bookingId, far[0].Id, far[1].Id);
    }

    /// <summary>حجز أونلاين مؤكد ومدفوع بدأ موعده قبل 20 دقيقة (تجاوز مهلة الانتظار) وينتهي بعد 40 دقيقة.</summary>
    private async Task<RescheduleCtx> OnlineBookingStartedTwentyMinutesAgo()
    {
        var c = await PaidFarBooking();
        await SetBookingTimes(c.BookingId, DateTime.UtcNow.AddMinutes(-20), DateTime.UtcNow.AddMinutes(40));
        return c;
    }

    [Fact]
    public async Task Teacher_reports_a_no_show_student_only_after_waiting_and_after_joining_himself()
    {
        var c = await ConfirmedFarBooking();

        // مبكرًا جدًا (قبل انتهاء الانتظار)
        await SetBookingTimes(c.BookingId, DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddMinutes(55));
        (await ReportNoShow(c.T.Token, c.BookingId)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        await SetBookingTimes(c.BookingId, DateTime.UtcNow.AddMinutes(-20), DateTime.UtcNow.AddMinutes(40));

        // لم يدخل المدرس الغرفة بعد: لا يُقبل بلاغه
        var noJoin = await ReportNoShow(c.T.Token, c.BookingId);
        noJoin.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(noJoin)).GetProperty("message").GetString().Should().Contain("ادخل غرفة");
        (await BookingStatusOf(c.Student, c.BookingId)).Should().Be("Confirmed");
    }

    [Fact]
    public async Task Student_no_show_cancels_with_no_refund_and_credits_the_teacher()
    {
        var c = await OnlineBookingStartedTwentyMinutesAgo();
        (await _client.SendAsync(Req(HttpMethod.Post, MeetingUrl(c.BookingId), c.T.Token))).EnsureSuccessStatusCode();

        var resp = await ReportNoShow(c.T.Token, c.BookingId);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await Json(resp);
        body.GetProperty("absentParty").GetString().Should().Be("Student");
        body.GetProperty("refundAmount").GetDecimal().Should().Be(0m);

        var booking = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{c.BookingId}", c.Student)));
        booking.GetProperty("status").GetString().Should().Be("Cancelled");

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
        (await db.Refunds.AnyAsync(r => r.BookingId == c.BookingId)).Should().BeFalse();
        var tx = await db.CommissionTransactions.SingleAsync(t => t.BookingId == c.BookingId);
        tx.Kind.Should().Be(RecognitionKind.NoShow);
        tx.TeacherAmount.Should().BeGreaterThan(0m);

        // لا يتكرر البلاغ على حجز أُلغي
        (await ReportNoShow(c.T.Token, c.BookingId)).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Teacher_no_show_cancels_with_a_full_refund_and_flags_support()
    {
        var c = await OnlineBookingStartedTwentyMinutesAgo();
        (await _client.SendAsync(Req(HttpMethod.Post, MeetingUrl(c.BookingId), c.Student))).EnsureSuccessStatusCode();

        var resp = await ReportNoShow(c.Student, c.BookingId);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await Json(resp);
        body.GetProperty("absentParty").GetString().Should().Be("Teacher");
        var refund = body.GetProperty("refundAmount").GetDecimal();
        refund.Should().BeGreaterThan(0m);

        var booking = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{c.BookingId}", c.Student)));
        booking.GetProperty("status").GetString().Should().Be("Cancelled");
        booking.GetProperty("total").GetDecimal().Should().Be(refund);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
        (await db.Refunds.AnyAsync(r => r.BookingId == c.BookingId)).Should().BeTrue();
        (await db.CommissionTransactions.AnyAsync(t => t.BookingId == c.BookingId)).Should().BeFalse();
        (await db.LessonSessions.AsNoTracking().SingleAsync(s => s.BookingId == c.BookingId)).SupportAlertAtUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task No_show_is_refused_against_a_party_who_joined_and_to_strangers()
    {
        var c = await OnlineBookingStartedTwentyMinutesAgo();
        (await _client.SendAsync(Req(HttpMethod.Post, MeetingUrl(c.BookingId), c.T.Token))).EnsureSuccessStatusCode();
        (await _client.SendAsync(Req(HttpMethod.Post, MeetingUrl(c.BookingId), c.Student))).EnsureSuccessStatusCode();

        // الطرفان دخلا: لا بلاغ من أي منهما
        (await ReportNoShow(c.T.Token, c.BookingId)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ReportNoShow(c.Student, c.BookingId)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        var stranger = await RegisterLogin("Student");
        (await ReportNoShow(stranger, c.BookingId)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private async Task<string> BookingStatusOf(string token, Guid bookingId) =>
        (await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{bookingId}", token)))).GetProperty("status").GetString()!;

    [Fact]
    public async Task After_the_link_closes_a_no_show_without_joining_goes_to_support_instead_of_being_refused()
    {
        var c = await PaidFarBooking();
        // انتهت الحصة قبل 5 ساعات: الرابط أُغلق (ساعتان) ونافذة البلاغ ما زالت مفتوحة (24 ساعة)، والمبلِّغ لم يدخل
        await SetBookingTimes(c.BookingId, DateTime.UtcNow.AddHours(-6), DateTime.UtcNow.AddHours(-5));

        var first = await ReportNoShow(c.Student, c.BookingId);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await Json(first);
        body.GetProperty("escalated").GetBoolean().Should().BeTrue();
        var reference = body.GetProperty("ticketReference").GetString();
        reference.Should().StartWith("NB-");

        // لا إلغاء ولا استرداد قبل مراجعة الدعم
        (await BookingStatusOf(c.BookingId)).Should().Be(Nibras.Domain.Bookings.BookingStatus.Confirmed);

        // الضغط مرة ثانية لا يكرر التذكرة
        var again = await Json(await ReportNoShow(c.Student, c.BookingId));
        again.GetProperty("ticketReference").GetString().Should().Be(reference);

        var tickets = await (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/support/tickets?pageSize=50", Staff(Nibras.Domain.Identity.Roles.Support)))).Content.ReadAsStringAsync();
        tickets.Should().Contain(reference!);
    }

    /// <summary>حجز أونلاين انتهى قبل 5 ساعات (الرابط مغلق) ويبلّغ الطالب بلا دخول: يعيد معرّف التذكرة المحوَّلة.</summary>
    private async Task<(RescheduleCtx Ctx, Guid TicketId)> EscalatedNoShow()
    {
        var c = await PaidFarBooking();
        await SetBookingTimes(c.BookingId, DateTime.UtcNow.AddHours(-6), DateTime.UtcNow.AddHours(-5));
        var reference = (await Json(await ReportNoShow(c.Student, c.BookingId))).GetProperty("ticketReference").GetString();
        var list = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/support/tickets?pageSize=100", Staff(Nibras.Domain.Identity.Roles.Support))));
        var id = list.GetProperty("items").EnumerateArray().First(t => t.GetProperty("reference").GetString() == reference).GetProperty("id").GetGuid();
        return (c, id);
    }

    [Fact]
    public async Task Support_decides_an_escalated_no_show_the_teacher_absent_cancels_refunds_and_resolves_the_ticket()
    {
        var support = Staff(Nibras.Domain.Identity.Roles.Support);
        var (c, id) = await EscalatedNoShow();
        var url = $"/api/v1/admin/support/tickets/{id}";

        var evidence = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"{url}/no-show", support)));
        evidence.GetProperty("canDecide").GetBoolean().Should().BeTrue();
        evidence.GetProperty("reporter").GetString().Should().Be("Student");
        evidence.GetProperty("teacherJoinedAtUtc").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);

        // المبرر إلزامي
        (await _client.SendAsync(Req(HttpMethod.Post, $"{url}/no-show-decision", support, new { decision = "TeacherAbsent", note = "" }))).IsSuccessStatusCode.Should().BeFalse();
        (await BookingStatusOf(c.BookingId)).Should().Be(Nibras.Domain.Bookings.BookingStatus.Confirmed);

        var done = await _client.SendAsync(Req(HttpMethod.Post, $"{url}/no-show-decision", support, new { decision = "TeacherAbsent", note = "لا دخول للمدرس في السجل" }));
        done.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(done)).GetProperty("refundAmount").GetDecimal().Should().BeGreaterThan(0m);
        (await BookingStatusOf(c.BookingId)).Should().Be(Nibras.Domain.Bookings.BookingStatus.Cancelled);

        var ticket = await Json(await _client.SendAsync(Req(HttpMethod.Get, url, support)));
        ticket.GetProperty("ticket").GetProperty("status").GetString().Should().Be("Resolved");

        // لا يُبتّ مرتين
        (await _client.SendAsync(Req(HttpMethod.Post, $"{url}/no-show-decision", support, new { decision = "Dismiss", note = "محاولة ثانية" }))).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Support_can_dismiss_an_escalated_no_show_and_the_booking_stays_confirmed()
    {
        var support = Staff(Nibras.Domain.Identity.Roles.Support);
        var (c, id) = await EscalatedNoShow();
        var url = $"/api/v1/admin/support/tickets/{id}";

        (await _client.SendAsync(Req(HttpMethod.Post, $"{url}/no-show-decision", support, new { decision = "Dismiss", note = "لا أدلة كافية على غياب المدرس" }))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await BookingStatusOf(c.BookingId)).Should().Be(Nibras.Domain.Bookings.BookingStatus.Confirmed);
        (await Json(await _client.SendAsync(Req(HttpMethod.Get, url, support)))).GetProperty("ticket").GetProperty("status").GetString().Should().Be("Resolved");
    }

    [Fact]
    public async Task No_show_decision_is_for_staff_only_and_only_for_no_show_tickets()
    {
        var (_, id) = await EscalatedNoShow();
        var student = await RegisterLogin("Student");
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/support/tickets/{id}/no-show-decision", student, new { decision = "Dismiss", note = "محاولة غير مصرح بها" }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        // تذكرة عادية ليست بلاغ عدم حضور: 404
        (await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/admin/support/tickets/{Guid.NewGuid()}/no-show", Staff(Nibras.Domain.Identity.Roles.Support)))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
