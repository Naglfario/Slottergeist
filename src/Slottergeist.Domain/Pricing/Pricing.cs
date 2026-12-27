using static Slottergeist.Domain.RuleError;
namespace Slottergeist.Domain;

public record Pricing
{
    public int BaseRate { get; init; }
    public TariffRule[] Rules { get; init; } = [];
    public DurationPricingRule[] Durations { get; init; } = [];

    public void Validate()
    {
        Require(BaseRate is > 0 and <= 10000000, "Укажите базовую стоимость часа от 1 до 10 000 000 ₽.");
        foreach (var r in Rules)
        {
            new Period(r.Start, r.End).Validate();
            Require(!string.IsNullOrWhiteSpace(r.Name) && r.Rate is > 0 and <= 10000000 && r.Days.Length > 0
                && r.Days.All(d => d is >= 0 and <= 6), "Проверьте название тарифа, стоимость и дни недели.");
        }
        string[] names = ["Пн", "Вт", "Ср", "Чт", "Пт", "Сб", "Вс"];
        var conflicts = new List<string>();
        for (var day = 0; day < 7; day++)
        {
            var rows = Rules.Where(r => r.Days.Contains(day)).OrderBy(r => r.Start).ToArray();
            for (int i = 0; i < rows.Length; i++)
                foreach (var r in rows.Skip(i + 1).TakeWhile(x => x.Start < rows[i].End))
                    conflicts.Add($"{names[day]} {Period.Time(r.Start)}–{Period.Time(Math.Min(r.End, rows[i].End))}");
        }
        Require(conflicts.Count == 0, "Тарифы пересекаются. " + string.Join(", ", conflicts));
        Require(Durations.All(x => x.Minutes is >= 60 and <= 1440 && x.Minutes % 30 == 0 && x.Percent is > 0 and < 100)
            && Durations.DistinctBy(x => x.Minutes).Count() == Durations.Length, "Пороги должны быть уникальными, от 1 до 24 часов с шагом 30 минут. Процент — от 1 до 99.");
    }

    public Quote Calculate(DateOnly day, Period p)
    {
        p.Validate();
        var rates = Rules.Where(x => x.Days.Contains(Period.Day(day)) && p.Overlaps(new(x.Start, x.End))).ToList();
        var points = rates.SelectMany(x => new[] { x.Start, x.End }).Where(v => v > p.Start && v < p.End)
            .Append(p.Start).Append(p.End).Distinct().Order().ToArray();
        var rule = Durations.Where(x => x.Minutes <= p.End - p.Start).MaxBy(x => x.Minutes);
        var items = new List<BookingPriceItem>();
        decimal weighted = 0;
        int total = 0;
        // Round cumulative amounts for display only. The final price uses all unrounded minute weights.
        for (int i = 1; i < points.Length; i++)
        {
            int a = points[i - 1], b = points[i];
            var tariff = rates.SingleOrDefault(x => x.Start <= a && a < x.End);
            var rate = tariff?.Rate ?? BaseRate;
            weighted += (decimal)(b - a) * rate;
            int rounded = (int)Math.Round(weighted * (100 - (rule?.Percent ?? 0)) / 6000m, MidpointRounding.AwayFromZero);
            items.Add(new(a, b, tariff?.Name ?? "Базовый", rate, rounded - total));
            total = rounded;
        }
        return new(total, rule, items.ToArray());
    }
}
