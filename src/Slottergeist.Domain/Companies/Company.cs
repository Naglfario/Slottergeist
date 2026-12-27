namespace Slottergeist.Domain;

public class Company
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string OwnerName { get; set; } = "";
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? OwnerName : Name;
    public string Slug { get; set; } = "";
    public string Address { get; set; } = "";
    public static readonly TimeSpan MoscowOffset = TimeSpan.FromHours(3);
    public const string Moscow = "Europe/Moscow";
    public string Zone { get; private set; } = Moscow;
    public int Horizon { get; set; } = 30;
    public int Step { get; set; } = 1;
    public Guid? FirstHall { get; set; }
    public DateTime Local(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Unspecified).Add(MoscowOffset);
    public DateOnly Today(DateTime utc) => DateOnly.FromDateTime(Local(utc));
    public DateTime DayStartUtc(DateOnly date) => Utc(date, 0);
    public DateTime Utc(DateOnly date, int minute) =>
        date == DateOnly.MinValue && minute < MoscowOffset.TotalMinutes
            ? DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc)
            : date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddMinutes(minute - MoscowOffset.TotalMinutes);
}

public class CompanyMember
{
    public Guid UserId { get; set; }
    public Guid CompanyId { get; set; }
    public string Role { get; set; } = "Owner";
    public Company Company { get; set; } = null!;
}

public class RuleError(string message, object? details = null, string code = "BOOKING_CONFLICT") : Exception(message)
{
    public string Code { get; } = code;
    public object? Details { get; } = details;
    public static void Require(bool valid, string message, string code = "BOOKING_CONFLICT")
    {
        if (!valid) throw new RuleError(message, code: code);
    }
}
