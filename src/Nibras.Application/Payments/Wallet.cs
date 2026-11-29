using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Payments;

namespace Nibras.Application.Payments;

// ───────────────────────── محفظة المدرس ─────────────────────────
// المحفظة عرض موحّد فوق الأرباح ودفعات الصرف الموجودة: الرصيد المتاح يُسحب بطلب من المدرس إلى حسابه البنكي،
// والتحويل الفعلي يبقى خارج المنصة حتى اعتماد خدمة التسوية (ADR-004) وتسجّله المالية بمرجع تأكيد.

/// <summary>تحقق IBAN سعودي: SA + 22 رقمًا، ومجموع التحقق mod-97 يساوي 1.</summary>
public static class SaudiIban
{
    public static bool TryNormalize(string? raw, out string iban)
    {
        iban = "";
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var s = new string(raw.Where(ch => !char.IsWhiteSpace(ch) && ch != '-').ToArray()).ToUpperInvariant();
        if (s.Length != 24 || !s.StartsWith("SA", StringComparison.Ordinal) || !s.Skip(2).All(char.IsAsciiDigit)) return false;

        var rearranged = s[4..] + s[..4];
        var rem = 0;
        foreach (var ch in rearranged)
        {
            var v = char.IsAsciiDigit(ch) ? ch - '0' : ch - 'A' + 10;
            rem = v < 10 ? (rem * 10 + v) % 97 : (rem * 100 + v) % 97;
        }
        if (rem != 1) return false;
        iban = s;
        return true;
    }
}

public sealed record BankAccountDto(string HolderName, string IbanMasked, string Status = "Pending", string? ReviewNote = null);

public sealed record WalletDto(
    string Currency, decimal Available, decimal Holding, decimal InPayout, decimal Paid,
    decimal MinPayoutAmount, int HoldHours, BankAccountDto? BankAccount, bool CanWithdraw, IReadOnlyList<PayoutDto> Payouts);

internal static class BankViews
{
    public static BankAccountDto ToDto(TeacherBankAccount a) => new(a.HolderName, $"SA•• •••• •••• •••• {a.IbanLast4}", a.Status.ToString(), a.Status == BankVerificationStatus.Rejected ? a.ReviewNote : null);
}

public sealed record WalletQuery : IRequest<WalletDto>;

internal sealed class WalletHandler(IAppDbContext db, ICurrentUser current, ISender sender, IOptions<PaymentOptions> options)
    : IRequestHandler<WalletQuery, WalletDto>
{
    public async Task<WalletDto> Handle(WalletQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var o = options.Value;
        var e = await sender.Send(new TeacherEarningsQuery(), ct);

        var bank = await db.TeacherBankAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.TeacherId == userId, ct);
        var rows = await db.TeacherPayouts.AsNoTracking().Where(p => p.TeacherId == userId)
            .OrderByDescending(p => p.RequestedAtUtc).Take(20).ToListAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();
        var counts = (await db.TeacherPayoutItems.AsNoTracking().Where(i => ids.Contains(i.PayoutId)).Select(i => i.PayoutId).ToListAsync(ct))
            .GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());

        var bankOk = bank is not null && (!o.RequireVerifiedBankAccount || bank.Status == BankVerificationStatus.Verified);
        var canWithdraw = bankOk && e.Available > 0m && e.Available >= o.MinPayoutAmount;
        return new WalletDto(e.Currency, e.Available, e.Holding, e.InPayout, e.Paid, o.MinPayoutAmount, o.PayoutHoldHours,
            bank is null ? null : BankViews.ToDto(bank), canWithdraw,
            rows.Select(r => PayoutViews.ToDto(r, counts.GetValueOrDefault(r.Id))).ToList());
    }
}

public sealed record SaveBankAccountCommand(string HolderName, string Iban) : IRequest<BankAccountDto>;

public sealed class SaveBankAccountValidator : AbstractValidator<SaveBankAccountCommand>
{
    public SaveBankAccountValidator()
    {
        RuleFor(x => x.HolderName).NotEmpty().MinimumLength(3).MaximumLength(120).WithMessage("اسم صاحب الحساب من 3 إلى 120 حرفًا.");
        RuleFor(x => x.Iban).Must(i => SaudiIban.TryNormalize(i, out _)).WithMessage("رقم IBAN غير صحيح (SA متبوعًا بـ22 رقمًا إنجليزيًا).");
    }
}

