using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Disputes;
using Nibras.Domain.Bookings;
using Nibras.Domain.Disputes;
using Nibras.Domain.Identity;
using Nibras.Domain.Payments;

namespace Nibras.Tests;

// المرحلة 7: النزاعات (FR-LSN-03/04/05). تعيد استخدام مساعدات الحجز والدفع والتقييمات في أجزاء الصنف الأخرى.
public sealed partial class BookingFlowTests
{
    private const string DisputeText = "الحصة لم تُنفَّذ كما اتُّفق عليها.";

    private Task<HttpResponseMessage> OpenDispute(string token, Guid bookingId, string reason = "QualityIssue", string? details = null) =>
        _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{bookingId}/disputes", token, new { reason, details = details ?? DisputeText }));

    private Task<HttpResponseMessage> Decide(string staff, Guid disputeId, string decision, string note = "قرار موثق بعد المراجعة", decimal? amount = null) =>
        _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/disputes/{disputeId}/decision", staff, new { decision, note, amount }));

    private async Task<Guid> DisputeIdOf(Guid bookingId) =>
        await Db(async d => (await d.Disputes.AsNoTracking().SingleAsync(x => x.BookingId == bookingId)).Id);

    private async Task<IReadOnlyList<JsonElement>> TeacherPayouts(Guid teacherId)
    {
        await EnsureBankAccount(teacherId);
        var created = await Json(await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/payouts/generate", Staff(Roles.Finance))));
        return created.EnumerateArray().Where(p => p.GetProperty("teacherId").GetGuid() == teacherId).ToList();
    }

    [Fact]
    public async Task Opening_a_dispute_freezes_settlement_and_a_rejection_resumes_it()
    {
        var c = await CompletedBooking();

        var opened = await OpenDispute(c.Student, c.BookingId);
        opened.StatusCode.Should().Be(HttpStatusCode.Created);
        (await BookingStatusOf(c.BookingId)).Should().Be(BookingStatus.Disputed);
        (await Json(opened)).GetProperty("openedByRole").GetString().Should().Be("Student");

        // FR-LSN-04: الحجز المتنازع عليه لا يظهر في دفعة التسوية
        (await TeacherPayouts(c.Teacher.Id)).Should().BeEmpty();

        var support = Staff(Roles.Support);
        var disputeId = await DisputeIdOf(c.BookingId);
        var decided = await Json(await Decide(support, disputeId, "Rejected", "الحصة نُفِّذت وفق السجل"));
        decided.GetProperty("status").GetString().Should().Be("Resolved");
        decided.GetProperty("decision").GetString().Should().Be("Rejected");

        (await BookingStatusOf(c.BookingId)).Should().Be(BookingStatus.Completed);
        (await Db(d => d.Refunds.CountAsync(r => r.BookingId == c.BookingId))).Should().Be(0);

        // بعد الرفض تُستأنف التسوية بالمبلغ الكامل (120 − عمولة 18)
        var payouts = await TeacherPayouts(c.Teacher.Id);
        payouts.Should().ContainSingle();
        payouts[0].GetProperty("amount").GetDecimal().Should().Be(102m);
    }

    [Fact]
    public async Task Dispute_is_allowed_only_on_a_completed_booking()
    {
        var c = await PaidBooking(); // مؤكد ومدفوع لكن غير مكتمل

        var resp = await OpenDispute(c.Student, c.BookingId);

        resp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Db(d => d.Disputes.CountAsync(x => x.BookingId == c.BookingId))).Should().Be(0);
    }

