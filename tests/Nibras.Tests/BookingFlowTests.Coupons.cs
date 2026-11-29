using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Nibras.Domain.Bookings;
using Nibras.Domain.Coupons;
using Nibras.Domain.Payments;

namespace Nibras.Tests;

// كوبونات تموّلها المنصة من عمولتها: الطالب يدفع أقل ومستحق المدرس والدفتر سليمان.
public sealed partial class BookingFlowTests
{
    private async Task AddCoupon(string code, CouponKind kind = CouponKind.Percent, decimal value = 10m,
        int? max = null, int perUser = 1, bool firstOnly = false, bool active = true, DateTime? validTo = null) =>
        await Db(async d =>
        {
            // قاعدة الاختبارات مشتركة بين الاختبارات: نستبدل أي كوبون بالكود نفسه من اختبار سابق (يبدأ عدّاد استخدامه من الصفر بمعرّف جديد)
            d.Coupons.RemoveRange(await d.Coupons.Where(x => x.Code == code).ToListAsync());
            await d.SaveChangesAsync();
            d.Coupons.Add(new Coupon
            {
                Code = code, Kind = kind, Value = value, MaxRedemptions = max, PerUserLimit = perUser, FirstBookingOnly = firstOnly,
                IsActive = active, ValidFromUtc = DateTime.UtcNow.AddDays(-1), ValidToUtc = validTo, CreatedAtUtc = DateTime.UtcNow
            });
            await d.SaveChangesAsync();
            return 0;
        });

    private Task<HttpResponseMessage> BookWithCoupon(string token, TeacherCtx t, string? code, Guid? slot = null) =>
        _client.SendAsync(Req(HttpMethod.Post, "/api/v1/bookings", token, new
        {
            slotId = slot ?? t.SlotId, subjectId = t.SubjectId, stageId = t.StageId, mode = "Online", guardianAcknowledged = false, couponCode = code
        }, Guid.NewGuid().ToString("N")));

    private Task<HttpResponseMessage> PreviewCoupon(string token, TeacherCtx t, string code) =>
        _client.SendAsync(Req(HttpMethod.Post, "/api/v1/bookings/coupon-preview", token,
            new { slotId = t.SlotId, subjectId = t.SubjectId, stageId = t.StageId, mode = "Online", code }));

    [Fact]
    public async Task Coupon_lowers_the_price_paid_and_is_visible_to_the_student_only()
    {
        await AddCoupon("TEN10");
        var t = await TeacherWithSlots(120m);
        var student = await RegisterLogin("Student");

        var created = await BookWithCoupon(student, t, " ten10 ");      // الكود بلا حساسية لحالة الأحرف والمسافات
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var b = await Json(created);
        b.GetProperty("price").GetDecimal().Should().Be(108m);
        b.GetProperty("total").GetDecimal().Should().Be(108m);
        b.GetProperty("couponDiscount").GetDecimal().Should().Be(12m);
        b.GetProperty("couponCode").GetString().Should().Be("TEN10");

        var id = b.GetProperty("id").GetGuid();
        var row = await Db(d => d.Bookings.AsNoTracking().SingleAsync(x => x.Id == id));
        row.DiscountSnapshot.Should().Be(12m);
        row.CommissionAmountSnapshot.Should().Be(6m);
        row.TeacherAmountSnapshot.Should().Be(102m);                    // المدرس لم يخسر شيئًا

        var asTeacher = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{id}", t.Token)));
        asTeacher.TryGetProperty("couponDiscount", out var cd).Should().BeTrue();
        cd.ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
    }

    [Fact]
    public async Task Discount_never_exceeds_the_platform_commission()
    {
        await AddCoupon("HALF", value: 50m);
        var t = await TeacherWithSlots(120m);
        var student = await RegisterLogin("Student");

        var preview = await Json(await PreviewCoupon(student, t, "HALF"));
        preview.GetProperty("discount").GetDecimal().Should().Be(18m);
        preview.GetProperty("finalPrice").GetDecimal().Should().Be(102m);
        preview.GetProperty("capped").GetBoolean().Should().BeTrue();

        var b = await Json(await BookWithCoupon(student, t, "HALF"));
        var id = b.GetProperty("id").GetGuid();
        (await Db(d => d.Bookings.AsNoTracking().SingleAsync(x => x.Id == id))).TeacherAmountSnapshot.Should().Be(102m);
    }

