using System.Net;
using FluentAssertions;

namespace Nibras.Tests;

// النوع وتاريخ الميلاد قابلان للتعديل من الملف الشخصي؛ الحقول الغائبة لا تمسح القيم، وحساب المستخدم للبالغين فقط.
public sealed partial class BookingFlowTests
{
    private Task<HttpResponseMessage> PutProfile(string token, object extra)
    {
        var body = new Dictionary<string, object?> { ["fullName"] = "اسم تجريبي", ["displayName"] = "تجريبي", ["locale"] = "ar", ["cityId"] = null };
        foreach (var p in extra.GetType().GetProperties()) body[p.Name] = p.GetValue(extra);
        return _client.SendAsync(Req(HttpMethod.Put, "/api/v1/me/profile", token, body));
    }

    [Fact]
    public async Task User_edits_gender_and_birth_date_and_later_saves_keep_them()
    {
        var token = await PlainUserToken();
        var ok = await PutProfile(token, new { gender = "Male", dateOfBirth = "1990-03-09" });
        ok.StatusCode.Should().Be(HttpStatusCode.OK);
        var p = await Json(ok);
        p.GetProperty("gender").GetString().Should().Be("Male");
        p.GetProperty("dateOfBirth").GetString().Should().Be("1990-03-09");

        // حفظ بلا الحقلين لا يمسحهما
        var again = await Json(await PutProfile(token, new { }));
        again.GetProperty("gender").GetString().Should().Be("Male");
        again.GetProperty("dateOfBirth").GetString().Should().Be("1990-03-09");

        var changed = await Json(await PutProfile(token, new { gender = "Female" }));
        changed.GetProperty("gender").GetString().Should().Be("Female");
        changed.GetProperty("dateOfBirth").GetString().Should().Be("1990-03-09");
    }

    [Fact]
    public async Task Birth_date_must_be_an_adult_and_sensible()
    {
        var token = await PlainUserToken();
        var minor = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-10).ToString("yyyy-MM-dd");
        (await PutProfile(token, new { dateOfBirth = minor })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PutProfile(token, new { dateOfBirth = "1850-01-01" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PutProfile(token, new { gender = "Robot" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
