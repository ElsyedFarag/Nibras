using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nibras.Application.Abstractions;
using Nibras.Application.Teachers;
using Nibras.Domain.Identity;
using Nibras.Infrastructure.Persistence;

namespace Nibras.Tests;

public sealed class TeacherFlowTests(NibrasFactory factory) : IClassFixture<NibrasFactory>
{
    private const string Password = "Str0ngPassw0rd";

    private static readonly byte[] Pdf = "%PDF-1.4\n1 0 obj\n<<>>\nendobj\n%%EOF"u8.ToArray();
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D];

    private readonly HttpClient _client = factory.CreateClient(
        new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });

    // ───────── مساعدات ─────────

    private static string NewPhone() => "+9665" + Random.Shared.Next(10_000_000, 99_999_999);

    private HttpRequestMessage Req(HttpMethod m, string url, string? token = null, object? body = null)
    {
        var r = new HttpRequestMessage(m, url);
        if (token is not null) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) r.Content = JsonContent.Create(body);
        return r;
    }

    private async Task<JsonElement> Json(HttpResponseMessage resp) => await resp.Content.ReadFromJsonAsync<JsonElement>();

    private async Task<string> RegisterLogin(string role, string gender = "Female")
    {
        var phone = NewPhone();
        (await _client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            identifier = phone, password = Password, fullName = "مدرس اختبار", role,
            gender, confirmedAdult = true, termsVersion = "1.0", privacyVersion = "1.0"
        })).StatusCode.Should().Be(HttpStatusCode.Accepted);

        var code = factory.Otp.LastCodeFor(phone, OtpPurpose.VerifyAccount);
        (await _client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { identifier = phone, code })).EnsureSuccessStatusCode();

        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = phone, password = Password });
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await Json(login)).GetProperty("accessToken").GetString()!;
    }

    private string StaffToken(string role, bool mfa = true)
    {
        using var scope = factory.Services.CreateScope();
        var tokens = scope.ServiceProvider.GetRequiredService<ITokenService>();
        return tokens.CreateAccessToken(new AppUser { UserName = "staff@example.com", TwoFactorEnabled = !mfa }, [role], Guid.NewGuid(), mfa).Value;
    }

    private async Task<int> FirstId(string url)
    {
        var arr = await Json(await _client.GetAsync(url));
        return arr[0].GetProperty("id").GetInt32();
    }

    private async Task<(int Id, int CityId)> CreateDistrict(string name)
    {
        var admin = StaffToken(Roles.Admin);
        var cityId = await FirstId("/api/v1/cities");
        var resp = await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/admin/catalog/districts", admin,
            new { cityId, nameAr = name, nameEn = name, isActive = true }));
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        return ((await Json(resp)).GetProperty("id").GetInt32(), cityId);
    }

    private async Task<HttpResponseMessage> Upload(string token, string type, byte[] bytes)
    {
        var content = new MultipartFormDataContent
        {
            { new StringContent(type), "documentType" },
            { new ByteArrayContent(bytes), "file", "doc.bin" }
        };
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/teacher/documents") { Content = content };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await _client.SendAsync(req);
    }

    private object ProfileBody(string displayName = "الأستاذة نور", string legal = "نور اختبار", string bio = "مدرسة رياضيات",
        string qualification = "بكالوريوس رياضيات", string modes = "Online") => new
    {
        displayName, legalName = legal, bio, experience = "5 سنوات", qualification,
        languages = new[] { "ar", "en" }, lessonModes = modes
    };

    private async Task<HttpResponseMessage> PutOffers(string token, decimal price, string mode = "Online", int duration = 60,
        int? subjectId = null, int? stageId = null)
    {
        subjectId ??= await FirstId("/api/v1/subjects");
        stageId ??= await FirstId("/api/v1/education-stages");
        return await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/subjects", token,
            new { offers = new[] { new { subjectId, stageId, mode, price, durationMinutes = duration } } }));
    }

    /// <summary>يجهّز مدرسًا Online قابلًا للإرسال: ملف + عرض + مستندان.</summary>
    private async Task<(string Token, Guid Id)> SubmittableTeacher(decimal price = 100m, string gender = "Female", string displayName = "الأستاذة نور")
    {
        var token = await RegisterLogin("Teacher", gender);
        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/profile", token, ProfileBody(displayName))))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await PutOffers(token, price)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Upload(token, "NationalIdOrIqama", Png)).StatusCode.Should().Be(HttpStatusCode.Created);
        (await Upload(token, "Qualification", Pdf)).StatusCode.Should().Be(HttpStatusCode.Created);

        var profile = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/profile", token)));
        return (token, profile.GetProperty("userId").GetGuid());
    }

    private async Task<HttpResponseMessage> Submit(string token) =>
        await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/profile/submit", token));

    private async Task<HttpResponseMessage> Decide(Guid id, string decision, string? reason = null, string? reviewer = null) =>
        await _client.SendAsync(Req(HttpMethod.Post, $"/api/v1/admin/teachers/{id}/decision",
            reviewer ?? StaffToken(Roles.TeacherReviewer), new { decision, reason }));

    private async Task<(string Token, Guid Id)> ApprovedPublishedTeacher(decimal price = 100m, string gender = "Female",
        string displayName = "الأستاذة نور")
    {
        var (token, id) = await SubmittableTeacher(price, gender, displayName);
        (await Submit(token)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Decide(id, "Approve")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/profile/publish", token))).StatusCode.Should().Be(HttpStatusCode.OK);
        return (token, id);
    }

    private async Task<bool> InSearch(Guid id, string query = "")
    {
        var res = await Json(await _client.GetAsync("/api/v1/teachers?pageSize=50" + query));
        return res.GetProperty("items").EnumerateArray().Any(i => i.GetProperty("id").GetGuid() == id);
    }

    private static async Task<string?> FirstErrorCode(HttpResponseMessage r) =>
        (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors")[0].GetProperty("code").GetString();

    // ───────── الكتالوج ─────────

    [Fact]
    public async Task Catalog_is_public_and_seeded_and_admin_can_add_districts()
    {
        (await _client.GetAsync("/api/v1/subjects")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(await _client.GetAsync("/api/v1/education-stages"))).GetArrayLength().Should().BeGreaterThan(10);

        var (districtId, cityId) = await CreateDistrict("حي اختبار الكتالوج");
        var districts = await Json(await _client.GetAsync($"/api/v1/cities/{cityId}/districts"));
        districts.EnumerateArray().Any(d => d.GetProperty("id").GetInt32() == districtId).Should().BeTrue();

        (await _client.GetAsync("/api/v1/cities/999999/districts")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Catalog_admin_endpoints_require_admin_with_mfa()
    {
        var body = new { nameAr = "س", nameEn = "S", category = "c", isActive = true };

        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/admin/catalog/subjects", null, body)))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/admin/catalog/subjects", StaffToken(Roles.Admin, mfa: false), body)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/admin/catalog/subjects", StaffToken(Roles.TeacherReviewer), body)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ───────── المعيار: مدرس يُعتمد ويظهر في البحث (FR-TCH-05/06) ─────────

    [Fact]
    public async Task Teacher_is_visible_only_after_approval_and_publish()
    {
        var (token, id) = await SubmittableTeacher();

        // Draft: لا يظهر
        (await InSearch(id)).Should().BeFalse();
        (await _client.GetAsync($"/api/v1/teachers/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await Submit(token)).StatusCode.Should().Be(HttpStatusCode.OK);

        // PendingReview: لا يظهر
        (await InSearch(id)).Should().BeFalse();

        // لا يمكن النشر قبل الاعتماد
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/profile/publish", token)))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await Decide(id, "Approve")).StatusCode.Should().Be(HttpStatusCode.OK);

        // Approved وغير منشور: لا يظهر
        (await InSearch(id)).Should().BeFalse();

        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/profile/publish", token))).EnsureSuccessStatusCode();

        (await InSearch(id)).Should().BeTrue();
        (await _client.GetAsync($"/api/v1/teachers/{id}")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Suspending_removes_teacher_from_search_and_blocks_republish()
    {
        var (token, id) = await ApprovedPublishedTeacher();
        (await InSearch(id)).Should().BeTrue();

        (await Decide(id, "Suspend")).StatusCode.Should().Be(HttpStatusCode.BadRequest); // السبب مطلوب
        (await Decide(id, "Suspend", "مخالفة اختبارية")).StatusCode.Should().Be(HttpStatusCode.OK);

        (await InSearch(id)).Should().BeFalse();
        (await _client.GetAsync($"/api/v1/teachers/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/profile/publish", token)))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        // إعادة التفعيل لا تنشر تلقائيًا
        (await Decide(id, "Approve")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await InSearch(id)).Should().BeFalse();
    }

    [Fact]
    public async Task Invalid_transitions_return_409_and_reject_requires_reason()
    {
        var (token, id) = await SubmittableTeacher();

        (await Decide(id, "Approve")).StatusCode.Should().Be(HttpStatusCode.Conflict); // Draft لا يُعتمد
        (await Submit(token)).EnsureSuccessStatusCode();
        (await Submit(token)).StatusCode.Should().Be(HttpStatusCode.Conflict);          // مُرسل سابقًا

        (await Decide(id, "Reject")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var rejected = await Decide(id, "Reject", "المؤهل غير واضح");
        rejected.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(rejected)).GetProperty("status").GetString().Should().Be("Rejected");

        // المرفوض يعدّل ويعيد الإرسال؛ مستنداته المرفوضة لا تُحتسب فيحتاج رفع جديد
        (await Submit(token)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Upload(token, "NationalIdOrIqama", Png)).EnsureSuccessStatusCode();
        (await Upload(token, "Qualification", Pdf)).EnsureSuccessStatusCode();
        (await Submit(token)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Submit_lists_all_missing_requirements()
    {
        var token = await RegisterLogin("Teacher");
        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/profile", token, ProfileBody()))).EnsureSuccessStatusCode();

        var resp = await Submit(token);

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var errors = (await Json(resp)).GetProperty("errors");
        errors.GetArrayLength().Should().BeGreaterThanOrEqualTo(3); // عرض + هوية + مؤهل
    }

    // ───────── الصلاحيات ─────────

    [Fact]
    public async Task Review_endpoints_are_restricted_to_reviewers_with_mfa()
    {
        var teacherToken = await RegisterLogin("Teacher");
        var id = Guid.NewGuid();

        (await _client.GetAsync("/api/v1/admin/teachers/pending")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/teachers/pending", teacherToken))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/teachers/pending", StaffToken(Roles.TeacherReviewer, mfa: false))))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/teachers/pending", StaffToken(Roles.Support)))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/teachers/pending", StaffToken(Roles.TeacherReviewer)))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/teachers/pending", StaffToken(Roles.Admin)))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/admin/documents/{id}/download-url", teacherToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Teacher_endpoints_reject_customers()
    {
        var student = await RegisterLogin("Student");
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/profile", student))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.GetAsync("/api/v1/teacher/profile")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ───────── التحقق من المدخلات (FR-TCH-02/03) ─────────

    [Fact]
    public async Task Offer_rules_are_enforced()
    {
        var token = await RegisterLogin("Teacher");
        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/profile", token, ProfileBody(modes: "Online")))).EnsureSuccessStatusCode();

        (await PutOffers(token, 5m)).StatusCode.Should().Be(HttpStatusCode.BadRequest);        // أقل من الحد
        (await PutOffers(token, 5000m)).StatusCode.Should().Be(HttpStatusCode.BadRequest);     // أعلى من الحد
        (await PutOffers(token, 100.555m)).StatusCode.Should().Be(HttpStatusCode.BadRequest);  // أكثر من خانتين
        (await PutOffers(token, 100m, duration: 77)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PutOffers(token, 100m, mode: "Home")).StatusCode.Should().Be(HttpStatusCode.BadRequest); // نمط غير مفعّل
        (await PutOffers(token, 100m, subjectId: 999999)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PutOffers(token, 100m)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ───────── المستندات (FR-TCH-04) ─────────

    [Fact]
    public async Task Document_upload_validates_size_and_real_type()
    {
        var token = await RegisterLogin("Teacher");
        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/profile", token, ProfileBody()))).EnsureSuccessStatusCode();

        var tooBig = new byte[(5 * 1024 * 1024) + 10];
        Array.Copy(Pdf, tooBig, Pdf.Length);
        (await Upload(token, "Qualification", tooBig)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await Upload(token, "Qualification", "هذا ليس PDF"u8.ToArray())).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Upload(token, "Qualification", "<html></html>"u8.ToArray())).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var ok = await Upload(token, "Qualification", Pdf);
        ok.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await ok.Content.ReadAsStringAsync();
        body.ToLowerInvariant().Should().NotContain("storagekey").And.NotContain("fileid"); // لا تسريب لمفاتيح التخزين
    }

    [Fact]
    public async Task Document_download_needs_a_signed_unexpired_link_and_is_audited()
    {
        var (token, id) = await SubmittableTeacher();
        var docs = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/documents", token)));
        var docId = docs[0].GetProperty("id").GetGuid();

        var reviewer = StaffToken(Roles.TeacherReviewer);
        var issued = await _client.SendAsync(Req(HttpMethod.Get, $"/api/v1/admin/documents/{docId}/download-url", reviewer));
        issued.StatusCode.Should().Be(HttpStatusCode.OK);
        var url = (await Json(issued)).GetProperty("url").GetString()!;
        url.Should().StartWith("/api/v1/files/documents/");

        // الرابط الموقّع يعمل دون Bearer ويعيد الملف الأصلي
        var file = await _client.GetAsync(url);
        file.StatusCode.Should().Be(HttpStatusCode.OK);
        file.Content.Headers.ContentDisposition?.DispositionType.Should().Be("attachment");
        var bytes = await file.Content.ReadAsByteArrayAsync();
        (bytes.SequenceEqual(Png) || bytes.SequenceEqual(Pdf)).Should().BeTrue();

        // رابط معدَّل أو عشوائي = 404
        (await _client.GetAsync(url[..^3] + "abc")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.GetAsync("/api/v1/files/documents/garbage")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // كل اطلاع مسجَّل
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
        var actions = await db.AuditLogs.Where(a => a.EntityId == docId.ToString()).Select(a => a.Action).ToListAsync();
        actions.Should().Contain("teacher_document.url_issued").And.Contain("teacher_document.downloaded");
        _ = id;
    }

    // ───────── FR-TCH-05: التدقيق ─────────

    [Fact]
    public async Task Every_status_transition_is_audited_with_actor()
    {
        var (token, id) = await SubmittableTeacher();
        (await Submit(token)).EnsureSuccessStatusCode();
        (await Decide(id, "Approve")).EnsureSuccessStatusCode();

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
        var logs = await db.AuditLogs.Where(a => a.EntityType == "TeacherProfile" && a.EntityId == id.ToString()).ToListAsync();

        logs.Select(l => l.Action).Should().Contain(["teacher.submitted", "teacher.decision.approve"]);
        logs.Single(l => l.Action == "teacher.decision.approve").ActorId.Should().NotBeNull();
    }

    // ───────── FR-TCH-07: التعديل الجوهري ─────────

    [Fact]
    public async Task Material_change_keeps_published_version_until_reviewer_approves()
    {
        var (token, id) = await ApprovedPublishedTeacher(price: 150m);

        // غير جوهري: فوري
        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/profile", token,
            ProfileBody(bio: "نبذة محدّثة فورًا")))).EnsureSuccessStatusCode();
        (await Json(await _client.GetAsync($"/api/v1/teachers/{id}"))).GetProperty("bio").GetString().Should().Be("نبذة محدّثة فورًا");

        // جوهري: السعر/المادة → طلب تغيير، والمنشور كما هو
        var changed = await PutOffers(token, 250m);
        changed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(changed)).GetProperty("pendingChange").ValueKind.Should().Be(JsonValueKind.Object);

        var publicView = await Json(await _client.GetAsync($"/api/v1/teachers/{id}"));
        publicView.GetProperty("offers")[0].GetProperty("price").GetDecimal().Should().Be(150m);

        // المراجع يراه في قائمة الانتظار كطلب تغيير
        var pending = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/teachers/pending?pageSize=50", StaffToken(Roles.TeacherReviewer))));
        pending.GetProperty("items").EnumerateArray()
            .Any(i => i.GetProperty("userId").GetGuid() == id && i.GetProperty("reviewType").GetString() == "ChangeRequest")
            .Should().BeTrue();

        (await Decide(id, "Approve")).StatusCode.Should().Be(HttpStatusCode.OK);

        publicView = await Json(await _client.GetAsync($"/api/v1/teachers/{id}"));
        publicView.GetProperty("offers")[0].GetProperty("price").GetDecimal().Should().Be(250m);
        (await InSearch(id)).Should().BeTrue(); // بقي منشورًا طوال الوقت
    }

    [Fact]
    public async Task Rejected_material_change_leaves_published_version_untouched()
    {
        var (token, id) = await ApprovedPublishedTeacher(price: 150m);
        (await PutOffers(token, 300m)).EnsureSuccessStatusCode();

        var rej = await Decide(id, "Reject", "السعر غير مبرر");
        rej.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(rej)).GetProperty("status").GetString().Should().Be("Approved");

        (await Json(await _client.GetAsync($"/api/v1/teachers/{id}"))).GetProperty("offers")[0]
            .GetProperty("price").GetDecimal().Should().Be(150m);
    }

    [Fact]
    public async Task Changing_legal_name_after_approval_creates_a_change_request_not_a_direct_edit()
    {
        var (token, _) = await ApprovedPublishedTeacher();

        var resp = await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/profile", token, ProfileBody(legal: "اسم قانوني جديد")));
        var json = await Json(resp);

        json.GetProperty("legalName").GetString().Should().Be("نور اختبار");
        json.GetProperty("pendingChange").GetProperty("payload").GetProperty("legalName").GetString().Should().Be("اسم قانوني جديد");
    }

    // ───────── البحث (FR-SRCH-01/03/04) ─────────

    [Fact]
    public async Task Search_filters_by_price_and_sorts_with_stable_paging()
    {
        // أسعار فريدة لهذا الاختبار لتفادي تداخل بقية الاختبارات في نفس القاعدة
        var (_, a) = await ApprovedPublishedTeacher(price: 777m, displayName: "مدرس أ");
        var (_, b) = await ApprovedPublishedTeacher(price: 778m, displayName: "مدرس ب");
        var (_, c) = await ApprovedPublishedTeacher(price: 779m, displayName: "مدرس ج");

        var asc = await Json(await _client.GetAsync("/api/v1/teachers?minPrice=777&maxPrice=779&sort=PriceAsc&pageSize=50"));
        asc.GetProperty("totalCount").GetInt32().Should().Be(3);
        asc.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).Should().Equal(a, b, c);

        var desc = await Json(await _client.GetAsync("/api/v1/teachers?minPrice=777&maxPrice=779&sort=PriceDesc&pageSize=50"));
        desc.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).Should().Equal(c, b, a);

        (await InSearch(a, "&minPrice=778")).Should().BeFalse();

        // ترقيم ثابت: لا تكرار ولا فقد عبر الصفحات
        var ids = new List<Guid>();
        for (var page = 1; page <= 3; page++)
        {
            var p = await Json(await _client.GetAsync($"/api/v1/teachers?minPrice=777&maxPrice=779&sort=PriceAsc&pageSize=1&page={page}"));
            p.GetProperty("items").GetArrayLength().Should().Be(1);
            ids.Add(p.GetProperty("items")[0].GetProperty("id").GetGuid());
        }
        ids.Should().Equal(a, b, c);

        // الترتيب الافتراضي ثابت بين نداءين متتاليين
        var r1 = await Json(await _client.GetAsync("/api/v1/teachers?minPrice=777&maxPrice=779&pageSize=50"));
        var r2 = await Json(await _client.GetAsync("/api/v1/teachers?minPrice=777&maxPrice=779&pageSize=50"));
        r1.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid())
            .Should().Equal(r2.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));
    }

    [Fact]
    public async Task Search_validates_parameters()
    {
        (await _client.GetAsync("/api/v1/teachers?pageSize=1000")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.GetAsync("/api/v1/teachers?page=0")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.GetAsync("/api/v1/teachers?minPrice=500&maxPrice=100")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.GetAsync("/api/v1/teachers?mode=Both")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.GetAsync("/api/v1/teachers?sort=Nonsense")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.GetAsync("/api/v1/teachers?mode=Online&cityId=1")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Search_filters_by_mode_and_teacher_gender()
    {
        var (_, female) = await ApprovedPublishedTeacher(price: 811m, gender: "Female");
        var (_, male) = await ApprovedPublishedTeacher(price: 812m, gender: "Male");

        (await InSearch(female, "&minPrice=811&maxPrice=812&teacherGender=Female")).Should().BeTrue();
        (await InSearch(male, "&minPrice=811&maxPrice=812&teacherGender=Female")).Should().BeFalse();
        (await InSearch(male, "&minPrice=811&maxPrice=812&teacherGender=Male")).Should().BeTrue();

        (await InSearch(female, "&minPrice=811&maxPrice=812&mode=Online")).Should().BeTrue();
        (await InSearch(female, "&minPrice=811&maxPrice=812&mode=Home")).Should().BeFalse(); // عرضه أونلاين فقط
    }

    [Fact]
    public async Task Home_teacher_needs_criminal_record_and_service_area_and_is_found_by_district()
    {
        var token = await RegisterLogin("Teacher");
        var (districtId, cityId) = await CreateDistrict("حي الدروس المنزلية");

        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/profile", token, ProfileBody(modes: "Both")))).EnsureSuccessStatusCode();
        (await PutOffers(token, 833m, mode: "Both")).EnsureSuccessStatusCode();
        (await Upload(token, "NationalIdOrIqama", Png)).EnsureSuccessStatusCode();
        (await Upload(token, "Qualification", Pdf)).EnsureSuccessStatusCode();

        (await Submit(token)).StatusCode.Should().Be(HttpStatusCode.BadRequest); // ينقصه صحيفة جنائية وحي

        (await Upload(token, "CriminalRecord", Pdf)).EnsureSuccessStatusCode();
        var areas = await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/service-areas", token,
            new { areas = new[] { new { districtId, travelFee = 20m, isActive = true } } }));
        areas.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Submit(token)).StatusCode.Should().Be(HttpStatusCode.OK);

        var profile = await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/teacher/profile", token)));
        var id = profile.GetProperty("userId").GetGuid();
        (await Decide(id, "Approve")).EnsureSuccessStatusCode();
        (await _client.SendAsync(Req(HttpMethod.Post, "/api/v1/teacher/profile/publish", token))).EnsureSuccessStatusCode();

        (await InSearch(id, $"&districtId={districtId}")).Should().BeTrue();
        (await InSearch(id, $"&cityId={cityId}&mode=Home")).Should().BeTrue();
        (await InSearch(id, "&districtId=999999")).Should().BeFalse();

        var detail = await Json(await _client.GetAsync($"/api/v1/teachers/{id}"));
        detail.GetProperty("serviceAreas")[0].GetProperty("travelFee").GetDecimal().Should().Be(20m);
    }

    [Fact]
    public async Task Service_areas_are_rejected_for_online_only_teachers()
    {
        var token = await RegisterLogin("Teacher");
        var (districtId, _) = await CreateDistrict("حي للاختبار السلبي");
        (await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/profile", token, ProfileBody(modes: "Online")))).EnsureSuccessStatusCode();

        var resp = await _client.SendAsync(Req(HttpMethod.Put, "/api/v1/teacher/service-areas", token,
            new { areas = new[] { new { districtId, travelFee = 10m, isActive = true } } }));

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // ───────── FR-SRCH-02: عقد الخصوصية ─────────

    private static readonly string[] ForbiddenFragments =
        ["phone", "email", "address", "document", "legalname", "qualification", "verification", "status", "reason", "storage", "reliability", "userid", "password"];

    [Fact]
    public async Task Public_json_never_exposes_private_fields()
    {
        var (_, id) = await ApprovedPublishedTeacher(price: 844m);

        var search = await (await _client.GetAsync("/api/v1/teachers?minPrice=844&maxPrice=844")).Content.ReadAsStringAsync();
        var detail = await (await _client.GetAsync($"/api/v1/teachers/{id}")).Content.ReadAsStringAsync();

        foreach (var body in new[] { search, detail })
        {
            var keys = CollectKeys(JsonDocument.Parse(body).RootElement).Select(k => k.ToLowerInvariant()).ToList();
            foreach (var bad in ForbiddenFragments)
                keys.Where(k => k.Contains(bad)).Should().BeEmpty($"public JSON must not expose '{bad}'");
        }
    }

    [Fact]
    public void Public_dtos_do_not_declare_private_members()
    {
        Type[] publicTypes = [typeof(TeacherCardDto), typeof(TeacherPublicDto), typeof(PublicOfferDto), typeof(PublicServiceAreaDto), typeof(SubjectRefDto)];
        var names = publicTypes.SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Select(p => p.Name.ToLowerInvariant()).ToList();

        foreach (var bad in ForbiddenFragments)
            names.Where(n => n.Contains(bad)).Should().BeEmpty($"public DTOs must not declare '{bad}'");
    }

    private static IEnumerable<string> CollectKeys(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject())
                {
                    yield return p.Name;
                    foreach (var k in CollectKeys(p.Value)) yield return k;
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in e.EnumerateArray())
                    foreach (var k in CollectKeys(item)) yield return k;
                break;
        }
    }

    // ───────── الترتيب (FR-SRCH-04) ─────────

    [Fact]
    public async Task Default_ranking_prefers_higher_weighted_rating()
    {
        var (_, lowId) = await ApprovedPublishedTeacher(price: 855m, displayName: "منخفض");
        var (_, highId) = await ApprovedPublishedTeacher(price: 856m, displayName: "مرتفع");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NibrasDbContext>();
            var low = await db.TeacherProfiles.SingleAsync(t => t.UserId == lowId);
            var high = await db.TeacherProfiles.SingleAsync(t => t.UserId == highId);
            low.RatingAverage = 3.0m; low.RatingCount = 50;
            high.RatingAverage = 4.9m; high.RatingCount = 50;
            await db.SaveChangesAsync();
        }

        var res = await Json(await _client.GetAsync("/api/v1/teachers?minPrice=855&maxPrice=856&pageSize=50"));
        res.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).Should().Equal(highId, lowId);

        var byRating = await Json(await _client.GetAsync("/api/v1/teachers?minPrice=855&maxPrice=856&sort=RatingDesc"));
        byRating.GetProperty("items")[0].GetProperty("id").GetGuid().Should().Be(highId);

        (await InSearch(lowId, "&minPrice=855&maxPrice=856&minRating=4")).Should().BeFalse();
    }
}
