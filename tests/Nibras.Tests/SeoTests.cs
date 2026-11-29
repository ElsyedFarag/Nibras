using FluentAssertions;
using Nibras.Api.Seo;
using Nibras.Application.Teachers;
using Nibras.Domain.Teachers;

namespace Nibras.Tests;

public sealed class SeoTests
{
    private const string Index = "<!doctype html><html lang=\"ar\"><head><title>قديم</title></head><body><div id=\"root\"></div></body></html>";

    private static TeacherPublicDto Teacher(string name = "نور", string bio = "خبرة في تدريس الرياضيات", int ratings = 12, bool avatar = true) =>
        new(Guid.Parse("11111111-1111-1111-1111-111111111111"), name, bio, "5 سنوات", ["ar"], null, LessonMode.Home | LessonMode.Online,
            [new PublicOfferDto(1, "الرياضيات", "Math", 2, "المتوسط", LessonMode.Online, 90m, "SAR", 60)], [], 4.66m, ratings, true, avatar);

    [Fact]
    public void Teacher_page_gets_title_description_canonical_og_and_structured_data()
    {
        var html = SeoPages.Inject(Index, SeoPages.ForTeacher(Teacher(), "https://nibras.test"), "https://nibras.test");

        html.Should().Contain("<title>نور — مدرس الرياضيات | نبراس</title>").And.NotContain("قديم");
        html.Should().Contain("rel=\"canonical\" href=\"https://nibras.test/teachers/11111111-1111-1111-1111-111111111111\"");
        html.Should().Contain("property=\"og:image\" content=\"https://nibras.test/api/v1/teachers/11111111-1111-1111-1111-111111111111/avatar\"");
        html.Should().Contain("application/ld+json").And.Contain("\"ratingValue\":4.7").And.Contain("\"reviewCount\":12");
        // محتوى للزاحف داخل #root، بلا أسماء أماكن
        html.Should().Contain("<div id=\"root\"><main><h1>نور").And.Contain("90 ريال لمدة 60 دقيقة");
    }

    [Fact]
    public void Teacher_without_avatar_or_ratings_falls_back_to_the_site_icon_and_omits_rating_data()
    {
        var html = SeoPages.Inject(Index, SeoPages.ForTeacher(Teacher(ratings: 0, avatar: false), "https://b.test"), "https://b.test");
        html.Should().Contain("content=\"https://b.test/icon-512.png\"").And.NotContain("aggregateRating");
    }

    [Fact]
    public void Teacher_text_is_html_encoded_and_cannot_break_out_of_the_json_ld_script()
    {
        var evil = Teacher(name: "<script>alert(1)</script>", bio: "</script><img src=x onerror=alert(1)> \"quote\"");
        var html = SeoPages.Inject(Index, SeoPages.ForTeacher(evil, "https://b.test"), "https://b.test");

        html.Should().NotContain("<script>alert(1)");
        html.Should().NotContain("</script><img");
        html.Should().NotContain("<img src=x");
        // سكربت JSON-LD الوحيد هو الذي أضفناه
        System.Text.RegularExpressions.Regex.Matches(html, "<script").Count.Should().Be(1);
    }

    [Fact]
    public void Description_is_kept_short_for_search_results()
    {
        var meta = SeoPages.ForTeacher(Teacher(bio: string.Join(' ', Enumerable.Repeat("كلمة", 200))), "https://b.test");
        meta.Description.Length.Should().BeLessThanOrEqualTo(160);
    }

    [Fact]
    public void Missing_teacher_page_can_be_marked_noindex()
    {
        var html = SeoPages.Inject(Index, new SeoMeta("غير موجود", "x", "/teachers/x", NoIndex: true), "https://b.test");
        html.Should().Contain("name=\"robots\" content=\"noindex\"").And.NotContain("rel=\"canonical\"");
    }

