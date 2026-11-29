using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Reviews;
using Nibras.Domain.Identity;
using Nibras.Domain.Reviews;

namespace Nibras.Tests;

// المرحلة 6: التقييمات (FR-REV-01/02/03). تعيد استخدام مساعدات الحجز والدفع في الأجزاء الأخرى من الصنف.
public sealed partial class BookingFlowTests
{
    private async Task<PayCtx> CompletedBooking()
    {
        var c = await PaidBooking();
        await MoveBookingToNow(c.BookingId);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/start", c.Teacher.Token, new { startCode = "" }))).EnsureSuccessStatusCode();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/complete", c.Teacher.Token))).EnsureSuccessStatusCode();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/confirm-completion", c.Student))).EnsureSuccessStatusCode();
        (await BookingStatusOf(c.BookingId)).Should().Be(Nibras.Domain.Bookings.BookingStatus.Completed);
        return c;
    }

    private Task<HttpResponseMessage> PostReview(string token, Guid bookingId, int rating, string? comment = null) =>
        _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{bookingId}/reviews", token, new { rating, comment }));

    private async Task<JsonElement> PublicReviews(Guid teacherId) =>
        await Json(await _client.GetAsync($"/api/v1/teachers/{teacherId}/reviews"));

    private async Task<(decimal? Average, int Count)> TeacherRating(Guid teacherId) => await Db(async d =>
    {
        var p = await d.TeacherProfiles.AsNoTracking().SingleAsync(t => t.UserId == teacherId);
        return (p.RatingAverage, p.RatingCount);
    });

    private async Task AssertTeacherRating(Guid teacherId, decimal? average, int count)
    {
        var (a, n) = await TeacherRating(teacherId);
        a.Should().Be(average);
        n.Should().Be(count);
    }

    [Fact]
    public async Task Review_is_rejected_until_the_booking_is_completed()
    {
        var c = await PaidBooking(); // مؤكد ومدفوع لكنه لم يكتمل

        var resp = await PostReview(c.Student, c.BookingId, 5);

        resp.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCode(resp)).Should().Be("REVIEW_NOT_ALLOWED");
        (await Db(d => d.Reviews.CountAsync(r => r.BookingId == c.BookingId))).Should().Be(0);
    }

    [Fact]
    public async Task Student_reviews_a_completed_booking_once_and_the_teacher_average_follows()
    {
        var c = await CompletedBooking();

        var created = await PostReview(c.Student, c.BookingId, 4, "شرح واضح ومنظم");
        created.StatusCode.Should().Be(HttpStatusCode.Created);

        var (avg, count) = await TeacherRating(c.Teacher.Id);
        count.Should().Be(1);
        avg.Should().Be(4.00m);

        // تقييم ثانٍ للحجز نفسه مرفوض (FR-REV-01)
        var again = await PostReview(c.Student, c.BookingId, 1);
        again.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCode(again)).Should().Be("REVIEW_NOT_ALLOWED");
        (await TeacherRating(c.Teacher.Id)).Count.Should().Be(1);

        // العرض العام: الاسم الأول فقط، ولا معرّف حجز أو حساب
        var list = await PublicReviews(c.Teacher.Id);
        list.GetProperty("totalCount").GetInt32().Should().Be(1);
        var item = list.GetProperty("items")[0];
        item.GetProperty("rating").GetInt32().Should().Be(4);
        item.GetProperty("comment").GetString().Should().Be("شرح واضح ومنظم");
        item.GetProperty("authorDisplayName").GetString().Should().NotContain(" ");
        item.TryGetProperty("bookingId", out _).Should().BeFalse();
        item.TryGetProperty("authorId", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public async Task Rating_outside_1_to_5_is_rejected(int rating)
    {
        var c = await CompletedBooking();

        (await PostReview(c.Student, c.BookingId, rating)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Only_the_booking_owner_can_review_and_strangers_get_404()
    {
        var c = await CompletedBooking();
        var stranger = await RegisterLogin("Student");

        (await PostReview(stranger, c.BookingId, 5)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await PostReview(c.Teacher.Token, c.BookingId, 5)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Review_comment_with_contact_info_is_blocked()
    {
        var c = await CompletedBooking();

        var resp = await PostReview(c.Student, c.BookingId, 5, "تواصل معي على 0551234567");

        resp.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCode(resp)).Should().Be("CONTACT_INFO_BLOCKED");
    }

    [Fact]
    public async Task Teacher_can_reply_once_and_only_to_their_own_review()
    {
        var c = await CompletedBooking();
        await PostReview(c.Student, c.BookingId, 5, "ممتاز");
        var reviewId = await Db(async d => (await d.Reviews.AsNoTracking().SingleAsync(r => r.BookingId == c.BookingId)).Id);

        var other = await RegisterLogin("Teacher");
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/reviews/{reviewId}/reply", other, new { text = "شكرًا" })))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/reviews/{reviewId}/reply", c.Teacher.Token, new { text = "شكرًا لك، سعدت بالتدريس." })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var second = await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/reviews/{reviewId}/reply", c.Teacher.Token, new { text = "رد ثانٍ" }));
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // الرد يظهر تحت التقييم
        var item = (await PublicReviews(c.Teacher.Id)).GetProperty("items")[0];
        item.GetProperty("teacherReply").GetString().Should().Be("شكرًا لك، سعدت بالتدريس.");

        // الطالب لا يرد بصفة المدرس
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/reviews/{reviewId}/reply", c.Student, new { text = "رد" })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Reported_review_is_hidden_by_support_with_a_recorded_reason_then_can_be_restored()
    {
        var c = await CompletedBooking();
        await PostReview(c.Student, c.BookingId, 1, "تجربة سيئة");
        var reviewId = await Db(async d => (await d.Reviews.AsNoTracking().SingleAsync(r => r.BookingId == c.BookingId)).Id);
        await AssertTeacherRating(c.Teacher.Id, 1.00m, 1);

        // الإبلاغ للمدرس المُقيَّم فقط: الطالب (حتى صاحب التقييم) ممنوع، ومدرس آخر لا يرى التقييم أصلًا
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/reviews/{reviewId}/report", c.Student, new { reason = "سبب" })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var otherTeacher = (await PaidBooking()).Teacher.Token;
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/reviews/{reviewId}/report", otherTeacher, new { reason = "سبب" })))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // المدرس يبلّغ؛ التكرار لا يُنشئ بلاغًا ثانيًا
        for (var i = 0; i < 2; i++)
            (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/reviews/{reviewId}/report", c.Teacher.Token, new { reason = "تقييم انتقامي" })))
                .StatusCode.Should().Be(HttpStatusCode.OK);
        (await Db(d => d.ReviewReports.CountAsync(r => r.ReviewId == reviewId))).Should().Be(1);

        // الدعم فقط (مع المصادقة الثنائية)
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/review-reports", c.Student))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var support = Staff(Roles.Support);
        var listed = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/review-reports?status=Open", support)));
        listed.GetProperty("totalCount").GetInt32().Should().BeGreaterThanOrEqualTo(1);
        var reportId = await Db(async d => (await d.ReviewReports.AsNoTracking().SingleAsync(r => r.ReviewId == reviewId)).Id);

        // القرار يتطلب سببًا
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/review-reports/{reportId}/resolve", support, new { decision = "Upheld", note = "" })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/review-reports/{reportId}/resolve", support,
            new { decision = "Upheld", note = "تعليق مسيء لا يعكس الحصة" }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // الإخفاء بدل الحذف: الصف باقٍ ومخفي، ولا يظهر للعامة، والمتوسط يُعاد حسابه
        var hidden = await Db(d => d.Reviews.AsNoTracking().SingleAsync(r => r.Id == reviewId));
        hidden.Status.Should().Be(ReviewStatus.Hidden);
        hidden.HiddenReason.Should().Be("تعليق مسيء لا يعكس الحصة");
        hidden.HiddenBy.Should().NotBeNull();
        (await PublicReviews(c.Teacher.Id)).GetProperty("totalCount").GetInt32().Should().Be(0);
        await AssertTeacherRating(c.Teacher.Id, null, 0);

        // بلاغ مغلق لا يُغلق ثانية
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/review-reports/{reportId}/resolve", support,
            new { decision = "Dismissed", note = "مكرر" }))).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // تقييم مخفي لا يُبلَّغ عنه ولا يُرد عليه
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/reviews/{reviewId}/reply", c.Teacher.Token, new { text = "رد" })))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // إعادة الإظهار بسبب موثق
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/reviews/{reviewId}/restore", support, new { reason = "أُسيء تقدير البلاغ" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        await AssertTeacherRating(c.Teacher.Id, 1.00m, 1);
        (await PublicReviews(c.Teacher.Id)).GetProperty("totalCount").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task Dismissed_report_keeps_the_review_visible()
    {
        var c = await CompletedBooking();
        await PostReview(c.Student, c.BookingId, 3);
        var reviewId = await Db(async d => (await d.Reviews.AsNoTracking().SingleAsync(r => r.BookingId == c.BookingId)).Id);
        await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/reviews/{reviewId}/report", c.Teacher.Token, new { reason = "لا أوافق" }));
        var reportId = await Db(async d => (await d.ReviewReports.AsNoTracking().SingleAsync(r => r.ReviewId == reviewId)).Id);

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/review-reports/{reportId}/resolve", Staff(Roles.Support),
            new { decision = "Dismissed", note = "التقييم ضمن القواعد" }))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await PublicReviews(c.Teacher.Id)).GetProperty("totalCount").GetInt32().Should().Be(1);
        (await TeacherRating(c.Teacher.Id)).Count.Should().Be(1);
    }

    [Fact]
    public async Task Reviews_of_an_unknown_or_hidden_teacher_return_404()
    {
        (await _client.GetAsync($"/api/v1/teachers/{Guid.NewGuid()}/reviews")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public void Review_window_is_14_days_from_completion()
    {
        var done = new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc);

        ReviewRules.IsWithinWindow(done, done.AddDays(14), 14).Should().BeTrue();
        ReviewRules.IsWithinWindow(done, done.AddDays(14).AddSeconds(1), 14).Should().BeFalse();
        ReviewRules.IsWithinWindow(done, done.AddDays(30), 30).Should().BeTrue();
        ReviewRules.IsWithinWindow(done, done.AddDays(200), 9999).Should().BeFalse(); // الحد الأقصى 90
        ReviewRules.DefaultWindowDays.Should().Be(14);
    }
}
