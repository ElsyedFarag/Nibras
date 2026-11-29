using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Infrastructure.Persistence;
using WebPush;

namespace Nibras.Infrastructure.Push;

/// <summary>
/// إرسال Web Push بتشفير VAPID. يعمل في الخلفية (Task) بنطاق DI خاص به، ولا يظهر في الحمولة إلا عنوان الإشعار
/// ونص عام ثابت، فلا يصل محتوى حساس إلى خدمة الدفع التابعة للمتصفح. الاشتراك الميت (404/410) يُحذف.
/// </summary>
public sealed class WebPushSender(IServiceScopeFactory scopes, IOptions<PushOptions> options, ILogger<WebPushSender> log) : IPushSender
{
    private readonly WebPushClient _client = new();

    public Task SendAsync(IReadOnlyCollection<(Guid UserId, string Title)> items, CancellationToken ct = default)
    {
        if (items.Count == 0) return Task.CompletedTask;
        var copy = items.ToArray();
        _ = Task.Run(() => DeliverAsync(copy));
        return Task.CompletedTask;
    }

    private async Task DeliverAsync((Guid UserId, string Title)[] items)
    {
        try
        {
            var o = options.Value;
            var vapid = new VapidDetails(o.Subject, o.PublicKey, o.PrivateKey);
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
            var ids = items.Select(i => i.UserId).Distinct().ToArray();
            var devices = await db.PushDevices.Where(d => ids.Contains(d.UserId)).ToListAsync();
            var dead = new List<Nibras.Domain.Notifications.PushDevice>();

            foreach (var d in devices)
            {
                var title = items.First(i => i.UserId == d.UserId).Title;
                var payload = JsonSerializer.Serialize(new { title, body = "افتح نبراس لعرض التفاصيل.", url = "/notifications" });
                try
                {
                    await _client.SendNotificationAsync(new PushSubscription(d.Endpoint, d.P256dh, d.Auth), payload, vapid);
                }
                catch (WebPushException ex) when (ex.StatusCode is System.Net.HttpStatusCode.Gone or System.Net.HttpStatusCode.NotFound)
                {
                    dead.Add(d);
                }
                catch (Exception ex)
                {
                    log.LogWarning("Web push failed: {Type}", ex.GetType().Name); // بلا النقطة ولا المفاتيح
                }
            }

            if (dead.Count > 0)
            {
                db.PushDevices.RemoveRange(dead);
                await db.SaveChangesAsync();
            }
        }
        catch (Exception ex)
        {
            log.LogWarning("Web push delivery aborted: {Type}", ex.GetType().Name);
        }
    }
}
