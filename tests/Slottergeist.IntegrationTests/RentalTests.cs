using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Slottergeist.Infrastructure;
using Slottergeist.Domain;
using Slottergeist.Application;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

namespace Slottergeist.IntegrationTests;

public sealed class RentalTests(PlatformFixture fx) : IClassFixture<PlatformFixture>
{
    async Task<T> Run<T>(Func<RentalDb, RentalService, IServiceProvider, Task<T>> action)
    {
        await using var scope = fx.App.Services.CreateAsyncScope();
        var s = scope.ServiceProvider;
        return await action(s.GetRequiredService<RentalDb>(), s.GetRequiredService<RentalService>(), s);
    }
    async Task<(Company c, Hall h, Guid owner, Reservation r)> Sample(int day, int start = 600)
        => await Run(async (db, _, _) =>
        {
            var c = await db.Companies.SingleAsync(c => c.Slug == "forma");
            var h = await db.Halls.FirstAsync(h => h.CompanyId == c.Id && h.Name.StartsWith("01"));
            var owner = await db.Members.Where(m => m.CompanyId == c.Id).Select(x => x.UserId).SingleAsync();
            var d = c.Today(DateTime.UtcNow).AddDays(day);
            var expected = h.Pricing.Calculate(d, new(start, start + 60)).Total;
            return (c, h, owner, new Reservation(h.Id, d, start, start + 60, expected, Phone: "+79991230000", Client: "Тест Клиент"));
        });
    Task<Booking> Create(Company c, Reservation r) => Run((_, svc, _) => svc.Reserve(c.Id, null, false, r));