    [Fact]
    public async Task Dispute_after_the_window_is_rejected_with_DISPUTE_WINDOW_CLOSED()
    {
        var c = await CompletedBooking();
        await Db(async d =>
        {
            var s = await d.LessonSessions.SingleAsync(x => x.BookingId == c.BookingId);
            s.EndedAtUtc = DateTime.UtcNow.AddHours(-49);
            await d.SaveChangesAsync();
            return 0;
        });

        var resp = await OpenDispute(c.Student, c.BookingId);

        resp.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCode(resp)).Should().Be("DISPUTE_WINDOW_CLOSED");
        (await BookingStatusOf(c.BookingId)).Should().Be(BookingStatus.Completed);
    }

    [Fact]
    public async Task Only_booking_parties_can_open_a_dispute_and_the_teacher_may_too_but_only_once()
    {
        var c = await CompletedBooking();
        var stranger = await RegisterLogin("Student");

        (await OpenDispute(stranger, c.BookingId)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var byTeacher = await OpenDispute(c.Teacher.Token, c.BookingId, "StudentNoShow");
        byTeacher.StatusCode.Should().Be(HttpStatusCode.Created);
        (await Json(byTeacher)).GetProperty("openedByRole").GetString().Should().Be("Teacher");

        // لا نزاع ثانٍ على الحجز نفسه
        (await OpenDispute(c.Student, c.BookingId)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Db(d => d.Disputes.CountAsync(x => x.BookingId == c.BookingId))).Should().Be(1);

        // الطرف الآخر يرى النزاع وتفاصيله
        var seen = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{c.BookingId}/disputes", c.Student)));
        seen.GetProperty("reason").GetString().Should().Be("StudentNoShow");
    }

    [Fact]
    public async Task Dispute_details_are_validated()
    {
        var c = await CompletedBooking();

        (await OpenDispute(c.Student, c.BookingId, details: "قصير")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await OpenDispute(c.Student, c.BookingId, reason: "NotAReason")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await BookingStatusOf(c.BookingId)).Should().Be(BookingStatus.Completed);
    }

    [Fact]
    public async Task Only_support_decides_and_a_reasoned_note_is_mandatory()
    {
        var c = await CompletedBooking();
        await OpenDispute(c.Student, c.BookingId);
        var id = await DisputeIdOf(c.BookingId);

        (await Decide(c.Student, id, "Rejected")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Decide(Staff(Roles.Finance), id, "Rejected")).StatusCode.Should().Be(HttpStatusCode.Forbidden); // المالي لا يقرر النزاع

        var support = Staff(Roles.Support);
        (await Decide(support, id, "Rejected", note: "")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Decide(support, id, "PartialRefund")).StatusCode.Should().Be(HttpStatusCode.BadRequest);           // المبلغ مطلوب
        (await Decide(support, id, "Rejected", amount: 10m)).StatusCode.Should().Be(HttpStatusCode.BadRequest);  // المبلغ للجزئي فقط
        (await Db(d => d.Disputes.SingleAsync(x => x.Id == id))).Status.Should().Be(DisputeStatus.Open);

        (await Decide(support, id, "Rejected")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Decide(support, id, "Rejected")).StatusCode.Should().Be(HttpStatusCode.Conflict); // لا قرار ثانٍ
    }

    [Fact]
    public async Task Partial_refund_decision_creates_a_pending_refund_that_finance_must_approve()
    {
        var c = await CompletedBooking(); // 120 ر.س، العمولة 18
        await OpenDispute(c.Student, c.BookingId);
        var id = await DisputeIdOf(c.BookingId);

        var support = Staff(Roles.Support);
        var decided = await Json(await Decide(support, id, "PartialRefund", "تعويض عن جزء لم يُنفَّذ", 50m));
        decided.GetProperty("refundAmount").GetDecimal().Should().Be(50m);
        (await BookingStatusOf(c.BookingId)).Should().Be(BookingStatus.Completed);

        // الدعم لا يحرّك مالًا: الطلب ينتظر الموافقة
        var refund = await Db(d => d.Refunds.AsNoTracking().SingleAsync(r => r.BookingId == c.BookingId));
        refund.Kind.Should().Be(RefundKind.Dispute);
        refund.Status.Should().Be(RefundStatus.PendingApproval);
        refund.Amount.Should().Be(50m);
        var paymentId = await HeldPaymentOf(c.BookingId);
        (await PaymentRow(paymentId)).RefundedAmount.Should().Be(0m);

        var approved = await Json(await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/refunds/{refund.Id}/approve", Staff(Roles.Finance))));
        approved.GetProperty("status").GetString().Should().Be("Succeeded");

        var payment = await PaymentRow(paymentId);
        payment.RefundedAmount.Should().Be(50m);
        payment.Status.Should().Be(PaymentStatus.PartiallyRefunded);
        await AssertLedgerBalanced();
    }

    [Fact]
    public async Task Full_refund_decision_cancels_the_booking_reverses_the_recognition_and_never_overpays_the_teacher()
    {
        var c = await CompletedBooking();
        await OpenDispute(c.Teacher.Token, c.BookingId, "BillingIssue");
        var id = await DisputeIdOf(c.BookingId);

        (await Decide(Staff(Roles.Support), id, "FullRefund", "الحصة لم تُنفَّذ")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await BookingStatusOf(c.BookingId)).Should().Be(BookingStatus.Cancelled);

        var refund = await Db(d => d.Refunds.AsNoTracking().SingleAsync(r => r.BookingId == c.BookingId));
        refund.Amount.Should().Be(120m);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/refunds/{refund.Id}/approve", Staff(Roles.Finance)))).EnsureSuccessStatusCode();

        var payment = await PaymentRow(await HeldPaymentOf(c.BookingId));
        payment.Status.Should().Be(PaymentStatus.Refunded);
        payment.RefundedAmount.Should().Be(120m);
        await AssertLedgerBalanced();

        // عُكس الاعتراف: لا مستحق متبقٍ للمدرس ولا عمولة، ولا دفعة تسوية له
        (await NetDebit(LedgerCodes.TeacherPayable, c.BookingId)).Should().Be(0m);
        (await NetDebit(LedgerCodes.CommissionRevenue, c.BookingId)).Should().Be(0m);
        (await TeacherPayouts(c.Teacher.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task Partial_dispute_refund_is_shared_pro_rata_and_the_teacher_is_paid_the_adjusted_remainder()
    {
        var c = await CompletedBooking(); // 120: عمولة 18 ومدرس 102
        await OpenDispute(c.Student, c.BookingId);
        var id = await DisputeIdOf(c.BookingId);
        (await Decide(Staff(Roles.Support), id, "PartialRefund", "تعويض جزئي", 50m)).EnsureSuccessStatusCode();

        // الاسترداد قيد الموافقة: مبلغ المدرس النهائي غير معروف، فلا دفعة بعد
        (await TeacherPayouts(c.Teacher.Id)).Should().BeEmpty();

        var refund = await Db(d => d.Refunds.AsNoTracking().SingleAsync(r => r.BookingId == c.BookingId));
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/refunds/{refund.Id}/approve", Staff(Roles.Finance)))).EnsureSuccessStatusCode();

        // يتقاسم المدرس والمنصة الاسترداد بنسبة الحصص: العمولة 7.5 والمدرس 42.5
        (await NetDebit(LedgerCodes.CommissionRevenue, c.BookingId)).Should().Be(-10.5m);
        var payouts = await TeacherPayouts(c.Teacher.Id);
        payouts.Should().ContainSingle();
        payouts[0].GetProperty("amount").GetDecimal().Should().Be(59.5m); // 102 − 42.5
        await AssertLedgerBalanced();

        // لا تتكرر الدفعة لنفس الحجز
        (await TeacherPayouts(c.Teacher.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task Partial_refund_must_be_less_than_the_refundable_remainder()
    {
        var c = await CompletedBooking();
        await OpenDispute(c.Student, c.BookingId);
        var id = await DisputeIdOf(c.BookingId);

        var resp = await Decide(Staff(Roles.Support), id, "PartialRefund", amount: 120m);

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Db(d => d.Refunds.CountAsync(r => r.BookingId == c.BookingId))).Should().Be(0);
        (await BookingStatusOf(c.BookingId)).Should().Be(BookingStatus.Disputed);
    }

    [Fact]
    public async Task Support_lists_open_disputes_and_sees_the_booking_trail()
    {
        var c = await CompletedBooking();
        await OpenDispute(c.Student, c.BookingId);
        var id = await DisputeIdOf(c.BookingId);
        var support = Staff(Roles.Support);

        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/disputes?status=Open", c.Student))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var list = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/disputes?status=Open", support)));
        list.GetProperty("totalCount").GetInt32().Should().BeGreaterThanOrEqualTo(1);

        var detail = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/admin/disputes/{id}", support)));
        detail.GetProperty("bookingStatus").GetString().Should().Be("Disputed");
        detail.GetProperty("lessonPrice").GetDecimal().Should().Be(120m);
        detail.GetProperty("history").EnumerateArray().Select(h => h.GetProperty("to").GetString()).Should().Contain("Disputed");
        detail.GetProperty("payment").GetProperty("amount").GetDecimal().Should().Be(120m);
    }

    [Fact]
    public void Dispute_window_is_measured_from_the_end_of_the_lesson()
    {
        var ended = new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc);

        DisputeRules.IsWithinWindow(ended, ended.AddHours(48), 48).Should().BeTrue();
        DisputeRules.IsWithinWindow(ended, ended.AddHours(48).AddSeconds(1), 48).Should().BeFalse();
        DisputeRules.IsWithinWindow(ended, ended.AddHours(10), 6).Should().BeFalse();
    }
}
