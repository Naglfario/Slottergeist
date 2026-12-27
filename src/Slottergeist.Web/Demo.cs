using Microsoft.EntityFrameworkCore;
using Slottergeist.Application;
using Slottergeist.Domain;
using Slottergeist.Infrastructure;
namespace Slottergeist.Web;

public static class Demo
{
    static DateTime CreationTime(Company company, DateOnly day, DateTime candidate)
    {
        var earliest = company.DayStartUtc(day.AddDays(1 - company.Horizon));
        return candidate < earliest ? earliest : candidate;
    }

    // Only the original 30-day demo generation used the hall name alone as the history detail.
    // Do not reinterpret bookings after an owner has shortened their company's horizon.
    static async Task RepairDemoDates(RentalDb db)
    {
        var candidates = await db.Bookings.FromSqlRaw("""
            SELECT b.* FROM "Bookings" b
            JOIN "Companies" c ON c."Id" = b."CompanyId"
            JOIN "Members" m ON m."CompanyId" = c."Id" AND m."Role" = 'Owner'
            JOIN "AspNetUsers" u ON u."Id" = m."UserId"
            WHERE ((c."Slug" = 'forma' AND u."PhoneNumber" = '+79990000001')
                OR (c."Slug" = 'svet' AND u."PhoneNumber" = '+79990000002'))
              AND c."Horizon" = 30
              AND (b."Start" AT TIME ZONE 'Europe/Moscow')::date -
                  (b."Created" AT TIME ZONE 'Europe/Moscow')::date >= 30
            """).Include(b => b.Company).Include(b => b.Hall).ToListAsync();
        foreach (var b in candidates)
        {
            if (b.History.Length is < 1 or > 2 || b.Version != b.History.Length ||
                b.History[0].Action != "booking.created" || b.History[0].Detail != b.Hall.Name ||
                b.History.Any(x => x.Source != "client" || x.Actor != b.UserId) ||
                (b.History.Length == 2 && b.History[1].Action != "booking.cancelled")) continue;
            b.Created = CreationTime(b.Company, b.Company.Today(b.Start), b.Created);
            var history = b.History.ToArray();
            history[0] = history[0] with { At = b.Created };
            if (history.Length == 2 && history[1].At <= b.Created)
                history[1] = history[1] with { At = b.Created.AddHours(1) };
            b.History = history;
        }
    }

