using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using Moq;
using PaymentService.Application.DTOs;
using PaymentService.Application.Interfaces;
using SwiftRide.Contracts.Events;
using SwiftRide.Contracts.Payments;

namespace PaymentService.Tests;

internal sealed class PaymentReadFactory : WebApplicationFactory<Program>
{
    private const string Key = "payment-api-tests-only-signing-key-12345678901234567890";
    public Guid UserId { get; } = Guid.NewGuid();
    public Guid PaymentId { get; } = Guid.NewGuid();
    public Guid TripId { get; } = Guid.NewGuid();
    public Mock<IPaymentAppService> Payments { get; } = new();
    public Mock<IAccountRepository> Accounts { get; } = new();
    public Mock<IWalletAppService> Wallets { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "payment-tests", ["Jwt:Audience"] = "payment-tests", ["Jwt:Key"] = Key
        }));
        var detail = new PaymentDetailResponse(PaymentId, TripId, 100m, PaymentMethod.WALLET, PaymentState.SUCCEEDED, 1, null, 80m, 20m);
        Payments.Setup(p => p.GetByIdAsync(PaymentId, UserId, It.IsAny<CancellationToken>())).ReturnsAsync(detail);
        Payments.Setup(p => p.GetByTripAsync(TripId, UserId, It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(detail);
        Payments.Setup(p => p.RefundAsync(PaymentId, It.IsAny<RefundPaymentRequest>(), "refund-test", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RefundPaymentResponse(PaymentState.REFUNDED));
        Wallets.Setup(w => w.GetMineAsync(UserId, It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(new WalletResponse(100m, []));
        builder.ConfigureTestServices(services =>
        {
            services.PostConfigure<Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions>("Bearer", options =>
            {
                options.TokenValidationParameters.ValidIssuer = "payment-tests";
                options.TokenValidationParameters.ValidAudience = "payment-tests";
                options.TokenValidationParameters.IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Key));
            });
            services.RemoveAll<IPaymentAppService>(); services.AddSingleton(Payments.Object);
            services.RemoveAll<IAccountRepository>(); services.AddSingleton(Accounts.Object);
            services.RemoveAll<IWalletAppService>(); services.AddSingleton(Wallets.Object);
        });
    }

    public string Token(string identity)
    {
        var claims = identity == "identity-wallet"
            ? new[] { new Claim("sub", WalletRegistrationProtocol.Subject), new Claim("scope", WalletRegistrationProtocol.Scope) }
            : identity.StartsWith("service-")
            ? new[] { new Claim("sub", PaymentProtocol.ServiceSubject), new Claim("scope", identity switch
                {
                    "service-refund" => PaymentProtocol.RefundScope,
                    "service-read" => PaymentProtocol.ReadScope,
                    _ => PaymentProtocol.CreateScope
                }) }
            : new[] { new Claim("sub", UserId.ToString()), new Claim("role", identity) };
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken("payment-tests", "payment-tests", claims,
            expires: DateTime.UtcNow.AddMinutes(5), signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Key)), SecurityAlgorithms.HmacSha256)));
    }
}
