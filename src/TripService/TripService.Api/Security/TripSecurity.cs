using SwiftRide.Messaging;

namespace TripService.Api.Security;

public static class TripSecurity
{
    public static IServiceCollection AddTripSecurity(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSwiftRideJwtAuthentication(configuration);
        services.AddAuthorization();
        return services;
    }
}
