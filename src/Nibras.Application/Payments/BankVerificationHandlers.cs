using System.Text;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Payments;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Payments;

// توثيق الحساب البنكي للمدرس قبل أول تحويل: تتحقق المالية من أن الحساب باسم صاحبه المعتمد الهوية، فلا تُحوَّل الأرباح لغير صاحبها.

internal static class NameMatch
{
    /// <summary>تطبيع عربي مبسّط للمقارنة: يزيل التشكيل ويوحّد الهمزات والياء والتاء المربوطة.</summary>
    public static IReadOnlyList<string> Tokens(string? s)
    {
        var sb = new StringBuilder();
        foreach (var ch in (s ?? "").Trim().ToLowerInvariant())
        {
            if (ch is >= 'ً' and <= 'ٟ' or 'ـ') continue;
            sb.Append(ch switch { 'أ' or 'إ' or 'آ' => 'ا', 'ى' => 'ي', 'ة' => 'ه', _ => char.IsLetter(ch) ? ch : ' ' });
        }
        return sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>يطابق إن اشترك الاسمان في كلمتين على الأقل (أو في كل كلمات الأقصر منهما إن قلّت عن اثنتين).</summary>
    public static bool Matches(string? holder, string? legal)
    {
        var h = Tokens(holder); var l = Tokens(legal);
        if (h.Count == 0 || l.Count == 0) return false;
        var common = h.Intersect(l).Count();
        return common >= Math.Min(2, Math.Min(h.Count, l.Count));
    }
}

public sealed record BankAccountReviewDto(
    Guid TeacherId, string TeacherName, string LegalName, string HolderName, string IbanLast4, string Status,
    bool NameMatches, bool TeacherApproved, bool IdentityApproved, string? ReviewNote, DateTime UpdatedAtUtc, DateTime? VerifiedAtUtc);

public sealed record ListBankAccountsQuery(BankVerificationStatus? Status) : IRequest<IReadOnlyList<BankAccountReviewDto>>;

internal sealed class ListBankAccountsHandler(IAppDbContext db) : IRequestHandler<ListBankAccountsQuery, IReadOnlyList<BankAccountReviewDto>>
{
    public async Task<IReadOnlyList<BankAccountReviewDto>> Handle(ListBankAccountsQuery q, CancellationToken ct)
    {
        var status = q.Status ?? BankVerificationStatus.Pending;
        var banks = await db.TeacherBankAccounts.AsNoTracking().Where(a => a.Status == status)
            .OrderBy(a => a.UpdatedAtUtc).Take(200).ToListAsync(ct);
        var ids = banks.Select(b => b.TeacherId).ToList();
        var teachers = await db.TeacherProfiles.AsNoTracking().Where(t => ids.Contains(t.UserId)).ToDictionaryAsync(t => t.UserId, ct);
        var idApproved = (await db.TeacherDocuments.AsNoTracking()
            .Where(d => ids.Contains(d.TeacherId) && d.DocumentType == TeacherDocumentType.NationalIdOrIqama && d.Status == DocumentReviewStatus.Approved)
            .Select(d => d.TeacherId).ToListAsync(ct)).ToHashSet();

        return banks.Select(b =>
        {
            teachers.TryGetValue(b.TeacherId, out var t);
            return new BankAccountReviewDto(b.TeacherId, t?.DisplayName ?? "", t?.LegalName ?? "", b.HolderName, b.IbanLast4, b.Status.ToString(),
                NameMatch.Matches(b.HolderName, t?.LegalName), t?.VerificationStatus == TeacherVerificationStatus.Approved,
                idApproved.Contains(b.TeacherId), b.ReviewNote, b.UpdatedAtUtc, b.VerifiedAtUtc);
        }).ToList();
    }
}

/// <summary>IBAN كامل لحساب واحد ليقارنه موظف المالية بالمستند البنكي. الاطلاع مسجَّل (دون كتابة الـIBAN).</summary>
public sealed record BankAccountDetailsDto(Guid TeacherId, string HolderName, string LegalName, string Iban);

public sealed record BankAccountDetailsQuery(Guid TeacherId) : IRequest<BankAccountDetailsDto>;

internal sealed class BankAccountDetailsHandler(IAppDbContext db, ICurrentUser current, IFieldCipher cipher, IAuditLogger audit)
    : IRequestHandler<BankAccountDetailsQuery, BankAccountDetailsDto>
{
    public async Task<BankAccountDetailsDto> Handle(BankAccountDetailsQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var bank = await db.TeacherBankAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.TeacherId == q.TeacherId, ct) ?? throw AppException.NotFound();
        var legal = await db.TeacherProfiles.AsNoTracking().Where(t => t.UserId == q.TeacherId).Select(t => t.LegalName).FirstOrDefaultAsync(ct) ?? "";
        var iban = PayoutIban.Read(cipher, bank.IbanEnc, q.TeacherId);
        audit.Log("bank.iban_viewed", nameof(TeacherBankAccount), q.TeacherId.ToString(), actorId: userId, after: new { bank.IbanLast4 });
        await db.SaveChangesAsync(ct);
        return new BankAccountDetailsDto(q.TeacherId, bank.HolderName, legal, iban);
    }
}

