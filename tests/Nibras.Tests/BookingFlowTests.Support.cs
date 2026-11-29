using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Nibras.Domain.Bookings;
using Nibras.Domain.Identity;
using Nibras.Domain.Support;

namespace Nibras.Tests;

// المرحلة 8: الشكاوى والدعم (FR-SUP-01/02) والإبلاغ العاجل (FR-LOC-08).
public sealed partial class BookingFlowTests
{
    private Task<HttpResponseMessage> CreateTicket(string token, object body) =>
        _client.SendAsync(Req(HttpMethod.Post, "/api/v1/support/tickets", token, body));

    private static object TicketBody(string category = "Technical", Guid? bookingId = null, bool urgent = false) =>
        new { category, subject = "مشكلة في الخدمة", description = "وصف تفصيلي للمشكلة التي واجهتها.", bookingId, urgent };

    private Task<HttpResponseMessage> StaffTicketPost(string staff, Guid id, string action, object? body = null) =>
        _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/support/tickets/{id}/{action}", staff, body));

    [Fact]
    public async Task Ticket_gets_a_unique_reference_and_the_owner_sees_only_their_own()
    {
        var u1 = await RegisterLogin("Student");
        var u2 = await RegisterLogin("Student");

        var created = await CreateTicket(u1, TicketBody());
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var t = await Json(created);
        t.GetProperty("reference").GetString().Should().StartWith("NB-");
        t.GetProperty("status").GetString().Should().Be("Open");
        var id = t.GetProperty("id").GetGuid();

        (await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/support/tickets/{id}", u1))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/support/tickets/{id}", u2))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/support/tickets", u2)))).GetProperty("items").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Ticket_linked_to_a_booking_is_limited_to_its_participants()
    {
        var c = await PaidBooking();
        var stranger = await RegisterLogin("Student");

        (await CreateTicket(c.Student, TicketBody("Booking", c.BookingId))).StatusCode.Should().Be(HttpStatusCode.Created);
        (await CreateTicket(c.Teacher.Token, TicketBody("Booking", c.BookingId))).StatusCode.Should().Be(HttpStatusCode.Created);
        (await CreateTicket(stranger, TicketBody("Booking", c.BookingId))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Safety_reports_default_to_high_priority_and_sort_first_in_the_queue()
    {
        var u = await RegisterLogin("Student");
        await CreateTicket(u, TicketBody("Technical"));
        var safety = await Json(await CreateTicket(u, TicketBody("Safety")));
        safety.GetProperty("priority").GetString().Should().Be("High");

        var list = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/support/tickets?pageSize=100", Staff(Roles.Support))));
        var items = list.GetProperty("items").EnumerateArray().ToList();
        var order = items.Select(i => (int)Enum.Parse<TicketPriority>(i.GetProperty("priority").GetString()!)).ToList();
        order.Should().BeInDescendingOrder();
    }

    [Fact]
    public async Task Urgent_report_requires_a_lesson_in_progress_and_returns_emergency_numbers()
    {
        var c = await PaidBooking();

        // قبل بدء الحصة: مرفوض
        (await CreateTicket(c.Student, TicketBody("Safety", c.BookingId, urgent: true))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        // بلا حجز: تحقق
        (await CreateTicket(c.Student, TicketBody("Safety", null, urgent: true))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await MoveBookingToNow(c.BookingId);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/bookings/{c.BookingId}/start", c.Teacher.Token, new { startCode = "" }))).EnsureSuccessStatusCode();
        (await BookingStatusOf(c.BookingId)).Should().Be(BookingStatus.InProgress);

        var resp = await CreateTicket(c.Student, TicketBody("Safety", c.BookingId, urgent: true));
        resp.StatusCode.Should().Be(HttpStatusCode.Created);
        var t = await Json(resp);
        t.GetProperty("priority").GetString().Should().Be("Urgent");
        t.GetProperty("emergencyNumbers").EnumerateArray().Select(x => x.GetString()).Should().Contain("911");
    }

    [Fact]
    public async Task Staff_reply_sets_first_response_notifies_owner_and_internal_notes_stay_hidden()
    {
        var u = await RegisterLogin("Student");
        var id = (await Json(await CreateTicket(u, TicketBody()))).GetProperty("id").GetGuid();
        var support = Staff(Roles.Support);

        (await StaffTicketPost(support, id, "reply", new { body = "ملاحظة داخلية", @internal = true })).StatusCode.Should().Be(HttpStatusCode.Created);
        (await Db(d => d.SupportTickets.AsNoTracking().SingleAsync(x => x.Id == id))).FirstResponseAtUtc.Should().BeNull();

        (await StaffTicketPost(support, id, "reply", new { body = "نعمل على مشكلتك.", @internal = false })).StatusCode.Should().Be(HttpStatusCode.Created);
        var row = await Db(d => d.SupportTickets.AsNoTracking().SingleAsync(x => x.Id == id));
        row.FirstResponseAtUtc.Should().NotBeNull();
        row.Status.Should().Be(TicketStatus.InProgress);

        var mine = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/support/tickets/{id}", u)));
        var msgs = mine.GetProperty("messages").EnumerateArray().ToList();
        msgs.Should().ContainSingle();
        msgs[0].GetProperty("body").GetString().Should().Be("نعمل على مشكلتك.");

        var admin = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/admin/support/tickets/{id}", support)));
        admin.GetProperty("messages").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task Status_machine_resolved_reopens_on_user_reply_and_closed_is_terminal()
    {
        var u = await RegisterLogin("Student");
        var id = (await Json(await CreateTicket(u, TicketBody()))).GetProperty("id").GetGuid();
        var support = Staff(Roles.Support);

        (await StaffTicketPost(support, id, "status", new { status = "Resolved" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/support/tickets/{id}/messages", u, new { body = "ما زالت المشكلة قائمة." })))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        (await Db(d => d.SupportTickets.AsNoTracking().SingleAsync(x => x.Id == id))).Status.Should().Be(TicketStatus.InProgress);

        (await StaffTicketPost(support, id, "status", new { status = "Closed" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await StaffTicketPost(support, id, "status", new { status = "InProgress" })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/support/tickets/{id}/messages", u, new { body = "رد متأخر" })))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Claiming_is_exclusive_and_the_admin_view_includes_the_booking_trail()
    {
        var c = await PaidBooking();
        var id = (await Json(await CreateTicket(c.Student, TicketBody("Payment", c.BookingId)))).GetProperty("id").GetGuid();

        (await StaffTicketPost(Staff(Roles.Support), id, "claim")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await StaffTicketPost(Staff(Roles.Support), id, "claim")).StatusCode.Should().Be(HttpStatusCode.Conflict); // موظف آخر

        var view = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/admin/support/tickets/{id}", Staff(Roles.Support))));
        view.GetProperty("booking").GetProperty("history").GetArrayLength().Should().BeGreaterThan(0);
        view.GetProperty("booking").GetProperty("payment").GetProperty("amount").GetDecimal().Should().Be(120m);
    }

    [Fact]
    public async Task Queue_is_closed_to_non_support_roles_and_open_tickets_are_capped()
    {
        var u = await RegisterLogin("Student");
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/support/tickets", u))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/support/tickets", Staff(Roles.Finance)))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        for (var i = 0; i < 10; i++) (await CreateTicket(u, TicketBody())).StatusCode.Should().Be(HttpStatusCode.Created);
        (await CreateTicket(u, TicketBody())).StatusCode.Should().Be((HttpStatusCode)429);
    }
}
