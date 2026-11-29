using System.Net;
using System.Text;
using System.Text.Json;
using Nibras.Application.Teachers;
using Nibras.Domain.Teachers;

namespace Nibras.Api.Seo;

/// <summary>
/// بيانات الصفحة لمحركات البحث ومعاينات المشاركة. الواجهة تطبيق صفحة واحدة، فيحقن الخادم هذه الوسوم في index.html
/// لصفحات المدرسين والصفحات العامة، ليراها الزاحف دون تشغيل JavaScript. كل نص يُشفَّر HTML، وJSON-LD يُشفَّر فلا يُغلق وسم السكربت.
/// </summary>
public sealed record SeoMeta(string Title, string Description, string Path, string? ImagePath = null,
    string Type = "website", bool NoIndex = false, string? JsonLd = null, string? BodyHtml = null);

public static class SeoPages
{
    public const string SiteName = "نبراس";

    public static readonly IReadOnlyDictionary<string, SeoMeta> Static = new Dictionary<string, SeoMeta>
    {
        ["/"] = new("نبراس — مدرسون خصوصيون في السعودية", "ابحث عن مدرس خصوصي موثوق حسب المادة والمرحلة والنمط (منزلي أو عن بُعد)، واحجز حصتك وادفع بأمان وتابع تقدمك.", "/"),
        ["/about"] = new("عن نبراس — منصة الدروس الخصوصية", "تعرّف على نبراس: مدرسون معتمدون الهوية، حجز ودفع آمن، ومتابعة للحصص من منصة واحدة.", "/about"),
        ["/faq"] = new("الأسئلة الشائعة — نبراس", "إجابات عن الحجز والدفع والإلغاء والاسترداد والحصص عن بُعد في نبراس.", "/faq"),
        ["/help"] = new("مركز المساعدة — نبراس", "ابحث عن إجابات الحجز والدفع والإلغاء والحصص المنزلية وحسابات أولياء الأمور.", "/help"),
        ["/contact"] = new("تواصل معنا — نبراس", "تواصل مع فريق نبراس للدعم والاستفسارات.", "/contact"),
        ["/terms"] = new("شروط الاستخدام — نبراس", "شروط استخدام منصة نبراس للدروس الخصوصية.", "/terms"),
        ["/privacy"] = new("سياسة الخصوصية — نبراس", "كيف تجمع نبراس بياناتك وتحميها وحقوقك في الوصول إليها وحذفها.", "/privacy"),
        ["/policies"] = new("سياسات الإلغاء والاسترداد — نبراس", "سياسة الإلغاء والاسترداد وإعادة الجدولة في نبراس.", "/policies"),
    };

    public static string Enc(string? s) => WebUtility.HtmlEncode(s ?? "");

    /// <summary>أساس الروابط المطلقة: الإعداد إن وُجد (مثل https://nibras-edu.runasp.net) وإلا أصل الطلب.</summary>
    public static string BaseUrl(string? configured, string scheme, string host)
    {
        var b = !string.IsNullOrWhiteSpace(configured) && Uri.TryCreate(configured.Trim(), UriKind.Absolute, out var u) && u.Scheme is "http" or "https"
            ? u.GetLeftPart(UriPartial.Authority)
            : $"{scheme}://{host}";
        return b.TrimEnd('/');
    }

    public static string Truncate(string? s, int max)
    {
        var t = string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (t.Length <= max) return t;
        var cut = t[..max];
        var sp = cut.LastIndexOf(' ');
        return (sp > max / 2 ? cut[..sp] : cut) + "…";
    }

    static string ModeAr(LessonMode m) => m == LessonMode.Home ? "منزلي" : m == LessonMode.Online ? "عن بُعد" : "";

