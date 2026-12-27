using Slottergeist.DemoIntegration;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Net;
var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders().AddConsole();
builder.Services.AddHttpClient("platform", c =>
{
    c.BaseAddress = new Uri(builder.Configuration["Demo:Base"] ?? "http://127.0.0.1:5181");
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
var app = builder.Build();
var events = new ConcurrentDictionary<Guid, (JsonElement Data, bool PerCompany)>();
var commands = new ConcurrentDictionary<(Guid Booking, Guid Hall, DateTime Start, DateTime End), Guid>();
var mode = "normal";
var secret = builder.Configuration["Demo:Secret"];
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Method == "POST" && ctx.Request.Path != "/hook" && ctx.Request.Headers["X-Demo"] != "1") { ctx.Response.StatusCode = 403; return; }
    ctx.Response.Headers["X-Frame-Options"] = "DENY";
    await next();
});
app.MapGet("/theme.js", () => Results.Stream(typeof(Program).Assembly.GetManifestResourceStream("theme.js")!, "text/javascript"));
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapPost("/hook", async (HttpRequest request) =>
{
    if (string.IsNullOrEmpty(secret)) return Results.StatusCode(503);
    if (request.ContentLength is null or > 65536) return Results.BadRequest();
    using var body = new MemoryStream();
    await request.Body.CopyToAsync(body);
    var bytes = body.ToArray();
    var supplied = Encoding.ASCII.GetBytes(request.Headers["X-Signature"].ToString());
    bool Valid(string signingKey)
    {
        var sig = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(signingKey), bytes));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(sig), supplied);
    }
    // The seeded company retains its original credentials. Verify the signed bytes before parsing.
    var perCompany = !Valid(secret);
    var companyId = Guid.Empty;
    if (perCompany && (!Guid.TryParse(request.Headers["X-Demo-Company"], out companyId) ||
                       !Valid(DemoCredentials.Secret(secret, companyId))))
        return Results.Unauthorized();
    JsonElement payload;
    try { payload = JsonSerializer.Deserialize<JsonElement>(bytes); }
    catch (JsonException) { return Results.BadRequest(); }
    if (payload.ValueKind != JsonValueKind.Object) return Results.BadRequest();
    if (!payload.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String) return Results.BadRequest();
    if (type.GetString() != "ping" && perCompany &&
        (!payload.TryGetProperty("companyId", out var id) || id.ValueKind != JsonValueKind.String ||
         !id.TryGetGuid(out var signedCompany) || signedCompany != companyId)) return Results.Unauthorized();
    if (mode == "error") return Results.StatusCode(503);
    if (mode == "delay") await Task.Delay(7500);
    if (type.GetString() == "ping") return Results.Ok();
    events.TryAdd(payload.GetProperty("eventId").GetGuid(), (payload, perCompany));
    return Results.Ok();
});
app.MapGet("/state", () => new { mode, configured = !string.IsNullOrEmpty(secret), events = events.Values.Select(x => x.Data).OrderByDescending(x => x.GetProperty("at").GetDateTime()) });
app.MapPost("/mode/{value}", (string value) => { if (value is "normal" or "error" or "delay") mode = value; return Results.Ok(); });
app.MapPost("/cancel/{id:guid}", async (Guid id, Guid observedEvent, IHttpClientFactory factory) =>
{
    if (!events.TryGetValue(observedEvent, out var entry) || entry.Data.GetProperty("bookingId").GetGuid() != id)
        return Results.NotFound();
    var seen = entry.Data;
    var hallId = seen.GetProperty("hallId").GetGuid();
    var start = seen.GetProperty("start").GetDateTime();
    var end = seen.GetProperty("end").GetDateTime();
    var key = (id, hallId, start, end);
    if (seen.GetProperty("status").GetString() == "Cancelled" && !commands.ContainsKey(key))
        return Results.Conflict();
    var eventId = commands.GetOrAdd(key, _ => Guid.NewGuid());
    var command = new { eventId, reason = "Отмена из CRM", expected = new { hallId, start, end } };
    using var client = factory.CreateClient("platform");
    var master = builder.Configuration["Demo:Key"] ?? "";
    client.DefaultRequestHeaders.Add("X-Api-Key", entry.PerCompany
        ? DemoCredentials.ApiKey(master, seen.GetProperty("companyId").GetGuid()) : master);
    using var res = await client.PostAsJsonAsync($"/api/v1/bookings/{id}/cancel", command);
    return Results.Json(new { eventId, code = (int)res.StatusCode, result = await res.Content.ReadAsStringAsync() });
});
app.Run();
