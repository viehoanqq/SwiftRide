using System.Text.Json;
using TripService.Domain.Entities;
using TripService.Domain.Enums;
using TripService.Domain.Exceptions;

namespace TripService.Tests.Domain;

public class TripDriverDropoffStateTests
{
    [Fact]
    public void AcceptThenEnRouteThenPickup_EachActionAddsOneHistory()
    {
        var (trip, driverId) = TripDriverStateTests.CreateOfferedTrip();
        var count = trip.History.Count;

        trip.AcceptOffer(driverId);
        TripDriverStateTests.AssertTransition(trip, count, TripStatus.DriverOffered, TripStatus.DriverAccepted);

        trip.MarkEnRoute();
        TripDriverStateTests.AssertTransition(trip, count + 1, TripStatus.DriverAccepted, TripStatus.EnRoute);

        trip.MarkPickedUp();
        TripDriverStateTests.AssertTransition(trip, count + 2, TripStatus.EnRoute, TripStatus.PickedUp);
        Assert.Equal(OfferStatus.Accepted, Assert.Single(trip.Offers).Status);
    }

    [Fact]
    public void MarkPickedUp_BeforeEnRoute_ThrowsWithoutChangingTrip()
    {
        var (trip, driverId) = TripDriverStateTests.CreateOfferedTrip();
        trip.AcceptOffer(driverId);
        var before = TripDriverStateTests.Snapshot(trip);

        Assert.Throws<InvalidTripStateException>(() => trip.MarkPickedUp());
        Assert.Equal(before, TripDriverStateTests.Snapshot(trip));
    }

    [Fact]
    public void MarkDroppedOff_WhenPickedUp_AddsTwoOrderedHistoryEntries()
    {
        var trip = CreatePickedUpTrip();
        var count = trip.History.Count;
        var previousHistory = JsonSerializer.Serialize(trip.History);
        var offers = JsonSerializer.Serialize(trip.Offers);

        trip.MarkDroppedOff();

        Assert.Equal(TripStatus.PaymentPending, trip.Status);
        Assert.Equal(count + 2, trip.History.Count);
        Assert.Equal(previousHistory, JsonSerializer.Serialize(trip.History.Take(count).ToList()));
        Assert.Collection(trip.History.Skip(count),
            entry => TripDriverStateTests.AssertHistory(entry, trip.Id, TripStatus.PickedUp, TripStatus.DroppedOff),
            entry => TripDriverStateTests.AssertHistory(entry, trip.Id, TripStatus.DroppedOff, TripStatus.PaymentPending));
        Assert.True(trip.History[^2].CreatedAt <= trip.History[^1].CreatedAt);
        Assert.Equal(trip.History[^1].CreatedAt, trip.UpdatedAt);
        Assert.Equal(offers, JsonSerializer.Serialize(trip.Offers));
    }

    [Fact]
    public void MarkDroppedOff_Twice_SecondCallThrowsWithoutChangingTrip()
    {
        var trip = CreatePickedUpTrip();
        trip.MarkDroppedOff();
        var before = TripDriverStateTests.Snapshot(trip);

        Assert.Throws<InvalidTripStateException>(() => trip.MarkDroppedOff());
        Assert.Equal(before, TripDriverStateTests.Snapshot(trip));
    }

    private static Trip CreatePickedUpTrip()
    {
        var (trip, driverId) = TripDriverStateTests.CreateOfferedTrip();
        trip.AcceptOffer(driverId);
        trip.MarkEnRoute();
        trip.MarkPickedUp();
        return trip;
    }
}
