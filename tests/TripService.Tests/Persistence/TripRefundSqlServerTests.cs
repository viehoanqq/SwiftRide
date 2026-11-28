using Microsoft.EntityFrameworkCore;
using Moq;
using SwiftRide.Contracts.Events;
using SwiftRide.Contracts.Payments;
using TripService.Application.Interfaces;
using TripService.Application.Sagas;
using TripService.Application.Services;
using TripService.Domain.Enums;
using TripService.Infrastructure.Repositories;
using TripService.Infrastructure.Sagas;
using TripService.Tests.Services;

namespace TripService.Tests.Persistence;

public class TripRefundSqlServerTests
{
    [SqlServerFact]
    public async Task RefundTimeout_MarksUncertainWithoutInventingFailure()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var trip = TripDriverWorkflowTests.OfferedTrip(SeedData.Driver01, SeedData.Rider01);
        trip.AcceptOffer(SeedData.Driver01); trip.MarkEnRoute(); trip.MarkPickedUp();
        trip.MarkDroppedOff(); trip.MarkPaid(); trip.MarkRefundPending();
        var now = DateTime.UtcNow;
        var paymentId = Guid.NewGuid();
        var saga = PaymentSagaInstance.Start(trip.Id, Guid.NewGuid(), now.AddMinutes(-1), now.AddMinutes(-2));
        saga.PaymentId = paymentId;
        saga.Apply(PaymentSagaSignal.PaymentSettled, now);
        saga.ApproveRefund(paymentId, Guid.NewGuid(), SagaRefundReasonCodes.ApprovedCustomerRefund,
            "case-refund-timeout", Guid.NewGuid(), now.AddMilliseconds(100), now);
        await using (var seed = database.Context()) { seed.Trips.Add(trip); seed.PaymentSagas.Add(saga); await seed.SaveChangesAsync(); }
        await Task.Delay(150);

