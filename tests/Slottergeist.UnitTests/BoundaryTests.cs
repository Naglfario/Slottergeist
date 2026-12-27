using Slottergeist.Application;
using Slottergeist.Domain;
namespace Slottergeist.UnitTests;

public class BoundaryTests
{
    [Fact]
    public void MoscowLocalMidnightAndEndOfDayAreConsistent()
    {
        Company c = new();
        var d = new DateOnly(2026, 12, 31);
        c.Utc(d, 1440).ShouldBe(new DateTime(2026, 12, 31, 21, 0, 0, DateTimeKind.Utc));
        c.Today(c.Utc(d, 1440)).ShouldBe(d.AddDays(1));
        var b = new Booking { Start = c.Utc(d, 1380), End = c.Utc(d, 1440) };
        Availability.LocalPeriod(c, b).ShouldBe(new Period(1380, 1440));
        b.State(b.Start.AddSeconds(-1)).ShouldBe("Предстоит");
        b.State(b.Start).ShouldBe("Идёт сейчас");
        b.State(b.End).ShouldBe("Завершено");
        Should.Throw<RuleError>(() => b.CheckMutable(b.Start));
        b.Status = BookingStatus.Cancelled;
        b.State(b.End).ShouldBe("Отменено");
    }
    [Theory]
    [InlineData(120)]
    [InlineData(150)]
    public void MoscowNeverUsesTheHostClock(int minutes)
    {
        var c = new Company();
        foreach (var d in new[] { new DateOnly(2026, 10, 25), new DateOnly(2026, 3, 29) })
        {
            var utc = c.Utc(d, minutes);
            utc.Kind.ShouldBe(DateTimeKind.Utc);
            utc.ShouldBe(d.ToDateTime(TimeOnly.MinValue).AddMinutes(minutes - 180));
            c.Local(utc).TimeOfDay.TotalMinutes.ShouldBe(minutes);
        }
    }
    [Fact]
    public void ConflictsFollowHalfOpenIntervals()
    {
        Schedule s = new() { Week = [new(0, 540, 720), new(0, 720, 790)] };
        s.Validate();
        s.Covers(new DateOnly(2027, 1, 4), new(690, 750)).ShouldBeTrue();
        Should.Throw<RuleError>(() => (s with { Week = [.. s.Week, new(0, 719, 800)] }).Validate());
    }
    [Theory]
    [InlineData("8 (999) 110-11-11")]
    [InlineData("+7 9991101111")]
    [InlineData("9991101111")]
    public void PhoneHasOneIdentity(string raw) => Account.Phone(raw).ShouldBe("+79991101111");
    [Fact]
    public void CyrillicNameProducesStableSlug() => Account.Slug("Студия Форма").ShouldBe("studiya-forma");

    [Fact]
    public void AdjacentIntervalsAndExceptionsUseTheSameStartGrid()
    {
        var day = new DateOnly(2027, 1, 4);
        var c = new Company();
        var schedule = new Schedule
        {
            Week = [new(0, 540, 555), new(0, 555, 600)],
            Exceptions = [new(day, [new(540, 555), new(555, 690)])],
            Blocks = [new(day, 630, 660, "Уборка")]
        };
        schedule.Validate();
        schedule.HasBookableWeek().ShouldBeTrue();
        (schedule with { Week = [new(0, 541, 565), new(0, 565, 610)] }).HasBookableWeek().ShouldBeFalse();
        var h = new Hall { Schedule = schedule, Pricing = new() { BaseRate = 1000 } };
        var slots = Availability.Starts(c, h, day, c.Utc(day, 0), []).ToArray();
        slots.ShouldBe(new[] { new Availability.Slot(540, 90), new Availability.Slot(570, 60) });
    }

    [Fact]
    public void MoscowDayStartsAt2100Utc()
    {
        var c = new Company();
        var date = new DateOnly(2024, 9, 8);
        var low = c.DayStartUtc(date);
        c.Today(low).ShouldBe(date);
        c.Today(low.AddMinutes(-1)).ShouldBe(date.AddDays(-1));
        (c.DayStartUtc(date.AddDays(1)) - low).TotalHours.ShouldBe(24);
        low.Hour.ShouldBe(21);
    }
}