    [Fact]
    public async Task HallPolicyRoundTripsInOrderAndCopiedRulesAreIndependent()
    {
        var (company, _, _, r) = await Sample(4);
        await Run(async (db, _, _) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            var source = new Hall
            {
                CompanyId = company.Id, Name = "Правила",
                Schedule = new()
                {
                    Week = [new(6, 720, 1440), new(0, 540, 720)],
                    Exceptions = [new(r.Date, [new(840, 1080), new(480, 720)]), new(r.Date.AddDays(-1), [])],
                    Blocks = [new(r.Date, 540, 570, "Уборка")]
                },
                Pricing = new()
                {
                    BaseRate = 550, Rules = [new("Утро", [6, 0, 4], 480, 720, 800), new("Вечер", [1], 900, 1440, 900)],
                    Durations = [new(240, 20), new(120, 5)]
                }
            };
            db.Add(source);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var stored = await db.Halls.SingleAsync(h => h.Id == source.Id);
            JsonSerializer.Serialize(stored.Schedule).ShouldBe(JsonSerializer.Serialize(source.Schedule));
            JsonSerializer.Serialize(stored.Pricing).ShouldBe(JsonSerializer.Serialize(source.Pricing));
            var copy = new Hall { CompanyId = company.Id, Name = "Копия", Schedule = stored.Schedule, Pricing = stored.Pricing };
            db.Add(copy);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var edited = await db.Halls.SingleAsync(h => h.Id == copy.Id);
            edited.Pricing = edited.Pricing with { Rules = [new("Другой", [4, 5], 600, 960, 1500)] };
            edited.Schedule = edited.Schedule with { Exceptions = [new(r.Date, [])], Blocks = [] };
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var reread = await db.Halls.SingleAsync(h => h.Id == copy.Id);
            reread.Pricing.Rules.Single().Days.ShouldBe(new[] { 4, 5 });
            reread.Schedule.Exceptions.Single().Intervals.ShouldBeEmpty();
            reread.Schedule.Blocks.ShouldBeEmpty();
            var original = await db.Halls.SingleAsync(h => h.Id == source.Id);
            JsonSerializer.Serialize(original.Schedule).ShouldBe(JsonSerializer.Serialize(source.Schedule));
            JsonSerializer.Serialize(original.Pricing).ShouldBe(JsonSerializer.Serialize(source.Pricing));
            return true;
        });
    }

    [Fact]
    public async Task BookingStoresQueryableHistoryAndAnIndependentItemizedQuote()
    {
        var (company, _, owner, r) = await Sample(5);
        await Run(async (db, _, _) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            var hall = new Hall
            {
                CompanyId = company.Id, Name = "Расчёт",
                Pricing = new()
                {
                    BaseRate = 1000, Rules = [new("День", [Period.Day(r.Date)], 600, 720, 1500)],
                    Durations = [new(120, 10)]
                }
            };
            var at = company.Utc(r.Date, 420).AddTicks(7);
            var booking = new Booking
            {
                CompanyId = company.Id, Hall = hall, HallId = hall.Id, UserId = owner, Created = at,
                Start = company.Utc(r.Date, 540), End = company.Utc(r.Date, 660),
                Price = hall.Pricing.Calculate(r.Date, new(540, 660))
            };
            booking.Record(at, "booking.created", "client", owner, hall.Name);
            db.Add(booking);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var stored = await db.Bookings.SingleAsync(x => x.Id == booking.Id);
            stored.Price.Rule.ShouldBe(new DurationPricingRule(120, 10));
            stored.Price.Items.Select(x => x.Amount).ShouldBe(new[] { 900, 1350 });
            stored.History.Single().At.ShouldBe(at);
            stored.Price = new Pricing { BaseRate = 1200 }.Calculate(r.Date, new(720, 780));
            stored.Start = company.Utc(r.Date, 720);
            stored.End = company.Utc(r.Date, 780);
            stored.Record(at.AddMinutes(1), "booking.updated", "administrator", owner, "Перенос");
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var totals = await db.Database.SqlQuery<int>($"""
                SELECT "Total" AS "Value" FROM "BookingHistory" WHERE "BookingId"={booking.Id} ORDER BY "Position"
                """).ToListAsync();
            totals.ShouldBe(new[] { 2250, 1200 });
            var moved = await db.Bookings.SingleAsync(b => b.Id == booking.Id);
            moved.Price.Rule.ShouldBeNull();
            moved.Price.Items.Single().Amount.ShouldBe(1200);
            moved.History.First().At.ShouldBe(at);
            return true;
        });
    }

    [Fact]
    public async Task ConcurrentReservationsProduceOneBookingAndOneEvent()
    {
        var (c, _, _, r) = await Sample(3);
        var attempts = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            try { return await Create(c, r with { Phone = $"+7999123010{i}" }); } catch (RuleError) { return null; }
        }));
        var b = attempts.OfType<Booking>().Single();
        await Run(async (db, _, _) =>
        {
            (await db.Outbox.CountAsync(x => x.Payload.Contains(b.Id.ToString()))).ShouldBe(1);
            (await db.Users.CountAsync(x => x.PhoneNumber!.StartsWith("+7999123010"))).ShouldBe(1);
            return true;
        });
    }

    [Fact]
    public async Task DatabaseEnforcesExclusionWithoutApplicationLock()
    {
        var (c, _, _, r) = await Sample(4);
        var existing = await Create(c, r);
        var ex = await Should.ThrowAsync<DbUpdateException>(() => Run(async (db, _, _) =>
        {
            db.Bookings.Add(new Booking
            {
                CompanyId = c.Id,
                HallId = r.HallId,
                UserId = existing.UserId,
                Start = existing.Start.AddMinutes(30),
                End = existing.End.AddMinutes(30),
                Price = existing.Price,
                Created = DateTime.UtcNow
            });
            return await db.SaveChangesAsync();
        }));
        ((PostgresException)ex.GetBaseException()).SqlState.ShouldBe("23P01");
    }
    [Fact]
    public async Task PriceChangeRequiresConfirmationAndIsolatedOwnersCannotMove()
    {
        var (c, h, owner, r) = await Sample(5);
        var b = await Create(c, r);
        var stale = r with { BookingId = b.Id, Version = 1, Expected = 0, Start = 720, End = 780 };
        await Should.ThrowAsync<RuleError>(() => Run((_, svc, _) => svc.Reserve(c.Id, owner, true, stale)));
        await Run(async (db, svc, sp) =>
        {
            var other = await db.Members.FirstAsync(x => x.CompanyId != c.Id);
            await Should.ThrowAsync<RuleError>(() => svc.Cancel(c.Id, b.Id, other.UserId, true, b.Version, ""));
            await Should.ThrowAsync<RuleError>(() => svc.Cancel(c.Id, b.Id, other.UserId, false, b.Version, ""));
            await Should.ThrowAsync<RuleError>(() => sp.GetRequiredService<Catalog>().Policy(other.UserId, new(h.Id, h.Version, Archive: true)));
            (await db.Bookings.AsNoTracking().SingleAsync(x => x.Id == b.Id)).Version.ShouldBe(1);
            return true;
        });
    }
    [Fact]
    public async Task TransferAndCreationCompeteAndLosingTransferIsRolledBack()
    {
        var (c, _, owner, r) = await Sample(6);
        var (_, _, _, target) = await Sample(6, 840);
        var b = await Create(c, r);
        async Task<bool> Attempt(Func<Task<Booking>> f) { try { await f(); return true; } catch (RuleError) { return false; } }
        var result = await Task.WhenAll(Attempt(() => Create(c, target)), Attempt(() => Run((_, svc, _) => svc.Reserve(c.Id, owner, true, target with { BookingId = b.Id, Version = b.Version }))));
        result.Count(x => x).ShouldBe(1);
        await Run(async (db, _, _) =>
        {
            var after = await db.Bookings.SingleAsync(x => x.Id == b.Id);
            after.Version.ShouldBe(result[0] ? 1 : 2);
            after.Start.ShouldBe(result[0] ? b.Start : c.Utc(target.Date, target.Start));
            return true;
        });
    }
    [Fact]
    public async Task BlockAndCreationCannotBothSucceed()
    {
        var (c, h, owner, r) = await Sample(7);
        var plan = h.Schedule with { Blocks = [.. h.Schedule.Blocks, new(r.Date, r.Start, r.End, "Ремонт")] };
        async Task<bool> Try(Func<Task> f) { try { await f(); return true; } catch (RuleError) { return false; } }
        var result = await Task.WhenAll(Try(() => Create(c, r)), Try(() => Run((_, _, s) => s.GetRequiredService<Catalog>().Policy(owner, new(h.Id, h.Version, new(Blocks: plan.Blocks))))));
        result.Count(x => x).ShouldBe(1);
    }
    [Fact]
    public async Task ApiKeyInboxReplayAndRelease()
    {
        var (c, _, _, r) = await Sample(8);
        var b = await Create(c, r);
        var req = new ExternalRequest(Guid.NewGuid(), "Тест API", b.Version);
        using var client = fx.Browser();
        var route = $"/api/v1/bookings/{b.Id}/cancel";
        client.DefaultRequestHeaders.Add("X-Api-Key", "wrong");
        (await client.PostAsJsonAsync(route, req)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        client.DefaultRequestHeaders.Remove("X-Api-Key");
        client.DefaultRequestHeaders.Add("X-Api-Key", fx.Key);
        var first = await client.PostAsJsonAsync(route, req);
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        var again = await client.PostAsJsonAsync(route, req);
        (await again.Content.ReadAsStringAsync()).ShouldBe(await first.Content.ReadAsStringAsync());
        (await client.PostAsJsonAsync(route, req with { Reason = "Другой запрос" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await client.PostAsJsonAsync(route, req with { EventId = Guid.NewGuid() })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Run((db, _, _) => db.Outbox.CountAsync(x => x.Type == "booking.cancelled" && x.Payload.Contains(b.Id.ToString())))).ShouldBe(1);
        (await Create(c, r)).Status.ShouldBe(BookingStatus.Confirmed);
    }
    [Fact]
    public async Task DeliveryRetriesWithIdenticalSignedBody()
    {
        var (c, _, _, r) = await Sample(9);
        await Create(c, r);
        async Task Send(HttpStatusCode code)
        {
            fx.Receiver.Code = code;
            (await Run((_, _, s) => s.GetRequiredService<Delivery>().Dispatch(default))).ShouldBeTrue();
        }
        await Send(HttpStatusCode.ServiceUnavailable);
        var payload = fx.Receiver.Body;
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(fx.Secret), Encoding.UTF8.GetBytes(payload))).ShouldBe(fx.Receiver.Signature);
        await Run((db, _, _) => db.Outbox.Where(x => x.Payload == payload).ExecuteUpdateAsync(s => s.SetProperty(x => x.Next, DateTime.UnixEpoch)));
        await Send(HttpStatusCode.OK);
        fx.Receiver.Body.ShouldBe(payload);
        var message = await Run((db, _, _) => db.Outbox.SingleAsync(x => x.Payload == payload));
        message.Sent.ShouldNotBeNull(); message.Attempts.ShouldBe(2);
    }
    [Fact]
    public async Task RegistrationRequiresValidCodeCookieAndCsrf()
    {
        using var client = fx.Browser();
        var req = new { phone = "+79001002040", code = "1234", name = "Новый Владелец", register = true };
        (await client.PostAsJsonAsync("/ui/login", req)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await PlatformFixture.Csrf(client);
        (await client.PostAsJsonAsync("/ui/login", req)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var ok = await client.PostAsJsonAsync("/ui/login", req with { code = "0000" });
        ok.StatusCode.ShouldBe(HttpStatusCode.OK);
        var cookies = string.Join(",", ok.Headers.GetValues("Set-Cookie")).ToLowerInvariant();
        cookies.ShouldContain("secure"); cookies.ShouldContain("httponly");
        (await client.GetStringAsync("/ui/halls")).ShouldBe("[]");
        (await client.GetStringAsync("/openapi/v1.json")).ShouldContain("X-Api-Key");
    }
    [Fact]
    public async Task SavedQuoteDoesNotFollowTariffChange()
    {
        var (c, _, owner, r) = await Sample(13);
        var h = await Run((db, _, _) => db.Halls.SingleAsync(x => x.CompanyId == c.Id && x.Name.StartsWith("02")));
        r = r with { HallId = h.Id, Expected = h.Pricing.Calculate(r.Date, new(r.Start, r.End)).Total };
        var original = await Create(c, r);
        await Run((_, _, s) => s.GetRequiredService<Catalog>().Policy(owner, new(h.Id, h.Version, Pricing: new PricingEdit(3100, [], []))));
        var saved = await Run((db, _, _) => db.Bookings.SingleAsync(b => b.Id == original.Id));
        var unchanged = r with { BookingId = original.Id, Version = 1, Expected = 3100 };
        var error = await Should.ThrowAsync<RuleError>(() => Run((_, svc, _) => svc.Reserve(c.Id, owner, true, unchanged)));
        error.Message.ShouldContain("не изменились");
        var after = await Run((db, _, _) => db.Bookings.SingleAsync(x => x.Id == original.Id));
        after.Price.Total.ShouldBe(r.Expected);
        after.Version.ShouldBe(1);
        after.History.Length.ShouldBe(1);
        (await Run((db, _, _) => db.Outbox.CountAsync(x => x.Payload.Contains(original.Id.ToString())))).ShouldBe(1);
        saved.Price.Total.ShouldBe(r.Expected);
        saved.Price.Items.Single().Rate.ShouldBe(r.Expected);
        var moved = await Run((_, svc, _) => svc.Reserve(c.Id, owner, true, r with { BookingId = original.Id, Version = 1, Start = 780, End = 840, Expected = 3100 }));
        moved.Price.Total.ShouldBe(3100);
        moved.History.Length.ShouldBe(2);
    }
    [Fact]
    public async Task ScheduleAndArchiveCannotInvalidateAFutureReservation()
    {
        var (c, _, owner, r) = await Sample(15);
        var h = await Run((db, _, _) => db.Halls.SingleAsync(x => x.CompanyId == c.Id && x.Name.StartsWith("03")));
        r = r with { HallId = h.Id, Expected = h.Pricing.Calculate(r.Date, new(r.Start, r.End)).Total };
        var confirmed = await Create(c, r);
        var closed = h.Schedule with { Exceptions = [new(r.Date, [])] };
        await Should.ThrowAsync<RuleError>(() => Run((_, _, s) => s.GetRequiredService<Catalog>().Policy(owner, new(h.Id, h.Version, new(Exceptions: closed.Exceptions)))));
        await Should.ThrowAsync<RuleError>(() => Run((_, _, s) => s.GetRequiredService<Catalog>().Policy(owner, new(h.Id, h.Version, Archive: true))));
        var unchanged = await Run((db, _, _) => db.Bookings.AsNoTracking().SingleAsync(b => b.Id == confirmed.Id));
        unchanged.Status.ShouldBe(BookingStatus.Confirmed);
        unchanged.Version.ShouldBe(1);
    }

    [Theory]
    [InlineData(16, true)]
    [InlineData(17, false)]
    public async Task FirstPersonalBookingConfirmsNameWithoutRewritingHistory(int day, bool loggedIn)
    {
        var (company, _, owner, r) = await Sample(day);
        r = r with { Phone = "+799912311" + day, Client = "Временное Имя" };
        var old = await Run((_, svc, _) => svc.Reserve(company.Id, owner, true, r));
        var (_, _, _, next) = await Sample(day, 840);
        next = next with { Phone = r.Phone, Client = "Анна Яковлева" };
        var current = await Run((_, svc, _) => svc.Reserve(company.Id, loggedIn ? old.UserId : null, false, next));
        current.UserId.ShouldBe(old.UserId);
        current.Client.ShouldBe(next.Client);
        (await Run((db, _, _) => db.Bookings.SingleAsync(b => b.Id == old.Id))).Client.ShouldBe(r.Client);
        var user = await Run((db, _, _) => db.Users.SingleAsync(u => u.Id == old.UserId));
        user.NeedsName.ShouldBeFalse();
        user.FullName.ShouldBe(next.Client);
    }

    [Fact]
    public async Task OldCardAndOldWebhookCannotCancelAfterMove()
    {
        var (c, _, owner, initial) = await Sample(18);
        var b = await Create(c, initial);
        var (_, _, _, target) = await Sample(18, 840);
        var moved = await Run((_, svc, _) => svc.Reserve(c.Id, owner, true, target with { BookingId = b.Id, Version = b.Version }));
        await Should.ThrowAsync<RuleError>(() => Run((_, svc, _) => svc.Cancel(c.Id, b.Id, b.UserId, false, b.Version, "")));
        using var api = fx.Browser();
        api.DefaultRequestHeaders.Add("X-Api-Key", fx.Key);
        var path = $"/api/v1/bookings/{b.Id}/cancel";
        var cmd = new ExternalRequest(Guid.NewGuid(), "Причина", b.Version);
        (await api.PostAsJsonAsync(path, cmd)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var current = await Run((db, _, _) => db.Bookings.SingleAsync(x => x.Id == b.Id));
        current.Status.ShouldBe(BookingStatus.Confirmed);
        current.Version.ShouldBe(2);
        (await api.PostAsJsonAsync(path, cmd with { Version = moved.Version })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await api.PostAsJsonAsync(path, cmd)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var payload = await Run((db, _, _) => db.Outbox.SingleAsync(x => x.Payload.Contains(b.Id.ToString()) && x.Type == "booking.cancelled"));
        payload.Payload.ShouldContain("Europe/Moscow");
    }

    [Fact]
    public async Task CalendarAndListsAreScopedAndOmitDetails()
    {
        var (c, h, _, _) = await Sample(1);
        using var owner = fx.Browser();
        await PlatformFixture.Csrf(owner);
        (await owner.PostAsJsonAsync("/ui/login", new { phone = "79990000001", code = "0000" })).EnsureSuccessStatusCode();
        var day = c.Today(DateTime.UtcNow).ToString("yyyy-MM-dd");
        var board = await owner.GetFromJsonAsync<System.Text.Json.JsonElement>($"/ui/calendar?from={day}&to={day}&hall={h.Id}");
        board.GetProperty("columns").GetArrayLength().ShouldBe(1);
        board.GetProperty("bookings").GetArrayLength().ShouldBe(1);
        var list = await owner.GetFromJsonAsync<System.Text.Json.JsonElement>("/ui/bookings?admin=true");
        list.GetProperty("items").GetArrayLength().ShouldBe(30);
        list.GetProperty("pages").GetInt32().ShouldBeGreaterThan(1);
        list.ToString().ShouldNotContain("history");
        list.GetProperty("items")[0].GetProperty("price").TryGetProperty("items", out _).ShouldBeFalse();
        var summaries = await owner.GetStringAsync("/ui/halls");
        summaries.ShouldNotContain("schedule");
        summaries.ShouldNotContain("rules");
        var other = await Run((db, _, _) => db.Bookings.FirstAsync(x => x.CompanyId != c.Id));
        (await owner.GetAsync($"/ui/bookings/{other.Id}?admin=true")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await owner.GetAsync($"/ui/bookings/{other.Id}")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await owner.GetAsync($"/ui/halls/{other.HallId}")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task SlowReceiverDoesNotBlockAnotherCompanyOrHoldTransaction()
    {
        var (c, _, _, _) = await Sample(1);
        var other = await Run((db, _, _) => db.Companies.SingleAsync(x => x.Slug == "svet"));
        var slow = Guid.NewGuid().ToString();
        var fast = Guid.NewGuid().ToString();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Run(async (db, _, _) =>
        {
            var template = await db.Integrations.SingleAsync(i => i.CompanyId == c.Id);
            db.Integrations.Add(new IntegrationSettings
            {
                CompanyId = other.Id,
                Enabled = true,
                Url = template.Url,
                ProtectedSecret = template.ProtectedSecret,
                KeyHash = Delivery.Hash(fast)
            });
            db.Outbox.AddRange(new OutboxMessage { Id = Guid.NewGuid(), CompanyId = c.Id, Next = DateTime.UnixEpoch, Payload = slow },
                new OutboxMessage
                {
                    Id = Guid.NewGuid(),
                    CompanyId = other.Id,
                    Next = DateTime.UnixEpoch.AddSeconds(1),
                    LeaseUntil = DateTime.UtcNow.AddMinutes(-1),
                    LeaseId = Guid.NewGuid(),
                    Payload = fast
                });
            return await db.SaveChangesAsync();
        });
        fx.Receiver.Code = HttpStatusCode.OK;
        fx.Receiver.BeforeReply = async body =>
        {
            if (body != slow) return;
            started.SetResult();
            await resume.Task.WaitAsync(TimeSpan.FromSeconds(10));
        };
        Task<bool> Send() => Run((_, _, s) => s.GetRequiredService<Delivery>().Dispatch(default));
        var pending = Send();
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            (await Run((db, _, _) => db.Outbox.AnyAsync(o => o.Payload == slow && o.LeaseId != null))).ShouldBeTrue();
            (await Send()).ShouldBeTrue();
            (await Run((db, _, _) => db.Outbox.AnyAsync(o => o.Payload == fast && o.Sent != null && o.LeaseId == null))).ShouldBeTrue();
        }
        finally
        {
            resume.TrySetResult();
            fx.Receiver.BeforeReply = null;
            await pending;
            await Run((db, _, _) => db.Integrations.Where(x => x.CompanyId == other.Id).ExecuteDeleteAsync());
        }
    }

    [Fact]
    public async Task HallRequiresAnExistingPhotoOfTheSameCompany()
    {
        var (c, _, owner, _) = await Sample(1);
        var other = await Run((db, _, _) => db.Companies.SingleAsync(x => x.Slug == "svet"));
        var storage = fx.App.Services.GetRequiredService<IPhotos>();
        using var bitmap = new SkiaSharp.SKBitmap(20, 20);
        using var raw = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        using var input = new MemoryStream(raw.ToArray());
        var id = await storage.Save(input, input.Length, "image/png");
        try
        {
            var edit = new HallEdit(null, 0, "Проверка фото", "", null, null, "#123456", false, id);
            Task<Hall> Save(HallEdit e) => Run((_, _, s) => s.GetRequiredService<Catalog>().Save(owner, e));
            await Run(async (db, _, _) =>
            {
                db.Photos.Add(new HallPhoto { Id = id, CompanyId = other.Id, Uploaded = DateTime.UtcNow });
                return await db.SaveChangesAsync();
            });
            await Should.ThrowAsync<RuleError>(() => Save(edit));
            await Run(async (db, _, _) =>
            {
                db.Photos.Add(new HallPhoto { Id = id, CompanyId = c.Id, Uploaded = DateTime.UtcNow });
                return await db.SaveChangesAsync();
            });
            var hall = await Save(edit);
            hall.Photo.ShouldBe($"/uploads/{id:N}.jpg");
            storage.Delete(id);
            await Should.ThrowAsync<RuleError>(() => Save(edit with { Id = hall.Id, Version = hall.Version }));
            await Run((db, _, _) => db.Halls.Where(h => h.Id == hall.Id).ExecuteDeleteAsync());
        }
        finally
        {
            storage.Delete(id);
            await Run((db, _, _) => db.Photos.Where(p => p.Id == id).ExecuteDeleteAsync());
        }
    }

    async Task<HttpClient> SignedOwner()
    {
        var owner = fx.Browser();
        await PlatformFixture.Csrf(owner);
        (await owner.PostAsJsonAsync("/ui/login", new { phone = "79990000001", code = "0000" })).EnsureSuccessStatusCode();
        await PlatformFixture.Csrf(owner);
        return owner;
    }

    [Fact]
    public async Task PartialEditsKeepUnspecifiedCollectionsAndExplicitEmptyClears()
    {
        var (c, _, _, _) = await Sample(19);
        var hall = await Run((db, _, _) => db.Halls.SingleAsync(h => h.CompanyId == c.Id && h.Name.StartsWith("13")));
        using var owner = await SignedOwner();
        async Task<Hall> Save(object body)
        {
            var response = await owner.PostAsJsonAsync("/ui/policy", body);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<Hall>())!;
        }
        var changed = await Save(new { hall.Id, hall.Version, pricing = new { baseRate = 2700 } });
        changed.Pricing.BaseRate.ShouldBe(2700);
        changed.Pricing.Rules.Length.ShouldBe(3);
        changed.Pricing.Durations.Length.ShouldBe(2);
        changed = await Save(new { hall.Id, changed.Version, schedule = new { week = hall.Schedule.Week } });
        changed.Schedule.Exceptions.Length.ShouldBe(1);
        changed.Schedule.Blocks.Length.ShouldBe(1);
        changed = await Save(new { hall.Id, changed.Version, schedule = new { blocks = Array.Empty<HallBlock>() } });
        changed.Schedule.Blocks.ShouldBeEmpty();
        changed.Schedule.Exceptions.Length.ShouldBe(1);
        changed = await Save(new { hall.Id, changed.Version, pricing = new { rules = Array.Empty<TariffRule>() } });
        changed.Pricing.Rules.ShouldBeEmpty();
        changed.Pricing.Durations.Length.ShouldBe(2);
    }

    [Fact]
    public async Task ExternalCancellationUsesObservedSlotWithoutPlatformVersion()
    {
        var (c, _, owner, r) = await Sample(20);
        var original = await Create(c, r);
        using var api = fx.Browser();
        api.DefaultRequestHeaders.Add("X-Api-Key", fx.Key);
        var path = $"/api/v1/bookings/{original.Id}/cancel";
        var (_, _, _, next) = await Sample(20, 780);
        var moved = await Run((_, svc, _) => svc.Reserve(c.Id, owner, true, next with { BookingId = original.Id, Version = 1 }));
        var request = new { eventId = Guid.NewGuid(), reason = "Отмена", expected = new { original.HallId, original.Start, original.End } };
        (await api.PostAsJsonAsync(path, new { request.eventId, request.reason })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await api.PostAsJsonAsync(path, request)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var current = new { request.eventId, request.reason, expected = new { moved.HallId, moved.Start, moved.End } };
        var first = await api.PostAsJsonAsync(path, current);
        first.EnsureSuccessStatusCode();
        var replay = await api.PostAsJsonAsync(path, current);
        (await replay.Content.ReadAsStringAsync()).ShouldBe(await first.Content.ReadAsStringAsync());
        (await api.PostAsJsonAsync(path, request)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Run((db, _, _) => db.Outbox.CountAsync(x => x.Type == "booking.cancelled" && x.Payload.Contains(original.Id.ToString())))).ShouldBe(1);
    }

    [Fact]
    public async Task UnversionedCommandsAndOriginalInboxReceiptsStillWork()
    {
        var (c, _, _, r) = await Sample(21);
        var b = await Create(c, r);
        using var api = fx.Browser();
        api.DefaultRequestHeaders.Add("X-Api-Key", fx.Key);
        var path = $"/api/v1/bookings/{b.Id}/cancel";
        var request = new { eventId = Guid.NewGuid(), reason = "Отмена" };
        var first = await api.PostAsJsonAsync(path, request);
        first.EnsureSuccessStatusCode();
        var saved = await Run((db, _, _) => db.Inbox.SingleAsync(x => x.CompanyId == c.Id && x.EventId == request.eventId));
        saved.Fingerprint.ShouldBe(JsonSerializer.Serialize(new { id = b.Id, request.reason }));
        var again = await api.PostAsJsonAsync(path, request);
        (await again.Content.ReadAsStringAsync()).ShouldBe(await first.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ConnectionTestUsesDraftWithoutPersistingIt()
    {
        using var support = fx.Support();
        var before = await Run((db, _, _) => db.Integrations.SingleAsync());
        var path = $"/ops/crm/{before.CompanyId}/test";
        var secret = Guid.NewGuid().ToString("N");
        const string url = "https://receiver.example/other";
        fx.Receiver.Code = HttpStatusCode.OK;
        async Task Check(string supplied, string actual)
        {
            (await support.PostAsJsonAsync(path, new { url, secret = supplied })).EnsureSuccessStatusCode();
            fx.Receiver.Destination!.AbsoluteUri.ShouldBe(url);
            fx.Receiver.Signature.ShouldBe(Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(actual), Encoding.UTF8.GetBytes(fx.Receiver.Body))));
        }
        await Check(secret, secret);
        await Check("", fx.Secret);
        (await support.PostAsJsonAsync(path, new { url = "https://receiver.example/not-allowed", secret })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var after = await Run((db, _, _) => db.Integrations.SingleAsync());
        after.Url.ShouldBe(before.Url);
        after.ProtectedSecret.ShouldBe(before.ProtectedSecret);
    }

    [Fact]
    public async Task LastPageIsClampedAndEmptyListReturnsPageOne()
    {
        using var owner = await SignedOwner();
        var last = await owner.GetFromJsonAsync<JsonElement>("/ui/bookings?admin=true&page=123");
        last.GetProperty("page").GetInt32().ShouldBe(last.GetProperty("pages").GetInt32());
        last.GetProperty("items").GetArrayLength().ShouldBeGreaterThan(0);
        var empty = await owner.GetFromJsonAsync<JsonElement>("/ui/bookings?admin=true&page=123&search=NobodyAtAll");
        empty.GetProperty("page").GetInt32().ShouldBe(1);
        empty.GetProperty("items").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task CodeLimitsArePerPhoneAndDoNotBlockAdministration()
    {
        var (_, _, _, r) = await Sample(22);
        using var owner = await SignedOwner();
        using var guest = fx.Browser();
        await PlatformFixture.Csrf(guest);
        for (var i = 0; i < 5; i++)
            (await guest.PostAsJsonAsync("/ui/code", new { phone = "79990001122" })).EnsureSuccessStatusCode();
        (await guest.PostAsJsonAsync("/ui/code", new { phone = "8 (999) 000-11-22" })).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await guest.PostAsJsonAsync("/ui/code", new { phone = "79990001123" })).EnsureSuccessStatusCode();
        (await owner.PostAsJsonAsync("/ui/reserve/forma?admin=true", r)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task InvalidPolicyRowsDoNotChangeStoredData()
    {
        var (company, _, _, _) = await Sample(23);
        var h = await Run((db, _, _) => db.Halls.SingleAsync(x => x.CompanyId == company.Id && x.Name.StartsWith("17")));
        using var owner = await SignedOwner();
        async Task Reject(object? schedule = null, object? pricing = null)
        {
            var res = await owner.PostAsJsonAsync("/ui/policy", new { h.Id, h.Version, schedule, pricing });
            res.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").EnumerateObject().Any().ShouldBeTrue();
        }
        await Reject(new { week = new[] { new { start = 0, end = 720 } } });
        await Reject(new { blocks = new[] { new { start = 0, end = 720 } } });
        await Reject(new { exceptions = new[] { new { date = DateOnly.FromDateTime(DateTime.UtcNow), intervals = new object?[] { null } } } });
        await Reject(pricing: new { rules = new[] { new { name = "Утро", days = new[] { 0 }, end = 720, rate = 800 } } });
        await Reject(pricing: new { rules = new object?[] { null } });
        await Reject(pricing: new { durations = new object?[] { null } });
        var badStep = await owner.PostAsJsonAsync("/ui/policy", new { h.Id, h.Version,
            pricing = new { durations = new[] { new { minutes = 75, percent = 10 } } } });
        badStep.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Run((db, _, _) => db.Halls.SingleAsync(x => x.Id == h.Id))).Version.ShouldBe(h.Version);
    }

    [Fact]
    public async Task CrmTimeIsIndependentOfHostAndEquivalentFormatsReplayTheReceipt()
    {
        var (c, h, _, r) = await Sample(23);
        var b = await Create(c, r);
        using var api = fx.Browser();
        var path = $"/api/v1/bookings/{b.Id}/cancel";
        var eventId = Guid.NewGuid();
        Task<HttpResponseMessage> Cancel(object start, object end) =>
            api.PostAsJsonAsync(path, new { eventId, reason = "Тест времени", expected = new { hallId = h.Id, start, end } });
        async Task Problem(HttpResponseMessage res, int status, string code)
        {
            ((int)res.StatusCode).ShouldBe(status);
            res.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
            var body = await res.Content.ReadFromJsonAsync<JsonElement>();
            body.GetProperty("status").GetInt32().ShouldBe(status);
            body.GetProperty("code").GetString().ShouldBe(code);
            body.GetProperty("detail").GetString().ShouldNotBeNullOrWhiteSpace();
        }
        await Problem(await Cancel(b.Start, b.End), 400, "INVALID_REQUEST");
        api.DefaultRequestHeaders.Add("X-Api-Key", fx.Key);
        await Problem(await Cancel("завтра", b.End), 400, "INVALID_EXPECTED");
        await Problem(await Cancel(b.Start.AddHours(3), b.End.AddHours(3)), 409, "BOOKING_CHANGED");
        var first = await Cancel($"{r.Date:yyyy-MM-dd}T10:00:00", $"{r.Date:yyyy-MM-dd}T11:00:00");
        first.EnsureSuccessStatusCode();
        var receipt = await first.Content.ReadAsStringAsync();
        var a = new DateTimeOffset(b.Start);
        var z = new DateTimeOffset(b.End);
        foreach (var res in new[] {
            await Cancel(b.Start, b.End),
            await Cancel(a.ToOffset(TimeSpan.FromHours(3)), z.ToOffset(TimeSpan.FromHours(3))),
            await Cancel(a.ToUnixTimeSeconds(), z.ToUnixTimeSeconds()),
            await Cancel(a.ToUnixTimeMilliseconds().ToString(), z.ToUnixTimeMilliseconds().ToString()) })
            (await res.Content.ReadAsStringAsync()).ShouldBe(receipt);
    }

    [Fact]
    public async Task OpenApiDocumentsProblemBodiesAndBothTimeRepresentations()
    {
        using var api = fx.Browser();
        var spec = await api.GetFromJsonAsync<JsonElement>("/openapi/v1.json");
        var responses = spec.GetProperty("paths").GetProperty("/api/v1/bookings/{bookingId}/cancel")
            .GetProperty("post").GetProperty("responses");
        foreach (var status in new[] { "400", "401", "409", "500" })
            responses.GetProperty(status).GetProperty("content").GetProperty("application/problem+json")
                .GetProperty("schema").GetProperty("$ref").GetString().ShouldBe("#/components/schemas/ApiProblem");
        var times = spec.GetProperty("components").GetProperty("schemas").GetProperty("ObservedRental").GetProperty("properties");
        times.GetProperty("start").GetProperty("oneOf").GetArrayLength().ShouldBe(2);
    }

    [Fact]
    public async Task FailedEventShowsRentalSnapshotAndBatchRetryIsCompanyScoped()
    {
        var (company, hall, _, r) = await Sample(24);
        var b = await Create(company, r);
        var foreign = Guid.NewGuid();
        var item = await Run(async (db, _, _) =>
        {
            var row = await db.Outbox.SingleAsync(x => x.Payload.Contains(b.Id.ToString()));
            row.Failed = true;
            row.Attempts = 6;
            var other = await db.Companies.FirstAsync(c => c.Id != company.Id);
            db.Outbox.Add(new OutboxMessage { Id = foreign, CompanyId = other.Id, Failed = true, Payload = "{}" });
            db.Logs.Add(new IntegrationLog { EventId = row.Id, CompanyId = company.Id, Text = "HTTP 503", At = DateTime.UtcNow });
            await db.SaveChangesAsync();
            return row.Id;
        });
        using var owner = await SignedOwner();
        var summary = await owner.GetFromJsonAsync<JsonElement>("/ui/integration");
        summary.EnumerateObject().Count().ShouldBe(1);
        summary.GetProperty("status").GetString().ShouldBe("attention");
        var path = $"/ops/crm/{company.Id}";
        (await owner.GetAsync(path)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await owner.PostAsJsonAsync(path + "/retry", new[] { item })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        foreach (var legacy in new[] { "/ui/integration", "/ui/integration/test", "/ui/integration/retry", $"/ui/integration/retry/{item}" })
            (await owner.PostAsJsonAsync(legacy, new[] { item })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using var support = fx.Support();
        var data = await support.GetFromJsonAsync<JsonElement>(path);
        var failed = data.GetProperty("failed").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == item);
        failed.GetProperty("attempts").GetInt32().ShouldBe(6);
        failed.GetProperty("bookingId").GetGuid().ShouldBe(b.Id);
        failed.GetProperty("hall").GetString().ShouldBe(hall.Name);
        failed.GetProperty("start").GetDateTime().ShouldBe(b.Start);
        failed.GetProperty("lastError").GetString().ShouldBe("HTTP 503");
        failed.TryGetProperty("phone", out _).ShouldBeFalse();
        var response = await support.PostAsJsonAsync(path + "/retry", new[] { item, foreign });
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("count").GetInt32().ShouldBe(1);
        (await Run((db, _, _) => db.Outbox.SingleAsync(x => x.Id == foreign))).Failed.ShouldBeTrue();
        (await Run((db, _, _) => db.Outbox.SingleAsync(x => x.Id == item))).Failed.ShouldBeFalse();
    }
    [Fact]
    public async Task DemoDatesRespectLocalHorizonAndUpgradeRepairsOnlySeededHistoryOnce()
    {
        var sample = await Run(async (db, _, _) =>
        {
            var bookings = await db.Bookings.AsNoTracking().Include(x => x.Company).Include(x => x.Hall)
                .Where(x => x.Company.Slug == "forma" || x.Company.Slug == "svet").ToListAsync();
            var generated = bookings.Where(x => x.History.Length > 0 && x.History[0].Detail == x.Hall.Name).ToList();
            generated.Count.ShouldBeGreaterThan(1000);
            foreach (var b in generated)
            {
                var advance = b.Company.Today(b.Start).DayNumber - b.Company.Today(b.Created).DayNumber;
                advance.ShouldBeInRange(0, b.Company.Horizon - 1);
                b.Created.ShouldBeLessThan(b.Start);
                b.History[0].At.ShouldBe(b.Created, TimeSpan.FromMilliseconds(1));
            }
            return generated.First(b => b.Status == BookingStatus.Cancelled && b.Start < DateTime.UtcNow);
        });

        var old = sample.Start.AddDays(-35);
        await Run(async (db, _, _) =>
        {
            var b = await db.Bookings.SingleAsync(x => x.Id == sample.Id);
            b.Created = old;
            b.History = [b.History[0] with { At = old }, b.History[1] with { At = old.AddHours(2) }];
            return await db.SaveChangesAsync();
        });
        async Task<Booking> Upgrade() => await Run(async (db, _, services) =>
        {
            await Slottergeist.Web.Demo.Seed(services, services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>());
            return await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == sample.Id);
        });
        var fixedBooking = await Upgrade();
        var c = sample.Company;
        fixedBooking.Created.ShouldBe(c.DayStartUtc(c.Today(sample.Start).AddDays(1 - c.Horizon)));
        fixedBooking.History[0].At.ShouldBe(fixedBooking.Created);
        fixedBooking.History[1].At.ShouldBeGreaterThan(fixedBooking.Created);
        fixedBooking.History[1].At.ShouldBeLessThan(fixedBooking.Start);
        fixedBooking.Start.ShouldBe(sample.Start);
        fixedBooking.Price.Total.ShouldBe(sample.Price.Total);
        fixedBooking.Status.ShouldBe(sample.Status);
        (await Upgrade()).History.ShouldBe(fixedBooking.History);
    }

    [Fact]
    public async Task NearestDateSkipsBookedDaysAndNeverInventsAvailability()
    {
        var (company, _, _, _) = await Sample(1);
        var today = company.Today(DateTime.UtcNow);
        var hall = new Hall
        {
            CompanyId = company.Id, Name = "Проверка занятых дат",
            Pricing = new() { BaseRate = 500 },
            Schedule = new() { Week = Enumerable.Range(0, 7).Select(day => new WorkingInterval(day, 660, 720)).ToArray() }
        };
        var user = await Run((db, _, _) => db.Users.FirstAsync());
        Booking Occupied(int offset)
        {
            var date = today.AddDays(offset);
            return new Booking
            {
                CompanyId = company.Id, HallId = hall.Id, UserId = user.Id, Created = DateTime.UtcNow,
                Start = company.Utc(date, 660), End = company.Utc(date, 720),
                Price = hall.Pricing.Calculate(date, new(660, 720))
            };
        }
        await Run((db, _, _) =>
        {
            db.Add(hall);
            db.Bookings.AddRange(Enumerable.Range(0, company.Horizon - 1).Select(Occupied));
            return db.SaveChangesAsync();
        });
        using var visitor = fx.Browser();
        var url = $"/ui/public/forma?hallId={hall.Id}";
        var day = await visitor.GetFromJsonAsync<JsonElement>(url);
        day.GetProperty("date").GetString().ShouldBe(today.AddDays(company.Horizon - 1).ToString("yyyy-MM-dd"));
        await Run((db, _, _) =>
        {
            db.Add(Occupied(company.Horizon - 1));
            return db.SaveChangesAsync();
        });
        var none = await visitor.GetFromJsonAsync<JsonElement>(url);
        none.GetProperty("halls")[0].GetProperty("times").GetArrayLength().ShouldBe(0);
    }
}
