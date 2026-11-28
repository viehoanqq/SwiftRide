using SwiftRide.Messaging;

namespace MatchingService.Api.Security;

public static class MatchingSecurity
{
    public const string DriverRegistrationPolicy = "DriverRegistration";
    public const string DriverStatusSyncPolicy = "DriverStatusSync";

    public static IServiceCollection AddMatchingSecurity(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSwiftRideJwtAuthentication(configuration);
        services.AddAuthorization(options =>
        {
            options.AddPolicy(DriverRegistrationPolicy, policy => policy
                .RequireAuthenticatedUser()
                .RequireClaim("sub", "identity-service")
                .RequireClaim("scope", "drivers:register"));
            options.AddPolicy(DriverStatusSyncPolicy, policy => policy
                .RequireAuthenticatedUser()
                .RequireClaim("sub", "trip-service")
                .RequireClaim("scope", "drivers:status"));
        });
        return services;
    }
}
