using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Bookings;
using Nibras.Application.Common;

namespace Nibras.Application.Admin;

public sealed record AuditLogDto(
    Guid Id, DateTime CreatedAtUtc, Guid? ActorId, string Action, string EntityType, string EntityId,
    JsonElement? Before, JsonElement? After, string? CorrelationId);

public sealed record SearchAuditLogsQuery(
    Guid? ActorId, string? EntityType, string? EntityId, string? Action, DateOnly? From, DateOnly? To, int? Page, int? PageSize)
    : IRequest<PagedResult<AuditLogDto>>;

/// <summary>بحث سجل التدقيق (FR-ADM-07). الأحدث أولًا؛ القيم قبل/بعد تُقنَّع عند العرض؛ والاطلاع نفسه يُسجَّل.</summary>
internal sealed class SearchAuditLogsHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit)
    : IRequestHandler<SearchAuditLogsQuery, PagedResult<AuditLogDto>>
{
    public async Task<PagedResult<AuditLogDto>> Handle(SearchAuditLogsQuery q, CancellationToken ct)
    {
        if (q.From is DateOnly f && q.To is DateOnly t && t < f) throw AppException.Validation("to", "نهاية الفترة يجب ألا تسبق بدايتها.");
        var (page, size) = Paging.Normalize(q.Page, q.PageSize);

        var query = db.AuditLogs.AsNoTracking().AsQueryable();
        if (q.ActorId is Guid actor) query = query.Where(a => a.ActorId == actor);
        if (!string.IsNullOrWhiteSpace(q.EntityType)) { var et = q.EntityType.Trim(); query = query.Where(a => a.EntityType == et); }
        if (!string.IsNullOrWhiteSpace(q.EntityId)) { var ei = q.EntityId.Trim(); query = query.Where(a => a.EntityId == ei); }
        if (!string.IsNullOrWhiteSpace(q.Action)) { var ac = q.Action.Trim(); query = query.Where(a => a.Action.StartsWith(ac)); }
        if (q.From is DateOnly from) { var lo = Riyadh.ToUtc(from, TimeOnly.MinValue); query = query.Where(a => a.CreatedAtUtc >= lo); }
        if (q.To is DateOnly to) { var hi = Riyadh.ToUtc(to.AddDays(1), TimeOnly.MinValue); query = query.Where(a => a.CreatedAtUtc < hi); }

        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(a => a.CreatedAtUtc).ThenBy(a => a.Id).Skip((page - 1) * size).Take(size).ToListAsync(ct);

        var items = rows.Select(a => new AuditLogDto(a.Id, DateTime.SpecifyKind(a.CreatedAtUtc, DateTimeKind.Utc), a.ActorId, a.Action,
            a.EntityType, a.EntityId, Parse(a.Before), Parse(a.After), a.CorrelationId)).ToList();

        // نسجّل الاطلاع بالمرشحات فقط (لا بالنتائج)
        audit.Log("audit.searched", "AuditLog", "search", actorId: current.UserId,
            after: new { q.ActorId, q.EntityType, q.EntityId, q.Action, q.From, q.To, page, size, total });
        await db.SaveChangesAsync(ct);

        return new PagedResult<AuditLogDto>(items, page, size, total);
    }

    private static JsonElement? Parse(string? json)
    {
        var red = AuditRedactor.Redact(json);
        return red is null ? null : JsonSerializer.Deserialize<JsonElement>(red);
    }
}
