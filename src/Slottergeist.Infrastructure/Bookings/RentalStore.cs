using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Slottergeist.Domain;
using Slottergeist.Application;
using static Slottergeist.Domain.RuleError;

namespace Slottergeist.Infrastructure;

public class RentalStore(RentalDb db, Accounts accounts) : IRentalStore
{
    public async Task<T> Transaction<T>(Func<Task<T>> work)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var result = await work();
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return result;
    }
    public async Task<Company> CompanyFor(Guid companyId, Guid? owner)
    {
        if (owner.HasValue) Require(await db.Members.AnyAsync(m => m.CompanyId == companyId && m.UserId == owner && m.Role == "Owner"), "Компания недоступна.");
        return await db.Companies.FromSqlInterpolated($"SELECT * FROM \"Companies\" WHERE \"Id\"={companyId} FOR SHARE")
            .SingleOrDefaultAsync() ?? throw new RuleError("Компания недоступна.");
    }
    public async Task LockHalls(Guid companyId, params Guid[] hallIds)
    {
        foreach (var id in hallIds.Distinct().Order())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"Halls\" WHERE \"CompanyId\"={companyId} AND \"Id\"={id} FOR UPDATE");
    }
    public async Task<Hall> HallFor(Guid companyId, Guid hallId) =>
        await db.Halls.SingleOrDefaultAsync(h => h.CompanyId == companyId && h.Id == hallId) ?? throw new RuleError("Зал недоступен.");
    public async Task<Booking> Get(Guid companyId, Guid id) =>
        await db.Bookings.FromSqlInterpolated($"SELECT * FROM \"Bookings\" WHERE \"CompanyId\"={companyId} AND \"Id\"={id} FOR UPDATE")
            .SingleOrDefaultAsync() ?? throw new RuleError("Бронирование недоступно.", code: "BOOKING_UNAVAILABLE");
    public Task<Booking[]> Occupied(Guid hallId, DateOnly day, Company company, Guid? skip)
    {
        var low = company.DayStartUtc(day);
        var high = company.DayStartUtc(day.AddDays(1));
        return db.Bookings.AsNoTracking().Where(b => b.CompanyId == company.Id && b.HallId == hallId && b.Id != skip &&
            b.Status == BookingStatus.Confirmed && b.Start < high && b.End > low)
            .Select(b => new Booking { HallId = b.HallId, Start = b.Start, End = b.End, Status = b.Status }).ToArrayAsync();
    }
    public async Task<Contact> ContactFor(Guid companyId, Guid? user, string phone, string name, bool byAdmin)
    {
        if (user.HasValue)
        {
            var number = await db.Users.Where(u => u.Id == user).Select(u => u.PhoneNumber).SingleAsync();
            var u = await accounts.Ensure(number!, name, true);
            Require(u.Id == user, "Войдите в кабинет заново.");
            return new(u.Id, u.FullName, u.PhoneNumber!);
        }
        phone = Account.Phone(phone);
        if (byAdmin)
        {
            var known = await db.Bookings.Where(b => b.CompanyId == companyId && b.Phone == phone)
                .OrderByDescending(b => b.Created).Select(b => new Contact(b.UserId, b.Client, b.Phone)).FirstOrDefaultAsync();
            if (known != null) return known;
            name = Account.Name(name);
        }
        var client = await accounts.Ensure(phone, name, !byAdmin);
        return new(client.Id, byAdmin ? name : client.FullName, phone);
    }

    public void Add(Booking b) => db.Bookings.Add(b);
    public async Task Publish(Booking b, string type, string source, DateTime now)
    {
        if (!await db.Integrations.AnyAsync(i => i.CompanyId == b.CompanyId && i.Enabled)) return;
        var e = new BookingEvent(Guid.NewGuid(), type, now, b.CompanyId, b.Id, b.Version, b.HallId, b.Hall.Name,
            b.Client, b.Phone, b.Start, b.End, b.Price.Total, b.Status.ToString(), source, b.Company.Zone, b.Company.DisplayName);
        db.Outbox.Add(new OutboxMessage
        {
            Id = e.EventId, CompanyId = b.CompanyId, Type = type, Next = now,
            BookingId = b.Id, BookingVersion = b.Version,
            Payload = JsonSerializer.Serialize(e, JsonSerializerOptions.Web)
        });
    }
    static string Fingerprint(Guid id, ExternalRequest r)
    {
        // Keep the exact representation used by both previous formats of stored receipts.
        if (r.Expected == null)
            return r.Version.HasValue ? JsonSerializer.Serialize(new { id, reason = r.Reason, version = r.Version })
                : JsonSerializer.Serialize(new { id, reason = r.Reason });
        return JsonSerializer.Serialize(new
        {
            id,
            reason = r.Reason,
            version = r.Version,
            r.Expected.HallId,
            start = r.Expected.Start.UtcDateTime,
            end = r.Expected.End.UtcDateTime
        });
    }
    public async Task<Receipt?> Previous(Guid companyId, Guid id, ExternalRequest request)
    {
        var key = $"{companyId}:{request.EventId}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 2))");
        var last = await db.Inbox.FindAsync(companyId, request.EventId);
        if (last == null) return null;
        Require(last.Fingerprint == Fingerprint(id, request), "Событие уже использовано с другими данными.", "EVENT_ID_REUSED");
        return JsonSerializer.Deserialize<Receipt>(last.Result);
    }
    public void Remember(Guid companyId, ExternalRequest request, Receipt receipt)
    {
        db.Inbox.Add(new InboxMessage
        {
            CompanyId = companyId,
            EventId = request.EventId,
            Fingerprint = Fingerprint(receipt.BookingId, request),
            Result = JsonSerializer.Serialize(receipt)
        });
        db.Logs.Add(new IntegrationLog { CompanyId = companyId, At = DateTime.UtcNow, EventId = request.EventId, Text = "Входящая отмена" });
    }
}
