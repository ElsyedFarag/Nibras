using System.Globalization;
using System.Text;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Bookings;
using Nibras.Application.Common;
using Nibras.Application.Payments;
using Nibras.Domain.Payments;

namespace Nibras.Application.Admin;

public enum ReportGroupBy { Day = 1, Teacher = 2, Subject = 3, City = 4, Mode = 5 }

public sealed record ReportRowDto(string Key, string Label, int Bookings, decimal CommissionRecognized, decimal CommissionReversed, decimal CommissionNet);

/// <summary>
/// تقرير عمولة المنصة (FR-ADM-06). مصدر الأرقام قيود حساب إيراد العمولة (4100) في دفتر الأستاذ نفسه، فالمجاميع تطابقه:
/// الصفوف تقسيم كامل لقيود الفترة، وما لا يرتبط بحجز يظهر في صف «غير منسوب».
/// </summary>
public sealed record CommissionReportDto(
    DateTime FromUtc, DateTime ToUtc, ReportGroupBy GroupBy, IReadOnlyList<ReportRowDto> Rows,
    decimal TotalRecognized, decimal TotalReversed, decimal TotalNet, decimal LedgerNet, bool MatchesLedger);

public sealed record GetCommissionReportQuery(DateOnly? From, DateOnly? To, ReportGroupBy GroupBy) : IRequest<CommissionReportDto>;

public sealed class GetCommissionReportValidator : AbstractValidator<GetCommissionReportQuery>
{
    public GetCommissionReportValidator()
    {
        RuleFor(x => x.GroupBy).IsInEnum();
        RuleFor(x => x).Must(x => x.From is null || x.To is null || x.To >= x.From)
            .WithMessage("نهاية الفترة يجب ألا تسبق بدايتها.").OverridePropertyName("to");
    }
}

internal sealed class GetCommissionReportHandler(IAppDbContext db, TimeProvider clock) : IRequestHandler<GetCommissionReportQuery, CommissionReportDto>
{
    private const string Unattributed = "unattributed";

    public async Task<CommissionReportDto> Handle(GetCommissionReportQuery q, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var toDate = q.To ?? Riyadh.TodayLocal(now);
        var fromDate = q.From ?? toDate.AddDays(-29);
        if (toDate.DayNumber - fromDate.DayNumber > 366) throw AppException.Validation("from", "الفترة القصوى سنة واحدة.");

        // الفترة بأيام الرياض: من بداية يوم البداية إلى بداية اليوم التالي لنهاية الفترة
        var from = Riyadh.ToUtc(fromDate, TimeOnly.MinValue);
        var to = Riyadh.ToUtc(toDate.AddDays(1), TimeOnly.MinValue);

        var accountId = await db.LedgerAccounts.AsNoTracking().Where(a => a.Code == LedgerCodes.CommissionRevenue).Select(a => a.Id).FirstAsync(ct);
        var entries = await db.LedgerEntries.AsNoTracking()
            .Where(e => e.AccountId == accountId && e.CreatedAtUtc >= from && e.CreatedAtUtc < to)
            .Select(e => new { e.BookingId, e.Debit, e.Credit, e.CreatedAtUtc }).ToListAsync(ct);

        var bookingIds = entries.Where(e => e.BookingId != null).Select(e => e.BookingId!.Value).Distinct().ToList();
        var bookings = await db.Bookings.AsNoTracking().Where(b => bookingIds.Contains(b.Id))
            .Select(b => new { b.Id, b.TeacherId, b.SubjectId, b.Mode, b.AddressId }).ToDictionaryAsync(b => b.Id, ct);

        var subjects = q.GroupBy == ReportGroupBy.Subject
            ? await db.Subjects.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.NameAr, ct) : new();
        var addressCity = new Dictionary<Guid, int>();
        var cities = new Dictionary<int, string>();
        if (q.GroupBy == ReportGroupBy.City)
        {
            var addrIds = bookings.Values.Where(b => b.AddressId != null).Select(b => b.AddressId!.Value).Distinct().ToList();
            addressCity = await db.StudentAddresses.AsNoTracking().Where(a => addrIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.CityId, ct);
            cities = await db.Cities.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.NameAr, ct);
        }

        (string Key, string Label) KeyOf(Guid? bookingId, DateTime at)
        {
            if (q.GroupBy == ReportGroupBy.Day)
            {
                var d = Riyadh.TodayLocal(DateTime.SpecifyKind(at, DateTimeKind.Utc)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                return (d, d);
            }
            if (bookingId is not Guid id || !bookings.TryGetValue(id, out var b)) return (Unattributed, "غير منسوب");
            return q.GroupBy switch
            {
                ReportGroupBy.Teacher => (b.TeacherId.ToString(), b.TeacherId.ToString()),
                ReportGroupBy.Subject => (b.SubjectId.ToString(CultureInfo.InvariantCulture), subjects.GetValueOrDefault(b.SubjectId, "—")),
                ReportGroupBy.Mode => (b.Mode.ToString(), b.Mode.ToString()),
                // المدينة معروفة للدروس المنزلية فقط (من عنوان الطالب)؛ الأونلاين بلا مدينة
                _ => b.AddressId is Guid a && addressCity.TryGetValue(a, out var cityId)
                    ? (cityId.ToString(CultureInfo.InvariantCulture), cities.GetValueOrDefault(cityId, "—"))
                    : ("online", "أونلاين (بلا مدينة)")
            };
        }

        var rows = entries.GroupBy(e => KeyOf(e.BookingId, e.CreatedAtUtc))
            .Select(g => new ReportRowDto(g.Key.Key, g.Key.Label, g.Where(e => e.BookingId != null).Select(e => e.BookingId).Distinct().Count(),
                g.Sum(e => e.Credit), g.Sum(e => e.Debit), g.Sum(e => e.Credit) - g.Sum(e => e.Debit)))
            .OrderByDescending(r => r.CommissionNet).ThenBy(r => r.Key, StringComparer.Ordinal).ToList();

        var recognized = rows.Sum(r => r.CommissionRecognized);
        var reversed = rows.Sum(r => r.CommissionReversed);
        var ledgerNet = entries.Sum(e => e.Credit) - entries.Sum(e => e.Debit);
        return new CommissionReportDto(from, to, q.GroupBy, rows, recognized, reversed, recognized - reversed, ledgerNet, recognized - reversed == ledgerNet);
    }
}

