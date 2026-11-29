using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Nibras.Application.Abstractions;
using Nibras.Domain.Bookings;
using Nibras.Domain.Disputes;
using Nibras.Domain.Messaging;
using Nibras.Domain.Notifications;
using Nibras.Domain.Reviews;
using Nibras.Domain.Support;
using Nibras.Domain.Teachers;
using Nibras.Infrastructure.Persistence;

namespace Nibras.Infrastructure.Realtime;

/// <summary>
/// يلتقط ما سيُحفظ (إشعار جديد، حجز جديد/معدَّل، رسالة جديدة) ثم يبثّ حدثًا فوريًا <b>بعد نجاح الحفظ فقط</b>،
/// فلا يرى العميل بيانات قديمة عند إعادة الجلب. كل معالج يحفظ عبر SaveChanges، لذا لا حاجة لتعديل المعالجات.
/// أي خلل هنا يُبتلع: التنبيه الفوري تحسين، والحفظ هو الأصل.
/// </summary>
public sealed class RealtimeSaveInterceptor(IRealtimePublisher publisher, IPushSender? push = null) : SaveChangesInterceptor
{
    private sealed record Pending(string Type, Guid? BookingId, Guid[] Users);
    private readonly ConditionalWeakTable<DbContext, StrongBox<bool>> _staff = new();

    private readonly ConditionalWeakTable<DbContext, List<Pending>> _pending = new();
    private readonly ConditionalWeakTable<DbContext, List<Guid>> _messageBookings = new();
    private readonly ConditionalWeakTable<DbContext, List<(Guid UserId, string Title)>> _push = new();

    public override InterceptionResult<int> SavingChanges(DbContextEventData e, InterceptionResult<int> result)
    { Capture(e.Context); return result; }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData e, InterceptionResult<int> result, CancellationToken ct = default)
    { Capture(e.Context); return ValueTask.FromResult(result); }

    public override int SavedChanges(SaveChangesCompletedEventData e, int result)
    { FlushAsync(e.Context, CancellationToken.None).GetAwaiter().GetResult(); return result; }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData e, int result, CancellationToken ct = default)
    { await FlushAsync(e.Context, ct); return result; }

    public override void SaveChangesFailed(DbContextErrorEventData e) => Clear(e.Context);
    public override Task SaveChangesFailedAsync(DbContextErrorEventData e, CancellationToken ct = default) { Clear(e.Context); return Task.CompletedTask; }

    private void Clear(DbContext? ctx)
    {
        if (ctx is null) return;
        _pending.Remove(ctx);
        _messageBookings.Remove(ctx);
        _push.Remove(ctx);
        _staff.Remove(ctx);
    }

    private void Capture(DbContext? ctx)
    {
        if (ctx is null) return;
        try
        {
            var pending = new List<Pending>();
            var messageBookings = new List<Guid>();
            var pushes = new List<(Guid, string)>();
            var staff = false;
            foreach (var entry in ctx.ChangeTracker.Entries())
            {
                var added = entry.State == EntityState.Added;
                var changed = added || entry.State == EntityState.Modified;
                switch (entry.Entity)
                {
                    // جديد أو معدَّل (تعليم كمقروء): تتزامن شارة الإشعارات بين تبويبات المستخدم وأجهزته
                    case InAppNotification n when changed:
                        pending.Add(new Pending(RealtimeEvents.Notification, n.BookingId, [n.UserId]));
                        if (added) pushes.Add((n.UserId, n.Title));   // الدفع للجديد فقط، لا لتعليم «مقروء»
                        break;
                    case Booking b when changed:
                        var users = new List<Guid> { b.StudentId, b.TeacherId };
                        if (b.BeneficiaryId is Guid ben) users.Add(ben);
                        pending.Add(new Pending(RealtimeEvents.Booking, b.Id, users.Distinct().ToArray()));
                        break;
                    case BookingMessage m when added:
                        messageBookings.Add(m.BookingId);
                        break;
                    // طوابير الإدارة
                    case SupportTicket when changed:
                    case Dispute when changed:
                    case TeacherProfile when changed:
                    case ReviewReport when added:
                    case MessageReport when added:
                        staff = true;
                        break;
                }
            }
            if (pending.Count > 0) _pending.AddOrUpdate(ctx, pending);
            if (messageBookings.Count > 0) _messageBookings.AddOrUpdate(ctx, messageBookings);
            if (staff) _staff.AddOrUpdate(ctx, new StrongBox<bool>(true));
            if (pushes.Count > 0) _push.AddOrUpdate(ctx, pushes);
        }
        catch { /* التقاط الأحداث لا يجوز أن يكسر الحفظ */ }
    }

    private async Task FlushAsync(DbContext? ctx, CancellationToken ct)
    {
        if (ctx is null) return;
        try
        {
            var events = new List<Pending>();
            if (_pending.TryGetValue(ctx, out var p)) events.AddRange(p);
            if (_messageBookings.TryGetValue(ctx, out var mb) && ctx is NibrasDbContext db)
            {
                foreach (var id in mb.Distinct())
                {
                    var b = await db.Set<Booking>().AsNoTracking().Where(x => x.Id == id)
                        .Select(x => new { x.StudentId, x.TeacherId }).FirstOrDefaultAsync(ct);
                    if (b is not null) events.Add(new Pending(RealtimeEvents.Message, id, [b.StudentId, b.TeacherId]));
                }
            }
            var pushes = _push.TryGetValue(ctx, out var pp) ? pp.ToArray() : [];
            var staffChanged = _staff.TryGetValue(ctx, out _);
            Clear(ctx);
            if (push is not null && pushes.Length > 0) await push.SendAsync(pushes, ct);
            if (staffChanged) await publisher.PublishToStaffAsync(RealtimeEvents.Admin, ct);
            foreach (var g in events.GroupBy(e => (e.Type, e.BookingId)))
                await publisher.PublishAsync(g.SelectMany(e => e.Users).Distinct().ToArray(), g.Key.Type, g.Key.BookingId, ct);
        }
        catch { Clear(ctx); }
    }
}
