using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Slottergeist.Domain;
using static Slottergeist.Domain.RuleError;

namespace Slottergeist.Web;

public partial class WorkspaceController
{
    const int PageSize = 30;

    [Authorize, HttpGet("bookings/{id:guid}")]
    public async Task<object> Details(Guid id, bool admin = false)
    {
        await using var snapshot = await ReadSnapshot();
        var q = db.Bookings.AsNoTracking().Where(b => b.Id == id);
        if (admin)
        {
            var c = await Owned();
            q = q.Where(b => b.CompanyId == c.Id);
        }
        else q = q.Where(b => b.UserId == Actor);
        var b = await q.Include(b => b.Company).Include(b => b.Hall).SingleOrDefaultAsync()
            ?? throw new RuleError("Бронирование недоступно.");
        await snapshot.CommitAsync();
        return ViewBooking(b, admin);
    }

    static IQueryable<Booking> InPeriod(IQueryable<Booking> q, Company company, DateOnly? from, DateOnly? to)
    {
        if (from is DateOnly first)
        {
            var low = company.DayStartUtc(first);
            q = q.Where(b => b.Start >= low);
        }
        if (to is DateOnly last && last < DateOnly.MaxValue)
        {
            var high = company.DayStartUtc(last.AddDays(1));
            q = q.Where(b => b.Start < high);
        }
        return q;
    }

    [Authorize, HttpGet("bookings")]
    public async Task<object> List(bool admin = false, DateOnly? from = null, DateOnly? to = null,
        Guid? hall = null, string? search = null, string? state = null, int page = 1)
    {
        Require(page > 0, "Некорректная страница.");
        var now = Now;
        var q = db.Bookings.AsNoTracking();
        if (admin)
        {
            var c = await Owned();
            q = InPeriod(q.Where(b => b.CompanyId == c.Id), c, from, to);
            if (hall.HasValue) q = q.Where(b => b.HallId == hall);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim().ToLowerInvariant();
                var number = new string(term.Where(char.IsDigit).ToArray());
                if (number.Length == 11 && number[0] == '8') number = "7" + number[1..];
                q = q.Where(b => b.Client.ToLower().Contains(term) || (number != "" && b.Phone.Contains(number)));
            }
        }
        else q = q.Where(b => b.UserId == Actor);

        var groups = q.Select(b => new
        {
            Booking = b,
            State = b.Status == BookingStatus.Cancelled ? "Отменено" : b.Start > now ? "Предстоит" :
                b.End > now ? "Идёт сейчас" : "Завершено"
        });
        var counts = await groups.GroupBy(x => x.State).Select(g => new { State = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.State, x => x.Count);
        if (!string.IsNullOrEmpty(state)) groups = groups.Where(x => x.State == state);
        var total = string.IsNullOrEmpty(state) ? counts.Values.Sum() : counts.GetValueOrDefault(state);
        var pages = (int)Math.Ceiling((double)total / PageSize);
        page = Math.Min(page, Math.Max(pages, 1));
        var rows = await groups.OrderBy(x => x.Booking.Start).ThenBy(x => x.Booking.Id)
            .Skip((page - 1) * PageSize).Take(PageSize).Select(x => new
            {
                x.Booking.Id,
                x.Booking.Start,
                x.Booking.End,
                x.State,
                x.Booking.Client,
                x.Booking.Phone,
                x.Booking.Hall.Photo,
                Hall = x.Booking.Hall.Name,
                x.Booking.Company.Name,
                x.Booking.Company.OwnerName,
                x.Booking.Company.Address,
                Total = EF.Property<int>(x.Booking, "Total")
            }).ToArrayAsync();
        return new
        {
            counts,
            page,
            total,
            pages,
            items = rows.Select(x =>
            {
                var c = new Company { Name = x.Name, OwnerName = x.OwnerName };
                var period = Availability.LocalPeriod(c, new Booking { Start = x.Start, End = x.End });
                return new
                {
                    x.Id,
                    x.State,
                    x.Client,
                    x.Phone,
                    x.Hall,
                    x.Photo,
                    c.Zone,
                    x.Address,
                    company = c.DisplayName,
                    date = c.Today(x.Start),
                    period.Start,
                    period.End,
                    price = new { x.Total }
                };
            })
        };
    }

    [Authorize, HttpGet("calendar")]
    public async Task<object> Calendar(DateOnly from, DateOnly to, Guid? hall = null)
    {
        await using var snapshot = await ReadSnapshot();
        var c = await Owned();
        var now = Now;
        var today = c.Today(now);
        int days = to.DayNumber - from.DayNumber + 1;
        Require(days is >= 1 and <= 7 && (days == 1 || hall.HasValue), "Выберите день или неделю одного зала.");
        var halls = await db.Halls.AsNoTracking()
            .Where(h => h.CompanyId == c.Id && !h.Archived && (hall == null || h.Id == hall))
            .OrderBy(h => h.Name).ThenBy(h => h.Id).ToArrayAsync();
        var query = db.Bookings.AsNoTracking().Where(b => b.CompanyId == c.Id && !b.Hall.Archived &&
            b.Status == BookingStatus.Confirmed && (!hall.HasValue || b.HallId == hall));
        var entries = await InPeriod(query, c, from, to).Select(b => new
        {
            b.Id,
            b.HallId,
            b.Start,
            b.End,
            b.Client,
            Total = EF.Property<int>(b, "Total")
        }).ToArrayAsync();
        await snapshot.CommitAsync();
        var busy = entries.ToLookup(b => (b.HallId, c.Today(b.Start)), b =>
            new Booking { Id = b.Id, HallId = b.HallId, Start = b.Start, End = b.End, Status = BookingStatus.Confirmed });
        var columns = halls.SelectMany(h => Enumerable.Range(0, days).Select(offset =>
        {
            var date = from.AddDays(offset);
            var starts = Availability.Starts(c, h, date, now, busy[(h.Id, date)]).Select(s => s.Start).ToHashSet();
            var hours = h.Schedule.Hours(date).ToArray();
            var blocks = h.Schedule.Blocks.Where(b => b.Date == date).ToArray();
            var cells = Enumerable.Range(0, 48).Select(index =>
            {
                int t = index * 30;
                var block = blocks.FirstOrDefault(b => b.Start < t + 30 && b.End > t);
                var kind = starts.Contains(t) ? "free" : block != null ? "blocked" :
                    !h.Published || date >= today.AddDays(c.Horizon) || !hours.Any(p => p.Start <= t && p.End >= t + 30) ? "closed" :
                    date < today || (date == today && t <= c.Local(now).TimeOfDay.TotalMinutes) ? "past" : "short";
                return new { kind, comment = block?.Comment };
            });
            return new { hallId = h.Id, h.Version, date, cells };
        }));
        return new
        {
            companyId = c.Id,
            today,
            local = c.Local(now),
            c.Horizon,
            c.Slug,
            c.Zone,
            columns,
            bookings = entries.Select(x =>
        {
            var p = Availability.LocalPeriod(c, new Booking { Start = x.Start, End = x.End });
            return new { x.Id, x.HallId, x.Client, date = c.Today(x.Start), p.Start, p.End, price = new { x.Total } };
        })
        };
    }
}
