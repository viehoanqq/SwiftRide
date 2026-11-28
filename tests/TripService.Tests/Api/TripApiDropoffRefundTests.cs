using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SwiftRide.Contracts.Events;
using SwiftRide.Contracts.Payments;
using TripService.Application.DTOs;
using TripService.Application.Exceptions;
using TripService.Application.Interfaces;
using TripService.Application.Services;
using TripService.Domain.Enums;
using ContractPaymentMethod = SwiftRide.Contracts.Payments.PaymentMethod;

namespace TripService.Tests.Api;

public class TripApiDropoffRefundTests
{
    [Fact]
    public async Task Accept_EmitsTripAcceptedWithoutCallingMatchingStatusHttp()
    {
        using var app = new TripApiFactory();
        using var rider = app.Client(app.Rider, "Rider");
        using var driver = app.Client(app.Driver, "Driver");
        var id = await TripApiFlowTestHelper.Offer(app, rider);
        app.StatusClient.Setup(c => c.SetTripStatusAsync(app.Driver, It.IsAny<Guid>(), DriverAvailabilityStatus.Busy, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DownstreamException(502, "MATCHING_FAILURE", "Test failure"));

        await TripApiFlowTestHelper.AssertState(await driver.PostAsync($"/trips/{id}/driver-accept", null), "DriverAccepted");
        var accepted = Assert.Single(app.Store.Events.OfType<TripAccepted>());
        Assert.Equal(id, accepted.TripId);
        Assert.Equal(app.Driver, accepted.DriverId);
        Assert.Equal(id, accepted.CorrelationId);
        Assert.NotEqual(Guid.Empty, accepted.EventId);
        app.StatusClient.Verify(c => c.SetTripStatusAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<DriverAvailabilityStatus>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ConcurrencyFailure_Returns409AndDoesNotCallStatusClient()
    {
        using var app = new TripApiFactory();
        using var rider = app.Client(app.Rider, "Rider");
        using var driver = app.Client(app.Driver, "Driver");
        var id = await TripApiFlowTestHelper.Offer(app, rider);
        app.Store.SaveFailure = new DbUpdateConcurrencyException("Simulated conflict");
        await TripApiFlowTestHelper.Error(await driver.PostAsync($"/trips/{id}/driver-accept", null), HttpStatusCode.Conflict, "CONCURRENCY_CONFLICT");
        Assert.Equal(TripStatus.DriverOffered, app.Store.Committed[id].Status);
        app.StatusClient.Verify(c => c.SetTripStatusAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<DriverAvailabilityStatus>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task MatchingUnavailable_ConfirmStillPersistsRequest()
    {
        using var app = new TripApiFactory();
        using var rider = app.Client(app.Rider, "Rider");
        app.Matching.Setup(c => c.MatchAsync(It.IsAny<MatchDriverRequest>()))
            .ThrowsAsync(new HttpRequestException("Matching offline"));
        var id = await TripApiFlowTestHelper.Create(app, rider);
        await TripApiFlowTestHelper.AssertState(await rider.PostAsJsonAsync($"/trips/{id}/confirm",
            new { accept = true, paymentMethod = "WALLET" }), "FindingDriver");
        Assert.Single(app.Store.Events.OfType<MatchRequested>());
        Assert.Empty(app.Store.Committed[id].Offers);
        app.Matching.Verify(c => c.MatchAsync(It.IsAny<MatchDriverRequest>()), Times.Never);
    }

    [Fact]
    public async Task Dropoff_PersistsPaymentPendingAndOneProcessPaymentOnReplay()
    {
        using var app = new TripApiFactory();
        using var rider = app.Client(app.Rider, "Rider");
        using var driver = app.Client(app.Driver, "Driver");
        var id = await TripApiFlowTestHelper.AdvanceToPickedUp(app, rider, driver);
        app.PaymentClient.Setup(p => p.CreateAsync(It.IsAny<CreatePaymentRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DownstreamException(504, "PAYMENT_TIMEOUT", "Payment unavailable"));

        await TripApiFlowTestHelper.AssertState(await driver.PostAsync($"/trips/{id}/dropoff", null), "PaymentPending");
        var historyCount = app.Store.Committed[id].History.Count;
        await TripApiFlowTestHelper.AssertState(await driver.PostAsync($"/trips/{id}/dropoff", null), "PaymentPending");

        Assert.Equal(historyCount, app.Store.Committed[id].History.Count);
        Assert.Equal(TripStatus.PaymentPending, app.Store.Committed[id].Status);
        var completed = Assert.Single(app.Store.Events.OfType<ProcessPayment>());
        Assert.Equal(id, completed.CorrelationId);
        Assert.Equal(50000m, completed.Amount);
        Assert.NotEqual(Guid.Empty, completed.EventId);
        app.PaymentClient.Verify(p => p.CreateAsync(It.IsAny<CreatePaymentRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        app.StatusClient.Verify(c => c.SetTripStatusAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<DriverAvailabilityStatus>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Dropoff_SaveFailure_DoesNotCommitPaymentPendingOrEvent()
    {
        using var app = new TripApiFactory();
        using var rider = app.Client(app.Rider, "Rider");
        using var driver = app.Client(app.Driver, "Driver");
        var id = await TripApiFlowTestHelper.AdvanceToPickedUp(app, rider, driver);
        app.Store.SaveFailure = new DbUpdateConcurrencyException("Simulated conflict");

        await TripApiFlowTestHelper.Error(await driver.PostAsync($"/trips/{id}/dropoff", null), HttpStatusCode.Conflict, "CONCURRENCY_CONFLICT");
        Assert.Equal(TripStatus.PickedUp, app.Store.Committed[id].Status);
        Assert.Empty(app.Store.Events.OfType<ProcessPayment>());
    }

    [Fact]
    public async Task RefundApproval_RequiresAdminAndVerifiedPayment()
    {
        using var app = new TripApiFactory();
        using var rider = app.Client(app.Rider, "Rider");
        using var driver = app.Client(app.Driver, "Driver");
        using var admin = app.Client(Guid.NewGuid(), "Admin");
        var id = await TripApiFlowTestHelper.AdvanceToPickedUp(app, rider, driver);
        await TripApiFlowTestHelper.AssertState(await driver.PostAsync($"/trips/{id}/dropoff", null), "PaymentPending");
        Assert.Equal(HttpStatusCode.Forbidden, (await rider.PostAsJsonAsync(
            $"/trips/{id}/refund-approval", new { reasonCode = SagaRefundReasonCodes.ApprovedCustomerRefund,
                evidenceReference = "case-1" })).StatusCode);

        var command = Assert.Single(app.Store.Events.OfType<ProcessPayment>());
        var paymentId = Guid.NewGuid();
        using (var scope = app.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<TripPaymentResultHandler>()
                .HandleAsync(new PaymentSettled(Guid.NewGuid(), id, command.EventId,
                    DateTime.UtcNow, id, paymentId, command.Amount), CancellationToken.None);
        app.PaymentClient.Setup(p => p.GetByTripAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentDetailResponse(paymentId, id, command.Amount,
                ContractPaymentMethod.WALLET, PaymentState.SUCCEEDED, 1, null, 40000m, 10000m));

        await TripApiFlowTestHelper.AssertState(await admin.PostAsJsonAsync($"/trips/{id}/refund-approval",
            new { reasonCode = SagaRefundReasonCodes.ApprovedCustomerRefund, evidenceReference = "case-1" }), "RefundPending");
        await TripApiFlowTestHelper.AssertState(await admin.PostAsJsonAsync($"/trips/{id}/refund-approval",
            new { reasonCode = SagaRefundReasonCodes.ApprovedCustomerRefund, evidenceReference = "case-1" }), "RefundPending");
        await TripApiFlowTestHelper.Error(await admin.PostAsJsonAsync($"/trips/{id}/refund-approval",
            new { reasonCode = SagaRefundReasonCodes.ApprovedCustomerRefund, evidenceReference = "another-case" }), HttpStatusCode.Conflict, "REFUND_NOT_READY");
        var refund = Assert.Single(app.Store.Events.OfType<RefundPayment>());
        Assert.Equal(id, refund.TripId);
        Assert.Equal(paymentId, refund.PaymentId);
        Assert.Equal(PaymentProtocol.TripRefundKey(id), refund.IdempotencyKey);
    }
}