    public static SeoMeta ForTeacher(TeacherPublicDto t, string baseUrl)
    {
        var subjects = t.Offers.Select(o => o.SubjectNameAr).Distinct().ToList();
        var subjectsText = subjects.Count == 0 ? "دروس خصوصية" : string.Join("، ", subjects.Take(3));
        var title = $"{t.DisplayName} — مدرس {subjectsText} | {SiteName}";

        var rating = t.RatingAverage is { } r && t.RatingCount > 0 ? $" تقييم {r:0.0} من 5 ({t.RatingCount} تقييم)." : "";
        var description = Truncate($"{t.DisplayName}: مدرس {subjectsText} على نبراس. {Truncate(t.Bio, 110)}{rating}", 158);

        var path = $"/teachers/{t.Id}";
        var image = t.HasAvatar ? $"/api/v1/teachers/{t.Id}/avatar" : "/icon-512.png";

        var ld = new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "Person",
            ["name"] = t.DisplayName,
            ["jobTitle"] = "مدرس خصوصي",
            ["description"] = Truncate(t.Bio, 300),
            ["url"] = baseUrl + path,
            ["image"] = baseUrl + image,
            ["knowsAbout"] = subjects,
        };
        if (t.RatingAverage is { } avg && t.RatingCount > 0)
            ld["aggregateRating"] = new Dictionary<string, object?> { ["@type"] = "AggregateRating", ["ratingValue"] = Math.Round(avg, 1), ["reviewCount"] = t.RatingCount, ["bestRating"] = 5 };

        var sb = new StringBuilder("<main><h1>").Append(Enc(t.DisplayName)).Append(" — مدرس ").Append(Enc(subjectsText)).Append("</h1>");
        if (!string.IsNullOrWhiteSpace(t.Bio)) sb.Append("<p>").Append(Enc(Truncate(t.Bio, 600))).Append("</p>");
        if (t.Offers.Count > 0)
        {
            sb.Append("<ul>");
            foreach (var o in t.Offers.Take(20))
                sb.Append("<li>").Append(Enc($"{o.SubjectNameAr} — {o.StageNameAr} — {ModeAr(o.Mode)} — {o.Price:0.##} ريال لمدة {o.DurationMinutes} دقيقة")).Append("</li>");
            sb.Append("</ul>");
        }
        sb.Append("</main>");

