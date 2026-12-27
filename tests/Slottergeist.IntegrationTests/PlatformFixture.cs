using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;
using Slottergeist.Infrastructure;
using Slottergeist.Domain;
using Slottergeist.Application;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace Slottergeist.IntegrationTests;

public sealed class PlatformFixture : IAsyncLifetime
{
    PostgreSqlContainer? container;
    string connection = "";
    public readonly string Key = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    public readonly string Secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    public WebApplicationFactory<Program> App = null!;
    public readonly string SupportKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    public readonly Handler Receiver = new();

    public sealed class Handler : HttpMessageHandler
    {
        public Func<string, Task>? BeforeReply;
        public HttpStatusCode Code = HttpStatusCode.OK;
        public TimeSpan? RetryAfter;
        public Uri? Destination;
        public string Signature = "", Body = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Destination = req.RequestUri;
            Signature = req.Headers.GetValues("X-Signature").Single();
            Body = await req.Content!.ReadAsStringAsync(ct);
            if (BeforeReply != null) await BeforeReply(Body);
            var response = new HttpResponseMessage(Code);
            if (RetryAfter is TimeSpan delay) response.Headers.RetryAfter = new(delay);
            return response;
        }
    }

    public async Task InitializeAsync()
    {
        var pg = Environment.GetEnvironmentVariable("SLOTTER_TEST_PG");
        if (string.IsNullOrEmpty(pg))
        {
            container = new PostgreSqlBuilder("postgres:18-alpine").Build();
            await container.StartAsync();
            pg = container.GetConnectionString();
        }
        var cs = new NpgsqlConnectionStringBuilder(pg) { Database = "test_slotter_" + Guid.NewGuid().ToString("N") };
        connection = cs.ConnectionString;
        App = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.UseSetting("ConnectionStrings:Main", connection);
            b.UseSetting("DisableWorker", "true");
            b.UseSetting("Migrate", "true");
            b.UseSetting("SeedDemo", "true");
            b.UseSetting("AllowedWebhooks:1", "https://receiver.example/other");
            b.UseSetting("Support:Key", SupportKey);
            b.UseSetting("Demo:Key", Key);
            b.UseSetting("Demo:Secret", Secret);
            b.ConfigureServices(sc => sc.AddHttpClient("webhooks").ConfigurePrimaryHttpMessageHandler(() => Receiver));
        });
        await using var s = App.Services.CreateAsyncScope();
        var db = s.ServiceProvider.GetRequiredService<RentalDb>();
        db.Halls.Count().ShouldBe(33);
    }
    public async Task DisposeAsync()
    {
        if (App != null) await App.DisposeAsync();
        if (container != null) { await container.DisposeAsync(); return; }
        var cs = new NpgsqlConnectionStringBuilder(connection);
        var name = cs.Database;
        if (!Regex.IsMatch(name ?? "", "^test_slotter_[0-9a-f]{32}$")) return;
        cs.Database = "postgres";
        await using var conn = new NpgsqlConnection(cs.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"DROP DATABASE \"{name}\" WITH (FORCE)", conn);
        await cmd.ExecuteNonQueryAsync();
    }
    public HttpClient Support()
    {
        var client = Browser();
        client.DefaultRequestHeaders.Add("X-Support-Key", SupportKey);
        return client;
    }
    public HttpClient Browser() => App.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
    public static async Task Csrf(HttpClient c)
    {
        var html = await c.GetStringAsync("/");
        c.DefaultRequestHeaders.Remove("X-CSRF");
        c.DefaultRequestHeaders.Add("X-CSRF", Regex.Match(html, "name=\"csrf\" content=\"([^\"]+)").Groups[1].Value);
    }
}