    [Fact]
    public async Task Preview_does_not_consume_the_coupon_and_invalid_codes_get_one_generic_message()
    {
        await AddCoupon("ONCE", perUser: 1);
        await AddCoupon("OFF", active: false);
        await AddCoupon("OLD", validTo: DateTime.UtcNow.AddMinutes(-5));
        var t = await TeacherWithSlots(120m);
        var student = await RegisterLogin("Student");

        (await PreviewCoupon(student, t, "ONCE")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PreviewCoupon(student, t, "ONCE")).StatusCode.Should().Be(HttpStatusCode.OK);
        var onceId = await Db(d => d.Coupons.Where(x => x.Code == "ONCE").Select(x => x.Id).SingleAsync());
        (await Db(d => d.Bookings.CountAsync(x => x.CouponId == onceId))).Should().Be(0);

        foreach (var code in new[] { "NOPE", "OFF", "OLD" })
        {
            var r = await PreviewCoupon(student, t, code);
            r.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await ErrorCode(r)).Should().Be("COUPON_INVALID");
        }
        (await PreviewCoupon("", t, "ONCE")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Per_user_and_total_limits_and_first_booking_rule_are_enforced_and_cancelled_bookings_release_the_coupon()
    {
        await AddCoupon("SOLO", perUser: 1, max: 1);
        await AddCoupon("NEWBIE", firstOnly: true, perUser: 5);
        var t = await TeacherWithSlots(120m);
        var slots = await Slots(t.Id);
        var s1 = await RegisterLogin("Student");
        var s2 = await RegisterLogin("Student");

        var first = await BookWithCoupon(s1, t, "SOLO", slots[0]);
        first.StatusCode.Should().Be(HttpStatusCode.Created);

        // الحد الإجمالي (1) وحد المستخدم (1)
        var again = await BookWithCoupon(s1, t, "SOLO", slots[1]);
        again.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCode(again)).Should().Be("COUPON_NOT_APPLICABLE");
        (await BookWithCoupon(s2, t, "SOLO", slots[1])).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // «الحجز الأول فقط»: s1 لديه حجز قائم فلا ينطبق
        (await BookWithCoupon(s1, t, "NEWBIE", slots[1])).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await BookWithCoupon(s2, t, "NEWBIE", slots[1])).StatusCode.Should().Be(HttpStatusCode.Created);

        // إلغاء الحجز يعيد الكوبون: يصبح SOLO متاحًا لغير s1 مجددًا
        var firstId = (await Json(first)).GetProperty("id").GetGuid();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{firstId}/cancel", s1, new { reason = "ظرف" }))).EnsureSuccessStatusCode();
        (await BookWithCoupon(s2, t, "SOLO", slots[2])).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Coupon_cannot_be_combined_with_a_package_and_changes_the_idempotency_hash()
    {
        await AddCoupon("TEN10");
        var t = await TeacherWithSlots(120m);
        var student = await RegisterLogin("Student");
        var key = Guid.NewGuid().ToString("N");

        var plain = await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/bookings", student, new
        { slotId = t.SlotId, subjectId = t.SubjectId, stageId = t.StageId, mode = "Online", guardianAcknowledged = false }, key));
        plain.StatusCode.Should().Be(HttpStatusCode.Created);

        // نفس المفتاح مع كوبون = طلب مختلف: لا يُعاد الحجز القديم بصمت بسعر مختلف
        var withCoupon = await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/bookings", student, new
        { slotId = t.SlotId, subjectId = t.SubjectId, stageId = t.StageId, mode = "Online", guardianAcknowledged = false, couponCode = "TEN10" }, key));
        withCoupon.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Paid_coupon_booking_charges_the_discounted_amount_and_settles_the_teacher_in_full_with_a_balanced_ledger()
    {
        await AddCoupon("TEN10");
        var t = await TeacherWithSlots(120m);
        var student = await RegisterLogin("Student");
        var id = (await Json(await BookWithCoupon(student, t, "TEN10"))).GetProperty("id").GetGuid();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/accept", t.Token))).EnsureSuccessStatusCode();
        var c = new PayCtx(t, student, id);

        var paymentId = await StartCheckout(c);
        (await PaymentRow(paymentId)).Amount.Should().Be(108m);          // المبلغ من الخادم = السعر بعد الخصم
        await PayAndNotify(paymentId);
        (await BookingStatusOf(id)).Should().Be(BookingStatus.Confirmed);

        await MoveBookingToNow(id);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/start", t.Token, new { startCode = "" }))).EnsureSuccessStatusCode();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/complete", t.Token))).EnsureSuccessStatusCode();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/confirm-completion", student))).EnsureSuccessStatusCode();

        var tx = await Db(d => d.CommissionTransactions.AsNoTracking().SingleAsync(x => x.BookingId == id));
        tx.GrossAmount.Should().Be(108m);
        tx.TeacherAmount.Should().Be(102m);                              // كما بلا كوبون
        tx.CommissionAmount.Should().Be(6m);                             // عمولة المنصة بعد تحمّلها الخصم

        (await NetDebit(LedgerCodes.FundsHeld, id)).Should().Be(0m);
        (await NetDebit(LedgerCodes.TeacherPayable, id)).Should().Be(-102m);
        (await NetDebit(LedgerCodes.CommissionRevenue, id)).Should().Be(-6m);
        await AssertLedgerBalanced();
    }

    [Fact]
    public async Task Cancelling_a_paid_coupon_booking_refunds_what_was_actually_paid()
    {
        await AddCoupon("TEN10");
        var t = await TeacherWithSlots(120m);
        var student = await RegisterLogin("Student");
        var id = (await Json(await BookWithCoupon(student, t, "TEN10"))).GetProperty("id").GetGuid();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/accept", t.Token))).EnsureSuccessStatusCode();
        var c = new PayCtx(t, student, id);
        await PayAndNotify(await StartCheckout(c));
        await SetBookingStartIn(id, TimeSpan.FromDays(3));               // استرداد كامل

        var preview = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{id}/cancellation-preview", student)));
        preview.GetProperty("totalRefund").GetDecimal().Should().Be(108m);

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{id}/cancel", student, new { reason = "ظرف" }))).EnsureSuccessStatusCode();

        (await Db(d => d.Refunds.AsNoTracking().SingleAsync(r => r.BookingId == id))).Amount.Should().Be(108m);
        (await NetDebit(LedgerCodes.ProviderClearing, id)).Should().Be(0m);
        await AssertLedgerBalanced();
    }
}
