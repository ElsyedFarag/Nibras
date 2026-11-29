using MediatR;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Bookings;
using Nibras.Application.Common;
using Nibras.Domain.Common;
using Nibras.Domain.Payments;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Payments;

/// <summary>
/// إيصال دفع لحجز مدفوع، يقرؤه الدافع (صاحب الحجز) فقط. إيصال وليس فاتورة ضريبية:
/// لا يحمل رقمًا ضريبيًا ولا يُصدَر وفق متطلبات هيئة الزكاة والضريبة (الفوترة الإلكترونية مرحلة لاحقة).
/// </summary>
public sealed record ReceiptDto(
    string ReceiptNumber, DateTime IssuedAtUtc, Guid BookingId, string PayerName, string TeacherName,
    string SubjectNameAr, LessonMode Mode, DateTime LessonStartUtc, DateTime LessonEndUtc,
    decimal Amount, decimal RefundedAmount, decimal NetAmount, string Currency, string PaymentStatus, string Notice);

public sealed record BookingReceiptQuery(Guid BookingId) : IRequest<ReceiptDto>;

internal sealed class BookingReceiptHandler(IAppDbContext db, ICurrentUser current) : IRequestHandler<BookingReceiptQuery, ReceiptDto>
{
    public const string NoticeText = "هذا إيصال دفع وليس فاتورة ضريبية.";

    public async Task<ReceiptDto> Handle(BookingReceiptQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var b = await BookingGuard.LoadForStudentAsync(db, q.BookingId, userId, ct);

        var paidStates = new[] { PaymentStatus.Succeeded, PaymentStatus.PartiallyRefunded, PaymentStatus.Refunded };
        var p = await db.Payments.AsNoTracking()
            .Where(x => x.BookingId == b.Id && !x.IsDuplicate && paidStates.Contains(x.Status))
            .OrderBy(x => x.PaidAtUtc).FirstOrDefaultAsync(ct)
            ?? throw AppException.Validation("booking", "لا يوجد إيصال: لم يتم دفع هذا الحجز بعد.");

        var payer = await db.UserProfiles.AsNoTracking().Where(u => u.UserId == userId).Select(u => u.FullName).FirstOrDefaultAsync(ct) ?? "";
        var teacher = await db.TeacherProfiles.AsNoTracking().Where(t => t.UserId == b.TeacherId).Select(t => t.DisplayName).FirstOrDefaultAsync(ct) ?? "";
        var subject = await db.Subjects.AsNoTracking().Where(s => s.Id == b.SubjectId).Select(s => s.NameAr).FirstOrDefaultAsync(ct) ?? "";

        var issued = DateTime.SpecifyKind(p.PaidAtUtc ?? p.CreatedAtUtc, DateTimeKind.Utc);
        var number = $"NR-{issued:yyyyMMdd}-{p.Id.ToString("N")[..8].ToUpperInvariant()}";
        var net = Money.Round(p.Amount - p.RefundedAmount);
        return new ReceiptDto(number, issued, b.Id, payer, teacher, subject, b.Mode,
            DateTime.SpecifyKind(b.StartUtc, DateTimeKind.Utc), DateTime.SpecifyKind(b.EndUtc, DateTimeKind.Utc),
            p.Amount, p.RefundedAmount, net, p.Currency, p.Status.ToString(), NoticeText);
    }
}
