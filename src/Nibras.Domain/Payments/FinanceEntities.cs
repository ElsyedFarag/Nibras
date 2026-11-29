using Nibras.Domain.Bookings;
using Nibras.Domain.Common;
using Nibras.Domain.Teachers;

namespace Nibras.Domain.Payments;

// ───────────────────────── العمولة (FR-PAY-04/05) ─────────────────────────

/// <summary>قاعدة عمولة مؤرخة. AppliesTo فارغ = كل الأنماط. لا تتداخل فترتان فعالتان لنفس النطاق.</summary>
public class CommissionRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public decimal Rate { get; set; }
    public LessonMode? AppliesTo { get; set; }
    public DateTime EffectiveFromUtc { get; set; }

    /// <summary>نهاية حصرية؛ فارغ = مفتوحة.</summary>
    public DateTime? EffectiveToUtc { get; set; }

    public bool IsActive { get; set; } = true;
    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAtUtc { get; set; }

    public bool Covers(LessonMode mode, DateTime atUtc) =>
        IsActive && (AppliesTo is null || AppliesTo == mode) && atUtc >= EffectiveFromUtc
        && (EffectiveToUtc is null || atUtc < EffectiveToUtc);

    /// <summary>تداخل الفترتين والنطاقين (يشمل نطاق «الكل» مع أي نمط).</summary>
    public bool Overlaps(CommissionRule other)
    {
        if (!IsActive || !other.IsActive) return false;
        if (AppliesTo is not null && other.AppliesTo is not null && AppliesTo != other.AppliesTo) return false;

        var aEnd = EffectiveToUtc ?? DateTime.MaxValue;
        var bEnd = other.EffectiveToUtc ?? DateTime.MaxValue;
        return EffectiveFromUtc < bEnd && other.EffectiveFromUtc < aEnd;
    }
}

public sealed record CommissionBreakdown(Money Lesson, Money Travel, Money Commission, Money TeacherAmount, decimal Rate)
{
    public Money Gross => Lesson + Travel;
}

/// <summary>
/// العمولة على سعر الحصة فقط دون رسوم الانتقال (القسم 5). المستحق = الحصة − العمولة + الانتقال.
/// مثال الوثيقة: 120 + 20، نسبة 15% ⇒ عمولة 18 ومستحق 122.
/// </summary>
public static class CommissionCalculator
{
    public static CommissionBreakdown Calculate(Money lesson, Money travel, decimal rate)
    {
        if (rate is < 0m or > 1m) throw new ArgumentOutOfRangeException(nameof(rate));
        var commission = lesson.Percentage(rate);
        return new CommissionBreakdown(lesson, travel, commission, lesson - commission + travel, rate);
    }
}

public enum RecognitionKind { Completed = 1, LateCancellation = 2, NoShow = 3 }

/// <summary>
/// قيد عمولة وحيد لكل حجز (قيد فريد على BookingId — القسم 7.2 قاعدة 2). غير قابل للتعديل.
/// Lesson/Travel هما الجزءان اللذان اعتُرف بهما فعلًا (عند الإلغاء المتأخر: الجزء المحتجز فقط).
/// </summary>
public class CommissionTransaction
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BookingId { get; set; }
    public Guid PaymentId { get; set; }
    public Guid TeacherId { get; set; }
    public RecognitionKind Kind { get; set; }
    public decimal LessonAmount { get; set; }
    public decimal TravelAmount { get; set; }
    public decimal GrossAmount { get; set; }
    public decimal RateSnapshot { get; set; }
    public decimal CommissionAmount { get; set; }
    public decimal TeacherAmount { get; set; }
    public string Currency { get; set; } = Money.Sar;
    public DateTime RecognizedAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

// ───────────────────────── دفتر الأستاذ (FR-PAY-08/11) ─────────────────────────

public enum LedgerAccountType { Asset = 1, Liability = 2, Revenue = 3, Expense = 4 }

public enum LedgerTransactionType { PaymentReceived = 1, SettlementRecognized = 2, RefundPaid = 3, PayoutPaid = 4, Adjustment = 5 }

public static class LedgerCodes
{
    /// <summary>أموال مستحقة/متاحة لدى مزود الدفع (أصل).</summary>
    public const string ProviderClearing = "1100";

    /// <summary>أموال العملاء المحتجزة حتى الاكتمال أو الاسترداد (التزام).</summary>
    public const string FundsHeld = "2100";

    /// <summary>مستحقات المدرسين غير المحوّلة (التزام).</summary>
    public const string TeacherPayable = "2200";

    /// <summary>إيراد العمولة (إيراد).</summary>
    public const string CommissionRevenue = "4100";

    public static readonly (string Code, string Name, LedgerAccountType Type)[] All =
    [
        (ProviderClearing, "رصيد المنصة لدى مزود الدفع", LedgerAccountType.Asset),
        (FundsHeld, "أموال العملاء المحتجزة", LedgerAccountType.Liability),
        (TeacherPayable, "مستحقات المدرسين", LedgerAccountType.Liability),
        (CommissionRevenue, "إيراد العمولة", LedgerAccountType.Revenue)
    ];
}

public class LedgerAccount
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public LedgerAccountType Type { get; set; }
}

/// <summary>معاملة دفتر؛ UniqueKey يضمن عدم تكرار الأثر المالي نفسه (مثل payment:{id}).</summary>
public class LedgerTransaction
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public LedgerTransactionType Type { get; set; }
    public string UniqueKey { get; set; } = "";
    public Guid? BookingId { get; set; }
    public Guid? PaymentId { get; set; }
    public Guid? RefundId { get; set; }
    public Guid? PayoutId { get; set; }
    public string Currency { get; set; } = Money.Sar;
    public string Description { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
}

