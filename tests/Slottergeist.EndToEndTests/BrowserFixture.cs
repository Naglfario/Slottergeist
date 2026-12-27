using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Playwright;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Slottergeist.EndToEndTests;

public sealed class BrowserFixture : IAsyncLifetime
{
    readonly List<Process> processes = [];
    readonly string key = Guid.NewGuid().ToString("N"), secret = Guid.NewGuid().ToString("N");
    readonly string root = Path.GetFullPath("../../../../../", AppContext.BaseDirectory);
    readonly string config = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
    readonly string cert = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".pfx");
    PostgreSqlContainer? container;
    NpgsqlConnectionStringBuilder? db;
    IPlaywright? playwright;
    public IBrowser Browser = null!;
    public readonly string SupportKey = Guid.NewGuid().ToString("N");
    public string Url = "", Crm = "";
    static int Port()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public async Task InitializeAsync()
    {
        var pg = Environment.GetEnvironmentVariable("SLOTTER_TEST_PG");
        if (string.IsNullOrEmpty(pg))
        {
            container = new PostgreSqlBuilder("postgres:18-alpine").Build();
            await container.StartAsync(); pg = container.GetConnectionString();
        }
        db = new(pg) { Database = "test_browser_" + Guid.NewGuid().ToString("N") };
        var api = "http://127.0.0.1:" + Port();
        Url = "https://127.0.0.1:" + Port();
        Crm = "http://127.0.0.1:" + Port();
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var ephemeral = request.CreateSelfSigned(DateTimeOffset.Now.AddMinutes(-2), DateTimeOffset.Now.AddDays(1));
        await File.WriteAllBytesAsync(cert, ephemeral.Export(X509ContentType.Pfx, key));

        void Start(string project, string addresses, bool web)
        {
            var name = "Slottergeist." + project;
            var psi = new ProcessStartInfo("dotnet", $"bin/{config}/net10.0/{name}.dll")
            {
                WorkingDirectory = Path.Combine(root, "src", name),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            var env = psi.Environment;
            env["DOTNET_ENVIRONMENT"] = "Testing"; env["ASPNETCORE_URLS"] = addresses;
            env["Demo__Key"] = key; env["Demo__Secret"] = secret; env["Demo__Base"] = api;
            if (web)
            {
                env["Support__Key"] = SupportKey;
                env["ConnectionStrings__Main"] = db.ConnectionString;
                env["Kestrel__Certificates__Default__Path"] = cert;
                env["Kestrel__Certificates__Default__Password"] = key;
                env["Migrate"] = env["SeedDemo"] = env["DemoInternalApi"] = "true";
                env["AllowedWebhooks__0"] = Crm + "/hook";
            }
            var p = Process.Start(psi)!; processes.Add(p);
            p.OutputDataReceived += (_, e) => { if (e.Data != null) Console.WriteLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) Console.WriteLine(e.Data); };
            p.BeginOutputReadLine(); p.BeginErrorReadLine();
        }
        Start("ExternalSystem", Crm, false);
        Start("Web", Url + ";" + api, true);
        using var client = new HttpClient();
        for (int i = 0; i < 150; i++)
        {
            if (processes.Any(x => x.HasExited)) throw new Exception("Test host exited");
            try { if ((await client.GetAsync(api + "/health")).IsSuccessStatusCode) break; } catch (HttpRequestException) { }
            await Task.Delay(200);
        }
        playwright = await Playwright.CreateAsync();
        Browser = await playwright.Chromium.LaunchAsync(new() { Headless = true, ExecutablePath = Environment.GetEnvironmentVariable("SLOTTER_CHROME") });
    }

    public async Task DisposeAsync()
    {
        if (Browser != null) await Browser.CloseAsync();
        playwright?.Dispose();
        foreach (var p in processes)
        {
            if (!p.HasExited) { p.Kill(true); await p.WaitForExitAsync(); }
            p.Dispose();
        }
        File.Delete(cert);
        if (container != null) { await container.DisposeAsync(); return; }
        if (db?.Database is not string name || !System.Text.RegularExpressions.Regex.IsMatch(name, "^test_browser_[0-9a-f]{32}$")) return;
        db.Database = "postgres";
        await using var conn = new NpgsqlConnection(db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", conn);
        await cmd.ExecuteNonQueryAsync();
    }
}
