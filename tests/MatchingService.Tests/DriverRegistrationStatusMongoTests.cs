using MatchingService.Domain.Enums;
using MatchingService.Infrastructure.Mongo;
using MatchingService.Infrastructure.Repositories;
using MongoDB.Driver;
using MongoDB.Driver.GeoJsonObjectModel;

namespace MatchingService.Tests;

public class DriverRegistrationStatusMongoTests
{
    [MongoStatusFact]
    public async Task RepeatedRegistration_PreservesStatusLocationAndAssignedTrip()
    {
        var (url, name, context) = MongoStatusTestHelper.CreateContext("swiftride_registration_test_");
        var repo = new DriverRepository(context);
        var driverId = Guid.NewGuid().ToString("D");
        var tripId = Guid.NewGuid();
        try
        {
            await repo.RegisterAsync(driverId, "Original", CancellationToken.None);
            await context.Drivers.UpdateOneAsync(d => d.Id == driverId,
                Builders<DriverDocument>.Update
                    .Set(d => d.Location, GeoJson.Point(GeoJson.Geographic(106.7, 10.8)))
                    .Set(d => d.Status, DriverStatus.Offline));
            await repo.RegisterAsync(driverId, "Repeated", CancellationToken.None);

            var offline = await context.Drivers.Find(d => d.Id == driverId).SingleAsync();
            Assert.Equal("Original", offline.Name);
            Assert.Equal(DriverStatus.Offline, offline.Status);
            Assert.Equal(106.7, offline.Location!.Coordinates.Longitude);
            Assert.Equal(10.8, offline.Location.Coordinates.Latitude);

            Assert.True(await repo.SetTripStatusAsync(driverId, tripId, DriverStatus.Busy));
            await repo.RegisterAsync(driverId, "Repeated", CancellationToken.None);
            var busy = await context.Drivers.Find(d => d.Id == driverId).SingleAsync();
            Assert.Equal(DriverStatus.Busy, busy.Status);
            Assert.Equal(tripId.ToString("D"), busy.StatusTripId);
            Assert.Equal(106.7, busy.Location!.Coordinates.Longitude);
            Assert.Equal("Original", busy.Name);
        }
        finally { await MongoStatusTestHelper.DropAsync(url, name); }
    }

    [MongoStatusFact]
    public async Task DelayedRelease_CannotReleaseAnotherTrip_AndCanBeRetried()
    {
        var (url, name, context) = MongoStatusTestHelper.CreateContext("swiftride_status_test_");
        var repo = new DriverRepository(context);
        var driver = Guid.NewGuid().ToString("D");
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        try
        {
            await repo.RegisterAsync(driver, "Test", CancellationToken.None);
            Assert.True(await repo.SetTripStatusAsync(driver, first, DriverStatus.Busy));
            Assert.True(await repo.SetTripStatusAsync(driver, first, DriverStatus.Available));
            Assert.True(await repo.SetTripStatusAsync(driver, first, DriverStatus.Available));
            Assert.True(await repo.SetTripStatusAsync(driver, second, DriverStatus.Busy));
            Assert.True(await repo.SetTripStatusAsync(driver, first, DriverStatus.Available));
            Assert.Equal(DriverStatus.Busy, (await repo.GetByIdAsync(driver))!.Status);
            Assert.True(await repo.SetTripStatusAsync(driver, second, DriverStatus.Available));
            Assert.Equal(DriverStatus.Available, (await repo.GetByIdAsync(driver))!.Status);
        }
        finally { await MongoStatusTestHelper.DropAsync(url, name); }
    }
}
