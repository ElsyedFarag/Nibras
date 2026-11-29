using System.Net;
using FluentAssertions;

namespace Nibras.Tests;

public sealed partial class BookingFlowTests
{
    [Fact]
    public async Task Health_is_a_light_liveness_probe_and_ready_checks_the_database()
    {
        var live = await _client.GetAsync("/health");
        live.StatusCode.Should().Be(HttpStatusCode.OK);
        (await live.Content.ReadAsStringAsync()).Should().Be("Healthy");

        var ready = await _client.GetAsync("/health/ready");
        ready.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ready.Content.ReadAsStringAsync()).Should().Be("Healthy");
    }
}
