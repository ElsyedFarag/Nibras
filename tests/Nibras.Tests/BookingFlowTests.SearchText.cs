using FluentAssertions;
using System.Net;

namespace Nibras.Tests;

// بحث نصي وفلتر اللغة في قائمة المدرسين.
public sealed partial class BookingFlowTests
{
    [Fact]
    public async Task Search_by_text_matches_display_name_and_ignores_unrelated_teachers()
    {
        var (_, id) = await PublishedTeacher(318m, null, "الأستاذة زهرة النرجس");
        var (_, other) = await PublishedTeacher(318m, null, "الأستاذ ماجد");

        var found = Ids(await Json(await _client.GetAsync("/api/v1/teachers?pageSize=50&q=" + Uri.EscapeDataString("النرجس"))));
        found.Should().Contain(id).And.NotContain(other);

        Ids(await Json(await _client.GetAsync("/api/v1/teachers?pageSize=50&q=" + Uri.EscapeDataString("لا-يوجد-أحد-بهذا-الاسم")))).Should().BeEmpty();
        (await _client.GetAsync("/api/v1/teachers?q=" + new string('ا', 61))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Search_filters_by_teaching_language()
    {
        var (_, arabicOnly) = await PublishedTeacher(731m, EveryDay); // اللغات: ar فقط

        Ids(await SearchBy(731m, "&language=ar")).Should().Contain(arabicOnly);
        Ids(await SearchBy(731m, "&language=en")).Should().NotContain(arabicOnly);
        (await _client.GetAsync("/api/v1/teachers?language=arabic1")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
