using TripService.Domain.Enums;
using TripService.Domain.Exceptions;

namespace TripService.Domain.Entities;

public partial class Trip
{
    internal void SetFare(TripFare fare)
    {
        fare.TripId = Id;
        Fare = fare;
    }

    internal void ConfirmFare(PaymentMethod method)
    {
        if (Fare is null)
        {
            throw new InvalidTripStateException(
                "INVALID_TRIP_STATE: Không thể xác nhận chuyến đi khi chưa có thông tin giá cước (Fare).");
        }

        Fare.PaymentMethod = method;
        Fare.Status = FareStatus.Accepted;
        Fare.RespondedAt = DateTime.UtcNow;
    }

    internal void AddDriverOffer(Guid driverId, int attemptNo, double distanceToPickupKm)
    {
        if (driverId == Guid.Empty)
        {
            throw new InvalidTripStateException("INVALID_TRIP_STATE: DriverId không hợp lệ.");
        }

        if (!double.IsFinite(distanceToPickupKm) || distanceToPickupKm < 0)
        {
            throw new InvalidTripStateException(
                "INVALID_TRIP_STATE: DistanceToPickupKm phải là số hữu hạn không âm.");
        }

        if (attemptNo != Offers.Count + 1)
        {
            throw new InvalidTripStateException(
                $"INVALID_TRIP_STATE: AttemptNo phải bằng {Offers.Count + 1}.");
        }

        if (Offers.Any(offer => offer.DriverId == driverId))
        {
            throw new InvalidTripStateException(
                "INVALID_TRIP_STATE: Tài xế này đã có offer trong chuyến đi.");
        }

        if (Offers.Any(offer => offer.Status == OfferStatus.Pending))
        {
            throw new InvalidTripStateException(
                "INVALID_TRIP_STATE: Chuyến đi đã có offer đang chờ phản hồi.");
        }

        Offers.Add(new TripDriverOffer
        {
            Id = Guid.NewGuid(),
            TripId = Id,
            DriverId = driverId,
            AttemptNo = attemptNo,
            DistanceToPickupKm = distanceToPickupKm,
            Status = OfferStatus.Pending,
            CreatedAt = DateTime.UtcNow
        });

        if (Status != TripStatus.DriverOffered)
        {
            TransitionTo(TripStatus.DriverOffered);
        }
    }

    internal void RejectFare()
    {
        if (Fare is null)
        {
            throw new InvalidTripStateException(
                "INVALID_TRIP_STATE: Không thể từ chối chuyến đi khi chưa có thông tin giá cước (Fare).");
        }

        Fare.Status = FareStatus.Rejected;
        Fare.RespondedAt = DateTime.UtcNow;
    }

    internal void RespondToOffer(Guid driverId, OfferStatus response)
    {
        if (response is not (OfferStatus.Accepted or OfferStatus.Rejected))
        {
            throw new InvalidTripStateException(
                "INVALID_TRIP_STATE: Phản hồi offer không hợp lệ.");
        }

        // Kiểm tra toàn bộ trước khi thay đổi dữ liệu.
        var pendingOffers = Offers
            .Where(x => x.Status == OfferStatus.Pending)
            .ToList();

        if (driverId == Guid.Empty ||
            pendingOffers.Count != 1 ||
            pendingOffers[0].DriverId != driverId)
        {
            throw new InvalidTripStateException(
                "INVALID_TRIP_STATE: Không có offer đang chờ của tài xế này.");
        }

        var now = DateTime.UtcNow;
        var offer = pendingOffers[0];

        offer.Status = response;
        offer.RespondedAt = now;
        UpdatedAt = now;
    }

    internal void MarkPaymentPending()
        => CurrentState.MarkPaymentPending(this);
}