internal sealed class SaveBankAccountHandler(
    IAppDbContext db, ICurrentUser current, IFieldCipher cipher, IAuditLogger audit, INotificationService notifications, TimeProvider clock)
    : IRequestHandler<SaveBankAccountCommand, BankAccountDto>
{
    public async Task<BankAccountDto> Handle(SaveBankAccountCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        if (!SaudiIban.TryNormalize(c.Iban, out var iban)) throw AppException.Validation("iban", "رقم IBAN غير صحيح.");

        var account = await db.TeacherBankAccounts.FirstOrDefaultAsync(a => a.TeacherId == userId, ct);
        var holder = c.HolderName.Trim();
        var isNew = account is null;
        var changed = isNew;
        if (account is null)
        {
            account = new TeacherBankAccount { TeacherId = userId };
            db.TeacherBankAccounts.Add(account);
        }
        else
        {
            // إعادة حفظ نفس البيانات لا تُسقط التوثيق؛ أي اختلاف في الـIBAN أو الاسم يستلزم توثيقًا جديدًا
            string? old = null;
            try { old = cipher.Unprotect(account.IbanEnc); } catch (System.Security.Cryptography.CryptographicException) { }
            changed = old != iban || !string.Equals(account.HolderName, holder, StringComparison.Ordinal);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        if (changed)
        {
            account.HolderName = holder;
            account.IbanEnc = cipher.Protect(iban);
            account.IbanLast4 = iban[^4..];
            account.Status = BankVerificationStatus.Pending;
            account.VerifiedAtUtc = null; account.VerifiedBy = null; account.ReviewNote = null;
            account.UpdatedAtUtc = now;
            audit.Log("wallet.bank_saved", nameof(TeacherBankAccount), userId.ToString(), actorId: userId, after: new { Last4 = account.IbanLast4, Status = "Pending" });
            // تنبيه أمني: تغيير وجهة الأرباح يصل المدرس على قنواته الموثّقة، فيكتشف أي اختراق للحساب
            if (!isNew)
                notifications.Add(userId, "bank.changed", "تم تغيير حسابك البنكي",
                    $"حُفظ حساب بنكي جديد ينتهي بـ {account.IbanLast4} وهو بانتظار التوثيق. إن لم تكن أنت، غيّر كلمة المرور وتواصل مع الدعم فورًا.");
        }

        await db.SaveChangesAsync(ct);
        if (changed && !isNew) await notifications.FlushOutboundAsync(ct);
        return BankViews.ToDto(account);
    }
}

/// <summary>طلب سحب: يُنشئ دفعة «معلقة» من الرصيد المتاح للمدرس نفسه فقط، وتعتمدها المالية وتسجّل التحويل.</summary>
public sealed record WithdrawCommand : IRequest<PayoutDto>;

internal sealed class WithdrawHandler(
    IAppDbContext db, ICurrentUser current, ISender sender, IOptions<PaymentOptions> options,
    IAuditLogger audit, INotificationService notifications, TimeProvider clock)
    : IRequestHandler<WithdrawCommand, PayoutDto>
{
    public async Task<PayoutDto> Handle(WithdrawCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var o = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;

        var bankAccount = await db.TeacherBankAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.TeacherId == userId, ct)
            ?? throw AppException.Validation("bankAccount", "أضف حسابك البنكي (IBAN) أولًا.");
        if (o.RequireVerifiedBankAccount && bankAccount.Status != BankVerificationStatus.Verified)
            throw AppException.Validation("bankAccount", bankAccount.Status == BankVerificationStatus.Rejected
                ? "رُفض حسابك البنكي. صحّح البيانات وأعد الحفظ."
                : "حسابك البنكي قيد التوثيق من الإدارة المالية. يمكنك السحب بعد اعتماده.");

        var e = await sender.Send(new TeacherEarningsQuery(), ct);
        if (e.Available <= 0m) throw AppException.Validation("amount", "لا يوجد رصيد متاح للسحب حاليًا.");
        if (e.Available < o.MinPayoutAmount)
            throw AppException.Validation("amount", $"الحد الأدنى للسحب {o.MinPayoutAmount:0.00} {e.Currency}.");

        var created = await PayoutGenerator.RunAsync(db, o, audit, userId, now, userId, ct);
        var payout = created.FirstOrDefault()
            ?? throw AppException.Validation("amount", "لا يوجد رصيد مؤهل للسحب الآن (قد تكون هناك حصة في نزاع).");

        notifications.Add(userId, "payout.requested", "تم استلام طلب السحب",
            $"طلب سحب {payout.Amount:0.00} {payout.Currency} قيد المراجعة من الإدارة المالية.");
        await db.SaveChangesAsync(ct);
        await notifications.FlushOutboundAsync(ct);
        return payout;
    }
}
