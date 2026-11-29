using System.Net;
using FluentAssertions;

namespace Nibras.Tests;

// الباقات: حزمة حجوزات بخصم تمر بالمسار المالي المعتاد؛ لا رصيد ولا مال جديد.
public sealed partial class BookingFlowTests
{
    private async Task<Guid> MakePackage(TeacherCtx t, int sessions = 4, int discount = 10, bool active = true)
    {
        var r = await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/packages", t.Token, new
        {
            subjectId = t.SubjectId, stageId = t.StageId, mode = "Online", sessions, discountPercent = discount, isActive = active
        }));
        r.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(r)).GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> BuyPackage(string student, Guid packageId, IEnumerable<Guid> slots, string? key = null) =>
        _client.SendAsync(Req(HttpMethod.Post, "/api/v1/bookings/package", student, new
        {
            packageId, slotIds = slots.ToArray(), guardianAcknowledged = false
        }, key ?? Guid.NewGuid().ToString("N")));

    [Fact]
    public async Task Teacher_defines_a_package_and_the_public_sees_discounted_prices()
    {
        var t = await TeacherWithSlots(price: 120m);
        var id = await MakePackage(t, sessions: 4, discount: 10);

        var list = await Json(await _client.GetAsync($"/api/v1/teachers/{t.Id}/packages"));
        var p = list.EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == id);
        p.GetProperty("listPricePerSession").GetDecimal().Should().Be(120m);
        p.GetProperty("pricePerSession").GetDecimal().Should().Be(108m);
        p.GetProperty("listTotal").GetDecimal().Should().Be(480m);
        p.GetProperty("total").GetDecimal().Should().Be(432m);
        p.GetProperty("savings").GetDecimal().Should().Be(48m);

        // حدود الخصم وعدد الحصص، وعرض غير موجود، وتكرار الباقة نفسها
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/packages", t.Token, new
        { subjectId = t.SubjectId, stageId = t.StageId, mode = "Online", sessions = 5, discountPercent = 80, isActive = true })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/packages", t.Token, new
        { subjectId = t.SubjectId, stageId = t.StageId, mode = "Online", sessions = 2, discountPercent = 10, isActive = true })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/packages", t.Token, new
        { subjectId = 999999, stageId = t.StageId, mode = "Online", sessions = 5, discountPercent = 10, isActive = true })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/packages", t.Token, new
        { subjectId = t.SubjectId, stageId = t.StageId, mode = "Online", sessions = 4, discountPercent = 15, isActive = true })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // لا يعدّل غير المالك باقة غيره، والطالب لا يديرها
        var other = await TeacherWithSlots();
        (await _client.SendAsync(Req(HttpMethod.Put, $"/api/v1/teacher/packages/{id}", other.Token, new
        { subjectId = other.SubjectId, stageId = other.StageId, mode = "Online", sessions = 4, discountPercent = 20, isActive = true })))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        var student = await RegisterLogin("Student");
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/packages", student))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // الإيقاف يخفيها عن العموم؛ الحذف يزيلها
        (await _client.SendAsync(Req(HttpMethod.Put, $"/api/v1/teacher/packages/{id}", t.Token, new
        { subjectId = t.SubjectId, stageId = t.StageId, mode = "Online", sessions = 4, discountPercent = 10, isActive = false })))
            .EnsureSuccessStatusCode();
        (await Json(await _client.GetAsync($"/api/v1/teachers/{t.Id}/packages"))).GetArrayLength().Should().Be(0);
        (await _client.SendAsync(Req(HttpMethod.Delete, $"/api/v1/teacher/packages/{id}", t.Token))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/packages", t.Token)))).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Buying_a_package_creates_discounted_bookings_sharing_a_series_and_replays_by_key()
    {
        var t = await TeacherWithSlots(price: 120m);
        var pkg = await MakePackage(t, sessions: 4, discount: 10);
        var student = await RegisterLogin("Student");
        var slots = (await Slots(t.Id)).Take(4).ToList();

        var key = Guid.NewGuid().ToString("N");
        var resp = await BuyPackage(student, pkg, slots, key);
        resp.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await Json(resp);
        var series = body.GetProperty("seriesId").GetGuid();
        var bookings = body.GetProperty("bookings").EnumerateArray().ToList();
        bookings.Should().HaveCount(4);
        foreach (var b in bookings)
        {
            b.GetProperty("price").GetDecimal().Should().Be(108m);
            b.GetProperty("total").GetDecimal().Should().Be(108m);
            b.GetProperty("seriesId").GetGuid().Should().Be(series);
            b.GetProperty("packageDiscountPercent").GetInt32().Should().Be(10);
            b.GetProperty("status").GetString().Should().Be("PendingTeacherApproval");
        }

        // إعادة الطلب بالمفتاح نفسه ترجع الحجوزات نفسها بلا تكرار
        var replay = await BuyPackage(student, pkg, slots, key);
        replay.StatusCode.Should().Be(HttpStatusCode.OK);
        var again = await Json(replay);
        again.GetProperty("seriesId").GetGuid().Should().Be(series);
        again.GetProperty("bookings").EnumerateArray().Select(x => x.GetProperty("id").GetGuid())
            .Should().BeEquivalentTo(bookings.Select(x => x.GetProperty("id").GetGuid()));

        // القائمة تحمل المجموعة والخصم
        var list = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/bookings/me?pageSize=50", student)));
        list.GetProperty("items").EnumerateArray().Count(i => i.TryGetProperty("seriesId", out var s) && s.ValueKind == System.Text.Json.JsonValueKind.String
            && s.GetGuid() == series).Should().Be(4);
    }

    [Fact]
    public async Task Package_purchase_validates_slot_count_and_ignores_discount_on_single_bookings()
    {
        var t = await TeacherWithSlots(price: 120m);
        var pkg = await MakePackage(t, sessions: 4, discount: 10);
        var student = await RegisterLogin("Student");
        var slots = await Slots(t.Id);

        (await BuyPackage(student, pkg, slots.Take(3))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await BuyPackage(student, pkg, slots.Take(5))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await BuyPackage(student, pkg, [slots[0], slots[0], slots[1], slots[2]])).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await BuyPackage(t.Token, pkg, slots.Take(4))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/bookings/package", student, new
        { packageId = pkg, slotIds = slots.Take(4).ToArray() }))).StatusCode.Should().Be(HttpStatusCode.BadRequest); // بلا Idempotency-Key

        // الحجز المفرد لا يمنح الخصم مهما وُجدت باقة
        var single = await Json(await Book(student, t, slot: slots[10]));
        single.GetProperty("price").GetDecimal().Should().Be(120m);
        single.TryGetProperty("seriesId", out var sid).Should().BeTrue();
        sid.ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);

        // باقة موقوفة لا تُشترى
        var inactive = await MakePackage(t, sessions: 6, discount: 10, active: false);
        (await BuyPackage(student, inactive, slots.Skip(11).Take(6))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Package_purchase_is_all_or_nothing_when_one_slot_is_taken()
    {
        var t = await TeacherWithSlots(price: 120m);
        var pkg = await MakePackage(t, sessions: 4, discount: 10);
        var student = await RegisterLogin("Student");
        var rival = await RegisterLogin("Student");
        var slots = (await Slots(t.Id)).Take(4).ToList();

        (await Book(rival, t, slot: slots[2])).StatusCode.Should().Be(HttpStatusCode.Created);

        var key = Guid.NewGuid().ToString("N");
        var resp = await BuyPackage(student, pkg, slots, key);
        resp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCode(resp)).Should().Be("SLOT_UNAVAILABLE");

        // ما أُنشئ قبل الفشل أُلغي وفُرّجت فتراته؛ لا حجز نشط للطالب
        var mine = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/bookings/me?pageSize=50", student)));
        mine.GetProperty("items").EnumerateArray().Should().OnlyContain(i => i.GetProperty("status").GetString() == "Cancelled");
        var open = await Slots(t.Id);
        open.Should().Contain(slots[0]).And.Contain(slots[1]);

        // المفتاح المنتهي لا يُعاد استخدامه بصمت
        (await BuyPackage(student, pkg, slots, key)).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }
}
