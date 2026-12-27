using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Slottergeist.Domain;
using Slottergeist.Infrastructure;

namespace Slottergeist.Web;

// A business account, including an owner, does not grant platform support access.
// Only explicit HTTPS requests with a separate non-cookie credential are accepted.
public sealed class SupportAccess(IConfiguration config) : IAuthorizationFilter
{
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var request = context.HttpContext.Request;
        var key = config["Support:Key"];
        if (!request.IsHttps || string.IsNullOrWhiteSpace(key) || key.Length < 32)
        {
            context.Result = new NotFoundResult();
            return;
        }
        var supplied = request.Headers["X-Support-Key"].ToString();
        if (!CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(key)), SHA256.HashData(Encoding.UTF8.GetBytes(supplied))))
            context.Result = new UnauthorizedResult();
    }
}

public record IntegrationProbe(string Url, string Secret);
public record IntegrationEdit(bool Enabled, string Url, string Key, string Secret, bool Paused = false);

[ApiController, Route("ops/crm"), ServiceFilter<SupportAccess>, ApiExplorerSettings(IgnoreApi = true)]
public sealed class CrmSupportController(RentalDb db, Delivery delivery, TimeProvider clock) : ControllerBase
{
    [HttpGet]
    public async Task<object> Companies()
    {
        var summary = await db.Integrations.AsNoTracking().Where(i => i.Enabled)
            .Select(i => new
            {
                i.CompanyId, i.Paused, Recovering = i.RecoveryEventId != null,
                Attention = db.Outbox.Any(o => o.CompanyId == i.CompanyId && o.Sent == null && !o.Superseded && o.Failed)
            }).ToDictionaryAsync(i => i.CompanyId);
        var companies = await db.Companies.AsNoTracking().OrderBy(c => c.Slug)
            .Select(c => new { c.Id, c.Slug, c.Name, c.OwnerName }).ToListAsync();
        return companies.Select(c => new
        {
            c.Id, c.Slug, DisplayName = string.IsNullOrWhiteSpace(c.Name) ? c.OwnerName : c.Name,
            Issue = !summary.TryGetValue(c.Id, out var s) ? null : s.Paused ? "Доставка приостановлена" :
                s.Attention ? "Требуется проверка" : s.Recovering ? "Ожидается восстановление связи" : null
        });
    }

    [HttpGet("{id:guid}")]
    public async Task<object> Settings(Guid id)
    {
        var settings = await db.Integrations.Where(x => x.CompanyId == id)
            .Select(x => new { x.Enabled, x.Paused, x.Url, x.RecoveryEventId }).SingleOrDefaultAsync();
        var probeId = settings?.RecoveryEventId;
        var blocked = db.Outbox.AsNoTracking().Where(x => x.CompanyId == id && !x.Superseded &&
            x.Sent == null && (x.Attempts > 0 || x.Failed));
        var rows = await blocked.OrderByDescending(x => x.Id == probeId).ThenByDescending(x => x.Failed).ThenBy(x => x.Next).Take(100)
            .Select(x => new
            {
                x.Id, x.Type, x.Attempts, x.Payload, x.Next, x.Failed, x.BookingId, x.BookingVersion,
                LastError = db.Logs.Where(l => l.CompanyId == id && l.EventId == x.Id)
                    .OrderByDescending(l => l.Id).Select(l => l.Text).FirstOrDefault()
            }).ToListAsync();
        return new
        {
            settings,
            logs = await db.Logs.Where(x => x.CompanyId == id).OrderByDescending(x => x.Id).Take(50).ToListAsync(),
            pending = await db.Outbox.CountAsync(x => x.CompanyId == id && x.Sent == null && !x.Superseded),
            failed = rows.Select(x =>
            {
                var snapshot = JsonSerializer.Deserialize<BookingEvent>(x.Payload, JsonSerializerOptions.Web)!;
                return new { x.Id, x.Type, x.Attempts, x.LastError, x.Next, x.Failed,
                    x.BookingId, x.BookingVersion, snapshot.Hall, snapshot.Start, snapshot.End };
            })
        };
    }

    [HttpPost("{id:guid}")]
    public async Task<object> Save(Guid id, IntegrationEdit edit, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var settings = await db.LockIntegration(id, ct);
        if (settings == null)
        {
            RuleError.Require(await db.Companies.AnyAsync(c => c.Id == id, ct), "Компания недоступна.");
            settings = new IntegrationSettings { CompanyId = id };
            db.Add(settings);
        }
        var resume = edit.Enabled && !edit.Paused && (!settings.Enabled || settings.Paused ||
            settings.Url != edit.Url || edit.Secret != "" || edit.Key != "");
        settings.Enabled = edit.Enabled;
        settings.Paused = edit.Paused;
        ApplyDestination(settings, edit.Url, edit.Secret);
        if (edit.Key != "")
        {
            RuleError.Require(edit.Key.Length >= 24, "Введите API-ключ длиной от 24 символов.");
            settings.KeyHash = Delivery.Hash(edit.Key);
        }
        RuleError.Require(settings.KeyHash != "" && settings.ProtectedSecret != "", "Укажите ключ и секрет.");
        if (resume)
        {
            settings.Revision++;
            settings.RecoveryEventId = null;
            await Expedite(id, null, ct);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new { saved = true };
    }

    void ApplyDestination(IntegrationSettings settings, string url, string secret)
    {
        settings.Url = delivery.Target(url).AbsoluteUri;
        if (secret != "")
        {
            RuleError.Require(secret.Length >= 24, "Введите секрет длиной от 24 символов.");
            settings.ProtectedSecret = delivery.Protect(secret);
        }
        RuleError.Require(settings.ProtectedSecret != "", "Укажите секрет подписи.");
    }

    [HttpPost("{id:guid}/test")]
    public async Task<object> Test(Guid id, IntegrationProbe probe, CancellationToken ct)
    {
        var settings = new IntegrationSettings { CompanyId = id };
        if (probe.Secret == "")
            settings.ProtectedSecret = await db.Integrations.Where(x => x.CompanyId == id)
                .Select(x => x.ProtectedSecret).SingleOrDefaultAsync(ct) ?? "";
        ApplyDestination(settings, probe.Url, probe.Secret);
        var result = await delivery.Send(settings, "{\"type\":\"ping\"}", ct);
        return new { result.Message };
    }

    [HttpPost("{id:guid}/retry")]
    public async Task<object> Retry(Guid id, Guid[] ids, CancellationToken ct)
    {
        RuleError.Require(ids.Length is > 0 and <= 100, "Выберите до 100 событий.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var settings = await db.LockIntegration(id, ct) ?? throw new RuleError("Нет подключения.");
        if (settings.RecoveryEventId is Guid probe)
            RuleError.Require(ids.Contains(probe), "Сначала дождитесь проверки подключения.");
        var count = await Expedite(id, ids, ct);
        await tx.CommitAsync(ct);
        return new { count };
    }

    Task<int> Expedite(Guid id, Guid[]? ids, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var q = db.Outbox.Where(x => x.CompanyId == id && x.Sent == null && !x.Superseded &&
            (x.Failed || x.Attempts > 0) && (x.LeaseUntil == null || x.LeaseUntil <= now));
        if (ids != null) q = q.Where(x => ids.Contains(x.Id));
        return q.ExecuteUpdateAsync(s => s.SetProperty(x => x.Failed, false)
            .SetProperty(x => x.Next, now).SetProperty(x => x.Attempts, 0), ct);
    }
}
