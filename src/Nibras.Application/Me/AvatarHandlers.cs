using System.Security.Cryptography;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Abstractions;
using Nibras.Application.Common;
using Nibras.Application.Teachers;
using Nibras.Domain.Identity;
using Nibras.Domain.Teachers;

namespace Nibras.Application.Me;

/// <summary>صورة الملف الشخصي: JPG أو PNG فقط، حتى 2MB، تُخزَّن في التخزين الخاص نفسه ولا يُكشف مفتاحها.</summary>
public static class AvatarRules
{
    public const long MaxBytes = 2 * 1024 * 1024;
}

public sealed record UploadAvatarCommand(byte[] Content) : IRequest<ProfileDto>;

internal sealed class UploadAvatarHandler(
    IAppDbContext db, IMediator mediator, ICurrentUser current, IFileStorage storage, IFileScanner scanner,
    IAuditLogger audit, TimeProvider clock) : IRequestHandler<UploadAvatarCommand, ProfileDto>
{
    public async Task<ProfileDto> Handle(UploadAvatarCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var profile = await db.UserProfiles.FirstOrDefaultAsync(p => p.UserId == userId, ct) ?? throw AppException.NotFound();

        if (c.Content.Length == 0) throw AppException.Validation("file", "الملف فارغ.");
        if (c.Content.LongLength > AvatarRules.MaxBytes) throw AppException.Validation("file", "حجم الصورة يتجاوز 2MB.");
        var contentType = FileSniffer.DetectContentType(c.Content);
        if (contentType is not ("image/jpeg" or "image/png"))
            throw AppException.Validation("file", "نوع الصورة غير مدعوم. المسموح: JPG أو PNG.");

        await using (var scanStream = new MemoryStream(c.Content, writable: false))
        {
            var scan = await scanner.ScanAsync(scanStream, contentType, ct);
            if (scan.Status != FileScanStatus.Clean) throw AppException.Validation("file", "تعذّر قبول الصورة بعد الفحص.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        string key;
        await using (var save = new MemoryStream(c.Content, writable: false))
            key = await storage.SaveAsync(save, ct);

        string? oldKey = null;
        try
        {
            if (profile.AvatarFileId is Guid oldId)
            {
                var old = await db.StoredFiles.FirstOrDefaultAsync(f => f.Id == oldId, ct);
                if (old != null) { oldKey = old.StorageKey; db.StoredFiles.Remove(old); }
            }
            var file = new StoredFile
            {
                StorageKey = key, ContentType = contentType, Size = c.Content.LongLength,
                Sha256 = Convert.ToHexString(SHA256.HashData(c.Content)), ScanStatus = FileScanStatus.Clean, CreatedAtUtc = now
            };
            db.StoredFiles.Add(file);
            profile.AvatarFileId = file.Id;
            profile.AvatarUpdatedAtUtc = now;
            audit.Log("profile.avatar_set", nameof(UserProfile), userId.ToString(), after: new { file.ContentType, file.Size });
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            await storage.DeleteAsync(key, CancellationToken.None);
            throw;
        }
        if (oldKey != null) await storage.DeleteAsync(oldKey, CancellationToken.None);

        return await mediator.Send(new GetProfileQuery(), ct);
    }
}

/// <summary>يتحكم المستخدم في ظهور صورته بجانب تقييماته العلنية.</summary>
public sealed record SetAvatarInReviewsCommand(bool Show) : IRequest<ProfileDto>;

internal sealed class SetAvatarInReviewsHandler(IAppDbContext db, IMediator mediator, ICurrentUser current, IAuditLogger audit)
    : IRequestHandler<SetAvatarInReviewsCommand, ProfileDto>
{
    public async Task<ProfileDto> Handle(SetAvatarInReviewsCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var profile = await db.UserProfiles.FirstOrDefaultAsync(p => p.UserId == userId, ct) ?? throw AppException.NotFound();
        if (profile.ShowAvatarInReviews != c.Show)
        {
            profile.ShowAvatarInReviews = c.Show;
            audit.Log("profile.avatar_reviews_visibility", nameof(UserProfile), userId.ToString(), after: new { c.Show });
            await db.SaveChangesAsync(ct);
        }
        return await mediator.Send(new GetProfileQuery(), ct);
    }
}

public sealed record DeleteAvatarCommand : IRequest<ProfileDto>;

internal sealed class DeleteAvatarHandler(
    IAppDbContext db, IMediator mediator, ICurrentUser current, IFileStorage storage, IAuditLogger audit)
    : IRequestHandler<DeleteAvatarCommand, ProfileDto>
{
    public async Task<ProfileDto> Handle(DeleteAvatarCommand c, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        var profile = await db.UserProfiles.FirstOrDefaultAsync(p => p.UserId == userId, ct) ?? throw AppException.NotFound();
        if (profile.AvatarFileId is Guid id)
        {
            var file = await db.StoredFiles.FirstOrDefaultAsync(f => f.Id == id, ct);
            profile.AvatarFileId = null;
            profile.AvatarUpdatedAtUtc = null;
            if (file != null) db.StoredFiles.Remove(file);
            audit.Log("profile.avatar_removed", nameof(UserProfile), userId.ToString());
            await db.SaveChangesAsync(ct);
            if (file != null) await storage.DeleteAsync(file.StorageKey, CancellationToken.None);
        }
        return await mediator.Send(new GetProfileQuery(), ct);
    }
}

/// <summary>صورتي أنا (تتطلب مصادقة). 404 إن لم توجد.</summary>
public sealed record GetMyAvatarQuery : IRequest<DownloadedFile>;

/// <summary>صورة مدرس منشور ومعتمد فقط (عامة كبقية ملفه العام). غير ذلك = 404 موحّد.</summary>
public sealed record GetTeacherAvatarQuery(Guid TeacherId) : IRequest<DownloadedFile>;

/// <summary>صورة كاتب تقييم ظاهر لمدرس منشور. تُقدَّم عبر رقم التقييم فلا يُكشف رقم حساب الكاتب.</summary>
public sealed record GetReviewAuthorAvatarQuery(Guid ReviewId) : IRequest<DownloadedFile>;

internal sealed class AvatarReadHandlers(IAppDbContext db, ICurrentUser current, IFileStorage storage)
    : IRequestHandler<GetMyAvatarQuery, DownloadedFile>, IRequestHandler<GetTeacherAvatarQuery, DownloadedFile>,
      IRequestHandler<GetReviewAuthorAvatarQuery, DownloadedFile>
{
    public async Task<DownloadedFile> Handle(GetReviewAuthorAvatarQuery q, CancellationToken ct)
    {
        var authorId = await (from r in db.Reviews.AsNoTracking()
                              join t in db.TeacherProfiles.AsNoTracking() on r.TeacherId equals t.UserId
                              where r.Id == q.ReviewId && r.Status == Nibras.Domain.Reviews.ReviewStatus.Visible
                                    && t.IsPublished && t.VerificationStatus == TeacherVerificationStatus.Approved
                              select (Guid?)r.AuthorId).FirstOrDefaultAsync(ct) ?? throw AppException.NotFound();
        var shown = await db.UserProfiles.AsNoTracking().AnyAsync(p => p.UserId == authorId && p.ShowAvatarInReviews, ct);
        if (!shown) throw AppException.NotFound();
        return await Open(authorId, ct);
    }

    public async Task<DownloadedFile> Handle(GetMyAvatarQuery q, CancellationToken ct)
    {
        var userId = current.UserId ?? throw AppException.Unauthenticated();
        return await Open(userId, ct);
    }

    public async Task<DownloadedFile> Handle(GetTeacherAvatarQuery q, CancellationToken ct)
    {
        var visible = await db.TeacherProfiles.AsNoTracking()
            .AnyAsync(t => t.UserId == q.TeacherId && t.VerificationStatus == TeacherVerificationStatus.Approved && t.IsPublished, ct);
        if (!visible) throw AppException.NotFound();
        return await Open(q.TeacherId, ct);
    }

    private async Task<DownloadedFile> Open(Guid userId, CancellationToken ct)
    {
        var row = await (from p in db.UserProfiles.AsNoTracking()
                         join f in db.StoredFiles.AsNoTracking() on p.AvatarFileId equals (Guid?)f.Id
                         where p.UserId == userId
                         select new { f.StorageKey, f.ContentType, f.ScanStatus }).FirstOrDefaultAsync(ct)
                  ?? throw AppException.NotFound();
        if (row.ScanStatus != FileScanStatus.Clean) throw AppException.NotFound();
        // سجل بلا ملف على القرص (مجلد التخزين نُقل أو حُذف): 404 لا 500، فتعرض الواجهة الحرف الأول
        try { return new DownloadedFile(await storage.OpenReadAsync(row.StorageKey, ct), row.ContentType); }
        catch (FileNotFoundException) { throw AppException.NotFound(); }
    }
}
