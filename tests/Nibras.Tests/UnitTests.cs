using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Nibras.Application.Abstractions;
using Nibras.Application.Auth;
using Nibras.Application.Common;
using Nibras.Domain.Common;
using Nibras.Domain.Identity;
using Nibras.Infrastructure.Persistence;

namespace Nibras.Tests;

public class MoneyTests
{
    [Fact]
    public void Commission_example_from_spec_section_5()
    {
        // سعر الحصة 120 + انتقال 20 = 140؛ العمولة 15% × 120 = 18؛ المستحق = 120 − 18 + 20 = 122
        var price = new Money(120m);
        var travel = new Money(20m);

        var commission = price.Percentage(0.15m);
        var teacherAmount = price - commission + travel;

        (price + travel).Amount.Should().Be(140m);
        commission.Amount.Should().Be(18m);
        teacherAmount.Amount.Should().Be(122m);
    }

    [Fact]
    public void Rounds_away_from_zero_to_two_decimals()
    {
        new Money(10.005m).Amount.Should().Be(10.01m);
        new Money(new Money(99.99m).Percentage(0.15m).Amount).Amount.Should().Be(15.00m);
    }

    [Fact]
    public void Mixing_currencies_throws()
    {
        var act = () => new Money(1m, "SAR") + new Money(1m, "USD");
        act.Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    public void Percentage_rate_must_be_between_zero_and_one(double rate)
    {
        var act = () => new Money(100m).Percentage((decimal)rate);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }
}

public class IdentifierParserTests
{
    [Theory]
    [InlineData("0501234567", "+966501234567")]
    [InlineData("501234567", "+966501234567")]
    [InlineData("966501234567", "+966501234567")]
    [InlineData("+966501234567", "+966501234567")]
    [InlineData("00966501234567", "+966501234567")]
    [InlineData("+966 50 123 4567", "+966501234567")]
    [InlineData("٠٥٠١٢٣٤٥٦٧", "+966501234567")]
    public void Normalizes_saudi_mobile_formats(string raw, string expected)
    {
        IdentifierParser.TryParse(raw, out var id).Should().BeTrue();
        id.Kind.Should().Be(IdentifierKind.Phone);
        id.Value.Should().Be(expected);
    }

    [Theory]
    [InlineData("0401234567")]     // لا يبدأ بـ 5
    [InlineData("05012345")]       // قصير
    [InlineData("+971501234567")]  // غير سعودي
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("a@b")]            // بريد بلا نطاق صالح
    public void Rejects_invalid_identifiers(string raw) =>
        IdentifierParser.TryParse(raw, out _).Should().BeFalse();

    [Fact]
    public void Lowercases_and_trims_email()
    {
        IdentifierParser.TryParse("  Teacher@Example.COM ", out var id).Should().BeTrue();
        id.Kind.Should().Be(IdentifierKind.Email);
        id.Value.Should().Be("teacher@example.com");
    }
}

internal sealed class CapturingOtpSender : IOtpSender
{
    public List<(string Destination, string Code, OtpPurpose Purpose)> Sent { get; } = [];

    public Task SendAsync(OtpChannel channel, string destination, string code, OtpPurpose purpose, CancellationToken ct)
    {
        Sent.Add((destination, code, purpose));
        return Task.CompletedTask;
    }
}

