using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using TripService.Application.DTOs;
using TripService.Domain.Enums;

namespace TripService.Tests.Api;

internal static class TripApiFlowTestHelper
{
    public static CreateTripRequest Request => new(
        new LocationDto(10.77, 106.69, "Pickup"), new LocationDto(10.78, 106.70, "Dropoff"));

    public static async Task<Guid> Create(TripApiFactory app, HttpClient rider)
    {
        using var response = await rider.PostAsJsonAsync("/trips", Request);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<CreateTripResponse>())!;
        Assert.EndsWith($"/trips/{body.TripId}", response.Headers.Location!.ToString());
        Assert.Equal("Requested", body.Status);
        Assert.Null(body.Price);
        app.Store.Committed[body.TripId].MarkQuoted(new TripService.Domain.Entities.TripFare
        {
            QuoteId = "quote-test", Price = 50000m, DistanceKm = 5, DurationMin = 10,
            Strategy = "Standard", Status = FareStatus.Pending, QuotedAt = DateTime.UtcNow
        });
        return body.TripId;
    }

    public static async Task<Guid> Offer(TripApiFactory factory, HttpClient rider)
    {
        var id = await Create(factory, rider);
        using var response = await rider.PostAsJsonAsync($"/trips/{id}/confirm", new { accept = true, paymentMethod = "WALLET" });
        await AssertState(response, "FindingDriver");
        CompleteMatch(factory, id, factory.Driver);
        return id;
    }

    public static void CompleteMatch(TripApiFactory app, Guid id, Guid driver)
    {
        var trip = app.Store.Committed[id];
        Assert.Equal(TripStatus.FindingDriver, trip.Status);
        var offer = trip.OfferDriver(driver, trip.Offers.Count + 1, 1.5);
        offer.DriverName = "Driver";
    }

    public static async Task<Guid> AdvanceToPickedUp(TripApiFactory app, HttpClient rider, HttpClient driver)
    {
        var id = await Offer(app, rider);
        await AssertState(await driver.PostAsync($"/trips/{id}/driver-accept", null), "DriverAccepted");
        await AssertState(await driver.PostAsync($"/trips/{id}/en-route", null), "EnRoute");
        await AssertState(await driver.PostAsync($"/trips/{id}/pickup", null), "PickedUp");
        return id;
    }

    public static async Task AssertState(HttpResponseMessage response, string status)
    {
        Assert.Equal(status == "FindingDriver" ? HttpStatusCode.Accepted : HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(status, json.RootElement.GetProperty("status").GetString());
    }

    public static async Task Error(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
    }
}