    public static async Task Seed(IServiceProvider services, IConfiguration cfg)
    {
        var db = services.GetRequiredService<RentalDb>();
        var accounts = services.GetRequiredService<Accounts>();
        var delivery = services.GetRequiredService<Delivery>();
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(75635421)");
        var fresh = !await db.Companies.AnyAsync();
        // Only upgrade the original demo pair. Never infer demo ownership from a public slug alone.
        var existing = await (from c in db.Companies
                              join m in db.Members on c.Id equals m.CompanyId
                              join u in db.Users on m.UserId equals u.Id
                              where m.Role == "Owner" &&
                                  (c.Slug == "forma" && c.Name == "Студия Форма" && u.PhoneNumber == "+79990000001" ||
                                   c.Slug == "svet" && c.Name == "Пространство Свет" && u.PhoneNumber == "+79990000002")
                              select c).ToDictionaryAsync(c => c.Slug);
        if (!fresh && (existing.Count != 2 ||
            !await db.Users.AnyAsync(u => u.PhoneNumber == "+79990000003" && u.FullName == "София Орлова") ||
            !await db.Users.AnyAsync(u => u.PhoneNumber == "+79990000004" && u.FullName == "Илья Миронов")))
        {
            await RepairDemoDates(db);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return;
        }

        var now = DateTime.UtcNow;
        string[] colors = ["#386c60", "#b06442", "#5c62a4", "#b08325", "#427898", "#a05578"];
        string[] names = ["Атриум", "Баланс", "Веранда", "Галерея", "Дюна", "Зенит", "Каскад", "Линия", "Маяк", "Оранжерея",
            "Нева", "Аврора", "Панорама", "Ритм", "Сцена", "Фонтанка", "Мансарда", "Этюд", "Ладога", "Причал",
            "Горизонт", "Север", "Эркер", "Купол", "Атлас", "Мозаика", "Спектр", "Лекторий", "Палитра", "Белые ночи",
            "Рассвет", "Луч", "Сияние"];
        string[] clients = ["Изя Шниперсон", "Джефри Лебовски", "Клинт Иствуд", "Джим Джармуш", "Бастер Китон",
            "Арнольд Шварценеггер", "Тони Сопрано", "Винсент Вега", "Антон Чигур", "Стив Бушеми", "Юрий Норштейн",
            "Джон Уик", "Николос Кейдж", "Альфред Хичкок", "Жан Ренуар", "Огюст Ренуар", "Амадео Модильяни",
            "Микилянджело Караваджо", "Серджио Леоне", "Джон Хьюстон", "Дон Сигел", "Мартин Макдона", "Билли Уайлдер"];
        var people = new List<User>();
        var next = 3;
        foreach (var name in clients)
        {
            string phone;
            User? person;
            do
            {
                phone = $"+799900{next++:00000}";
                person = await db.Users.SingleOrDefaultAsync(u => u.PhoneNumber == phone);
            } while (person != null && (fresh || (phone, person.FullName) is not
                (("+79990000003", "София Орлова") or ("+79990000004", "Илья Миронов"))));
            person ??= await accounts.Ensure(phone, name, true);
            person.FullName = name;
            people.Add(person);
        }
        for (int i = 0; i < 2; i++)
        {
            var slug = i == 0 ? "forma" : "svet";
            var c = fresh ? new Company { Slug = slug, Step = 5 } : existing[slug];
            c.Name = i == 0 ? "Вейланд-Ютани" : "Пространство Свет";
            if (fresh || c.Address is "Москва, ул. Лесная, 12" or "Москва, ул. Малая Ордынка, 6")
                c.Address = i == 0 ? "Санкт-Петербург, Лиговский проспект, 74" : "Санкт-Петербург, Каменноостровский проспект, 38";
            if (fresh)
            {
                var owner = await accounts.Ensure("+7999000000" + (i + 1), i == 0 ? "Анна Левина" : "Антон Харитонов", true);
                c.OwnerName = owner.FullName;
                db.Members.Add(new CompanyMember { Company = c, UserId = owner.Id });
            }
            if (fresh && i == 0 && cfg["Demo:Key"] is { Length: >= 24 } key && cfg["Demo:Secret"] is { Length: >= 24 } secret)
                db.Integrations.Add(new IntegrationSettings
                {
                    CompanyId = c.Id,
                    Url = cfg["AllowedWebhooks:0"]!,
                    KeyHash = Delivery.Hash(key),
                    ProtectedSecret = delivery.Protect(secret),
                    Enabled = true
                });
            var today = c.Today(now);
            var oldHalls = await db.Halls.Where(h => h.CompanyId == c.Id).ToListAsync();
            var previous = await db.Bookings.Where(b => b.CompanyId == c.Id).ToListAsync();
            var random = new Random(7531 + i);
            for (int j = 0; j < (i == 0 ? 30 : 3); j++)
            {
                var oldName = $"{j + 1:00} · {names[j % 10]}";
                var old = oldHalls.FirstOrDefault(x => x.Name == oldName);
                if (!fresh && (old == null || !old.Published)) continue;
                var h = old ?? new Hall
                {
                    CompanyId = c.Id,
                    Area = 45 + j * 4,
                    Capacity = 12 + j,
                    Color = colors[j % 6],
                    Description = j % 2 == 0 ? "Панорамные окна, зеркала и паркет. Акустическая система включена в стоимость." : "Светлая студия с мягким полом, раздевалкой и звуковой системой.",
                    Schedule = new()
                    {
                        Week = Enumerable.Range(0, 7).Select(day => new WorkingInterval(day, j == 0 ? 0 : 480 + j % 3 * 30, j == 0 ? 1440 : 1320)).ToArray(),
                        Exceptions = j % 4 == 0 ? [new(today.AddDays(10), [])] : [],
                        Blocks = j % 3 == 0 ? [new(today.AddDays(1), 840, 900, "Уборка")] : []
                    },
                    Pricing = new()
                    {
                        BaseRate = 1000 + j * 50,
                        Rules = [new("День",[0,1,2,3,4],540,1020,800+j*50),
                        new("Вечер",[0,1,2,3,4],1020,1320,1500+j*50),new("Выходной",[5,6],540,1320,2000+j*50)],
                        Durations = [new(180, 10), new(300, 15)]
                    }
                };
                h.Name = $"{j + 1:00} · {names[j + i * 30]}";
                if (fresh) db.Halls.Add(h);
                else h.Version++;
                var occupied = previous.Where(b => b.HallId == h.Id).ToList();
                foreach (var b in occupied.Where(b => b.History.FirstOrDefault()?.Detail == oldName &&
                    b.History.Length <= 2 && b.History.All(x => x.Source == "client" && x.Actor == b.UserId) &&
                    (b.Phone, b.Client) is ("+79990000003", "София Орлова") or ("+79990000004", "Илья Миронов")))
                {
                    var person = people[random.Next(people.Count)];
                    b.Client = person.FullName;
                    b.Phone = person.PhoneNumber!;
                    b.UserId = person.Id;
                    b.History = b.History.Select(x => x with { Actor = person.Id, Detail = x.Detail == oldName ? h.Name : x.Detail }).ToArray();
                    b.Version++;
                }
                void Book(DateOnly day, int start, int duration, bool cancelled = false)
                {
                    var interval = new Period(start, start + duration);
                    if (!h.Schedule.Covers(day, interval)) return;
                    var from = c.Utc(day, start);
                    var to = c.Utc(day, interval.End);
                    if (occupied.Any(b => b.Status == BookingStatus.Confirmed && b.Start < to && b.End > from)) return;
                    var person = people[random.Next(people.Count)];
                    var created = CreationTime(c, day, (from < now ? from : now).AddHours(-random.Next(24, 168)));
                    var b = new Booking
                    {
                        CompanyId = c.Id, HallId = h.Id, UserId = person.Id, Client = person.FullName,
                        Phone = person.PhoneNumber!, Start = from, End = to, Created = created,
                        Price = h.Pricing.Calculate(day, interval)
                    };
                    b.Record(created, "booking.created", "client", person.Id, h.Name);
                    if (cancelled)
                    {
                        b.Status = BookingStatus.Cancelled;
                        var cancelledAt = created.AddHours(random.Next(1, 23));
                        b.Record(cancelledAt > now ? now : cancelledAt, "booking.cancelled", "client", person.Id, "Изменение планов");
                    }
                    occupied.Add(b);
                    db.Bookings.Add(b);
                }
                for (int offset = -28; offset <= 28 && offset < c.Horizon; offset++)
                {
                    var day = today.AddDays(offset);
                    if (j == 0)
                    {
                        if (offset == 0) Book(day, c.Local(now).Hour * 60, 60);
                        else if (offset % 3 == 0) Book(day, 1140, 90, offset % 9 == 0);
                        continue;
                    }
                    // Vary the load by hall and day, leaving gaps and whole days free.
                    if (random.Next(5) == 0) continue;
                    int first = j < 3 ? 15 : 9;
                    for (int hour = first; hour <= 18; hour += 3)
                        if (random.Next(100) < 58)
                            Book(day, hour * 60 + random.Next(3) * 30, 60 + random.Next(3) * 30, random.Next(8) == 0);
                }
            }
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }
}
