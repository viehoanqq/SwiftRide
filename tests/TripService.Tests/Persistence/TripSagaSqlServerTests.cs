using Microsoft.EntityFrameworkCore;
using SwiftRide.Contracts.Events;
using ContractPaymentMethod = SwiftRide.Contracts.Payments.PaymentMethod;
using TripService.Application.Sagas;
using TripService.Domain.Enums;
using TripService.Infrastructure.Outbox;
using TripService.Infrastructure.Repositories;
using TripService.Infrastructure.Sagas;
using TripService.Tests.Services;

namespace TripService.Tests.Persistence;

public class TripSagaSqlServerTests
{
    [SqlServerFact]
    public async Task PaymentTimeout_QueuesOnceAndSkipsCompletedSaga()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var dueTrip = TripDriverWorkflowTests.OfferedTrip(SeedData.Driver01, SeedData.Rider01);
        var completedTrip = TripDriverWorkflowTests.OfferedTrip(SeedData.Driver01, SeedData.Rider01);
        var now = DateTime.UtcNow;
        await using (var seed = database.Context())
        {
            seed.Trips.AddRange(dueTrip, completedTrip);
            seed.PaymentSagas.Add(PaymentSagaInstance.Start(dueTrip.Id, Guid.NewGuid(), now.AddMinutes(-1), now.AddMinutes(-2)));
            var completed = PaymentSagaInstance.Start(completedTrip.Id, Guid.NewGuid(), now.AddMinutes(-1), now.AddMinutes(-2));
            completed.Apply(PaymentSagaSignal.PaymentSettled, now);
            seed.PaymentSagas.Add(completed);
            await seed.SaveChangesAsync();
        }

        var options = new PaymentSagaTimeoutOptions(TimeSpan.FromSeconds(5), 50);
        await using (var db = database.Context())
            Assert.Equal(1, await new PaymentSagaTimeoutDispatcher(db, new TripRepository(db), options).DispatchAsync(CancellationToken.None));
        await using (var db = database.Context())
            Assert.Equal(0, await new PaymentSagaTimeoutDispatcher(db, new TripRepository(db), options).DispatchAsync(CancellationToken.None));

