using Nibras.Domain.Common;

namespace Nibras.Domain.Payments;

/// <summary>
/// حالة الدفع مستقلة عن حالة الحجز (FR-PAY-06، القسم 7.2).
/// Pending ← Succeeded │ Failed │ Cancelled؛ Succeeded ← PartiallyRefunded ← Refunded، وSucceeded ← Refunded مباشرة.
/// إضافة موثقة: Failed/Cancelled ← Succeeded للنجاح المتأخر أو الخارج عن الترتيب (انظر ADR-004)، لأن المال قد وصل فعلًا.
/// </summary>
public enum PaymentStatus { Pending = 1, Succeeded = 2, Failed = 3, Cancelled = 4, PartiallyRefunded = 5, Refunded = 6 }

public static class PaymentStateMachine
{
    private static readonly Dictionary<PaymentStatus, PaymentStatus[]> Allowed = new()
    {
        [PaymentStatus.Pending] = [PaymentStatus.Succeeded, PaymentStatus.Failed, PaymentStatus.Cancelled],
        [PaymentStatus.Failed] = [PaymentStatus.Succeeded],
        [PaymentStatus.Cancelled] = [PaymentStatus.Succeeded],
        [PaymentStatus.Succeeded] = [PaymentStatus.PartiallyRefunded, PaymentStatus.Refunded],
        [PaymentStatus.PartiallyRefunded] = [PaymentStatus.Refunded]
    };

    public static bool IsAllowed(PaymentStatus from, PaymentStatus to) =>
        Allowed.TryGetValue(from, out var t) && t.Contains(to);

    public static bool HoldsMoney(PaymentStatus s) =>
        s is PaymentStatus.Succeeded or PaymentStatus.PartiallyRefunded or PaymentStatus.Refunded;
}

public class PaymentStatusHistory
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PaymentId { get; set; }
    public PaymentStatus? OldStatus { get; set; }
    public PaymentStatus NewStatus { get; set; }
    public string? Reason { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// دفعة واحدة = جلسة دفع (فاتورة مستضافة) لحجز واحد. لا تُخزَّن أي بيانات بطاقة (FR-PAY-10): المرجع فقط.
/// المبلغ والعملة من الخادم لحظة الإنشاء ولا يتغيران.
/// </summary>
public class Payment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BookingId { get; set; }
    public string Provider { get; set; } = "";

    /// <summary>مرجع جلسة الدفع لدى المزود (معرّف الفاتورة).</summary>
    public string? ProviderReference { get; set; }

    /// <summary>معرّف العملية لدى المزود، يُعرف عند أول إشعار/استعلام.</summary>
    public string? ProviderPaymentId { get; set; }

    public decimal Amount { get; set; }
    public string Currency { get; set; } = Money.Sar;

    public PaymentStatus Status { get; private set; } = PaymentStatus.Pending;
    public string IdempotencyKey { get; set; } = "";
    public string? CheckoutUrl { get; set; }
    public DateTime ExpiresAtUtc { get; set; }

    /// <summary>مجموع الاستردادات المحجوزة (طلبات غير فاشلة/مرفوضة) لمنع تجاوز المبلغ المدفوع تحت التزامن.</summary>
    public decimal RefundReserved { get; set; }

    /// <summary>مجموع الاستردادات المؤكدة من المزود.</summary>
    public decimal RefundedAmount { get; set; }

    /// <summary>دفعة ثانية مكررة لحجز مدفوع بالفعل؛ تُسترد تلقائيًا ولا تُحتسب دفعة الحجز.</summary>
    public bool IsDuplicate { get; set; }

    public bool NeedsReview { get; set; }
    public string? ReviewReason { get; set; }
    public string? FailureReason { get; set; }
    public DateTime? PaidAtUtc { get; set; }

    /// <summary>رمز تزامن متفائل يُزاد عند كل تغيير.</summary>
    public int Version { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    public decimal Refundable => Money.Round(Amount - RefundReserved);

    public PaymentStatusHistory MoveTo(PaymentStatus to, string? reason, DateTime now)
    {
        if (!PaymentStateMachine.IsAllowed(Status, to))
            throw new InvalidStateTransitionException("Payment", Status.ToString(), to.ToString());

        var from = Status;
        Status = to;
        UpdatedAtUtc = now;
        Version++;
        return new PaymentStatusHistory { PaymentId = Id, OldStatus = from, NewStatus = to, Reason = reason, CreatedAtUtc = now };
    }

    public static PaymentStatusHistory CreationHistory(Payment p, DateTime now) =>
        new() { PaymentId = p.Id, OldStatus = null, NewStatus = p.Status, CreatedAtUtc = now };

    /// <summary>يحجز مبلغ استرداد؛ false إن لم تكن الدفعة مدفوعة أو تجاوز المبلغ القابل للاسترداد.</summary>
    public bool TryReserveRefund(decimal amount, DateTime now)
    {
        var a = Money.Round(amount);
        if (a <= 0m || !PaymentStateMachine.HoldsMoney(Status) || Status == PaymentStatus.Refunded) return false;
        if (a > Refundable) return false;

        RefundReserved = Money.Round(RefundReserved + a);
        UpdatedAtUtc = now;
        Version++;
        return true;
    }

    public void ReleaseRefund(decimal amount, DateTime now)
    {
        RefundReserved = Math.Max(0m, Money.Round(RefundReserved - Money.Round(amount)));
        UpdatedAtUtc = now;
        Version++;
    }
}

public enum WebhookProcessingStatus { Received = 1, Processed = 2, Ignored = 3, Rejected = 4, Failed = 5 }

/// <summary>سجل إشعار المزود. قيد فريد (Provider, EventId) يمنع المعالجة المزدوجة (FR-PAY-03).</summary>
public class PaymentWebhookEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Provider { get; set; } = "";
    public string EventId { get; set; } = "";
    public string EventType { get; set; } = "";
    public DateTime ReceivedAtUtc { get; set; }
    public DateTime? ProcessedAtUtc { get; set; }
    public WebhookProcessingStatus ProcessingStatus { get; set; } = WebhookProcessingStatus.Received;

    /// <summary>SHA-256 للجسم الخام؛ لا يُحفظ الجسم نفسه (قد يحوي بيانات دفع).</summary>
    public string PayloadHash { get; set; } = "";

    public string? Note { get; set; }
    public int Attempts { get; set; }
}

