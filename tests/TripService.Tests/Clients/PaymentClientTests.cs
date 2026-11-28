using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using Moq;
using Moq.Protected;
using SwiftRide.Contracts.Payments;
using TripService.Application.Exceptions;
using TripService.Infrastructure.Clients;

namespace TripService.Tests.Clients;

public class PaymentClientTests
{
    [Fact]
    public async Task GetRefundByKeyAsync_UsesInternalReceiptEndpoint()
    {
        var paymentId = Guid.NewGuid();
        var handlerMock = new Mock<HttpMessageHandler>();
        handlerMock.Protected().Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage request, CancellationToken _) =>
            {
                Assert.Equal("/payments/refunds/by-key/refund-key", request.RequestUri!.AbsolutePath);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new RefundReceiptStatusResponse(paymentId,
                        "APPROVED_CUSTOMER_REFUND", PaymentState.REFUNDED))
                };
            });
        var receipt = await CreateClient(handlerMock).GetRefundByKeyAsync(
            "refund-key", CancellationToken.None);
        Assert.Equal(paymentId, receipt!.PaymentId);
    }

    private static PaymentClient CreateClient(Mock<HttpMessageHandler> handlerMock)
    {
        var httpClient = new HttpClient(handlerMock.Object)
        {
            BaseAddress = new Uri("http://localhost:5003")
        };
        return new PaymentClient(httpClient);
    }

    [Fact]
    public async Task GetByTripAsync_ReturnsNullOnlyOn404_AndReturnsDetailOn200()
    {
        var tripId = Guid.NewGuid();
        var detail = new PaymentDetailResponse(
            Guid.NewGuid(),
            tripId,
            50000m,
            PaymentMethod.WALLET,
            PaymentState.SUCCEEDED,
            1,
            null,
            40000m,
            10000m);

        var handlerMock = new Mock<HttpMessageHandler>();
        handlerMock.Protected()
            .SetupSequence<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.NotFound))
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(detail)
            });

        var client = CreateClient(handlerMock);

        Assert.Null(await client.GetByTripAsync(tripId, CancellationToken.None));

        var result = await client.GetByTripAsync(tripId, CancellationToken.None);
        Assert.NotNull(result);
        Assert.Equal(detail.Id, result.Id);
        Assert.Equal(PaymentState.SUCCEEDED, result.Status);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task GetByTripAsync_DoesNotConvertNon404ErrorsToNull(HttpStatusCode statusCode)
    {
        var handlerMock = new Mock<HttpMessageHandler>();
        handlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(statusCode));

        var client = CreateClient(handlerMock);
        var ex = await Assert.ThrowsAsync<DownstreamException>(() =>
            client.GetByTripAsync(Guid.NewGuid(), CancellationToken.None));

        Assert.Equal(502, ex.StatusCode);
        Assert.Equal(PaymentErrorCodes.PaymentUnavailable, ex.Code);
    }

    [Fact]
    public async Task ServiceAuthorizationHandler_EmitsRequiredReadScope()
    {
        const string signingKey = "test-signing-key-with-more-than-32-characters-12345";
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = "swiftride-trip-service",
                ["Jwt:Audience"] = "swiftride",
                ["Jwt:Key"] = signingKey
            })
            .Build();

        HttpRequestMessage? captured = null;
        var innerMock = new Mock<HttpMessageHandler>();
        innerMock.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Callback<HttpRequestMessage, CancellationToken>((req, _) => captured = req)
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK));

        var handler = new ServiceAuthorizationHandler(config) { InnerHandler = innerMock.Object };
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5003") };
        await httpClient.GetAsync("/payments/by-trip/" + Guid.NewGuid());

        Assert.NotNull(captured);
        Assert.Equal("Bearer", captured.Headers.Authorization?.Scheme);
        var tokenHandler = new JwtSecurityTokenHandler { MapInboundClaims = false };
        var principal = tokenHandler.ValidateToken(
            captured.Headers.Authorization!.Parameter!,
            new TokenValidationParameters
            {
                ValidIssuer = "swiftride-trip-service",
                ValidAudience = "swiftride",
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
                ValidateLifetime = true
            },
            out _);

        Assert.Equal(PaymentProtocol.ServiceSubject, principal.FindFirstValue("sub"));
        var scopes = principal.FindAll("scope").Select(c => c.Value).ToList();
        Assert.Equal([PaymentProtocol.ReadScope], scopes);
    }
}
