using SwiftRide.Contracts.Events;
using SwiftRide.Contracts.Payments;
using TripService.Application.DTOs;
using TripService.Application.Exceptions;
using TripService.Application.Interfaces;
using TripService.Application.Options;
using TripService.Domain.Entities;
using PaymentMethod = TripService.Domain.Enums.PaymentMethod;

namespace TripService.Application.Services;

internal sealed class TripConfirmationHelper(
    ITripRepository trips,
    TripWorkflowOptions? workflowOptions,
    IPaymentClient? paymentClient)
{
    public async Task EnsureQuoteNotExpiredAsync(Trip trip)
    {
        var timeout = workflowOptions?.QuoteConfirmationTimeoutSeconds ?? 300;
        if (trip.Fare is null || trip.Fare.QuotedAt.AddSeconds(timeout) > DateTime.UtcNow) return;
        trip.Cancel();
        await trips.SaveChangesAsync();
        throw new ConflictException("QUOTE_EXPIRED", "Báo giá đã hết hạn, chuyến đã được hủy. Vui lòng tạo chuyến mới.");
    }

    public PaymentMethod ValidatePaymentRequest(ConfirmTripRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.PaymentMethod))
        {
            throw new ValidationException("Phương thức thanh toán là bắt buộc khi chấp nhận chuyến đi.");
        }

        if (!Enum.TryParse<PaymentMethod>(request.PaymentMethod, ignoreCase: true, out var paymentMethod)
            || !Enum.IsDefined(paymentMethod)
            || !string.Equals(request.PaymentMethod, paymentMethod.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            throw new ValidationException("Phương thức thanh toán không hợp lệ. Chỉ chấp nhận WALLET hoặc CARD.");
        }

        if (paymentMethod == PaymentMethod.Card &&
            (string.IsNullOrWhiteSpace(request.CardToken) || request.CardToken.Length > 100))
            throw new ValidationException("CARD yêu cầu CardToken hợp lệ (tối đa 100 ký tự).");
        if (paymentMethod == PaymentMethod.Wallet && request.CardToken is not null)
            throw new ValidationException("WALLET không nhận CardToken.");

        return paymentMethod;
    }

    public async Task EnsureSufficientWalletBalanceAsync(Trip trip, CancellationToken cancellationToken)
    {
        if (paymentClient is null)
            throw new DownstreamException(503, PaymentErrorCodes.PaymentUnavailable, "Chưa cấu hình kiểm tra ví.");
        var wallet = await paymentClient.GetRiderBalanceAsync(trip.RiderId, cancellationToken);
        // The HTTP read may have crossed the deadline; check again before modifying the fare.
        await EnsureQuoteNotExpiredAsync(trip);
        if (wallet.Balance < trip.Fare!.Price)
            throw new ConflictException(PaymentFailureReasons.InsufficientFunds,
                "Số dư ví không đủ để xác nhận chuyến đi. Vui lòng nạp tiền hoặc chọn CARD.");
    }

    public void RequestMatch(Trip trip)
    {
        trip.BeginMatching();
        trips.AddOutboxEvent(new MatchRequested(
            Guid.NewGuid(), trip.Id, null, DateTime.UtcNow, trip.Id, trip.Offers.Count + 1,
            (double)trip.Location.PickupLat, (double)trip.Location.PickupLng,
            trip.Offers.Select(o => o.DriverId).ToArray()));
    }
}
