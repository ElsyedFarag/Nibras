using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Nibras.Application.Admin;
using Nibras.Domain.Identity;

namespace Nibras.Tests;

// المرحلة 11: بحث سجل التدقيق وتقنيع الأسرار (FR-ADM-07).
public sealed partial class BookingFlowTests
{
    private async Task<Guid> SeedAudit(string action, string entityType, string entityId, string? before = null, string? after = null, Guid? actor = null)
    {
        var log = new AuditLog
        {
            ActorId = actor, Action = action, EntityType = entityType, EntityId = entityId, Before = before, After = after,
            CreatedAtUtc = DateTime.UtcNow
        };
        await Db(async d => { d.AuditLogs.Add(log); await d.SaveChangesAsync(); return 0; });
        return log.Id;
    }

    private Task<HttpResponseMessage> SearchAudit(string token, string query) =>
        _client.SendAsync(Req(HttpMethod.Get, "/api/v1/admin/audit-logs" + query, token));

    [Fact]
    public async Task Audit_search_is_admin_only()
    {
        (await _client.GetAsync("/api/v1/admin/audit-logs")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await SearchAudit(await RegisterLogin("Student"), "")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SearchAudit(Staff(Roles.Support), "")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SearchAudit(Staff(Roles.Finance), "")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SearchAudit(Staff(Roles.Admin), "")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Audit_search_filters_by_entity_actor_and_action_prefix_newest_first()
    {
        var entity = Guid.NewGuid().ToString();
        var actor = Guid.NewGuid();
        await SeedAudit("zz.first", "ZzThing", entity, actor: actor);
        await Task.Delay(20);
        await SeedAudit("zz.second", "ZzThing", entity, actor: actor);
        await SeedAudit("other.action", "ZzThing", Guid.NewGuid().ToString());

        var r = await Json(await SearchAudit(Staff(Roles.Admin), $"?entityType=ZzThing&entityId={entity}"));
        var actions = r.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("action").GetString()).ToList();
        actions.Should().Equal("zz.second", "zz.first"); // الأحدث أولًا
        r.GetProperty("totalCount").GetInt32().Should().Be(2);

        var byActor = await Json(await SearchAudit(Staff(Roles.Admin), $"?actorId={actor}"));
        byActor.GetProperty("totalCount").GetInt32().Should().Be(2);

        var prefix = await Json(await SearchAudit(Staff(Roles.Admin), $"?entityId={entity}&action=zz.sec"));
        prefix.GetProperty("items").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task Audit_search_masks_secrets_in_old_rows_when_displaying()
    {
        var entity = Guid.NewGuid().ToString();
        await SeedAudit("zz.legacy", "ZzSecret", entity,
            before: "{\"name\":\"a\",\"password\":\"P@ss\"}",
            after: "{\"nested\":{\"accessToken\":\"abc\",\"startCode\":\"1234\",\"keep\":\"ok\"},\"list\":[{\"otp\":\"999\"}]}");

        var r = await Json(await SearchAudit(Staff(Roles.Admin), $"?entityId={entity}"));
        var item = r.GetProperty("items").EnumerateArray().Single();
        item.GetProperty("before").GetProperty("password").GetString().Should().Be("***");
        item.GetProperty("before").GetProperty("name").GetString().Should().Be("a");
        var after = item.GetProperty("after");
        after.GetProperty("nested").GetProperty("accessToken").GetString().Should().Be("***");
        after.GetProperty("nested").GetProperty("startCode").GetString().Should().Be("***");
        after.GetProperty("nested").GetProperty("keep").GetString().Should().Be("ok");
        after.GetProperty("list")[0].GetProperty("otp").GetString().Should().Be("***");
        r.GetRawText().Should().NotContain("P@ss").And.NotContain("1234");
    }

    [Fact]
    public async Task Viewing_the_audit_log_is_itself_audited()
    {
        var before = await Db(d => d.AuditLogs.CountAsync(a => a.Action == "audit.searched"));
        (await SearchAudit(Staff(Roles.Admin), "?entityType=Nothing")).EnsureSuccessStatusCode();
        (await Db(d => d.AuditLogs.CountAsync(a => a.Action == "audit.searched"))).Should().Be(before + 1);
    }

    [Fact]
    public async Task Audit_search_rejects_an_inverted_period()
    {
        var resp = await SearchAudit(Staff(Roles.Admin), "?from=2026-10-10&to=2026-10-01");
        resp.StatusCode.Should().BeOneOf(HttpStatusCode.BadRequest, (HttpStatusCode)422);
    }

    [Theory]
    [InlineData("password", true)]
    [InlineData("NewPassword", true)]
    [InlineData("refresh_token", true)]
    [InlineData("webhookSecret", true)]
    [InlineData("startCode", true)]
    [InlineData("otp", true)]
    [InlineData("status", false)]
    [InlineData("footprint", false)]
    [InlineData("refundAmount", false)]
    public void Redactor_classifies_field_names(string name, bool sensitive) =>
        AuditRedactor.IsSensitive(name).Should().Be(sensitive);

    [Fact]
    public void Redactor_hides_non_json_entirely()
    {
        AuditRedactor.Redact("not json with password=abc").Should().Be("\"***\"");
        AuditRedactor.Redact(null).Should().BeNull();
    }
}
