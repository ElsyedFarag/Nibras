using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Nibras.Application.Abstractions;
using Nibras.Domain.Teachers;

namespace Nibras.Infrastructure.Storage;

public sealed class StorageOptions
{
    public const string Section = "Storage";

    /// <summary>جذر التخزين الخاص (خارج أي مجلد يُقدَّم للعامة). نسبي لمجلد المحتوى أو مطلق.</summary>
    public string RootPath { get; set; } = "App_Data/private-files";

    /// <summary>مفتاح توقيع روابط التنزيل المؤقتة (32 حرفًا على الأقل). سر: لا يوضع في Git.</summary>
    public string UrlSigningKey { get; set; } = "";
}

/// <summary>
/// تخزين محلي خاص للتطوير والاختبار. الإنتاج: تخزين كائنات خاص (القسم 9.3) خلف نفس الواجهة،
/// والمزود قرار مفتوح في سجل القرارات.
/// </summary>
public sealed partial class LocalFileStorage : IFileStorage
{
    private readonly string _root;

    public LocalFileStorage(IOptions<StorageOptions> options, IHostEnvironment env)
    {
        var path = options.Value.RootPath;
        _root = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(env.ContentRootPath, path));
        Directory.CreateDirectory(_root);
    }

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex KeyRegex();

    public async Task<string> SaveAsync(Stream content, CancellationToken ct)
    {
        var key = Guid.NewGuid().ToString("N"); // عشوائي من الخادم؛ لا اسم ملف من العميل
        var path = PathFor(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        await using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await content.CopyToAsync(fs, ct);
        return key;
    }

    public Task<Stream> OpenReadAsync(string storageKey, CancellationToken ct)
    {
        var path = PathFor(storageKey);
        if (!File.Exists(path)) throw new FileNotFoundException("Stored file not found.");
        return Task.FromResult<Stream>(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read));
    }

    public Task DeleteAsync(string storageKey, CancellationToken ct)
    {
        var path = PathFor(storageKey);
        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    private string PathFor(string key)
    {
        // يمنع اجتياز المسارات: المفتاح 32 خانة سداسية فقط
        if (!KeyRegex().IsMatch(key)) throw new ArgumentException("Invalid storage key.", nameof(key));
        return Path.Combine(_root, key[..2], key);
    }
}

/// <summary>
/// فاحص بنيوي: يتحقق من تطابق البايتات الأولى مع PDF/JPEG/PNG. **ليس مضاد فيروسات.**
/// فحص البرمجيات الخبيثة الحقيقي (مثل ClamAV أو خدمة سحابية) يُركَّب خلف IFileScanner قبل Gate B.
/// </summary>
public sealed class BasicFileScanner : IFileScanner
{
    public async Task<FileScanResult> ScanAsync(Stream content, string contentType, CancellationToken ct)
    {
        var header = new byte[8];
        var read = 0;
        while (read < header.Length)
        {
            var n = await content.ReadAsync(header.AsMemory(read), ct);
            if (n == 0) break;
            read += n;
        }

        var ok = contentType switch
        {
            "application/pdf" => read >= 5 && header[0] == 0x25 && header[1] == 0x50 && header[2] == 0x44 && header[3] == 0x46 && header[4] == 0x2D,
            "image/jpeg" => read >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF,
            "image/png" => read >= 8 && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47,
            _ => false
        };

        return ok ? new FileScanResult(FileScanStatus.Clean) : new FileScanResult(FileScanStatus.Failed, "signature mismatch");
    }
}

/// <summary>رابط مؤقت موقّع: HMAC-SHA256 على (معرّف المستند، المُصدَر له، الانتهاء). لا يمكن تخمينه ولا تمديده.</summary>
public sealed class FileUrlSigner(IOptions<StorageOptions> options) : IFileUrlSigner
{
    public string CreateToken(Guid documentId, Guid issuedTo, DateTime expiresAtUtc)
    {
        var exp = new DateTimeOffset(DateTime.SpecifyKind(expiresAtUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
        var payload = $"{documentId:N}.{issuedTo:N}.{exp}";
        return Base64Url.EncodeToString(Encoding.UTF8.GetBytes(payload)) + "." + Base64Url.EncodeToString(Sign(payload));
    }

    public bool TryValidate(string token, DateTime nowUtc, out Guid documentId, out Guid issuedTo)
    {
        documentId = default; issuedTo = default;
        try
        {
            var parts = token.Split('.');
            if (parts.Length != 2) return false;

            var payload = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(parts[0]));
            var sig = Base64Url.DecodeFromChars(parts[1]);
            if (!CryptographicOperations.FixedTimeEquals(Sign(payload), sig)) return false;

            var f = payload.Split('.');
            if (f.Length != 3 || !Guid.TryParseExact(f[0], "N", out documentId) || !Guid.TryParseExact(f[1], "N", out issuedTo)
                || !long.TryParse(f[2], out var exp))
                return false;

            return DateTimeOffset.FromUnixTimeSeconds(exp).UtcDateTime > nowUtc;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private byte[] Sign(string payload) =>
        HMACSHA256.HashData(Encoding.UTF8.GetBytes(options.Value.UrlSigningKey), Encoding.UTF8.GetBytes(payload));
}
