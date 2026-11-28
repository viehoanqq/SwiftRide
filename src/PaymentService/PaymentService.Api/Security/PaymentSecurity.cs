using System.Security.Claims;
using SwiftRide.Contracts.Events;
using Microsoft.AspNetCore.Authorization;
using PaymentService.Application.Exceptions;
using SwiftRide.Contracts.Payments;
using SwiftRide.Messaging;

namespace PaymentService.Api.Security;

public static class PaymentSecurity
{
    public const string RiderPolicy = "PaymentRider";
    public const string WalletPolicy = "PaymentWallet";
    public const string ByTripPolicy = "PaymentByTrip";

    public static IServiceCollection AddPaymentSecurity(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSwiftRideJwtAuthentication(configuration);
        services.AddAuthorization(options =>
        {
            options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
            options.AddPolicy(PaymentProtocol.CreatePolicy, p => p.RequireAuthenticatedUser()
                .RequireAssertion(c => IsService(c.User, PaymentProtocol.CreateScope)));
            options.AddPolicy(PaymentProtocol.ReadInternalPolicy, p => p.RequireAuthenticatedUser()
                .RequireAssertion(c => IsService(c.User, PaymentProtocol.ReadScope)));
            options.AddPolicy(PaymentProtocol.RefundPolicy, p => p.RequireAuthenticatedUser()
                .RequireAssertion(c => IsService(c.User, PaymentProtocol.RefundScope)));
            options.AddPolicy(WalletRegistrationProtocol.Policy, p => p.RequireAuthenticatedUser()
                .RequireAssertion(c => c.User.FindFirstValue("sub") == WalletRegistrationProtocol.Subject &&
                    c.User.FindAll("scope").Any(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .Contains(WalletRegistrationProtocol.Scope))));
            options.AddPolicy(RiderPolicy, p => p.RequireAuthenticatedUser()
                .RequireAssertion(c => IsUser(c.User) && c.User.IsInRole("Rider")));
            options.AddPolicy(WalletPolicy, p => p.RequireAuthenticatedUser().RequireAssertion(c => IsUser(c.User)));
            options.AddPolicy(ByTripPolicy, p => p.RequireAuthenticatedUser()
                .RequireAssertion(c => IsUser(c.User) || IsService(c.User, PaymentProtocol.ReadScope)));
        });
        return services;
    }

    // Policies check identity type. Application MUST additionally check payment ownership.
    private static bool IsUser(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue("sub"), out var id) && id != Guid.Empty &&
        (user.IsInRole("Rider") || user.IsInRole("Driver"));

    public static bool IsService(ClaimsPrincipal user, string scope) =>
        user.FindFirstValue("sub") == PaymentProtocol.ServiceSubject &&
        user.FindAll("scope").Any(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(scope));

    public static Guid GetUserId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue("sub"), out var id) && id != Guid.Empty
            ? id : throw new UnauthorizedException("UNAUTHORIZED", "Token không có ID người dùng hợp lệ.");
}
