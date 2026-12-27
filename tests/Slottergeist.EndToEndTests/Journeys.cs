using Microsoft.Playwright;
using System.Text.Json;
namespace Slottergeist.EndToEndTests;

public class Journeys(BrowserFixture fixture) : IClassFixture<BrowserFixture>
{
    static string Future(int days) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow")).AddDays(days).ToString("yyyy-MM-dd");
    async Task<IPage> Page(string path = "/", int width = 1366)
    {
        var p = await fixture.Browser.NewPageAsync(new() { BaseURL = fixture.Url, IgnoreHTTPSErrors = true, ViewportSize = new() { Width = width, Height = 900 } });
        p.SetDefaultTimeout(7500);
        p.PageError += (_, e) => Console.WriteLine(e);
        p.Response += (_, r) => { if (r.Status >= 400) Console.WriteLine($"{r.Status} {r.Url}"); };
        p.Dialog += async (_, d) => await d.AcceptAsync();
        await p.GotoAsync(path);
        return p;
    }
    static async Task Login(IPage p, string phone = "79990000001")
    {
        await p.ClickAsync("[data-login]");
        await p.FillAsync("[name=phone]", phone);
        await p.FillAsync("[name=code]", "0000");
        await p.ClickAsync("dialog [type=submit]");
        await p.WaitForSelectorAsync(".board");
    }
    [Fact]
    public async Task RegisterPublishConfigureSecondHallAndTariff()
    {
        var p = await Page();
        await p.ClickAsync("[data-register]");
        await p.FillAsync("[name=client]", "Тест Бизнес");
        await p.FillAsync("[name=phone]", "79991111112");
        await p.FillAsync("[name=code]", "0000");
        await p.ClickAsync("dialog [type=submit]");
        await p.WaitForSelectorAsync("[name=slug]");
        await p.FillAsync("[name=slug]", "test-live");
        (await p.InnerTextAsync("#publicUrl")).ShouldEndWith("/b/test-live");
        await p.FillAsync("[name=slug]", "test-biznes");
        await p.ClickAsync("[type=submit]");
        await p.WaitForSelectorAsync("[name=capacity]");
        (await p.Locator("main [required]").CountAsync()).ShouldBe(2);
        await p.FillAsync("[name=name]", "Танцевальный");
        await p.ClickAsync("[data-color='#3658b5']");
        await p.ReloadAsync();
        await p.WaitForSelectorAsync("[data-color='#3658b5'][aria-pressed=true]");
        (await p.InputValueAsync("[name=color]")).ShouldBe("#3658b5");
        await p.ClickAsync("[type=submit]");
        await p.WaitForSelectorAsync("#week");
        (await p.Locator("#week input[type=time]").CountAsync()).ShouldBe(2);
        await p.FillAsync("#week [name=end]", "00:00");
        await p.ClickAsync("[type=submit]");
        await p.FillAsync("[name=baseRate]", "1300");
        await p.ClickAsync("[data-add=rate]");
        (await p.Locator("#rates input[type=time]").CountAsync()).ShouldBe(2);
        (await p.Locator(".pricing-form > section").CountAsync()).ShouldBe(3);
        await p.ClickAsync("#rates .days span");
        await p.FillAsync("#rates [name=name]", "Понедельник");
        await p.FillAsync("#rates [name=rate]", "1600");
        await p.GetByText("Назад", new() { Exact = true }).ClickAsync();
        await p.WaitForSelectorAsync("#week");
        (await p.InputValueAsync("#week [name=end]")).ShouldBe("00:00");
        await p.ClickAsync("main [type=submit]");
        await p.WaitForSelectorAsync("#rates [name=rate]");
        (await p.InputValueAsync("[name=baseRate]")).ShouldBe("1300");
        (await p.InputValueAsync("#rates [name=rate]")).ShouldBe("1600");
        (await p.IsCheckedAsync("#rates .days input[value='0']")).ShouldBeTrue();
        await p.ClickAsync("[type=submit]");
        await p.GetByText("Зал готов к бронированию").WaitForAsync();
        await p.GetByText("Добавить ещё один зал").ClickAsync();
        await p.ClickAsync("[data-edit]");
        (await p.InputValueAsync("dialog [name=color]")).ShouldBe("#3658b5");
        await p.ClickAsync("dialog [data-close]");
        await p.ClickAsync("#new");
        await p.FillAsync("[name=name]", "Большой");
        await p.ClickAsync("dialog [type=submit]");
        await p.WaitForSelectorAsync("#week");
        await p.GotoAsync("/admin/halls"); await p.WaitForSelectorAsync(".tile");
        (await p.Locator(".tile").CountAsync()).ShouldBe(2);
        await p.Locator(".tile").Filter(new() { HasText = "Большой" }).Locator("[data-copyhall]").ClickAsync();
        await p.ClickAsync("dialog [type=submit]");
        await p.Locator(".tile").Filter(new() { HasText = "Большой" }).Locator(".badgeX:not(.quiet)").WaitForAsync();
        await p.GotoAsync("/b/test-biznes");
        await p.WaitForSelectorAsync(".tile");
        (await p.Locator(".tile").CountAsync()).ShouldBe(2);
        await p.CloseAsync();
    }

