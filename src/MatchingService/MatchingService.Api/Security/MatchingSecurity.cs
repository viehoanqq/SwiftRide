using SwiftRide.Messaging;

namespace MatchingService.Api.Security;

public static class MatchingSecurity
{
    public static IServiceCollection AddMatchingSecurity(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSwiftRideJwtAuthentication(configuration);
        services.AddAuthorization();
        return services;
    }
}
