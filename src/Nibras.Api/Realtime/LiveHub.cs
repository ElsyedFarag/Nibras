using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;

namespace Nibras.Api.Realtime;

/// <summary>
/// قناة الأحداث الفورية. الاتصال يتطلب رمز JWT صالحًا، وكل مستخدم ينضم تلقائيًا إلى مجموعته فقط (لا يطلب الانضمام لشيء)،
/// فلا يستقبل أحداث غيره. الخادم يبث فقط؛ لا توجد دوال يستدعيها العميل.
/// </summary>
[Authorize]
public sealed class LiveHub(IOptions<Nibras.Application.Common.StaffSecurityOptions> staffSecurity) : Hub
{
    public static string Group(Guid userId) => "u:" + userId.ToString("N");
    public const string StaffGroup = "staff";

    public override async Task OnConnectedAsync()
    {
        if (Guid.TryParse(Context.User?.FindFirst("sub")?.Value, out var id))
            await Groups.AddToGroupAsync(Context.ConnectionId, Group(id));
        // موظفو الإدارة: دور إداري (أو صلاحية دقيقة) مع إثبات المصادقة الثنائية في الرمز، كما في سياسات الصلاحيات
        var u = Context.User;
        var isStaff = u is not null
            && staffSecurity.Value.Accepts(u)
            && (Nibras.Domain.Identity.Roles.Staff.Any(u.IsInRole) || u.HasClaim(c => c.Type == Nibras.Domain.Identity.Permissions.ClaimType));
        if (isStaff) await Groups.AddToGroupAsync(Context.ConnectionId, StaffGroup);
        await base.OnConnectedAsync();
    }
}

public sealed class SignalRRealtimePublisher(IHubContext<LiveHub> hub, ILogger<SignalRRealtimePublisher> log) : IRealtimePublisher
{
    public async Task PublishAsync(IReadOnlyCollection<Guid> userIds, string type, Guid? bookingId, CancellationToken ct = default)
    {
        if (userIds.Count == 0) return;
        try
        {
            await hub.Clients.Groups(userIds.Select(LiveHub.Group).ToList()).SendAsync("live", new { type, bookingId }, ct);
        }
        catch (Exception ex)
        {
            log.LogDebug(ex, "Realtime publish failed for {Type}", type);
        }
    }

    public async Task PublishToStaffAsync(string type, CancellationToken ct = default)
    {
        try { await hub.Clients.Group(LiveHub.StaffGroup).SendAsync("live", new { type, bookingId = (Guid?)null }, ct); }
        catch (Exception ex) { log.LogDebug(ex, "Realtime staff publish failed for {Type}", type); }
    }
}
