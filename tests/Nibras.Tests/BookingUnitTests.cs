using FluentAssertions;
using Nibras.Application.Bookings;
using Nibras.Domain.Bookings;
using Nibras.Domain.Common;
using Nibras.Domain.Teachers;

namespace Nibras.Tests;

public class CancellationPolicyTests
{
    private static readonly DateTime Now = new(2026, 11, 1, 6, 0, 0, DateTimeKind.Utc);
    private static readonly CancellationTerms Terms = new(24, 6, 50);

    // مثال الوثيقة: سعر 120 + انتقال 20
    private static RefundDecision Student(double hoursBefore) =>
        CancellationPolicy.ForStudent(new Money(120m), new Money(20m), Now.AddHours(hoursBefore), Now, Terms);

    [Fact]
    public void Full_refund_at_or_beyond_24_hours()
    {
        Student(30).Total.Amount.Should().Be(140m);
        Student(24).LessonRefundPercent.Should().Be(100); // الحد نفسه يُحتسب كاملًا
    }

    [Fact]
    public void Half_of_lesson_price_between_6_and_24_hours_and_travel_fee_is_refunded_in_full()
    {
        var r = Student(10);

        r.LessonRefundPercent.Should().Be(50);
        r.LessonRefund.Amount.Should().Be(60m);
        r.TravelRefund.Amount.Should().Be(20m);
        r.Total.Amount.Should().Be(80m);
        Student(6).LessonRefundPercent.Should().Be(50);
    }

    [Fact]
    public void No_lesson_refund_under_6_hours()
    {
        var r = Student(2);

        r.LessonRefundPercent.Should().Be(0);
        r.LessonRefund.Amount.Should().Be(0m);
        r.Total.Amount.Should().Be(20m); // رسوم الانتقال فقط (لم يغادر المدرس)
        Student(-1).LessonRefundPercent.Should().Be(0);
    }

    [Fact]
    public void Teacher_cancellation_always_refunds_everything()
    {
        CancellationPolicy.ForTeacher(new Money(120m), new Money(20m)).Total.Amount.Should().Be(140m);
    }

    [Fact]
    public void Thresholds_are_configurable()
    {
        var terms = new CancellationTerms(48, 12, 25);
        var r = CancellationPolicy.ForStudent(new Money(100m), Money.Zero(), Now.AddHours(20), Now, terms);

        r.LessonRefundPercent.Should().Be(25);
        r.Total.Amount.Should().Be(25m);
    }
}

public class BookingStateMachineTests
{
    [Theory]
    [InlineData(BookingStatus.PendingTeacherApproval, BookingStatus.PendingPayment)]
    [InlineData(BookingStatus.PendingTeacherApproval, BookingStatus.Rejected)]
    [InlineData(BookingStatus.PendingTeacherApproval, BookingStatus.Expired)]
    [InlineData(BookingStatus.PendingTeacherApproval, BookingStatus.Cancelled)]
    [InlineData(BookingStatus.PendingPayment, BookingStatus.Confirmed)]
    [InlineData(BookingStatus.PendingPayment, BookingStatus.Expired)]
    [InlineData(BookingStatus.Confirmed, BookingStatus.Cancelled)]
    [InlineData(BookingStatus.Confirmed, BookingStatus.InProgress)]
    [InlineData(BookingStatus.InProgress, BookingStatus.Completed)]
    [InlineData(BookingStatus.Completed, BookingStatus.Disputed)]
    [InlineData(BookingStatus.Disputed, BookingStatus.Completed)]
    [InlineData(BookingStatus.Disputed, BookingStatus.Cancelled)]
    public void Allowed_transitions(BookingStatus from, BookingStatus to) =>
        BookingStateMachine.IsAllowed(from, to).Should().BeTrue();

    [Theory]
    [InlineData(BookingStatus.PendingTeacherApproval, BookingStatus.Confirmed)]   // لا تأكيد دون دفع
    [InlineData(BookingStatus.PendingTeacherApproval, BookingStatus.InProgress)]
    [InlineData(BookingStatus.PendingPayment, BookingStatus.InProgress)]
    [InlineData(BookingStatus.Confirmed, BookingStatus.Completed)]                // لا اكتمال دون بدء
    [InlineData(BookingStatus.Completed, BookingStatus.Cancelled)]
    [InlineData(BookingStatus.InProgress, BookingStatus.Cancelled)]
    [InlineData(BookingStatus.Rejected, BookingStatus.PendingPayment)]
    [InlineData(BookingStatus.Expired, BookingStatus.Confirmed)]
    [InlineData(BookingStatus.Cancelled, BookingStatus.Confirmed)]
    public void Forbidden_transitions(BookingStatus from, BookingStatus to) =>
        BookingStateMachine.IsAllowed(from, to).Should().BeFalse();

    [Fact]
    public void Terminal_states_have_no_targets()
    {
        foreach (var s in new[] { BookingStatus.Rejected, BookingStatus.Expired, BookingStatus.Cancelled })
            BookingStateMachine.TargetsFrom(s).Should().BeEmpty();
    }

