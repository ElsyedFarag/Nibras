using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Nibras.Domain.Identity;

namespace Nibras.Tests;

// FR-SRCH-06: قائمة المفضلة للمدرسين: إضافة وحذف وعرض من لوحة الطالب.
public sealed partial class BookingFlowTests
{
    private string FavUrl(Guid? teacherId = null) => "/api/v1/me/favorites/teachers" + (teacherId is null ? "" : $"/{teacherId}");

    private Task<HttpResponseMessage> Fav(string token, HttpMethod m, Guid? teacherId = null) =>
        _client.SendAsync(Req(m, FavUrl(teacherId), token));

    [Fact]
    public async Task Favorite_add_list_and_remove_are_idempotent()
    {
        var c = await PaidBooking();
        var t = c.Teacher.Id;

        (await Fav(c.Student, HttpMethod.Put, t)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Fav(c.Student, HttpMethod.Put, t)).StatusCode.Should().Be(HttpStatusCode.OK); // تكرار بلا ازدواج
        (await Db(d => d.FavoriteTeachers.CountAsync(f => f.TeacherId == t))).Should().Be(1);

        var list = await Json(await Fav(c.Student, HttpMethod.Get));
        list.GetProperty("totalCount").GetInt32().Should().Be(1);
        var card = list.GetProperty("items")[0];
        card.GetProperty("id").GetGuid().Should().Be(t);
        card.GetProperty("minPrice").GetDecimal().Should().BeGreaterThan(0m);

        (await Fav(c.Student, HttpMethod.Delete, t)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Fav(c.Student, HttpMethod.Delete, t)).StatusCode.Should().Be(HttpStatusCode.OK); // حذف مكرر لا يفشل
        (await Json(await Fav(c.Student, HttpMethod.Get))).GetProperty("totalCount").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Favorite_ids_list_only_my_teachers_and_need_a_customer()
    {
        var c = await PaidBooking();
        var other = await RegisterLogin("Student");
        var ids = _client.SendAsync(Req(HttpMethod.Get, FavUrl() + "/ids", c.Student));

        (await Json(await ids)).GetArrayLength().Should().Be(0);
        await Fav(c.Student, HttpMethod.Put, c.Teacher.Id);

        var mine = await Json(await _client.SendAsync(Req(HttpMethod.Get, FavUrl() + "/ids", c.Student)));
        mine.EnumerateArray().Select(x => x.GetGuid()).Should().Equal(c.Teacher.Id);
        (await Json(await _client.SendAsync(Req(HttpMethod.Get, FavUrl() + "/ids", other)))).GetArrayLength().Should().Be(0);
        (await _client.GetAsync(FavUrl() + "/ids")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Favorites_are_private_per_user()
    {
        var c = await PaidBooking();
        var other = await RegisterLogin("Student");

        await Fav(c.Student, HttpMethod.Put, c.Teacher.Id);

        (await Json(await Fav(other, HttpMethod.Get))).GetProperty("totalCount").GetInt32().Should().Be(0);
        (await Fav(other, HttpMethod.Delete, c.Teacher.Id)).StatusCode.Should().Be(HttpStatusCode.OK); // لا يمس مفضلة غيره
        (await Json(await Fav(c.Student, HttpMethod.Get))).GetProperty("totalCount").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task Only_published_teachers_can_be_favorited_and_hidden_ones_drop_out_of_the_list()
    {
        var c = await PaidBooking();
        var student = await RegisterLogin("Student");

        (await Fav(student, HttpMethod.Put, Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.NotFound);

        await Fav(student, HttpMethod.Put, c.Teacher.Id);
        // إلغاء نشر المدرس: يختفي من القائمة والعدد، ويعود بعودة نشره
        await Db(async d =>
        {
            var p = await d.TeacherProfiles.SingleAsync(x => x.UserId == c.Teacher.Id);
            p.Unpublish();
            await d.SaveChangesAsync();
            return 0;
        });
        (await Json(await Fav(student, HttpMethod.Get))).GetProperty("totalCount").GetInt32().Should().Be(0);
        (await Fav(student, HttpMethod.Put, c.Teacher.Id)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Favorites_are_for_students_and_parents_only()
    {
        (await _client.GetAsync(FavUrl())).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var c = await PaidBooking();
        (await Fav(c.Teacher.Token, HttpMethod.Get)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Fav(Staff(Roles.Support), HttpMethod.Get)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
