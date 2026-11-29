using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Nibras.Application.Abstractions;

namespace Nibras.Infrastructure.Notifications;

public sealed record SentNotification(Guid UserId, string Type, string Title, string Body, NotificationChannels Channels = NotificationChannels.None);

/// <summary>
/// تنفيذ تجريبي (Fake) لـ IOutboundNotifier: لا يرسل شيئًا فعليًا ويحتفظ بالرسائل في الذاكرة للاختبارات.
/// لا يُسجَّل نص الإشعار. مزود SMS/بريد/دفع حقيقي يُضاف لاحقًا خلف الواجهة، ويمنع Program.cs
/// التشغيل في Production ما دام هذا التنفيذ هو المسجَّل.
/// </summary>
public sealed class InMemoryOutboundNotifier(ILogger<InMemoryOutboundNotifier> logger) : IOutboundNotifier
{
    private readonly ConcurrentQueue<SentNotification> _sent = new();

    public IReadOnlyCollection<SentNotification> Sent => _sent.ToArray();

    /// <summary>للاختبارات: يحاكي تعطل المزود فيفشل كل إرسال.</summary>
    public volatile bool Fail;

    public Task SendAsync(Guid userId, string type, string title, string body, NotificationChannels channels, CancellationToken ct)
    {
        if (Fail) throw new InvalidOperationException("Simulated provider outage.");
        _sent.Enqueue(new SentNotification(userId, type, title, body, channels));
        logger.LogInformation("Fake outbound notifier: {Type} queued via {Channels} (body not logged).", type, channels);
        return Task.CompletedTask;
    }
}