        return new SeoMeta(title, description, path, image, "profile", false, JsonSerializer.Serialize(ld), sb.ToString());
    }


    /// <summary>
    /// صفحة هبوط «مدرس {مادة} في {مدينة}». تُفهرس فقط حين يوجد مدرسون فعليون، وإلا noindex لتجنّب صفحات فارغة.
    /// الأسماء والأعداد كلها من البيانات الحية، فلا نص ثابت عن مكان بعينه.
    /// </summary>
    public static SeoMeta ForLanding(string subjectAr, string? cityAr, int subjectId, int? cityId, IReadOnlyList<TeacherCardDto> teachers, int total, string baseUrl)
    {
        var path = cityId is null ? $"/tutors/{subjectId}" : $"/tutors/{subjectId}/{cityId}";
        var where = cityAr is null ? "" : $" في {cityAr}";
        var h1 = $"مدرس {subjectAr}{where}";
        var minPrice = teachers.Where(t => t.MinPrice != null).Select(t => t.MinPrice!.Value).DefaultIfEmpty().Min();
        var count = total > 0 ? $"{total} مدرس موثّق" : "مدرسون موثّقون";
        var price = minPrice > 0 ? $" تبدأ الأسعار من {minPrice:0.##} ريال." : "";
        var homeNote = cityAr is null ? "حصص منزلية أو عن بُعد" : "حصص منزلية في منطقتك أو عن بُعد";
        var title = $"{h1} — {count} | {SiteName}";
        var description = Truncate($"ابحث عن مدرس {subjectAr}{where}: {count}، {homeNote}. قارن التقييمات والأسعار واحجز حصتك بدفع محمي.{price}", 158);

        var ld = new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "ItemList",
            ["name"] = h1,
            ["numberOfItems"] = total,
            ["itemListElement"] = teachers.Select((t, i) => new Dictionary<string, object?>
            {
                ["@type"] = "ListItem", ["position"] = i + 1, ["url"] = $"{baseUrl}/teachers/{t.Id}", ["name"] = t.DisplayName
            }).ToList()
        };

        var sb = new StringBuilder("<main><h1>").Append(Enc(h1)).Append("</h1><p>").Append(Enc(description)).Append("</p>");
        if (teachers.Count > 0)
        {
            sb.Append("<ul>");
            foreach (var t in teachers)
                sb.Append("<li><a href=\"/teachers/").Append(t.Id).Append("\">").Append(Enc(t.DisplayName)).Append("</a> — ")
                  .Append(Enc(Truncate(t.BioExcerpt, 120))).Append("</li>");
            sb.Append("</ul>");
        }
        sb.Append("</main>");

        return new SeoMeta(title, description, path, null, "website", NoIndex: total == 0, JsonLd: JsonSerializer.Serialize(ld), BodyHtml: sb.ToString());
    }

    /// <summary>يحقن الوسوم في index.html: يستبدل العنوان، ويضيف الوصف وOG وتويتر وcanonical وJSON-LD، ويملأ #root بمحتوى للزواحف.</summary>
    public static string Inject(string indexHtml, SeoMeta m, string baseUrl)
    {
        var url = baseUrl + (m.Path == "/" ? "" : m.Path);
        var head = new StringBuilder();
        head.Append($"<meta name=\"description\" content=\"{Enc(m.Description)}\" />\n");
        head.Append(m.NoIndex ? "<meta name=\"robots\" content=\"noindex\" />\n" : $"<link rel=\"canonical\" href=\"{Enc(url)}\" />\n");
        head.Append($"<meta property=\"og:site_name\" content=\"{SiteName}\" />\n");
        head.Append($"<meta property=\"og:locale\" content=\"ar_SA\" />\n");
        head.Append($"<meta property=\"og:type\" content=\"{Enc(m.Type)}\" />\n");
        head.Append($"<meta property=\"og:title\" content=\"{Enc(m.Title)}\" />\n");
        head.Append($"<meta property=\"og:description\" content=\"{Enc(m.Description)}\" />\n");
        head.Append($"<meta property=\"og:url\" content=\"{Enc(url)}\" />\n");
        var image = baseUrl + (m.ImagePath ?? "/icon-512.png");
        head.Append($"<meta property=\"og:image\" content=\"{Enc(image)}\" />\n");
        head.Append("<meta name=\"twitter:card\" content=\"summary\" />\n");
        head.Append($"<meta name=\"twitter:title\" content=\"{Enc(m.Title)}\" />\n");
        head.Append($"<meta name=\"twitter:description\" content=\"{Enc(m.Description)}\" />\n");
        if (m.JsonLd is not null)
            // "<" يُهرَّب فلا يستطيع نص ما أن يُغلق وسم السكربت
            head.Append("<script type=\"application/ld+json\">").Append(m.JsonLd.Replace("<", "\\u003c")).Append("</script>\n");

        var html = System.Text.RegularExpressions.Regex.Replace(indexHtml, "<title>.*?</title>", _ => $"<title>{Enc(m.Title)}</title>",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        var i = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        if (i >= 0) html = html.Insert(i, head.ToString());
        if (m.BodyHtml is not null) html = html.Replace("<div id=\"root\"></div>", $"<div id=\"root\">{m.BodyHtml}</div>");
        return html;
    }

    public static string Sitemap(string baseUrl, IEnumerable<Guid> teacherIds, IEnumerable<(int SubjectId, int? CityId)>? landings = null)
    {
        var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">\n");
        foreach (var p in Static.Keys)
            sb.Append("<url><loc>").Append(Enc(baseUrl + (p == "/" ? "" : p))).Append("</loc></url>\n");
        foreach (var id in teacherIds)
            sb.Append("<url><loc>").Append(Enc($"{baseUrl}/teachers/{id}")).Append("</loc></url>\n");
        foreach (var (sid, cid) in landings ?? [])
            sb.Append("<url><loc>").Append(Enc(cid is null ? $"{baseUrl}/tutors/{sid}" : $"{baseUrl}/tutors/{sid}/{cid}")).Append("</loc></url>\n");
        return sb.Append("</urlset>\n").ToString();
    }

    public static string Robots(string baseUrl) => string.Join('\n',
        "User-agent: *",
        "Disallow: /api/", "Disallow: /hubs/", "Disallow: /admin", "Disallow: /account", "Disallow: /bookings", "Disallow: /teacher$",
        "Disallow: /profile", "Disallow: /favorites", "Disallow: /addresses", "Disallow: /notifications", "Disallow: /support",
        "Disallow: /login", "Disallow: /register", "Disallow: /verify", "Disallow: /forgot-password", "Disallow: /reset-password",
        "", $"Sitemap: {baseUrl}/sitemap.xml", "");
}
