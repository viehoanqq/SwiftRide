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

public class TripRefundApprovalSqlServerTests
{
    [SqlServerFact]
    public async Task SagaPaymentAndRefundResults_CommitTripHistoryAndOutboxWithoutSecondClose()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var trip = TripDriverWorkflowTests.OfferedTrip(SeedData.Driver01, SeedData.Rider01);
        trip.AcceptOffer(SeedData.Driver01);
        trip.MarkEnRoute();
        trip.MarkPickedUp();
        var commandId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await using (var seed = database.Context()) { seed.Trips.Add(trip); await seed.SaveChangesAsync(); }
        await using (var db = database.Context())
        {
            var repository = new TripRepository(db);
            (await repository.GetByIdAsync(trip.Id))!.MarkDroppedOff();
            new PaymentSagaRepository(db).Add(PaymentSagaInstance.Start(trip.Id, commandId, now.AddMinutes(2), now));
            repository.AddOutboxEvent(new ProcessPayment(commandId, trip.Id, null, now,
                trip.Id, trip.RiderId, SeedData.Driver01, trip.Fare!.Price,
                SwiftRide.Contracts.Payments.PaymentMethod.WALLET, PaymentProtocol.TripPaymentKey(trip.Id), now.AddMinutes(2)));
            await repository.SaveChangesAsync();
        }

        var paymentId = Guid.NewGuid();
        var settled = new PaymentSettled(Guid.NewGuid(), trip.Id, commandId, DateTime.UtcNow, trip.Id, paymentId, trip.Fare!.Price);
        await using (var db = database.Context())
            await new TripPaymentResultHandler(new TripRepository(db), new PaymentSagaRepository(db)).HandleAsync(settled, CancellationToken.None);

        var paymentClient = new Mock<IPaymentClient>();
        paymentClient.Setup(p => p.GetByTripAsync(trip.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentDetailResponse(paymentId, trip.Id, trip.Fare.Price,
                SwiftRide.Contracts.Payments.PaymentMethod.WALLET, PaymentState.SUCCEEDED, 1, null, 40000m, 10000m));
        await using (var db = database.Context())
            Assert.Equal("RefundPending", await new TripRefundCoordinator(new TripRepository(db),
                new PaymentSagaRepository(db), paymentClient.Object).ApproveAsync(trip.Id,
                Guid.NewGuid(), SagaRefundReasonCodes.ApprovedCustomerRefund, "case-approved", CancellationToken.None));

        Guid refundCommandId;
        await using (var db = database.Context())
        {
            var saga = await db.PaymentSagas.SingleAsync();
            refundCommandId = saga.RefundPaymentEventId!.Value;
            Assert.Equal(PaymentSagaState.Compensating, saga.State);
            Assert.Equal("case-approved", saga.RefundEvidenceReference);
            Assert.Equal(TripStatus.RefundPending, (await db.Trips.SingleAsync()).Status);
            Assert.Single(await db.OutboxMessages.Where(m => m.Type == nameof(TripClosed)).ToListAsync());
        }
        var refunded = new PaymentRefunded(Guid.NewGuid(), trip.Id, refundCommandId,
            DateTime.UtcNow, trip.Id, paymentId, trip.Fare.Price, SagaRefundReasonCodes.ApprovedCustomerRefund);
        await using (var db = database.Context())
            await new TripRefundResultHandler(new TripRepository(db), new PaymentSagaRepository(db)).HandleAsync(refunded, CancellationToken.None);
        await using (var db = database.Context())
            await new TripRefundResultHandler(new TripRepository(db), new PaymentSagaRepository(db)).HandleAsync(refunded with { EventId = Guid.NewGuid() }, CancellationToken.None);
        await using (var db = database.Context())
            await new TripRefundResultHandler(new TripRepository(db), new PaymentSagaRepository(db)).HandleAsync(refunded, CancellationToken.None);

        await using var verify = database.Context();
        Assert.Equal(PaymentSagaState.Compensated, (await verify.PaymentSagas.SingleAsync()).State);
        Assert.Equal(TripStatus.Refunded, (await verify.Trips.SingleAsync()).Status);
        Assert.Single(await verify.OutboxMessages.Where(m => m.Type == nameof(TripClosed)).ToListAsync());
        Assert.Equal(3, await verify.ProcessedPaymentResults.CountAsync());
    }
}
