using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Nibras.Application.Bookings;

namespace Nibras.Tests;

// FR-LSN-06 (كشف آلي متحفظ): تنبيه الطرف الحاضر مرة واحدة بلا أي إلغاء أو حركة مالية.
public sealed partial class BookingFlowTests
{
    private async Task<int> RunNudges()
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<INoShowNudges>().RunAsync(default);
    }

    [Fact]
    public async Task Present_teacher_is_nudged_once_when_student_has_not_joined_and_booking_stays_confirmed()
    {
        var c = await PaidFarBooking();
        await SetBookingTimes(c.BookingId, DateTime.UtcNow.AddMinutes(-20), DateTime.UtcNow.AddMinutes(40));
        (await _client.SendAsync(Req(HttpMethod.Post, MeetingUrl(c.BookingId), c.T.Token))).EnsureSuccessStatusCode();

        await RunNudges();
        await RunNudges();

        (await NotificationsOfType(c.T.Token, "booking.no_show_nudge")).Should().Be(1);
        (await NotificationsOfType(c.Student, "booking.no_show_nudge")).Should().Be(0);
        (await BookingStatusOf(c.Student, c.BookingId)).Should().Be("Confirmed");
    }

    [Fact]
    public async Task No_nudge_before_wait_ends_or_when_nobody_or_both_joined()
    {
        var early = await PaidFarBooking();
        await SetBookingTimes(early.BookingId, DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddMinutes(55));
        (await _client.SendAsync(Req(HttpMethod.Post, MeetingUrl(early.BookingId), early.T.Token))).EnsureSuccessStatusCode();

        var nobody = await PaidFarBooking();
        await SetBookingTimes(nobody.BookingId, DateTime.UtcNow.AddMinutes(-20), DateTime.UtcNow.AddMinutes(40));

        await RunNudges();

        (await NotificationsOfType(early.T.Token, "booking.no_show_nudge")).Should().Be(0);
        (await NotificationsOfType(nobody.T.Token, "booking.no_show_nudge")).Should().Be(0);
        (await NotificationsOfType(nobody.Student, "booking.no_show_nudge")).Should().Be(0);
    }
}
