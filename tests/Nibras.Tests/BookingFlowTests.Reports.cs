using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Nibras.Domain.Identity;

namespace Nibras.Tests;

// المرحلة 10: تقارير الإدارة وتصدير CSV (FR-ADM-05/06). المقارنة بفروق قبل/بعد لأن القاعدة مشتركة بين الاختبارات.
public sealed partial class BookingFlowTests
{
    private async Task<JsonElement> CommissionReport(string groupBy = "Mode", string? staff = null) =>
        await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/admin/reports/commission?groupBy={groupBy}", staff ?? Staff(Roles.Finance))));

    [Fact]
    public async Task Commission_report_is_limited_to_finance_staff()
    {
        (await _client.GetAsync("/api/v1/admin/reports/commission")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/reports/commission", await RegisterLogin("Student")))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/reports/commission", Staff(Roles.Support)))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/reports/commission", Staff(Roles.Admin)))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Commission_report_matches_the_ledger_for_every_grouping_and_reflects_refund_reversals()
    {
        var before = await CommissionReport();
        var net0 = before.GetProperty("totalNet").GetDecimal();
        var rev0 = before.GetProperty("totalReversed").GetDecimal();

        var c = await CompletedBooking(); // 120 ر.س، عمولة 18
        var afterCompletion = await CommissionReport();
        (afterCompletion.GetProperty("totalNet").GetDecimal() - net0).Should().Be(18m);

        // استرداد جزئي 50 يعكس حصة العمولة تناسبيًا: 50 × 18 / 120 = 7.5
        await OpenDispute(c.Student, c.BookingId);
        var disputeId = await DisputeIdOf(c.BookingId);
        (await Decide(Staff(Roles.Support), disputeId, "PartialRefund", "تعويض جزئي", 50m)).EnsureSuccessStatusCode();
        var refund = await Db(d => d.Refunds.AsNoTracking().SingleAsync(r => r.BookingId == c.BookingId));
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/refunds/{refund.Id}/approve", Staff(Roles.Finance)))).EnsureSuccessStatusCode();

        foreach (var g in new[] { "Day", "Teacher", "Subject", "City", "Mode" })
        {
            var r = await CommissionReport(g);
            r.GetProperty("matchesLedger").GetBoolean().Should().BeTrue($"التجميع حسب {g} يجب أن يطابق الدفتر");
            r.GetProperty("totalNet").GetDecimal().Should().Be(r.GetProperty("ledgerNet").GetDecimal());
            r.GetProperty("rows").EnumerateArray().Sum(x => x.GetProperty("commissionNet").GetDecimal())
                .Should().Be(r.GetProperty("totalNet").GetDecimal());
        }

        var after = await CommissionReport();
        after.GetProperty("totalReversed").GetDecimal().Should().Be(rev0 + 7.5m);
        after.GetProperty("totalNet").GetDecimal().Should().Be(net0 + 10.5m);

        // صف المدرس نفسه يحمل صافي هذا الحجز
        var byTeacher = await CommissionReport("Teacher");
        var row = byTeacher.GetProperty("rows").EnumerateArray().Single(x => x.GetProperty("key").GetString() == c.Teacher.Id.ToString());
        row.GetProperty("commissionNet").GetDecimal().Should().Be(10.5m);
    }

    [Fact]
    public async Task Commission_report_exports_csv_with_bom_and_a_total_row()
    {
        await CompletedBooking();
        var resp = await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/reports/commission?groupBy=Mode&format=csv", Staff(Roles.Finance)));

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        resp.Content.Headers.ContentType!.MediaType.Should().Be("text/csv");
        var bytes = await resp.Content.ReadAsByteArrayAsync();
        bytes.Take(3).Should().Equal(0xEF, 0xBB, 0xBF);
        var text = System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        text.Should().StartWith("key,label,bookings,commission_recognized,commission_reversed,commission_net");
        text.Should().Contain("TOTAL,");
    }

    [Fact]
    public async Task Commission_report_rejects_an_inverted_period()
    {
        var resp = await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/reports/commission?from=2026-10-10&to=2026-10-01", Staff(Roles.Finance)));
        resp.StatusCode.Should().BeOneOf(HttpStatusCode.BadRequest, (HttpStatusCode)422);
    }

