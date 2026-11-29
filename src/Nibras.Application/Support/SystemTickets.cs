using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Domain.Support;

namespace Nibras.Application.Support;

/// <summary>تذاكر يُنشئها النظام نيابةً عن المستخدم (بلا حد التذاكر المفتوحة). تتجنب التكرار بالموضوع ما دامت مفتوحة أو حديثة.</summary>
internal static class SystemTickets
{
    public static async Task<SupportTicket> OpenOnceAsync(
        IAppDbContext db, Guid userId, Guid? bookingId, TicketCategory category, TicketPriority priority,
        string subject, string description, DateTime now, TimeSpan dedupeWindow, CancellationToken ct)
    {
        var since = now - dedupeWindow;
        var existing = await db.SupportTickets.FirstOrDefaultAsync(t => t.CreatedBy == userId && t.Subject == subject &&
            (t.CreatedAtUtc >= since || (t.Status != TicketStatus.Resolved && t.Status != TicketStatus.Closed)), ct);
        if (existing is not null) return existing;

        var ticket = new SupportTicket
        {
            CreatedBy = userId, BookingId = bookingId, Category = category, Priority = priority,
            Subject = subject, Description = description, CreatedAtUtc = now, UpdatedAtUtc = now
        };
        for (var attempt = 0; ; attempt++)
        {
            ticket.Reference = SupportRules.NewReference();
            if (!await db.SupportTickets.AnyAsync(t => t.Reference == ticket.Reference, ct)) break;
            if (attempt >= 5) throw new InvalidOperationException("Could not allocate a unique ticket reference.");
        }
        db.SupportTickets.Add(ticket);
        return ticket;
    }
}
