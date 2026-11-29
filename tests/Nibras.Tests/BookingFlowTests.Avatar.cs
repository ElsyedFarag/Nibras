using System.Net;
using System.Net.Http.Headers;
using FluentAssertions;

namespace Nibras.Tests;

// صورة الملف الشخصي: رفع/استبدال/حذف، والتحقق من النوع والحجم، وعرض صورة المدرس المنشور فقط للعموم.
public sealed partial class BookingFlowTests
{
    private static byte[] PngBytes(int extra = 64) =>
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. new byte[extra]];

    private Task<HttpResponseMessage> PutAvatar(string token, byte[] bytes)
    {
        var content = new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", "me.png" } };
        var req = new HttpRequestMessage(HttpMethod.Put, "/api/v1/me/avatar") { Content = content };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return _client.SendAsync(req);
    }

    [Fact]
    public async Task User_uploads_replaces_and_removes_avatar_with_validation()
    {
        var student = await RegisterLogin("Student");

        var none = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/profile", student)));
        none.GetProperty("hasAvatar").GetBoolean().Should().BeFalse();
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/avatar", student))).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // نوع غير مسموح (محتوى نصي) وحجم زائد وملف فارغ
        (await PutAvatar(student, "not an image at all"u8.ToArray())).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PutAvatar(student, PngBytes(2 * 1024 * 1024 + 10))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PutAvatar(student, [0x25, 0x50, 0x44, 0x46, 0x2D, 0x31])).StatusCode.Should().Be(HttpStatusCode.BadRequest); // PDF ليس صورة

        var ok = await PutAvatar(student, PngBytes());
        ok.StatusCode.Should().Be(HttpStatusCode.OK);
        var p1 = await Json(ok);
        p1.GetProperty("hasAvatar").GetBoolean().Should().BeTrue();

        var img = await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/avatar", student));
        img.StatusCode.Should().Be(HttpStatusCode.OK);
        img.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        (await img.Content.ReadAsByteArrayAsync()).Length.Should().Be(PngBytes().Length);

        // استبدال بصورة JPEG
        var jpg = await PutAvatar(student, [0xFF, 0xD8, 0xFF, 0xE0, .. new byte[40]]);
        jpg.StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/avatar", student))).Content.Headers.ContentType!.MediaType.Should().Be("image/jpeg");

        // مستخدم آخر لا يرى صورتي، وبلا مصادقة لا وصول
        var other = await RegisterLogin("Student");
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/avatar", other))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.GetAsync("/api/v1/me/avatar")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var del = await Json(await _client.SendAsync(Req(HttpMethod.Delete, "/api/v1/me/avatar", student)));
        del.GetProperty("hasAvatar").GetBoolean().Should().BeFalse();
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/avatar", student))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Published_teacher_avatar_is_public_but_a_students_is_not()
    {
        var t = await TeacherWithSlots();
        (await _client.GetAsync($"/api/v1/teachers/{t.Id}/avatar")).StatusCode.Should().Be(HttpStatusCode.NotFound); // لا صورة بعد

        (await PutAvatar(t.Token, PngBytes())).StatusCode.Should().Be(HttpStatusCode.OK);
        var pub = await _client.GetAsync($"/api/v1/teachers/{t.Id}/avatar");
        pub.StatusCode.Should().Be(HttpStatusCode.OK);
        pub.Content.Headers.ContentType!.MediaType.Should().Be("image/png");

        // صورة طالب لا تُقدَّم عبر مسار المدرسين العام
        var student = await RegisterLogin("Student");
        var me = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/profile", student)));
        (await PutAvatar(student, PngBytes())).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.GetAsync($"/api/v1/teachers/{me.GetProperty("id").GetGuid()}/avatar")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}

public sealed partial class BookingFlowTests
{
    [Fact]
    public async Task Review_author_avatar_is_served_through_the_review_and_only_while_visible()
    {
        var c = await CompletedBooking();
        var review = await Json(await PostReview(c.Student, c.BookingId, 5, "شرح ممتاز"));
        var rid = review.GetProperty("id").GetGuid();

        (await _client.GetAsync($"/api/v1/reviews/{rid}/author-avatar")).StatusCode.Should().Be(HttpStatusCode.NotFound); // لا صورة بعد
        (await PublicReviews(c.Teacher.Id)).GetProperty("items")[0].GetProperty("authorHasAvatar").GetBoolean().Should().BeFalse();

        (await PutAvatar(c.Student, PngBytes())).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PublicReviews(c.Teacher.Id)).GetProperty("items")[0].GetProperty("authorHasAvatar").GetBoolean().Should().BeTrue();
        var img = await _client.GetAsync($"/api/v1/reviews/{rid}/author-avatar");
        img.StatusCode.Should().Be(HttpStatusCode.OK);
        img.Content.Headers.ContentType!.MediaType.Should().Be("image/png");

        (await _client.GetAsync($"/api/v1/reviews/{Guid.NewGuid()}/author-avatar")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}

public sealed partial class BookingFlowTests
{
    [Fact]
    public async Task Reviewer_can_hide_their_avatar_from_public_reviews()
    {
        var c = await CompletedBooking();
        var rid = (await Json(await PostReview(c.Student, c.BookingId, 5, "شرح ممتاز"))).GetProperty("id").GetGuid();
        (await PutAvatar(c.Student, PngBytes())).StatusCode.Should().Be(HttpStatusCode.OK);

        var profile = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/profile", c.Student)));
        profile.GetProperty("showAvatarInReviews").GetBoolean().Should().BeTrue();

        var hidden = await Json(await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/me/avatar/visibility", c.Student, new { showInReviews = false })));
        hidden.GetProperty("showAvatarInReviews").GetBoolean().Should().BeFalse();
        hidden.GetProperty("hasAvatar").GetBoolean().Should().BeTrue(); // الصورة باقية لي، مخفية عن التقييمات فقط

        (await PublicReviews(c.Teacher.Id)).GetProperty("items")[0].GetProperty("authorHasAvatar").GetBoolean().Should().BeFalse();
        (await _client.GetAsync($"/api/v1/reviews/{rid}/author-avatar")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/avatar", c.Student))).StatusCode.Should().Be(HttpStatusCode.OK);

        await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/me/avatar/visibility", c.Student, new { showInReviews = true }));
        (await _client.GetAsync($"/api/v1/reviews/{rid}/author-avatar")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/me/avatar/visibility", null, new { showInReviews = false }))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