public enum RefundStatus { PendingApproval = 1, Approved = 2, Processing = 3, Succeeded = 4, Failed = 5, Rejected = 6 }

public enum RefundKind { Policy = 1, LatePayment = 2, Manual = 3, ExternalDetected = 4, DuplicatePayment = 5, Dispute = 6 }

public static class RefundStateMachine
{
    private static readonly Dictionary<RefundStatus, RefundStatus[]> Allowed = new()
    {
        [RefundStatus.PendingApproval] = [RefundStatus.Approved, RefundStatus.Rejected],
        [RefundStatus.Approved] = [RefundStatus.Processing, RefundStatus.Succeeded, RefundStatus.Failed],
        [RefundStatus.Processing] = [RefundStatus.Succeeded, RefundStatus.Failed]
    };

    public static bool IsAllowed(RefundStatus from, RefundStatus to) =>
        Allowed.TryGetValue(from, out var t) && t.Contains(to);

    /// <summary>حالات تحجز المبلغ من الدفعة.</summary>
    public static bool Reserves(RefundStatus s) =>
        s is RefundStatus.PendingApproval or RefundStatus.Approved or RefundStatus.Processing or RefundStatus.Succeeded;
}

/// <summary>سجل استرداد مستقل مرتبط بالدفعة (FR-PAY-07). لا يُعد مكتملًا إلا بتأكيد من المزود.</summary>
public class Refund
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PaymentId { get; set; }
    public Guid BookingId { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = Money.Sar;
    public string Reason { get; set; } = "";
    public RefundKind Kind { get; set; }
    public RefundStatus Status { get; private set; } = RefundStatus.PendingApproval;
    public string? ProviderReference { get; set; }
    public Guid? RequestedBy { get; set; }
    public Guid? ApprovedBy { get; set; }
    public string IdempotencyKey { get; set; } = "";
    public string? FailureReason { get; set; }
    public int Attempts { get; set; }
    public DateTime? LastAttemptAtUtc { get; set; }
    public int Version { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }

    public void MoveTo(RefundStatus to, DateTime now)
    {
        if (!RefundStateMachine.IsAllowed(Status, to))
            throw new InvalidStateTransitionException("Refund", Status.ToString(), to.ToString());

        Status = to;
        UpdatedAtUtc = now;
        Version++;
        if (to is RefundStatus.Succeeded or RefundStatus.Failed or RefundStatus.Rejected) CompletedAtUtc = now;
    }

    public bool IsOpen => Status is RefundStatus.Approved or RefundStatus.Processing;
}
