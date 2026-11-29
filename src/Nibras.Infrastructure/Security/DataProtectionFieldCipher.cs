using Microsoft.AspNetCore.DataProtection;
using Nibras.Application.Abstractions;

namespace Nibras.Infrastructure.Security;

/// <summary>
/// تشفير الحقول بـ ASP.NET Core Data Protection. **مفاتيح الحماية يجب حفظها بشكل دائم** (انظر Program.cs/README)،
/// وإلا تصبح البيانات المشفّرة غير قابلة للقراءة بعد إعادة التشغيل. في الإنتاج: حفظ المفاتيح في خزنة أسرار/تخزين مشفّر.
/// </summary>
public sealed class DataProtectionFieldCipher(IDataProtectionProvider provider) : IFieldCipher
{
    private readonly IDataProtector _protector = provider.CreateProtector("Nibras.Fields.v1");

    public string Protect(string plaintext) => _protector.Protect(plaintext);
    public string Unprotect(string protectedValue) => _protector.Unprotect(protectedValue);
}
