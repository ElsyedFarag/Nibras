using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Common;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Teachers;

public sealed record OfferInput(int SubjectId, int StageId, LessonMode Mode, decimal Price, int DurationMinutes);
public sealed record ServiceAreaInput(int DistrictId, decimal TravelFee, bool IsActive);

/// <summary>التعديلات الجوهرية المقترحة بانتظار المراجعة (FR-TCH-07). الحقل الفارغ = بلا تغيير.</summary>
public sealed class TeacherChangePayload
{
    public string? LegalName { get; set; }
    public string? Qualification { get; set; }
    public List<OfferInput>? Offers { get; set; }

    public bool IsEmpty => LegalName is null && Qualification is null && Offers is null;
}

public sealed record OfferDto(
    Guid Id, int SubjectId, string SubjectNameAr, int StageId, string StageNameAr,
    LessonMode Mode, decimal Price, string Currency, int DurationMinutes);

public sealed record ServiceAreaDto(int CityId, int DistrictId, string DistrictNameAr, decimal TravelFee, bool IsActive);

public sealed record DocumentDto(
    Guid Id, TeacherDocumentType DocumentType, DocumentReviewStatus Status, DateTime UploadedAtUtc, string? RejectionReason);

public sealed record PendingChangeDto(Guid Id, TeacherChangePayload Payload, DateTime CreatedAtUtc);

public sealed record MyTeacherProfileDto(
    Guid UserId, string DisplayName, string LegalName, string Bio, string Experience, string Qualification,
    IReadOnlyList<string> Languages, LessonMode LessonModes,
    TeacherVerificationStatus Status, bool IsPublished, string? StatusReason,
    IReadOnlyList<OfferDto> Offers, IReadOnlyList<ServiceAreaDto> ServiceAreas, IReadOnlyList<DocumentDto> Documents,
    PendingChangeDto? PendingChange, IReadOnlyList<string> SubmitBlockers);

internal static class TeacherViews
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Serialize(TeacherChangePayload p) => JsonSerializer.Serialize(p, Json);

    public static TeacherChangePayload Deserialize(string json) =>
        JsonSerializer.Deserialize<TeacherChangePayload>(json, Json) ?? new TeacherChangePayload();

    public static string[] SplitLanguages(string csv) =>
        csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static async Task<List<OfferDto>> OffersAsync(IAppDbContext db, Guid teacherId, CancellationToken ct) =>
        await (from o in db.TeacherSubjects.AsNoTracking()
               where o.TeacherId == teacherId
               join s in db.Subjects.AsNoTracking() on o.SubjectId equals s.Id
               join g in db.EducationStages.AsNoTracking() on o.StageId equals g.Id
               orderby s.NameAr, g.SortOrder, o.Mode
               select new OfferDto(o.Id, s.Id, s.NameAr, g.Id, g.NameAr, o.Mode, o.Price, Money.Sar, o.DurationMinutes))
            .ToListAsync(ct);

    public static async Task<List<ServiceAreaDto>> AreasAsync(IAppDbContext db, Guid teacherId, bool activeOnly, CancellationToken ct) =>
        await (from a in db.TeacherServiceAreas.AsNoTracking()
               where a.TeacherId == teacherId && (!activeOnly || a.IsActive)
               join d in db.Districts.AsNoTracking() on a.DistrictId equals d.Id
               orderby d.NameAr
               select new ServiceAreaDto(a.CityId, a.DistrictId, d.NameAr, a.TravelFee, a.IsActive))
            .ToListAsync(ct);

    public static async Task<List<DocumentDto>> DocumentsAsync(IAppDbContext db, Guid teacherId, CancellationToken ct) =>
        await db.TeacherDocuments.AsNoTracking()
            .Where(d => d.TeacherId == teacherId)
            .OrderByDescending(d => d.UploadedAtUtc)
            .Select(d => new DocumentDto(d.Id, d.DocumentType, d.Status, d.UploadedAtUtc, d.RejectionReason))
            .ToListAsync(ct);

    public static async Task<TeacherChangeRequest?> PendingChangeAsync(IAppDbContext db, Guid teacherId, CancellationToken ct) =>
        await db.TeacherChangeRequests
            .FirstOrDefaultAsync(c => c.TeacherId == teacherId && c.Status == ChangeRequestStatus.Pending, ct);

    public static async Task<MyTeacherProfileDto> BuildMineAsync(IAppDbContext db, TeacherProfile p, CancellationToken ct)
    {
        var offers = await OffersAsync(db, p.UserId, ct);
        var areas = await AreasAsync(db, p.UserId, activeOnly: false, ct);
        var docs = await DocumentsAsync(db, p.UserId, ct);
        var change = await PendingChangeAsync(db, p.UserId, ct);
        var blockers = await SubmissionChecker.BlockersAsync(db, p, ct);

        return new MyTeacherProfileDto(
            p.UserId, p.DisplayName, p.LegalName, p.Bio, p.Experience, p.Qualification,
            SplitLanguages(p.Languages), p.LessonModes, p.VerificationStatus, p.IsPublished, p.StatusReason,
            offers, areas, docs,
            change is null ? null : new PendingChangeDto(change.Id, Deserialize(change.PayloadJson), change.CreatedAtUtc),
            blockers);
    }
}

