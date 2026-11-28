using SwiftRide.Messaging;

namespace IdentityService.Api.Security;

public static class IdentitySecurity
{
    public static IServiceCollection AddIdentitySecurity(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSwiftRideJwtAuthentication(configuration);
        services.AddAuthorization();
        return services;
    }
}
