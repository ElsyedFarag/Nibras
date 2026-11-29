using System.Net;
using System.Text;
using FluentAssertions;
using Nibras.Application.Bookings;

namespace Nibras.Tests;

// تصدير الحصة المؤكدة كملف تقويم .ics
public sealed partial class BookingFlowTests
{
    [Fact]
    public async Task Both_parties_download_the_calendar_file_of_a_confirmed_lesson_and_strangers_do_not()
    {
        var c = await PaidBooking();
        var stranger = await PaidBooking();

        foreach (var token in new[] { c.Student, c.Teacher.Token })
        {
            var res = await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{c.BookingId}/calendar.ics", token));
            res.StatusCode.Should().Be(HttpStatusCode.OK);
            res.Content.Headers.ContentType!.MediaType.Should().Be("text/calendar");
            var ics = await res.Content.ReadAsStringAsync();
            ics.Should().StartWith("BEGIN:VCALENDAR").And.Contain("BEGIN:VEVENT").And.Contain($"UID:{c.BookingId:N}@nibras").And.Contain("DTSTART:").And.Contain("END:VCALENDAR");
            ics.Should().NotContain("http"); // لا رابط اجتماع ولا عنوان
        }

        (await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{c.BookingId}/calendar.ics", stranger.Student))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Calendar_file_is_refused_for_a_lesson_that_is_not_confirmed()
    {
        var c = await PayableBooking(); // لم يُدفع بعد
        (await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/bookings/{c.BookingId}/calendar.ics", c.Student))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public void Ics_builder_escapes_text_and_folds_long_lines_without_splitting_characters()
    {
        var start = new DateTime(2030, 1, 5, 14, 0, 0, DateTimeKind.Utc);
        var ics = IcsBuilder.Build(Guid.Empty, "درس; رياضيات, الصف الأول", new string('ع', 120) + "\nسطر ثانٍ", start, start.AddHours(1), start);

        ics.Should().Contain("DTSTART:20300105T140000Z").And.Contain("DTEND:20300105T150000Z");
        ics.Should().Contain("SUMMARY:درس\\; رياضيات\\, الصف الأول");
        foreach (var line in ics.Split("\r\n"))
            Encoding.UTF8.GetByteCount(line).Should().BeLessThanOrEqualTo(75);
        ics.Replace("\r\n ", "").Should().Contain(new string('ع', 120) + "\\nسطر ثانٍ"); // يعود النص كاملًا بعد فك الطي
    }
}
