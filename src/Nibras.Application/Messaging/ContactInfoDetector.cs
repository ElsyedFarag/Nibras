using System.Text;
using System.Text.RegularExpressions;

namespace Nibras.Application.Messaging;

public enum ContactInfoKind { Phone = 1, Email = 2, Url = 3, Handle = 4, Platform = 5, SpelledNumber = 6, OffPlatform = 7 }

/// <summary>
/// ترشيح أرقام الجوال والروابط والبريد ووسائل التواصل (FR-MSG-02).
/// الهدف منع نقل التعامل خارج المنصة؛ وهو ترشيح بالأنماط لا يضمن الكشف عن كل محاولة التفاف
/// (مثل كتابة الأرقام حروفًا أو تفريقها عبر رسائل). تُسجَّل المحاولات ويُراجَع الإبلاغ يدويًا.
/// </summary>
public static partial class ContactInfoDetector
{
    // تحويل الأرقام العربية-الهندية والفارسية إلى لاتينية، وإزالة المحارف غير المرئية المستخدمة للتحايل.
    public static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch is >= '٠' and <= '٩') sb.Append((char)('0' + (ch - '٠')));
            else if (ch is >= '۰' and <= '۹') sb.Append((char)('0' + (ch - '۰')));
            else if (ch is '​' or '‌' or '‍' or '‎' or '‏' or '­' or '﻿' or 'ـ') continue; // صفر العرض، التطويل
            else sb.Append(ch);
        }
        return sb.ToString();
    }

    /// <summary>يعيد نوع أول معلومة تواصل وُجدت، أو null إن كان النص سليمًا.</summary>
    public static ContactInfoKind? Find(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = Normalize(text);

        if (EmailRegex().IsMatch(t)) return ContactInfoKind.Email;
        if (UrlRegex().IsMatch(t)) return ContactInfoKind.Url;
        if (HandleRegex().IsMatch(t)) return ContactInfoKind.Handle;

        foreach (Match m in DigitRunRegex().Matches(t))
        {
            var digits = m.Value.Count(char.IsDigit);
            if (digits < 9) continue;
            if (DateLikeRegex().IsMatch(m.Value.Trim())) continue; // تاريخ مثل 2026-11-01
            return ContactInfoKind.Phone;
        }

        if (PlatformRegex().IsMatch(t)) return ContactInfoKind.Platform;
        if (DotComRegex().IsMatch(t)) return ContactInfoKind.Url;
        if (OffPlatformRegex().IsMatch(t)) return ContactInfoKind.OffPlatform;
        if (HasSpelledNumber(t)) return ContactInfoKind.SpelledNumber;
        return null;
    }

    /// <summary>أرقام مكتوبة حروفًا («صفر خمسة خمسة…»): 8 كلمات رقمية متتالية فأكثر (يفصل بينها فراغ أو فاصل).</summary>
    public static bool HasSpelledNumber(string normalized)
    {
        var run = 0;
        foreach (var raw in SplitWords().Split(normalized.ToLowerInvariant()))
        {
            var w = raw.Trim();
            if (w.Length == 0) continue;
            if (NumberWords.Contains(w) || (w.Length > 3 && w[0] == 'و' && NumberWords.Contains(w[1..]))) { if (++run >= 8) return true; }
            else run = 0;
        }
        return false;
    }

    private static readonly HashSet<string> NumberWords = new(StringComparer.Ordinal)
    {
        "صفر", "واحد", "واحدة", "اثنين", "اثنان", "اثنتين", "ثنتين", "اتنين", "ثلاثة", "ثلاث", "تلاتة", "تلات", "اربعة", "أربعة", "اربع", "أربع",
        "خمسة", "خمس", "ستة", "ست", "سبعة", "سبع", "ثمانية", "ثماني", "تمانية", "تمنية", "تسعة", "تسع",
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "oh"
    };

    [GeneratedRegex(@"[\s,\-.،:;/|]+", RegexOptions.CultureInvariant)]
    private static partial Regex SplitWords();

    // «دوت كوم» / «نقطة كوم» / dot com
    [GeneratedRegex(@"(دوت\s?كوم|نقطة\s?كوم|\bdot\s?(com|net|org)\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DotComRegex();

    // دعوات صريحة للتعامل خارج المنصة
    [GeneratedRegex(@"(خارج\s+(المنصة|التطبيق|الموقع)|برا\s+(المنصة|التطبيق)|بره\s+(المنصة|التطبيق)|على\s+الخاص|نتعامل\s+مباشر|off[-\s]?platform)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OffPlatformRegex();

    // بريد إلكتروني
    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+\s?@\s?[A-Za-z0-9\-]+(\.[A-Za-z0-9\-]+)+", RegexOptions.CultureInvariant)]
    private static partial Regex EmailRegex();

    // رابط أو نطاق: http(s)://، www.، أو نطاق بامتداد شائع
    [GeneratedRegex(@"(https?://|www\.|\b[A-Za-z0-9\-]+\.(com|net|org|io|me|sa|co|app|link|ly|gl|to|chat)\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlRegex();

    // معرّف مستخدم مثل @ahmed_12
    [GeneratedRegex(@"(?<![A-Za-z0-9._%+\-])@[A-Za-z0-9_.]{3,}", RegexOptions.CultureInvariant)]
    private static partial Regex HandleRegex();

    // سلسلة أرقام يفصل بينها فاصل واحد (مسافة، شرطة، نقطة، قوس) دون أن يتبعها رقم أو نقطتان (حتى لا تُحسب الأوقات)
    [GeneratedRegex(@"(?<!\d)\+?(?:\d[\s\-.()]?){9,}(?![\d:])", RegexOptions.CultureInvariant)]
    private static partial Regex DigitRunRegex();

    // تاريخ (2026-11-01) أو تاريخ تتبعه ساعة (2026-11-01 10)
    [GeneratedRegex(@"^\d{4}[-/.]\d{1,2}[-/.]\d{1,2}(\s\d{1,2})?$", RegexOptions.CultureInvariant)]
    private static partial Regex DateLikeRegex();

    // أسماء منصات التواصل (عربي/إنجليزي)
    [GeneratedRegex(@"(واتس\s?اب|وتس\s?اب|واتساب|whats\s?app|telegram|تيليجرام|تلجرام|تليجرام|سناب|snap\s?chat|instagram|انستا|إنستا|انستقرام|تيك\s?توك|tiktok)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlatformRegex();
}
