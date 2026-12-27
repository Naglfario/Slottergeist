using System.Threading.RateLimiting;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Slottergeist.Application;
using Slottergeist.Domain;
using Slottergeist.Infrastructure;
using Slottergeist.Web;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;
builder.Logging.ClearProviders().AddConsole();
var services = builder.Services;
var root = builder.Environment.ContentRootPath;
var uploads = Directory.CreateDirectory(Path.Combine(root, "uploads")).FullName;
services.AddDataProtection().SetApplicationName("Slottergeist").PersistKeysToFileSystem(Directory.CreateDirectory(Path.Combine(root, ".keys")));
services.AddDbContext<RentalDb>(o => o.UseNpgsql(cfg.GetConnectionString("Main"),
    pg => pg.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)));
services.AddIdentity<User, IdentityRole<Guid>>().AddEntityFrameworkStores<RentalDb>();
services.ConfigureApplicationCookie(o =>
{
    o.Cookie.Name = "__Host-Slottergeist";
    o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.Cookie.HttpOnly = true;
    o.ExpireTimeSpan = TimeSpan.FromHours(12);
    o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
});
services.AddAntiforgery(o => { o.HeaderName = "X-CSRF"; o.Cookie.SecurePolicy = CookieSecurePolicy.Always; });
services.AddSingleton<PhoneLimits>();
services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    static RateLimitPartition<string> Window(string key, int limit) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        { PermitLimit = limit, Window = TimeSpan.FromMinutes(1) });
    static string Ip(HttpContext ctx) => ctx.Connection.RemoteIpAddress?.ToString() ?? "local";
    o.AddPolicy("send", ctx => Window("send:" + Ip(ctx), 30));
    o.AddPolicy("login", ctx => Window("login:" + Ip(ctx), 30));
    o.AddPolicy("reserve", ctx =>
    {
        var user = ctx.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (user == null) return Window("guest:" + Ip(ctx), 60);
        var admin = bool.TryParse(ctx.Request.Query["admin"], out var value) && value;
        return admin ? Window("admin:" + user, 120) : Window("client:" + user, 60);
    });
});
services.AddControllers().ConfigureApiBehaviorOptions(options =>
{
    var fallback = options.InvalidModelStateResponseFactory;
    options.InvalidModelStateResponseFactory = context =>
        context.HttpContext.Request.Path.StartsWithSegments("/api")
            ? ApiProblem.Response(400, "INVALID_REQUEST", "Проверьте заголовки и поля запроса — " +
                string.Join(", ", context.ModelState.Where(x => x.Value?.Errors.Count > 0).Select(x => x.Key)))
            : fallback(context);
});
services.AddRazorPages();
services.AddOpenApi(options => options.AddSchemaTransformer((schema, context, _) =>
{
    if (context.JsonTypeInfo.Type == typeof(ObservedRental) && schema.Properties != null)
    {
        schema.Properties["start"] = ObservedRental.TimeSchema();
        schema.Properties["end"] = ObservedRental.TimeSchema();
    }
    return Task.CompletedTask;
}));
services.AddSingleton(TimeProvider.System);
services.AddSingleton<IPhoneCodes, TestCodes>();
services.AddSingleton<IPhotos>(new Photos(uploads));
services.AddScoped<IRentalStore, RentalStore>();
services.AddScoped<RentalService>();
services.AddScoped<Catalog>();
services.AddScoped<Accounts>();
services.AddScoped<Delivery>();
services.AddScoped<SupportAccess>();
services.AddHttpClient("webhooks", c => c.Timeout = TimeSpan.FromSeconds(5))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
if (!cfg.GetValue<bool>("DisableWorker"))
{
    services.AddHostedService<OutboxWorker>();
    services.AddHostedService<PhotoCleanup>();
}

var app = builder.Build();
if (cfg["TrustedProxy"] is { Length: > 0 } proxy)
{
    var headers = new ForwardedHeadersOptions
    {
        ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor |
            Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto,
        ForwardLimit = 1
    };
    headers.KnownIPNetworks.Clear();
    headers.KnownProxies.Clear();
    headers.KnownProxies.Add(System.Net.IPAddress.Parse(proxy));
    app.UseForwardedHeaders(headers);
}
if (cfg.GetValue<bool>("Migrate"))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<RentalDb>().Database.MigrateAsync();
    if (cfg.GetValue<bool>("SeedDemo")) await Demo.Seed(scope.ServiceProvider, cfg);
}
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["X-Frame-Options"] = "DENY";
    ctx.Response.Headers.CacheControl = "no-cache, no-store";
    ctx.Response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; object-src 'none'; base-uri 'none'; frame-ancestors 'none'";
    async Task Error(int status, string code, string message)
    {
        ctx.Response.StatusCode = status;
        if (ctx.Request.Path.StartsWithSegments("/api"))
            await ctx.Response.WriteAsJsonAsync(ApiProblem.Create(status, code, message),
                options: null, contentType: "application/problem+json");
        else await ctx.Response.WriteAsJsonAsync(new { error = message });
    }
    try { await next(); }
    catch (RuleError e) { ctx.Response.StatusCode = 409; await ctx.Response.WriteAsJsonAsync(new { error = e.Message, e.Details }); }
    catch (Exception e) when (e is DbUpdateException || e is PostgresException { SqlState: "40001" or "40P01" })
    {
        app.Logger.LogWarning("Write conflict {Code}", (e.GetBaseException() as PostgresException)?.SqlState);
        await Error(409, "WRITE_CONFLICT", "Данные изменились или время уже занято. Обновите страницу.");
    }
    catch (Exception e) when (!ctx.Response.HasStarted)
    {
        app.Logger.LogError("Request failed {Type} {TraceId}", e.GetType().Name, ctx.TraceIdentifier);
        await Error(500, "INTERNAL_ERROR", "Ошибка сервера. Код " + ctx.TraceIdentifier);
    }
});
app.UseWhen(c => !c.Request.IsHttps && c.Request.Path != "/health" &&
    !(cfg.GetValue<bool>("DemoInternalApi") && c.Request.Path.StartsWithSegments("/api")), a => a.UseHttpsRedirection());
app.UseStaticFiles();
app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(uploads), RequestPath = "/uploads" });
app.UseRouting();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.MapGet("/health", async (RentalDb db) => await db.Database.CanConnectAsync() ? Results.Ok() : Results.StatusCode(503)).ExcludeFromDescription();
app.MapControllers();
app.MapOpenApi();
app.MapRazorPages();
app.Run();
public partial class Program { }
