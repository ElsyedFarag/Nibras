using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Notifications;

namespace Nibras.Application.Notifications;

/// <summary>
/// الإشعار الداخلي يُحفظ مع الحدث. وما له قناة خارجية يُحفظ معه صف صندوق صادر (Outbox) في الوحدة نفسها، فلا يضيع بتعطل
/// المزود أو سقوط العملية (FR-NTF-04). <see cref="FlushOutboundAsync"/> يحاول الإرسال فورًا، والمهمة الدورية تعيد المحاولة بتراجع أسي.
/// </summary>
internal sealed class NotificationService(IAppDbContext db, IOutboxProcessor outbox, TimeProvider clock) : INotificationService
{
    private readonly List<OutboundNotification> _pending = [];

    public void Add(Guid userId, string type, string title, string body, Guid? bookingId = null)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        db.InAppNotifications.Add(new InAppNotification
        {
            UserId = userId, Type = type, Title = title, Body = body, BookingId = bookingId, CreatedAtUtc = now
        });

        // بلا قناة خارجية في المصفوفة (مثل انتهاء المهلة) لا صف صندوق
        if ((NotificationCatalog.Get(type).Channels & (NotificationChannels.Email | NotificationChannels.Sms)) == 0) return;

        var row = new OutboundNotification
        {
            UserId = userId, Type = type, Title = title, Body = body, CreatedAtUtc = now,
            NextAttemptAtUtc = now.Add(OutboxRules.FirstRetryDelayAfterCreate) // الإرسال الفوري في Flush؛ وهذا شبكة أمان لو سقطت العملية
        };
        db.OutboundNotifications.Add(row);
        _pending.Add(row);
    }

    public async Task FlushOutboundAsync(CancellationToken ct)
    {
        var batch = _pending.ToList();
        _pending.Clear();
        // صفوف أُسقطت من السياق (DiscardChanges بعد تعارض) لا تُرسَل: لم تُحفظ
        batch = batch.Where(r => db.OutboundNotifications.Local.Contains(r)).ToList();
        if (batch.Count == 0) return;

        await outbox.ProcessAsync(batch, ct);
    }
}

public static class OutboxRules
{
    public const int MaxAttempts = 8;
    public static readonly TimeSpan FirstRetryDelayAfterCreate = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan MaxDelay = TimeSpan.FromHours(1);

    /// <summary>تراجع أسي بعد الفشل رقم n: 1، 2، 4، 8... دقيقة، بسقف ساعة.</summary>
    public static TimeSpan Backoff(int failedAttempts) =>
        TimeSpan.FromMinutes(Math.Min(MaxDelay.TotalMinutes, Math.Pow(2, Math.Max(0, failedAttempts - 1))));
}

public interface IOutboxProcessor
{
    /// <summary>يرسل صفوفًا معيّنة الآن ويحفظ نتيجتها.</summary>
    Task ProcessAsync(IReadOnlyList<OutboundNotification> rows, CancellationToken ct);

    /// <summary>يعالج المستحق من الصندوق (للمهمة الدورية) ويعيد عدد ما أُرسل.</summary>
    Task<int> ProcessDueAsync(CancellationToken ct);
}

