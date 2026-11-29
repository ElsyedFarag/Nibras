using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nibras.Application.Abstractions;
using Nibras.Domain.Disputes;
using Nibras.Domain.Identity;
using Nibras.Domain.Payments;
using Nibras.Infrastructure.Persistence;

namespace Nibras.Tests;

// FR-LSN-07: استئناف قرار النزاع مرة واحدة خلال المهلة، ويراجعه مدير غير صاحب القرار الأول.
public sealed partial class BookingFlowTests
{
    private Task<HttpResponseMessage> Appeal(string token, Guid bookingId, string reason = "أرى أن القرار لم يراعِ ما حدث فعلًا في الحصة.") =>
        _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{bookingId}/disputes/appeal", token, new { reason }));

    private Task<HttpResponseMessage> ReviewAppeal(string token, Guid disputeId, string outcome, string note = "تمت مراجعة الملف كاملًا") =>
        _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/disputes/{disputeId}/appeal/review", token, new { outcome, note }));

    /// <summary>رمز لمستخدم واحد بدور الدعم والمدير معًا، ليقرر ثم يحاول مراجعة استئناف قراره.</summary>
    private string DualStaffToken()
    {
        using var scope = factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ITokenService>()
            .CreateAccessToken(new AppUser { UserName = "dual@example.com" }, [Roles.Support, Roles.Admin], Guid.NewGuid(), true).Value;
    }

    private async Task<(PayCtx C, Guid DisputeId)> RejectedDispute(string? decider = null)
    {
        var c = await CompletedBooking();
        await OpenDispute(c.Student, c.BookingId);
        var id = await DisputeIdOf(c.BookingId);
        (await Decide(decider ?? Staff(Roles.Support), id, "Rejected")).EnsureSuccessStatusCode();
        return (c, id);
    }

    [Fact]
    public async Task A_party_appeals_a_decision_once_and_only_after_a_decision()
    {
        var c = await CompletedBooking();
        await OpenDispute(c.Student, c.BookingId);
        var id = await DisputeIdOf(c.BookingId);

        // قبل صدور القرار لا استئناف
        (await Appeal(c.Student, c.BookingId)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Decide(Staff(Roles.Support), id, "Rejected")).EnsureSuccessStatusCode();

        var before = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{c.BookingId}/disputes", c.Student)));
        before.GetProperty("canAppeal").GetBoolean().Should().BeTrue();

        (await Appeal(c.Student, c.BookingId, "قصير")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Appeal(await RegisterLogin("Student"), c.BookingId)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var resp = await Appeal(c.Student, c.BookingId);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(resp)).GetProperty("appealStatus").GetString().Should().Be("Pending");

        (await Appeal(c.Teacher.Token, c.BookingId)).StatusCode.Should().Be(HttpStatusCode.Conflict); // مرة واحدة فقط، من أي طرف
        var after = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{c.BookingId}/disputes", c.Student)));
        after.GetProperty("canAppeal").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Appeal_after_the_window_is_refused()
    {
        var (c, id) = await RejectedDispute();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
            var d = await db.Disputes.SingleAsync(x => x.Id == id);
            d.DecidedAtUtc = DateTime.UtcNow.AddDays(-4);
            await db.SaveChangesAsync();
        }
        var resp = await Appeal(c.Student, c.BookingId);
        resp.StatusCode.Should().Be((HttpStatusCode)422);
        (await ErrorCode(resp)).Should().Be("DISPUTE_WINDOW_CLOSED");
    }

