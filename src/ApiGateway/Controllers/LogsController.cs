using Microsoft.AspNetCore.Mvc;

namespace ApiGateway.Controllers;

[ApiController]
[Route("logs")]
public class LogsController(IHttpClientFactory httpClientFactory, IConfiguration config) : ControllerBase
{
    private static readonly string[] ServiceOrder =
    [
        "identity-service",
        "trip-service",
        "matching-service",
        "payment-service"
    ];

    private static readonly Dictionary<string, string> DisplayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["identity-service"] = "Identity Service (:5004)",
        ["trip-service"] = "Trip Service (:5001)",
        ["matching-service"] = "Matching Service (:5002)",
        ["payment-service"] = "Payment Service (:5003)"
    };

    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] int limit = 5, CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(limit, 1, 20);
        var services = config.GetSection("GatewayServices").Get<Dictionary<string, string>>() ?? [];
        var client = httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(3);

        var ordered = services
            .OrderBy(s =>
            {
                var idx = Array.IndexOf(ServiceOrder, s.Key);
                return idx < 0 ? int.MaxValue : idx;
            })
            .ThenBy(s => s.Key);

        var snapshots = await Task.WhenAll(
            ordered.Select(s => FetchServiceLogsAsync(client, s.Key, s.Value, take, cancellationToken)));

        return Ok(new
        {
            limit = take,
            fetchedAtUtc = DateTime.UtcNow,
            services = snapshots
        });
    }

    [HttpPost("clear")]
    public async Task<IActionResult> Clear(CancellationToken cancellationToken = default)
    {
        var services = config.GetSection("GatewayServices").Get<Dictionary<string, string>>() ?? [];
        var client = httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(3);

        await Task.WhenAll(services.Select(async s =>
        {
            try
            {
                using var response = await client.PostAsync($"{s.Value}/logs/clear", null, cancellationToken);
            }
            catch
            {
                // Service may be temporarily down; ignore so active services still clear.
            }
        }));

        return Ok(new { cleared = true });
    }

    private static async Task<ServiceLogSnapshotDto> FetchServiceLogsAsync(
        HttpClient client, string name, string baseUrl, int limit, CancellationToken ct)
    {
        var fallbackName = DisplayNames.GetValueOrDefault(name, name);
        try
        {
            using var response = await client.GetAsync($"{baseUrl}/logs?limit={limit}", ct);
            if (!response.IsSuccessStatusCode)
                return new ServiceLogSnapshotDto(name, fallbackName, $"HTTP {(int)response.StatusCode}", []);

            return await response.Content.ReadFromJsonAsync<ServiceLogSnapshotDto>(ct)
                ?? new ServiceLogSnapshotDto(name, fallbackName, "Unknown", []);
        }
        catch
        {
            return new ServiceLogSnapshotDto(name, fallbackName, "Unreachable", []);
        }
    }

    public sealed record ServiceLogEntryDto(
        long Id,
        DateTime TimestampUtc,
        string Level,
        string Source,
        string Message,
        string? CorrelationId);

    public sealed record ServiceLogSnapshotDto(
        string Service,
        string DisplayName,
        string Status,
        IReadOnlyList<ServiceLogEntryDto> Logs);
}