/// <summary>كتابة CSV آمنة: تحييد الخلايا التي تبدأ بمحارف صيغ الجداول، وUTF-8 مع BOM ليفتح العربي سليمًا في Excel.</summary>
public static class CsvWriter
{
    public static byte[] Write(IEnumerable<string> header, IEnumerable<IEnumerable<string>> rows)
    {
        var sb = new StringBuilder();
        sb.AppendJoin(',', header.Select(Cell)).Append("\r\n");
        foreach (var r in rows) sb.AppendJoin(',', r.Select(Cell)).Append("\r\n");
        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
    }

    public static string Cell(string v)
    {
        if (v.Length > 0 && "=+-@\t\r".Contains(v[0])) v = "'" + v;
        return v.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }

    public static byte[] ForCommissionReport(CommissionReportDto r) => Write(
        ["key", "label", "bookings", "commission_recognized", "commission_reversed", "commission_net"],
        r.Rows.Select(x => (IEnumerable<string>)
        [
            x.Key, x.Label, x.Bookings.ToString(CultureInfo.InvariantCulture), F(x.CommissionRecognized), F(x.CommissionReversed), F(x.CommissionNet)
        ]).Append(["TOTAL", "", "", F(r.TotalRecognized), F(r.TotalReversed), F(r.TotalNet)]));

    public static byte[] ForTeacherEarnings(EarningsDto e) => Write(
        ["booking_id", "recognized_date_riyadh", "kind", "state", "amount_sar"],
        e.Items.Select(i => (IEnumerable<string>)
        [
            i.BookingId.ToString(), Riyadh.ToLocal(i.RecognizedAtUtc).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            i.Kind.ToString(), i.State, F(i.Amount)
        ]).Append(["TOTAL", "", "", "", F(e.Items.Sum(x => x.Amount))]));

    private static string F(decimal d) => d.ToString("0.00", CultureInfo.InvariantCulture);
}

// ───────────────────────── تصدير CSV للحجوزات والمدفوعات (FR-ADM-05) ─────────────────────────

public enum ExportKind { Bookings = 1, Payments = 2 }

public sealed record CsvExport(byte[] Content, string FileName, int Rows, bool Truncated);

public sealed record ExportCsvQuery(ExportKind Kind, DateOnly? From, DateOnly? To) : IRequest<CsvExport>;

