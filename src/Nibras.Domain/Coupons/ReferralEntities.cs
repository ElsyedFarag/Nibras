namespace Nibras.Domain.Coupons;

/// <summary>كود دعوة المستخدم (يُنشأ عند أول طلب). فريد، بحروف كبيرة وأرقام بلا ملتبس منها (0/O/1/I).</summary>
public class ReferralCode
{
    public Guid UserId { get; set; }
    public string Code { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>إحالة: مستخدم جديد سجّل بكود مستخدم آخر. المكافأة تُمنح مرة واحدة عند أول حصة مكتملة للمدعو.</summary>
public class Referral
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ReferrerId { get; set; }
    public Guid RefereeId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? RewardedAtUtc { get; set; }
}
