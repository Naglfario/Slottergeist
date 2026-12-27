using System.ComponentModel.DataAnnotations;
using Slottergeist.Domain;
using Slottergeist.Infrastructure;

namespace Slottergeist.Web;

// Missing sections are patches. Inside a supplied array each row must be complete.
public record PolicyInput(Guid Id, int Version, ScheduleInput? Schedule = null, PricingInput? Pricing = null,
    Guid? Copy = null, bool Archive = false) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        static IEnumerable<ValidationResult> Rows<T>(T[]? rows, string path)
        {
            if (rows == null) yield break;
            for (var i = 0; i < rows.Length; i++)
                if (rows[i] == null) yield return new("Пустая строка недопустима.", [$"{path}[{i}]"]);
        }
        foreach (var error in Rows(Schedule?.Week, "schedule.week")
            .Concat(Rows(Schedule?.Blocks, "schedule.blocks"))
            .Concat(Rows(Schedule?.Exceptions, "schedule.exceptions"))
            .Concat(Rows(Pricing?.Rules, "pricing.rules"))
            .Concat(Rows(Pricing?.Durations, "pricing.durations"))) yield return error;
        if (Schedule?.Exceptions is { } exceptions)
            for (var i = 0; i < exceptions.Length; i++)
                foreach (var error in Rows(exceptions[i]?.Intervals, $"schedule.exceptions[{i}].intervals"))
                    yield return error;
    }

    public PolicyEdit ToEdit() => new(Id, Version, Schedule?.ToEdit(), Pricing?.ToEdit(), Copy, Archive);
}

public sealed class RentalDateAttribute() : ValidationAttribute("Укажите дату.")
{
    public override bool IsValid(object? value) => value is DateOnly date && date != default;
}

public record IntervalInput([Required(ErrorMessage = "Обязательное поле.")] int? Start, [Required(ErrorMessage = "Обязательное поле.")] int? End);
public record WeekInput([Required(ErrorMessage = "Обязательное поле.")] int? Day, [Required(ErrorMessage = "Обязательное поле.")] int? Start, [Required(ErrorMessage = "Обязательное поле.")] int? End);
public record ExceptionInput([RentalDate] DateOnly? Date, [Required(ErrorMessage = "Обязательное поле.")] IntervalInput[] Intervals);
public record BlockInput([RentalDate] DateOnly? Date, [Required(ErrorMessage = "Обязательное поле.")] int? Start, [Required(ErrorMessage = "Обязательное поле.")] int? End, string? Comment = null);
public record RateInput([Required(ErrorMessage = "Обязательное поле.")] string Name, [Required(ErrorMessage = "Обязательное поле.")] int[] Days, [Required(ErrorMessage = "Обязательное поле.")] int? Start, [Required(ErrorMessage = "Обязательное поле.")] int? End, [Required(ErrorMessage = "Обязательное поле.")] int? Rate);
public record DurationInput([Required(ErrorMessage = "Обязательное поле.")] int? Minutes, [Required(ErrorMessage = "Обязательное поле.")] int? Percent);

public record ScheduleInput(WeekInput[]? Week, ExceptionInput[]? Exceptions, BlockInput[]? Blocks)
{
    public ScheduleEdit ToEdit() => new(
        Week?.Select(x => new WorkingInterval(x.Day!.Value, x.Start!.Value, x.End!.Value)).ToArray(),
        Exceptions?.Select(x => new ScheduleException(x.Date!.Value,
            x.Intervals.Select(p => new ScheduleExceptionInterval(p.Start!.Value, p.End!.Value)).ToArray())).ToArray(),
        Blocks?.Select(x => new HallBlock(x.Date!.Value, x.Start!.Value, x.End!.Value, x.Comment ?? "")).ToArray());
}

public record PricingInput(int? BaseRate, RateInput[]? Rules, DurationInput[]? Durations)
{
    public PricingEdit ToEdit() => new(BaseRate,
        Rules?.Select(x => new TariffRule(x.Name, x.Days, x.Start!.Value, x.End!.Value, x.Rate!.Value)).ToArray(),
        Durations?.Select(x => new DurationPricingRule(x.Minutes!.Value, x.Percent!.Value)).ToArray());
}
