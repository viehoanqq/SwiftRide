using System.Net;
using System.Net.Http.Json;
using Moq;
using SwiftRide.Contracts.Events;
using SwiftRide.Contracts.Payments;
using TripService.Application.DTOs;
using TripService.Application.Interfaces;
using TripService.Domain.Enums;
using ContractPaymentMethod = SwiftRide.Contracts.Payments.PaymentMethod;

namespace TripService.Tests.Api;

public class TripApiFlowTests
{
    [Fact]
    public async Task CardJourney_DropoffPublishesChosenTestToken()
    {
        using var app = new TripApiFactory();
        using var rider = app.Client(app.Rider, "Rider");
        using var driver = app.Client(app.Driver, "Driver");
        var id = await TripApiFlowTestHelper.Create(app, rider);
        await TripApiFlowTestHelper.AssertState(await rider.PostAsJsonAsync($"/trips/{id}/confirm",
            new { accept = true, paymentMethod = "CARD", cardToken = "test-card-approved" }), "FindingDriver");
        TripApiFlowTestHelper.CompleteMatch(app, id, app.Driver);
        await TripApiFlowTestHelper.AssertState(await driver.PostAsync($"/trips/{id}/driver-accept", null), "DriverAccepted");
        await TripApiFlowTestHelper.AssertState(await driver.PostAsync($"/trips/{id}/en-route", null), "EnRoute");
        await TripApiFlowTestHelper.AssertState(await driver.PostAsync($"/trips/{id}/pickup", null), "PickedUp");
        await TripApiFlowTestHelper.AssertState(await driver.PostAsync($"/trips/{id}/dropoff", null), "PaymentPending");

        var completed = Assert.Single(app.Store.Events.OfType<ProcessPayment>());
        Assert.Equal(ContractPaymentMethod.CARD, completed.PaymentMethod);
        Assert.Equal("test-card-approved", completed.CardToken);
        var detailJson = await rider.GetStringAsync($"/trips/{id}");
        Assert.DoesNotContain("cardToken", detailJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("test-card-approved", detailJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FullJourney_CreateConfirmAcceptEnRoutePickupDropoff()
    {
        using var app = new TripApiFactory();
        using var rider = app.Client(app.Rider, "Rider");
        using var driver = app.Client(app.Driver, "Driver");
        Assert.Equal(HttpStatusCode.NoContent, (await rider.GetAsync("/trips/me/current")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await driver.GetAsync("/drivers/me/current-trip")).StatusCode);
        Assert.Empty((await driver.GetFromJsonAsync<List<DriverOfferDto>>("/drivers/me/offers"))!);
        var id = await TripApiFlowTestHelper.Offer(app, rider);
        Assert.Equal(id, (await rider.GetFromJsonAsync<TripDetailDto>("/trips/me/current"))!.Id);
        var offer = Assert.Single((await driver.GetFromJsonAsync<List<DriverOfferDto>>("/drivers/me/offers"))!);
        Assert.Equal(id, offer.TripId);
        Assert.Equal(50000m, offer.Price);
        Assert.Equal(1.5, offer.DistanceToPickupKm);
        await TripApiFlowTestHelper.AssertState(await driver.PostAsync($"/trips/{id}/driver-accept", null), "DriverAccepted");
        Assert.Empty((await driver.GetFromJsonAsync<List<DriverOfferDto>>("/drivers/me/offers"))!);
        Assert.Equal(id, (await driver.GetFromJsonAsync<TripDetailDto>("/drivers/me/current-trip"))!.Id);
        await TripApiFlowTestHelper.AssertState(await driver.PostAsync($"/trips/{id}/en-route", null), "EnRoute");
        await TripApiFlowTestHelper.AssertState(await driver.PostAsync($"/trips/{id}/pickup", null), "PickedUp");
        await TripApiFlowTestHelper.AssertState(await driver.PostAsync($"/trips/{id}/dropoff", null), "PaymentPending");
        var detail = (await rider.GetFromJsonAsync<TripDetailDto>($"/trips/{id}"))!;
        Assert.Equal(new[] { "Requested", "Quoted", "FindingDriver", "DriverOffered", "DriverAccepted", "EnRoute", "PickedUp", "DroppedOff", "PaymentPending" },
            detail.History.Select(h => h.To));
        Assert.Null(detail.History[0].From);
        for (var i = 1; i < detail.History.Count; i++) Assert.Equal(detail.History[i - 1].To, detail.History[i].From);
        Assert.Equal(app.Driver, detail.Driver!.Id);
        var accepted = Assert.Single(app.Store.Events.OfType<TripAccepted>());
        var completed = Assert.Single(app.Store.Events.OfType<ProcessPayment>());
        Assert.Equal(id, accepted.TripId);
        Assert.Equal(id, completed.TripId);
        Assert.Equal(app.Rider, completed.RiderId);
        Assert.Equal(app.Driver, completed.DriverId);
        Assert.Equal(50000m, completed.Amount);
        Assert.Equal(ContractPaymentMethod.WALLET, completed.PaymentMethod);
        app.PaymentClient.Verify(p => p.CreateAsync(It.IsAny<CreatePaymentRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        app.StatusClient.Verify(c => c.SetTripStatusAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<DriverAvailabilityStatus>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Equal(id, (await driver.GetFromJsonAsync<TripDetailDto>("/drivers/me/current-trip"))!.Id);
        Assert.Equal(id, (await rider.GetFromJsonAsync<TripDetailDto>("/trips/me/current"))!.Id);
    }

    [Fact]
    public async Task Reject_ExcludesPreviousDriver_ThenFailsAtMaxAttempts()
    {
        using var app = new TripApiFactory();
        using var rider = app.Client(app.Rider, "Rider");
        using var driver = app.Client(app.Driver, "Driver");
        using var second = app.Client(app.SecondDriver, "Driver");
        var id = await TripApiFlowTestHelper.Offer(app, rider);
        var count = app.Store.Committed[id].History.Count;
        await TripApiFlowTestHelper.AssertState(await driver.PostAsync($"/trips/{id}/driver-reject", null), "FindingDriver");
        var request = app.Store.Events.OfType<MatchRequested>().Single(x => x.TripId == id && x.AttemptNo == 2);
        Assert.Contains(app.Driver, request.ExcludeDriverIds);
        Assert.Equal(count + 1, app.Store.Committed[id].History.Count);
        TripApiFlowTestHelper.CompleteMatch(app, id, app.SecondDriver);
        Assert.Empty((await driver.GetFromJsonAsync<List<DriverOfferDto>>("/drivers/me/offers"))!);
        Assert.Single((await second.GetFromJsonAsync<List<DriverOfferDto>>("/drivers/me/offers"))!);
        await TripApiFlowTestHelper.AssertState(await second.PostAsync($"/trips/{id}/driver-reject", null), "Failed");
        Assert.All(app.Store.Committed[id].Offers, o => Assert.Equal(OfferStatus.Rejected, o.Status));
        app.Matching.Verify(c => c.MatchAsync(It.IsAny<MatchDriverRequest>()), Times.Never);
        app.StatusClient.Verify(c => c.SetTripStatusAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<DriverAvailabilityStatus>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Reject_QueuesReplacementWithoutCallingHttp()
    {
        using var app = new TripApiFactory();
        using var rider = app.Client(app.Rider, "Rider");
        using var driver = app.Client(app.Driver, "Driver");
        var id = await TripApiFlowTestHelper.Offer(app, rider);
        app.Matching.Setup(c => c.MatchAsync(It.IsAny<MatchDriverRequest>())).ReturnsAsync((MatchDriverResult?)null);
        await TripApiFlowTestHelper.AssertState(await driver.PostAsync($"/trips/{id}/driver-reject", null), "FindingDriver");
        Assert.Equal(TripStatus.FindingDriver, app.Store.Committed[id].Status);
        Assert.Single(app.Store.Events.OfType<MatchRequested>(), x => x.AttemptNo == 2);
        Assert.All(app.Store.Committed[id].Offers, o => Assert.Equal(OfferStatus.Rejected, o.Status));
        app.Matching.Verify(c => c.MatchAsync(It.IsAny<MatchDriverRequest>()), Times.Never);
    }

    [Fact]
    public async Task RiderDeclinesQuote_CancelsWithoutMatching()
    {
        using var app = new TripApiFactory();
        using var rider = app.Client(app.Rider, "Rider");
        var id = await TripApiFlowTestHelper.Create(app, rider);
        await TripApiFlowTestHelper.AssertState(await rider.PostAsJsonAsync($"/trips/{id}/confirm", new { accept = false }), "Cancelled");
        Assert.Equal(HttpStatusCode.NoContent, (await rider.GetAsync("/trips/me/current")).StatusCode);
        app.Matching.Verify(c => c.MatchAsync(It.IsAny<MatchDriverRequest>()), Times.Never);
    }
}
