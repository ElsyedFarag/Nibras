using Nibras.Domain.Teachers;

namespace Nibras.Application.Abstractions;

/// <summary>تخزين كائنات خاص. لا مسارات عامة؛ الوصول فقط عبر روابط موقعة مؤقتة (FR-TCH-04).</summary>
public interface IFileStorage
{
    Task<string> SaveAsync(Stream content, CancellationToken ct);
    Task<Stream> OpenReadAsync(string storageKey, CancellationToken ct);
    Task DeleteAsync(string storageKey, CancellationToken ct);
}

public sealed record FileScanResult(FileScanStatus Status, string? Detail = null);

/// <summary>فحص الملفات. التنفيذ الافتراضي يتحقق من البنية فقط وليس مضاد فيروسات (انظر README).</summary>
public interface IFileScanner
{
    Task<FileScanResult> ScanAsync(Stream content, string contentType, CancellationToken ct);
}

public interface IFileUrlSigner
{
    string CreateToken(Guid documentId, Guid issuedTo, DateTime expiresAtUtc);
    bool TryValidate(string token, DateTime nowUtc, out Guid documentId, out Guid issuedTo);
}

/// <summary>
/// نقطة ربط لإيقاف المدرس (FR-TCH-08): تُنفَّذ في المرحلة 4 لإلغاء الطلبات المعلقة وإحالة المؤكدة للمراجعة اليدوية.
/// تُستدعى قبل SaveChanges وضمن نفس DbContext فتُحفظ تغييراتها مع قرار الإيقاف ذريًا. الافتراضي لا يفعل شيئًا.
/// </summary>
public interface ITeacherSuspensionHook
{
    Task OnSuspendedAsync(Guid teacherId, CancellationToken ct);
}

public sealed class NoOpTeacherSuspensionHook : ITeacherSuspensionHook
{
    public Task OnSuspendedAsync(Guid teacherId, CancellationToken ct) => Task.CompletedTask;
}
