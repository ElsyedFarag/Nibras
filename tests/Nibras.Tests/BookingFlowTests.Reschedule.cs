using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nibras.Application.Bookings;
using Nibras.Infrastructure.Persistence;

namespace Nibras.Tests;

// FR-BKG-11: إعادة جدولة بطلب يوافق عليه الطرف الآخر، مرة واحدة قبل 24 ساعة، ويُحفظ الموعد القديم حتى الموافقة.
public sealed partial class BookingFlowTests
{
    private async Task<List<(Guid Id, DateTime Start)>> SlotsWithStart(Guid teacherId)
    {
        var resp = await Json(await _client.GetAsync($"/api/v1/teachers/{teacherId}/availability?mode=Online"));
        return resp.EnumerateArray()
            .Select(s => (Id: s.GetProperty("slotId").GetGuid(), Start: s.GetProperty("startUtc").GetDateTime()))
            .OrderBy(x => x.Start).ToList();
    }

    private sealed record RescheduleCtx(TeacherCtx T, string Student, Guid BookingId, Guid CurrentSlot, Guid OtherSlot);

    /// <summary>حجز أونلاين مؤكد (مدفوع) يبدأ بعد أكثر من 30 ساعة، مع فترة بديلة بعيدة بالمدة نفسها.</summary>
    private async Task<RescheduleCtx> ConfirmedFarBooking()
    {
        var t = await TeacherWithSlots();
        var far = (await SlotsWithStart(t.Id)).Where(s => s.Start > DateTime.UtcNow.AddHours(30)).ToList();
        far.Count.Should().BeGreaterThan(2);

        var student = await RegisterLogin("Student");
        var bookingId = (await Json(await Book(student, t, far[0].Id))).GetProperty("id").GetGuid();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{bookingId}/accept", t.Token))).EnsureSuccessStatusCode();
        await ConfirmPayment(bookingId);
        return new RescheduleCtx(t, student, bookingId, far[0].Id, far[1].Id);
    }

    private string RescheduleUrl(Guid bookingId, Guid? requestId = null, string? action = null) =>
        $"/api/v1/bookings/{bookingId}/reschedule-requests" + (requestId is null ? "" : $"/{requestId}") + (action is null ? "" : $"/{action}");

    private Task<HttpResponseMessage> RequestReschedule(string token, Guid bookingId, Guid slotId, string? reason = "ظرف طارئ") =>
        _client.SendAsync(Req(HttpMethod.Post, RescheduleUrl(bookingId), token, new { proposedSlotId = slotId, reason }));

