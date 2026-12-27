namespace Slottergeist.Domain;

public enum BookingStatus { Confirmed, Cancelled }
public record BookingHistory(DateTime At, string Action, string Source, Guid? Actor, string Detail)
{
    internal Guid? HallId { get; init; }
    internal DateTime? Start { get; init; }
    internal DateTime? End { get; init; }
    internal int? Total { get; init; }
}

public class Booking
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CompanyId { get; set; }
    public Guid HallId { get; set; }
    public Guid UserId { get; set; }
    public string Client { get; set; } = "";
    public string Phone { get; set; } = "";
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public DateTime Created { get; set; }
    public BookingStatus Status { get; set; }
    public int Version { get; set; }
    internal int Total { get; private set; }
    internal int? DurationMinutes { get; private set; }
    internal int? DiscountPercent { get; private set; }
    internal List<BookingPriceItem> PriceItems { get; private set; } = [];
    internal List<HistoryEntry> Entries { get; private set; } = [];

    public Quote Price
    {
        get => new(Total, DurationMinutes is int minutes && DiscountPercent is int percent
            ? new(minutes, percent) : null, PriceItems.OrderBy(x => x.Position).ToArray());
        set
        {
            Total = value.Total;
            DurationMinutes = value.Rule?.Minutes;
            DiscountPercent = value.Rule?.Percent;
            PriceItems = value.Items.Select((x, i) => x with { Position = i }).ToList();
        }
    }

    public BookingHistory[] History
    {
        get => Entries.OrderBy(x => x.Position).Select(x => x.ToEvent()).ToArray();
        set => Entries = value.Select((x, i) => new HistoryEntry(x, i)).ToList();
    }
    public Hall Hall { get; set; } = null!;
    public Company Company { get; set; } = null!;
    public string State(DateTime now) => Status == BookingStatus.Cancelled ? "Отменено" :
        Start > now ? "Предстоит" : End > now ? "Идёт сейчас" : "Завершено";

    public void CheckMutable(DateTime now)
    {
        RuleError.Require(Status == BookingStatus.Confirmed, "Бронирование уже отменено.");
        RuleError.Require(Start > now, "Начавшуюся аренду изменить нельзя.", "BOOKING_STARTED");
    }
    public void Record(DateTime now, string action, string source, Guid? actor, string detail)
    {
        var entry = new BookingHistory(now, action, source, actor, detail)
        {
            HallId = HallId, Start = Start, End = End, Total = Total
        };
        Entries.Add(new HistoryEntry(entry, Entries.Count));
        Version++;
    }
}
internal sealed class HistoryEntry
{
    public int Position { get; private set; }
    public DateTime At { get; private set; }
    public int TickRemainder { get; private set; }
    public string Action { get; private set; } = "";
    public string Source { get; private set; } = "";
    public Guid? Actor { get; private set; }
    public string Detail { get; private set; } = "";
    public Guid? HallId { get; init; }
    public DateTime? Start { get; init; }
    public DateTime? End { get; init; }
    public int? Total { get; init; }

    private HistoryEntry() { }
    public HistoryEntry(BookingHistory entry, int position)
    {
        Position = position;
        // PostgreSQL timestamps store microseconds. Retain the last 100 ns digit for exact event times.
        TickRemainder = (int)(entry.At.Ticks % TimeSpan.TicksPerMicrosecond);
        At = entry.At.AddTicks(-TickRemainder);
        Action = entry.Action;
        Source = entry.Source;
        Actor = entry.Actor;
        Detail = entry.Detail;
        HallId = entry.HallId;
        Start = entry.Start;
        End = entry.End;
        Total = entry.Total;
    }

    public BookingHistory ToEvent() => new(At.AddTicks(TickRemainder), Action, Source, Actor, Detail)
    {
        HallId = HallId, Start = Start, End = End, Total = Total
    };
}

public record BookingEvent(Guid EventId, string Type, DateTime At, Guid CompanyId, Guid BookingId,
    int Version, Guid HallId, string Hall, string Client, string Phone, DateTime Start, DateTime End,
    int Total, string Status, string Source, string Zone, string? CompanyName = null);