public sealed class OtpServiceTests : IDisposable
{
    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    private readonly NibrasDbContext _db;
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 21, 12, 0, 0, TimeSpan.Zero));
    private readonly CapturingOtpSender _sender = new();
    private readonly OtpService _otp;
    private readonly AppUser _user = new() { UserName = "+966501234567", PhoneNumber = "+966501234567" };

    public OtpServiceTests()
    {
        _conn.Open();
        _db = new NibrasDbContext(new DbContextOptionsBuilder<NibrasDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();

        _otp = new OtpService(_db, _sender,
            Options.Create(new OtpOptions { HmacKey = new string('k', 32) }), _clock);
    }

    private string LastCode => _sender.Sent[^1].Code;

    [Fact]
    public async Task Sends_are_capped_per_hour_and_resume_after_it_but_support_can_bypass()
    {
        var otp = new OtpService(_db, _sender, Options.Create(new OtpOptions
            { HmacKey = new string('k', 32), ResendCooldownSeconds = 0, MaxSendsPerHour = 3 }), _clock);

        for (var i = 0; i < 6; i++) await otp.IssueAsync(_user, OtpPurpose.ResetPassword, default);
        _sender.Sent.Count.Should().Be(3); // السقف

        await otp.IssueAsync(_user, OtpPurpose.ResetPassword, default, bypassCooldown: true);
        _sender.Sent.Count.Should().Be(4); // إجراء الدعم الصريح

        await otp.IssueAsync(_user, OtpPurpose.VerifyAccount, default);
        _sender.Sent.Count.Should().Be(5); // غرض آخر مستقل

        _clock.Advance(TimeSpan.FromMinutes(61));
        await otp.IssueAsync(_user, OtpPurpose.ResetPassword, default);
        _sender.Sent.Count.Should().Be(6); // بعد مرور الساعة
    }

    [Fact]
    public async Task Code_is_single_use()
    {
        await _otp.IssueAsync(_user, OtpPurpose.VerifyAccount, default);

        (await _otp.VerifyAsync(_user.Id, OtpPurpose.VerifyAccount, LastCode, default)).Should().BeTrue();
        (await _otp.VerifyAsync(_user.Id, OtpPurpose.VerifyAccount, LastCode, default)).Should().BeFalse();
    }

    [Fact]
    public async Task Code_expires_after_five_minutes()
    {
        await _otp.IssueAsync(_user, OtpPurpose.VerifyAccount, default);
        _clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));

        (await _otp.VerifyAsync(_user.Id, OtpPurpose.VerifyAccount, LastCode, default)).Should().BeFalse();
    }

    [Fact]
    public async Task Five_wrong_attempts_lock_the_challenge_even_for_the_correct_code()
    {
        await _otp.IssueAsync(_user, OtpPurpose.VerifyAccount, default);
        var correct = LastCode;
        var wrong = correct == "000000" ? "111111" : "000000";

        for (var i = 0; i < 5; i++)
            (await _otp.VerifyAsync(_user.Id, OtpPurpose.VerifyAccount, wrong, default)).Should().BeFalse();

        (await _otp.VerifyAsync(_user.Id, OtpPurpose.VerifyAccount, correct, default)).Should().BeFalse();
    }

    [Fact]
    public async Task Purpose_is_bound_to_the_code()
    {
        await _otp.IssueAsync(_user, OtpPurpose.VerifyAccount, default);

        (await _otp.VerifyAsync(_user.Id, OtpPurpose.ResetPassword, LastCode, default)).Should().BeFalse();
    }

    [Fact]
    public async Task Resend_within_cooldown_is_ignored()
    {
        await _otp.IssueAsync(_user, OtpPurpose.VerifyAccount, default);
        await _otp.IssueAsync(_user, OtpPurpose.VerifyAccount, default);

        _sender.Sent.Should().HaveCount(1);
    }

    [Fact]
    public async Task New_code_invalidates_the_previous_one()
    {
        await _otp.IssueAsync(_user, OtpPurpose.VerifyAccount, default);
        var first = LastCode;

        _clock.Advance(TimeSpan.FromSeconds(61));
        await _otp.IssueAsync(_user, OtpPurpose.VerifyAccount, default);
        var second = LastCode;

        if (first != second) // احتمال تطابق عشوائي ضئيل جدًا (1 من مليون)
            (await _otp.VerifyAsync(_user.Id, OtpPurpose.VerifyAccount, first, default)).Should().BeFalse();
        (await _otp.VerifyAsync(_user.Id, OtpPurpose.VerifyAccount, second, default)).Should().BeTrue();
    }

    [Fact]
    public async Task Audit_log_is_append_only()
    {
        var log = new AuditLog { Action = "test", EntityType = "X", EntityId = "1", CreatedAtUtc = DateTime.UtcNow };
        _db.AuditLogs.Add(log);
        await _db.SaveChangesAsync();

        log.Action = "tampered";
        var update = async () => await _db.SaveChangesAsync();
        await update.Should().ThrowAsync<InvalidOperationException>();

        _db.ChangeTracker.Clear();
        var attach = _db.AuditLogs.Attach(new AuditLog { Id = log.Id, Action = "x", EntityType = "X", EntityId = "1" });
        attach.State = EntityState.Deleted;
        var delete = async () => await _db.SaveChangesAsync();
        await delete.Should().ThrowAsync<InvalidOperationException>();
    }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
    }
}