    [Fact]
    public void Sitemap_lists_public_pages_and_teachers_but_not_private_areas()
    {
        var xml = SeoPages.Sitemap("https://b.test", [Guid.Parse("22222222-2222-2222-2222-222222222222")]);
        xml.Should().Contain("<loc>https://b.test</loc>").And.Contain("<loc>https://b.test/faq</loc>")
            .And.Contain("<loc>https://b.test/teachers/22222222-2222-2222-2222-222222222222</loc>");
        xml.Should().NotContain("/admin").And.NotContain("/account");
    }


    private static TeacherCardDto Card(string name = "نور") =>
        new(Guid.Parse("33333333-3333-3333-3333-333333333333"), name, "خبرة طويلة في الشرح", null, LessonMode.Home, [], 80m, "SAR", 4.5m, 3, true);

    [Fact]
    public void Landing_page_for_subject_and_city_has_keywords_list_and_item_list_data()
    {
        var meta = SeoPages.ForLanding("الرياضيات", "المدينة", 5, 7, [Card()], 1, "https://b.test");
        var html = SeoPages.Inject(Index, meta, "https://b.test");

        html.Should().Contain("<title>مدرس الرياضيات في المدينة — 1 مدرس موثّق | نبراس</title>")
            .And.Contain("rel=\"canonical\" href=\"https://b.test/tutors/5/7\"")
            .And.Contain("\"@type\":\"ItemList\"").And.Contain("href=\"/teachers/33333333-3333-3333-3333-333333333333\"")
            .And.Contain("<h1>مدرس الرياضيات في المدينة</h1>").And.NotContain("noindex");
        meta.Description.Length.Should().BeLessThanOrEqualTo(160);
    }

    [Fact]
    public void Landing_page_without_teachers_is_noindex_and_subject_only_page_has_no_city()
    {
        var empty = SeoPages.ForLanding("الفيزياء", "المدينة", 2, 7, [], 0, "https://b.test");
        SeoPages.Inject(Index, empty, "https://b.test").Should().Contain("name=\"robots\" content=\"noindex\"");

        var subjectOnly = SeoPages.ForLanding("الفيزياء", null, 2, null, [Card()], 1, "https://b.test");
        subjectOnly.Path.Should().Be("/tutors/2");
        subjectOnly.Title.Should().StartWith("مدرس الفيزياء —");
    }

    [Fact]
    public void Landing_text_is_html_encoded()
    {
        var meta = SeoPages.ForLanding("<b>x</b>", null, 1, null, [Card("<script>a</script>")], 1, "https://b.test");
        var html = SeoPages.Inject(Index, meta, "https://b.test");
        html.Should().NotContain("<b>x</b>").And.NotContain("<script>a</script>");
    }

    [Fact]
    public void Sitemap_includes_landing_pages()
    {
        var xml = SeoPages.Sitemap("https://b.test", [], [(5, null), (5, 7)]);
        xml.Should().Contain("<loc>https://b.test/tutors/5</loc>").And.Contain("<loc>https://b.test/tutors/5/7</loc>");
    }

    [Fact]
    public void Robots_hides_private_areas_and_points_to_the_sitemap()
    {
        var txt = SeoPages.Robots("https://b.test");
        txt.Should().Contain("Disallow: /admin").And.Contain("Disallow: /api/").And.Contain("Disallow: /login")
            .And.Contain("Sitemap: https://b.test/sitemap.xml");
        txt.Should().Contain("Disallow: /teacher$").And.NotContain("Disallow: /teacher\n"); // البادئة /teacher كانت ستحجب /teachers/ أيضًا
    }

    [Theory]
    [InlineData("https://nibras-edu.runasp.net/", "http", "x", "https://nibras-edu.runasp.net")]
    [InlineData(null, "https", "host.test", "https://host.test")]
    [InlineData("javascript:alert(1)", "https", "host.test", "https://host.test")]
    public void Base_url_prefers_a_valid_configured_value(string? configured, string scheme, string host, string expected) =>
        SeoPages.BaseUrl(configured, scheme, host).Should().Be(expected);
}