/// <summary>شروط إرسال الملف للمراجعة (FR-TCH-01/02/04 + سياسة التحقق في القسم 5).</summary>
internal static class SubmissionChecker
{
    public static async Task<List<string>> BlockersAsync(IAppDbContext db, TeacherProfile p, CancellationToken ct)
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(p.DisplayName)) missing.Add("الاسم الظاهر");
        if (string.IsNullOrWhiteSpace(p.LegalName)) missing.Add("الاسم القانوني");
        if (string.IsNullOrWhiteSpace(p.Bio)) missing.Add("النبذة");
        if (string.IsNullOrWhiteSpace(p.Qualification)) missing.Add("المؤهل");
        if (p.LessonModes == LessonMode.None) missing.Add("نمط التدريس");

        if (!await db.TeacherSubjects.AnyAsync(o => o.TeacherId == p.UserId, ct))
            missing.Add("مادة ومرحلة وسعر واحد على الأقل");

        // مستندات صالحة = غير مرفوضة وفُحصت بنجاح
        var types = await (from d in db.TeacherDocuments.AsNoTracking()
                           join f in db.StoredFiles.AsNoTracking() on d.FileId equals f.Id
                           where d.TeacherId == p.UserId
                                 && d.Status != DocumentReviewStatus.Rejected
                                 && f.ScanStatus == FileScanStatus.Clean
                           select d.DocumentType).Distinct().ToListAsync(ct);

        if (!types.Contains(TeacherDocumentType.NationalIdOrIqama)) missing.Add("مستند الهوية الوطنية أو الإقامة");
        if (!types.Contains(TeacherDocumentType.Qualification)) missing.Add("مستند المؤهل العلمي");

        if (p.LessonModes.HasFlag(LessonMode.Home))
        {
            if (!types.Contains(TeacherDocumentType.CriminalRecord))
                missing.Add("صحيفة الحالة الجنائية (للدروس المنزلية)");
            if (!await db.TeacherServiceAreas.AnyAsync(a => a.TeacherId == p.UserId && a.IsActive, ct))
                missing.Add("حي واحد على الأقل للدروس المنزلية");
        }

        return missing;
    }
}

internal static class OfferRules
{
    public static async Task ValidateAsync(
        IAppDbContext db, TeacherRules rules, LessonMode teacherModes, IReadOnlyList<OfferInput> offers, CancellationToken ct)
    {
        if (offers.Count > rules.MaxOffers)
            throw AppException.Validation("offers", $"الحد الأقصى {rules.MaxOffers} عرضًا.");

        foreach (var o in offers)
        {
            if (o.Mode is not (LessonMode.Home or LessonMode.Online or LessonMode.Both))
                throw AppException.Validation("offers", "نمط الدرس غير صالح.");

            if ((o.Mode & ~teacherModes) != 0)
                throw AppException.Validation("offers", "نمط العرض يتجاوز أنماط التدريس المفعّلة في ملفك.");

            if (o.Price < rules.MinPrice || o.Price > rules.MaxPrice || Money.Round(o.Price) != o.Price)
                throw AppException.Validation("offers",
                    $"السعر يجب أن يكون بين {rules.MinPrice:0.##} و{rules.MaxPrice:0.##} ر.س بخانتين عشريتين كحد أقصى.");

            if (!rules.AllowedDurationsMinutes.Contains(o.DurationMinutes))
                throw AppException.Validation("offers",
                    "مدة الحصة غير مسموحة. المسموح: " + string.Join("، ", rules.AllowedDurationsMinutes) + " دقيقة.");
        }

        if (offers.GroupBy(o => (o.SubjectId, o.StageId, o.Mode)).Any(g => g.Count() > 1))
            throw AppException.Validation("offers", "عرض مكرر لنفس المادة والمرحلة والنمط.");

        var subjectIds = offers.Select(o => o.SubjectId).Distinct().ToList();
        var stageIds = offers.Select(o => o.StageId).Distinct().ToList();

        var okSubjects = await db.Subjects.CountAsync(s => subjectIds.Contains(s.Id) && s.IsActive, ct);
        var okStages = await db.EducationStages.CountAsync(s => stageIds.Contains(s.Id) && s.IsActive, ct);
        if (okSubjects != subjectIds.Count) throw AppException.Validation("offers", "مادة غير موجودة أو غير مفعّلة.");
        if (okStages != stageIds.Count) throw AppException.Validation("offers", "مرحلة غير موجودة أو غير مفعّلة.");
    }

    public static async Task ReplaceAsync(IAppDbContext db, Guid teacherId, IReadOnlyList<OfferInput> offers, CancellationToken ct)
    {
        var existing = await db.TeacherSubjects.Where(o => o.TeacherId == teacherId).ToListAsync(ct);
        db.TeacherSubjects.RemoveRange(existing);
        foreach (var o in offers)
        {
            db.TeacherSubjects.Add(new TeacherSubject
            {
                TeacherId = teacherId, SubjectId = o.SubjectId, StageId = o.StageId,
                Mode = o.Mode, Price = o.Price, DurationMinutes = o.DurationMinutes
            });
        }
    }
}
