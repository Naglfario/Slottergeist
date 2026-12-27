using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.OpenApi;
using Slottergeist.Application;
using Slottergeist.Domain;

namespace Slottergeist.Web;

public record CancellationInput(Guid EventId, string Reason, int? Version = null, ObservedRental? Expected = null);

public record ObservedRental(Guid HallId, JsonElement Start, JsonElement End)
{
    public ExpectedRental? Parse()
    {
        if (HallId == Guid.Empty || !Instant(Start, out var start) || !Instant(End, out var end) || start >= end)
            return null;
        return new(HallId, start, end);
    }

    // CRM adapters can send Unix seconds, Unix milliseconds or ISO time.
    // Never allow DateTimeOffset to infer the host's local time zone.
    static bool Instant(JsonElement value, out DateTimeOffset instant)
    {
        instant = default;
        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
        if (string.IsNullOrEmpty(text)) return false;
        if (long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var unix))
        {
            if (text.Length is not (10 or 13)) return false;
            instant = text.Length == 10 ? DateTimeOffset.FromUnixTimeSeconds(unix) : DateTimeOffset.FromUnixTimeMilliseconds(unix);
            return true;
        }
        if (text.Length < 16 || text[10] != 'T') return false;
        if (text.EndsWith('Z') || text.AsSpan(11).IndexOfAny('+', '-') >= 0)
            return value.TryGetDateTimeOffset(out instant);
        if (!value.TryGetDateTime(out var local) || local.Kind != DateTimeKind.Unspecified || local < DateTime.MinValue.Add(Company.MoscowOffset)) return false;
        instant = new(local, Company.MoscowOffset);
        return true;
    }

    public static IOpenApiSchema TimeSchema() => new OpenApiSchema
    {
        Description = "ISO 8601 с Z, смещением или без него (МСК), либо Unix-время в секундах (10 цифр) или миллисекундах (13 цифр).",
        OneOf = [
            new OpenApiSchema { Type = JsonSchemaType.String, Pattern = @"^(?:[0-9]{10}|[0-9]{13}|[0-9]{4}-[0-9]{2}-[0-9]{2}T.+)$" },
            new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int64" }
        ]
    };
}

public sealed class ApiProblem : ProblemDetails
{
    public required string Code { get; init; }
    // Older clients read the error field.
    public string? Error => Detail;

    public static ObjectResult Response(int status, string code, string detail) =>
        new(Create(status, code, detail)) { StatusCode = status, ContentTypes = { "application/problem+json" } };

    public static ApiProblem Create(int status, string code, string detail) =>
        new()
        {
            Status = status,
            Title = status switch
            {
                400 => "Некорректный запрос",
                401 => "Ошибка авторизации",
                409 => "Конфликт бронирования",
                _ => "Ошибка сервера"
            },
            Code = code,
            Detail = detail
        };
}
