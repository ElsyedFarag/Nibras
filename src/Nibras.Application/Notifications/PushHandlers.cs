using System.Text.RegularExpressions;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Notifications;

namespace Nibras.Application.Notifications;

/// <summary>خدمات الدفع المعروفة للمتصفحات فقط: النقطة يزوّدها العميل ويطلبها الخادم، فنمنع إرسال الطلبات لأي عنوان آخر (SSRF).</summary>
public static class PushEndpoints
{
    public const int MaxLength = 450;
    public const int MaxDevicesPerUser = 10;

    public static bool IsAllowed(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint) || endpoint.Length > MaxLength) return false;
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || !u.IsDefaultPort) return false;
        var h = u.Host.ToLowerInvariant();
        return h is "fcm.googleapis.com" or "updates.push.services.mozilla.com" or "web.push.apple.com"
            || h.EndsWith(".push.services.mozilla.com") || h.EndsWith(".push.apple.com") || h.EndsWith(".notify.windows.com");
    }
}

public sealed record PushConfigDto(bool Enabled, string? PublicKey);
public sealed record GetPushConfigQuery : IRequest<PushConfigDto>;

internal sealed class GetPushConfigHandler(IOptions<PushOptions> options) : IRequestHandler<GetPushConfigQuery, PushConfigDto>
{
    public Task<PushConfigDto> Handle(GetPushConfigQuery q, CancellationToken ct) =>
        Task.FromResult(options.Value.IsConfigured ? new PushConfigDto(true, options.Value.PublicKey) : new PushConfigDto(false, null));
}

public sealed record SubscribePushCommand(string Endpoint, string P256dh, string Auth) : IRequest<MessageResponse>;

public sealed class SubscribePushValidator : AbstractValidator<SubscribePushCommand>
{
    private static readonly Regex B64Url = new("^[A-Za-z0-9_\\-=+/]+$", RegexOptions.Compiled);

    public SubscribePushValidator()
    {
        RuleFor(x => x.Endpoint).Must(PushEndpoints.IsAllowed).WithMessage("خدمة التنبيهات في هذا المتصفح غير مدعومة.");
        RuleFor(x => x.P256dh).NotEmpty().Length(60, 128).Matches(B64Url);
        RuleFor(x => x.Auth).NotEmpty().Length(16, 64).Matches(B64Url);
    }
}

internal sealed class SubscribePushHandler(IAppDbContext db, ICurrentUser current, IOptions<PushOptions> options, TimeProvider clock)
    : IRequestHandler<SubscribePushCommand, MessageResponse>
{
    public async Task<MessageResponse> Handle(SubscribePushCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        if (!options.Value.IsConfigured)
            throw AppException.Of(409, "PUSH_DISABLED", "التنبيهات على الجهاز غير مفعّلة حاليًا.");

        // الجهاز نفسه قد يُستعمل بحساب آخر: ننقل الاشتراك للمستخدم الحالي بدل تكرار النقطة
        var device = await db.PushDevices.FirstOrDefaultAsync(d => d.Endpoint == c.Endpoint, ct);
        if (device is null)
        {
            db.PushDevices.Add(new PushDevice
            {
                UserId = userId, Endpoint = c.Endpoint, P256dh = c.P256dh, Auth = c.Auth, CreatedAtUtc = clock.GetUtcNow().UtcDateTime
            });
        }
        else
        {
            device.UserId = userId; device.P256dh = c.P256dh; device.Auth = c.Auth;
        }
        await db.SaveChangesAsync(ct);

        // سقف الأجهزة: الأقدم يُحذف
        var extra = await db.PushDevices.Where(d => d.UserId == userId).OrderByDescending(d => d.CreatedAtUtc)
            .Skip(PushEndpoints.MaxDevicesPerUser).ToListAsync(ct);
        if (extra.Count > 0) { db.PushDevices.RemoveRange(extra); await db.SaveChangesAsync(ct); }

        return new MessageResponse("تم تفعيل التنبيهات على هذا الجهاز.");
    }
}

public sealed record UnsubscribePushCommand(string Endpoint) : IRequest<MessageResponse>;

internal sealed class UnsubscribePushHandler(IAppDbContext db, ICurrentUser current) : IRequestHandler<UnsubscribePushCommand, MessageResponse>
{
    public async Task<MessageResponse> Handle(UnsubscribePushCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var mine = await db.PushDevices.Where(d => d.Endpoint == c.Endpoint && d.UserId == userId).ToListAsync(ct);
        if (mine.Count > 0) { db.PushDevices.RemoveRange(mine); await db.SaveChangesAsync(ct); }
        return new MessageResponse("تم إيقاف التنبيهات على هذا الجهاز.");
    }
}