    [Fact]
    public void MoveTo_changes_state_and_returns_history_and_rejects_invalid_moves()
    {
        var now = DateTime.UtcNow;
        var b = new Booking();
        var actor = Guid.NewGuid();

        var h = b.MoveTo(BookingStatus.PendingPayment, actor, null, now);

        b.Status.Should().Be(BookingStatus.PendingPayment);
        h.OldStatus.Should().Be(BookingStatus.PendingTeacherApproval);
        h.NewStatus.Should().Be(BookingStatus.PendingPayment);
        h.ChangedBy.Should().Be(actor);

        var act = () => b.MoveTo(BookingStatus.Completed, actor, null, now);
        act.Should().Throw<InvalidStateTransitionException>();
        b.Status.Should().Be(BookingStatus.PendingPayment); // لم تتغير
    }

    [Fact]
    public void Total_is_price_plus_travel_rounded()
    {
        new Booking { PriceSnapshot = 120m, TravelFeeSnapshot = 20m }.Total.Should().Be(140m);
    }
}

public class SlotPlannerTests
{
    private static readonly DateOnly Sunday = new(2026, 11, 1);           // أحد
    private static readonly DateTime NowUtc = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc); // 03:00 بتوقيت الرياض

    private static AvailabilityRule Rule(DayOfWeek day, string start, string end, int slot = 60, int buffer = 0,
        LessonMode mode = LessonMode.Online) => new()
    {
        DayOfWeek = day, StartLocal = TimeOnly.Parse(start), EndLocal = TimeOnly.Parse(end),
        SlotMinutes = slot, BufferMinutes = buffer, Mode = mode
    };

    private static List<PlannedSlot> Plan(IEnumerable<AvailabilityRule> rules, IEnumerable<AvailabilityException>? ex = null,
        int weeks = 1, DateTime? now = null, int lead = 3) =>
        SlotPlanner.Plan(rules.ToList(), (ex ?? []).ToList(), Sunday, weeks, now ?? NowUtc, lead);

    [Fact]
    public void Riyadh_local_time_is_stored_as_utc_minus_3()
    {
        Riyadh.ToUtc(Sunday, new TimeOnly(10, 0)).Should().Be(new DateTime(2026, 11, 1, 7, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void Generates_contiguous_slots_from_a_weekly_rule()
    {
        var slots = Plan([Rule(DayOfWeek.Sunday, "10:00", "13:00")]);

        slots.Select(s => s.StartUtc.Hour).Should().Equal(7, 8, 9);
        slots.All(s => (s.EndUtc - s.StartUtc) == TimeSpan.FromMinutes(60)).Should().BeTrue();
    }

    [Fact]
    public void Buffer_separates_slots_and_a_trailing_partial_slot_is_dropped()
    {
        var slots = Plan([Rule(DayOfWeek.Sunday, "10:00", "13:00", slot: 60, buffer: 30)]);

        slots.Should().HaveCount(2); // 10:00 و11:30؛ 13:00 لا تكتمل
    }

    [Fact]
    public void Rule_repeats_each_week_in_the_window()
    {
        Plan([Rule(DayOfWeek.Sunday, "10:00", "11:00")], weeks: 3).Should().HaveCount(3);
    }

    [Fact]
    public void Full_day_exception_removes_that_days_slots_only()
    {
        var ex = new AvailabilityException { Date = Sunday, Type = AvailabilityExceptionType.Holiday };

        var slots = Plan([Rule(DayOfWeek.Sunday, "10:00", "13:00")], [ex], weeks: 2);

        slots.Should().HaveCount(3);
        slots.All(s => Riyadh.ToLocal(s.StartUtc).Date == new DateTime(2026, 11, 8)).Should().BeTrue();
    }

    [Fact]
    public void Partial_exception_removes_only_overlapping_slots()
    {
        var ex = new AvailabilityException
        {
            Date = Sunday, StartLocal = new TimeOnly(11, 0), EndLocal = new TimeOnly(12, 0), Type = AvailabilityExceptionType.Block
        };

        var slots = Plan([Rule(DayOfWeek.Sunday, "10:00", "13:00")], [ex]);

        slots.Select(s => Riyadh.ToLocal(s.StartUtc).Hour).Should().Equal(10, 12);
    }

    [Fact]
    public void Slots_inside_the_minimum_lead_time_are_not_generated()
    {
        // الآن 09:30 بتوقيت الرياض، والحد الأدنى 3 ساعات ⇒ لا شيء قبل 12:30
        var now = new DateTime(2026, 11, 1, 6, 30, 0, DateTimeKind.Utc);

        Plan([Rule(DayOfWeek.Sunday, "10:00", "14:00")], now: now).Select(s => Riyadh.ToLocal(s.StartUtc).Hour).Should().Equal(13);
    }

    [Fact]
    public void Rules_outside_their_validity_range_are_ignored()
    {
        var rule = Rule(DayOfWeek.Sunday, "10:00", "11:00");
        rule.ValidFrom = new DateOnly(2026, 11, 8);

        Plan([rule], weeks: 2).Should().ContainSingle();
    }

    [Fact]
    public void Same_start_rules_merge_modes_without_duplicate_slots()
    {
        var slots = Plan([
            Rule(DayOfWeek.Sunday, "10:00", "11:00", mode: LessonMode.Online),
            Rule(DayOfWeek.Sunday, "10:00", "11:00", mode: LessonMode.Home)]);

        slots.Should().ContainSingle().Which.Mode.Should().Be(LessonMode.Both);
    }
}
