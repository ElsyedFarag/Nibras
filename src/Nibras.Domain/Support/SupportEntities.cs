using Nibras.Domain.Common;

namespace Nibras.Domain.Support;

public enum TicketCategory { Booking = 1, Payment = 2, Teacher = 3, Safety = 4, Technical = 5, Account = 6, Other = 7 }

public enum TicketPriority { Low = 1, Normal = 2, High = 3, Urgent = 4 }

public enum TicketStatus { Open = 1, InProgress = 2, WaitingUser = 3, Resolved = 4, Closed = 5 }

public static class TicketStateMachine
{
    private static readonly Dictionary<TicketStatus, TicketStatus[]> Allowed = new()
    {
        [TicketStatus.Open] = [TicketStatus.InProgress, TicketStatus.WaitingUser, TicketStatus.Resolved, TicketStatus.Closed],
        [TicketStatus.InProgress] = [TicketStatus.WaitingUser, TicketStatus.Resolved, TicketStatus.Closed],
        [TicketStatus.WaitingUser] = [TicketStatus.InProgress, TicketStatus.Resolved, TicketStatus.Closed],
        [TicketStatus.Resolved] = [TicketStatus.InProgress, TicketStatus.Closed],
        [TicketStatus.Closed] = []
    };

    public static bool IsAllowed(TicketStatus from, TicketStatus to) => Allowed.TryGetValue(from, out var t) && t.Contains(to);
}

/// <summary>شكوى أو بلاغ (FR-SUP-01): مرجع فريد وفئة وأولوية ومسؤول وحالة وتاريخ تحديث، مرتبطة اختياريًا بحجز (FR-SUP-02).</summary>
public class SupportTicket
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>رقم مرجعي للمستخدم، مثل NB-7K3F9Q. فريد.</summary>
    public string Reference { get; set; } = "";

    public Guid CreatedBy { get; set; }
    public Guid? BookingId { get; set; }
    public TicketCategory Category { get; set; }
    public TicketPriority Priority { get; set; } = TicketPriority.Normal;
    public string Subject { get; set; } = "";
    public string Description { get; set; } = "";
    public TicketStatus Status { get; private set; } = TicketStatus.Open;
    public Guid? AssignedTo { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    /// <summary>أول رد علني من الدعم (لقياس مهلة أول رد). الملاحظات الداخلية لا تُحتسب.</summary>
    public DateTime? FirstResponseAtUtc { get; set; }

    public DateTime? ResolvedAtUtc { get; set; }

    public void MoveTo(TicketStatus to, DateTime now)
    {
        if (!TicketStateMachine.IsAllowed(Status, to))
            throw new InvalidStateTransitionException("SupportTicket", Status.ToString(), to.ToString());

        Status = to;
        UpdatedAtUtc = now;
        if (to == TicketStatus.Resolved) ResolvedAtUtc = now;
    }

    /// <summary>إعادة فتح بعد رد المستخدم على شكوى محلولة أو بانتظار رده.</summary>
    public void ReopenByUser(DateTime now)
    {
        if (Status == TicketStatus.Resolved) { MoveTo(TicketStatus.InProgress, now); ResolvedAtUtc = null; }
        else if (Status == TicketStatus.WaitingUser) MoveTo(TicketStatus.InProgress, now);
        else UpdatedAtUtc = now;
    }
}

public class TicketMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TicketId { get; set; }
    public Guid AuthorId { get; set; }
    public bool IsStaff { get; set; }

    /// <summary>ملاحظة داخلية للدعم لا يراها المستخدم.</summary>
    public bool IsInternal { get; set; }

    public string Body { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
}