public class LedgerEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TransactionId { get; set; }
    public int AccountId { get; set; }
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
    public string Currency { get; set; } = Money.Sar;
    public Guid? BookingId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

public sealed record LedgerLine(string AccountCode, decimal Debit, decimal Credit);

public static class LedgerRules
{
    /// <summary>سطر أحادي الجانب وغير سالب، والمجموع متوازن: مجموع المدين = مجموع الدائن (FR-PAY-08).</summary>
    public static bool IsBalanced(IEnumerable<LedgerLine> lines, out string? problem)
    {
        problem = null;
        decimal debit = 0m, credit = 0m;
        var count = 0;
        foreach (var l in lines)
        {
            count++;
            if (l.Debit < 0m || l.Credit < 0m || (l.Debit > 0m && l.Credit > 0m) || (l.Debit == 0m && l.Credit == 0m))
            {
                problem = $"Invalid line for account {l.AccountCode}.";
                return false;
            }
            debit += Money.Round(l.Debit);
            credit += Money.Round(l.Credit);
        }

        if (count < 2) { problem = "A ledger transaction needs at least two lines."; return false; }
        if (debit != credit) { problem = $"Unbalanced: debit {debit} vs credit {credit}."; return false; }
        return true;
    }
}

// ───────────────────────── مستحقات المدرسين (FR-PAY-09) ─────────────────────────

/// <summary>Pending ← Processing ← Paid │ Failed؛ Failed ← Pending؛ OnHold عند نزاع وتعود إلى Pending (القسم 7.2).</summary>
public enum PayoutStatus { Pending = 1, Processing = 2, Paid = 3, Failed = 4, OnHold = 5 }

public static class PayoutStateMachine
{
    private static readonly Dictionary<PayoutStatus, PayoutStatus[]> Allowed = new()
    {
        [PayoutStatus.Pending] = [PayoutStatus.Processing, PayoutStatus.OnHold],
        [PayoutStatus.Processing] = [PayoutStatus.Paid, PayoutStatus.Failed],
        [PayoutStatus.Failed] = [PayoutStatus.Pending],
        [PayoutStatus.OnHold] = [PayoutStatus.Pending]
    };

    public static bool IsAllowed(PayoutStatus from, PayoutStatus to) =>
        Allowed.TryGetValue(from, out var t) && t.Contains(to);
}

public class TeacherPayout
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TeacherId { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = Money.Sar;
    public PayoutStatus Status { get; private set; } = PayoutStatus.Pending;

    /// <summary>مرجع تأكيد التحويل. إلزامي للانتقال إلى Paid: لا «مدفوع» بلا مرجع تأكيد (FR-PAY-09).</summary>
    public string? ProviderReference { get; set; }

    public string? FailureReason { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTime RequestedAtUtc { get; set; }
    public DateTime? PaidAtUtc { get; set; }
    public int Version { get; set; }

    public void MoveTo(PayoutStatus to, DateTime now)
    {
        if (!PayoutStateMachine.IsAllowed(Status, to))
            throw new InvalidStateTransitionException("TeacherPayout", Status.ToString(), to.ToString());
        if (to == PayoutStatus.Paid && string.IsNullOrWhiteSpace(ProviderReference))
            throw new InvalidOperationException("A payout cannot be Paid without a provider confirmation reference.");

        Status = to;
        Version++;
        if (to == PayoutStatus.Paid) PaidAtUtc = now;
    }
}

/// <summary>حساب المدرس البنكي لاستلام المستحقات. الـIBAN مشفّر ولا يُعرض كاملًا بعد الحفظ (آخر 4 أرقام فقط).</summary>
public enum BankVerificationStatus { Pending = 1, Verified = 2, Rejected = 3 }

public class TeacherBankAccount
{
    public Guid TeacherId { get; set; }
    public string HolderName { get; set; } = "";
    public string IbanEnc { get; set; } = "";
    public string IbanLast4 { get; set; } = "";
    public DateTime UpdatedAtUtc { get; set; }

    /// <summary>الحساب لا يستلم أي تحويل قبل أن توثّقه المالية. أي تغيير في الـIBAN أو الاسم يعيده إلى الانتظار.</summary>
    public BankVerificationStatus Status { get; set; } = BankVerificationStatus.Pending;
    public DateTime? VerifiedAtUtc { get; set; }
    public Guid? VerifiedBy { get; set; }
    public string? ReviewNote { get; set; }
}

public class TeacherPayoutItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PayoutId { get; set; }
    public Guid BookingId { get; set; }
    public Guid CommissionTransactionId { get; set; }
    public decimal Amount { get; set; }
}

// ───────────────────────── المطابقة اليومية (FR-PAY-14) ─────────────────────────

public enum ReconciliationStatus { Clean = 1, Mismatches = 2, Failed = 3 }

public class ReconciliationRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateOnly RunDate { get; set; }
    public string Provider { get; set; } = "";
    public int MatchedCount { get; set; }
    public int MismatchCount { get; set; }
    public ReconciliationStatus Status { get; set; }

    /// <summary>ملخص الفروقات (معرّفات وأنواع فقط، بلا بيانات شخصية أو بطاقات).</summary>
    public string? Details { get; set; }

    public Guid? RunBy { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}