public sealed class ExportCsvValidator : AbstractValidator<ExportCsvQuery>
{
    public ExportCsvValidator()
    {
        RuleFor(x => x.Kind).IsInEnum();
        RuleFor(x => x).Must(x => x.From is null || x.To is null || x.To >= x.From)
            .WithMessage("نهاية الفترة يجب ألا تسبق بدايتها.").OverridePropertyName("to");
    }
}

/// <summary>
/// تصدير تشغيلي بلا أسماء ولا بيانات اتصال ولا عناوين ولا مراجع المزود: معرّفات وحالات ومبالغ فقط.
/// الفترة بأيام الرياض (الافتراضي آخر 30 يومًا، حد أقصى سنة)، وحد الصفوف 10000 مع إشارة الاقتطاع.
/// كل تصدير يُسجَّل في سجل التدقيق.
/// </summary>
internal sealed class ExportCsvHandler(IAppDbContext db, ICurrentUser current, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<ExportCsvQuery, CsvExport>
{
    public const int MaxRows = 10_000;

    public async Task<CsvExport> Handle(ExportCsvQuery q, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var toDate = q.To ?? Riyadh.TodayLocal(now);
        var fromDate = q.From ?? toDate.AddDays(-29);
        if (toDate.DayNumber - fromDate.DayNumber > 366) throw AppException.Validation("from", "الفترة القصوى سنة واحدة.");
        var from = Riyadh.ToUtc(fromDate, TimeOnly.MinValue);
        var to = Riyadh.ToUtc(toDate.AddDays(1), TimeOnly.MinValue);

        string[] header;
        List<IEnumerable<string>> rows;
        bool truncated;

        if (q.Kind == ExportKind.Bookings)
        {
            var data = await db.Bookings.AsNoTracking().Where(b => b.CreatedAtUtc >= from && b.CreatedAtUtc < to)
                .OrderBy(b => b.CreatedAtUtc).ThenBy(b => b.Id).Take(MaxRows + 1).ToListAsync(ct);
            truncated = data.Count > MaxRows;
            header = ["booking_id", "status", "mode", "created_utc", "start_utc", "end_utc", "student_id", "teacher_id",
                "lesson_price", "travel_fee", "currency", "commission_snapshot", "teacher_amount_snapshot", "refund_amount"];
            rows = data.Take(MaxRows).Select(b => (IEnumerable<string>)
            [
                b.Id.ToString(), b.Status.ToString(), b.Mode.ToString(), Iso(b.CreatedAtUtc), Iso(b.StartUtc), Iso(b.EndUtc),
                b.StudentId.ToString(), b.TeacherId.ToString(), M(b.PriceSnapshot), M(b.TravelFeeSnapshot), b.Currency,
                M(b.CommissionAmountSnapshot), M(b.TeacherAmountSnapshot), M(b.RefundAmount)
            ]).ToList();
        }
        else
        {
            var data = await db.Payments.AsNoTracking().Where(p => p.CreatedAtUtc >= from && p.CreatedAtUtc < to)
                .OrderBy(p => p.CreatedAtUtc).ThenBy(p => p.Id).Take(MaxRows + 1).ToListAsync(ct);
            truncated = data.Count > MaxRows;
            header = ["payment_id", "booking_id", "provider", "status", "amount", "currency", "refunded_amount",
                "created_utc", "paid_utc", "is_duplicate", "needs_review"];
            rows = data.Take(MaxRows).Select(p => (IEnumerable<string>)
            [
                p.Id.ToString(), p.BookingId.ToString(), p.Provider, p.Status.ToString(), M(p.Amount), p.Currency, M(p.RefundedAmount),
                Iso(p.CreatedAtUtc), Iso(p.PaidAtUtc), p.IsDuplicate ? "true" : "false", p.NeedsReview ? "true" : "false"
            ]).ToList();
        }

        audit.Log("report.exported", "Report", q.Kind.ToString(), actorId: current.UserId,
            after: new { q.Kind, From = fromDate, To = toDate, Rows = rows.Count, truncated });
        await db.SaveChangesAsync(ct);

        var name = $"{q.Kind.ToString().ToLowerInvariant()}-{fromDate:yyyyMMdd}-{toDate:yyyyMMdd}.csv";
        return new CsvExport(CsvWriter.Write(header, rows), name, rows.Count, truncated);
    }

    private static string Iso(DateTime? d) => d is null ? "" : DateTime.SpecifyKind(d.Value, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
    private static string M(decimal? d) => d is null ? "" : d.Value.ToString("0.00", CultureInfo.InvariantCulture);
}
