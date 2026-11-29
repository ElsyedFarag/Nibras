using System.Net;
using FluentAssertions;
using Nibras.Domain.Identity;

namespace Nibras.Tests;

// إعلانات المنصة: إدارة بالصلاحية، وعرض عام للسارية فقط، وروابط آمنة.
public sealed partial class BookingFlowTests
{
    private static object Ann(string title, string audience = "All", string level = "Info", bool active = true, int startHours = -1, int? endHours = 24,
        string? link = null, string? label = null, int priority = 0) => new
    {
        title, body = "نص الإعلان التجريبي", level, audience, linkUrl = link, linkLabel = label,
        startsAtUtc = DateTime.UtcNow.AddHours(startHours), endsAtUtc = endHours is int e ? DateTime.UtcNow.AddHours(e) : (DateTime?)null,
        isActive = active, dismissible = true, priority
    };

    private async Task<List<string>> ActiveAnnouncementTitles()
    {
        var j = await Json(await _client.GetAsync("/api/v1/announcements"));
        return j.EnumerateArray().Select(x => x.GetProperty("title").GetString()!).ToList();
    }

    [Fact]
    public async Task Only_live_announcements_are_public_and_ordered_by_priority()
    {
        var admin = Staff(Roles.Admin);
        var tag = Guid.NewGuid().ToString("N")[..6];
        foreach (var (t, a) in new (string, object)[]
        {
            ($"سارٍ منخفض {tag}", Ann($"سارٍ منخفض {tag}", priority: 1)),
            ($"سارٍ عالٍ {tag}", Ann($"سارٍ عالٍ {tag}", priority: 50)),
            ($"معطّل {tag}", Ann($"معطّل {tag}", active: false)),
            ($"لم يبدأ {tag}", Ann($"لم يبدأ {tag}", startHours: 5, endHours: 10)),
            ($"انتهى {tag}", Ann($"انتهى {tag}", startHours: -10, endHours: -5)),
        })
            (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/announcements", admin, a))).StatusCode.Should().Be(HttpStatusCode.Created);

        var titles = (await ActiveAnnouncementTitles()).Where(t => t.EndsWith(tag)).ToList();
        titles.Should().Equal($"سارٍ عالٍ {tag}", $"سارٍ منخفض {tag}");
    }

    [Fact]
    public async Task Admin_can_edit_and_delete_and_others_cannot_manage()
    {
        var admin = Staff(Roles.Admin);
        var created = await Json(await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/announcements", admin, Ann("قبل التعديل", "Teachers", "Warning"))));
        var id = created.GetProperty("id").GetString();
        created.GetProperty("isLive").GetBoolean().Should().BeTrue();

        var put = await _client.SendAsync(Req(HttpMethod.Put, $"/api/v1/admin/announcements/{id}", admin, Ann("بعد التعديل", "Students", "Success", active: false)));
        put.StatusCode.Should().Be(HttpStatusCode.OK);
        var edited = await Json(put);
        edited.GetProperty("title").GetString().Should().Be("بعد التعديل");
        edited.GetProperty("isLive").GetBoolean().Should().BeFalse();
        (await ActiveAnnouncementTitles()).Should().NotContain("بعد التعديل");

        var list = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/announcements", admin)));
        list.EnumerateArray().Select(x => x.GetProperty("id").GetString()).Should().Contain(id);

        var student = await PlainUserToken();
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/announcements", student))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/announcements", student, Ann("x")))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.GetAsync("/api/v1/admin/announcements")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        (await _client.SendAsync(Req(HttpMethod.Delete, $"/api/v1/admin/announcements/{id}", admin))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.SendAsync(Req(HttpMethod.Delete, $"/api/v1/admin/announcements/{id}", admin))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("//evil.example/x")]
    [InlineData("http://insecure.example")]
    [InlineData("data:text/html,x")]
    public async Task Unsafe_links_are_rejected(string link)
    {
        var r = await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/announcements", Staff(Roles.Admin), Ann("رابط", link: link, label: "افتح")));
        r.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Link_needs_a_label_and_dates_must_be_ordered_and_internal_or_https_links_work()
    {
        var admin = Staff(Roles.Admin);
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/announcements", admin, Ann("بلا نص", link: "/teachers")))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/announcements", admin, Ann("تواريخ", startHours: 5, endHours: 1)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/announcements", admin, Ann("داخلي", link: "/teachers", label: "تصفّح")))).StatusCode.Should().Be(HttpStatusCode.Created);
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/announcements", admin, Ann("خارجي", link: "https://example.com/a", label: "اعرف أكثر")))).StatusCode.Should().Be(HttpStatusCode.Created);
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/admin/announcements", admin, Ann("جمهور خاطئ", audience: "Nobody")))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
