using Microsoft.EntityFrameworkCore;
using Moq;
using SwiftRide.Contracts.Events;
using TripService.Application.Exceptions;
using TripService.Application.Interfaces;
using TripService.Application.Services;
using TripService.Domain.Entities;
using TripService.Domain.Enums;
using TripService.Domain.Exceptions;

namespace TripService.Tests.Services;

public class TripDriverAcceptTests
{
    private readonly Mock<ITripRepository> repository = new();
    private TripAppService Service => new(repository.Object, Mock.Of<IDriverStatusClient>());

    [Fact]
    public async Task Accept_ValidOffer_SavesOnceWithOfferTripAndHistoryUpdated()
    {
        var driver = Guid.NewGuid();
        var trip = TripDriverWorkflowTests.OfferedTrip(driver);
        var count = trip.History.Count;
        repository.Setup(r => r.GetByIdAsync(trip.Id)).ReturnsAsync(trip);
        repository.Setup(r => r.SaveChangesAsync()).Callback(() =>
        {
            Assert.Equal(TripStatus.DriverAccepted, trip.Status);
            Assert.Equal(OfferStatus.Accepted, trip.Offers[0].Status);
            Assert.NotNull(trip.Offers[0].RespondedAt);
            Assert.Equal(count + 1, trip.History.Count);
        }).Returns(Task.CompletedTask);

        var response = await Service.AcceptOfferAsync(trip.Id, driver, default);

        Assert.Equal("DriverAccepted", response.Status);
        repository.Verify(r => r.AddOutboxEvent(It.Is<TripAccepted>(e =>
            e.TripId == trip.Id && e.DriverId == driver && e.CorrelationId == trip.Id && e.EventId != Guid.Empty)), Times.Once);
        repository.Verify(r => r.SaveChangesAsync(), Times.Once);
        repository.Verify(r => r.AddOffer(It.IsAny<TripDriverOffer>()), Times.Never);
    }

    [Fact]
    public async Task Accept_MissingTrip_ThrowsNotFoundWithoutSaving()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => Service.AcceptOfferAsync(Guid.NewGuid(), Guid.NewGuid(), default));
        repository.Verify(r => r.SaveChangesAsync(), Times.Never);
    }

    [Fact]
    public async Task Accept_WrongDriver_ThrowsForbiddenWithoutSaving()
    {
        var trip = TripDriverWorkflowTests.OfferedTrip(Guid.NewGuid());
        repository.Setup(r => r.GetByIdAsync(trip.Id)).ReturnsAsync(trip);
        await Assert.ThrowsAsync<ForbiddenException>(() => Service.AcceptOfferAsync(trip.Id, Guid.NewGuid(), default));
        Assert.Equal(OfferStatus.Pending, trip.Offers[0].Status);
        repository.Verify(r => r.SaveChangesAsync(), Times.Never);
    }

    [Fact]
    public async Task Accept_RejectedOffer_ThrowsInvalidStateWithoutSaving()
    {
        var driver = Guid.NewGuid();
        var trip = TripDriverWorkflowTests.OfferedTrip(driver);
        trip.RejectOffer(driver);
        repository.Setup(r => r.GetByIdAsync(trip.Id)).ReturnsAsync(trip);
        await Assert.ThrowsAsync<InvalidTripStateException>(() => Service.AcceptOfferAsync(trip.Id, driver, default));
        repository.Verify(r => r.SaveChangesAsync(), Times.Never);
    }

    [Fact]
    public async Task Accept_ConcurrencyConflict_PropagatesWithoutRetry()
    {
        var driver = Guid.NewGuid();
        var trip = TripDriverWorkflowTests.OfferedTrip(driver);
        repository.Setup(r => r.GetByIdAsync(trip.Id)).ReturnsAsync(trip);
        repository.Setup(r => r.SaveChangesAsync()).ThrowsAsync(new DbUpdateConcurrencyException());
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => Service.AcceptOfferAsync(trip.Id, driver, default));
        repository.Verify(r => r.SaveChangesAsync(), Times.Once);
    }

    [Fact]
    public async Task Accept_CancelledRequest_DoesNotReadOrSave()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service.AcceptOfferAsync(Guid.NewGuid(), Guid.NewGuid(), new CancellationToken(true)));
        repository.VerifyNoOtherCalls();
    }
}
