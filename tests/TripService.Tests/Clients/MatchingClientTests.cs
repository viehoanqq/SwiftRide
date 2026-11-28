using System.Net;
using System.Net.Http.Json;
using TripService.Application.DTOs;
using TripService.Application.Exceptions;

namespace TripService.Tests.Clients;

public class MatchingClientTests
{
    [Fact]
    public async Task GetQuoteAsync_ShouldThrow_WhenAllRetriesFailWith500()
    {
        var client = MatchingClientTestHelper.CreateClient(
            MatchingClientTestHelper.MockHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        await Assert.ThrowsAnyAsync<DownstreamException>(() =>
            client.GetQuoteAsync(Guid.NewGuid(), new GeoPointDto(10.7725, 10.6980), new GeoPointDto(10.7750, 10.7000)));
    }

    [Fact]
    public async Task GetQuoteAsync_ShouldNotRetry_WhenResponseIsBadRequest()
    {
        var attempts = 0;
        var client = MatchingClientTestHelper.CreateClient(
            MatchingClientTestHelper.MockHandler(_ => { attempts++; return new HttpResponseMessage(HttpStatusCode.BadRequest); }));

        await Assert.ThrowsAsync<DownstreamException>(() =>
            client.GetQuoteAsync(Guid.NewGuid(), new GeoPointDto(10, 10), new GeoPointDto(11, 11)));
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task GetQuoteAsync_ShouldThrow_WhenSuccessfulResponseHasNoBody()
    {
        var client = MatchingClientTestHelper.CreateClient(
            MatchingClientTestHelper.MockHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)));

        await Assert.ThrowsAsync<DownstreamException>(() =>
            client.GetQuoteAsync(Guid.NewGuid(), new GeoPointDto(10, 10), new GeoPointDto(11, 11)));
    }

    [Fact]
    public async Task MatchAsync_ShouldPostRequestAndReturnDriver_WhenMatchingFindsOne()
    {
        var driverId = Guid.NewGuid();
        var expectedDriver = new MatchDriverResult(driverId.ToString(), "Driver One", "Available", 1.25, new GeoPointDto(10.77, 106.69));
        HttpRequestMessage? capturedRequest = null;
        var handlerMock = MatchingClientTestHelper.MockHandler(req =>
        {
            capturedRequest = req;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(expectedDriver) };
        });
        var client = MatchingClientTestHelper.CreateClient(handlerMock);

        var result = await client.MatchAsync(new MatchDriverRequest(10.77, 106.69));

        Assert.NotNull(result);
        Assert.Equal(driverId.ToString(), result.DriverId);
        Assert.Equal("Driver One", result.Name);
        Assert.Equal("/match", capturedRequest!.RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task MatchAsync_ShouldReturnNull_WhenMatchingReturnsNotFound()
    {
        var client = MatchingClientTestHelper.CreateClient(
            MatchingClientTestHelper.MockJson(HttpStatusCode.NotFound, new { code = "NO_DRIVER_AVAILABLE" }));

        var result = await client.MatchAsync(new MatchDriverRequest(10.77, 106.69));

        Assert.Null(result);
    }
}
