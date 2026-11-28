using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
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
using SwiftRide.Contracts.Payments;
using TripService.Application.DTOs;
using TripService.Application.Interfaces;
using TripService.Application.Sagas;

namespace TripService.Tests.Api;

public sealed class TripApiFactory : WebApplicationFactory<Program>
{
    private const string Key = "test-only-signing-key-not-used-by-real-services-123456789";
    public Guid Rider { get; } = Guid.NewGuid();
    public Guid Driver { get; } = Guid.NewGuid();
    public Guid SecondDriver { get; } = Guid.NewGuid();
    public Mock<IMatchingClient> Matching { get; } = new();
    public Mock<IDriverStatusClient> StatusClient { get; } = new();
    public Mock<IPaymentClient> PaymentClient { get; } = new();
    public TripStore Store { get; } = new();

    public TripApiFactory()
    {
        PaymentClient.Setup(p => p.GetRiderBalanceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => new WalletBalanceResponse(id, 100000m));
        Matching.Setup(m => m.GetQuoteAsync(It.IsAny<Guid>(), It.IsAny<GeoPointDto>(), It.IsAny<GeoPointDto>()))
            .ReturnsAsync(new QuoteResult("quote-test", 5, 10, "Standard", 50000m));
        Matching.Setup(m => m.MatchAsync(It.IsAny<MatchDriverRequest>()))
            .ReturnsAsync(new MatchDriverResult(Driver.ToString(), "Driver", "Available", 1.5,
                new GeoPointDto(10.77, 106.69)));
        StatusClient.Setup(m => m.SetTripStatusAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<DriverAvailabilityStatus>(),
            It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        PaymentClient.Setup(p => p.CreateAsync(It.IsAny<CreatePaymentRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CreatePaymentResponse(Guid.NewGuid(), PaymentState.SUCCEEDED));
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "trip-api-tests", ["Jwt:Audience"] = "trip-api-tests",
            ["Jwt:Key"] = Key, ["Trip:MaxOfferAttempts"] = "2"
        }));
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ITripRepository>();
            services.RemoveAll<IPaymentSagaRepository>();
            services.RemoveAll<IMatchingClient>();
            services.RemoveAll<IDriverStatusClient>();
            services.RemoveAll<IPaymentClient>();
            services.AddSingleton(Store);
            services.AddScoped<ITripRepository, MemoryTripRepository>();
            services.AddScoped<IPaymentSagaRepository, MemoryPaymentSagaRepository>();
            services.AddSingleton(Matching.Object);
            services.AddSingleton(StatusClient.Object);
            services.AddSingleton(PaymentClient.Object);
        });
    }

    public HttpClient Client(Guid userId, string role, DateTime? expires = null, string? subject = null)
    {
        var client = CreateClient();
        var token = new JwtSecurityToken("trip-api-tests", "trip-api-tests",
            new[] { new Claim("sub", subject ?? userId.ToString()), new Claim("role", role) },
            expires: expires ?? DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Key)),
                SecurityAlgorithms.HmacSha256));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            new JwtSecurityTokenHandler().WriteToken(token));
        return client;
    }
}
