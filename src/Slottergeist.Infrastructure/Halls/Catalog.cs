using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Slottergeist.Application;
using Slottergeist.Domain;
using static Slottergeist.Domain.RuleError;
namespace Slottergeist.Infrastructure;

public record CompanyEdit(string Name, string Address, string Slug, int Horizon);
public record HallEdit(Guid? Id, int Version, string Name, string Description, int? Area, int? Capacity, string Color, bool Active, Guid? PhotoId);
// Missing sections keep the stored values. Only an explicit [] clears a collection.
public record ScheduleEdit(WorkingInterval[]? Week = null, ScheduleException[]? Exceptions = null, HallBlock[]? Blocks = null)
{
    public Schedule Apply(Schedule current) => new()
    {
        Week = Week ?? current.Week,
        Exceptions = Exceptions ?? current.Exceptions,
        Blocks = Blocks ?? current.Blocks
    };
}
public record PricingEdit(int? BaseRate = null, TariffRule[]? Rules = null, DurationPricingRule[]? Durations = null)
{
    public Pricing Apply(Pricing current) => new()
    {
        BaseRate = BaseRate ?? current.BaseRate,
        Rules = Rules ?? current.Rules,
        Durations = Durations ?? current.Durations
    };
}
public record PolicyEdit(Guid Id, int Version, ScheduleEdit? Schedule = null, PricingEdit? Pricing = null, Guid? Copy = null, bool Archive = false);

public class Catalog(RentalDb db, Accounts accounts, IRentalStore store, TimeProvider clock, IPhotos photos)
{
    public async Task<Company> Owned(Guid user) => await db.Members.AsNoTracking().Where(m => m.UserId == user && m.Role == "Owner")
        .Select(m => m.Company).FirstOrDefaultAsync() ?? throw new RuleError("Нет доступа к компании.");

    public Task<Company> Edit(Guid owner, CompanyEdit r) => store.Transaction(async () =>
    {
        var owned = await Owned(owner);
        var c = await db.Companies.FromSqlInterpolated($"SELECT * FROM \"Companies\" WHERE \"Id\"={owned.Id} FOR UPDATE").SingleAsync();
        Require(r.Horizon is >= 1 and <= 365 && r.Name.Length <= 100 && r.Address.Length <= 250, "Проверьте название, адрес и горизонт 1–365 дней.");
        Require(Regex.IsMatch(r.Slug, @"^[a-z0-9]+(-[a-z0-9]+)*$") && r.Slug.Length <= 60, "Адрес должен содержать латинские буквы, цифры и дефисы.");
        var slug = await accounts.FreeSlug(r.Slug, c.Id);
        if (slug != r.Slug) throw new RuleError($"Адрес занят. Свободный вариант — {slug}", new { slug });
        c.Name = r.Name.Trim(); c.Address = r.Address.Trim(); c.Slug = slug; c.Horizon = r.Horizon;
        c.Step = Math.Max(2, c.Step);
        return c;
    });

