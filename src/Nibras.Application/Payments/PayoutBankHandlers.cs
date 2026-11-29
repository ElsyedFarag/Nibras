using System.Globalization;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Admin;
using Nibras.Application.Common;
using Nibras.Application.Bookings;
using Nibras.Domain.Payments;

namespace Nibras.Application.Payments;

// بيانات التحويل البنكي للمالية: IBAN كامل يُكشف فقط لدور المالية، وكل اطلاع أو تصدير يُسجَّل في التدقيق (دون كتابة الـIBAN نفسه).

/// <summary>فك تشفير الـIBAN مع رسالة واضحة إن فُقد مفتاح التشفير (بدل خطأ 500 غامض).</summary>
internal static class PayoutIban
{
    public static string Read(IFieldCipher cipher, string enc, Guid payoutId)
    {
        try { return cipher.Unprotect(enc); }
        catch (System.Security.Cryptography.CryptographicException)
        {
            throw AppException.Validation("bankAccount",
                $"تعذّر قراءة الحساب البنكي للدفعة {payoutId} (مفتاح التشفير غير متاح). اطلب من المدرس إعادة إدخال الـIBAN من محفظته.");
        }
    }
}

public sealed record PayoutBankDetailsDto(Guid PayoutId, Guid TeacherId, string HolderName, string Iban, decimal Amount, string Currency);

public sealed record PayoutBankDetailsQuery(Guid PayoutId) : IRequest<PayoutBankDetailsDto>;

internal sealed class PayoutBankDetailsHandler(IAppDbContext db, ICurrentUser current, IFieldCipher cipher, IAuditLogger audit)
    : IRequestHandler<PayoutBankDetailsQuery, PayoutBankDetailsDto>
{
    public async Task<PayoutBankDetailsDto> Handle(PayoutBankDetailsQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var payout = await db.TeacherPayouts.AsNoTracking().FirstOrDefaultAsync(p => p.Id == q.PayoutId, ct) ?? throw AppException.NotFound();
        var bank = await db.TeacherBankAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.TeacherId == payout.TeacherId, ct)
            ?? throw AppException.NotFound("لم يضف المدرس حسابه البنكي بعد.");

        var iban = PayoutIban.Read(cipher, bank.IbanEnc, payout.Id);
        audit.Log("payout.bank_viewed", nameof(TeacherPayout), payout.Id.ToString(), actorId: userId, after: new { bank.IbanLast4 });
        await db.SaveChangesAsync(ct);
        return new PayoutBankDetailsDto(payout.Id, payout.TeacherId, bank.HolderName, iban, payout.Amount, payout.Currency);
    }
}

/// <summary>CSV بدفعات الحالة المطلوبة (الافتراضي: المعلّقة) مع IBAN كامل، لرفعه على البنك. الاطلاع مسجَّل.</summary>
public sealed record PayoutsExportQuery(PayoutStatus? Status) : IRequest<byte[]>;

internal sealed class PayoutsExportHandler(IAppDbContext db, ICurrentUser current, IFieldCipher cipher, IAuditLogger audit)
    : IRequestHandler<PayoutsExportQuery, byte[]>
{
    public async Task<byte[]> Handle(PayoutsExportQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var status = q.Status ?? PayoutStatus.Pending;
        var payouts = await db.TeacherPayouts.AsNoTracking().Where(p => p.Status == status)
            .OrderBy(p => p.RequestedAtUtc).Take(1000).ToListAsync(ct);
        var teacherIds = payouts.Select(p => p.TeacherId).Distinct().ToList();
        var banks = await db.TeacherBankAccounts.AsNoTracking().Where(a => teacherIds.Contains(a.TeacherId))
            .ToDictionaryAsync(a => a.TeacherId, ct);

        var rows = payouts.Select(p =>
        {
            banks.TryGetValue(p.TeacherId, out var b);
            return (IEnumerable<string>)
            [
                p.Id.ToString(), p.TeacherId.ToString(), b?.HolderName ?? "", b is null ? "" : PayoutIban.Read(cipher, b.IbanEnc, p.Id),
                p.Amount.ToString("0.00", CultureInfo.InvariantCulture), p.Currency, p.Status.ToString(),
                Riyadh.ToLocal(p.RequestedAtUtc).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            ];
        }).ToList();

        audit.Log("payout.exported", nameof(TeacherPayout), "bulk", actorId: userId, after: new { Status = status.ToString(), Count = rows.Count });
        await db.SaveChangesAsync(ct);
        return CsvWriter.Write(["payout_id", "teacher_id", "account_holder", "iban", "amount", "currency", "status", "requested_date_riyadh"], rows);
    }
}
