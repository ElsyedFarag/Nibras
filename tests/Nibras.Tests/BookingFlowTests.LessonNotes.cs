using System.Net;
using FluentAssertions;

namespace Nibras.Tests;

// ملخص الحصة والواجب: المدرس يكتب بعد الاكتمال، والطالب والمدرس فقط يقرآن.
public sealed partial class BookingFlowTests
{
    [Fact]
    public async Task Teacher_writes_lesson_note_and_student_reads_it_but_a_stranger_cannot()
    {
        var c = await CompletedBooking();
        var stranger = await PaidBooking();
        var url = $"/api/v1/bookings/{c.BookingId}/lesson-note";

        (await _client.SendAsync(Req(HttpMethod.Get, url, c.Student))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var put = await _client.SendAsync(Req(HttpMethod.Put, url, c.Teacher.Token, new { summary = "راجعنا المعادلات الخطية وحللنا أمثلة", homework = "حل التمارين 1 إلى 5" }));
        put.StatusCode.Should().Be(HttpStatusCode.OK);

        var seen = await Json(await _client.SendAsync(Req(HttpMethod.Get, url, c.Student)));
        seen.GetProperty("summary").GetString().Should().Contain("المعادلات");
        seen.GetProperty("homework").GetString().Should().Be("حل التمارين 1 إلى 5");

        (await _client.SendAsync(Req(HttpMethod.Get, url, stranger.Student))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        // الطالب لا يكتب ملخصًا
        (await _client.SendAsync(Req(HttpMethod.Put, url, c.Student, new { summary = "محاولة كتابة من الطالب", homework = "" }))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Lesson_note_needs_a_completed_booking_and_a_real_summary_and_notifies_once()
    {
        var early = await PaidBooking(); // مؤكد وغير مكتمل
        (await _client.SendAsync(Req(HttpMethod.Put, $"/api/v1/bookings/{early.BookingId}/lesson-note", early.Teacher.Token, new { summary = "ملخص طويل بما يكفي", homework = "" })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var c = await CompletedBooking();
        var url = $"/api/v1/bookings/{c.BookingId}/lesson-note";
        (await _client.SendAsync(Req(HttpMethod.Put, url, c.Teacher.Token, new { summary = "قصير", homework = "" }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await _client.SendAsync(Req(HttpMethod.Put, url, c.Teacher.Token, new { summary = "الملخص الأول للحصة كاملًا", homework = "" }))).EnsureSuccessStatusCode();
        var edited = await Json(await _client.SendAsync(Req(HttpMethod.Put, url, c.Teacher.Token, new { summary = "الملخص بعد التعديل للحصة", homework = "واجب جديد" })));
        edited.GetProperty("homework").GetString().Should().Be("واجب جديد");

        (await NotificationsOfType(c.Student, "lesson.note")).Should().Be(1);
    }
}
