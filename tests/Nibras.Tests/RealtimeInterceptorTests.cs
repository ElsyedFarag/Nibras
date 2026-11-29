using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Domain.Notifications;
using Nibras.Infrastructure.Persistence;
using Nibras.Infrastructure.Realtime;

namespace Nibras.Tests;

public class RealtimeInterceptorTests : IDisposable
{
    private sealed class Capture : IRealtimePublisher
    {
        public List<(Guid[] Users, string Type, Guid? BookingId)> Sent { get; } = [];
        public int StaffEvents { get; private set; }
        public Task PublishToStaffAsync(string type, CancellationToken ct = default) { StaffEvents++; return Task.CompletedTask; }
        public Task PublishAsync(IReadOnlyCollection<Guid> userIds, string type, Guid? bookingId, CancellationToken ct = default)
        { Sent.Add((userIds.ToArray(), type, bookingId)); return Task.CompletedTask; }
    }

    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    private readonly Capture _capture = new();
    private readonly NibrasDbContext _db;

    public RealtimeInterceptorTests()
    {
        _conn.Open();
        _db = new NibrasDbContext(new DbContextOptionsBuilder<NibrasDbContext>()
            .UseSqlite(_conn).AddInterceptors(new RealtimeSaveInterceptor(_capture)).Options);
        _db.Database.EnsureCreated();
    }

    public void Dispose() { _db.Dispose(); _conn.Dispose(); }

    [Fact]
    public async Task New_notification_is_published_to_its_user_after_save()
    {
        var user = Guid.NewGuid();
        var booking = Guid.NewGuid();
        _db.InAppNotifications.Add(new InAppNotification { UserId = user, Type = "booking.accepted", Title = "t", Body = "b", BookingId = booking, CreatedAtUtc = DateTime.UtcNow });
        _capture.Sent.Should().BeEmpty("nothing is published before the save");

        await _db.SaveChangesAsync();

        _capture.Sent.Should().ContainSingle();
        _capture.Sent[0].Type.Should().Be(RealtimeEvents.Notification);
        _capture.Sent[0].Users.Should().Equal(user);
        _capture.Sent[0].BookingId.Should().Be(booking);
    }

    [Fact]
    public async Task Save_without_relevant_entities_publishes_nothing()
    {
        await _db.SaveChangesAsync();
        _capture.Sent.Should().BeEmpty();
        _capture.StaffEvents.Should().Be(0);
    }

    [Fact]
    public async Task Marking_a_notification_read_also_notifies_its_owner()
    {
        var user = Guid.NewGuid();
        var n = new InAppNotification { UserId = user, Type = "x", Title = "t", Body = "b", CreatedAtUtc = DateTime.UtcNow };
        _db.InAppNotifications.Add(n);
        await _db.SaveChangesAsync();
        _capture.Sent.Clear();

        n.ReadAtUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        _capture.Sent.Should().ContainSingle(e => e.Type == RealtimeEvents.Notification && e.Users.SequenceEqual(new[] { user }));
    }

    [Fact]
    public async Task Admin_queue_changes_notify_staff_once()
    {
        _db.SupportTickets.Add(new Nibras.Domain.Support.SupportTicket { Reference = "NB-TEST01", CreatedBy = Guid.NewGuid(), Subject = "s", Description = "d", Category = Nibras.Domain.Support.TicketCategory.Other, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow });
        await _db.SaveChangesAsync();
        _capture.StaffEvents.Should().Be(1);
    }

    [Fact]
    public async Task Publisher_failure_never_breaks_the_save()
    {
        var failing = new NibrasDbContext(new DbContextOptionsBuilder<NibrasDbContext>()
            .UseSqlite(_conn).AddInterceptors(new RealtimeSaveInterceptor(new Throwing())).Options);
        failing.InAppNotifications.Add(new InAppNotification { UserId = Guid.NewGuid(), Type = "x", Title = "t", Body = "b", CreatedAtUtc = DateTime.UtcNow });

        var act = () => failing.SaveChangesAsync();

        await act.Should().NotThrowAsync();
        (await failing.InAppNotifications.CountAsync()).Should().Be(1);
    }

    private sealed class Throwing : IRealtimePublisher
    {
        public Task PublishAsync(IReadOnlyCollection<Guid> userIds, string type, Guid? bookingId, CancellationToken ct = default) =>
            throw new InvalidOperationException("boom");
    }
}