    [Fact]
    public async Task CalendarShowsSavedHallColorAndBookingCountWithoutTimeZone()
    {
        var p = await Page("/", 390);
        await Login(p);
        await p.GotoAsync("/admin/halls");
        await p.Locator("[data-edit]").First.ClickAsync();
        var palette = p.Locator("dialog .swatches");
        (await palette.Locator("button").CountAsync()).ShouldBe(12);
        await palette.Locator("[data-color='#c33767']").ClickAsync();
        (await p.InputValueAsync("dialog [name=color]")).ShouldBe("#c33767");
        (await palette.Locator("[aria-pressed=true]").CountAsync()).ShouldBe(1);
        await p.ClickAsync("dialog [type=submit]");
        await p.WaitForSelectorAsync("dialog", new() { State = WaitForSelectorState.Hidden });
        await p.GotoAsync("/admin/calendar");
        await p.WaitForSelectorAsync(".board");
        (await p.Locator(".coltitle .dot").First.EvaluateAsync<string>("el => el.style.getPropertyValue('--tint')")).ShouldBe("#c33767");
        (await p.InnerTextAsync("#count")).ShouldNotContain("МСК");
        await p.RunAndWaitForResponseAsync(
            () => p.SelectOptionAsync("[name=hall]", new SelectOptionValue { Index = 1 }),
            r => r.Url.Contains("/ui/calendar?") && !r.Url.EndsWith("hall="));
        await p.WaitForSelectorAsync(".board");
        (await p.InnerTextAsync("#count")).ShouldBe("1 бронирование");
        await p.GotoAsync("/admin/halls");
        await p.Locator("[data-edit]").First.ClickAsync();
        await p.WaitForSelectorAsync("dialog [data-color='#c33767'][aria-pressed=true]");
        await p.Locator("dialog [name=color]").EvaluateAsync("el => { el.value = '#123456'; el.dispatchEvent(new Event('input', { bubbles:true })); }");
        (await palette.Locator("[aria-pressed=true]").CountAsync()).ShouldBe(0);
        (await p.InnerTextAsync(".custom-color span")).ShouldBe("#123456");
        await p.ClickAsync("dialog [type=submit]");
        await p.WaitForSelectorAsync("dialog", new() { State = WaitForSelectorState.Hidden });
        await p.Locator("[data-edit]").First.ClickAsync();
        (await p.InputValueAsync("dialog [name=color]")).ShouldBe("#123456");
        await p.CloseAsync();
    }