/// <summary>
/// المنطق الوحيد لإرسال الصندوق الصادر. التفضيلات تُقرأ لحظة الإرسال (آخر اختيار للمستخدم)،
/// والفشل يزيد المحاولات ويؤجل، وبعد الحد الأقصى يصير Dead للمراجعة. لا يُسجَّل نص الإشعار ولا مرسَله؛ نوع الاستثناء فقط.
/// الدلالة: مرة واحدة على الأقل؛ لو سقطت العملية بعد نجاح المزود وقبل الحفظ قد يتكرر إرسال نادر.
/// </summary>
internal sealed class OutboxProcessor(IAppDbContext db, IOutboundNotifier outbound, TimeProvider clock, ILogger<OutboxProcessor> logger)
    : IOutboxProcessor
{
    private const int BatchSize = 100;

    public async Task<int> ProcessDueAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var due = await db.OutboundNotifications
            .Where(o => o.Status == OutboundStatus.Pending && o.NextAttemptAtUtc <= now)
            .OrderBy(o => o.NextAttemptAtUtc).Take(BatchSize).ToListAsync(ct);
        if (due.Count == 0) return 0;

        await ProcessAsync(due, ct);
        return due.Count(o => o.Status == OutboundStatus.Sent);
    }

    public async Task ProcessAsync(IReadOnlyList<OutboundNotification> rows, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;

        Dictionary<(Guid, NotificationCategory), NotificationPreference> prefs;
        try
        {
            var users = rows.Select(r => r.UserId).Distinct().ToList();
            prefs = (await db.NotificationPreferences.AsNoTracking().Where(p => users.Contains(p.UserId)).ToListAsync(ct))
                .ToDictionary(p => (p.UserId, p.Category));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // لا نخمّن اختيار المستخدم: تبقى الصفوف Pending وتُعاد المحاولة لاحقًا
            logger.LogError(ex, "Notification preferences could not be loaded; outbox rows left pending.");
            return;
        }

        foreach (var row in rows.Where(r => r.Status == OutboundStatus.Pending))
        {
            prefs.TryGetValue((row.UserId, NotificationCatalog.Get(row.Type).Category), out var pref);
            var channels = NotificationCatalog.Resolve(row.Type, pref);
            if ((channels & (NotificationChannels.Email | NotificationChannels.Sms)) == 0)
            {
                row.Status = OutboundStatus.Suppressed; // اختار المستخدم عدم الاستلام خارجيًا
                row.ProcessedAtUtc = now;
                continue;
            }

            row.Attempts++;
            try
            {
                await outbound.SendAsync(row.UserId, row.Type, row.Title, row.Body, channels, ct);
                row.Status = OutboundStatus.Sent;
                row.ProcessedAtUtc = now;
                row.LastError = null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                row.LastError = ex.GetType().Name;
                if (row.Attempts >= OutboxRules.MaxAttempts)
                {
                    row.Status = OutboundStatus.Dead;
                    row.ProcessedAtUtc = now;
                }
                else row.NextAttemptAtUtc = now.Add(OutboxRules.Backoff(row.Attempts));
                logger.LogError(ex, "Outbound notification {Type} failed (attempt {Attempt}).", row.Type, row.Attempts);
            }
        }

        try { await db.SaveChangesAsync(ct); }
        catch (Exception ex) when (ex is DbUpdateException or DbUpdateConcurrencyException)
        {
            db.DiscardChanges();
            logger.LogError(ex, "Outbox state could not be saved.");
        }
    }
}

public sealed record OutboxStatusDto(IReadOnlyDictionary<string, int> ByStatus, int OldestPendingMinutes);

public sealed record GetOutboxStatusQuery : IRequest<OutboxStatusDto>;

internal sealed class GetOutboxStatusHandler(IAppDbContext db, TimeProvider clock) : IRequestHandler<GetOutboxStatusQuery, OutboxStatusDto>
{
    public async Task<OutboxStatusDto> Handle(GetOutboxStatusQuery q, CancellationToken ct)
    {
        var counts = await db.OutboundNotifications.AsNoTracking().GroupBy(o => o.Status).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
        var oldest = await db.OutboundNotifications.AsNoTracking().Where(o => o.Status == OutboundStatus.Pending).MinAsync(o => (DateTime?)o.CreatedAtUtc, ct);
        var age = oldest is DateTime t ? (int)Math.Max(0, (clock.GetUtcNow().UtcDateTime - t).TotalMinutes) : 0;
        return new OutboxStatusDto(Enum.GetValues<OutboundStatus>().ToDictionary(s => s.ToString(), s => counts.FirstOrDefault(c => c.Key == s)?.N ?? 0), age);
    }
}

