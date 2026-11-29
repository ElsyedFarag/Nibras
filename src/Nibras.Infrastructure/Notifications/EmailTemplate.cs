using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Nibras.Infrastructure.Notifications;

/// <summary>
/// قالب HTML موحّد لكل رسائل نبراس (RTL، جداول وأنماط مضمّنة لتعمل في Gmail وOutlook).
/// المدخل نص عادي كما كان: كل سطر فقرة، وسطر يحوي رمزًا من 6 أرقام يُعرض في بطاقة كبيرة.
/// كل نص يُشفَّر HTML فلا يمكن حقن وسوم عبر عنوان أو نص إشعار. النص العادي يُرسل معه دائمًا كبديل.
/// </summary>
public static partial class EmailTemplate
{
    private const string Night = "#161b3d", Lamp = "#f0b23a", Ink = "#181d3a", Muted = "#5b6480", Line = "#e1e4ee";

    [GeneratedRegex(@"(?<![\d])(\d{6})(?![\d])")]
    private static partial Regex CodePattern();

    public static string Render(string subject, string body, string? siteUrl = null)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        var lines = (body ?? "").Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var preheader = lines.FirstOrDefault() ?? subject;

        var content = new StringBuilder();
        var seenCode = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var m = seenCode ? null : CodePattern().Match(line);
            if (m is { Success: true })
            {
                seenCode = true;
                var label = line[..m.Index].Trim().TrimEnd(':', '：').Trim();
                if (label.Length > 0)
                    content.Append($"<p style=\"margin:0 0 8px;color:{Muted};font-size:14px;text-align:center\">{E(label)}</p>");
                content.Append($"<div dir=\"ltr\" style=\"margin:0 auto 18px;max-width:280px;padding:14px 10px;text-align:center;font:700 34px/1.2 'Courier New',monospace;letter-spacing:10px;color:{Night};background:#fff6e0;border:1px dashed {Lamp};border-radius:12px\">{E(m.Groups[1].Value)}</div>");
                var rest = (line[(m.Index + m.Length)..]).Trim();
                if (rest.Length > 0) content.Append(Paragraph(E(rest)));
            }
            else content.Append(seenCode && i == lines.Count - 1
                ? $"<p style=\"margin:14px 0 0;color:{Muted};font-size:13px;line-height:1.9;text-align:center\">{E(line)}</p>"
                : Paragraph(E(line)));
        }

        var button = string.IsNullOrWhiteSpace(siteUrl) || !Uri.TryCreate(siteUrl.Trim(), UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")
            ? ""
            : $"<div style=\"text-align:center;margin:22px 0 4px\"><a href=\"{E(u.ToString())}\" style=\"display:inline-block;padding:12px 28px;background:{Night};color:#ffffff;text-decoration:none;border-radius:10px;font-weight:600;font-size:15px\">افتح نبراس</a></div>";

        return $"""
<!doctype html>
<html lang="ar" dir="rtl"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>{E(subject)}</title></head>
<body style="margin:0;padding:0;background:#f5f6fa;font-family:'Segoe UI',Tahoma,Arial,sans-serif;color:{Ink}">
<div style="display:none;max-height:0;overflow:hidden;opacity:0">{E(preheader)}</div>
<table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#f5f6fa"><tr><td align="center" style="padding:24px 12px">
<table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="max-width:560px;background:#ffffff;border:1px solid {Line};border-radius:16px;overflow:hidden">
<tr><td style="background:{Night};padding:20px 24px;text-align:right">
<span style="color:{Lamp};font-size:22px;vertical-align:middle">&#10022;</span>
<span style="color:#ffffff;font-size:22px;font-weight:700;vertical-align:middle;margin-right:8px">نبراس</span>
</td></tr>
<tr><td style="height:4px;background:{Lamp};line-height:4px;font-size:0">&nbsp;</td></tr>
<tr><td style="padding:26px 26px 18px;text-align:right">
<h1 style="margin:0 0 16px;font-size:20px;line-height:1.6;color:{Night}">{E(StripPrefix(subject))}</h1>
{content}
{button}
</td></tr>
<tr><td style="padding:16px 26px 22px;border-top:1px solid {Line};background:#fafbfe;color:{Muted};font-size:12px;line-height:1.9;text-align:center">
رسالة آلية من منصة نبراس للدروس الخصوصية.<br>
لن يطلب منك فريق نبراس كلمة المرور أو رموز التحقق أبدًا.
</td></tr>
</table></td></tr></table></body></html>
""";
    }

    private static string Paragraph(string encoded) =>
        $"<p style=\"margin:0 0 12px;font-size:15px;line-height:1.95;color:{Ink}\">{encoded}</p>";

    /// <summary>العنوان في الرسالة بلا بادئة «نبراس:» لأن الترويسة تحمل الاسم.</summary>
    private static string StripPrefix(string subject) =>
        subject.StartsWith("نبراس:", StringComparison.Ordinal) ? subject["نبراس:".Length..].Trim() : subject;
}
