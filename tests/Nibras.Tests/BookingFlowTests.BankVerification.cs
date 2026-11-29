using System.Net;
using System.Numerics;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Nibras.Domain.Identity;

namespace Nibras.Tests;

// توثيق الحساب البنكي من المالية قبل أول تحويل، وتنبيه المدرس عند تغييره.
public sealed partial class BookingFlowTests
{
    private static string MakeIban(string bban20)
    {
        var rem = (int)(BigInteger.Parse(bban20 + "281000") % 97); // "SA00" => 28 10 00 00
        return $"SA{98 - rem:D2}{bban20}";
    }

    private Task<HttpResponseMessage> SaveBank(string token, string holder, string iban) =>
        _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/wallet/bank-account", token, new { holderName = holder, iban }));

    [Fact]
    public async Task Unverified_bank_account_cannot_withdraw_until_finance_verifies_it()
    {
        var c = await CompletedBooking();
        var finance = StaffAs(Roles.Finance);
        (await SaveBank(c.Teacher.Token, "نور اختبار", ValidIban)).EnsureSuccessStatusCode();

        var wallet = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/wallet", c.Teacher.Token)));
        wallet.GetProperty("bankAccount").GetProperty("status").GetString().Should().Be("Pending");
        wallet.GetProperty("canWithdraw").GetBoolean().Should().BeFalse();
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/wallet/withdraw", c.Teacher.Token))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // تظهر في قائمة الانتظار مع تطابق الاسم والهوية، وللمالية فقط
        var list = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/bank-accounts", finance)));
        var row = list.EnumerateArray().Single(x => x.GetProperty("teacherId").GetGuid() == c.Teacher.Id);
        row.GetProperty("nameMatches").GetBoolean().Should().BeTrue();
        row.GetProperty("teacherApproved").GetBoolean().Should().BeTrue();
        row.GetProperty("identityApproved").GetBoolean().Should().BeTrue();
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/bank-accounts", c.Student))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/bank-accounts", c.Teacher.Token))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // الاطلاع على الـIBAN الكامل مسجَّل
        var details = await Json(await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/admin/bank-accounts/{c.Teacher.Id}/details", finance)));
        details.GetProperty("iban").GetString().Should().Be(ValidIban);

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/bank-accounts/{c.Teacher.Id}/verify", finance, new { }))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/bank-accounts/{c.Teacher.Id}/verify", finance, new { }))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await NotificationsOfType(c.Teacher.Token, "bank.verified")).Should().Be(1);

        var after = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/wallet", c.Teacher.Token)));
        after.GetProperty("bankAccount").GetProperty("status").GetString().Should().Be("Verified");
        after.GetProperty("canWithdraw").GetBoolean().Should().BeTrue();
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/wallet/withdraw", c.Teacher.Token))).StatusCode.Should().Be(HttpStatusCode.OK);

        var logs = await Db(d => d.AuditLogs.AsNoTracking().Where(a => a.Action == "bank.iban_viewed" || a.Action == "bank.verified").ToListAsync());
        logs.Select(a => a.Action).Should().Contain(["bank.iban_viewed", "bank.verified"]);
        logs.Should().NotContain(a => (a.After ?? "").Contains(ValidIban));
    }

    [Fact]
    public async Task Verification_with_a_mismatched_name_needs_a_recorded_reason()
    {
        var c = await CompletedBooking();
        var finance = StaffAs(Roles.Finance);
        (await SaveBank(c.Teacher.Token, "شخص آخر تمامًا", ValidIban)).EnsureSuccessStatusCode();

        var list = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/bank-accounts", finance)));
        list.EnumerateArray().Single(x => x.GetProperty("teacherId").GetGuid() == c.Teacher.Id).GetProperty("nameMatches").GetBoolean().Should().BeFalse();

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/bank-accounts/{c.Teacher.Id}/verify", finance, new { }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/bank-accounts/{c.Teacher.Id}/verify", finance, new { note = "حساب الزوج، وثيقة بنكية مرفقة" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Rejected_account_shows_the_reason_to_the_teacher_and_blocks_withdrawal()
    {
        var c = await CompletedBooking();
        var finance = StaffAs(Roles.Finance);
        (await SaveBank(c.Teacher.Token, "نور اختبار", ValidIban)).EnsureSuccessStatusCode();

        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/bank-accounts/{c.Teacher.Id}/reject", finance, new { note = "" }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/bank-accounts/{c.Teacher.Id}/reject", finance, new { note = "الحساب لا يخص المدرس" })))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var wallet = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/wallet", c.Teacher.Token)));
        wallet.GetProperty("bankAccount").GetProperty("status").GetString().Should().Be("Rejected");
        wallet.GetProperty("bankAccount").GetProperty("reviewNote").GetString().Should().Contain("لا يخص");
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/wallet/withdraw", c.Teacher.Token))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await NotificationsOfType(c.Teacher.Token, "bank.rejected")).Should().Be(1);
    }

    [Fact]
    public async Task Changing_the_iban_resets_verification_and_alerts_the_teacher_but_resaving_the_same_data_does_not()
    {
        var c = await CompletedBooking();
        var finance = StaffAs(Roles.Finance);
        (await SaveBank(c.Teacher.Token, "نور اختبار", ValidIban)).EnsureSuccessStatusCode();
        await VerifyBank(c.Teacher.Id);

        // نفس البيانات: يبقى موثّقًا بلا تنبيه
        (await SaveBank(c.Teacher.Token, "نور اختبار", ValidIban)).EnsureSuccessStatusCode();
        (await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/wallet", c.Teacher.Token))))
            .GetProperty("bankAccount").GetProperty("status").GetString().Should().Be("Verified");
        (await NotificationsOfType(c.Teacher.Token, "bank.changed")).Should().Be(0);

        // iban جديد: يعود للانتظار ويُرسَل تنبيه أمني، ويتوقف السحب
        var other = MakeIban("80000000608010167520");
        SaudiIbanIsValid(other).Should().BeTrue();
        (await SaveBank(c.Teacher.Token, "نور اختبار", other)).EnsureSuccessStatusCode();
        var wallet = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/wallet", c.Teacher.Token)));
        wallet.GetProperty("bankAccount").GetProperty("status").GetString().Should().Be("Pending");
        wallet.GetProperty("canWithdraw").GetBoolean().Should().BeFalse();
        (await NotificationsOfType(c.Teacher.Token, "bank.changed")).Should().Be(1);
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/wallet/withdraw", c.Teacher.Token))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private static bool SaudiIbanIsValid(string iban) => Nibras.Application.Payments.SaudiIban.TryNormalize(iban, out _);
}
