using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Moq;
using Moq.Protected;
using TripService.Application.DTOs;
using TripService.Application.Exceptions;

namespace TripService.Tests.Clients;

public class MatchingClientQuoteTests
{
    [Fact]
    public async Task GetQuoteAsync_ShouldReturnQuoteResult_WhenResponseIs200Ok()
    {
        var tripId = Guid.NewGuid();
        var pickup = new GeoPointDto(10.7725, 10.6980);
        var dropoff = new GeoPointDto(10.7750, 10.7000);
        var expectedQuote = new QuoteResult("quote-123", 2.5, 8.0, "Standard", 35000m);
        var client = MatchingClientTestHelper.CreateClient(
            MatchingClientTestHelper.MockJson(HttpStatusCode.OK, expectedQuote));

        var result = await client.GetQuoteAsync(tripId, pickup, dropoff);

        Assert.NotNull(result);
        Assert.Equal("quote-123", result.QuoteId);
        Assert.Equal(35000m, result.Price);
        Assert.Equal(2.5, result.DistanceKm);
    }

    [Fact]
    public async Task GetQuoteAsync_ShouldReturnNull_WhenResponseIs404NotFound()
    {
        var client = MatchingClientTestHelper.CreateClient(
            MatchingClientTestHelper.MockJson(HttpStatusCode.NotFound, new { code = "NO_DRIVER_AVAILABLE" }));

        var result = await client.GetQuoteAsync(Guid.NewGuid(), new GeoPointDto(10.7725, 10.6980), new GeoPointDto(10.7750, 10.7000));

        Assert.Null(result);
    }

    [Fact]
    public async Task GetQuoteAsync_ShouldForwardAuthorizationHeader_WhenPresent()
    {
        var accessor = new Mock<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Authorization = "Bearer my-jwt-token";
        accessor.Setup(a => a.HttpContext).Returns(httpContext);

        HttpRequestMessage? capturedRequest = null;
        var handlerMock = MatchingClientTestHelper.MockHandler(req =>
        {
            capturedRequest = req;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new QuoteResult("quote-auth", 3.0, 10.0, "Standard", 40000m))
            };
        });
        var client = MatchingClientTestHelper.CreateClient(handlerMock, accessor);

        var result = await client.GetQuoteAsync(Guid.NewGuid(), new GeoPointDto(10.7725, 10.6980), new GeoPointDto(10.7750, 10.7000));

        Assert.NotNull(result);
        Assert.NotNull(capturedRequest);
        Assert.Equal("Bearer", capturedRequest.Headers.Authorization?.Scheme);
        Assert.Equal("my-jwt-token", capturedRequest.Headers.Authorization?.Parameter);
    }

    [Fact]
    public async Task GetQuoteAsync_ShouldNotRetry_WhenTransient500Occurs()
    {
        var attempts = 0;
        var handlerMock = MatchingClientTestHelper.MockHandler(_ =>
        {
            attempts++;
            return attempts == 1
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new QuoteResult("quote-retry", 1.5, 5.0, "Standard", 25000m))
                };
        });
        var client = MatchingClientTestHelper.CreateClient(handlerMock);

        await Assert.ThrowsAsync<DownstreamException>(() =>
            client.GetQuoteAsync(Guid.NewGuid(), new GeoPointDto(10.7725, 10.6980), new GeoPointDto(10.7750, 10.7000)));
        Assert.Equal(1, attempts);
    }
}