    [Fact]
    public async Task Only_a_different_admin_reviews_an_appeal_and_the_note_is_mandatory()
    {
        var (c, id) = await RejectedDispute();
        (await Appeal(c.Student, c.BookingId)).EnsureSuccessStatusCode();

        (await ReviewAppeal(Staff(Roles.Support), id, "Upheld")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ReviewAppeal(c.Student, id, "Upheld")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var admin = Staff(Roles.Admin);
        (await ReviewAppeal(admin, id, "Upheld", note: "")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var done = await Json(await ReviewAppeal(admin, id, "Upheld"));
        done.GetProperty("appealStatus").GetString().Should().Be("Upheld");
        (await ReviewAppeal(admin, id, "Overturned")).StatusCode.Should().Be(HttpStatusCode.Conflict); // لا مراجعة ثانية
    }

    [Fact]
    public async Task The_decider_cannot_review_the_appeal_of_their_own_decision()
    {
        var dual = DualStaffToken();
        var (c, id) = await RejectedDispute(decider: dual);
        (await Appeal(c.Student, c.BookingId)).EnsureSuccessStatusCode();
        var resp = await ReviewAppeal(dual, id, "Upheld");
        resp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ErrorCode(resp)).Should().Be("MAKER_CHECKER_VIOLATION");
    }

    [Fact]
    public async Task Overturning_flags_the_payment_for_finance_review()
    {
        var (c, id) = await RejectedDispute();
        (await Appeal(c.Teacher.Token, c.BookingId)).EnsureSuccessStatusCode();
        (await ReviewAppeal(Staff(Roles.Admin), id, "Overturned")).EnsureSuccessStatusCode();

        var payment = await PaymentRow(await HeldPaymentOf(c.BookingId));
        payment.NeedsReview.Should().BeTrue();
        payment.ReviewReason.Should().StartWith("dispute_appeal_overturned");
    }

    [Fact]
    public async Task A_dispute_refund_cannot_be_approved_while_its_appeal_is_pending()
    {
        var c = await CompletedBooking();
        await OpenDispute(c.Student, c.BookingId);
        var id = await DisputeIdOf(c.BookingId);
        (await Decide(Staff(Roles.Support), id, "PartialRefund", "تعويض جزئي", 50m)).EnsureSuccessStatusCode();
        (await Appeal(c.Teacher.Token, c.BookingId)).EnsureSuccessStatusCode();

        var refund = await Db(d => d.Refunds.AsNoTracking().SingleAsync(r => r.BookingId == c.BookingId));
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/refunds/{refund.Id}/approve", Staff(Roles.Finance))))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await ReviewAppeal(Staff(Roles.Admin), id, "Upheld")).EnsureSuccessStatusCode();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/refunds/{refund.Id}/approve", Staff(Roles.Finance))))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Pending_appeals_are_listed_for_admins_and_counted_on_the_dashboard()
    {
        var (c, id) = await RejectedDispute();
        var admin = Staff(Roles.Admin);

        var none = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/disputes?appealPending=true", admin)));
        none.GetProperty("items").EnumerateArray().Any(x => x.GetProperty("id").GetGuid() == id).Should().BeFalse();

        (await Appeal(c.Student, c.BookingId)).EnsureSuccessStatusCode();

        var list = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/disputes?appealPending=true", admin)));
        var row = list.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == id);
        row.GetProperty("appealStatus").GetString().Should().Be("Pending");

        var dash = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/dashboard", admin)));
        dash.GetProperty("pendingAppeals").GetInt32().Should().BeGreaterThanOrEqualTo(1);

        (await ReviewAppeal(admin, id, "Upheld")).EnsureSuccessStatusCode();
        var after = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/disputes?appealPending=true", admin)));
        after.GetProperty("items").EnumerateArray().Any(x => x.GetProperty("id").GetGuid() == id).Should().BeFalse();
    }

    private Task<HttpResponseMessage> ReviewAppealWith(string token, Guid disputeId, string outcome, string? decision, decimal? amount) =>
        _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/disputes/{disputeId}/appeal/review", token, new { outcome, note = "تمت مراجعة الملف كاملًا", decision, amount }));

    [Fact]
    public async Task Overturning_with_a_partial_refund_creates_a_pending_refund_for_finance()
    {
        var (c, id) = await RejectedDispute();
        (await Appeal(c.Student, c.BookingId)).EnsureSuccessStatusCode();

        (await ReviewAppealWith(Staff(Roles.Admin), id, "Overturned", "PartialRefund", 30m)).EnsureSuccessStatusCode();

        var refund = await Db(d => d.Refunds.AsNoTracking().SingleAsync(r => r.BookingId == c.BookingId));
        refund.Amount.Should().Be(30m);
        refund.Status.Should().Be(RefundStatus.PendingApproval); // لا يتحرك مال قبل اعتماد المالي
        refund.Kind.Should().Be(RefundKind.Dispute);
        var booking = await Db(d => d.Bookings.AsNoTracking().SingleAsync(b => b.Id == c.BookingId));
        booking.Status.Should().Be(Nibras.Domain.Bookings.BookingStatus.Completed);
        booking.RefundAmount.Should().Be(30m);
    }

    [Fact]
    public async Task Overturning_with_a_full_refund_cancels_the_booking()
    {
        var (c, id) = await RejectedDispute();
        (await Appeal(c.Student, c.BookingId)).EnsureSuccessStatusCode();

        (await ReviewAppealWith(Staff(Roles.Admin), id, "Overturned", "FullRefund", null)).EnsureSuccessStatusCode();

        (await Db(d => d.Refunds.CountAsync(r => r.BookingId == c.BookingId && r.Status == RefundStatus.PendingApproval))).Should().Be(1);
        var booking = await Db(d => d.Bookings.AsNoTracking().SingleAsync(b => b.Id == c.BookingId));
        booking.Status.Should().Be(Nibras.Domain.Bookings.BookingStatus.Cancelled);
    }

    [Fact]
    public async Task A_refund_choice_is_only_valid_when_overturning_and_a_partial_needs_an_amount()
    {
        var (c, id) = await RejectedDispute();
        (await Appeal(c.Student, c.BookingId)).EnsureSuccessStatusCode();
        var admin = Staff(Roles.Admin);

        (await ReviewAppealWith(admin, id, "Upheld", "FullRefund", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReviewAppealWith(admin, id, "Overturned", "PartialRefund", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReviewAppealWith(admin, id, "Overturned", "Rejected", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Db(d => d.Refunds.CountAsync(r => r.BookingId == c.BookingId))).Should().Be(0);
    }
}