    [Fact]
    public async Task MobileClientBookingAndCancellation()
    {
        var p = await Page("/b/forma?date=" + Future(11), 390);
        await p.WaitForSelectorAsync(".tile");
        (await p.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth")).ShouldBeTrue();
        await p.Locator("[data-start]").First.ClickAsync();
        await p.FillAsync("[name=phone]", "79991111113");
        await p.FillAsync("[name=code]", "0000");
        await p.FillAsync("[name=client]", "Клиент Мобильный");
        await p.ClickAsync("dialog [type=submit]");
        await p.GetByText("Мои бронирования").ClickAsync();
        await p.ClickAsync("[data-booking]");
        await p.ClickAsync("#cancel");
        await p.ClickAsync("#keep");
        await p.ClickAsync("#cancel");
        await p.ClickAsync("#confirmCancel");
        await p.Locator("[data-group='3']").Filter(new() { HasText = "1" }).ClickAsync();
        await p.WaitForSelectorAsync(".cancelled");
        await p.CloseAsync();
    }
    [Fact]
    public async Task CalendarCreateMoveAndCancelFromCrm()
    {
        var p = await Page();
        await Login(p);
        (await p.Locator(".coltitle:not(.corner)").CountAsync()).ShouldBe(30);
        await p.GetByText("Неделя", new() { Exact = true }).ClickAsync();
        await p.WaitForSelectorAsync(".board");
        (await p.Locator(".coltitle:not(.corner)").CountAsync()).ShouldBe(7);
        await p.GotoAsync("/admin/calendar?date=" + Future(12));
        await p.ClickAsync("button[data-time='630'][data-col='0']");
        await p.FillAsync("[name=phone]", "79991111114");
        await p.FillAsync("[name=client]", "Клиент Перенос");
        await p.ClickAsync("dialog [type=submit]");
        await p.GetByText("Клиент Перенос").First.ClickAsync();
        await p.ClickAsync("#move");
        await p.WaitForSelectorAsync("dialog .price");
        (await p.IsDisabledAsync("dialog [type=submit]")).ShouldBeTrue();
        await p.SelectOptionAsync("dialog [name=start]", "900");
        await p.WaitForSelectorAsync("dialog .price");
        await p.ClickAsync("dialog [type=submit]");
        await p.GetByText("15:00–16:00", new() { Exact = false }).First.WaitForAsync();
        var crm = await Page(fixture.Crm);
        await crm.Locator("article").Filter(new() { HasText = "Клиент Перенос" }).Filter(new() { HasText = "15:00:00" }).First.WaitForAsync();
        var card = crm.Locator("article").Filter(new() { HasText = "Клиент Перенос" });
        async Task<(Guid EventId, Guid BookingId, int Version)> CancelAndRead()
        {
            var response = await crm.RunAndWaitForResponseAsync(
                () => card.Locator("button").ClickAsync(),
                r => r.Request.Method == "POST" && new Uri(r.Url).AbsolutePath.StartsWith("/cancel/"));
            response.Status.ShouldBe(200);
            var body = JsonSerializer.Deserialize<JsonElement>(await response.TextAsync());
            body.GetProperty("code").GetInt32().ShouldBe(200);
            var receipt = JsonSerializer.Deserialize<JsonElement>(body.GetProperty("result").GetString()!);
            receipt.GetProperty("status").GetString().ShouldBe("Cancelled");
            var id = receipt.GetProperty("bookingId").GetGuid();
            response.Url.ShouldContain($"/cancel/{id}?observedEvent=");
            response.Url.ShouldNotContain("version=");
            return (body.GetProperty("eventId").GetGuid(), id, receipt.GetProperty("version").GetInt32());
        }
        var first = await CancelAndRead();
        first.Version.ShouldBe(3);
        await card.GetByText("Повторить отмену").WaitForAsync();
        (await CancelAndRead()).ShouldBe(first);
        var state = await crm.APIRequest.GetAsync(fixture.Crm.TrimEnd('/') + "/state");
        var events = JsonSerializer.Deserialize<JsonElement>(await state.TextAsync()).GetProperty("events");
        events.EnumerateArray().Count(e => e.GetProperty("bookingId").GetGuid() == first.BookingId &&
            e.GetProperty("type").GetString() == "booking.cancelled").ShouldBe(1);
        await p.ReloadAsync(); await p.WaitForSelectorAsync(".board");
        (await p.Locator(".event").Filter(new() { HasText = "Клиент Перенос" }).CountAsync()).ShouldBe(0);
        await p.CloseAsync(); await crm.CloseAsync();
    }

    [Fact]
    public async Task MissingHallRequiresExplicitSelection()
    {
        var p = await Page();
        await Login(p);
        foreach (var section in new[] { "pricing", "schedule" })
        {
            await p.GotoAsync($"/admin/{section}?id={Guid.NewGuid()}");
            await p.GetByText("Зал недоступен. Выберите другой зал.").WaitForAsync();
            (await p.InputValueAsync("[name=hall]")).ShouldBe("");
            (await p.Locator("main form").CountAsync()).ShouldBe(0);
            await p.SelectOptionAsync("[name=hall]", new SelectOptionValue { Index = 1 });
            await p.WaitForSelectorAsync(section == "pricing" ? "#rates" : "#week");
        }
        await p.CloseAsync();
    }

    [Fact]
    public async Task StaleTimeRequiresReselectionAndGuestCanBookAgain()
    {
        var path = "/b/forma?date=" + Future(20);
        var p = await Page(path);
        var other = await Page(path);
        foreach (var browser in new[] { p, other })
        {
            await browser.Locator("[data-start]").First.ClickAsync();
            await browser.FillAsync("[name=phone]", browser == p ? "79991111990" : "79991111991");
            await browser.FillAsync("[name=code]", "0000");
            await browser.FillAsync("[name=client]", "Тест Записи");
            await browser.WaitForSelectorAsync("dialog .price");
        }
        var selectedHall = await p.InputValueAsync("dialog [name=hallId]");
        await other.ClickAsync("dialog [type=submit]");
        await other.GetByText("Мои бронирования").WaitForAsync();
        await other.CloseAsync();
        await p.ClickAsync("dialog [type=submit]");
        await p.GetByText("Прежнее время недоступно.", new() { Exact = false }).WaitForAsync();
        (await p.InputValueAsync("dialog [name=start]")).ShouldBe("");
        (await p.InputValueAsync("dialog [name=phone]")).ShouldBe("79991111990");
        (await p.Locator($"[data-hall='{selectedHall}'][data-start='0']").CountAsync()).ShouldBe(0);
        (await p.IsDisabledAsync("dialog [type=submit]")).ShouldBeTrue();
        await p.SelectOptionAsync("dialog [name=start]", "120");
        await p.SelectOptionAsync("dialog [name=duration]", "180");
        await p.SelectOptionAsync("dialog [name=start]", "1380");
        (await p.InputValueAsync("dialog [name=duration]")).ShouldBe("");
        (await p.IsDisabledAsync("dialog [type=submit]")).ShouldBeTrue();
        await p.SelectOptionAsync("dialog [name=duration]", "60");
        await p.ClickAsync("dialog [type=submit]");
        await p.GetByText("Мои бронирования").WaitForAsync();
        await p.ClickAsync("dialog [data-close]");
        var prior = p.Locator("[data-start]").First;
        var chosen = $"[data-hall='{await prior.GetAttributeAsync("data-hall")}'][data-start='{await prior.GetAttributeAsync("data-start")}']";
        await prior.ClickAsync();
        await p.WaitForSelectorAsync("dialog .price");
        (await p.Locator("dialog [name=code]").CountAsync()).ShouldBe(0);
        await p.ClickAsync("dialog [type=submit]");
        await p.Locator(chosen).WaitForAsync(new() { State = WaitForSelectorState.Detached });
        await p.WaitForSelectorAsync(".tile [data-start]");
        await p.GetByText("Мои бронирования").ClickAsync();
        await p.WaitForSelectorAsync("[data-booking]");
        (await p.Locator("[data-booking]").CountAsync()).ShouldBe(2);
        await p.CloseAsync();
    }

    [Fact]
    public async Task ClientConfirmsNameAfterAdminBookingAndReviewsMovedBooking()
    {
        var admin = await Page();
        await Login(admin);
        await admin.GotoAsync("/admin/calendar?date=" + Future(22));
        await admin.ClickAsync("button[data-time='630'][data-col='0']");
        await admin.FillAsync("[name=phone]", "79991111998");
        await admin.FillAsync("[name=client]", "Запись Администратора");
        await admin.ClickAsync("dialog [type=submit]");
        await admin.Locator(".event").Filter(new() { HasText = "Запись Администратора" }).WaitForAsync();
        var client = await Page();
        await client.ClickAsync("[data-login]");
        await client.FillAsync("[name=phone]", "79991111998");
        await client.FillAsync("[name=code]", "0000");
        await client.ClickAsync("dialog [type=submit]");
        await client.ClickAsync("[data-booking]");
        await client.WaitForSelectorAsync("#cancel");

        await admin.Locator(".event").Filter(new() { HasText = "Запись Администратора" }).ClickAsync();
        await admin.ClickAsync("#move");
        await admin.WaitForSelectorAsync("dialog .price");
        await admin.SelectOptionAsync("dialog [name=start]", "960");
        await admin.ClickAsync("dialog [type=submit]");
        await admin.Locator(".event.highlight").Filter(new() { HasText = "16:00–17:00" }).WaitForAsync();
        await client.ClickAsync("#cancel");
        await client.ClickAsync("#confirmCancel");
        await client.GetByText("Бронирование изменилось.", new() { Exact = false }).WaitForAsync();
        (await client.InnerTextAsync("dialog")).ShouldContain("16:00–17:00");
        await client.GotoAsync("/b/svet?date=" + Future(23));
        await client.Locator("[data-start]").First.ClickAsync();
        (await client.InputValueAsync("dialog [name=client]")).ShouldBe("");
        await client.FillAsync("dialog [name=client]", "Екатерина Волкова");
        await client.ClickAsync("dialog [type=submit]");
        await client.GetByText("Мои бронирования").ClickAsync();
        await client.ClickAsync("#client-profile");
        await client.GetByText("Екатерина Волкова", new() { Exact = false }).WaitForAsync();
        (await client.Locator("[data-booking]").CountAsync()).ShouldBe(2);
        await admin.ReloadAsync();
        await admin.Locator(".event").Filter(new() { HasText = "Запись Администратора" }).WaitForAsync();
        await admin.CloseAsync();
        await client.CloseAsync();
    }

    [Fact]
    public async Task ExpiredLinkOffersNearestFreeDayAndDatePicker()
    {
        var p = await Page("/b/forma?date=2000-01-01", 390);
        await p.WaitForSelectorAsync(".tile");
        var first = await p.InputValueAsync("[name=date]");
        new[] { Future(0), Future(1) }.ShouldContain(first);
        p.Url.ShouldEndWith("?date=" + first);
        (await p.Locator("[data-start]").CountAsync()).ShouldBeGreaterThan(0);
        var date = Future(6);
        var changed = await p.RunAndWaitForResponseAsync(
            () => p.FillAsync("[name=date]", date),
            r => r.Url.EndsWith("/ui/public/forma?date=" + date));
        changed.Status.ShouldBe(200);
        await p.WaitForSelectorAsync(".tile");
        (await p.InputValueAsync("[name=date]")).ShouldBe(date);
        p.Url.ShouldEndWith("?date=" + date);
        await p.CloseAsync();
    }

    [Fact]
    public async Task CalendarRefreshKeepsScrollAndShowsShortGaps()
    {
        var admin = await Page();
        await Login(admin);
        await admin.Clock.InstallAsync();
        var date = Future(25);
        await admin.GotoAsync("/admin/calendar?date=" + date);
        await admin.WaitForSelectorAsync(".board");
        (await admin.GetAttributeAsync("[data-col='0'][data-time='1410'].short", "title"))!.ShouldContain("1 час");
        await admin.EvaluateAsync("document.querySelector('.cal').scrollTo(270, 450)");
        var guest = await Page("/b/forma?date=" + date);
        await guest.Locator("[data-start]").First.ClickAsync();
        await guest.FillAsync("[name=phone]", "79991110032");
        await guest.FillAsync("[name=code]", "0000");
        await guest.FillAsync("[name=client]", "Клиент Обновление");
        await guest.ClickAsync("dialog [type=submit]");
        await guest.GetByText("Мои бронирования").WaitForAsync();
        await admin.Clock.FastForwardAsync(21000);
        await admin.Locator(".event").Filter(new() { HasText = "Клиент Обновление" }).WaitForAsync();
        (await admin.EvaluateAsync<int>("document.querySelector('.cal').scrollLeft")).ShouldBe(270);
        (await admin.EvaluateAsync<int>("document.querySelector('.cal').scrollTop")).ShouldBe(450);
        (await admin.InputValueAsync("#day")).ShouldBe(date);
        await guest.CloseAsync();
        await admin.CloseAsync();
    }

    [Fact]
    public async Task LateBookingInLastLongNamedHallIsInView()
    {
        var admin = await Page("/", 390);
        await Login(admin);
        await admin.GotoAsync("/admin/halls");
        var last = admin.Locator("[data-edit]").Last;
        await last.ClickAsync();
        var original = await admin.InputValueAsync("dialog [name=name]");
        await admin.FillAsync("dialog [name=name]", original + " · Студия современной хореографии и классического балета");
        await admin.ClickAsync("dialog [type=submit]");
        await admin.GetByText(original + " · Студия", new() { Exact = false }).WaitForAsync();
        await admin.GotoAsync("/admin/calendar?date=" + Future(27));
        await admin.ClickAsync("button[data-time='1260'][data-col='29']");
        await admin.FillAsync("dialog [name=phone]", "79991113382");
        await admin.FillAsync("dialog [name=client]", "Вечерняя Запись");
        await admin.ClickAsync("dialog [type=submit]");
        var card = admin.Locator(".event.highlight").Filter(new() { HasText = "Вечерняя Запись" });
        await card.WaitForAsync();
        (await card.EvaluateAsync<bool>("""
            el => {
              const visible = el.closest('.cal').getBoundingClientRect();
              const sticky = document.querySelector('.corner').getBoundingClientRect();
              const card = el.getBoundingClientRect();
              return card.left >= sticky.right && card.top >= sticky.bottom &&
                card.right <= visible.right && card.bottom <= visible.bottom;
            }
            """)).ShouldBeTrue();
        await card.ClickAsync();
        await admin.WaitForSelectorAsync("dialog[open] #cancel");
        (await admin.InnerTextAsync("dialog")).ShouldContain(Future(27)[..4]);
        await admin.CloseAsync();
    }

    [Fact]
    public async Task WizardPhotoCanBeReplacedRemovedOrSkippedAfterExpiry()
    {
        var p = await Page();
        await p.ClickAsync("[data-register]");
        await p.FillAsync("[name=client]", "Проверка Фотографии");
        await p.FillAsync("[name=phone]", "79991118860");
        await p.FillAsync("[name=code]", "0000");
        await p.ClickAsync("dialog [type=submit]");
        await p.WaitForSelectorAsync("[name=slug]");
        (await p.Locator("[name=zone]").CountAsync()).ShouldBe(0);
        await p.ClickAsync("main [type=submit]");
        await p.WaitForSelectorAsync("[name=file]");
        await p.FillAsync("main [name=name]", "Зал с фото");
        var photoId = Guid.NewGuid();
        // Simulate a temporary upload, a failed replacement and expiry before save.
        await p.RouteAsync("**/ui/photo", route => route.FulfillAsync(
            new() { Status = 200, Json = new { photoId } }));
        await p.RouteAsync("**/uploads/*.jpg", route => route.FulfillAsync(new()
        {
            ContentType = "image/svg+xml", Body = "<svg xmlns='http://www.w3.org/2000/svg' width='3' height='3'/>"
        }));
        Task Upload() => p.SetInputFilesAsync("[name=file]", new FilePayload { Name = "зал.png", MimeType = "image/png", Buffer = [1, 2, 3] });
        await Upload();
        var remove = p.GetByText("Удалить фотографию");
        await remove.WaitForAsync();
        await p.ReloadAsync();
        await remove.WaitForAsync();
        await p.RouteAsync("**/ui/photo", route => route.FulfillAsync(new() { Status = 409, Json = new { error = "Файл повреждён." } }));
        await Upload();
        await p.GetByText("Осталась предыдущая фотография.", new() { Exact = false }).WaitForAsync();
        await remove.ClickAsync();
        (await p.IsVisibleAsync("main img.photo")).ShouldBeFalse();
        await p.UnrouteAsync("**/ui/photo");
        await p.RouteAsync("**/ui/photo", route => route.FulfillAsync(new() { Status = 200, Json = new { photoId } }));
        await Upload();
        await remove.WaitForAsync();
        await p.ClickAsync("main [type=submit]");
        await p.GetByText("Фото недоступно.", new() { Exact = false }).WaitForAsync();
        (await remove.IsVisibleAsync()).ShouldBeFalse();
        await p.ClickAsync("main [type=submit]");
        await p.WaitForSelectorAsync("#week");
        await p.CloseAsync();
    }

    [Fact]
    public async Task OwnerSeesOnlySyncStateAndCrmRecoversAutomatically()
    {
        var admin = await Page();
        await Login(admin);
        await admin.GotoAsync("/admin/integration");
        await admin.WaitForSelectorAsync("[data-sync]");
        (await admin.Locator("main input, main button, main form").CountAsync()).ShouldBe(0);
        var support = await Page("/support/crm");
        await support.FillAsync("[name=token]", fixture.SupportKey);
        await support.ClickAsync("main [type=submit]");
        await support.SelectOptionAsync("[name=company]", new SelectOptionValue { Label = "Вейланд-Ютани · /b/forma" });
        await support.WaitForSelectorAsync("#test");
        var crm = await Page(fixture.Crm);
        var guest = await Page("/b/forma?date=" + Future(26));
        async Task SetMode(string mode)
        {
            var res = await crm.APIRequest.PostAsync($"{fixture.Crm}/mode/{mode}",
                new() { Headers = new Dictionary<string, string> { ["X-Demo"] = "1" } });
            res.Ok.ShouldBeTrue();
        }
        try
        {
            await SetMode("error");
            await guest.Locator("[data-start]").First.ClickAsync();
            await guest.FillAsync("[name=phone]", "79991013366");
            await guest.FillAsync("[name=client]", "Тест Восстановления");
            await guest.FillAsync("[name=code]", "0000");
            await guest.ClickAsync("dialog [type=submit]");
            await guest.GetByText("Мои бронирования").WaitForAsync();
            await admin.ReloadAsync();
            await admin.WaitForSelectorAsync("[data-sync=delayed]");
            await support.ClickAsync("#reload");
            await support.WaitForSelectorAsync("#test");
            // Wait for a real failed webhook, not just an outstanding first attempt.
            for (int i = 0; i < 12 && await support.Locator(".delivery").CountAsync() == 0; i++)
            {
                await Task.Delay(300);
                await support.ClickAsync("#reload");
                await support.WaitForSelectorAsync("#test");
            }
            (await support.InnerTextAsync("#connection")).ShouldContain("HTTP 503");
        }
        finally { await SetMode("normal"); }
        await crm.Locator("article").Filter(new() { HasText = "Тест Восстановления" }).WaitForAsync(new() { Timeout = 20000 });
        await admin.WaitForSelectorAsync("[data-sync=healthy]", new() { Timeout = 20000 });
        await guest.CloseAsync();
        await admin.CloseAsync();
        await support.CloseAsync();
        await crm.CloseAsync();
    }
    [Fact]
    public async Task PricingShowsSelectedHallAndProtectsUnsavedChangesOnMobile()
    {
        var p = await Page("/", 375);
        await Login(p, "79990000002");
        await p.GotoAsync("/admin/pricing");
        await p.WaitForSelectorAsync(".pricing-hall h2:has-text('Рассвет')");
        var original = await p.InputValueAsync("[name=baseRate]");
        await p.ClickAsync("[data-switch-hall]");
        (await p.Locator(".pricing-halls [aria-current]").InnerTextAsync()).ShouldContain("Рассвет");
        await p.FillAsync("dialog input[type=search]", "Нет такого зала");
        await p.WaitForSelectorAsync(".pricing-halls [role=status]");
        await p.FillAsync("dialog input[type=search]", "сиЯнИе");
        (await p.Locator(".pricing-halls [data-hall]:visible").CountAsync()).ShouldBe(1);
        await p.ClickAsync(".pricing-halls [data-hall]:visible");
        await p.WaitForSelectorAsync(".pricing-hall h2:has-text('Сияние')");
        (await p.InnerTextAsync(".form-actions")).ShouldContain("Сияние");
        await p.FillAsync("[name=baseRate]", "1777");
        await p.ClickAsync("[data-switch-hall]");
        await p.ClickAsync(".pricing-halls button:has-text('Рассвет')");
        await p.ClickAsync(".pricing-confirm button:has-text('Остаться')");
        (await p.InputValueAsync("[name=baseRate]")).ShouldBe("1777");
        await p.ClickAsync(".pricing-form [type=submit]");
        await p.WaitForSelectorAsync("#toast:has-text('Настройки сохранены')");
        (await p.InputValueAsync("[name=baseRate]")).ShouldBe("1777");
        await p.ClickAsync("[data-switch-hall]");
        await p.ClickAsync(".pricing-halls button:has-text('Рассвет')");
        await p.WaitForSelectorAsync(".pricing-hall h2:has-text('Рассвет')");
        (await p.InputValueAsync("[name=baseRate]")).ShouldBe(original);
        await p.CloseAsync();
    }
    [Fact]
    public async Task WeekSurvivesHallChangeCreationAndMove()
    {
        var p = await Page();
        await Login(p);
        await p.GotoAsync("/admin/calendar?date=" + Future(12));
        await p.ClickAsync(".seg a:text-is('Неделя')");
        await p.WaitForSelectorAsync(".seg a.on:text-is('Неделя')");
        await p.WaitForSelectorAsync(".board");
        var id = await p.Locator("select[name=hall] option").Nth(1).GetAttributeAsync("value");
        await p.RunAndWaitForResponseAsync(
            () => p.SelectOptionAsync("[name=hall]", id!),
            r => r.Url.Contains("/ui/calendar?") && r.Url.Contains(id!));
        async Task CheckWeek()
        {
            await p.WaitForSelectorAsync(".board");
            p.Url.ShouldContain("view=week");
            (await p.InputValueAsync("[name=hall]")).ShouldBe(id);
            (await p.Locator(".coltitle:not(.corner)").CountAsync()).ShouldBe(7);
        }
        await CheckWeek();
        await p.ClickAsync("button[data-time='630'][data-col='1']");
        await p.FillAsync("[name=phone]", "79991117001");
        await p.FillAsync("[name=client]", "Проверка Недели");
        await p.ClickAsync("dialog [type=submit]");
        await p.ClickAsync(".event.highlight");
        await CheckWeek();
        await p.ClickAsync("#move");
        await p.WaitForSelectorAsync("dialog .price");
        await p.SelectOptionAsync("dialog [name=start]", "720");
        await p.ClickAsync("dialog [type=submit]");
        await p.Locator(".event.highlight").Filter(new() { HasText = "12:00–13:00" }).WaitForAsync();
        await CheckWeek();
        await p.CloseAsync();
    }

    [Fact]
    public async Task NextFreeDayListNavigationAndWebConnectionToDemoCrm()
    {
        var p = await Page();
        await p.ClickAsync("[data-register]");
        await p.FillAsync("[name=client]", "Проверка Списка");
        await p.FillAsync("[name=phone]", "79991117002");
        await p.FillAsync("[name=code]", "0000");
        await p.ClickAsync("dialog [type=submit]");
        await p.FillAsync("main [name=slug]", "list-journey");
        await p.ClickAsync("main [type=submit]");
        await p.WaitForSelectorAsync("[name=capacity]");
        await p.FillAsync("main [name=name]", "Спектакль");
        await p.ClickAsync("main [type=submit]");
        await p.WaitForSelectorAsync("#week");
        await p.Locator("#week .days span").Nth(5).ClickAsync();
        await p.Locator("#week .days span").Nth(6).ClickAsync();
        await p.FillAsync("#week [name=start]", "11:00");
        for (var i = 0; i < 3; i++)
        {
            await p.ClickAsync("[data-add=date]");
            await p.Locator("#exceptions [name=date]").Last.FillAsync(Future(i));
        }
        await p.ClickAsync("main [type=submit]");
        await p.FillAsync("[name=baseRate]", "1250");
        await p.ClickAsync("main [type=submit]");
        await p.GetByText("Зал готов к бронированию").WaitForAsync();
        await p.GotoAsync("/b/list-journey");
        await p.WaitForSelectorAsync(".tile");
        (await p.InputValueAsync("[name=date]")).ShouldBe(Future(3));
        (await p.Locator("[data-start]").CountAsync()).ShouldBe(13);
        (await p.Locator("[data-start]").Last.InnerTextAsync()).ShouldBe("17:00");
        await p.FillAsync("[name=date]", Future(1));
        await p.WaitForSelectorAsync("[data-empty-hall]");
        (await p.InputValueAsync("[name=date]")).ShouldBe(Future(1));

        await p.GotoAsync("/admin/integration");
        await p.ClickAsync("#connectDemo");
        await p.ClickAsync("dialog [type=submit]");
        await p.WaitForSelectorAsync("[data-sync=healthy]");
        await p.GotoAsync("/admin/list?search=79991117003");
        await p.ClickAsync("#newBooking");
        await p.WaitForSelectorAsync("dialog .price");
        (await p.InputValueAsync("dialog [name=date]")).ShouldBe(Future(3));
        await p.FillAsync("[name=phone]", "79991117003");
        await p.FillAsync("[name=client]", "Проверка Подключения");
        await p.ClickAsync("dialog [type=submit]");
        await p.ClickAsync("[data-booking]");
        p.Url.ShouldContain("/admin/list?search=79991117003");
        await p.ClickAsync("#move");
        await p.WaitForSelectorAsync("dialog .price");
        await p.SelectOptionAsync("dialog [name=start]", "780");
        await p.ClickAsync("dialog [type=submit]");
        await p.Locator("[data-booking]").Filter(new() { HasText = "13:00–14:00" }).WaitForAsync();
        p.Url.ShouldContain("/admin/list?search=79991117003");

        var crm = await Page(fixture.Crm);
        var card = crm.Locator("article").Filter(new() { HasText = "Проверка Подключения" });
        await card.Filter(new() { HasText = "13:00:00" }).WaitForAsync();
        (await card.InnerTextAsync()).ShouldContain("Проверка Списка");
        await crm.Locator("#log summary").Filter(new() { HasText = "Проверка Списка" }).First.WaitForAsync();
        await card.Locator("button").ClickAsync();
        await card.GetByText("Повторить отмену").WaitForAsync();
        await p.ReloadAsync();
        await p.Locator("[data-booking].cancelled").WaitForAsync();
        await crm.CloseAsync();

        // Someone else takes the entire suggested day while the administrator fills in the form.
        await p.ClickAsync("#newBooking");
        await p.WaitForSelectorAsync("dialog .price");
        (await p.InputValueAsync("dialog [name=date]")).ShouldBe(Future(3));
        await p.FillAsync("dialog [name=phone]", "79991117004");
        await p.FillAsync("dialog [name=client]", "Проверка Конфликта");
        var guest = await Page("/b/list-journey");
        await guest.Locator("[data-start]").First.ClickAsync();
        await guest.WaitForSelectorAsync("dialog .price");
        await guest.SelectOptionAsync("dialog [name=duration]", "420");
        await guest.FillAsync("[name=phone]", "79991117005");
        await guest.FillAsync("[name=client]", "Занятый День");
        await guest.FillAsync("[name=code]", "0000");
        await guest.ClickAsync("dialog [type=submit]");
        await guest.GetByText("Бронирование подтверждено").WaitForAsync();
        await guest.CloseAsync();
        await p.ClickAsync("dialog [type=submit]");
        await p.WaitForSelectorAsync("dialog .err:not(:empty)");
        (await p.InputValueAsync("dialog [name=date]")).ShouldBe(Future(3));
        (await p.InputValueAsync("dialog [name=start]")).ShouldBe("");
        (await p.InputValueAsync("dialog [name=phone]")).ShouldBe("79991117004");
        (await p.IsDisabledAsync("dialog [type=submit]")).ShouldBeTrue();
        await p.FillAsync("dialog [name=date]", Future(4));
        await p.WaitForSelectorAsync("dialog [name=start] option[value='660']", new() { State = WaitForSelectorState.Attached });
        (await p.IsDisabledAsync("dialog [type=submit]")).ShouldBeTrue();
        await p.SelectOptionAsync("dialog [name=start]", "660");
        await p.WaitForSelectorAsync("dialog .price");
        (await p.IsEnabledAsync("dialog [type=submit]")).ShouldBeTrue();
        await p.CloseAsync();
    }

    [Fact]
    public async Task InvalidPublicDateHidesStaleTimesUntilCorrected()
    {
        var p = await Page("/b/forma?date=" + Future(3), 390);
        await p.WaitForSelectorAsync("[data-start]");
        foreach (var invalid in new[] { Future(50), Future(-1), "" })
        {
            await p.FillAsync(".date-bar input", invalid);
            await p.WaitForSelectorAsync("#date-error");
            (await p.InnerTextAsync("#date-error")).ShouldContain("Выберите дату");
            (await p.Locator("[data-start]:visible").CountAsync()).ShouldBe(0);
            (await p.Locator(".public-tiles button:visible").CountAsync()).ShouldBe(0);
        }
        await p.FillAsync(".date-bar input", Future(3));
        await p.WaitForSelectorAsync("[data-start]");
        (await p.IsVisibleAsync("#date-error")).ShouldBeFalse();
        var selected = Future(5);
        var response = await p.RunAndWaitForResponseAsync(
            () => p.FillAsync(".date-bar input", selected),
            r => r.Url.EndsWith("/ui/public/forma?date=" + selected));
        response.Status.ShouldBe(200);
        p.Url.ShouldEndWith("?date=" + selected);
        await p.Locator("[data-start]").First.ClickAsync();
        await p.WaitForSelectorAsync("dialog .price");
        (await p.InputValueAsync("dialog [name=date]")).ShouldBe(Future(5));
        await p.CloseAsync();
    }

    [Theory]
    [InlineData("created", "Бронирование создано")]
    [InlineData("moved", "Бронирование перенесено")]
    public async Task ListNotificationIsShownOnce(string action, string message)
    {
        var p = await Page();
        await Login(p);
        await p.GotoAsync("/admin/list?saved=" + action + "&from=" + Future(-7));
        await p.WaitForSelectorAsync("#toast:not([hidden])");
        (await p.InnerTextAsync("#toast")).ShouldBe(message);
        p.Url.ShouldNotContain("saved=");
        var next = p.GetByText("Вперёд", new() { Exact = true });
        (await next.GetAttributeAsync("href"))!.ShouldNotContain("saved=");
        await next.ClickAsync();
        await p.GetByText("Назад", new() { Exact = true }).WaitForAsync();
        p.Url.ShouldContain("page=2");
        p.Url.ShouldContain("from=" + Future(-7));
        (await p.IsVisibleAsync("#toast")).ShouldBeFalse();
        await p.CloseAsync();
    }

    [Fact]
    public async Task CrmDistinguishesIdenticalBookingsAndFiltersBothLists()
    {
        var p = await fixture.Browser.NewPageAsync();
        p.SetDefaultTimeout(7500);
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var events = ids.Select((id, i) => new
        {
            companyId = id, companyName = i == 0 ? "Первая компания" : "Вторая компания",
            eventId = Guid.NewGuid(), bookingId = Guid.NewGuid(), version = 1, type = "booking.created",
            at = DateTime.UnixEpoch, start = DateTime.UnixEpoch, end = DateTime.UnixEpoch.AddHours(1),
            hall = "Большой зал", client = "Тест Клиент", phone = "+79990000003", total = 1000, status = "Confirmed"
        }).ToArray();
        await p.RouteAsync("**/state", route => route.FulfillAsync(new() { Json = new { mode = "normal", configured = true, events } }));
        await p.GotoAsync(fixture.Crm);
        await p.WaitForSelectorAsync("article");
        (await p.Locator("article").CountAsync()).ShouldBe(2);
        await p.SelectOptionAsync("#company", ids[1].ToString());
        (await p.Locator("article").CountAsync()).ShouldBe(1);
        (await p.InnerTextAsync("article")).ShouldContain("Вторая компания");
        (await p.Locator("#log summary").CountAsync()).ShouldBe(1);
        (await p.InnerTextAsync("#log summary")).ShouldContain("Вторая компания");
        string? confirmation = null;
        p.Dialog += async (_, dialog) => { confirmation = dialog.Message; await dialog.DismissAsync(); };
        await p.ClickAsync("article button");
        confirmation!.ShouldContain("Вторая компания");
        await p.SelectOptionAsync("#company", "");
        (await p.Locator("article").CountAsync()).ShouldBe(2);
        await p.CloseAsync();
    }

    [Fact]
    public async Task ThemeFollowsSystemUntilManualChoice()
    {
        var p = await Page("/", 390);
        await p.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Dark });
        await p.WaitForSelectorAsync("html[data-bs-theme=dark] theme-switch button");
        await p.ClickAsync("theme-switch button");
        await p.GotoAsync("/b/forma");
        await p.WaitForSelectorAsync("html[data-bs-theme=light] .tile");
        await p.ClickAsync("theme-switch button");
        await p.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });
        await p.ReloadAsync();
        await p.WaitForSelectorAsync("html[data-bs-theme=dark] .tile");
        (await p.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth")).ShouldBeTrue();
        await p.CloseAsync();
    }
}