    [Fact]
    public void Csv_cells_are_neutralised_against_formula_injection_and_quoted()
    {
        Nibras.Application.Admin.CsvWriter.Cell("=SUM(A1)").Should().Be("'=SUM(A1)");
        Nibras.Application.Admin.CsvWriter.Cell("a,b").Should().Be("\"a,b\"");
        Nibras.Application.Admin.CsvWriter.Cell("say \"hi\"").Should().Be("\"say \"\"hi\"\"\"");
        Nibras.Application.Admin.CsvWriter.Cell("عادي").Should().Be("عادي");
    }

    // ───────── تصدير CSV للحجوزات والمدفوعات (FR-ADM-05) ─────────

    private async Task<(HttpResponseMessage Resp, string Text)> ExportCsv(string kind, string? staff = null, string query = "")
    {
        var resp = await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/admin/reports/export/{kind}{query}", staff ?? Staff(Roles.Finance)));
        var bytes = await resp.Content.ReadAsByteArrayAsync();
        var text = bytes.Length > 3 ? System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3) : "";
        return (resp, text);
    }

    [Fact]
    public async Task Bookings_export_contains_the_booking_without_personal_data_and_is_audited()
    {
        var c = await PaidBooking();
        var auditsBefore = await Db(d => d.AuditLogs.CountAsync(a => a.Action == "report.exported"));

        var (resp, text) = await ExportCsv("bookings");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        resp.Content.Headers.ContentType!.MediaType.Should().Be("text/csv");
        resp.Headers.GetValues("X-Truncated").Single().Should().Be("false");
        text.Should().StartWith("booking_id,status,mode,created_utc,start_utc,end_utc,student_id,teacher_id");
        var line = text.Split("\r\n").Single(l => l.StartsWith(c.BookingId.ToString()));
        line.Should().Contain("Confirmed").And.Contain(c.Teacher.Id.ToString()).And.Contain("120.00");
        text.Should().NotContain("@").And.NotContain("+966"); // لا بريد ولا جوال
        (await Db(d => d.AuditLogs.CountAsync(a => a.Action == "report.exported"))).Should().Be(auditsBefore + 1);
    }

    [Fact]
    public async Task Payments_export_lists_the_payment_without_provider_references()
    {
        var c = await PaidBooking();
        var paymentId = await HeldPaymentOf(c.BookingId);

        var (resp, text) = await ExportCsv("payments");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        text.Should().StartWith("payment_id,booking_id,provider,status,amount,currency,refunded_amount");
        var line = text.Split("\r\n").Single(l => l.StartsWith(paymentId.ToString()));
        line.Should().Contain("Succeeded").And.Contain("120.00").And.Contain(c.BookingId.ToString());
        var row = await PaymentRow(paymentId);
        if (!string.IsNullOrEmpty(row.ProviderReference)) text.Should().NotContain(row.ProviderReference);
    }

    [Fact]
    public async Task Export_honours_the_period_and_validates_input()
    {
        await PaidBooking();
        var (_, past) = await ExportCsv("bookings", query: "?from=2020-01-01&to=2020-01-31");
        past.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Should().HaveCount(1); // الترويسة فقط

        (await ExportCsv("bookings", query: "?from=2026-10-10&to=2026-10-01")).Resp.StatusCode.Should().BeOneOf(HttpStatusCode.BadRequest, (HttpStatusCode)422);
        (await ExportCsv("bookings", query: "?from=2024-01-01&to=2026-01-01")).Resp.StatusCode.Should().BeOneOf(HttpStatusCode.BadRequest, (HttpStatusCode)422);
        (await ExportCsv("users")).Resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Export_is_limited_to_finance_staff()
    {
        (await _client.GetAsync("/api/v1/admin/reports/export/bookings")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await ExportCsv("bookings", await RegisterLogin("Student"))).Resp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ExportCsv("payments", Staff(Roles.Support))).Resp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ExportCsv("payments", Staff(Roles.Admin))).Resp.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
