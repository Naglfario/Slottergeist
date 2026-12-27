using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Slottergeist.Infrastructure;
using Slottergeist.Application;
using Slottergeist.Domain;
using System.Security.Claims;
using Slottergeist.DemoIntegration;
namespace Slottergeist.Web;

[ApiController, Route("api/v1/bookings")]
public class IntegrationController(RentalDb db, RentalService service) : ControllerBase
{
    [HttpPost("{bookingId:guid}/cancel")]
    [ProducesResponseType<Receipt>(200, "application/json")]
    [ProducesResponseType<ApiProblem>(400, "application/problem+json")]
    [ProducesResponseType<ApiProblem>(401, "application/problem+json")]
    [ProducesResponseType<ApiProblem>(409, "application/problem+json")]
    [ProducesResponseType<ApiProblem>(500, "application/problem+json")]
    public async Task<ActionResult<Receipt>> Cancel(Guid bookingId, [FromHeader(Name = "X-Api-Key")] string apiKey, CancellationInput request)
    {
        var hash = Delivery.Hash(apiKey);
        var settings = await db.Integrations.SingleOrDefaultAsync(x => x.Enabled && x.KeyHash == hash);
        if (settings == null) return ApiProblem.Response(401, "INVALID_KEY", "Неверный ключ или интеграция отключена.");
        if (request.EventId == Guid.Empty || string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 500)
            return ApiProblem.Response(400, "INVALID_REQUEST", "Укажите eventId и причину отмены до 500 символов.");
        var expected = request.Expected?.Parse();
        if (request.Expected != null && expected == null)
            return ApiProblem.Response(400, "INVALID_EXPECTED", "Проверьте expected.hallId, start и end. Время без смещения считается московским.");
        try
        {
            return await service.CancelExternal(settings.CompanyId, bookingId,
                new(request.EventId, request.Reason, request.Version, expected));
        }
        catch (RuleError e) { return ApiProblem.Response(409, e.Code, e.Message); }
    }
}

[Authorize, ApiController, Route("ui/integration"), ApiExplorerSettings(IgnoreApi = true)]
public sealed class IntegrationStatusController(RentalDb db, Catalog catalog, IConfiguration config, Delivery delivery) : ControllerBase
{
    bool DemoAvailable => config.GetValue<bool>("SeedDemo") &&
        config["Demo:Key"] is { Length: >= 24 } && config["Demo:Secret"] is { Length: >= 24 } &&
        Uri.TryCreate(config["AllowedWebhooks:0"], UriKind.Absolute, out var address) &&
        (address.IsLoopback || address.Host == "external") && address.AbsolutePath == "/hook";

    [HttpPost("connect-demo"), ValidateAntiForgeryToken]
    public async Task<IActionResult> ConnectDemo()
    {
        if (!DemoAvailable) return NotFound();
        var company = await catalog.Owned(Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!));
        if (await db.Integrations.AnyAsync(i => i.CompanyId == company.Id))
            throw new RuleError("Подключение уже настроено. Обновите страницу.");
        var settings = new IntegrationSettings
        {
            CompanyId = company.Id, Enabled = true,
            Url = delivery.Target(config["AllowedWebhooks:0"]!).AbsoluteUri,
            KeyHash = Delivery.Hash(DemoCredentials.ApiKey(config["Demo:Key"]!, company.Id)),
            ProtectedSecret = delivery.Protect(DemoCredentials.Secret(config["Demo:Secret"]!, company.Id))
        };
        var probe = await delivery.Send(settings, "{\"type\":\"ping\"}", HttpContext.RequestAborted);
        if (probe.Kind != Delivery.Outcome.Delivered)
            throw new RuleError("Демо-CRM сейчас недоступна. Попробуйте подключиться позже.");
        db.Integrations.Add(settings);
        await db.SaveChangesAsync();
        return Ok(new { connected = true });
    }

    // Do not let the Razor catch-all return a successful HTML response to old clients.
    [HttpPost, HttpPost("{**path}")]
    public IActionResult RetiredOperation() => StatusCode(StatusCodes.Status403Forbidden);

    [HttpGet]
    public async Task<object> Status()
    {
        var company = await catalog.Owned(Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!));
        var status = await db.Integrations.Where(i => i.CompanyId == company.Id).Select(i =>
            !i.Enabled ? "disabled" : i.Paused ||
                db.Outbox.Any(x => x.CompanyId == i.CompanyId && x.Sent == null && !x.Superseded && x.Failed)
                ? "attention" : i.RecoveryEventId != null ||
                db.Outbox.Any(x => x.CompanyId == i.CompanyId && x.Sent == null && !x.Superseded)
                ? "delayed" : "healthy").SingleOrDefaultAsync();
        if (status == null && DemoAvailable) return new { status = "disabled", canConnectDemo = true };
        return new { status = status ?? "disabled" };
    }
}
