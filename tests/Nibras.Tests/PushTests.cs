using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Notifications;
using Nibras.Domain.Notifications;
using Nibras.Infrastructure.Persistence;
using Nibras.Infrastructure.Realtime;

namespace Nibras.Tests;

public class PushTests : IDisposable
{
    private sealed class Pub : IRealtimePublisher
    {
        public Task PublishToStaffAsync(string type, CancellationToken ct = default) => Task.CompletedTask;
        public Task PublishAsync(IReadOnlyCollection<Guid> userIds, string type, Guid? bookingId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class CapturePush : IPushSender
    {
        public List<(Guid UserId, string Title)> Sent { get; } = [];
        public Task SendAsync(IReadOnlyCollection<(Guid UserId, string Title)> items, CancellationToken ct = default) { Sent.AddRange(items); return Task.CompletedTask; }
    }

    private sealed class Me(Guid id) : ICurrentUser
    {
        public Guid? UserId => id;
        public Guid? SessionFamilyId => null;
        public string? IpAddress => null;
        public string? UserAgent => null;
        public string? CorrelationId => null;
    }

    private static readonly string Key = new('A', 87);          // طول مفتاح عام P-256 بـ base64url تقريبًا
    private static readonly string P256 = new('B', 87);
    private static readonly string AuthKey = new('C', 22);
    private const string Fcm = "https://fcm.googleapis.com/fcm/send/abc123";

    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    private readonly CapturePush _push = new();
    private readonly NibrasDbContext _db;

    public PushTests()
    {
        _conn.Open();
        _db = new NibrasDbContext(new DbContextOptionsBuilder<NibrasDbContext>()
            .UseSqlite(_conn).AddInterceptors(new RealtimeSaveInterceptor(new Pub(), _push)).Options);
        _db.Database.EnsureCreated();
    }

    public void Dispose() { _db.Dispose(); _conn.Dispose(); }

    private static IOptions<PushOptions> Opts(bool configured) =>
        Options.Create(configured ? new PushOptions { PublicKey = Key, PrivateKey = new string('D', 43) } : new PushOptions());

    private SubscribePushHandler Subscriber(Guid user, bool configured = true) =>
        new(_db, new Me(user), Opts(configured), TimeProvider.System);

    [Theory]
    [InlineData("https://fcm.googleapis.com/fcm/send/x", true)]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/x", true)]
    [InlineData("https://web.push.apple.com/x", true)]
    [InlineData("https://wns2-par02p.notify.windows.com/w/?token=x", true)]
    [InlineData("http://fcm.googleapis.com/x", false)]                 // غير مشفّر
    [InlineData("https://evil.example.com/x", false)]                  // ليس خدمة دفع معروفة (SSRF)
    [InlineData("https://fcm.googleapis.com.evil.com/x", false)]       // خدعة النطاق
    [InlineData("https://127.0.0.1/x", false)]
    [InlineData("https://fcm.googleapis.com:8443/x", false)]           // منفذ غير افتراضي
    [InlineData("", false)]
    public void Only_known_push_services_are_allowed(string endpoint, bool expected) =>
        PushEndpoints.IsAllowed(endpoint).Should().Be(expected);

    [Fact]
    public void Validator_rejects_a_foreign_endpoint_and_bad_keys()
    {
        var v = new SubscribePushValidator();
        v.Validate(new SubscribePushCommand(Fcm, P256, AuthKey)).IsValid.Should().BeTrue();
        v.Validate(new SubscribePushCommand("https://evil.example.com/x", P256, AuthKey)).IsValid.Should().BeFalse();
        v.Validate(new SubscribePushCommand(Fcm, "short", AuthKey)).IsValid.Should().BeFalse();
        v.Validate(new SubscribePushCommand(Fcm, P256, "<script>")).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task Subscribing_is_refused_while_push_is_not_configured()
    {
        var act = () => Subscriber(Guid.NewGuid(), configured: false).Handle(new SubscribePushCommand(Fcm, P256, AuthKey), default);
        (await act.Should().ThrowAsync<Nibras.Application.Common.AppException>()).Which.StatusCode.Should().Be(409);
    }

    [Fact]
    public async Task Subscribe_is_idempotent_and_moves_the_device_to_the_latest_user()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        await Subscriber(a).Handle(new SubscribePushCommand(Fcm, P256, AuthKey), default);
        await Subscriber(a).Handle(new SubscribePushCommand(Fcm, P256, AuthKey), default);
        (await _db.PushDevices.CountAsync()).Should().Be(1);

        await Subscriber(b).Handle(new SubscribePushCommand(Fcm, P256, AuthKey), default);   // الجهاز نفسه بحساب آخر
        (await _db.PushDevices.SingleAsync()).UserId.Should().Be(b);
    }

    [Fact]
    public async Task A_user_keeps_at_most_ten_devices()
    {
        var u = Guid.NewGuid();
        for (var i = 0; i < 12; i++)
            await Subscriber(u).Handle(new SubscribePushCommand($"https://fcm.googleapis.com/fcm/send/{i}", P256, AuthKey), default);
        (await _db.PushDevices.CountAsync(d => d.UserId == u)).Should().Be(PushEndpoints.MaxDevicesPerUser);
    }

    [Fact]
    public async Task Unsubscribe_only_removes_the_callers_own_device()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        await Subscriber(a).Handle(new SubscribePushCommand(Fcm, P256, AuthKey), default);

        await new UnsubscribePushHandler(_db, new Me(b)).Handle(new UnsubscribePushCommand(Fcm), default);
        (await _db.PushDevices.CountAsync()).Should().Be(1);                                  // غير صاحبه: لا أثر

        await new UnsubscribePushHandler(_db, new Me(a)).Handle(new UnsubscribePushCommand(Fcm), default);
        (await _db.PushDevices.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task New_notification_triggers_a_push_but_marking_it_read_does_not()
    {
        var user = Guid.NewGuid();
        var n = new InAppNotification { UserId = user, Type = "booking.accepted", Title = "تم قبول حجزك", Body = "تفاصيل", CreatedAtUtc = DateTime.UtcNow };
        _db.InAppNotifications.Add(n);
        _push.Sent.Should().BeEmpty("لا إرسال قبل نجاح الحفظ");
        await _db.SaveChangesAsync();
        _push.Sent.Should().ContainSingle().Which.Should().Be((user, "تم قبول حجزك"));

        n.ReadAtUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        _push.Sent.Should().HaveCount(1, "تعليم مقروء لا يرسل تنبيهًا");
    }

    [Fact]
    public async Task Config_hides_the_key_when_not_configured()
    {
        var off = await new GetPushConfigHandler(Opts(false)).Handle(new GetPushConfigQuery(), default);
        off.Enabled.Should().BeFalse(); off.PublicKey.Should().BeNull();
        var on = await new GetPushConfigHandler(Opts(true)).Handle(new GetPushConfigQuery(), default);
        on.Enabled.Should().BeTrue(); on.PublicKey.Should().Be(Key);
    }
}
