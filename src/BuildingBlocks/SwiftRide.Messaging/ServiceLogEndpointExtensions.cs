using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace SwiftRide.Messaging;

public static class ServiceLogEndpointExtensions
{
    public static IEndpointRouteBuilder MapSwiftRideLogs(
        this IEndpointRouteBuilder endpoints,
        string serviceName,
        string displayName)
    {
        endpoints.MapGet("/logs", (int? limit, ServiceLogStore? store) =>
        {
            var take = Math.Clamp(limit ?? 5, 1, 20);
            var items = store?.GetRecent(take) ?? [];
            return Results.Ok(new ServiceLogSnapshot(serviceName, displayName, "Online", items));
        }).AllowAnonymous();

        endpoints.MapPost("/logs/clear", (ServiceLogStore? store) =>
        {
            store?.Clear();
            return Results.Ok(new { service = serviceName, cleared = true });
        }).AllowAnonymous();

        return endpoints;
    }
}