        await using (var db = database.Context())
            Assert.Equal(1, await new PaymentSagaTimeoutDispatcher(db, new TripRepository(db),
                new PaymentSagaTimeoutOptions(TimeSpan.FromSeconds(5), 50)).DispatchAsync(CancellationToken.None));
        await using var verify = database.Context();
        var saved = await verify.PaymentSagas.SingleAsync();
        Assert.Equal(PaymentSagaState.Compensating, saved.State);
        Assert.NotNull(saved.RefundTimedOutAt);
        Assert.Empty(await verify.OutboxMessages.ToListAsync());
    }

    [SqlServerFact]
    public async Task UncertainPayment_ReconcilesVerifiedSuccess_AndIgnoresLateMatchingEvent()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var trip = TripDriverWorkflowTests.OfferedTrip(SeedData.Driver01, SeedData.Rider01);
        trip.AcceptOffer(SeedData.Driver01); trip.MarkEnRoute(); trip.MarkPickedUp(); trip.MarkDroppedOff();
        var now = DateTime.UtcNow;
        var commandId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var saga = PaymentSagaInstance.Start(trip.Id, commandId, now.AddMinutes(2), now);
        saga.Apply(PaymentSagaSignal.PaymentOutcomeUnknown, now);
        await using (var seed = database.Context()) { seed.Trips.Add(trip); seed.PaymentSagas.Add(saga); await seed.SaveChangesAsync(); }

        await using (var db = database.Context())
            await new TripPaymentResultHandler(new TripRepository(db), new PaymentSagaRepository(db))
                .ReconcileAsync(new PaymentDetailResponse(paymentId, trip.Id, trip.Fare!.Price,
                    SwiftRide.Contracts.Payments.PaymentMethod.WALLET, PaymentState.SUCCEEDED, 1, null, 40000m, 10000m), commandId, CancellationToken.None);
        await using (var db = database.Context())
            await new TripPaymentResultHandler(new TripRepository(db), new PaymentSagaRepository(db))
                .HandleAsync(new PaymentSettled(Guid.NewGuid(), trip.Id, commandId, DateTime.UtcNow, trip.Id, paymentId, trip.Fare!.Price), CancellationToken.None);

        await using var verify = database.Context();
        Assert.Equal(PaymentSagaState.Completed, (await verify.PaymentSagas.SingleAsync()).State);
        Assert.Equal(TripStatus.Paid, (await verify.Trips.SingleAsync()).Status);
        Assert.Single(await verify.OutboxMessages.Where(m => m.Type == nameof(TripClosed)).ToListAsync());
        Assert.Equal(2, await verify.ProcessedPaymentResults.CountAsync());
    }

    [SqlServerFact]
    public async Task RefundFailure_MarksAttentionWithoutReclosingTrip()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var trip = TripDriverWorkflowTests.OfferedTrip(SeedData.Driver01, SeedData.Rider01);
        trip.AcceptOffer(SeedData.Driver01); trip.MarkEnRoute(); trip.MarkPickedUp();
        trip.MarkDroppedOff(); trip.MarkPaid(); trip.MarkRefundPending();
        var now = DateTime.UtcNow;
        var paymentId = Guid.NewGuid();
        var refundId = Guid.NewGuid();
        var saga = PaymentSagaInstance.Start(trip.Id, Guid.NewGuid(), now.AddMinutes(2), now);
        saga.PaymentId = paymentId;
        saga.Apply(PaymentSagaSignal.PaymentSettled, now);
        saga.ApproveRefund(paymentId, Guid.NewGuid(), SagaRefundReasonCodes.ApprovedCustomerRefund,
            "case-refund-failed", refundId, now.AddMinutes(2), now);
        await using (var seed = database.Context()) { seed.Trips.Add(trip); seed.PaymentSagas.Add(saga); await seed.SaveChangesAsync(); }

        var failed = new PaymentRefundFailed(Guid.NewGuid(), trip.Id, refundId, DateTime.UtcNow,
            trip.Id, paymentId, SagaRefundFailureCodes.InsufficientRecipientFunds);
        await using (var db = database.Context())
            await new TripRefundResultHandler(new TripRepository(db), new PaymentSagaRepository(db)).HandleAsync(failed, CancellationToken.None);

        await using var verify = database.Context();
        Assert.Equal(TripStatus.RefundNeedsAttention, (await verify.Trips.SingleAsync()).Status);
        var savedSaga = await verify.PaymentSagas.SingleAsync();
        Assert.Equal(PaymentSagaState.NeedsAttention, savedSaga.State);
        Assert.Equal(SagaRefundFailureCodes.InsufficientRecipientFunds, savedSaga.RefundFailureCode);
        Assert.Empty(await verify.OutboxMessages.ToListAsync());
        Assert.Single(await verify.ProcessedPaymentResults.ToListAsync());

        var paymentClient = new Mock<IPaymentClient>();
        paymentClient.Setup(p => p.GetByTripAsync(trip.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentDetailResponse(paymentId, trip.Id, trip.Fare!.Price, SwiftRide.Contracts.Payments.PaymentMethod.WALLET, PaymentState.SUCCEEDED, 1, null, 40000m, 10000m));
        await using (var retryDb = database.Context())
            Assert.Equal("RefundPending", await new TripRefundCoordinator(new TripRepository(retryDb),
                new PaymentSagaRepository(retryDb), paymentClient.Object).ApproveAsync(trip.Id, Guid.NewGuid(),
                SagaRefundReasonCodes.ApprovedCustomerRefund, "case-refund-failed", CancellationToken.None));
        await using var retried = database.Context();
        var newCommand = await retried.PaymentSagas.SingleAsync();
        Assert.Equal(PaymentSagaState.Compensating, newCommand.State);
        Assert.Null(newCommand.RefundFailureCode);
        Assert.NotEqual(refundId, newCommand.RefundPaymentEventId);
        Assert.Single(await retried.OutboxMessages.Where(m => m.Type == nameof(RefundPayment)).ToListAsync());
    }
}
