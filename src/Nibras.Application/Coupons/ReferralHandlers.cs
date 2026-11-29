using System.Security.Cryptography;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Bookings;
using Nibras.Domain.Coupons;

namespace Nibras.Application.Coupons;

/// <summary>
/// الإحالة: المكافأة كوبون شخصي (خصم ثابت تموّله المنصة من عمولتها، ويُقيَّد بعمولة الحجز كأي كوبون) للطرفين،
/// وتُمنح مرة واحدة عند أول حصة مكتملة للمدعو. لا مال يتحرك ولا قيد محاسبي جديد.
/// </summary>
public static class ReferralPolicy
{
    public const decimal RewardAmount = 20m;
    public const int RewardValidDays = 90;
    /// <summary>أقصى مكافآت يحصل عليها مُحيل واحد (يحدّ من إساءة الاستخدام بحسابات وهمية).</summary>
    public const int MaxRewardsPerReferrer = 10;
    public const string RewardedType = "referral.rewarded";
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static string NewCode(int length)
    {
        var chars = new char[length];
        for (var i = 0; i < length; i++) chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return new string(chars);
    }
}

internal static class Referrals
{
    /// <summary>يربط المسجَّل الجديد بصاحب الكود. أي كود غير صالح يُتجاهل بلا خطأ (لا يكشف أي الأكواد موجودة).</summary>
    public static async Task LinkAsync(IAppDbContext db, string? rawCode, Guid refereeId, DateTime now, CancellationToken ct)
    {
        var code = Coupon.Normalize(rawCode);
        if (code.Length == 0) return;
        var owner = await db.ReferralCodes.AsNoTracking().Where(c => c.Code == code).Select(c => (Guid?)c.UserId).FirstOrDefaultAsync(ct);
        if (owner is not Guid referrer || referrer == refereeId) return;
        db.Referrals.Add(new Referral { ReferrerId = referrer, RefereeId = refereeId, CreatedAtUtc = now });
    }

    /// <summary>عند اكتمال حجز: إن كان أول اكتمال لمدعو لم يُكافأ بعد، يُنشأ كوبونان شخصيان (للمدعو وللمُحيل).</summary>
    internal static async Task RewardAsync(IAppDbContext db, INotificationService notifications, Booking b, DateTime now, CancellationToken ct)
    {
        if (b.PriceSnapshot <= 0m) return;
        var r = await db.Referrals.FirstOrDefaultAsync(x => x.RefereeId == b.StudentId && x.RewardedAtUtc == null, ct);
        if (r is null) return;

        r.RewardedAtUtc = now;
        AddReward(db, notifications, b.StudentId, now, "كوبون ترحيب", "مكافأتك لإكمال أول حصة عبر دعوة صديق.");

        var rewarded = await db.Referrals.CountAsync(x => x.ReferrerId == r.ReferrerId && x.RewardedAtUtc != null, ct);
        if (rewarded < ReferralPolicy.MaxRewardsPerReferrer)
            AddReward(db, notifications, r.ReferrerId, now, "كوبون إحالة", "أكمل صديق دعوته أول حصة له.");
    }

    private static void AddReward(IAppDbContext db, INotificationService notifications, Guid userId, DateTime now, string title, string reason)
    {
        var code = "REF-" + ReferralPolicy.NewCode(8);
        db.Coupons.Add(new Coupon
        {
            Code = code, Description = "مكافأة إحالة", Kind = CouponKind.Fixed, Value = ReferralPolicy.RewardAmount,
            ValidFromUtc = now, ValidToUtc = now.AddDays(ReferralPolicy.RewardValidDays),
            MaxRedemptions = 1, PerUserLimit = 1, OwnerUserId = userId, IsActive = true, CreatedBy = userId, CreatedAtUtc = now
        });
        notifications.Add(userId, ReferralPolicy.RewardedType, title,
            $"{reason} كوبون خصم {ReferralPolicy.RewardAmount:0.##} ريال على حجزك القادم: {code} (صالح {ReferralPolicy.RewardValidDays} يومًا).");
    }
}

// ───────────────────────── صفحة «ادعُ صديقًا» ─────────────────────────

public sealed record MyReferralDto(string Code, decimal RewardAmount, int RewardValidDays, int Invited, int Rewarded);

public sealed record GetMyReferralQuery : IRequest<MyReferralDto>;

internal sealed class GetMyReferralHandler(IAppDbContext db, ICurrentUser current, TimeProvider clock)
    : IRequestHandler<GetMyReferralQuery, MyReferralDto>
{
    public async Task<MyReferralDto> Handle(GetMyReferralQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var code = await db.ReferralCodes.FirstOrDefaultAsync(c => c.UserId == userId, ct);
        for (var attempt = 0; code is null; attempt++)
        {
            code = new ReferralCode { UserId = userId, Code = ReferralPolicy.NewCode(attempt < 3 ? 8 : 10), CreatedAtUtc = clock.GetUtcNow().UtcDateTime };
            if (await db.ReferralCodes.AnyAsync(c => c.Code == code.Code, ct)) { code = null; continue; }
            db.ReferralCodes.Add(code);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException)
            {
                // طلبان متزامنان لنفس المستخدم: الآخر سبقنا. نتخلى عن إضافتنا ونقرأ كوده.
                db.ReferralCodes.Remove(code); // كيان مُضاف غير محفوظ ⇒ يُفصل فقط
                code = await db.ReferralCodes.AsNoTracking().FirstOrDefaultAsync(c => c.UserId == userId, ct);
            }
        }

        var invited = await db.Referrals.CountAsync(r => r.ReferrerId == userId, ct);
        var rewarded = await db.Referrals.CountAsync(r => r.ReferrerId == userId && r.RewardedAtUtc != null, ct);
        return new MyReferralDto(code.Code, ReferralPolicy.RewardAmount, ReferralPolicy.RewardValidDays, invited, rewarded);
    }
}