public sealed record VerifyBankAccountCommand(Guid TeacherId, string? Note) : IRequest<BankAccountReviewDto>;

internal sealed class VerifyBankAccountHandler(
    IAppDbContext db, ICurrentUser current, IAuditLogger audit, INotificationService notifications, TimeProvider clock)
    : IRequestHandler<VerifyBankAccountCommand, BankAccountReviewDto>
{
    public async Task<BankAccountReviewDto> Handle(VerifyBankAccountCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var bank = await db.TeacherBankAccounts.FirstOrDefaultAsync(a => a.TeacherId == c.TeacherId, ct) ?? throw AppException.NotFound();
        if (bank.Status == BankVerificationStatus.Verified)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "الحساب موثّق بالفعل.");

        var teacher = await db.TeacherProfiles.AsNoTracking().FirstOrDefaultAsync(t => t.UserId == c.TeacherId, ct) ?? throw AppException.NotFound();
        if (teacher.VerificationStatus != TeacherVerificationStatus.Approved)
            throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "لا يُوثَّق الحساب البنكي قبل اعتماد المدرس.");
        var idOk = await db.TeacherDocuments.AsNoTracking().AnyAsync(d => d.TeacherId == c.TeacherId
            && d.DocumentType == TeacherDocumentType.NationalIdOrIqama && d.Status == DocumentReviewStatus.Approved, ct);
        if (!idOk) throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "لا يُوثَّق الحساب قبل اعتماد مستند الهوية الوطنية أو الإقامة.");

        // عدم تطابق الاسم لا يمنع التوثيق (قد يكون اختلاف كتابة) لكنه يتطلب مبررًا مسجَّلًا
        var matches = NameMatch.Matches(bank.HolderName, teacher.LegalName);
        var note = c.Note?.Trim();
        if (!matches && (note is null || note.Length < 5))
            throw AppException.Validation("note", "اسم صاحب الحساب لا يطابق الاسم القانوني للمدرس. اكتب سبب القبول (5 أحرف على الأقل).");

        bank.Status = BankVerificationStatus.Verified;
        bank.VerifiedAtUtc = clock.GetUtcNow().UtcDateTime;
        bank.VerifiedBy = userId;
        bank.ReviewNote = string.IsNullOrEmpty(note) ? null : note;
        audit.Log("bank.verified", nameof(TeacherBankAccount), c.TeacherId.ToString(), actorId: userId, after: new { bank.IbanLast4, NameMatches = matches, Note = bank.ReviewNote });
        notifications.Add(c.TeacherId, "bank.verified", "تم توثيق حسابك البنكي", $"اعتُمد حسابك البنكي المنتهي بـ {bank.IbanLast4}، ويمكنك الآن سحب أرباحك.");
        await db.SaveChangesAsync(ct);
        await notifications.FlushOutboundAsync(ct);
        return new BankAccountReviewDto(c.TeacherId, teacher.DisplayName, teacher.LegalName, bank.HolderName, bank.IbanLast4, bank.Status.ToString(),
            matches, true, true, bank.ReviewNote, bank.UpdatedAtUtc, bank.VerifiedAtUtc);
    }
}

public sealed record RejectBankAccountCommand(Guid TeacherId, string? Reason) : IRequest;

public sealed class RejectBankAccountValidator : AbstractValidator<RejectBankAccountCommand>
{
    public RejectBankAccountValidator() => RuleFor(x => x.Reason).NotEmpty().MinimumLength(5).MaximumLength(300)
        .WithMessage("اكتب سبب الرفض ليصحّح المدرس بياناته (5 أحرف على الأقل).");
}

internal sealed class RejectBankAccountHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit, INotificationService notifications)
    : IRequestHandler<RejectBankAccountCommand>
{
    public async Task Handle(RejectBankAccountCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var bank = await db.TeacherBankAccounts.FirstOrDefaultAsync(a => a.TeacherId == c.TeacherId, ct) ?? throw AppException.NotFound();
        if (bank.Status == BankVerificationStatus.Rejected) throw AppException.Of(409, ErrorCodes.InvalidStateTransition, "الحساب مرفوض بالفعل.");

        bank.Status = BankVerificationStatus.Rejected;
        bank.VerifiedAtUtc = null; bank.VerifiedBy = null;
        bank.ReviewNote = c.Reason!.Trim();
        audit.Log("bank.rejected", nameof(TeacherBankAccount), c.TeacherId.ToString(), actorId: userId, after: new { bank.IbanLast4, Reason = bank.ReviewNote });
        notifications.Add(c.TeacherId, "bank.rejected", "لم يُعتمد حسابك البنكي", $"السبب: {bank.ReviewNote}. صحّح البيانات من محفظتك وأعد الحفظ.");
        await db.SaveChangesAsync(ct);
        await notifications.FlushOutboundAsync(ct);
    }
}
