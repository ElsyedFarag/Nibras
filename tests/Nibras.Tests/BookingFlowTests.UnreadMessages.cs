using System.Net;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Nibras.Infrastructure.Notifications;

namespace Nibras.Tests;

// إشعار الرسالة الجديدة وعدّاد غير المقروء لكل حجز.
public sealed partial class BookingFlowTests
{
    private async Task<JsonElementList> Unread(string token) =>
        new((await Json(await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/unread-messages", token)))).EnumerateArray().ToList());

    private sealed record JsonElementList(List<System.Text.Json.JsonElement> Items)
    {
        public int CountFor(Guid bookingId) =>
            Items.Where(i => i.GetProperty("bookingId").GetGuid() == bookingId).Select(i => i.GetProperty("count").GetInt32()).FirstOrDefault();
    }

    [Fact]
    public async Task A_message_notifies_only_the_other_party_and_counts_until_the_chat_is_opened()
    {
        var (t, student, id) = await AcceptedBooking();

        (await SendMessage(student, id, "هل نبدأ بالتفاضل؟")).StatusCode.Should().Be(HttpStatusCode.Created);
        (await SendMessage(student, id, "ومتى المراجعة؟")).StatusCode.Should().Be(HttpStatusCode.Created);

        (await NotificationTypes(t.Token)).Count(x => x == "message.new").Should().Be(2);
        (await NotificationTypes(student)).Should().NotContain("message.new");     // المرسل لا يُشعَر برسالته
        (await Unread(t.Token)).CountFor(id).Should().Be(2);
        (await Unread(student)).CountFor(id).Should().Be(0);

        // الإشعار داخلي فقط: لا بريد ولا SMS عن كل رسالة
        factory.Services.GetRequiredService<InMemoryOutboundNotifier>().Sent
            .Should().NotContain(s => s.Type == "message.new");

        // غريب لا يقرأ ولا يعلّم
        var stranger = await RegisterLogin("Student");
        (await _client.SendAsync(Req(HttpMethod.Post, $"{MessagesUrl(id)}/read", stranger))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Unread(t.Token)).CountFor(id).Should().Be(2);

        // فتح المحادثة يصفّر العدّاد للطرف الذي فتحها فقط
        (await _client.SendAsync(Req(HttpMethod.Post, $"{MessagesUrl(id)}/read", t.Token))).EnsureSuccessStatusCode();
        (await Unread(t.Token)).CountFor(id).Should().Be(0);

        (await SendMessage(t.Token, id, "نبدأ غدًا.")).StatusCode.Should().Be(HttpStatusCode.Created);
        (await Unread(student)).CountFor(id).Should().Be(1);
        (await Unread(t.Token)).CountFor(id).Should().Be(0);
    }

    [Fact]
    public async Task Unread_endpoint_requires_authentication()
    {
        (await _client.SendAsync(Req(HttpMethod.Get, "/api/v1/me/unread-messages"))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