// ───────────────────────── تفضيلات الإشعار (FR-NTF-03، PUT /me/notification-preferences) ─────────────────────────

public sealed record NotificationPreferenceDto(NotificationCategory Category, bool Email, bool Sms, bool SmsAvailable);

public sealed record NotificationPreferencesDto(IReadOnlyList<NotificationPreferenceDto> Items, string Note);

public sealed record NotificationPreferenceInput(NotificationCategory Category, bool Email, bool Sms);

public sealed record GetNotificationPreferencesQuery : IRequest<NotificationPreferencesDto>;

internal static class NotificationPreferenceViews
{
    public const string Note = "الإشعارات داخل التطبيق دائمًا مفعّلة، والنظامية والأمنية (تنبيهات الحصة المنزلية، النزاعات، قرارات الاعتماد) لا تُعطَّل.";

    // SMS متاح للتذكيرات فقط حاليًا (الملحق ج: «وSMS حسب التفضيل»)
    private static bool SmsAvailable(NotificationCategory c) => c == NotificationCategory.Reminders;

    public static async Task<NotificationPreferencesDto> BuildAsync(IAppDbContext db, Guid userId, CancellationToken ct)
    {
        var saved = await db.NotificationPreferences.AsNoTracking().Where(p => p.UserId == userId).ToDictionaryAsync(p => p.Category, ct);
        var items = NotificationCatalog.Configurable.Select(c => saved.TryGetValue(c, out var p)
            ? new NotificationPreferenceDto(c, p.EmailEnabled, p.SmsEnabled && SmsAvailable(c), SmsAvailable(c))
            : new NotificationPreferenceDto(c, true, false, SmsAvailable(c))).ToList();
        return new NotificationPreferencesDto(items, Note);
    }

    public static bool CanEnableSms(NotificationCategory c) => SmsAvailable(c);
}

internal sealed class GetNotificationPreferencesHandler(IAppDbContext db, ICurrentUser current)
    : IRequestHandler<GetNotificationPreferencesQuery, NotificationPreferencesDto>
{
    public Task<NotificationPreferencesDto> Handle(GetNotificationPreferencesQuery q, CancellationToken ct) =>
        NotificationPreferenceViews.BuildAsync(db, current.UserId ?? throw AppException.Unauthenticated(), ct);
}

public sealed record UpdateNotificationPreferencesCommand(IReadOnlyList<NotificationPreferenceInput> Items) : IRequest<NotificationPreferencesDto>;

public sealed class UpdateNotificationPreferencesValidator : AbstractValidator<UpdateNotificationPreferencesCommand>
{
    public UpdateNotificationPreferencesValidator()
    {
        RuleFor(x => x.Items).NotNull().Must(i => i is { Count: > 0 and <= 10 }).WithMessage("قائمة التفضيلات مطلوبة.");
        RuleForEach(x => x.Items).ChildRules(i =>
        {
            i.RuleFor(p => p.Category).IsInEnum()
                .Must(c => NotificationCatalog.Configurable.Contains(c)).WithMessage("هذه الفئة نظامية ولا تُضبط.");
            i.RuleFor(p => p).Must(p => !p.Sms || NotificationPreferenceViews.CanEnableSms(p.Category))
                .WithMessage("SMS غير متاح لهذه الفئة.").OverridePropertyName("sms");
        });
        RuleFor(x => x.Items).Must(i => i is null || i.Select(p => p.Category).Distinct().Count() == i.Count)
            .WithMessage("فئة مكررة.");
    }
}

internal sealed class UpdateNotificationPreferencesHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<UpdateNotificationPreferencesCommand, NotificationPreferencesDto>
{
    public async Task<NotificationPreferencesDto> Handle(UpdateNotificationPreferencesCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var existing = await db.NotificationPreferences.Where(p => p.UserId == userId).ToDictionaryAsync(p => p.Category, ct);

        foreach (var i in c.Items)
        {
            if (existing.TryGetValue(i.Category, out var p))
            {
                p.EmailEnabled = i.Email; p.SmsEnabled = i.Sms; p.UpdatedAtUtc = now;
            }
            else
            {
                db.NotificationPreferences.Add(new NotificationPreference
                {
                    UserId = userId, Category = i.Category, EmailEnabled = i.Email, SmsEnabled = i.Sms, UpdatedAtUtc = now
                });
            }
        }

        audit.Log("notification.preferences_updated", "User", userId.ToString(), actorId: userId,
            after: c.Items.Select(i => new { Category = i.Category.ToString(), i.Email, i.Sms }).ToList());
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { db.DiscardChanges(); throw AppException.Of(409, ErrorCodes.DuplicateRequest, "تعارض في الحفظ. أعد المحاولة."); }

        return await NotificationPreferenceViews.BuildAsync(db, userId, ct);
    }
}

public sealed record NotificationDto(Guid Id, string Type, string Title, string Body, Guid? BookingId, DateTime CreatedAtUtc, bool IsRead);

public sealed record NotificationListDto(IReadOnlyList<NotificationDto> Items, int Page, int PageSize, int TotalCount, int UnreadCount);

public sealed record ListNotificationsQuery(bool? UnreadOnly, int? Page, int? PageSize) : IRequest<NotificationListDto>;

internal sealed class ListNotificationsHandler(IAppDbContext db, ICurrentUser current)
    : IRequestHandler<ListNotificationsQuery, NotificationListDto>
{
    public async Task<NotificationListDto> Handle(ListNotificationsQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var (page, size) = Paging.Normalize(q.Page, q.PageSize);

        var mine = db.InAppNotifications.AsNoTracking().Where(n => n.UserId == userId);
        var unread = await mine.CountAsync(n => n.ReadAtUtc == null, ct);

        var query = q.UnreadOnly == true ? mine.Where(n => n.ReadAtUtc == null) : mine;
        var total = await query.CountAsync(ct);

        var rows = await query.OrderByDescending(n => n.CreatedAtUtc).ThenByDescending(n => n.Id)
            .Skip((page - 1) * size).Take(size).ToListAsync(ct);

        var items = rows.Select(n => new NotificationDto(
            n.Id, n.Type, n.Title, n.Body, n.BookingId, DateTime.SpecifyKind(n.CreatedAtUtc, DateTimeKind.Utc), n.ReadAtUtc != null)).ToList();
        return new NotificationListDto(items, page, size, total, unread);
    }
}

public sealed record MarkNotificationReadCommand(Guid Id) : IRequest<MessageResponse>;

internal sealed class MarkNotificationReadHandler(IAppDbContext db, ICurrentUser current, TimeProvider clock)
    : IRequestHandler<MarkNotificationReadCommand, MessageResponse>
{
    public async Task<MessageResponse> Handle(MarkNotificationReadCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        // إشعار غيرك = 404 دون كشف وجوده
        var n = await db.InAppNotifications.FirstOrDefaultAsync(x => x.Id == c.Id && x.UserId == userId, ct)
                ?? throw AppException.NotFound();

        if (n.ReadAtUtc is null)
        {
            n.ReadAtUtc = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
        }
        return new MessageResponse("تم.");
    }
}

public sealed record MarkAllNotificationsReadCommand : IRequest<MessageResponse>;

internal sealed class MarkAllNotificationsReadHandler(IAppDbContext db, ICurrentUser current, TimeProvider clock)
    : IRequestHandler<MarkAllNotificationsReadCommand, MessageResponse>
{
    public async Task<MessageResponse> Handle(MarkAllNotificationsReadCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;
        var unread = await db.InAppNotifications.Where(n => n.UserId == userId && n.ReadAtUtc == null).ToListAsync(ct);
        foreach (var n in unread) n.ReadAtUtc = now;
        if (unread.Count > 0) await db.SaveChangesAsync(ct);
        return new MessageResponse("تم.");
    }
}