    public Task<Hall> Save(Guid owner, HallEdit r) => store.Transaction(async () =>
    {
        var c = await store.CompanyFor((await Owned(owner)).Id, owner);
        Require(r.Name.Trim().Length is > 0 and <= 100 && r.Description.Length <= 2000 && r.Area is not <= 0 && r.Capacity is not <= 0,
            "Проверьте название, описание, площадь и вместимость.");
        Require(Regex.IsMatch(r.Color, "^#[a-fA-F0-9]{6}$"), "Некорректный цвет.");
        Hall hall;
        if (r.Id.HasValue)
        {
            await store.LockHalls(c.Id, r.Id.Value);
            hall = await store.HallFor(c.Id, r.Id.Value);
            Require(hall.Version == r.Version && !hall.Archived, "Данные зала изменились, обновите страницу.");
        }
        else
        {
            hall = new Hall { CompanyId = c.Id };
            db.Halls.Add(hall);
        }
        HallPhoto? image = null;
        if (r.PhotoId is Guid photoId)
        {
            image = await db.Photos.FromSqlInterpolated($"""
                SELECT * FROM "Photos" WHERE "CompanyId"={c.Id} AND "Id"={photoId} FOR SHARE
                """).SingleOrDefaultAsync();
            if (image == null || !photos.Exists(photoId))
                throw new RuleError("Фото недоступно. Загрузите файл заново или продолжите без него.", new { photoUnavailable = true });
        }
        hall.PhotoId = image?.Id;
        hall.Photo = image?.Url;
        hall.Name = r.Name.Trim(); hall.Description = r.Description.Trim();
        hall.Color = r.Color; hall.Area = r.Area; hall.Capacity = r.Capacity; hall.Active = r.Active; hall.Version++;
        if (c.Step <= 2) { c.FirstHall = hall.Id; c.Step = 3; }
        return hall;
    });

    public Task<Hall> Policy(Guid owner, PolicyEdit r) => store.Transaction(async () =>
    {
        var c = await store.CompanyFor((await Owned(owner)).Id, owner);
        await store.LockHalls(c.Id, r.Id, r.Copy ?? r.Id);
        var h = await store.HallFor(c.Id, r.Id);
        Require(h.Version == r.Version && !h.Archived, "Настройки уже изменились. Обновите страницу.");
        Require((r.Copy.HasValue ? 1 : 0) + (r.Archive ? 1 : 0) + (r.Schedule != null ? 1 : 0) + (r.Pricing != null ? 1 : 0) == 1,
            "Выберите одно действие с залом.");
        if (r.Copy.HasValue)
        {
            var source = await store.HallFor(c.Id, r.Copy.Value);
            Require(!source.Archived && source.Id != h.Id && source.Published, "Выберите другой опубликованный зал.");
            h.Schedule = source.Schedule with { Blocks = h.Schedule.Blocks };
            h.Pricing = source.Pricing;
        }
        if (r.Schedule != null)
        {
            Require(r.Schedule is not { Week: null, Exceptions: null, Blocks: null }, "Укажите изменения расписания.");
            h.Schedule = r.Schedule.Apply(h.Schedule);
        }
        if (r.Pricing != null)
        {
            Require(r.Pricing is not { BaseRate: null, Rules: null, Durations: null }, "Укажите изменения тарифов.");
            h.Pricing = r.Pricing.Apply(h.Pricing);
            h.Pricing.Validate();
        }
        h.Schedule.Validate();
        if (r.Schedule != null || r.Copy != null)
        {
            Require(h.Schedule.HasBookableWeek(),
                "Добавьте рабочий интервал хотя бы с одним полным часом аренды.");
        }
        if (r.Archive || r.Schedule != null || r.Copy != null)
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var booked = await db.Bookings.AsNoTracking().Where(b => b.CompanyId == c.Id && b.HallId == h.Id &&
                b.Status == BookingStatus.Confirmed && b.End > now)
                .Select(b => new Booking { Id = b.Id, Client = b.Client, Start = b.Start, End = b.End }).ToListAsync();
            var conflicts = booked.Where(b => r.Archive || !h.Schedule.Covers(c.Today(b.Start), Availability.LocalPeriod(c, b)))
                .Select(b => new { b.Id, b.Client, Start = c.Local(b.Start) }).ToArray();
            if (conflicts.Length > 0) throw new RuleError("Сначала перенесите или отмените конфликтующие брони.", new { conflicts });
        }
        if (r.Archive) h.Archived = true;
        if (c.FirstHall == h.Id && c.Step < 5)
        {
            if (r.Archive) { c.Step = 2; c.FirstHall = null; }
            else c.Step = h.Published ? 5 : h.Schedule.Week.Length > 0 ? 4 : 3;
        }
        h.Version++;
        return h;
    });
}
