using System.Net;
using FluentAssertions;
using Nibras.Domain.Identity;

namespace Nibras.Tests;

// الإدارة ترى الكتالوج المعطَّل أيضًا لتعيد تفعيله، بينما القراءة العامة تُظهر النشط فقط.
public sealed partial class BookingFlowTests
{
    [Fact]
    public async Task Admin_catalog_lists_disabled_entries_that_the_public_list_hides()
    {
        var admin = StaffAs(Roles.Admin);
        var name = "مادة معطّلة " + Guid.NewGuid().ToString("N")[..6];
        var created = await Json(await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/admin/catalog/subjects", admin,
            new { id = (int?)null, nameAr = name, nameEn = "Disabled " + name[^6..], category = "مواد دراسية", isActive = false })));
        var id = created.GetProperty("id").GetInt32();

        var adminList = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/catalog/subjects", admin)));
        adminList.EnumerateArray().Any(s => s.GetProperty("id").GetInt32() == id && !s.GetProperty("isActive").GetBoolean()).Should().BeTrue();

        var publicList = await Json(await _client.GetAsync("/api/v1/subjects"));
        publicList.EnumerateArray().Any(s => s.GetProperty("id").GetInt32() == id).Should().BeFalse();

        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/catalog/districts", admin))).StatusCode.Should().Be(HttpStatusCode.BadRequest); // بلا cityId
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/catalog/nonsense", admin))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/catalog/subjects", null))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
