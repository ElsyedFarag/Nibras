using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nibras.Domain.Identity;
using Nibras.Domain.Payments;

namespace Nibras.Tests;

// محفظة المدرس: حساب بنكي (IBAN) ثم طلب سحب من الرصيد المتاح.
public sealed partial class BookingFlowTests
{
    private const string ValidIban = "SA0380000000608010167519";

    private async Task VerifyBank(Guid teacherId, string? note = null) =>
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/bank-accounts/{teacherId}/verify", StaffAs(Roles.Finance), new { note }))).EnsureSuccessStatusCode();

    [Fact]
    public async Task Wallet_is_for_teachers_only_and_bank_account_is_validated_and_masked()
    {
        var c = await CompletedBooking();
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/wallet", c.Student))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var before = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/wallet", c.Teacher.Token)));
        before.GetProperty("bankAccount").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        before.GetProperty("canWithdraw").GetBoolean().Should().BeFalse();

        foreach (var bad in new[] { "SA0380000000608010167518", "SA03", "GB82WEST12345698765432", "" })
            (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/wallet/bank-account", c.Teacher.Token, new { holderName = "فرج السيد", iban = bad })))
                .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/wallet/bank-account", c.Teacher.Token, new { holderName = "", iban = ValidIban })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var saved = await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/wallet/bank-account", c.Teacher.Token, new { holderName = "فرج السيد", iban = "sa03 8000 0000 6080 1016 7519" }));
        saved.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await saved.Content.ReadAsStringAsync();
        body.Should().Contain("7519").And.NotContain(ValidIban);

        var wallet = await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/wallet", c.Teacher.Token));
        (await wallet.Content.ReadAsStringAsync()).Should().NotContain(ValidIban);
    }

    [Fact]
    public async Task Teacher_withdraws_available_balance_once_and_only_with_a_bank_account()
    {
        var c = await CompletedBooking();
        var token = c.Teacher.Token;

        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/wallet/withdraw", token))).StatusCode.Should().Be(HttpStatusCode.BadRequest); // بلا IBAN
        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/wallet/bank-account", token, new { holderName = "فرج السيد", iban = ValidIban }))).EnsureSuccessStatusCode();
        await VerifyBank(c.Teacher.Id, "اختلاف كتابة الاسم في الاختبار");

        var wallet = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/wallet", token)));
        wallet.GetProperty("available").GetDecimal().Should().Be(102m); // المصنع يضبط PayoutHoldHours=0
        wallet.GetProperty("canWithdraw").GetBoolean().Should().BeTrue();

        var payout = await Json(await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/wallet/withdraw", token)));
        payout.GetProperty("amount").GetDecimal().Should().Be(102m);
        payout.GetProperty("status").GetString().Should().Be("Pending");
        payout.GetProperty("teacherId").GetGuid().Should().Be(c.Teacher.Id);

        var after = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/wallet", token)));
        after.GetProperty("available").GetDecimal().Should().Be(0m);
        after.GetProperty("inPayout").GetDecimal().Should().Be(102m);
        after.GetProperty("payouts").GetArrayLength().Should().Be(1);
        after.GetProperty("canWithdraw").GetBoolean().Should().BeFalse();

        // لا سحب مكرر لنفس الرصيد
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/wallet/withdraw", token))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await NotificationsOfType(token, "payout.requested")).Should().Be(1);

        // الإدارة المالية ترى الدفعة وتكمل دورتها كالمعتاد
        var list = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/payouts", StaffAs(Roles.Finance))));
        list.GetProperty("items").EnumerateArray().Any(p => p.GetProperty("id").GetGuid() == payout.GetProperty("id").GetGuid()).Should().BeTrue();
    }

    /// <summary>يضيف حسابًا بنكيًا وهميًا مباشرة في القاعدة لاختبارات تولّد دفعات ولا تهمها بيانات الحساب.</summary>
    private Task EnsureBankAccount(Guid teacherId) => Db(async d =>
    {
        using var scope = factory.Services.CreateScope();
        var cipher = scope.ServiceProvider.GetRequiredService<Nibras.Application.Abstractions.IFieldCipher>();
        if (!await d.TeacherBankAccounts.AnyAsync(a => a.TeacherId == teacherId))
        {
            d.TeacherBankAccounts.Add(new TeacherBankAccount { TeacherId = teacherId, HolderName = "اختبار", IbanEnc = cipher.Protect(ValidIban), IbanLast4 = ValidIban[^4..], UpdatedAtUtc = DateTime.UtcNow, Status = BankVerificationStatus.Verified });
            await d.SaveChangesAsync();
        }
        return 0;
    });

    [Fact]
    public async Task Admin_payout_generation_skips_teachers_without_a_bank_account()
    {
        var c = await CompletedBooking();
        var finance = StaffAs(Roles.Finance);

        var none = await Json(await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/payouts/generate", finance)));
        none.EnumerateArray().Any(p => p.GetProperty("teacherId").GetGuid() == c.Teacher.Id).Should().BeFalse();
        (await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/wallet", c.Teacher.Token))))
            .GetProperty("available").GetDecimal().Should().Be(102m); // الرصيد باقٍ متاحًا حتى يضيف IBAN

        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/wallet/bank-account", c.Teacher.Token, new { holderName = "فرج السيد", iban = ValidIban }))).EnsureSuccessStatusCode();
        // الحساب غير الموثّق لا يستلم دفعة
        (await Json(await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/payouts/generate", finance))))
            .EnumerateArray().Any(p => p.GetProperty("teacherId").GetGuid() == c.Teacher.Id).Should().BeFalse();
        await VerifyBank(c.Teacher.Id, "اختلاف كتابة الاسم في الاختبار");
        var made = await Json(await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/payouts/generate", finance)));
        made.EnumerateArray().Any(p => p.GetProperty("teacherId").GetGuid() == c.Teacher.Id).Should().BeTrue();
    }

    [Fact]
    public async Task Finance_sees_full_iban_in_details_and_csv_only_with_the_finance_role_and_it_is_audited()
    {
        var c = await CompletedBooking();
        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/wallet/bank-account", c.Teacher.Token, new { holderName = "فرج السيد", iban = ValidIban }))).EnsureSuccessStatusCode();
        await VerifyBank(c.Teacher.Id, "اختلاف كتابة الاسم في الاختبار");
        var payout = await Json(await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/wallet/withdraw", c.Teacher.Token)));
        var id = payout.GetProperty("id").GetGuid();
        var finance = StaffAs(Roles.Finance);

        var details = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/admin/payouts/{id}/bank-details", finance)));
        details.GetProperty("iban").GetString().Should().Be(ValidIban);
        details.GetProperty("holderName").GetString().Should().Be("فرج السيد");
        details.GetProperty("amount").GetDecimal().Should().Be(102m);

        var csv = await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/payouts/export", finance));
        csv.StatusCode.Should().Be(HttpStatusCode.OK);
        csv.Content.Headers.ContentType!.MediaType.Should().Be("text/csv");
        (await csv.Content.ReadAsStringAsync()).Should().Contain(id.ToString()).And.Contain(ValidIban).And.Contain("102.00");

        (await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/admin/payouts/{id}/bank-details", c.Teacher.Token))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/payouts/export", c.Student))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // الاطلاع والتصدير مسجَّلان، ولا يظهر الـIBAN كاملًا في سجل التدقيق
        var logs = await Db(d => d.AuditLogs.AsNoTracking().Where(a => a.Action == "payout.bank_viewed" || a.Action == "payout.exported").ToListAsync());
        logs.Select(a => a.Action).Should().Contain(["payout.bank_viewed", "payout.exported"]);
        logs.Should().NotContain(a => (a.After ?? "").Contains(ValidIban));
    }
}
