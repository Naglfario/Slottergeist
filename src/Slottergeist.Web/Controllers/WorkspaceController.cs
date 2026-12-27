using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Slottergeist.Infrastructure;
using Slottergeist.Application;
using Slottergeist.Domain;
using static Slottergeist.Domain.RuleError;
using System.Security.Claims;
namespace Slottergeist.Web;

public record Login(string Phone, string Code, string Name = "", string Company = "", bool Register = false);
public record CancelRequest(Guid Id, Guid CompanyId, bool Admin, int Version, string Reason = "");
public record Selection(Guid HallId, DateOnly Date, int Start, int End, Guid? BookingId = null);
public record PhoneRequest(string Phone);

[ApiController, Route("ui"), AutoValidateAntiforgeryToken, ApiExplorerSettings(IgnoreApi = true)]
public partial class WorkspaceController(RentalDb db, Catalog catalog, Accounts accounts, SignInManager<User> sign,
    IPhoneCodes codes, PhoneLimits limits, RentalService rentals, IRentalStore store, TimeProvider clock) : ControllerBase
{
    // Split queries must see one version of the hall, even when a policy is being edited.
    Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction> ReadSnapshot() =>
        db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, HttpContext.RequestAborted);

    Guid? Actor => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
    DateTime Now => clock.GetUtcNow().UtcDateTime;
    async Task<Company> Owned() => await catalog.Owned(Actor!.Value);
    async Task<Company> Public(string slug) => await db.Companies.AsNoTracking().SingleOrDefaultAsync(x => x.Slug == slug)
        ?? throw new RuleError("Компания не найдена.");

    [HttpGet("me")]
    public async Task<object> Me()
    {
        if (Actor == null) return new { signed = false };
        var user = await db.Users.FindAsync(Actor.Value);
        if (user == null) return new { signed = false };
        var c = await db.Members.Where(x => x.UserId == Actor && x.Role == "Owner").Select(m => m.Company).FirstOrDefaultAsync();
        return new { signed = true, user.NeedsName, fullName = user.NeedsName ? "Клиент" : user.FullName, user.PhoneNumber, company = c, today = c?.Today(Now), local = c?.Local(Now) };
    }

    [HttpPost("code"), EnableRateLimiting("send")]
    public async Task<object> Code(PhoneRequest r)
    {
        var phone = Account.Phone(r.Phone);
        if (!limits.Allow(phone, sending: true)) return StatusCode(429);
        await codes.Send(phone);
        return new { sent = true };
    }
    [HttpPost("login"), EnableRateLimiting("login")]
    public async Task<object> LoginUser(Login r)
    {
        var phone = Account.Phone(r.Phone);
        if (!limits.Allow(phone)) return StatusCode(429);
        Require(codes.Valid(phone, r.Code), "Неверный код подтверждения.");
        var u = r.Register ? await accounts.Register(phone, r.Name, r.Company) :
            await db.Users.SingleOrDefaultAsync(x => x.PhoneNumber == phone) ?? throw new RuleError("Аккаунт появится после первой брони или регистрации бизнеса.");
        u.PhoneNumberConfirmed = true;
        await db.SaveChangesAsync();
        await sign.SignInAsync(u, false);
        return new { owner = await db.Members.AnyAsync(x => x.UserId == u.Id) };
    }
    [HttpPost("logout")]
    public async Task<object> Logout() { await sign.SignOutAsync(); return new { signed = false }; }

    [Authorize, HttpPost("company")]
    public Task<Company> Company(CompanyEdit edit) => catalog.Edit(Actor!.Value, edit);
    [Authorize, HttpPost("photo"), RequestSizeLimit(5500000)]
    public async Task<object> Photo(IFormFile file, [FromServices] IPhotos photos)
    {
        var company = await Owned();
        using var s = file.OpenReadStream();
        var photoId = await photos.Save(s, file.Length, file.ContentType);
        db.Photos.Add(new HallPhoto { Id = photoId, CompanyId = company.Id, Uploaded = Now });
        try { await db.SaveChangesAsync(); }
        catch { photos.Delete(photoId); throw; }
        return new { photoId };
    }
    [Authorize, HttpPost("hall")]
    public Task<Hall> Hall(HallEdit edit) => catalog.Save(Actor!.Value, edit);
    [Authorize, HttpPost("policy")]
    public Task<Hall> Policy(PolicyInput edit) => catalog.Policy(Actor!.Value, edit.ToEdit());
    [Authorize, HttpGet("halls")]
    public async Task<object> Halls()
    {
        var c = await Owned();
        return await db.Halls.AsNoTracking().Where(h => h.CompanyId == c.Id && !h.Archived).OrderBy(h => h.Name).ThenBy(h => h.Id)
            .Select(h => new
            {
                h.Id,
                h.Name,
                h.Color,
                h.Photo,
                h.PhotoId,
                h.Active,
                h.Description,
                h.Area,
                h.Capacity,
                h.Version,
                baseRate = EF.Property<int>(h, "BaseRate"),
                published = h.Active && EF.Property<List<WorkingInterval>>(h, "WorkingIntervals").Any() && EF.Property<int>(h, "BaseRate") > 0
            }).ToArrayAsync();
    }

    [Authorize, HttpGet("halls/{id:guid}")]
    public async Task<object> HallDetails(Guid id)
    {
        await using var snapshot = await ReadSnapshot();
        var c = await Owned();
        var hall = await db.Halls.AsNoTracking().SingleOrDefaultAsync(h => h.CompanyId == c.Id && h.Id == id && !h.Archived)
            ?? throw new RuleError("Зал недоступен. Выберите другой зал.");
        await snapshot.CommitAsync();
        return new { hall.Version, hall.Schedule, hall.Pricing };
    }
    [Authorize, HttpPost("contact")]
    public async Task<object> Contact(PhoneRequest r)
    {
        var c = await Owned();
        var phone = Account.Phone(r.Phone);
        return new
        {
            client = await db.Bookings.Where(b => b.CompanyId == c.Id && b.Phone == phone)
            .OrderByDescending(b => b.Created).Select(b => b.Client).FirstOrDefaultAsync()
        };
    }

    object ViewBooking(Booking b, bool admin) => new
    {
        b.Id,
        b.CompanyId,
        b.HallId,
        b.Version,
        b.Client,
        b.Phone,
        b.Hall.Photo,
        hall = b.Hall.Name,
        company = b.Company.DisplayName,
        companySlug = b.Company.Slug,
        b.Company.Address,
        b.Company.Zone,
        date = b.Company.Today(b.Start),
        start = Availability.LocalPeriod(b.Company, b).Start,
        end = Availability.LocalPeriod(b.Company, b).End,
        state = b.State(Now),
        b.Price,
        history = !admin ? null : b.History.Select(x => new { at = b.Company.Local(x.At), x.Action, x.Source, x.Detail })
    };

    [HttpGet("public/{slug}")]
    public async Task<object> PublicDay(string slug, DateOnly? date = null, Guid? hallId = null, Guid? moving = null)
    {
        await using var snapshot = await ReadSnapshot();
        var c = await Public(slug);
        if (moving.HasValue) Require(Actor.HasValue && (await Owned()).Id == c.Id, "Бронь недоступна.");
        var now = Now;
        var today = c.Today(now);
        var d = date ?? today;
        if (d < today || d >= today.AddDays(c.Horizon))
            throw new RuleError("Дата за пределами горизонта.", new { today });
        var halls = await db.Halls.AsNoTracking().Where(h => h.CompanyId == c.Id && h.Active && !h.Archived && (hallId == null || h.Id == hallId)).OrderBy(x => x.Name).ToListAsync();
        var published = halls.Where(h => h.Published).ToArray();
        // An explicit date is authoritative. Otherwise try today, then read busy periods in batches.
        var limit = date.HasValue ? d.AddDays(1) : today.AddDays(c.Horizon);
        ILookup<(Guid Hall, DateOnly Day), Booking> busy;
        do
        {
            var until = d.AddDays(Math.Min(d == today ? 1 : 14, limit.DayNumber - d.DayNumber));
            var low = c.DayStartUtc(d);
            var high = c.DayStartUtc(until);
            var rows = await db.Bookings.AsNoTracking().Where(b => b.CompanyId == c.Id && b.Id != moving && b.Status == BookingStatus.Confirmed
                && (!hallId.HasValue || b.HallId == hallId) && b.Start < high && b.End > low)
                .Select(b => new Booking { HallId = b.HallId, Start = b.Start, End = b.End, Status = b.Status })
                .ToListAsync(HttpContext.RequestAborted);
            busy = rows.ToLookup(b => (b.HallId, c.Today(b.Start)));
            if (date.HasValue || published.Length == 0) break;
            while (d < until && !published.Any(h => Availability.Starts(c, h, d, now, busy[(h.Id, d)]).Any()))
                d = d.AddDays(1);
            if (d < until) break;
        } while (d < limit);
        // No slot in the whole horizon. Return today's empty schedule so dates stay selectable.
        await snapshot.CommitAsync();
        var exhausted = d == limit;
        if (exhausted) d = today;
        return new
        {
            c.DisplayName,
            c.Slug,
            c.Address,
            c.Zone,
            c.Horizon,
            today,
            date = d,
            halls = published.Select(h => new
            {
                h.Id,
                h.Name,
                h.Description,
                h.Color,
                h.Area,
                h.Capacity,
                h.Photo,
                h.Pricing.BaseRate,
                times = (exhausted ? Enumerable.Empty<Availability.Slot>() : Availability.Starts(c, h, d, now, busy[(h.Id, d)]))
                    .Select(t => new { t.Start, t.MaxMinutes, price = h.Pricing.Calculate(d, new(t.Start, t.Start + 60)).Total })
            })
        };
    }

    [HttpPost("quote/{slug}")]
    public async Task<object> Quote(string slug, Selection r)
    {
        await using var snapshot = await ReadSnapshot();
        var c = await Public(slug);
        if (r.BookingId.HasValue) Require(Actor.HasValue && (await Owned()).Id == c.Id, "Бронь недоступна.");
        Require(r.Date >= c.Today(Now) && r.Date < c.Today(Now).AddDays(c.Horizon), "Недоступная дата.");
        var h = await store.HallFor(c.Id, r.HallId);
        var busy = await store.Occupied(h.Id, r.Date, c, r.BookingId);
        await snapshot.CommitAsync();
        var range = new Period(r.Start, r.End);
        Require(Availability.Allowed(c, h, r.Date, range, Now, busy), "Это время недоступно.");
        return h.Pricing.Calculate(r.Date, range);
    }

    [HttpPost("reserve/{slug}"), EnableRateLimiting("reserve")]
    public async Task<object> Reserve(string slug, Reservation r, bool admin = false)
    {
        var c = await Public(slug);
        if (Actor == null)
        {
            var phone = Account.Phone(r.Phone);
            if (!limits.Allow(phone)) return StatusCode(429);
            Require(!admin && codes.Valid(phone, r.Code), "Неверный код подтверждения.");
        }
        var b = await rentals.Reserve(c.Id, Actor, admin, r);
        if (Actor == null) await sign.SignInAsync((await db.Users.FindAsync(b.UserId))!, false);
        return ViewBooking(b, admin);
    }

    [Authorize, HttpPost("cancel")]
    public Task<Receipt> Cancel(CancelRequest r) => rentals.Cancel(r.CompanyId, r.Id, Actor!.Value, r.Admin, r.Version, r.Reason);
}
