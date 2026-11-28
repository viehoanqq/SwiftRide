using Moq;
using TripService.Application.Interfaces;
using TripService.Application.Services;
using TripService.Domain.Entities;
using TripService.Domain.Enums;

namespace TripService.Tests.Services;

public class TripDriverWorkflowTests
{
    private readonly Mock<ITripRepository> repository = new();
    private TripAppService Service => new(repository.Object, Mock.Of<IDriverStatusClient>());

    internal static Trip OfferedTrip(Guid driverId, Guid? riderId = null)
    {
        var trip = Trip.Create(riderId ?? Guid.NewGuid(), new TripLocation
        {
            PickupLat = 10.77m, PickupLng = 106.69m, PickupAddress = "Pickup",
            DropoffLat = 10.78m, DropoffLng = 106.70m, DropoffAddress = "Dropoff"
        });
        trip.MarkQuoted(new TripFare
        {
            QuoteId = Guid.NewGuid().ToString(), Price = 50000m,
            DistanceKm = 5, DurationMin = 10, Strategy = "Standard",
            Status = FareStatus.Pending, QuotedAt = DateTime.UtcNow
        });
        trip.Confirm(PaymentMethod.Wallet);
        trip.OfferDriver(driverId, 1, 1.5);
        return trip;
    }

    [Fact]
    public async Task GetOffers_MapsOnlyRequestedDriversPendingOffer()
    {
        var oldDriver = Guid.NewGuid();
        var driver = Guid.NewGuid();
        var trip = OfferedTrip(oldDriver);
        trip.RejectOffer(oldDriver);
        var offer = trip.OfferDriver(driver, 2, 2.5);
        // SQL Server materializes datetime2 as Unspecified; the API must still report UTC.
        offer.CreatedAt = new DateTime(2026, 11, 9, 12, 0, 0, DateTimeKind.Unspecified);
        using var cts = new CancellationTokenSource();
        repository.Setup(r => r.GetTripsWithPendingOffersForDriverAsync(driver, cts.Token))
            .ReturnsAsync(new[] { trip });

        var result = Assert.Single(await Service.GetOffersAsync(driver, cts.Token));

        Assert.Equal(offer.Id, result.OfferId);
        Assert.Equal(trip.Id, result.TripId);
        Assert.Equal(50000m, result.Price);
        Assert.Equal(2.5, result.DistanceToPickupKm);
        Assert.Equal("Pickup", result.Pickup.Address);
        Assert.Equal("Dropoff", result.Dropoff.Address);
        Assert.Equal(TimeSpan.Zero, result.CreatedAt.Offset);
        repository.Verify(r => r.SaveChangesAsync(), Times.Never);
    }

    [Fact]
    public async Task GetOffers_NoOffers_ReturnsEmpty()
    {
        var driver = Guid.NewGuid();
        repository.Setup(r => r.GetTripsWithPendingOffersForDriverAsync(driver, default))
            .ReturnsAsync(Array.Empty<Trip>());
        Assert.Empty(await Service.GetOffersAsync(driver, default));
    }

    [Fact]
    public async Task GetCurrentTrip_MapsAcceptedDriver()
    {
        var driver = Guid.NewGuid();
        var trip = OfferedTrip(driver);
        trip.Offers[0].DriverName = "Driver Test";
        trip.AcceptOffer(driver);
        repository.Setup(r => r.GetActiveByDriverAsync(driver, default)).ReturnsAsync(trip);

        var result = await Service.GetCurrentTripAsync(driver, default);

        Assert.NotNull(result);
        Assert.Equal(trip.Id, result.Id);
        Assert.Equal("DriverAccepted", result.Status);
        Assert.Equal(driver, result.Driver!.Id);
        Assert.Equal("Driver Test", result.Driver.Name);
    }

    [Fact]
    public async Task GetCurrentTrip_NoTrip_ReturnsNull() =>
        Assert.Null(await Service.GetCurrentTripAsync(Guid.NewGuid(), default));
}
