using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SwiftRide.Contracts.Events;
using SwiftRide.Contracts.Payments;
using TripService.Application.Sagas;
using TripService.Application.Services;
using TripService.Domain.Enums;
using TripService.Infrastructure.Outbox;
using TripService.Infrastructure.Repositories;
using TripService.Infrastructure.Sagas;
using TripService.Tests.Services;

namespace TripService.Tests.Persistence;

public class TripSagaOutboxSqlServerTests
{
    [SqlServerFact]
    public async Task SagaTransition_OutboxConflictRollsBackSagaTripAndHistory()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var trip = TripDriverWorkflowTests.OfferedTrip(SeedData.Driver01, SeedData.Rider01);
        trip.AcceptOffer(SeedData.Driver01);
        trip.MarkEnRoute();
        trip.MarkPickedUp();
        trip.MarkDroppedOff();
        var commandId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await using (var seed = database.Context())
        {
            seed.Trips.Add(trip);
            seed.PaymentSagas.Add(PaymentSagaInstance.Start(trip.Id, commandId, now.AddMinutes(2), now));
            seed.OutboxMessages.Add(new OutboxMessage
            {
                Id = commandId, Type = nameof(ProcessPayment), Payload = "{}", CorrelationId = trip.Id, OccurredAt = now
            });
            await seed.SaveChangesAsync();
        }

        await using (var db = database.Context())
        {
            var repository = new TripRepository(db);
            var trackedTrip = (await repository.GetByIdAsync(trip.Id))!;
            var saga = (await new PaymentSagaRepository(db).GetByTripIdAsync(trip.Id, CancellationToken.None))!;
            trackedTrip.MarkPaid();
            saga.Apply(PaymentSagaSignal.PaymentSettled, DateTime.UtcNow);
            repository.AddOutboxEvent(new TripClosed(commandId, trip.Id, Guid.NewGuid(),
                DateTime.UtcNow, trip.Id, SeedData.Driver01, "Paid"));
            await Assert.ThrowsAsync<DbUpdateException>(() =>
                new PaymentSagaRepository(db).SaveChangesAsync(CancellationToken.None));
        }

        await using var verify = database.Context();
        Assert.Equal(TripStatus.PaymentPending, (await verify.Trips.SingleAsync()).Status);
        Assert.Equal(PaymentSagaState.AwaitingPayment, (await verify.PaymentSagas.SingleAsync()).State);
        Assert.DoesNotContain(await verify.TripStatusHistory.ToListAsync(), h => h.ToStatus == TripStatus.Paid);
        Assert.Single(await verify.OutboxMessages.ToListAsync());
    }

    [SqlServerFact]
    public async Task SagaCorrelation_AllowsOnlyOneInstancePerTrip()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var trip = TripDriverWorkflowTests.OfferedTrip(SeedData.Driver01, SeedData.Rider01);
        await using (var seed = database.Context()) { seed.Trips.Add(trip); await seed.SaveChangesAsync(); }

        await using (var db = database.Context())
        {
            var now = DateTime.UtcNow;
            var repository = new PaymentSagaRepository(db);
            repository.Add(PaymentSagaInstance.Start(trip.Id, Guid.NewGuid(), now.AddMinutes(2), now));
            repository.Add(PaymentSagaInstance.Start(trip.Id, Guid.NewGuid(), now.AddMinutes(2), now));
            await Assert.ThrowsAsync<DbUpdateException>(() => repository.SaveChangesAsync(CancellationToken.None));
        }

        await using var verify = database.Context();
        Assert.Empty(await verify.PaymentSagas.ToListAsync());
    }

    [SqlServerFact]
    public async Task PaymentResult_CommitsTripHistoryClosedEventAndCheckpoint_AndReplayIsNoop()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var trip = TripDriverWorkflowTests.OfferedTrip(SeedData.Driver01, SeedData.Rider01);
        trip.AcceptOffer(SeedData.Driver01);
        trip.MarkEnRoute();
        trip.MarkPickedUp();
        trip.MarkDroppedOff();
        var ride = new RideCompleted(Guid.NewGuid(), trip.Id, null, DateTime.UtcNow,
            trip.Id, trip.RiderId, SeedData.Driver01, trip.Fare!.Price, SwiftRide.Contracts.Payments.PaymentMethod.WALLET);
        await using (var seed = database.Context())
        {
            seed.Trips.Add(trip);
            var repository = new TripRepository(seed);
            repository.AddOutboxEvent(ride);
            await seed.SaveChangesAsync();
        }

        var settled = new PaymentSettled(Guid.NewGuid(), trip.Id, ride.EventId,
            DateTime.UtcNow, trip.Id, Guid.NewGuid(), ride.Amount);
        async Task Handle()
        {
            await using var db = database.Context();
            await new TripPaymentResultHandler(new TripRepository(db)).HandleAsync(settled, CancellationToken.None);
        }
        await Handle();
        await Handle();

        await using var verify = database.Context();
        var saved = (await new TripRepository(verify).GetByIdAsync(trip.Id))!;
        Assert.Equal(TripStatus.Paid, saved.Status);
        Assert.Equal(TripStatus.PaymentPending, saved.History[^1].FromStatus);
        Assert.Equal(TripStatus.Paid, saved.History[^1].ToStatus);
        Assert.Single(await verify.ProcessedPaymentResults.ToListAsync());
        var closed = Assert.Single(await verify.OutboxMessages.Where(m => m.Type == nameof(TripClosed)).ToListAsync());
        Assert.Equal(settled.EventId, JsonSerializer.Deserialize<TripClosed>(closed.Payload)!.CausationId);
    }
}
