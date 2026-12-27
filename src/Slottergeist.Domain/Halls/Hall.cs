namespace Slottergeist.Domain;

public class Hall
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CompanyId { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public int? Area { get; set; }
    public int? Capacity { get; set; }
    public Guid? PhotoId { get; set; }
    public string? Photo { get; set; }
    public string Color { get; set; } = "#21695e";
    public bool Active { get; set; } = true;
    public bool Archived { get; set; }
    internal int BaseRate { get; private set; }
    internal List<WorkingInterval> WorkingIntervals { get; private set; } = [];
    internal List<ExceptionDay> ExceptionDays { get; private set; } = [];
    internal List<HallBlock> Blocks { get; private set; } = [];
    internal List<SpecialRate> SpecialRates { get; private set; } = [];
    internal List<DurationPricingRule> DurationRules { get; private set; } = [];

    // Expose the same ordered value objects to the calculator and the editor.
    // Each hall owns its own rows, even when settings are copied from another hall.
    Schedule? schedule;
    Pricing? pricing;
    public Schedule Schedule
    {
        get => schedule ??= new()
        {
            Week = WorkingIntervals.OrderBy(x => x.Position).ToArray(),
            Exceptions = ExceptionDays.OrderBy(x => x.Position).Select(x => x.ToRule()).ToArray(),
            Blocks = Blocks.OrderBy(x => x.Position).ToArray()
        };
        set
        {
            WorkingIntervals = value.Week.Select((x, i) => x with { Position = i }).ToList();
            ExceptionDays = value.Exceptions.Select((x, i) => new ExceptionDay(x, i)).ToList();
            Blocks = value.Blocks.Select((x, i) => x with { Position = i }).ToList();
            schedule = null;
        }
    }

    public Pricing Pricing
    {
        get => pricing ??= new()
        {
            BaseRate = BaseRate,
            Rules = SpecialRates.OrderBy(x => x.Position).Select(x => x.ToRule()).ToArray(),
            Durations = DurationRules.OrderBy(x => x.Position).ToArray()
        };
        set
        {
            BaseRate = value.BaseRate;
            SpecialRates = value.Rules.Select((x, i) => new SpecialRate(x, i)).ToList();
            DurationRules = value.Durations.Select((x, i) => x with { Position = i }).ToList();
            pricing = null;
        }
    }
    public int Version { get; set; }
    public bool Published => !Archived && Active && Schedule.Week.Length > 0 && Pricing.BaseRate > 0;
}

public class HallPhoto
{
    public Guid CompanyId { get; set; }
    public Guid Id { get; set; }
    public DateTime Uploaded { get; set; }
    public string Url => $"/uploads/{Id:N}.jpg";
}

public record WorkingInterval(int Day, int Start, int End)
{
    internal int Position { get; init; }
}
public record ScheduleExceptionInterval(int Start, int End)
{
    internal int Position { get; init; }
}
public record ScheduleException(DateOnly Date, ScheduleExceptionInterval[] Intervals);
public record HallBlock(DateOnly Date, int Start, int End, string Comment)
{
    internal int Position { get; init; }
}
public record TariffRule(string Name, int[] Days, int Start, int End, int Rate);
public record DurationPricingRule(int Minutes, int Percent)
{
    internal int Position { get; init; }
}
public record BookingPriceItem(int Start, int End, string Name, int Rate, int Amount)
{
    internal int Position { get; init; }
}
public record Quote(int Total, DurationPricingRule? Rule, BookingPriceItem[] Items);

internal sealed class ExceptionDay
{
    public DateOnly Date { get; private set; }
    public int Position { get; private set; }
    public List<ScheduleExceptionInterval> Intervals { get; private set; } = [];

    private ExceptionDay() { }
    public ExceptionDay(ScheduleException rule, int position)
    {
        Date = rule.Date;
        Position = position;
        Intervals = rule.Intervals.Select((x, i) => x with { Position = i }).ToList();
    }

    public ScheduleException ToRule() => new(Date, Intervals.OrderBy(x => x.Position).ToArray());
}

internal sealed record TariffRuleDay(int Day, int Position);

internal sealed class SpecialRate
{
    public int Position { get; private set; }
    public string Name { get; private set; } = "";
    public int Start { get; private set; }
    public int End { get; private set; }
    public int Rate { get; private set; }
    public List<TariffRuleDay> Days { get; private set; } = [];

    private SpecialRate() { }
    public SpecialRate(TariffRule rule, int position)
    {
        Position = position;
        Name = rule.Name;
        Start = rule.Start;
        End = rule.End;
        Rate = rule.Rate;
        Days = rule.Days.Distinct().Select((d, i) => new TariffRuleDay(d, i)).ToList();
    }

    public TariffRule ToRule() => new(Name, Days.OrderBy(x => x.Position).Select(x => x.Day).ToArray(), Start, End, Rate);
}
