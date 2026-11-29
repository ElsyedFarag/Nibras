using System.Security.Cryptography;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Teachers;

/// <summary>نوع الملف يُحدَّد من البايتات الأولى (Magic bytes) لا من اسم الملف أو ترويسة العميل.</summary>
internal static class FileSniffer
{
    public static string? DetectContentType(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 5 && b[0] == 0x25 && b[1] == 0x50 && b[2] == 0x44 && b[3] == 0x46 && b[4] == 0x2D) return "application/pdf";
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 &&
            b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A) return "image/png";
        return null;
    }
}

public sealed record UploadTeacherDocumentCommand(TeacherDocumentType DocumentType, byte[] Content) : IRequest<DocumentDto>;

internal sealed class UploadTeacherDocumentHandler(
    IAppDbContext db, ICurrentUser current, IFileStorage storage, IFileScanner scanner,
    IOptions<TeacherRules> rules, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<UploadTeacherDocumentCommand, DocumentDto>
{
    public async Task<DocumentDto> Handle(UploadTeacherDocumentCommand c, CancellationToken ct)
    {
        var profile = await TeacherGuard.LoadAsync(db, current, ct);
        if (profile.VerificationStatus == TeacherVerificationStatus.Suspended) throw TeacherGuard.Locked(profile);

        var r = rules.Value;
        if (!Enum.IsDefined(c.DocumentType)) throw AppException.Validation("documentType", "نوع المستند غير صالح.");
        if (c.Content.Length == 0) throw AppException.Validation("file", "الملف فارغ.");
        if (c.Content.LongLength > r.MaxDocumentBytes)
            throw AppException.Validation("file", $"حجم الملف يتجاوز {r.MaxDocumentBytes / (1024 * 1024)}MB.");

        var contentType = FileSniffer.DetectContentType(c.Content)
                          ?? throw AppException.Validation("file", "نوع الملف غير مدعوم. المسموح: PDF أو JPG أو PNG.");

        if (await db.TeacherDocuments.CountAsync(d => d.TeacherId == profile.UserId, ct) >= r.MaxDocuments)
            throw AppException.Validation("file", $"بلغت الحد الأقصى ({r.MaxDocuments}) من المستندات.");

        await using var scanStream = new MemoryStream(c.Content, writable: false);
        var scan = await scanner.ScanAsync(scanStream, contentType, ct);
        if (scan.Status != FileScanStatus.Clean)
            throw AppException.Validation("file", "تعذّر قبول الملف بعد الفحص.");

        var now = clock.GetUtcNow().UtcDateTime;
        string key;
        await using (var saveStream = new MemoryStream(c.Content, writable: false))
            key = await storage.SaveAsync(saveStream, ct);

        try
        {
            var file = new StoredFile
            {
                StorageKey = key, ContentType = contentType, Size = c.Content.LongLength,
                Sha256 = Convert.ToHexString(SHA256.HashData(c.Content)),
                ScanStatus = scan.Status, CreatedAtUtc = now
            };
            var doc = new TeacherDocument
            {
                TeacherId = profile.UserId, DocumentType = c.DocumentType, FileId = file.Id, UploadedAtUtc = now
            };
            db.StoredFiles.Add(file);
            db.TeacherDocuments.Add(doc);
            audit.Log("teacher_document.uploaded", nameof(TeacherDocument), doc.Id.ToString(),
                after: new { c.DocumentType, file.ContentType, file.Size, file.Sha256 });
            await db.SaveChangesAsync(ct);

            return new DocumentDto(doc.Id, doc.DocumentType, doc.Status, doc.UploadedAtUtc, null);
        }
        catch
        {
            await storage.DeleteAsync(key, CancellationToken.None); // لا ملفات يتيمة عند فشل الحفظ
            throw;
        }
    }
}

public sealed record ListMyDocumentsQuery : IRequest<IReadOnlyList<DocumentDto>>;

internal sealed class ListMyDocumentsHandler(IAppDbContext db, ICurrentUser current)
    : IRequestHandler<ListMyDocumentsQuery, IReadOnlyList<DocumentDto>>
{
    public async Task<IReadOnlyList<DocumentDto>> Handle(ListMyDocumentsQuery q, CancellationToken ct)
    {
        var profile = await TeacherGuard.LoadAsync(db, current, ct);
        return await TeacherViews.DocumentsAsync(db, profile.UserId, ct);
    }
}

// ───────────────────────── رابط مؤقت موقّع + تنزيل (FR-TCH-04، القسم 12.1) ─────────────────────────

public sealed record DocumentUrlDto(string Url, DateTime ExpiresAtUtc);

public sealed record IssueDocumentUrlCommand(Guid DocumentId) : IRequest<DocumentUrlDto>;

internal sealed class IssueDocumentUrlHandler(
    IAppDbContext db, ICurrentUser current, IFileUrlSigner signer, IOptions<TeacherRules> rules,
    IAuditLogger audit, TimeProvider clock) : IRequestHandler<IssueDocumentUrlCommand, DocumentUrlDto>
{
    public async Task<DocumentUrlDto> Handle(IssueDocumentUrlCommand c, CancellationToken ct)
    {
        var reviewerId = current.UserId ?? throw AppException.Unauthenticated();
        var doc = await db.TeacherDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.Id == c.DocumentId, ct)
                  ?? throw AppException.NotFound();

        var expires = clock.GetUtcNow().UtcDateTime.AddMinutes(rules.Value.DocumentUrlTtlMinutes);
        var token = signer.CreateToken(doc.Id, reviewerId, expires);

        // تسجيل كل اطلاع (القسم 12.1)
        audit.Log("teacher_document.url_issued", nameof(TeacherDocument), doc.Id.ToString(), after: new { doc.TeacherId, expires });
        await db.SaveChangesAsync(ct);

        return new DocumentUrlDto($"/api/v1/files/documents/{token}", expires);
    }
}

public sealed record DownloadedFile(Stream Content, string ContentType);

public sealed record DownloadDocumentQuery(string Token) : IRequest<DownloadedFile>;

internal sealed class DownloadDocumentHandler(
    IAppDbContext db, IFileUrlSigner signer, IFileStorage storage, IAuditLogger audit, TimeProvider clock)
    : IRequestHandler<DownloadDocumentQuery, DownloadedFile>
{
    public async Task<DownloadedFile> Handle(DownloadDocumentQuery q, CancellationToken ct)
    {
        // الرابط المنتهي أو المعدَّل لا يكشف شيئًا: 404 موحّد
        if (!signer.TryValidate(q.Token, clock.GetUtcNow().UtcDateTime, out var docId, out var issuedTo))
            throw AppException.NotFound();

        var row = await (from d in db.TeacherDocuments.AsNoTracking()
                         join f in db.StoredFiles.AsNoTracking() on d.FileId equals f.Id
                         where d.Id == docId
                         select new { d.Id, d.TeacherId, f.StorageKey, f.ContentType, f.ScanStatus })
            .FirstOrDefaultAsync(ct) ?? throw AppException.NotFound();

        if (row.ScanStatus != FileScanStatus.Clean) throw AppException.NotFound();

        audit.Log("teacher_document.downloaded", nameof(TeacherDocument), row.Id.ToString(),
            after: new { row.TeacherId }, actorId: issuedTo);
        await db.SaveChangesAsync(ct);

        var stream = await storage.OpenReadAsync(row.StorageKey, ct);
        return new DownloadedFile(stream, row.ContentType);
    }
}
