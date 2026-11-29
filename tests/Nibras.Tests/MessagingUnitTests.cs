using FluentAssertions;
using Nibras.Application.Messaging;

namespace Nibras.Tests;

public class ContactInfoDetectorTests
{
    [Theory]
    [InlineData("اتصل بي على 0551234567", ContactInfoKind.Phone)]
    [InlineData("رقمي ٠٥٥١٢٣٤٥٦٧", ContactInfoKind.Phone)]                // أرقام عربية-هندية
    [InlineData("رقمي ۰۵۵۱۲۳۴۵۶۷", ContactInfoKind.Phone)]                // أرقام فارسية
    [InlineData("0 5 5 1 2 3 4 5 6 7", ContactInfoKind.Phone)]            // تفريق بمسافات
    [InlineData("0551-234-567", ContactInfoKind.Phone)]
    [InlineData("+966 55 123 4567", ContactInfoKind.Phone)]
    [InlineData("راسلني a.b@mail.com", ContactInfoKind.Email)]
    [InlineData("زوروا www.example.com", ContactInfoKind.Url)]
    [InlineData("https://t.me/abc", ContactInfoKind.Url)]
    [InlineData("example.com/page", ContactInfoKind.Url)]
    [InlineData("حسابي @ahmed_12", ContactInfoKind.Handle)]
    [InlineData("كلمني واتساب", ContactInfoKind.Platform)]
    [InlineData("add me on Snapchat", ContactInfoKind.Platform)]
    [InlineData("ابعت على التلجرام", ContactInfoKind.Platform)]
    [InlineData("صفر خمسة خمسة واحد اثنين ثلاثة أربعة خمسة ستة", ContactInfoKind.SpelledNumber)]
    [InlineData("zero five five one two three four five six", ContactInfoKind.SpelledNumber)]
    [InlineData("موقعي ahmed دوت كوم", ContactInfoKind.Url)]
    [InlineData("خلينا نتعامل خارج المنصة", ContactInfoKind.OffPlatform)]
    public void Contact_information_is_detected(string text, ContactInfoKind expected) =>
        ContactInfoDetector.Find(text).Should().Be(expected);

    [Theory]
    [InlineData("الحصة يوم 2026-11-01 الساعة 10:00")]
    [InlineData("نبدأ الساعة 5 مساءً ونكمل حتى 6:30")]
    [InlineData("السعر 120 ريال وأجرة الانتقال 20")]
    [InlineData("راجع الفصل 3 صفحة 45 تمرين 12")]
    [InlineData("عندي سؤال واحد وسؤالان اثنان فقط")]
    [InlineData("موعدنا 2026-11-01 10")]                                 // تاريخ تتبعه ساعة
    [InlineData("هل يناسبك الأحد القادم؟")]
    [InlineData("Please review the signal processing chapter")]
    [InlineData("")]
    [InlineData("   ")]
    public void Ordinary_text_is_not_flagged(string text) =>
        ContactInfoDetector.Find(text).Should().BeNull();

    [Fact]
    public void Null_is_not_flagged() => ContactInfoDetector.Find(null).Should().BeNull();

    [Fact]
    public void Zero_width_characters_do_not_hide_a_number()
    {
        ContactInfoDetector.Find("055​123​4567").Should().Be(ContactInfoKind.Phone);
    }

    [Fact]
    public void Normalize_converts_arabic_indic_digits()
    {
        ContactInfoDetector.Normalize("٠١٢٣٤٥٦٧٨٩").Should().Be("0123456789");
    }
}
