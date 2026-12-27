using Slottergeist.Domain;
namespace Slottergeist.UnitTests;

public class RentalTests
{
    static readonly DateOnly Monday = new(2027, 1, 4);
    readonly Pricing prices = new()
    {
        BaseRate = 1001,
        Rules = [new("День", [0], 540, 1020, 800), new("Вечер", [0], 1020, 1320, 1500)],
        Durations = [new(180, 10), new(300, 15)]
    };
    [Theory]
    [InlineData(990, 1110, 2650)]
    [InlineData(540, 720, 2160)]
    [InlineData(540, 840, 3400)]
    [InlineData(0, 90, 1502)]
    public void Price(int start, int end, int expected)
    {
        prices.Validate();
        var q = prices.Calculate(Monday, new(start, end));
        q.Total.ShouldBe(expected);
        q.Items.Sum(i => i.Amount).ShouldBe(expected);
    }
    [Fact]
    public void ConflictShowsExactDayAndTime()
    {
        var p = prices with { Rules = [.. prices.Rules, new("Доп.", [0], 1000, 1020, 30)] };
        Should.Throw<RuleError>(p.Validate).Message.ShouldContain("Пн 16:40–17:00");
    }
    [Fact]
    public void ExceptionOverridesHoursAndBlocksStillApply()
    {
        Schedule s = new() { Week = [new(0, 60, 180), new(0, 240, 1440)], Exceptions = [new(Monday, [new(0, 1440)])], Blocks = [new(Monday, 300, 360, "")] };
        s.Validate();
        s.Covers(Monday, new(60, 300)).ShouldBeTrue();
        s.Covers(Monday, new(290, 310)).ShouldBeFalse();
        s.Covers(Monday.AddDays(7), new(130, 260)).ShouldBeFalse();
        s.Covers(Monday.AddDays(1), new(40, 120)).ShouldBeFalse();
        s.Covers(Monday, new(1380, 1440)).ShouldBeTrue();
    }
    [Theory]
    [InlineData(90, 120, false)]
    [InlineData(90, 150, true)]
    [InlineData(100, 160, false)]
    [InlineData(120, 210, false)]
    [InlineData(210, 300, true)]
    public void AvailabilityChecksGridAndOccupancy(int start, int end, bool allowed)
    {
        Company c = new() { Horizon = 2 };
        Hall h = new() { Schedule = new() { Week = [new(0, 0, 1440)] }, Pricing = prices };
        var b = new Booking { HallId = h.Id, Start = c.Utc(Monday, 150), End = c.Utc(Monday, 210) };
        Availability.Allowed(c, h, Monday, new(start, end), c.Utc(Monday, 0), [b]).ShouldBe(allowed);
        Availability.Allowed(c, h, Monday, new(start, end), c.Utc(Monday.AddDays(-2), 0), []).ShouldBeFalse();
    }
}