        await using var verify = database.Context();
        var saga = await verify.PaymentSagas.SingleAsync(s => s.TripId == dueTrip.Id);
        var outbox = await verify.OutboxMessages.SingleAsync();
        Assert.Equal(saga.PaymentTimeoutEventId, outbox.Id);
        Assert.Equal(nameof(ProcessPaymentTimedOut), outbox.Type);
        Assert.Equal(PaymentSagaState.AwaitingPayment, saga.State);
    }

    [SqlServerFact]
    public async Task SagaStart_CommitsTripHistoryAndProcessPaymentOutboxTogether()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var trip = TripDriverWorkflowTests.OfferedTrip(SeedData.Driver01, SeedData.Rider01);
        trip.AcceptOffer(SeedData.Driver01);
        trip.MarkEnRoute();
        trip.MarkPickedUp();
        await using (var seed = database.Context()) { seed.Trips.Add(trip); await seed.SaveChangesAsync(); }

        var commandId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await using (var db = database.Context())
        {
            var repository = new TripRepository(db);
            (await repository.GetByIdAsync(trip.Id))!.MarkDroppedOff();
            new PaymentSagaRepository(db).Add(PaymentSagaInstance.Start(trip.Id, commandId, now.AddMinutes(2), now));
            repository.AddOutboxEvent(new ProcessPayment(commandId, trip.Id, null, now,
                trip.Id, trip.RiderId, SeedData.Driver01, trip.Fare!.Price,
                ContractPaymentMethod.WALLET, SwiftRide.Contracts.Payments.PaymentProtocol.TripPaymentKey(trip.Id), now.AddMinutes(2)));
            await repository.SaveChangesAsync();
        }

        await using var verify = database.Context();
        var savedTrip = (await new TripRepository(verify).GetByIdAsync(trip.Id))!;
        var saga = await verify.PaymentSagas.SingleAsync();
        var outbox = await verify.OutboxMessages.SingleAsync();
        Assert.Equal(TripStatus.PaymentPending, savedTrip.Status);
        Assert.Contains(savedTrip.History, h => h.ToStatus == TripStatus.PaymentPending);
        Assert.Equal(PaymentSagaState.AwaitingPayment, saga.State);
        Assert.Equal(trip.Id, saga.CorrelationId);
        Assert.NotEmpty(saga.RowVersion);
        Assert.Equal(commandId, outbox.Id);
        Assert.Equal(nameof(ProcessPayment), outbox.Type);
    }

    [SqlServerFact]
    public async Task SagaStart_OutboxConflictRollsBackTripAndSaga()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var trip = TripDriverWorkflowTests.OfferedTrip(SeedData.Driver01, SeedData.Rider01);
        trip.AcceptOffer(SeedData.Driver01);
        trip.MarkEnRoute();
        trip.MarkPickedUp();
        var commandId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await using (var seed = database.Context())
        {
            seed.Trips.Add(trip);
            seed.OutboxMessages.Add(new OutboxMessage { Id = commandId, Type = nameof(ProcessPayment), Payload = "{}", CorrelationId = trip.Id, OccurredAt = now });
            await seed.SaveChangesAsync();
        }

        await using (var db = database.Context())
        {
            var repository = new TripRepository(db);
            (await repository.GetByIdAsync(trip.Id))!.MarkDroppedOff();
            new PaymentSagaRepository(db).Add(PaymentSagaInstance.Start(trip.Id, commandId, now.AddMinutes(2), now));
            repository.AddOutboxEvent(new ProcessPayment(commandId, trip.Id, null, now,
                trip.Id, trip.RiderId, SeedData.Driver01, trip.Fare!.Price,
                ContractPaymentMethod.WALLET, SwiftRide.Contracts.Payments.PaymentProtocol.TripPaymentKey(trip.Id), now.AddMinutes(2)));
            await Assert.ThrowsAsync<DbUpdateException>(() => repository.SaveChangesAsync());
        }

        await using var verify = database.Context();
        Assert.Equal(TripStatus.PickedUp, (await verify.Trips.SingleAsync()).Status);
        Assert.Empty(await verify.PaymentSagas.ToListAsync());
        Assert.Single(await verify.OutboxMessages.ToListAsync());
        Assert.DoesNotContain(await verify.TripStatusHistory.ToListAsync(), h => h.ToStatus == TripStatus.PaymentPending);
    }

    [SqlServerFact]
    public async Task SagaRowVersion_RejectsStaleConcurrentTransition()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var trip = TripDriverWorkflowTests.OfferedTrip(SeedData.Driver01, SeedData.Rider01);
        var now = DateTime.UtcNow;
        await using (var seed = database.Context())
        {
            seed.Trips.Add(trip);
            seed.PaymentSagas.Add(PaymentSagaInstance.Start(trip.Id, Guid.NewGuid(), now.AddMinutes(2), now));
            await seed.SaveChangesAsync();
        }

        await using var first = database.Context();
        await using var second = database.Context();
        var winner = await first.PaymentSagas.SingleAsync();
        var stale = await second.PaymentSagas.SingleAsync();
        winner.Apply(PaymentSagaSignal.PaymentOutcomeUnknown, DateTime.UtcNow);
        await new PaymentSagaRepository(first).SaveChangesAsync(CancellationToken.None);
        stale.Apply(PaymentSagaSignal.PaymentSettled, DateTime.UtcNow);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => new PaymentSagaRepository(second).SaveChangesAsync(CancellationToken.None));
        await using var verify = database.Context();
        Assert.Equal(PaymentSagaState.PaymentUncertain, (await verify.PaymentSagas.AsNoTracking().SingleAsync()).State);
    }
}
