using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Slottergeist.Domain;
namespace Slottergeist.Infrastructure;

public class Delivery(RentalDb db, IConfiguration config, IHttpClientFactory factory, IDataProtectionProvider provider,
    TimeProvider clock, ILogger<Delivery> logger)
{
    readonly IDataProtector protector = provider.CreateProtector("Slottergeist.WebhookSecret.v1");
    public static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    public string Protect(string key) => protector.Protect(key);
    public Uri Target(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url) || url.UserInfo != "" || url.Fragment != "" || url.Query != "" ||
            !(url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp && (url.IsLoopback || url.Host == "external")) ||
            !(config.GetSection("AllowedWebhooks").Get<string[]>() ?? []).Any(x => Uri.TryCreate(x, UriKind.Absolute, out var item) && item == url))
            throw new RuleError("Адрес отсутствует в списке разрешённых webhook.");
        return url;
    }

    public enum Outcome { Delivered, Temporary, Configuration, Rejected }
    public record Result(Outcome Kind, string Message, TimeSpan? RetryAfter = null);
    static readonly int[] Delays = [2, 4, 8, 16, 32, 120, 300, 900, 1800, 3600];

    public static TimeSpan Backoff(int attempts) =>
        TimeSpan.FromSeconds(Delays[Math.Clamp(attempts, 1, Delays.Length) - 1]);

    public async Task<Result> Send(IntegrationSettings settings, string payload, CancellationToken ct)
    {
        try
        {
            var uri = Target(settings.Url);
            var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(protector.Unprotect(settings.ProtectedSecret)), Encoding.UTF8.GetBytes(payload));
            using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
            request.Headers.Add("X-Signature", Convert.ToHexString(signature));
            if (config.GetValue<bool>("SeedDemo") && (uri.IsLoopback || uri.Host == "external") && uri.AbsolutePath == "/hook")
                request.Headers.Add("X-Demo-Company", settings.CompanyId.ToString());
            using var response = await factory.CreateClient("webhooks").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            int code = (int)response.StatusCode;
            var outcome = code switch
            {
                >= 200 and < 300 => Outcome.Delivered,
                >= 500 or 408 or 429 => Outcome.Temporary,
                400 or 409 or 413 or 422 => Outcome.Rejected,
                _ => Outcome.Configuration
            };
            var retry = response.Headers.RetryAfter;
            return new(outcome, $"HTTP {code}", retry?.Delta ?? retry?.Date - clock.GetUtcNow());
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        { return new(Outcome.Temporary, "Сеть недоступна или превышен таймаут"); }
        catch (Exception ex) when (ex is CryptographicException or RuleError)
        { return new(Outcome.Configuration, "Проверьте адрес и секрет интеграции"); }
    }

    // While the circuit is open, only the failed event can probe this destination.
    // A rejected payload blocks its own booking, not unrelated bookings.
    async Task<(OutboxMessage Message, IntegrationSettings Settings)?> Claim(CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var list = await db.Outbox.FromSqlInterpolated($"""
            SELECT o.* FROM "Outbox" o JOIN "Integrations" i ON i."CompanyId"=o."CompanyId"
            WHERE i."Enabled" AND NOT i."Paused" AND o."Sent" IS NULL AND NOT o."Superseded"
              AND o."Next" <= {now}
              AND (i."RecoveryEventId" IS NULL OR i."RecoveryEventId"=o."Id")
              AND NOT EXISTS (SELECT 1 FROM "Outbox" busy
                  WHERE busy."CompanyId"=o."CompanyId" AND busy."LeaseUntil" > {now})
              AND NOT EXISTS (SELECT 1 FROM "Outbox" earlier
                  WHERE earlier."CompanyId"=o."CompanyId" AND earlier."BookingId"=o."BookingId"
                    AND earlier."BookingVersion" < o."BookingVersion"
                    AND earlier."Sent" IS NULL AND NOT earlier."Superseded")
            ORDER BY o."Next", o."Id" LIMIT 1 FOR UPDATE OF i, o SKIP LOCKED
            """).ToListAsync(ct);
        if (list.Count == 0) return null;
        var m = list.Single();
        // Recheck under the company lock with a fresh READ COMMITTED snapshot.
        var settings = await db.Integrations.AsNoTracking().SingleAsync(x => x.CompanyId == m.CompanyId, ct);
        if (!settings.Enabled || settings.Paused ||
            (settings.RecoveryEventId is Guid probe && probe != m.Id) ||
            await db.Outbox.AnyAsync(o => o.CompanyId == m.CompanyId && o.LeaseUntil > now, ct)) return null;
        m.LeaseId = Guid.NewGuid();
        m.LeaseUntil = now.AddSeconds(30);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (m, settings);
    }

    public async Task<bool> Dispatch(CancellationToken ct)
    {
        var claim = await Claim(ct);
        if (claim == null) return false;
        var (m, integration) = claim.Value;
        var result = await Send(integration, m.Payload, ct);

        // Do not hold a database lock during HTTP. The settings row serializes
        // completion, probes and support edits, even across worker processes.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var current = await db.LockIntegration(m.CompanyId, ct);
        if (current == null || !await db.Outbox.AnyAsync(o => o.Id == m.Id && o.LeaseId == m.LeaseId, ct))
            return false;
        var now = clock.GetUtcNow().UtcDateTime;
        m.LeaseId = null;
        m.LeaseUntil = null;
        m.Attempts++;
        m.Failed = false;
        if (current.RecoveryEventId == m.Id) current.RecoveryEventId = null;
        if (result.Kind == Outcome.Delivered)
            m.Sent = now;
        else if (integration.Revision != current.Revision)
        {
            // An old connection failure must not suspend a corrected destination.
            m.Next = now;
            m.Attempts = 0;
        }
        else
        {
            m.Failed = result.Kind is Outcome.Configuration or Outcome.Rejected;
            if (result.Kind != Outcome.Rejected) current.RecoveryEventId = m.Id;
            var delay = m.Failed ? TimeSpan.FromHours(1) : Backoff(m.Attempts);
            if (result.RetryAfter is { } hint && hint > delay) delay = hint;
            m.Next = now.Add(delay);
            if (m.Failed || m.Attempts == 6)
                logger.LogWarning("CRM delivery {CompanyId} {EventId} {Outcome} {Reason} next {Next}",
                    m.CompanyId, m.Id, result.Kind, result.Message, m.Next);
        }
        db.Logs.Add(new IntegrationLog
        {
            CompanyId = m.CompanyId, EventId = m.Id, At = now,
            Text = $"{m.Type} · {result.Message} · " + (m.Attempts == 0 ? "настройки обновлены" : $"попытка {m.Attempts}")
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }
}

public sealed class OutboxWorker(IServiceScopeFactory scopes, ILogger<OutboxWorker> log) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken ct) =>
        Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Run(ct)));

    async Task Run(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredService<Delivery>().Dispatch(ct)) continue;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception e) { log.LogError(e, "Ошибка обработки очереди интеграций"); }
            await Task.Delay(1500, ct);
        }
    }
}
