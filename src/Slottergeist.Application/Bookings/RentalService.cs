using Slottergeist.Domain;
using static Slottergeist.Domain.RuleError;
namespace Slottergeist.Application;

public record Reservation(Guid HallId, DateOnly Date, int Start, int End, int Expected, int? Version = null,
    Guid? BookingId = null, string Phone = "", string Client = "", string Code = "");
public record Contact(Guid Id, string Name, string Phone);
public record ExpectedRental(Guid HallId, DateTimeOffset Start, DateTimeOffset End)
{
    public bool Matches(Booking b) => HallId == b.HallId && Start.UtcDateTime == b.Start && End.UtcDateTime == b.End;
}
// Version is accepted for previously deployed clients and Inbox replays.
public record ExternalRequest(Guid EventId, string Reason, int? Version = null, ExpectedRental? Expected = null);
public record Receipt(Guid BookingId, int Version, string Status);
public interface IRentalStore
{
    Task<T> Transaction<T>(Func<Task<T>> work);
    Task<Company> CompanyFor(Guid companyId, Guid? owner);
    Task LockHalls(Guid companyId, params Guid[] hallIds);
    Task<Hall> HallFor(Guid companyId, Guid hallId);
    Task<Booking> Get(Guid companyId, Guid id);
    Task<Booking[]> Occupied(Guid hallId, DateOnly day, Company company, Guid? skip);
    Task<Contact> ContactFor(Guid companyId, Guid? user, string phone, string name, bool byAdmin);
    Task Publish(Booking booking, string type, string source, DateTime now);
    Task<Receipt?> Previous(Guid companyId, Guid id, ExternalRequest request);
    void Remember(Guid companyId, ExternalRequest request, Receipt receipt);
    void Add(Booking b);
}

public class RentalService(IRentalStore store, TimeProvider clock)
{
    public Task<Booking> Reserve(Guid companyId, Guid? actor, bool admin, Reservation r) => store.Transaction(async () =>
    {
        Require(!admin || actor.HasValue, "Войдите как администратор.");
        Require(admin || r.BookingId is null, "Перенос доступен только администратору.");
        var c = await store.CompanyFor(companyId, admin ? actor : null);
        var b = r.BookingId is Guid id ? await store.Get(companyId, id) : null;
        await store.LockHalls(companyId, r.HallId, b?.HallId ?? r.HallId);
        var hall = await store.HallFor(companyId, r.HallId);
        var now = clock.GetUtcNow().UtcDateTime;
        var from = admin ? "administrator" : "client";
        if (b != null)
        {
            b.CheckMutable(now);
            Require(b.Version == r.Version, "Бронирование изменилось. Обновите календарь.");
            Require(b.HallId != r.HallId || c.Today(b.Start) != r.Date ||
                Availability.LocalPeriod(c, b) != new Period(r.Start, r.End), "Параметры бронирования не изменились.");
        }
        var p = new Period(r.Start, r.End);
        Require(r.Date >= c.Today(now) && r.Date < c.Today(now).AddDays(c.Horizon), "Дата вне горизонта записи.");
        var occupied = await store.Occupied(r.HallId, r.Date, c, b?.Id);
        Require(Availability.Allowed(c, hall, r.Date, p, now, occupied), "Время недоступно. Выберите другой интервал.");
        var price = hall.Pricing.Calculate(r.Date, p);
        if (price.Total != r.Expected) throw new RuleError("Стоимость изменилась. Подтвердите обновлённую сумму.", price);
        if (b == null)
        {
            var client = await store.ContactFor(companyId, admin ? null : actor, r.Phone, r.Client, admin);
            b = new Booking { CompanyId = c.Id, Company = c, Client = client.Name, Phone = client.Phone, UserId = client.Id, Created = now };
            store.Add(b);
        }
        b.HallId = hall.Id;
        b.Hall = hall;
        b.Start = c.Utc(r.Date, p.Start);
        b.End = c.Utc(r.Date, p.End);
        b.Price = price;
        var type = r.BookingId.HasValue ? "booking.updated" : "booking.created";
        b.Record(now, type, from, actor ?? b.UserId, $"{hall.Name}, {r.Date:dd.MM.yyyy} {Period.Time(p.Start)}–{Period.Time(p.End)}, {price.Total} ₽");
        await store.Publish(b, type, from, now);
        return b;
    });

    public Task<Receipt> Cancel(Guid companyId, Guid id, Guid actor, bool admin, int version, string reason) =>
        CancelCore(companyId, id, actor, admin, version, reason, null);

    public Task<Receipt> CancelExternal(Guid companyId, Guid id, ExternalRequest request) =>
        CancelCore(companyId, id, null, false, request.Version, request.Reason, request);

    Task<Receipt> CancelCore(Guid companyId, Guid id, Guid? actor, bool admin, int? version, string reason, ExternalRequest? external)
        => store.Transaction(async () =>
    {
        Require(reason.Length <= 500, "Причина длиннее 500 символов.");
        await store.CompanyFor(companyId, admin ? actor : null);
        if (external != null && await store.Previous(companyId, id, external) is { } prior) return prior;
        var b = await store.Get(companyId, id);
        Require(external != null || admin || b.UserId == actor, "Бронь недоступна.");
        await store.LockHalls(companyId, b.HallId);
        b.Hall = await store.HallFor(companyId, b.HallId);
        if (b.Status != BookingStatus.Cancelled)
        {
            var now = clock.GetUtcNow().UtcDateTime;
            b.CheckMutable(now);
            if (external != null)
            {
                if (external.Expected is { } expected)
                    Require(expected.Matches(b), "Зал или время изменились. Проверьте актуальную бронь и подтвердите отмену повторно.", "BOOKING_CHANGED");
                else if (version == null)
                    Require(!b.History.Any(x => x.Action == "booking.updated"),
                        "Бронь переносилась. Подтвердите зал, начало и окончание аренды в поле expected.", "EXPECTED_REQUIRED");
            }
            if ((external == null || version.HasValue) && b.Version != version)
                throw new RuleError("Бронирование изменилось. Проверьте новые данные и подтвердите отмену ещё раз.", new { currentVersion = b.Version }, "BOOKING_CHANGED");
            b.Status = BookingStatus.Cancelled;
            var source = external != null ? "external" : admin ? "administrator" : "client";
            b.Record(now, "booking.cancelled", source, actor, reason);
            await store.Publish(b, "booking.cancelled", source, now);
        }
        var result = new Receipt(b.Id, b.Version, b.Status.ToString());
        if (external != null) store.Remember(companyId, external, result);
        return result;
    });
}
