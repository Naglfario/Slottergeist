using static Slottergeist.Domain.RuleError;
namespace Slottergeist.Domain;

public readonly record struct Period(int Start, int End)
{
    public bool Overlaps(Period other) => Start < other.End && other.Start < End;
    public void Validate() => Require(Start >= 0 && End <= 1440 && End > Start, "Проверьте границы интервала.");
    public static string Time(int minute) => $"{minute / 60:00}:{minute % 60:00}";
    public static int Day(DateOnly date) => ((int)date.DayOfWeek + 6) % 7;
}
public record Schedule
{
    public WorkingInterval[] Week { get; init; } = [];
    public ScheduleException[] Exceptions { get; init; } = [];
    public HallBlock[] Blocks { get; init; } = [];

    public void Validate()
    {
        Require(Week.All(x => x.Day is >= 0 and < 7), "Некорректный день.");
        foreach (var group in Week.GroupBy(x => x.Day))
            Check(group.Select(x => new Period(x.Start, x.End)));
        Require(Exceptions.All(x => x.Date != default) && Blocks.All(x => x.Date != default), "Укажите дату исключения или блокировки.");
        Require(Exceptions.DistinctBy(x => x.Date).Count() == Exceptions.Length, "Одна настройка на дату.");
        foreach (var day in Exceptions)
            Check(day.Intervals.Select(x => new Period(x.Start, x.End)));
        foreach (var block in Blocks) new Period(block.Start, block.End).Validate();
    }

    static void Check(IEnumerable<Period> intervals)
    {
        int last = 0;
        foreach (var p in intervals.OrderBy(p => p.Start))
        {
            p.Validate();
            Require(p.Start >= last, "Рабочие интервалы пересекаются.");
            last = p.End;
        }
    }

    public IEnumerable<Period> Hours(DateOnly date)
    {
        var special = Exceptions.SingleOrDefault(x => x.Date == date);
        var periods = special != null ? special.Intervals.Select(x => new Period(x.Start, x.End)) :
            Week.Where(x => x.Day == Period.Day(date)).Select(x => new Period(x.Start, x.End));
        return Merge(periods);
    }

    public bool HasBookableWeek() => Week.GroupBy(x => x.Day)
        .SelectMany(day => Merge(day.Select(x => new Period(x.Start, x.End))))
        .Any(x => ((x.Start + 29) / 30) * 30 + 60 <= x.End);

    static IEnumerable<Period> Merge(IEnumerable<Period> periods)
    {
        Period? run = null;
        foreach (var p in periods.OrderBy(x => x.Start))
        {
            if (run is { } prior && prior.End == p.Start) run = new Period(prior.Start, p.End);
            else
            {
                if (run is { } previous) yield return previous;
                run = p;
            }
        }
        if (run.HasValue) yield return run.Value;
    }

    public bool Covers(DateOnly date, Period p) =>
        Hours(date).Any(x => x.Start <= p.Start && x.End >= p.End)
        && !Blocks.Any(b => b.Date == date && p.Overlaps(new(b.Start, b.End)));
}

public static class Availability
{
    public static bool Allowed(Company c, Hall h, DateOnly day, Period p, DateTime now, IEnumerable<Booking> occupied)
    {
        if (!h.Published || p.Start < 0 || p.End > 1440 || p.Start % 30 != 0 ||
            p.End % 30 != 0 || p.End - p.Start < 60 || day < c.Today(now)
            || day >= c.Today(now).AddDays(c.Horizon) || !h.Schedule.Covers(day, p)) return false;
        try
        {
            var start = c.Utc(day, p.Start);
            var end = c.Utc(day, p.End);
            return start > now && (end - start).TotalMinutes == p.End - p.Start &&
                !occupied.Any(b => b.HallId == h.Id && b.Status == BookingStatus.Confirmed && b.Start < end && start < b.End);
        }
        catch (RuleError) { return false; }
    }
    public record Slot(int Start, int MaxMinutes);

    public static IEnumerable<Slot> Starts(Company c, Hall h, DateOnly day, DateTime now, IEnumerable<Booking> occupied)
    {
        // Consecutive valid one-hour starts overlap by 30 minutes.
        var slots = new Stack<Slot>();
        int length = 0;
        for (int t = 1380; t >= 0; t -= 30)
        {
            if (!Allowed(c, h, day, new Period(t, t + 60), now, occupied))
            {
                length = 0;
                continue;
            }
            length = length == 0 ? 60 : length + 30;
            slots.Push(new(t, length));
        }
        return slots;
    }

    public static Period LocalPeriod(Company c, Booking b)
    {
        var from = c.Local(b.Start);
        return new((int)from.TimeOfDay.TotalMinutes, (int)(c.Local(b.End) - from.Date).TotalMinutes);
    }
}
