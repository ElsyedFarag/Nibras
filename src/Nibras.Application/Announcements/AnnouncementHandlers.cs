using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Announcements;

namespace Nibras.Application.Announcements;

/// <summary>ما يراه الزائر: لا حقول إدارية. الجمهور يُرسَل ليُصفّيه العميل بحسب دور المستخدم (الإعلان عام لا سرّي).</summary>
public sealed record PublicAnnouncementDto(
    Guid Id, string Title, string Body, AnnouncementLevel Level, AnnouncementAudience Audience,
    string? LinkUrl, string? LinkLabel, bool Dismissible, DateTime UpdatedAtUtc);

public sealed record AnnouncementDto(
    Guid Id, string Title, string Body, AnnouncementLevel Level, AnnouncementAudience Audience,
    string? LinkUrl, string? LinkLabel, DateTime StartsAtUtc, DateTime? EndsAtUtc, bool IsActive, bool Dismissible,
    int Priority, bool IsLive, DateTime UpdatedAtUtc);

internal static class AnnouncementMap
{
    public static AnnouncementDto ToDto(Announcement a, DateTime now) => new(
        a.Id, a.Title, a.Body, a.Level, a.Audience, a.LinkUrl, a.LinkLabel, a.StartsAtUtc, a.EndsAtUtc,
        a.IsActive, a.Dismissible, a.Priority, a.IsLive(now), a.UpdatedAtUtc);
}

// ───────────── عرض عام ─────────────

public sealed record ActiveAnnouncementsQuery : IRequest<IReadOnlyList<PublicAnnouncementDto>>;

internal sealed class ActiveAnnouncementsHandler(IAppDbContext db, TimeProvider clock)
    : IRequestHandler<ActiveAnnouncementsQuery, IReadOnlyList<PublicAnnouncementDto>>
{
    public async Task<IReadOnlyList<PublicAnnouncementDto>> Handle(ActiveAnnouncementsQuery q, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var rows = await db.Announcements.AsNoTracking()
            .Where(a => a.IsActive && a.StartsAtUtc <= now && (a.EndsAtUtc == null || a.EndsAtUtc > now))
            .OrderByDescending(a => a.Priority).ThenByDescending(a => a.StartsAtUtc)
            .Take(10).ToListAsync(ct);
        return rows.Select(a => new PublicAnnouncementDto(a.Id, a.Title, a.Body, a.Level, a.Audience, a.LinkUrl, a.LinkLabel, a.Dismissible, a.UpdatedAtUtc)).ToList();
    }
}

// ───────────── إدارة ─────────────

public sealed record ListAnnouncementsQuery : IRequest<IReadOnlyList<AnnouncementDto>>;

internal sealed class ListAnnouncementsHandler(IAppDbContext db, TimeProvider clock)
    : IRequestHandler<ListAnnouncementsQuery, IReadOnlyList<AnnouncementDto>>
{
    public async Task<IReadOnlyList<AnnouncementDto>> Handle(ListAnnouncementsQuery q, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var rows = await db.Announcements.AsNoTracking().OrderByDescending(a => a.CreatedAtUtc).Take(100).ToListAsync(ct);
        return rows.Select(a => AnnouncementMap.ToDto(a, now)).ToList();
    }
}

public sealed record UpsertAnnouncementCommand(
    Guid? Id, string Title, string Body, AnnouncementLevel Level, AnnouncementAudience Audience, string? LinkUrl, string? LinkLabel,
    DateTime StartsAtUtc, DateTime? EndsAtUtc, bool IsActive, bool Dismissible, int Priority) : IRequest<AnnouncementDto>;

public sealed class UpsertAnnouncementValidator : AbstractValidator<UpsertAnnouncementCommand>
{
    /// <summary>مسار داخلي (يبدأ بـ / وليس //) أو https فقط: لا javascript: ولا data:.</summary>
    public static bool SafeLink(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return true;
        var u = url.Trim();
        if (u.StartsWith('/')) return !u.StartsWith("//", StringComparison.Ordinal) && !u.Contains('\\');
        return Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
    }

    public UpsertAnnouncementValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(80).WithMessage("العنوان مطلوب وبحد أقصى 80 حرفًا.");
        RuleFor(x => x.Body).NotEmpty().MaximumLength(300).WithMessage("النص مطلوب وبحد أقصى 300 حرف.");
        RuleFor(x => x.Level).IsInEnum();
        RuleFor(x => x.Audience).IsInEnum().WithMessage("اختر الجمهور.");
        RuleFor(x => x.LinkUrl).MaximumLength(300).Must(SafeLink).WithMessage("الرابط مسار داخلي يبدأ بـ / أو عنوان https.");
        RuleFor(x => x.LinkLabel).MaximumLength(40);
        RuleFor(x => x.LinkLabel).NotEmpty().When(x => !string.IsNullOrWhiteSpace(x.LinkUrl)).WithMessage("اكتب نص زر الرابط.");
        RuleFor(x => x.EndsAtUtc).GreaterThan(x => x.StartsAtUtc).When(x => x.EndsAtUtc is not null).WithMessage("نهاية العرض يجب أن تتأخر عن بدايته.");
        RuleFor(x => x.Priority).InclusiveBetween(0, 100);
    }
}

internal sealed class UpsertAnnouncementHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<UpsertAnnouncementCommand, AnnouncementDto>
{
    public async Task<AnnouncementDto> Handle(UpsertAnnouncementCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var now = clock.GetUtcNow().UtcDateTime;

        Announcement a;
        if (c.Id is Guid id) a = await db.Announcements.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw AppException.NotFound();
        else { a = new Announcement { CreatedBy = userId, CreatedAtUtc = now }; db.Announcements.Add(a); }

        a.Title = c.Title.Trim();
        a.Body = c.Body.Trim();
        a.Level = c.Level;
        a.Audience = c.Audience;
        a.LinkUrl = string.IsNullOrWhiteSpace(c.LinkUrl) ? null : c.LinkUrl.Trim();
        a.LinkLabel = a.LinkUrl is null ? null : c.LinkLabel?.Trim();
        a.StartsAtUtc = c.StartsAtUtc;
        a.EndsAtUtc = c.EndsAtUtc;
        a.IsActive = c.IsActive;
        a.Dismissible = c.Dismissible;
        a.Priority = c.Priority;
        a.UpdatedAtUtc = now;

        audit.Log(c.Id is null ? "announcement.created" : "announcement.updated", nameof(Announcement), a.Id.ToString(),
            after: new { a.Title, a.Level, a.Audience, a.IsActive, a.StartsAtUtc, a.EndsAtUtc });
        await db.SaveChangesAsync(ct);
        return AnnouncementMap.ToDto(a, now);
    }
}

public sealed record DeleteAnnouncementCommand(Guid Id) : IRequest;

internal sealed class DeleteAnnouncementHandler(IAppDbContext db, IAuditLogger audit) : IRequestHandler<DeleteAnnouncementCommand>
{
    public async Task Handle(DeleteAnnouncementCommand c, CancellationToken ct)
    {
        var a = await db.Announcements.FirstOrDefaultAsync(x => x.Id == c.Id, ct) ?? throw AppException.NotFound();
        db.Announcements.Remove(a);
        audit.Log("announcement.deleted", nameof(Announcement), a.Id.ToString(), after: new { a.Title });
        await db.SaveChangesAsync(ct);
    }
}
