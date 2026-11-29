using System.Net;
using System.Text.Json;
using FluentAssertions;
using Nibras.Application.Bookings;
using Nibras.Domain.Identity;

namespace Nibras.Tests;

// اختبارات التوفر في البحث (FR-SRCH-01/03): فلتر التوفر وفرز «الأقرب توفرًا».
public sealed partial class BookingFlowTests
{
    /// <summary>مدرس أونلاين معتمد ومنشور. days = أيام التوفر (10:00–14:00 بتوقيت الرياض)؛ null = بلا أي توفر.</summary>
    private async Task<(string Token, Guid Id)> PublishedTeacher(decimal price, DayOfWeek[]? days, string displayName = "مدرس بحث")
    {
        var token = await RegisterLogin("Teacher");
        var subjectId = await FirstId("/api/v1/subjects");
        var stageId = await FirstId("/api/v1/education-stages");

        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/profile", token, new
        {
            displayName, legalName = "مدرس اختبار", bio = "مدرس", experience = "5 سنوات",
            qualification = "بكالوريوس", languages = new[] { "ar" }, lessonModes = "Online"
        }))).EnsureSuccessStatusCode();
        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/subjects", token, new
        {
            offers = new[] { new { subjectId, stageId, mode = "Online", price, durationMinutes = 60 } }
        }))).EnsureSuccessStatusCode();
        await Upload(token, "NationalIdOrIqama", Png);
        await Upload(token, "Qualification", Pdf);
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/profile/submit", token))).EnsureSuccessStatusCode();
        var id = (await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/profile", token)))).GetProperty("userId").GetGuid();
        (await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/teachers/{id}/decision", Staff(Roles.TeacherReviewer),
            new { decision = "Approve" }))).EnsureSuccessStatusCode();
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/profile/publish", token))).EnsureSuccessStatusCode();

        if (days is not null)
        {
            var rules = days.Select(d => new
            {
                dayOfWeek = d.ToString(), startLocal = "10:00:00", endLocal = "14:00:00", slotMinutes = 60, bufferMinutes = 0, mode = "Online"
            }).ToArray();
            (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/availability-rules", token, new { rules }))).EnsureSuccessStatusCode();
        }
        return (token, id);
    }

    private static readonly DayOfWeek[] EveryDay = Enum.GetValues<DayOfWeek>();

    private static DateOnly TodayRiyadh() => Riyadh.TodayLocal(DateTime.UtcNow);

    private async Task<JsonElement> SearchBy(decimal price, string extra = "") =>
        await Json(await _client.GetAsync($"/api/v1/teachers?minPrice={price}&maxPrice={price}&pageSize=50{extra}"));

    private static List<Guid> Ids(JsonElement result) =>
        result.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();

    [Fact]
    public async Task Availability_filter_keeps_only_teachers_with_open_slots_and_cards_show_the_next_slot()
    {
        var (_, withSlots) = await PublishedTeacher(733m, EveryDay);
        var (_, noSlots) = await PublishedTeacher(733m, null);

        var all = await SearchBy(733m);
        Ids(all).Should().Contain([withSlots, noSlots]);

        var available = await SearchBy(733m, "&availableOnly=true");
        Ids(available).Should().Contain(withSlots).And.NotContain(noSlots);

        // نص البطاقة: أقرب فترة متاحة لمن له توفر فقط، وتطابق أول فترة في واجهة التوفر
        var card = all.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == withSlots);
        var next = card.GetProperty("nextAvailableUtc").GetDateTime();
        var earliest = (await Json(await _client.GetAsync($"/api/v1/teachers/{withSlots}/availability?mode=Online")))
            .EnumerateArray().Select(s => s.GetProperty("startUtc").GetDateTime()).Min();
        next.Should().Be(earliest);
        next.Should().BeAfter(DateTime.UtcNow.AddHours(2)); // بعد المهلة الدنيا للحجز (3 ساعات)

        all.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == noSlots)
            .GetProperty("nextAvailableUtc").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Nearest_availability_sort_orders_by_earliest_slot_and_puts_unavailable_teachers_last()
    {
        var farDay = TodayRiyadh().AddDays(3).DayOfWeek; // أقرب فترة له بعد يومين على الأقل، أي بعد المدرس اليومي حتمًا
        var (_, daily) = await PublishedTeacher(734m, EveryDay);
        var (_, later) = await PublishedTeacher(734m, [farDay]);
        var (_, none) = await PublishedTeacher(734m, null);

        var sorted = await SearchBy(734m, "&sort=NearestAvailability");

        Ids(sorted).Should().Equal(daily, later, none);

        // ترقيم ثابت: لا تكرار ولا فقد عبر الصفحات
        var ids = new List<Guid>();
        for (var page = 1; page <= 3; page++)
        {
            var p = await Json(await _client.GetAsync($"/api/v1/teachers?minPrice=734&maxPrice=734&sort=NearestAvailability&pageSize=1&page={page}"));
            ids.Add(Ids(p).Single());
        }
        ids.Should().Equal(daily, later, none);
    }

    [Fact]
    public async Task Availability_date_range_is_applied_in_riyadh_dates()
    {
        var (_, teacher) = await PublishedTeacher(735m, EveryDay);
        var today = TodayRiyadh();

        Ids(await SearchBy(735m, $"&availableFrom={today:yyyy-MM-dd}&availableTo={today.AddDays(30):yyyy-MM-dd}")).Should().Contain(teacher);
        Ids(await SearchBy(735m, $"&availableFrom={today.AddDays(400):yyyy-MM-dd}")).Should().NotContain(teacher);   // خارج نافذة التوليد
        Ids(await SearchBy(735m, $"&availableTo={today.AddDays(-1):yyyy-MM-dd}")).Should().NotContain(teacher);      // الماضي

        var invalid = await _client.GetAsync($"/api/v1/teachers?availableFrom={today.AddDays(5):yyyy-MM-dd}&availableTo={today:yyyy-MM-dd}");
        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_booked_slot_leaves_availability_but_the_teacher_stays_searchable()
    {
        // الحجز يزيل فترة واحدة من التوفر العام ولا يُخفي المدرس ما دامت له فترات أخرى
        var t = await TeacherWithSlots(price: 736m);
        var student = await RegisterLogin("Student");

        var before = (await Slots(t.Id)).Count;
        (await Book(student, t)).EnsureSuccessStatusCode();
        (await Slots(t.Id)).Count.Should().Be(before - 1);

        Ids(await SearchBy(736m, "&availableOnly=true")).Should().Contain(t.Id); // ما زالت له فترات أخرى
    }
}
