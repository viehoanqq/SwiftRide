using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using TripService.Application.DTOs;

namespace TripService.Tests.Api;

public class TripApiAuthorizationTests
{
    public static IEnumerable<object[]> Routes()
    {
        yield return new object[] { "POST", "/trips", "Rider" };
        yield return new object[] { "GET", "/trips/me/current", "Rider" };
        yield return new object[] { "POST", "/trips/{id}/confirm", "Rider" };
        yield return new object[] { "GET", "/trips/{id}", "Either" };
        yield return new object[] { "GET", "/drivers/me/offers", "Driver" };
        yield return new object[] { "GET", "/drivers/me/current-trip", "Driver" };
        foreach (var action in new[] { "driver-accept", "driver-reject", "en-route", "pickup", "dropoff" })
            yield return new object[] { "POST", "/trips/{id}/" + action, "Driver" };
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task EveryRoute_RequiresAuthenticationAndCorrectRole(string method, string path, string role)
    {
        using var app = new TripApiFactory();
        path = path.Replace("{id}", Guid.NewGuid().ToString());
        using var anonymous = app.CreateClient();
        await TripApiFlowTestHelper.Error(await anonymous.SendAsync(new HttpRequestMessage(new HttpMethod(method), path)), HttpStatusCode.Unauthorized, "UNAUTHORIZED");
        if (role == "Either") return;
        using var wrongRole = app.Client(Guid.NewGuid(), role == "Driver" ? "Rider" : "Driver");
        await TripApiFlowTestHelper.Error(await wrongRole.SendAsync(new HttpRequestMessage(new HttpMethod(method), path)), HttpStatusCode.Forbidden, "FORBIDDEN");
    }

    [Theory]
    [InlineData("driver-accept")]
    [InlineData("driver-reject")]
    [InlineData("en-route")]
    [InlineData("pickup")]
    [InlineData("dropoff")]
    public async Task DriverAction_MissingTrip404_AndUnassignedDriver403(string action)
    {
        using var app = new TripApiFactory();
        using var driver = app.Client(app.SecondDriver, "Driver");
        await TripApiFlowTestHelper.Error(await driver.PostAsync($"/trips/{Guid.NewGuid()}/{action}", null), HttpStatusCode.NotFound, "TRIP_NOT_FOUND");
        using var rider = app.Client(app.Rider, "Rider");
        var id = await TripApiFlowTestHelper.Offer(app, rider);
        await TripApiFlowTestHelper.Error(await driver.PostAsync($"/trips/{id}/{action}", null), HttpStatusCode.Forbidden, "FORBIDDEN");
    }

    [Theory]
    [InlineData("driver-accept")]
    [InlineData("driver-reject")]
    [InlineData("pickup")]
    [InlineData("dropoff")]
    public async Task InvalidActionAfterAccept_Returns409WithoutMutation(string action)
    {
        using var app = new TripApiFactory();
        using var rider = app.Client(app.Rider, "Rider");
        using var driver = app.Client(app.Driver, "Driver");
        var id = await TripApiFlowTestHelper.Offer(app, rider);
        await TripApiFlowTestHelper.AssertState(await driver.PostAsync($"/trips/{id}/driver-accept", null), "DriverAccepted");
        var before = JsonSerializer.Serialize(app.Store.Committed[id]);
        await TripApiFlowTestHelper.Error(await driver.PostAsync($"/trips/{id}/{action}", null), HttpStatusCode.Conflict, "INVALID_TRIP_STATE");
        Assert.Equal(before, JsonSerializer.Serialize(app.Store.Committed[id]));
    }

    [Fact]
    public async Task ValidationOwnershipAndDuplicateTrip_AreRejected()
    {
        using var app = new TripApiFactory();
        using var rider = app.Client(app.Rider, "Rider");
        using var stranger = app.Client(Guid.NewGuid(), "Rider");
        using var otherDriver = app.Client(app.SecondDriver, "Driver");
        var invalid = TripApiFlowTestHelper.Request with { Pickup = new LocationDto(100, 106, "Invalid") };
        await TripApiFlowTestHelper.Error(await rider.PostAsJsonAsync("/trips", invalid), HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        Assert.Equal(HttpStatusCode.BadRequest, (await rider.PostAsync("/trips", new StringContent("{", System.Text.Encoding.UTF8, "application/json"))).StatusCode);
        var id = await TripApiFlowTestHelper.Create(app, rider);
        await TripApiFlowTestHelper.Error(await rider.PostAsJsonAsync("/trips", TripApiFlowTestHelper.Request), HttpStatusCode.Conflict, "ACTIVE_TRIP_EXISTS");
        await TripApiFlowTestHelper.Error(await rider.PostAsJsonAsync($"/trips/{id}/confirm", new { accept = true, paymentMethod = "CASH" }), HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        await TripApiFlowTestHelper.Error(await stranger.PostAsJsonAsync($"/trips/{id}/confirm", new { accept = false }), HttpStatusCode.Forbidden, "FORBIDDEN");
        await TripApiFlowTestHelper.Error(await stranger.GetAsync($"/trips/{id}"), HttpStatusCode.Forbidden, "FORBIDDEN");
        await TripApiFlowTestHelper.Error(await otherDriver.GetAsync($"/trips/{id}"), HttpStatusCode.Forbidden, "FORBIDDEN");
        await TripApiFlowTestHelper.Error(await rider.GetAsync($"/trips/{Guid.NewGuid()}"), HttpStatusCode.NotFound, "TRIP_NOT_FOUND");
    }

    [Fact]
    public async Task InvalidExpiredAndMalformedSubjectTokens_Return401()
    {
        using var app = new TripApiFactory();
        using var invalid = app.CreateClient();
        invalid.DefaultRequestHeaders.Authorization = new("Bearer", "invalid");
        await TripApiFlowTestHelper.Error(await invalid.GetAsync("/drivers/me/offers"), HttpStatusCode.Unauthorized, "TOKEN_INVALID");
        using var expired = app.Client(app.Driver, "Driver", DateTime.UtcNow.AddMinutes(-5));
        await TripApiFlowTestHelper.Error(await expired.GetAsync("/drivers/me/offers"), HttpStatusCode.Unauthorized, "TOKEN_EXPIRED");
        using var badSubject = app.Client(app.Driver, "Driver", subject: "not-a-guid");
        await TripApiFlowTestHelper.Error(await badSubject.GetAsync("/drivers/me/offers"), HttpStatusCode.Unauthorized, "INVALID_TOKEN_SUBJECT");
    }
}
