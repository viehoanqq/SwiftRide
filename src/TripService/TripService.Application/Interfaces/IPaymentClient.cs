using SwiftRide.Contracts.Payments;

namespace TripService.Application.Interfaces;

public interface IPaymentClient
{
    Task<WalletBalanceResponse> GetRiderBalanceAsync(Guid riderId, CancellationToken cancellationToken);
    // GET /payments/by-trip/{tripId} with service payments:read scope; 404 only => null.
    Task<PaymentDetailResponse?> GetByTripAsync(Guid tripId, CancellationToken cancellationToken);
    Task<RefundReceiptStatusResponse?> GetRefundByKeyAsync(string idempotencyKey,
        CancellationToken cancellationToken);
}