    private async Task<DateTime> BookingStart(string token, Guid bookingId) =>
        (await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{bookingId}", token)))).GetProperty("startUtc").GetDateTime();

    [Fact]
    public async Task Approved_reschedule_moves_the_booking_swaps_the_slots_and_notifies_both_sides()
    {
        var c = await ConfirmedFarBooking();
        var originalStart = await BookingStart(c.Student, c.BookingId);

        var created = await RequestReschedule(c.Student, c.BookingId, c.OtherSlot);
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var req = await Json(created);
        var requestId = req.GetProperty("id").GetGuid();
        req.GetProperty("status").GetString().Should().Be("Pending");
        req.GetProperty("requestedByRole").GetString().Should().Be("Student");

        // أثناء الانتظار: الموعد القديم محفوظ للحجز، والمقترح محجوز، ولا يتوفر أي منهما للغير
        (await BookingStart(c.Student, c.BookingId)).Should().Be(originalStart);
        var during = (await SlotsWithStart(c.T.Id)).Select(s => s.Id).ToList();
        during.Should().NotContain([c.CurrentSlot, c.OtherSlot]);

        // طلب معلّق ثانٍ ممنوع
        (await RequestReschedule(c.Student, c.BookingId, (await SlotsWithStart(c.T.Id)).First(s => s.Start > DateTime.UtcNow.AddHours(30)).Id))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        // لا يوافق صاحب الطلب على طلبه
        (await _client.SendAsync(Req(HttpMethod.Post, RescheduleUrl(c.BookingId, requestId, "approve"), c.Student)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var approved = await Json(await _client.SendAsync(Req(HttpMethod.Post, RescheduleUrl(c.BookingId, requestId, "approve"), c.T.Token)));
        approved.GetProperty("status").GetString().Should().Be("Approved");

        // الحجز انتقل للموعد الجديد، والقديم عاد متاحًا، والجديد محجوز
        var newStart = await BookingStart(c.Student, c.BookingId);
        newStart.Should().NotBe(originalStart);
        newStart.Should().Be(req.GetProperty("proposedStartUtc").GetDateTime());
        var after = (await SlotsWithStart(c.T.Id)).Select(s => s.Id).ToList();
        after.Should().Contain(c.CurrentSlot).And.NotContain(c.OtherSlot);

        // مرة واحدة فقط
        var again = await RequestReschedule(c.Student, c.BookingId, c.CurrentSlot);
        again.StatusCode.Should().Be((HttpStatusCode)422);
        (await ErrorCode(again)).Should().Be("RESCHEDULE_NOT_ALLOWED");

        // إشعار للطرفين
        (await Notifications(c.T.Token)).GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("type").GetString()!).Should().Contain("booking.reschedule_requested");
        (await Notifications(c.Student)).GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("type").GetString()!).Should().Contain("booking.reschedule_approved");
    }

    [Fact]
    public async Task Rejected_request_keeps_the_original_time_frees_the_proposed_slot_and_allows_another_try()
    {
        var c = await ConfirmedFarBooking();
        var originalStart = await BookingStart(c.Student, c.BookingId);
        var requestId = (await Json(await RequestReschedule(c.Student, c.BookingId, c.OtherSlot))).GetProperty("id").GetGuid();

        // الغريب لا يرى ولا يرد
        var stranger = await RegisterLogin("Student");
        (await _client.SendAsync(Req(HttpMethod.Get, RescheduleUrl(c.BookingId), stranger))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.SendAsync(Req(HttpMethod.Post, RescheduleUrl(c.BookingId, requestId, "reject"), stranger, new { reason = "x" })))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // صاحب الطلب لا يرفضه (يسحبه)
        (await _client.SendAsync(Req(HttpMethod.Post, RescheduleUrl(c.BookingId, requestId, "reject"), c.Student, new { reason = "x" })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await _client.SendAsync(Req(HttpMethod.Post, RescheduleUrl(c.BookingId, requestId, "reject"), c.T.Token, new { reason = "غير متاح" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await BookingStart(c.Student, c.BookingId)).Should().Be(originalStart);
        (await SlotsWithStart(c.T.Id)).Select(s => s.Id).Should().Contain(c.OtherSlot); // حُرّرت
        // الطلب المغلق لا يُعالَج ثانية
        (await _client.SendAsync(Req(HttpMethod.Post, RescheduleUrl(c.BookingId, requestId, "approve"), c.T.Token)))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        // طلب جديد بعد الرفض مسموح (ضمن السقف)
        (await RequestReschedule(c.Student, c.BookingId, c.OtherSlot)).StatusCode.Should().Be(HttpStatusCode.Created);

        var list = await Json(await _client.SendAsync(Req(HttpMethod.Get, RescheduleUrl(c.BookingId), c.Student)));
        list.GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task Teacher_initiated_request_needs_the_student_and_the_requester_can_withdraw()
    {
        var c = await ConfirmedFarBooking();

        var requestId = (await Json(await RequestReschedule(c.T.Token, c.BookingId, c.OtherSlot))).GetProperty("id").GetGuid();

        // المدرس لا يوافق على طلبه، ولا يسحب غيرُ صاحب الطلب
        (await _client.SendAsync(Req(HttpMethod.Post, RescheduleUrl(c.BookingId, requestId, "approve"), c.T.Token)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Post, RescheduleUrl(c.BookingId, requestId, "withdraw"), c.Student)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var mine = await Json(await _client.SendAsync(Req(HttpMethod.Get, RescheduleUrl(c.BookingId), c.Student)));
        mine[0].GetProperty("canRespond").GetBoolean().Should().BeTrue();
        mine[0].GetProperty("requestedByRole").GetString().Should().Be("Teacher");

        (await _client.SendAsync(Req(HttpMethod.Post, RescheduleUrl(c.BookingId, requestId, "withdraw"), c.T.Token)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await SlotsWithStart(c.T.Id)).Select(s => s.Id).Should().Contain(c.OtherSlot);

        // موافقة الطالب على طلب مسحوب: 409
        (await _client.SendAsync(Req(HttpMethod.Post, RescheduleUrl(c.BookingId, requestId, "approve"), c.Student)))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        // طلب جديد من المدرس يوافق عليه الطالب
        var second = (await Json(await RequestReschedule(c.T.Token, c.BookingId, c.OtherSlot))).GetProperty("id").GetGuid();
        (await _client.SendAsync(Req(HttpMethod.Post, RescheduleUrl(c.BookingId, second, "approve"), c.Student)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Reschedule_is_refused_when_too_close_unconfirmed_or_the_slot_is_not_valid()
    {
        // قريب (<24 ساعة): أول فترة متاحة تبدأ بعد 3 ساعات على الأقل وقبل 24 ساعة دائمًا لأن التوفر يومي
        var t = await TeacherWithSlots();
        var student = await RegisterLogin("Student");
        var all = await SlotsWithStart(t.Id);
        var near = await Json(await Book(student, t, all[0].Id));
        var nearId = near.GetProperty("id").GetGuid();

        // قبل القبول والدفع: 409 (ليس مؤكدًا)
        (await RequestReschedule(student, nearId, all.Last().Id)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{nearId}/accept", t.Token))).EnsureSuccessStatusCode();
        await ConfirmPayment(nearId);
        var tooClose = await RequestReschedule(student, nearId, all.Last().Id);
        tooClose.StatusCode.Should().Be((HttpStatusCode)422);
        (await ErrorCode(tooClose)).Should().Be("RESCHEDULE_NOT_ALLOWED");

        // فترة غير صالحة على حجز بعيد: نفس الفترة، فترة مدرس آخر، فترة غير موجودة
        var c = await ConfirmedFarBooking();
        (await RequestReschedule(c.Student, c.BookingId, c.CurrentSlot)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await RequestReschedule(c.Student, c.BookingId, Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var other = await TeacherWithSlots();
        var foreignSlot = (await SlotsWithStart(other.Id)).First().Id;
        (await RequestReschedule(c.Student, c.BookingId, foreignSlot)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // لا مصادقة
        (await _client.SendAsync(Req(HttpMethod.Post, RescheduleUrl(c.BookingId), null, new { proposedSlotId = c.OtherSlot })))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Cancelling_the_booking_closes_the_pending_request_and_frees_the_proposed_slot()
    {
        var c = await ConfirmedFarBooking();
        var requestId = (await Json(await RequestReschedule(c.Student, c.BookingId, c.OtherSlot))).GetProperty("id").GetGuid();

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/cancel", c.Student, new { reason = "تعذّر الحضور" })))
            .EnsureSuccessStatusCode();

        var list = await Json(await _client.SendAsync(Req(HttpMethod.Get, RescheduleUrl(c.BookingId), c.Student)));
        list.EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == requestId).GetProperty("status").GetString().Should().Be("Cancelled");

        var free = (await SlotsWithStart(c.T.Id)).Select(s => s.Id).ToList();
        free.Should().Contain([c.CurrentSlot, c.OtherSlot]);
    }

    [Fact]
    public async Task Maintenance_expires_unanswered_requests_and_frees_the_proposed_slot()
    {
        var c = await ConfirmedFarBooking();
        var requestId = (await Json(await RequestReschedule(c.Student, c.BookingId, c.OtherSlot))).GetProperty("id").GetGuid();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
            var r = await db.RescheduleRequests.SingleAsync(x => x.Id == requestId);
            r.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();

            var result = await scope.ServiceProvider.GetRequiredService<IBookingMaintenance>().RunAsync(default);
            result.RescheduleClosed.Should().BeGreaterThanOrEqualTo(1);
        }

        var list = await Json(await _client.SendAsync(Req(HttpMethod.Get, RescheduleUrl(c.BookingId), c.Student)));
        list[0].GetProperty("status").GetString().Should().Be("Expired");
        (await SlotsWithStart(c.T.Id)).Select(s => s.Id).Should().Contain(c.OtherSlot);

        // انتهت المهلة: لا موافقة متأخرة
        (await _client.SendAsync(Req(HttpMethod.Post, RescheduleUrl(c.BookingId, requestId, "approve"), c.T.Token)))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Home_reschedule_is_refused_once_the_teacher_stops_serving_the_booked_district()
    {
        var ctx = await ConfirmedHomeBooking();

        // نبعد موعد الحجز كي لا يمنعه حدّ الساعات، ثم نوقف منطقة الخدمة
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
            var b = await db.Bookings.SingleAsync(x => x.Id == ctx.BookingId);
            b.StartUtc = DateTime.UtcNow.AddHours(60);
            b.EndUtc = b.StartUtc.AddHours(1);
            foreach (var a in await db.TeacherServiceAreas.Where(a => a.TeacherId == ctx.TeacherId).ToListAsync()) a.IsActive = false;
            await db.SaveChangesAsync();
        }

        var slots = await Json(await _client.GetAsync($"/api/v1/teachers/{ctx.TeacherId}/availability?mode=Home"));
        var other = slots.EnumerateArray().Last().GetProperty("slotId").GetGuid();

        var resp = await RequestReschedule(ctx.ParentToken, ctx.BookingId, other);
        resp.StatusCode.Should().Be((HttpStatusCode)422);
        (await Json(resp)).GetProperty("message").GetString().Should().Contain("حيّ الحصة");
    }
}
