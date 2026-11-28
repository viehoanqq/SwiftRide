using SwiftRide.Contracts.Events;
using SwiftRide.Contracts.Payments;
using TripService.Application.DTOs;
using TripService.Application.Interfaces;
using TripService.Application.Options;
using TripService.Application.Sagas;
using TripService.Domain.Enums;
using TripService.Domain.Exceptions;
using ContractPaymentMethod = SwiftRide.Contracts.Payments.PaymentMethod;
using PaymentMethod = TripService.Domain.Enums.PaymentMethod;

namespace TripService.Application.Services;

internal sealed class TripDropoffPaymentService(
    ITripRepository trips,
    TripWorkflowOptions? workflowOptions,
    IPaymentSagaRepository? paymentSagas,
    TripDriverWorkflowService driverWorkflow)
{
    public async Task<TripDriverActionResponse> MarkDroppedOffAsync(
        Guid tripId,
        Guid driverId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var trip = await driverWorkflow.GetDriverTripAsync(tripId, driverId, true);

        // A repeated HTTP request must not create another payment event.
        if (trip.Status is TripStatus.PaymentPending or TripStatus.Paid or TripStatus.PaymentFailed)
            return new TripDriverActionResponse(trip.Status.ToString());

        if (trip.Status != TripStatus.PickedUp)
        {
            trip.MarkDroppedOff(); // Domain produces the existing invalid-transition error.
            throw new InvalidOperationException("Unexpected trip state after dropoff.");
        }

        if (trip.Fare?.PaymentMethod is not PaymentMethod method)
            throw new InvalidTripStateException("INVALID_TRIP_STATE: Chuyến đi chưa có thông tin thanh toán.");

        trip.MarkDroppedOff(); // Adds DroppedOff and PaymentPending history entries.
        var paymentMethod = method switch
        {
            PaymentMethod.Wallet => ContractPaymentMethod.WALLET,
            PaymentMethod.Card => ContractPaymentMethod.CARD,
            _ => throw new InvalidTripStateException("INVALID_TRIP_STATE: Phương thức thanh toán không hợp lệ.")
        };
        if (paymentSagas is null)
            throw new InvalidOperationException("Payment Saga repository is not configured.");

        var now = DateTime.UtcNow;
        var deadlineSeconds = (workflowOptions ?? new TripWorkflowOptions()).PaymentSagaDeadlineSeconds;
        if (deadlineSeconds is < 10 or > 3600)
            throw new InvalidOperationException("Payment Saga deadline must be 10-3600 seconds.");
        var deadline = now.AddSeconds(deadlineSeconds);
        var commandId = Guid.NewGuid();
        paymentSagas.Add(PaymentSagaInstance.Start(trip.Id, commandId, deadline, now));
        trips.AddOutboxEvent(new ProcessPayment(
            commandId, trip.Id, null, now,
            trip.Id, trip.RiderId, driverId, trip.Fare.Price, paymentMethod,
            PaymentProtocol.TripPaymentKey(trip.Id), deadline, trip.Fare.CardToken));
        await trips.SaveChangesAsync();
        return new TripDriverActionResponse(trip.Status.ToString());
    }
}
