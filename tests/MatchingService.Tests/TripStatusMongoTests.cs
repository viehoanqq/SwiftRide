using MatchingService.Domain.Enums;
using MatchingService.Infrastructure.Repositories;
using MongoDB.Driver;
using SwiftRide.Contracts.Events;

namespace MatchingService.Tests;

public class TripStatusMongoTests
{
    [MongoStatusFact]
    public async Task LifecycleEvents_IgnoreDuplicatesAndOldCloseWithoutReleasingNewTrip()
    {
        var (url, name, context) = MongoStatusTestHelper.CreateContext("swiftride_lifecycle_test_");
        var handler = MongoStatusTestHelper.CreateHandler(context);
        var driverId = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var start = DateTime.UtcNow.AddMinutes(-5);
        var acceptedFirst = new TripAccepted(Guid.NewGuid(), first, null, start, first, driverId);
        var closedFirst = new TripClosed(Guid.NewGuid(), first, Guid.NewGuid(), start.AddMinutes(1), first, driverId, "Paid");
        var acceptedSecond = new TripAccepted(Guid.NewGuid(), second, null, start.AddMinutes(2), second, driverId);
        var closedSecond = new TripClosed(Guid.NewGuid(), second, Guid.NewGuid(), start.AddMinutes(3), second, driverId, "PaymentFailed");
        try
        {
            await new DriverRepository(context).RegisterAsync(driverId.ToString("D"), "Driver", CancellationToken.None);
            await handler.HandleAsync(acceptedFirst, CancellationToken.None);
            await handler.HandleAsync(acceptedFirst, CancellationToken.None);
            await handler.HandleAsync(closedFirst, CancellationToken.None);
            await handler.HandleAsync(acceptedSecond, CancellationToken.None);
            await handler.HandleAsync(closedFirst, CancellationToken.None);
            await handler.HandleAsync(acceptedFirst, CancellationToken.None);

            var busy = await context.Drivers.Find(d => d.Id == driverId.ToString("D")).SingleAsync();
            Assert.Equal(DriverStatus.Busy, busy.Status);
            Assert.Equal(second.ToString("D"), busy.StatusTripId);

            await handler.HandleAsync(closedSecond, CancellationToken.None);
            await handler.HandleAsync(closedSecond, CancellationToken.None);
            var available = await context.Drivers.Find(d => d.Id == driverId.ToString("D")).SingleAsync();
            Assert.Equal(DriverStatus.Available, available.Status);
            Assert.Null(available.StatusTripId);
        }
        finally { await MongoStatusTestHelper.DropAsync(url, name); }
    }

    [MongoStatusFact]
    public async Task CloseBeforeAccept_MakesAcceptStale_AndBusyDriverRejectsAnotherTrip()
    {
        var (url, name, context) = MongoStatusTestHelper.CreateContext("swiftride_lifecycle_order_test_");
        var handler = MongoStatusTestHelper.CreateHandler(context);
        var driverId = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var start = DateTime.UtcNow.AddMinutes(-5);
        var acceptedFirst = new TripAccepted(Guid.NewGuid(), first, null, start, first, driverId);
        var closedFirst = new TripClosed(Guid.NewGuid(), first, Guid.NewGuid(), start.AddMinutes(1), first, driverId, "Paid");
        var acceptedSecond = new TripAccepted(Guid.NewGuid(), second, null, start.AddMinutes(2), second, driverId);
        try
        {
            await new DriverRepository(context).RegisterAsync(driverId.ToString("D"), "Driver", CancellationToken.None);
            await handler.HandleAsync(closedFirst, CancellationToken.None);
            await handler.HandleAsync(acceptedFirst, CancellationToken.None);
            var afterStaleAccept = await context.Drivers.Find(d => d.Id == driverId.ToString("D")).SingleAsync();
            Assert.Equal(DriverStatus.Offline, afterStaleAccept.Status);

            await handler.HandleAsync(acceptedSecond, CancellationToken.None);
            var competingTrip = Guid.NewGuid();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                handler.HandleAsync(new TripAccepted(Guid.NewGuid(), competingTrip, null,
                    start.AddMinutes(3), competingTrip, driverId), CancellationToken.None));
            var busy = await context.Drivers.Find(d => d.Id == driverId.ToString("D")).SingleAsync();
            Assert.Equal(second.ToString("D"), busy.StatusTripId);
            Assert.Equal(DriverStatus.Busy, busy.Status);
        }
        finally { await MongoStatusTestHelper.DropAsync(url, name); }
    }

    [MongoStatusFact]
    public async Task CloseForNewTripArrivingWhileOldTripIsBusy_NeverReleasesOldTripOrReopensNewTrip()
    {
        var (url, name, context) = MongoStatusTestHelper.CreateContext("sr_lifecycle_cross_");
        var handler = MongoStatusTestHelper.CreateHandler(context);
        var driverId = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var start = DateTime.UtcNow.AddMinutes(-5);
        var acceptedFirst = new TripAccepted(Guid.NewGuid(), first, null, start, first, driverId);
        var closedFirst = new TripClosed(Guid.NewGuid(), first, Guid.NewGuid(), start.AddMinutes(1), first, driverId, "Paid");
        var closedSecond = new TripClosed(Guid.NewGuid(), second, Guid.NewGuid(), start.AddMinutes(3), second, driverId, "Paid");
        var acceptedSecond = new TripAccepted(Guid.NewGuid(), second, null, start.AddMinutes(2), second, driverId);
        try
        {
            await new DriverRepository(context).RegisterAsync(driverId.ToString("D"), "Driver", CancellationToken.None);
            await handler.HandleAsync(acceptedFirst, CancellationToken.None);
            await handler.HandleAsync(closedSecond, CancellationToken.None);
            var stillFirst = await context.Drivers.Find(d => d.Id == driverId.ToString("D")).SingleAsync();
            Assert.Equal(first.ToString("D"), stillFirst.StatusTripId);
            Assert.Equal(DriverStatus.Busy, stillFirst.Status);

            await handler.HandleAsync(closedFirst, CancellationToken.None);
            await handler.HandleAsync(acceptedSecond, CancellationToken.None);
            var final = await context.Drivers.Find(d => d.Id == driverId.ToString("D")).SingleAsync();
            Assert.Null(final.StatusTripId);
            Assert.Equal(DriverStatus.Available, final.Status);
        }
        finally { await MongoStatusTestHelper.DropAsync(url, name); }
    }
}
